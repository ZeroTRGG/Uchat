using AeroChat.Shared.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using server.Auth;
using server.Auth.SigningKeys;

namespace AeroChat.Tests;

public sealed class AuthServiceTests : IAsyncLifetime
{
    private const string TestEmail = "test@example.com";
    private const string TestUsername = "TestUser";
    private const string TestPassword = "TestPassword123!";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DirectoryInfo _tempDirectory = Directory.CreateTempSubdirectory("UchatAuthTests-");
    private ApplicationDbContext _context = null!;
    private AuthService _service = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();

        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options;

        _context = new ApplicationDbContext(dbOptions);

        await _context.Database.EnsureCreatedAsync();

        var jwtOptions = Options.Create(new JwtOptions
        {
            Issuer = "TestIssuer",
            Audience = "TestAudience",
            AccessTokenLifetime = TimeSpan.FromMinutes(15),
            ClockSkew = TimeSpan.FromSeconds(30),
            KeyRotationInterval = TimeSpan.FromDays(30)
        });

        var store = new LocalSigningKeyStore(new EphemeralDataProtectionProvider(), Path.Combine(_tempDirectory.FullName, "Keys"));

        var keyProvider = new SigningKeyProvider(TimeProvider.System, store, jwtOptions);

        await keyProvider.InitializeAsync(CancellationToken.None);

        var jwtService = new JwtTokenService(keyProvider, TimeProvider.System, jwtOptions);

        var refreshService = new RefreshTokenService(TimeProvider.System, _context, jwtService);

        _service = new AuthService(_context, jwtService, refreshService, TimeProvider.System);
    }

    public async Task DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        await _connection.DisposeAsync();

        _tempDirectory.Delete(recursive: true);
    }

    private static RegisterRequest CreateRegisterRequest(string name = TestUsername, string email = TestEmail, string password = TestPassword)
    {
        return new RegisterRequest
        {
            Name = name,
            Mail = email,
            Password = password
        };
    }

    private static LoginRequest CreateLoginRequest(string email = TestEmail, string password = TestPassword)
    {
        return new LoginRequest
        {
            Mail = email,
            Password = password,
            DeviceId = Guid.NewGuid()
        };
    }

    [Fact]
    public async Task Register_ValidRequest_CreatesUser()
    {
        var result = await _service.RegisterAsync(CreateRegisterRequest());

        Assert.True(result);

        var user = await _context.users.SingleAsync();

        Assert.Equal(TestEmail, user.Email);
        Assert.Equal(TestUsername, user.Username);
    }

    [Fact]
    public async Task Register_DuplicateEmail_RejectsSecondUser()
    {
        var first = await _service.RegisterAsync(CreateRegisterRequest());

        var second = await _service.RegisterAsync(CreateRegisterRequest(name: "AnotherUser", password: "AnotherPassword123!"));

        Assert.True(first);
        Assert.False(second);

        var user = await _context.users.SingleAsync();

        Assert.Equal(TestUsername, user.Username);

        Assert.True(BCrypt.Net.BCrypt.Verify(TestPassword, user.PasswordHash));
    }

    [Fact]
    public async Task Register_DuplicateUsername_ReturnsFalse()
    {
        Assert.True(await _service.RegisterAsync(CreateRegisterRequest()));

        var result = await _service.RegisterAsync(CreateRegisterRequest(email: "another@example.com"));

        Assert.False(result);
        Assert.Equal(1, await _context.users.CountAsync());
    }

    [Fact]
    public async Task Register_EmailIsNormalized()
    {
        var result = await _service.RegisterAsync(CreateRegisterRequest(email: "  TEST@EXAMPLE.COM  "));

        Assert.True(result);

        var user = await _context.users.SingleAsync();

        Assert.Equal(TestEmail, user.Email);
    }

    [Theory]
    [InlineData("", TestEmail, TestPassword)]
    [InlineData(" ", TestEmail, TestPassword)]
    [InlineData(TestUsername, "", TestPassword)]
    [InlineData(TestUsername, "wrong-email", TestPassword)]
    [InlineData(TestUsername, TestEmail, "")]
    [InlineData(TestUsername, TestEmail, "12")]
    public async Task Register_InvalidInput_ReturnsFalse(string name, string email, string password)
    {
        var result = await _service.RegisterAsync(CreateRegisterRequest(name, email, password));

        Assert.False(result);

        Assert.False(await _context.users.AnyAsync());
    }

    [Fact]
    public async Task Register_StoresPasswordHash()
    {
        await _service.RegisterAsync(CreateRegisterRequest());

        var user = await _context.users.SingleAsync();

        Assert.NotEqual(TestPassword, user.PasswordHash);

        Assert.True(BCrypt.Net.BCrypt.Verify(TestPassword, user.PasswordHash));

        Assert.False(BCrypt.Net.BCrypt.Verify("WrongPassword", user.PasswordHash));
    }

    [Fact]
    public async Task Login_ValidCredentials_ReturnsTokenPair()
    {
        await _service.RegisterAsync(CreateRegisterRequest());

        var request = CreateLoginRequest();

        var result = await _service.LoginAsync(request);

        Assert.NotNull(result);

        Assert.False(string.IsNullOrWhiteSpace(result.AccessToken));

        Assert.False(string.IsNullOrWhiteSpace(result.RefreshToken));

        Assert.True(result.AccessTokenExpiresAtUtc > DateTime.UtcNow);

        var refreshToken = await _context.RefreshTokens.SingleAsync();

        Assert.Equal(request.DeviceId, refreshToken.DeviceId);

        Assert.Equal(32, refreshToken.TokenHash.Length);
    }

    [Fact]
    public async Task Login_UpdatesLastSeenAt()
    {
        await _service.RegisterAsync(CreateRegisterRequest());

        var beforeLogin = DateTime.UtcNow;

        var result = await _service.LoginAsync(CreateLoginRequest());

        Assert.NotNull(result);

        var user = await _context.users.AsNoTracking().SingleAsync();

        Assert.True(user.LastSeenAt >= beforeLogin);
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsNull()
    {
        await _service.RegisterAsync(CreateRegisterRequest());

        var result = await _service.LoginAsync(CreateLoginRequest(password: "WrongPassword"));

        Assert.Null(result);

        Assert.False(await _context.RefreshTokens.AnyAsync());
    }

    [Fact]
    public async Task Login_UnknownEmail_ReturnsNull()
    {
        var result = await _service.LoginAsync(CreateLoginRequest());

        Assert.Null(result);

        Assert.False(await _context.RefreshTokens.AnyAsync());
    }

    [Fact]
    public async Task Login_EmptyDeviceId_ReturnsNull()
    {
        await _service.RegisterAsync(CreateRegisterRequest());

        var request = new LoginRequest
        {
            Mail = TestEmail,
            Password = TestPassword,
            DeviceId = Guid.Empty
        };

        var result = await _service.LoginAsync(request);

        Assert.Null(result);

        Assert.False(await _context.RefreshTokens.AnyAsync());
    }
}