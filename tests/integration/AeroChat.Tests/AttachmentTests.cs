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
    }

    private static user Account(int id) => new()
    {
        Id = id, Username = $"user{id}", Email = $"user{id}@example.com", PasswordHash = "unused"
    };

}
