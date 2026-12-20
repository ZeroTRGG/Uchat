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
using AeroChat.Crypto;
using AeroChat.Shared.Crypto;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using System.Text;
using System.Text.Json;
using PrivateMessage = DotnetMls.Types.PrivateMessage;


namespace AeroChat.Tests;

public class AttachmentTests
{
    [Fact]
    public async Task EncryptedAttachment_CanBeSentEditedAndDeleted_WithoutDuplicates()
    {
        var suite = new CipherSuite0x0001();

        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();

        var (alicePrivate, alicePublic) = suite.GenerateSignatureKeyPair();

        var (bobPrivate, bobPublic) = suite.GenerateSignatureKeyPair();

        var alice = MlsGroup.CreateGroup(suite, Encoding.UTF8.GetBytes(aliceId.ToString("N")), alicePrivate, alicePublic);

        var package = MlsGroup.CreateKeyPackage(suite, Encoding.UTF8.GetBytes(bobId.ToString("N")), bobPrivate, bobPublic, out var initKey, out var hpkeKey);

        var (_, welcome) = alice.Commit(alice.ProposeAdd([package]));

        Assert.NotNull(welcome);

        alice.MergePendingCommit();

        var bob = MlsGroup.ProcessWelcome(suite, welcome, package, initKey, hpkeKey, bobPrivate);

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
            var deviceId = id switch
            {
                "1" => aliceId,
                "2" => bobId,
                _ => Guid.NewGuid()
            };

            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id), new Claim("device_id", deviceId.ToString())], "Test"));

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
                Id = 1,
                Members = [new ChatMember { User = Account(1) }, new ChatMember { User = Account(2) }]
            });

            var now = DateTime.UtcNow;
            var operationId = Guid.NewGuid();

            db.MlsDevices.AddRange(
                new MlsDevice
                {
                    UserId = 1,
                    DeviceId = aliceId,
                    IdentityPublicKey = alicePublic,
                    RegisteredAt = now
                },
                new MlsDevice
                {
                    UserId = 2,
                    DeviceId = bobId,
                    IdentityPublicKey = bobPublic,
                    RegisteredAt = now
                });

            var packageBytes = TlsCodec.Serialize(package.WriteTo);

            var invitation = new MlsGroupInvitation(
                operationId,
                alice.GroupId,
                alice.Epoch,
                TlsCodec.Serialize(welcome.WriteTo),
                alicePublic,
                [new MlsRecipient(2, bobId, Convert.ToHexString(SHA256.HashData(packageBytes)), packageBytes, new byte[64])]);

            var payload = new MlsInvitationPayload(1, 1, aliceId, invitation);

            db.MlsGroups.Add(new MlsGroupRecord
            {
                ChatId = 1,
                OperationId = operationId,
                CreatorUserId = 1,
                CreatorDeviceId = aliceId,
                Payload = JsonSerializer.SerializeToUtf8Bytes(payload),
                Signature = new byte[64],
                CreatedAt = now,
                PublishedAt = now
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

        var directory = Directory.CreateTempSubdirectory("UchatTests-");

        var source = Path.Combine(directory.FullName, "original.bin");
        var encrypted = Path.Combine(directory.FullName, "encrypted.bin");
        var downloaded = Path.Combine(directory.FullName, "downloaded.bin");
        var decrypted = Path.Combine(directory.FullName, "decrypted.bin");

        string? serverFile = null;

        try
        {
            var bytes = RandomNumberGenerator.GetBytes(1_500_000);

            await File.WriteAllBytesAsync(source, bytes);

            var info = await AttachmentCryptoService.EncryptAsync(source, encrypted);

            var encryptedBytes = await File.ReadAllBytesAsync(encrypted);

            Assert.False(bytes.SequenceEqual(encryptedBytes));
            Assert.Equal(info.EncryptedSize, encryptedBytes.LongLength);

            Assert.Equal(info.EncryptedHash, Convert.ToHexString(SHA256.HashData(encryptedBytes)));

            var received = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);

            receiver.On<MessageDto>("MessageChanged", message =>
            {
                received.TrySetResult(message);
            });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var token = timeout.Token;

            await sender.StartAsync(token);
            await receiver.StartAsync(token);

            using var http = app.GetTestClient();

            http.DefaultRequestHeaders.Add("TestUser", "1");

            var path = new AttachmentService().GetPath(1, info.EncryptedHash);

            Assert.False(File.Exists(path));

            serverFile = path;

            using var upload = await http.PutAsync($"/chats/1/attachments/{info.EncryptedHash}", new ByteArrayContent(encryptedBytes), token);

            upload.EnsureSuccessStatusCode();

            Assert.Equal(encryptedBytes, await File.ReadAllBytesAsync(path, token));

            var messageId = Guid.NewGuid();

            var metadata = JsonSerializer.SerializeToUtf8Bytes(new
            {
                MessageId = messageId,
                ChatId = 1,
                Body = "Secret attachment",
                Attachments = new[]
                {
            new
            {
                FileName = "original.bin",
                MimeType = "application/octet-stream",
                Encryption = info
            }
        }
            });

            var ciphertext = alice.EncryptApplicationMessage(metadata);

            var body = MlsMessageDefaults.Prefix + Convert.ToBase64String(TlsCodec.Serialize(ciphertext.WriteTo));

            var request = new SendEncryptedMessageRequest(1, messageId, body, Attachments: [new EncryptedAttachmentReference(info.EncryptedHash, info.EncryptedSize)]);

            var ack = await sender.InvokeAsync<MessageAcknowledgement>("SendMessage", request, token);

            Assert.False(ack.RequiresMlsSync);
            Assert.True(ack.MessageId > 0);

            var message = await received.Task.WaitAsync(token);

            Assert.Equal(ack.MessageId, message.Id);
            Assert.Equal(body, message.Body);

            var retry = await sender.InvokeAsync<MessageAcknowledgement>("SendMessage", request, token);

            Assert.Equal(ack, retry);

            var history = await receiver.InvokeAsync<List<MessageDto>>("GetChanges", 0L, token);

            Assert.Single(history);

            await receiver.InvokeAsync("ToggleReaction", message.Id, "👍", token);

            var reactionChanges = await sender.InvokeAsync<List<MessageDto>>("GetChanges", message.Version, token);

            var reacted = Assert.Single(reactionChanges);

            Assert.Equal(message.Id, reacted.Id);
            Assert.Equal(message.Body, reacted.Body);
            Assert.Equal(message.ClientMessageId, reacted.ClientMessageId);
            Assert.Equal(message.SenderDeviceId, reacted.SenderDeviceId);
            Assert.True(reacted.Version > message.Version);

            var reaction = Assert.Single(reacted.Reactions!);

            Assert.Equal("👍", reaction.Emoji);
            Assert.Equal(2, reaction.UserId);

            message = reacted;

            var serialized = Convert.FromBase64String(message.Body[MlsMessageDefaults.Prefix.Length..]);

            var incoming = PrivateMessage.ReadFrom(new TlsReader(serialized));

            var (plaintext, senderIndex) = bob.DecryptApplicationMessage(incoming);

            Assert.Equal(alice.MyLeafIndex, senderIndex);

            using var document = JsonDocument.Parse(plaintext);

            var root = document.RootElement;

            Assert.Equal("Secret attachment", root.GetProperty("Body").GetString());

            var receivedInfo = root.GetProperty("Attachments")[0].GetProperty("Encryption").Deserialize<EncryptedAttachmentInfo>();

            Assert.NotNull(receivedInfo);

            var attachment = Assert.Single(message.Attachments!);

            Assert.Equal("encrypted.bin", attachment.file_name);
            Assert.Equal(info.EncryptedHash, attachment.file_hash);

            var url = $"/attachments/{attachment.Id}";

            http.DefaultRequestHeaders.Clear();
            http.DefaultRequestHeaders.Add("TestUser", "2");

            var downloadedBytes = await http.GetByteArrayAsync(url, token);

            Assert.Equal(encryptedBytes, downloadedBytes);

            await File.WriteAllBytesAsync(downloaded, downloadedBytes, token);

            await AttachmentCryptoService.DecryptAsync(downloaded, decrypted, receivedInfo, token);

            Assert.Equal(bytes, await File.ReadAllBytesAsync(decrypted, token));


            downloadedBytes[100] ^= 0x01;

            await File.WriteAllBytesAsync(downloaded, downloadedBytes, token);

            var corruptedOutput = Path.Combine(directory.FullName, "corrupted.bin");

            await Assert.ThrowsAnyAsync<CryptographicException>(
                () => AttachmentCryptoService.DecryptAsync(downloaded, corruptedOutput, receivedInfo, token));

            Assert.False(File.Exists(corruptedOutput));

            using var outsider = app.GetTestClient();

            outsider.DefaultRequestHeaders.Add("TestUser", "3");

            using var forbidden = await outsider.GetAsync(url, token);

            Assert.Equal(System.Net.HttpStatusCode.NotFound, forbidden.StatusCode);

            var editId = Guid.NewGuid();

            var editedPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                MessageId = editId,
                ChatId = 1,
                Body = "Updated caption",
                EditMessageId = message.Id,
                ExpectedVersion = message.Version,
                Attachments = new[]
                {
            new
            {
                FileName = "original.bin",
                MimeType = "application/octet-stream",
                Encryption = info
            }
        }
            });

            var editedCiphertext = alice.EncryptApplicationMessage(editedPayload);

            var editRequest = request with
            {
                ClientMessageId = editId,
                EditMessageId = message.Id,
                ExpectedVersion = message.Version,
                Body = MlsMessageDefaults.Prefix + Convert.ToBase64String(TlsCodec.Serialize(editedCiphertext.WriteTo))
            };

            var editAck = await sender.InvokeAsync<MessageAcknowledgement>("SendMessage", editRequest, token);

            Assert.Equal(message.Id, editAck.MessageId);
            Assert.True(editAck.Version > message.Version);

            var changes = await receiver.InvokeAsync<List<MessageDto>>("GetChanges", message.Version, token);

            var edited = Assert.Single(changes);

            Assert.NotNull(edited.EditedAt);
            Assert.Equal(editRequest.Body, edited.Body);
            Assert.Equal(attachment.Id, Assert.Single(edited.Attachments!).Id);

            var editedBytes = Convert.FromBase64String(edited.Body[MlsMessageDefaults.Prefix.Length..]);

            var editedMls = PrivateMessage.ReadFrom(new TlsReader(editedBytes));

            var (editedPlaintext, _) = bob.DecryptApplicationMessage(editedMls);

            Assert.Equal(editedPayload, editedPlaintext);

            await sender.InvokeAsync("DeleteMessage", message.Id, token);

            using var deleted = await http.GetAsync(url, token);

            Assert.Equal(System.Net.HttpStatusCode.NotFound, deleted.StatusCode);

            var deletedChanges = await receiver.InvokeAsync<List<MessageDto>>("GetChanges", editAck.Version, token);

            var deletedMessage = Assert.Single(deletedChanges);

            Assert.True(deletedMessage.IsDeleted);
            Assert.Empty(deletedMessage.Body);
            Assert.True(deletedMessage.Version > editAck.Version);
        }
        finally
        {
            if (serverFile is not null)
            {
                File.Delete(serverFile);
            }

            directory.Delete(recursive: true);
        }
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
        Id = id,
        Username = $"user{id}",
        Email = $"user{id}@example.com",
        PasswordHash = "unused"
    };

}
