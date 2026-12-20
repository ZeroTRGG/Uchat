using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using System.Security.Cryptography;
using AeroChat.Shared.Crypto;
using AeroChat.Crypto;
using AeroChat.Models;

namespace AeroChat.Services;

public sealed partial class ChatConnection : IAsyncDisposable
{
    private const int VersionOverlap = 50;

    private readonly HttpClient _http;
    private readonly HubConnection _hub;
    private int _sipPort;
    private long _lastVersion;
    private long? _syncFrom;

    public event Action<PresenceDto>? PresenceChanged;
    public event Action<UserDto>? ProfileChanged;
    public event Action<MessageDto, bool>? MessageChanged;
    public event Action<ChatDto>? ChatCreated;
    public event Action<ChatDto>? ChatUpdated;
    public event Action<int>? ChatRemoved;
    public event Action<bool>? OnlineChanged;
    public event Func<Task>? ChatsRefreshRequested;
    public event Action<CallDto>? CallChanged;

    private readonly IAuthService _authService;
    private readonly MlsKeyPackageClient _keyPackageClient;
    private readonly DeviceKeyStore _deviceKeyStore = new();
    private readonly MlsDeviceClient _deviceClient;
    private MlsGroupService? _mlsGroupService;
    private MlsMessageService? _mlsMessageService;

    private readonly SemaphoreSlim _mlsInitializationLock = new(1, 1);

    public ChatConnection(Uri serverAddress, IAuthService authService)
    {
        _http = new HttpClient(new ChatAuthHandler(authService, serverAddress))
        {
            BaseAddress = serverAddress
        };

        _authService = authService;
        _keyPackageClient = new MlsKeyPackageClient(_http, _deviceKeyStore);
        _deviceClient = new MlsDeviceClient(_http, _deviceKeyStore);

        _hub = new HubConnectionBuilder().WithUrl(new Uri(serverAddress, "hubs/chat"), options =>
        {
            options.AccessTokenProvider = () => authService.GetAccessTokenAsync();
        }).WithAutomaticReconnect(new RetryForever()).Build();

        _hub.On<PresenceDto>("PresenceChanged", change => PresenceChanged?.Invoke(change));
        _hub.On<UserDto>("ProfileChanged", profile => ProfileChanged?.Invoke(profile));
        _hub.On<MessageDto>("MessageChanged", message => ApplyAsync(message, isLive: true));
        _hub.On<ChatDto>("ChatCreated", chat => ChatCreated?.Invoke(chat));
        _hub.On<ChatDto>("ChatUpdated", chat => ChatUpdated?.Invoke(chat));
        _hub.On<int>("ChatRemoved", chatId => ChatRemoved?.Invoke(chatId));
        _hub.On<CallDto>("CallChanged", call => CallChanged?.Invoke(call));
        _hub.Reconnecting += _ =>
        {
            _syncFrom ??= Interlocked.Read(ref _lastVersion);
            OnlineChanged?.Invoke(false);
            return Task.CompletedTask;
        };
        _hub.Reconnected += async _ =>
        {
            await RegisterSipEndpointAsync();
            if (ChatsRefreshRequested is not null)
            {
                await ChatsRefreshRequested.Invoke();
            }
            await LoadMissedAsync();
            OnlineChanged?.Invoke(true);
        };
    }

    public async Task<UserDto> ConnectAsync(int sipPort)
    {
        _sipPort = sipPort;
        Interlocked.Exchange(ref _lastVersion, 0);

        _syncFrom = null;

        await _hub.StartAsync();
        await RegisterSipEndpointAsync();
        var me = await GetMeAsync();
        _attachmentUser = me.Id;
        return me;
    }

    // ---- Profile (see docs/PROFILE_BACKEND.md for the server side) ----

    public async Task<UserDto> GetMeAsync() =>
        await _http.GetFromJsonAsync<UserDto>("users/me")
            ?? throw new InvalidOperationException("The server did not return the user.");

