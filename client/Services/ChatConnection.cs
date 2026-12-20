using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using System.Security.Cryptography;
using AeroChat.Shared.Crypto;
using AeroChat.Crypto;

namespace AeroChat.Services;

public sealed partial class ChatConnection : IAsyncDisposable
{
    private const int VersionOverlap = 50;

    private readonly HttpClient _http;
    private readonly HubConnection _hub;
    private int _sipPort;
    private long _lastVersion;
    private long? _syncFrom;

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

    public Task<ChatDto> AddMembersAsync(int chatId, List<string> usernames) =>
        PostChatAsync($"chats/{chatId}/members", new AddMembersRequest(usernames));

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

        foreach (var message in page)
        {
            if (message.ChatId != chatId)
            {
                throw new InvalidDataException("Unexpected chat identifier.");
            }

            var decrypted = await DecryptMessageAsync(message, chat);

            RememberVersion(decrypted.Version);

            result.Add(decrypted);
        }

        return result;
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

    public Task SendWithAttachmentsAsync(int chatId, IReadOnlyList<AttachmentDto> attachments)
    {
        return _hub.InvokeAsync("SendMessageWithAttachments", chatId, string.Empty, attachments);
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

    public Task EditAsync(int chatId, int messageId, long expectedVersion, string body, CancellationToken cancellationToken = default)
    {
        return WriteMessageAsync(chatId, body, messageId, expectedVersion, cancellationToken);
    }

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

            _mlsGroupService = new MlsGroupService(serverAddress, userId, deviceId, _deviceClient, _keyPackageClient, _deviceKeyStore,
                    deviceTrustStore, mlsGroupStore, mlsGroupClient, store);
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

        return service.EnsureGroupAsync(chat, cancellationToken);
    }

    private async Task<ChatDto> GetMlsChatAsync(int chatId, CancellationToken cancellationToken)
    {
        var chats = await _http.GetFromJsonAsync<List<ChatDto>>("chats", cancellationToken);

        return chats?.SingleOrDefault(chat => chat.Id == chatId)
            ?? throw new InvalidOperationException("Chat is unavailable.");
    }

    private async Task SendEncryptedAsync(
        int chatId,
        Guid messageId,
        string encryptedBody,
        MlsMessageService messageService,
        CancellationToken cancellationToken,
        int? editMessageId = null,
        long? expectedVersion = null
    )
    {
        var request = new SendEncryptedMessageRequest(chatId, messageId, encryptedBody, editMessageId, expectedVersion);

        var ack = await _hub.InvokeAsync<MessageAcknowledgement>("SendMessage", request, cancellationToken);

        if (ack.ClientMessageId != messageId || ack.MessageId <= 0 || editMessageId.HasValue && ack.MessageId != editMessageId.Value)
        {
            throw new InvalidDataException("Invalid message acknowledgement.");
        }

        await messageService.MarkAsSentAsync(chatId, messageId, cancellationToken);
    }

    private async Task WriteMessageAsync(
        int chatId,
        string body,
        int? editMessageId,
        long? expectedVersion,
        CancellationToken cancellationToken
    )
    {
        var groups = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        var messages = _mlsMessageService ?? throw new InvalidOperationException("MLS is not initialized.");

        var chat = await GetMlsChatAsync(chatId, cancellationToken);

        if (!await groups.EnsureGroupAsync(chat, cancellationToken))
        {
            throw new InvalidOperationException("MLS group is not ready.");
        }

        await groups.ValidateCurrentMembersAsync(chat, cancellationToken);

        var messageId = Guid.NewGuid();

        var encrypted = await messages.EncryptAsync(chatId, messageId, body, cancellationToken, editMessageId, expectedVersion);

        if (!ReferenceEquals(messages, _mlsMessageService))
        {
            throw new OperationCanceledException("Account changed.");
        }

        await SendEncryptedAsync(chatId, messageId, encrypted, messages, cancellationToken, editMessageId, expectedVersion);
    }

    private async Task<MessageDto> DecryptMessageAsync(MessageDto message, ChatDto? chat = null, CancellationToken cancellationToken = default)
    {
        if (message.IsDeleted)
        {
            return message with { Body = string.Empty };
        }

        if (message.CallId is not null)
        {
            return message;
        }

        if (message.Attachments is { Count: > 0 } && message.ClientMessageId is null && message.SenderDeviceId is null && string.IsNullOrEmpty(message.Body))
        {
            return message;
        }

        if (message.ClientMessageId is not Guid clientMessageId || message.SenderDeviceId is not Guid senderDeviceId)
        {
            return message with
            {
                Body = "[Legacy message — not encrypted]"
            };
        }

        var groups = _mlsGroupService ?? throw new InvalidOperationException("MLS is not initialized.");

        var messages = _mlsMessageService ?? throw new InvalidOperationException("MLS is not initialized.");

        chat ??= await GetMlsChatAsync(message.ChatId, cancellationToken);

        if (!await groups.EnsureGroupAsync(chat, cancellationToken))
        {
            throw new InvalidOperationException("MLS group is not ready.");
        }

        var owners = await groups.GetGroupOwnersAsync(message.ChatId, cancellationToken);

        if (!owners.TryGetValue(senderDeviceId, out var ownerId) || ownerId != message.SenderId)
        {
            throw new CryptographicException("Invalid sender identity.");
        }

        var decrypted = await messages.DecryptAsync(message.ChatId, message.Body, cancellationToken);

        if (decrypted.MessageId != clientMessageId || decrypted.SenderDeviceId != senderDeviceId)
        {
            throw new CryptographicException("Message identity mismatch.");
        }

        if (decrypted.EditMessageId.HasValue)
        {
            if (decrypted.EditMessageId.Value != message.Id ||
                message.EditedAt is null ||
                decrypted.ExpectedVersion is null ||
                decrypted.ExpectedVersion.Value >= message.Version
            )
            {
                throw new CryptographicException("Invalid encrypted edit.");
            }
        }
        else if (message.EditedAt is not null)
        {
            throw new CryptographicException("Unexpected edit metadata.");
        }

        if (!ReferenceEquals(messages, _mlsMessageService))
        {
            throw new OperationCanceledException("Account changed.");
        }

        var sender = chat.Members.SingleOrDefault(member => member.Id == ownerId);

        return message with
        {
            Body = decrypted.Body,
            SenderName = sender?.Username ?? "Unknown"
        };
    }
}
