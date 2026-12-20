using System.Net.Http.Json;
using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using AeroChat.Shared;
using AeroChat.Shared.Auth;
using Latchkey;

namespace AeroChat.Services;

public class ApiAuthService : IAuthService
{
    private TokenResponse? _tokens;
    private Guid _deviceId;
    private string? _accountEmail;
    private bool _rememberMe;

    private readonly HttpClient _httpClient = new(
     new HttpClientHandler
     {
         AllowAutoRedirect = false
     })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly string _baseUrl;
    private readonly SecureTokenStore _tokenStore = new();
    private static readonly TimeSpan RefreshThreshold = TimeSpan.FromMinutes(1);


    public ApiAuthService(string host = NetworkDefaults.DefaultHost, int port = NetworkDefaults.DefaultPort)
    {
        var cleanHost = string.IsNullOrWhiteSpace(host) ? NetworkDefaults.DefaultHost : host.Trim();
        if (IPAddress.TryParse(cleanHost, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            cleanHost = $"[{ip}]";
        }

        _baseUrl = $"https://{cleanHost}:{port}";
    }

    private string BuildUrl(string endpoint) => $"{_baseUrl}/{endpoint}";

    public UserProfile? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    public string ServerAddress => _baseUrl;

    public Guid DeviceId => _deviceId;

    public event EventHandler<UserProfile?>? AuthStateChanged;

    public async Task<AuthOperationResult> RegisterAsync(
        string displayName,
        string email,
        string password,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var request = new RegisterRequest
            {
                Name = displayName.Trim(),
                Mail = email.Trim(),
                Password = password
            };

            using var response = await _httpClient.PostAsJsonAsync(BuildUrl("auth/register"), request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new AuthOperationResult(true);
            }

            if (ServiceFailure(response.StatusCode) is { } failure)
            {
                return failure;
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var serverMessage = await TryReadMessageAsync(
                    response,
                    cancellationToken);

                var message = string.IsNullOrWhiteSpace(serverMessage) ||
                    serverMessage.Equals("Registration failed.", StringComparison.OrdinalIgnoreCase)
                    ? "Registration rejected. This email or username may already be in use."
                    : serverMessage;

                return new AuthOperationResult(
                    false,
                    message,
                    AuthFailureReason.RegistrationRejected);
            }

            return new AuthOperationResult(
                false,
                "Unexpected server response.",
                AuthFailureReason.UnexpectedResponse);
        }
        catch (HttpRequestException)
        {
            return new AuthOperationResult(false, "Cannot connect to the server.", AuthFailureReason.NetworkUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AuthOperationResult(false, "Connection timed out.", AuthFailureReason.Timeout);
        }
    }

    public async Task<AuthOperationResult> LoginAsync(string email, string password, bool rememberMe = false, CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            var deviceId = await DeviceIdentity.GetOrCreateAsync(
                _baseUrl,
                email,
                cancellationToken
            );

            var request = new LoginRequest
            {
                Mail = email,
                Password = password,
                DeviceId = deviceId
            };

            using var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/login"),
                request,
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new AuthOperationResult(false, "Invalid email or password.", AuthFailureReason.InvalidCredentials);
            }

            if (!response.IsSuccessStatusCode)
            {
                if (ServiceFailure(response.StatusCode) is { } failure)
                {
                    return failure;
                }

                var serverMessage = await TryReadMessageAsync(response, cancellationToken);

                return new AuthOperationResult(false, serverMessage ?? $"Sign in failed (HTTP {(int)response.StatusCode}).", AuthFailureReason.UnexpectedResponse);
            }

            var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);

