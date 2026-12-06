using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
namespace AeroChat.Services;

public class ApiAuthService : IAuthService
{
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private string? _accessToken;

    public ApiAuthService(string host = "127.0.0.1", int port = 5050)
    {
        SetServer(host, port);
    }

    public UserProfile? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    public string ServerHost { get; private set; } = "127.0.0.1";

    public int ServerPort { get; private set; } = 5050;

    public event EventHandler<UserProfile?>? AuthStateChanged;

    public void SetServer(string host, int port)
    {
        ServerHost = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        ServerPort = port;
    }

    private string BuildUrl(string endpoint) => $"http://{ServerHost}:{ServerPort}/{endpoint}";

    public async Task<bool> RegisterAsync(string username, string email, string password, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/register"),
                new { name = username, mail = email, password },
                cancellationToken);

            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<bool> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/login"),
                new { mail = email, password },
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            _accessToken = json.RootElement.GetProperty("success").GetString();
            _httpClient.DefaultRequestHeaders.Authorization = string.IsNullOrEmpty(_accessToken)
                ? null
                : new AuthenticationHeaderValue("Bearer", _accessToken);

            CurrentUser = new UserProfile { Email = email };
            AuthStateChanged?.Invoke(this, CurrentUser);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        _accessToken = null;
        _httpClient.DefaultRequestHeaders.Authorization = null;
        CurrentUser = null;
        AuthStateChanged?.Invoke(this, null);
        return Task.CompletedTask;
    }
}