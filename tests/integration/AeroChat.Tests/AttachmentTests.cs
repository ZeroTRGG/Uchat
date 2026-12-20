using server.attachments;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using server.Chats;
using server.Datainfo;

namespace AeroChat.Tests;

public class AttachmentTests
{
    [Fact]
    public async Task FileOnlyMessageStreamsToMembersAndStopsBeingAvailableAfterDeletion()
    {
        await RunWithChatAsync(async (app, Connect) =>
        {
            await using var sender = Connect(1);
            await using var receiver = Connect(2);

            var bytes = RandomNumberGenerator.GetBytes(300001);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            var received = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            receiver.On<MessageDto>("MessageChanged", message => { received.TrySetResult(message); });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            await sender.StartAsync(token);
            await receiver.StartAsync(token);
            using var http = app.GetTestClient();
            http.DefaultRequestHeaders.Add("TestUser", "1");
            using var upload = await http.PutAsync($"/chats/1/attachments/{hash}", new ByteArrayContent(bytes), token);
            upload.EnsureSuccessStatusCode();
            try
            {
                var file = new AttachmentDto { file_name = "clip.mp4", file_size = bytes.Length, mime_type = "video/mp4", file_hash = hash };
                await sender.InvokeAsync("SendMessageWithAttachments", 1, "", new[] { file }, token);
                var message = await received.Task.WaitAsync(token);
                var attachment = Assert.Single(message.Attachments);
                Assert.Equal(message.Id, attachment.message_id);

                var url = $"/attachments/{attachment.Id}";
                http.DefaultRequestHeaders.Clear();
                http.DefaultRequestHeaders.Add("TestUser", "2");
                Assert.Equal(bytes, await http.GetByteArrayAsync(url, token));
                using var outsider = app.GetTestClient();
                outsider.DefaultRequestHeaders.Add("TestUser", "3");
                Assert.Equal(System.Net.HttpStatusCode.NotFound, (await outsider.GetAsync(url, token)).StatusCode);
                await sender.InvokeAsync("DeleteMessage", message.Id, token);
                Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(url, token)).StatusCode);
            }
            finally
            {
                File.Delete(new AttachmentService().GetPath(1, hash));
            }
        });
    }

    [Fact]
    public async Task PresenceTracksFirstAndLastConnectionAndRemovesStaleSipAddresses()
    {
        await RunWithChatAsync(async (app, connect) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            await using var observer = connect(1);
            await using var first = connect(2);
            await using var second = connect(2);
            var changes = System.Threading.Channels.Channel.CreateUnbounded<PresenceDto>();
            observer.On<PresenceDto>("PresenceChanged", change => { changes.Writer.TryWrite(change); });
            await observer.StartAsync(token);
            await observer.InvokeAsync("GetChanges", 0L, token);
            await first.StartAsync(token);
            var online = await changes.Reader.ReadAsync(token);
            Assert.Equal(2, online.UserId);
            Assert.True(online.Online);
            await first.InvokeAsync("RegisterSipEndpoint", 5001, token);
            await second.StartAsync(token);
            await second.InvokeAsync("RegisterSipEndpoint", 5002, token);
            await second.StopAsync(token);
            var routes = await observer.InvokeAsync<Dictionary<int, string>>("GetSipDestinations", 1, token);
            Assert.EndsWith(":5001", routes[2]);
            using var scope = app.Services.CreateScope();
            var chats = scope.ServiceProvider.GetRequiredService<ChatService>();
            var chat = Assert.Single(await chats.GetChatsAsync(1));
            Assert.True(chat.Members.Single(m => m.Id == 2).Presence!.Online);
            await first.StopAsync(token);
            var offline = await changes.Reader.ReadAsync(token);
            Assert.False(offline.Online);
            Assert.True(offline.Revision > online.Revision);
            Assert.Empty(await observer.InvokeAsync<Dictionary<int, string>>("GetSipDestinations", 1, token));
        });
    }

    private static async Task RunWithChatAsync(Func<WebApplication, Func<int, HubConnection>, Task> run)
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(database));
        builder.Services.AddScoped<ChatService>();
        builder.Services.AddScoped<AttachmentService>();
        builder.Services.AddScoped<CallService>();
        builder.Services.AddSingleton<SipEndpointRegistry>();
        builder.Services.AddAuthorization();
        builder.Services.AddSignalR();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
            var id = context.Request.Headers["TestUser"].ToString();
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "Test"));
            await next();
        });
        app.UseAuthorization();
        app.MapAttachmentEndpoints();
        app.MapHub<ChatHub>("/chat");
        await app.StartAsync();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.chats.Add(new Chat
            {
                Members = [new ChatMember { User = Account(1) }, new ChatMember { User = Account(2) }]
            });
            await db.SaveChangesAsync();
        }

        HubConnection Connect(int id) => new HubConnectionBuilder().WithUrl("http://localhost/chat", options =>
        {
            options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
            options.Transports = HttpTransportType.LongPolling;
            options.Headers["TestUser"] = id.ToString();
        }).Build();

        await run(app, Connect);
    }

    private static user Account(int id) => new()
    {
        Id = id, Username = $"user{id}", Email = $"user{id}@example.com", PasswordHash = "unused"
    };

}