            if (tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken) || string.IsNullOrWhiteSpace(tokens.RefreshToken))
            {
                return new AuthOperationResult(false, "Invalid token response.", AuthFailureReason.UnexpectedResponse);
            }

            if (rememberMe)
            {
                await _tokenStore.SaveAsync(_baseUrl, deviceId, tokens.RefreshToken, cancellationToken);

                await _tokenStore.SaveLastAccountAsync(_baseUrl, email, cancellationToken);
            }
            else
            {
                await _tokenStore.DeleteAsync(_baseUrl, deviceId, cancellationToken);

                await _tokenStore.DeleteLastAccountAsync(_baseUrl, cancellationToken);
            }

            _rememberMe = rememberMe;
            _deviceId = deviceId;
            _accountEmail = email;
            _tokens = tokens;


            CurrentUser = new UserProfile
            {
                Email = email
            };

            AuthStateChanged?.Invoke(this, CurrentUser);

            return new AuthOperationResult(true);
        }
        catch (HttpRequestException)
        {
            return new AuthOperationResult(false, "Cannot connect to the server.", AuthFailureReason.NetworkUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AuthOperationResult(false, "Connection timed out.", AuthFailureReason.Timeout);
        }
        catch (JsonException)
        {
            return new AuthOperationResult(false, "Invalid server response.", AuthFailureReason.UnexpectedResponse);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or LatchkeyException
            or InvalidDataException
        )
        {
            return new AuthOperationResult(false, "Cannot access local credential storage.", AuthFailureReason.LocalStorageUnavailable);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            if (_tokens is not null)
            {
                var request = new RefreshTokenRequest
                {
                    RefreshToken = _tokens.RefreshToken
                };

                using var response = await _httpClient.PostAsJsonAsync(
                    BuildUrl("auth/logout"),
                    request,
                    cancellationToken
                );

                response.EnsureSuccessStatusCode();
            }
        }
        finally
        {
            try
            {
                await ClearLocalAuthAsync();
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }

    public async Task<string?> GetAccessTokenAsync(
    CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            if (_tokens is null)
            {
                return null;
            }

            var now = DateTime.UtcNow;

            if (_tokens.AccessTokenExpiresAtUtc > now.Add(RefreshThreshold))
            {
                return _tokens.AccessToken;
            }

            return await RefreshAsync(_tokens.RefreshToken, cancellationToken);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<string?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {

        var request = new RefreshTokenRequest
        {
            RefreshToken = refreshToken
        };

        cancellationToken.ThrowIfCancellationRequested();

        var clearAuth = true;

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                BuildUrl("auth/refresh"),
                request,
                cancellationToken
            );

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);

            if (tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken) || string.IsNullOrWhiteSpace(tokens.RefreshToken) || tokens.AccessTokenExpiresAtUtc <= DateTime.UtcNow)
            {
                return null;
            }

            if (_rememberMe)
            {
                await _tokenStore.SaveAsync(_baseUrl, _deviceId, tokens.RefreshToken, CancellationToken.None);
            }

            _tokens = tokens;
            clearAuth = false;

            return tokens.AccessToken;
        }
        catch (HttpRequestException exception) when (exception.InnerException is SocketException
        {
            SocketErrorCode: SocketError.ConnectionRefused
        })
        {
            clearAuth = false;
            return null;
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.SecureConnectionError
        )
        {
            clearAuth = false;
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or JsonException
            or LatchkeyException
            or IOException
            or UnauthorizedAccessException
        )
        {
            return null;
        }
        finally
        {
            if (clearAuth)
            {
                await ClearLocalAuthAsync();
            }
        }
    }

    private async Task ClearLocalAuthAsync()
    {
        var deviceId = _deviceId;
        var email = _accountEmail;

        _tokens = null;
        _deviceId = Guid.Empty;
        _accountEmail = null;
        _rememberMe = false;
        CurrentUser = null;

        try
        {
            if (deviceId != Guid.Empty)
            {
                await _tokenStore.DeleteAsync(
                    _baseUrl,
                    deviceId,
                    CancellationToken.None);
            }

            var lastAccount = await _tokenStore.LoadLastAccountAsync(
                _baseUrl,
                CancellationToken.None);

            if (email is not null &&
                string.Equals(
                    email,
                    lastAccount,
                    StringComparison.OrdinalIgnoreCase))
            {
                await _tokenStore.DeleteLastAccountAsync(
                    _baseUrl,
                    CancellationToken.None);
            }
        }
        finally
        {
            AuthStateChanged?.Invoke(this, null);
        }
    }

    public async Task<bool> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            if (IsAuthenticated)
            {
                return true;
            }

            var email = await _tokenStore.LoadLastAccountAsync(
                _baseUrl,
                cancellationToken);

            if (string.IsNullOrWhiteSpace(email))
            {
                return false;
            }

            var deviceId = await DeviceIdentity.GetOrCreateAsync(
                _baseUrl,
                email,
                cancellationToken);

            var refreshToken = await _tokenStore.LoadAsync(
                _baseUrl,
                deviceId,
                cancellationToken);

            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return false;
            }

            _deviceId = deviceId;
            _accountEmail = email;
            _rememberMe = true;

            var accessToken = await RefreshAsync(
                refreshToken,
                cancellationToken);

            if (accessToken is null)
            {
                return false;
            }

            CurrentUser = new UserProfile
            {
                Email = email
            };

            AuthStateChanged?.Invoke(this, CurrentUser);

            return true;
        }
        catch (LatchkeyException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static AuthOperationResult? ServiceFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests =>
            new(false, "Too many attempts. Please wait and try again.",
                AuthFailureReason.UnexpectedResponse),

        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout =>
            new(false, "The server timed out. Please try again.",
                AuthFailureReason.Timeout),

        _ when (int)status >= (int)HttpStatusCode.InternalServerError =>
            new(false, "The server is temporarily unavailable. Try again later.",
                AuthFailureReason.UnexpectedResponse),

        _ => null
    };

    private static async Task<string?> TryReadMessageAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            using var document = JsonDocument.Parse(raw);

            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(message.GetString()))
            {
                return message.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }
}
