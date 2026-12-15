using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AeroChat.Shared;

namespace AeroChat.Services;

public class ApiAuthService : IAuthService
{
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private string? _accessToken;

    private readonly string _baseUrl;

    public ApiAuthService(string host = NetworkDefaults.DefaultHost, int port = NetworkDefaults.DefaultPort)
    {
        var cleanHost = string.IsNullOrWhiteSpace(host) ? NetworkDefaults.DefaultHost : host.Trim();
        if (IPAddress.TryParse(cleanHost, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            cleanHost = $"[{ip}]";
        }

        _baseUrl = $"http://{cleanHost}:{port}";
    }

    private string BuildUrl(string endpoint) => $"{_baseUrl}/{endpoint}";

    public UserProfile? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    public string? AccessToken => _accessToken;

    public event EventHandler<UserProfile?>? AuthStateChanged;

    public async Task<bool> RegisterAsync(string username, string email, string password, CancellationToken cancellationToken = default)
    {
        var result = await RegisterWithResultAsync(username, email, password, cancellationToken);
        return result.IsSuccess;
    }

    public async Task<AuthOperationResult> RegisterWithResultAsync(
        string displayName,
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/register"),
                new { name = displayName.Trim(), mail = email.Trim(), password },
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new AuthOperationResult(true);
            }

            if (ServiceFailure(response.StatusCode) is { } failure) return failure;
            var serverMessage = await TryReadMessageAsync(response, cancellationToken);
            var message = string.IsNullOrWhiteSpace(serverMessage) ||
                          serverMessage.Equals("Registration failed.", StringComparison.OrdinalIgnoreCase)
                ? "Registration rejected by server. This email or username may already be in use."
                : serverMessage;

            return new AuthOperationResult(false, message, AuthFailureReason.RegistrationRejected);
        }
        catch (HttpRequestException)
        {
            return new AuthOperationResult(
                false,
                $"Cannot connect to server at {_baseUrl}. Make sure the server is running.",
                AuthFailureReason.NetworkUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AuthOperationResult(
                false,
                "Connection to server timed out. Please try again.",
                AuthFailureReason.Timeout);
        }
    }

    public async Task<bool> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var result = await LoginWithResultAsync(email, password, cancellationToken);
        return result.IsSuccess;
    }

    public async Task<AuthOperationResult> LoginWithResultAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var trimmedEmail = email.Trim();
            using var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/login"),
                new { mail = trimmedEmail, password },
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new AuthOperationResult(
                    false,
                    "Invalid email or password.",
                    AuthFailureReason.InvalidCredentials);
            }

            if (!response.IsSuccessStatusCode)
            {
                if (ServiceFailure(response.StatusCode) is { } failure) return failure;
                var serverMessage = await TryReadMessageAsync(response, cancellationToken);
                return new AuthOperationResult(
                    false,
                    serverMessage ?? $"Sign in failed (HTTP {(int)response.StatusCode}).",
                    AuthFailureReason.UnexpectedResponse);
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("success", out var tokenElement) ||
                tokenElement.ValueKind != JsonValueKind.String ||
                tokenElement.GetString() is not { Length: > 0 } token ||
                token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            {
                return new AuthOperationResult(
                    false,
                    "Server returned an unexpected sign-in response.",
                    AuthFailureReason.UnexpectedResponse);
            }

            _accessToken = token;
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            CurrentUser = new UserProfile
            {
                Email = trimmedEmail
            };
            AuthStateChanged?.Invoke(this, CurrentUser);
            return new AuthOperationResult(true);
        }
        catch (HttpRequestException)
        {
            return new AuthOperationResult(
                false,
                $"Cannot connect to server at {_baseUrl}. Make sure the server is running.",
                AuthFailureReason.NetworkUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AuthOperationResult(
                false,
                "Connection to server timed out. Please try again.",
                AuthFailureReason.Timeout);
        }
        catch (JsonException)
        {
            return new AuthOperationResult(
                false,
                "Server returned invalid JSON during sign in.",
                AuthFailureReason.UnexpectedResponse);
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

    private static AuthOperationResult? ServiceFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests => new(false, "Too many attempts. Please wait and try again.", AuthFailureReason.UnexpectedResponse),
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout =>
            new(false, "The server timed out. Please try again.", AuthFailureReason.Timeout),
        >= HttpStatusCode.InternalServerError =>
            new(false, "The server is temporarily unavailable. Try again later.", AuthFailureReason.UnexpectedResponse),
        _ => null
    };

    private static async Task<string?> TryReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(msg.GetString()))
            {
                return msg.GetString();
            }
        }
        catch (JsonException)
        {
            // Ignore malformed error body and fall back to status-based message.
        }

        return null;
    }
}