    public async Task<UserDto> UpdateProfileAsync(UpdateProfileRequest request)
    {
        using var response = await _http.PutAsJsonAsync("users/me", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UserDto>()
            ?? throw new InvalidOperationException("The server did not return the profile.");
    }

    public async Task<UserDto> UploadAvatarAsync(string filePath)
    {
        using var response = await PutAvatarAsync("users/me/avatar", filePath);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UserDto>()
            ?? throw new InvalidOperationException("The server did not return the profile.");
    }

    public async Task RenameGroupAsync(int chatId, string title)
    {
        using var response = await _http.PutAsJsonAsync($"chats/{chatId}/title", new { title });
        response.EnsureSuccessStatusCode();
    }

    public async Task UploadGroupAvatarAsync(int chatId, string filePath)
    {
        using var response = await PutAvatarAsync($"chats/{chatId}/avatar", filePath);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteGroupAvatarAsync(int chatId)
    {
        using var response = await _http.DeleteAsync($"chats/{chatId}/avatar");
        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpResponseMessage> PutAvatarAsync(string url, string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(stream);
        file.Headers.ContentType = new MediaTypeHeaderValue(
            Path.GetExtension(filePath).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            });
        content.Add(file, "file", Path.GetFileName(filePath));

        return await _http.PutAsync(url, content);
    }

    public async Task DeleteAvatarAsync()
    {
        using var response = await _http.DeleteAsync("users/me/avatar");
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Downloads an avatar by the relative URL the server gave in <c>AvatarUrl</c>; null if it is gone.</summary>
    public async Task<byte[]?> DownloadAvatarAsync(string avatarUrl)
    {
        using var response = await _http.GetAsync(avatarUrl.TrimStart('/'));
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync() : null;
    }

    public Task DisconnectAsync()
    {
        _mlsMessageService = null;
        _mlsGroupService = null;

        _attachmentUser = 0;
        return _hub.StopAsync();
    }

    public async Task<List<ChatDto>> GetChatsAsync() =>
        await _http.GetFromJsonAsync<List<ChatDto>>("chats") ?? [];

    public Task<ChatDto> CreateChatAsync(string username) =>
        PostChatAsync("chats", new CreateChatRequest(null, [username]));

    public Task<ChatDto> CreateGroupAsync(string title, List<string> usernames) =>
        PostChatAsync("chats", new CreateChatRequest(title, usernames));

    public async Task<ChatDto> AddMembersAsync(int chatId, List<string> usernames)
    {
        var groups = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        var chat = await PostChatAsync($"chats/{chatId}/members", new AddMembersRequest(usernames));

        if (!await groups.SynchronizeGroupAsync(chat))
        {
            throw new InvalidOperationException("Members were added, but MLS synchronization is pending.");
        }

        return chat;
    }

    public async Task LeaveAsync(int chatId)
    {
        using var response = await _http.DeleteAsync($"chats/{chatId}/members/me");
        await ThrowIfFailedAsync(response);
    }

    private async Task<ChatDto> PostChatAsync<T>(string url, T request)
    {
        using var response = await _http.PostAsJsonAsync(url, request);
        await ThrowIfFailedAsync(response);
        return await response.Content.ReadFromJsonAsync<ChatDto>()
            ?? throw new InvalidOperationException("The server returned no chat.");
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("Your session expired. Please sign in again.");
            if ((int)response.StatusCode >= 500)
                throw new InvalidOperationException("The server is unavailable. Please try again later.");
            try
            {
                var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
                if (!string.IsNullOrWhiteSpace(error?.Message))
                    throw new InvalidOperationException(error.Message);
            }
            catch (System.Text.Json.JsonException)
            {
                // Some HTTP errors have no JSON body.
            }
            throw new InvalidOperationException($"The request failed (HTTP {(int)response.StatusCode}).");
        }
    }

    public async Task<List<MessageDto>> GetHistoryAsync(int chatId, int? before = null)
    {
        var url = $"chats/{chatId}/messages?limit=50" + (before is null ? "" : $"&before={before}");

        var page = await _http.GetFromJsonAsync<List<MessageDto>>(url) ?? [];

        if (page.Count == 0)
        {
            return [];
        }

        var chat = await GetMlsChatAsync(chatId, CancellationToken.None);

        var result = new List<MessageDto>(page.Count);

        foreach (var message in page.OrderBy(message => message.Version))
        {
            if (message.ChatId != chatId)
            {
                throw new InvalidDataException("Unexpected chat identifier.");
            }

            var decrypted = await DecryptMessageAsync(message, chat);

            RememberVersion(decrypted.Version);

            result.Add(decrypted);
        }

        return result.OrderBy(message => message.Id).ToList();
    }

    public Task SendAsync(int chatId, string body, CancellationToken cancellationToken = default)
    {
        return WriteMessageAsync(chatId, body, null, null, cancellationToken);
    }


    private async Task RegisterSipEndpointAsync()
    {
        try
        {
            await _hub.InvokeAsync("RegisterSipEndpoint", _sipPort);
            SipCallService.Log($"Registered SIP port {_sipPort}");
        }
        catch (Exception ex)
        {
            SipCallService.Log($"SIP registration failed: {ex}");
        }
    }

    public async Task SendWithAttachmentsAsync(int chatId, string body, IReadOnlyList<Attachment> files, CancellationToken cancellationToken = default)
    {
        if (files.Count is 0 or > MlsMessageDefaults.MaxAttachments)
        {
            throw new InvalidDataException("Invalid attachment count.");
        }

        var messageService = _mlsMessageService ?? throw new InvalidOperationException("MLS is not initialized.");

        var attachments = new List<MlsAttachment>(files.Count);

        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!ReferenceEquals(messageService, _mlsMessageService))
                {
                    throw new OperationCanceledException("Account changed.");
                }

                var attachment = await UploadEncryptedAsync(chatId, file, cancellationToken);

                attachments.Add(attachment);
            }

            if (!ReferenceEquals(messageService, _mlsMessageService))
            {
                throw new OperationCanceledException("Account changed.");
            }

            await WriteMessageAsync(chatId, body, null, null, cancellationToken, attachments.ToArray());
        }
        finally
        {
            foreach (var attachment in attachments)
            {
                CryptographicOperations.ZeroMemory(attachment.Encryption.Key);
            }
        }
    }

    public Task<Dictionary<int, string>> GetSipDestinationsAsync(int chatId)
    {
        return _hub.InvokeAsync<Dictionary<int, string>>(
            "GetSipDestinations", chatId);
    }

    public async Task<List<CallDto>> GetCallsAsync() =>
        await _http.GetFromJsonAsync<List<CallDto>>("calls") ?? [];

    public Task<CallDto> LogCallStartedAsync(int chatId) => _hub.InvokeAsync<CallDto>("StartCall", chatId);

    public Task<CallDto> LogCallAnsweredAsync(int callId) => _hub.InvokeAsync<CallDto>("AnswerCall", callId);

    public Task<CallDto> LogCallEndedAsync(int callId) => _hub.InvokeAsync<CallDto>("EndCall", callId);

    public Task<CallDto?> GetIncomingCallAsync() => _hub.InvokeAsync<CallDto?>("GetIncomingCall");

    public Task EditAsync(
        int chatId,
        int messageId,
        long expectedVersion,
        string body,
        IReadOnlyList<Attachment> files,
        CancellationToken cancellationToken = default
    )
    {
        var attachments = new List<MlsAttachment>(files.Count);

        foreach (var file in files)
        {
            if (file.MessageId != messageId || file.Encryption is null)
            {
                throw new InvalidDataException("Invalid attachment metadata.");
            }

            attachments.Add(new MlsAttachment(file.FileName, file.MimeType, file.Encryption));
        }

        return WriteMessageAsync(chatId, body, messageId, expectedVersion, cancellationToken,
            attachments.Count == 0 ? null : attachments.ToArray());
    }

    public Task ToggleReactionAsync(int messageId, string emoji) => _hub.InvokeAsync("ToggleReaction", messageId, emoji);

    public Task DeleteAsync(int messageId) => _hub.InvokeAsync("DeleteMessage", messageId);

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync().ConfigureAwait(false);
        _http.Dispose();
    }

    private async Task LoadMissedAsync()
    {
        var after = Math.Max(0, (_syncFrom ?? 0) - VersionOverlap);
        List<MessageDto> changes;
        do
        {
            changes = await _hub.InvokeAsync<List<MessageDto>>("GetChanges", after);
            foreach (var message in changes)
            {
                await ApplyAsync(message, isLive: false);

                after = message.Version;
            }
        }
        while (changes.Count > 0);

        _syncFrom = null;
    }

    private async Task ApplyAsync(MessageDto message, bool isLive)
    {
        var decrypted = await DecryptMessageAsync(message);

        RememberVersion(decrypted.Version);

        MessageChanged?.Invoke(decrypted, isLive);
    }

    private void RememberVersion(long version)
    {
        long current;
        while (version > (current = Interlocked.Read(ref _lastVersion))
               && Interlocked.CompareExchange(ref _lastVersion, version, current) != current)
        {
        }
    }

    private sealed record ErrorResponse(string? Message);

    private sealed class RetryForever : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            TimeSpan.FromSeconds(Math.Min(retryContext.PreviousRetryCount, 5));
    }

    public async Task InitializeMlsAsync(int userId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        var user = _authService.CurrentUser;
        var deviceId = _authService.DeviceId;
        var serverAddress = _authService.ServerAddress;

        if (user is null || deviceId == Guid.Empty)
        {
            throw new InvalidOperationException("Device is not authenticated.");
        }

        await _mlsInitializationLock.WaitAsync(cancellationToken);

        try
        {
            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                throw new OperationCanceledException("Account changed.");
            }

            await _deviceClient.RegisterAsync(serverAddress, userId, deviceId, cancellationToken);

            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                throw new OperationCanceledException("Account changed.");
            }

            var store = new MlsKeyPackageStore(serverAddress, deviceId, TimeProvider.System);

            await _keyPackageClient.EnsureAvailableAsync(serverAddress, userId, deviceId, store, cancellationToken);

            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                throw new OperationCanceledException("Account changed.");
            }

            var deviceTrustStore = new DeviceTrustStore(serverAddress, deviceId);
            var mlsGroupStore = new MlsGroupStore(serverAddress, deviceId);
            var mlsGroupClient = new MlsGroupClient(_http);

            _mlsGroupService = new MlsGroupService(
                serverAddress,
                userId,
                deviceId,
                _deviceClient,
                _keyPackageClient,
                _deviceKeyStore,
                deviceTrustStore,
                mlsGroupStore,
                mlsGroupClient,
                store,
                GetMlsChatAsync
            );

            _mlsMessageService = new MlsMessageService(mlsGroupStore, deviceId, TimeProvider.System);
        }
        finally
        {
            _mlsInitializationLock.Release();
        }
    }

    public Task<bool> EnsureMlsGroupAsync(ChatDto chat, CancellationToken cancellationToken = default)
    {
        var service = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        return service.SynchronizeGroupAsync(chat, cancellationToken);
    }

    private async Task<ChatDto> GetMlsChatAsync(int chatId, CancellationToken cancellationToken)
    {
        var chats = await _http.GetFromJsonAsync<List<ChatDto>>("chats", cancellationToken);

        return chats?.SingleOrDefault(chat => chat.Id == chatId)
            ?? throw new InvalidOperationException("Chat is unavailable.");
    }

    private async Task<bool> SendEncryptedAsync(
        int chatId,
        Guid messageId,
        string encryptedBody,
        MlsMessageService messageService,
        CancellationToken cancellationToken,
        int? editMessageId = null,
        long? expectedVersion = null,
        MlsAttachment[]? attachments = null)
    {
        var references = attachments?.Select(attachment =>
            new EncryptedAttachmentReference(attachment.Encryption.EncryptedHash, attachment.Encryption.EncryptedSize))
            .ToArray();

        var request = new SendEncryptedMessageRequest(chatId, messageId, encryptedBody, editMessageId, expectedVersion, references);

        var ack = await _hub.InvokeAsync<MessageAcknowledgement>("SendMessage", request, cancellationToken);

        if (ack is null || ack.ClientMessageId != messageId)
        {
            throw new InvalidDataException("Invalid message acknowledgement.");
        }

        if (ack.RequiresMlsSync)
        {
            if (ack.MessageId != 0 || ack.Version != 0)
            {
                throw new InvalidDataException("Invalid MLS rejection.");
            }

            await messageService.DiscardRejectedMessageAsync(chatId, messageId, encryptedBody, CancellationToken.None);

            return false;
        }

        if (ack.MessageId <= 0 || ack.Version <= 0 || editMessageId.HasValue && ack.MessageId != editMessageId.Value)
        {
            throw new InvalidDataException("Invalid message acknowledgement.");
        }

        await messageService.MarkAsSentAsync(chatId, messageId, CancellationToken.None);

        return true;
    }

    private async Task WriteMessageAsync(
        int chatId,
        string body,
        int? editMessageId,
        long? expectedVersion,
        CancellationToken cancellationToken,
        MlsAttachment[]? attachments = null)
    {
        var groups = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        var messages = _mlsMessageService ?? throw new InvalidOperationException("MLS is not initialized.");

        var messageId = Guid.NewGuid();

        const int maxAttempts = 2;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!ReferenceEquals(messages, _mlsMessageService) || !ReferenceEquals(groups, _mlsGroupService))
            {
                throw new OperationCanceledException("Account changed.");
            }

            var chat = await GetMlsChatAsync(chatId, cancellationToken);

            if (!await groups.SynchronizeGroupAsync(chat, cancellationToken))
            {
                throw new InvalidOperationException("MLS group is not ready.");
            }

            if (!ReferenceEquals(messages, _mlsMessageService) || !ReferenceEquals(groups, _mlsGroupService))
            {
                throw new OperationCanceledException("Account changed.");
            }

            var encrypted = await messages.EncryptAsync(chatId, messageId, body, cancellationToken, editMessageId, expectedVersion, attachments);

            if (!ReferenceEquals(messages, _mlsMessageService))
            {
                throw new OperationCanceledException("Account changed.");
            }

            var accepted = await SendEncryptedAsync(chatId, messageId, encrypted, messages, cancellationToken, editMessageId, expectedVersion, attachments);

            if (accepted)
            {
                return;
            }
        }

        throw new InvalidOperationException("Group membership changed repeatedly. Please try again.");
    }

    private async Task<MessageDto> DecryptMessageAsync(MessageDto message, ChatDto? chat = null, CancellationToken cancellationToken = default)
    {
        if (message.IsDeleted)
        {
            return message with
            {
                Body = string.Empty,
                Attachments = []
            };
        }

        if (message.CallId is not null)
        {
            return message with
            {
                Attachments = []
            };
        }

        if (message.ClientMessageId is not Guid clientMessageId || message.SenderDeviceId is not Guid senderDeviceId)
        {
            return message with
            {
                Body = "[Legacy message — not encrypted]",
                Attachments = []
            };
        }

        var groups = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        var messages = _mlsMessageService ?? throw new InvalidOperationException("MLS is not initialized.");

        chat ??= await GetMlsChatAsync(message.ChatId, cancellationToken);

        var decrypted = await groups.ReadMessageAsync(chat, message, messages, cancellationToken);

        if (!ReferenceEquals(messages, _mlsMessageService))
        {
            throw new OperationCanceledException("Account changed.");
        }

        if (decrypted is null)
        {
            return message with
            {
                Body = "[Message unavailable on this device]",
                Attachments = []
            };
        }

        if (decrypted.MessageId != clientMessageId || decrypted.SenderDeviceId != senderDeviceId)
        {
            throw new CryptographicException("Message identity mismatch.");
        }

        if (decrypted.EditMessageId.HasValue)
        {
            if (decrypted.EditMessageId.Value != message.Id ||
                message.EditedAt is null ||
                decrypted.ExpectedVersion is null ||
                decrypted.ExpectedVersion.Value >= message.Version)
            {
                throw new CryptographicException("Invalid encrypted edit.");
            }
        }
        else if (message.EditedAt is not null)
        {
            throw new CryptographicException("Unexpected edit metadata.");
        }

        var sender = chat.Members.SingleOrDefault(member => member.Id == message.SenderId);

        var attachments = ResolveAttachments(message, decrypted.Attachments);

        return message with
        {
            Body = decrypted.Body,
            SenderName = sender?.Username ?? "Former member",
            Attachments = attachments
        };
    }

    private static IReadOnlyList<AttachmentDto> ResolveAttachments(MessageDto message, MlsAttachment[]? decryptedAttachments)
    {
        var serverAttachments = message.Attachments ?? [];
        var attachments = decryptedAttachments ?? [];

        if (serverAttachments.Count != attachments.Length || attachments.Length > MlsMessageDefaults.MaxAttachments)
        {
            throw new CryptographicException("Attachment count mismatch.");
        }

        if (attachments.Length == 0)
        {
            return [];
        }

        var references = new Dictionary<string, AttachmentDto>(StringComparer.OrdinalIgnoreCase);

        var attachmentIds = new HashSet<int>();

        foreach (var attachment in serverAttachments)
        {
            if (attachment is null ||
                attachment.Id <= 0 ||
                attachment.message_id != message.Id ||
                !attachmentIds.Add(attachment.Id) ||
                attachment.file_hash is not { Length: 64 } ||
                !attachment.file_hash.All(char.IsAsciiHexDigit) ||
                !references.TryAdd(attachment.file_hash, attachment))
            {
                throw new CryptographicException("Invalid server attachment.");
            }
        }

        var result = new List<AttachmentDto>(attachments.Length);

        foreach (var attachment in attachments)
        {
            var encryption = attachment.Encryption;

            if (!references.Remove(encryption.EncryptedHash, out var reference))
            {
                throw new CryptographicException("Attachment hash mismatch.");
            }

            if (reference.file_size != encryption.EncryptedSize)
            {
                throw new CryptographicException("Attachment size mismatch.");
            }

            result.Add(reference with
            {
                file_name = attachment.FileName,
                mime_type = attachment.MimeType,
                file_size = encryption.OriginalSize,
                file_hash = encryption.EncryptedHash,
                Encryption = encryption
            });
        }

        return result;
    }
}
