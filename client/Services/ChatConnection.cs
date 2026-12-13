using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace AeroChat.Services;

public sealed class ChatConnection : IAsyncDisposable
{
    private const int VersionOverlap = 50;

    private readonly HttpClient _http;
    private readonly HubConnection _hub;
    private string? _token;
    private int _sipPort;
    private long _lastVersion;
    private long? _syncFrom;

    public event Action<MessageDto>? MessageChanged;
    public event Action<ChatDto>? ChatCreated;
    public event Action<ChatDto>? ChatUpdated;
    public event Action<int>? ChatRemoved;
    public event Action<bool>? OnlineChanged;
    public event Func<Task>? ChatsRefreshRequested;

    public ChatConnection(string serverAddress)
    {
        var address = new Uri(serverAddress);
        _http = new HttpClient { BaseAddress = address };
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(address, "hubs/chat"), options =>
                options.AccessTokenProvider = () => Task.FromResult(_token))
            .WithAutomaticReconnect(new RetryForever())
            .Build();

        _hub.On<MessageDto>("MessageChanged", Apply);
        _hub.On<ChatDto>("ChatCreated", chat => ChatCreated?.Invoke(chat));
        _hub.On<ChatDto>("ChatUpdated", chat => ChatUpdated?.Invoke(chat));
        _hub.On<int>("ChatRemoved", chatId => ChatRemoved?.Invoke(chatId));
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

    public async Task<UserDto> ConnectAsync(string token, int sipPort)
    {
        _sipPort = sipPort;
        _token = token;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Interlocked.Exchange(ref _lastVersion, 0);
        _syncFrom = null;

        await _hub.StartAsync();
        await RegisterSipEndpointAsync();
        return await _http.GetFromJsonAsync<UserDto>("users/me")
            ?? throw new InvalidOperationException("The server did not return the user.");
    }

    public async Task DisconnectAsync()
    {
        await _hub.StopAsync();
        _token = null;
        _http.DefaultRequestHeaders.Authorization = null;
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
            var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
            throw new InvalidOperationException(error?.Message ?? "The request failed.");
        }
    }

    public async Task<List<MessageDto>> GetHistoryAsync(int chatId, int? before = null)
    {
        var url = $"chats/{chatId}/messages?limit=50" + (before is null ? "" : $"&before={before}");
        var page = await _http.GetFromJsonAsync<List<MessageDto>>(url) ?? [];
        foreach (var message in page)
        {
            RememberVersion(message.Version);
        }
        return page;
    }

    public Task SendAsync(int chatId, string body) => _hub.InvokeAsync("SendMessage", chatId, body);

    private async Task RegisterSipEndpointAsync()
    {
        try
        {
            await _hub.InvokeAsync("RegisterSipEndpoint", _sipPort);
            SipCallService.Log($"Registered SIP port {_sipPort}");
        }
        catch (Exception ex)
        {
            // Voice registration must not prevent chat synchronization.
            SipCallService.Log($"SIP registration failed: {ex}");
        }
    }

    public Task<Dictionary<int, string>> GetSipDestinationsAsync(int chatId)
    {
        return _hub.InvokeAsync<Dictionary<int, string>>(
            "GetSipDestinations", chatId);
    }   

    public Task EditAsync(int messageId, string body) => _hub.InvokeAsync("EditMessage", messageId, body);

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
                Apply(message);
                after = message.Version;
            }
        }
        while (changes.Count > 0);

        _syncFrom = null;
    }

    private void Apply(MessageDto message)
    {
        RememberVersion(message.Version);
        MessageChanged?.Invoke(message);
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
}
