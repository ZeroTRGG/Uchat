using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AeroChat.Shared.Auth;

namespace AeroChat.Tests;


public sealed class IntegrationTests : IDisposable
{
    private readonly HttpClient _client = new()
    {
        BaseAddress = new Uri("https://localhost:5193/"),
        Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly string _email = $"{Guid.NewGuid():N}@example.com";
    private readonly string _username = $"User{Guid.NewGuid():N}"[..20];
    private const string Password = "TestPassword123!";

    public void Dispose()
    {
        _client.Dispose();
    }

    private async Task RegisterAsync()
    {
        var request = new RegisterRequest
        {
            Name = _username,
            Mail = _email,
            Password = Password
        };

        using var response = await _client.PostAsJsonAsync("auth/register", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<TokenResponse> LoginAsync()
    {
        await RegisterAsync();

        var request = new LoginRequest
        {
            Mail = _email,
            Password = Password,
            DeviceId = Guid.NewGuid()
        };

        using var response = await _client.PostAsJsonAsync("auth/login", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>();

        Assert.NotNull(tokens);
        Assert.True(response.Headers.CacheControl?.NoStore == true);

        return tokens;
    }

    private async Task<HttpStatusCode> GetHelloAsync(
        string? accessToken = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "hello");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        using var response = await _client.SendAsync(request);

        return response.StatusCode;
    }

    private Task<HttpResponseMessage> RefreshAsync(string token)
    {
        return _client.PostAsJsonAsync(
            "auth/refresh",
            new RefreshTokenRequest
            {
                RefreshToken = token
            });
    }

    [Fact]
    public async Task RegisterAndLogin_ReturnsTokenPair()
    {
        var tokens = await LoginAsync();

        Assert.False(string.IsNullOrWhiteSpace(tokens.AccessToken));

        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));

        Assert.True(tokens.AccessTokenExpiresAtUtc > DateTime.UtcNow);
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsUnauthorized()
    {
        await RegisterAsync();

        var request = new LoginRequest
        {
            Mail = _email,
            Password = "WrongPassword",
            DeviceId = Guid.NewGuid()
        };

        using var response = await _client.PostAsJsonAsync("auth/login", request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_UnknownEmail_ReturnsUnauthorized()
    {
        var request = new LoginRequest
        {
            Mail = _email,
            Password = Password,
            DeviceId = Guid.NewGuid()
        };

        using var response = await _client.PostAsJsonAsync("auth/login", request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Jwt_ValidToken_ReturnsOk()
    {
        var tokens = await LoginAsync();

        var handler = new JwtSecurityTokenHandler();

        var jwt = handler.ReadJwtToken(tokens.AccessToken);

        Assert.False(string.IsNullOrWhiteSpace(jwt.Subject));
        Assert.False(string.IsNullOrWhiteSpace(jwt.Header.Kid));

        var status = await GetHelloAsync(tokens.AccessToken);

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Jwt_MissingToken_ReturnsUnauthorized()
    {
        var status = await GetHelloAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task Jwt_InvalidToken_ReturnsUnauthorized()
    {
        var status = await GetHelloAsync("invalid-token");

        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task Jwt_ExpiredToken_ReturnsUnauthorized()
    {
        var tokens = await LoginAsync();

        Assert.Equal(HttpStatusCode.OK, await GetHelloAsync(tokens.AccessToken));

        var remainingLifetime = tokens.AccessTokenExpiresAtUtc - DateTime.UtcNow;

        Assert.True(remainingLifetime <= TimeSpan.FromSeconds(20), "Start the test server with a short JWT lifetime.");

        await Task.Delay(remainingLifetime > TimeSpan.Zero ? remainingLifetime + TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(1));

        var status = await GetHelloAsync(tokens.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task Refresh_ValidToken_ReturnsNewTokenPair()
    {
        var original = await LoginAsync();

        using var response = await RefreshAsync(original.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rotated = await response.Content.ReadFromJsonAsync<TokenResponse>();

        Assert.NotNull(rotated);

        Assert.NotEqual(original.AccessToken, rotated.AccessToken);

        Assert.NotEqual(original.RefreshToken, rotated.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, await GetHelloAsync(rotated.AccessToken));
    }

    [Fact]
    public async Task Refresh_ReusedToken_RevokesFamily()
    {
        var original = await LoginAsync();

        using var first = await RefreshAsync(original.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var rotated = await first.Content.ReadFromJsonAsync<TokenResponse>();

        Assert.NotNull(rotated);

        using var replay = await RefreshAsync(original.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        using var next = await RefreshAsync(rotated.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesRefreshToken()
    {
        var tokens = await LoginAsync();

        using var logout = await _client.PostAsJsonAsync("auth/logout",
            new RefreshTokenRequest
            {
                RefreshToken = tokens.RefreshToken
            });

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using var refresh = await RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        Assert.Equal(HttpStatusCode.OK, await GetHelloAsync(tokens.AccessToken));
    }
}
