using System.Security.Cryptography;
using AeroChat.Shared.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using server.Auth;
using server.Auth.SigningKeys;
using server.Datainfo;

namespace AeroChat.Tests;

public sealed class RefreshTokenServiceTests : IAsyncLifetime
{
    private readonly DirectoryInfo _tempDirectory = Directory.CreateTempSubdirectory("UchatRefreshTests-");
    private readonly TestTimeProvider _clock = new();
    private readonly Guid _deviceId = Guid.NewGuid();
    private DbContextOptions<ApplicationDbContext> _dbOptions = null!;
    private JwtTokenService _jwtService = null!;
    private int _userId;

    public async Task InitializeAsync()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_tempDirectory.FullName, "test.db"),
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 15
        }.ToString();

        _dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connectionString).Options;

        await using var context = CreateContext();

        await context.Database.MigrateAsync();

        var account = new user
        {
            Email = "test@example.com",
            Username = "TestUser",
            PasswordHash = "UnusedInRefreshTests",
            RegistredAt = _clock.GetUtcNow().UtcDateTime
        };

        context.users.Add(account);

        await context.SaveChangesAsync();

        _userId = account.Id;

        var options = Options.Create(new JwtOptions
        {
            Issuer = "TestIssuer",
            Audience = "TestAudience",
            AccessTokenLifetime = TimeSpan.FromMinutes(15),
            ClockSkew = TimeSpan.FromSeconds(30),
            KeyRotationInterval = TimeSpan.FromDays(30)
        });

        var store = new LocalSigningKeyStore(
            new EphemeralDataProtectionProvider(),
            Path.Combine(_tempDirectory.FullName, "Keys")
        );

        var provider = new SigningKeyProvider(_clock, store, options);

        await provider.InitializeAsync(CancellationToken.None);

        _jwtService = new JwtTokenService(provider, _clock, options);
    }

    public Task DisposeAsync()
    {
        _tempDirectory.Delete(recursive: true);

        return Task.CompletedTask;
    }

    private ApplicationDbContext CreateContext()
    {
        return new ApplicationDbContext(_dbOptions);
    }

    private RefreshTokenService CreateService(ApplicationDbContext context)
    {
        return new RefreshTokenService(_clock, context, _jwtService);
    }

    private async Task<(RefreshToken Entity, string ClientToken)>
        CreateTokenAsync(Guid? deviceId = null)
    {
        await using var context = CreateContext();

        var service = CreateService(context);

        var token = service.CreateInitialToken(_userId, deviceId ?? _deviceId);

        context.RefreshTokens.Add(token.Entity);

        await context.SaveChangesAsync();

        return token;
    }

    private async Task<TokenResponse?> RotateAsync(string token)
    {
        await using var context = CreateContext();

        return await CreateService(context).RotateAsync(token, CancellationToken.None);
    }

    [Fact]
    public async Task CreateToken_StoresOnlySha256Hash()
    {
        var token = await CreateTokenAsync();

        var rawBytes = WebEncoders.Base64UrlDecode(token.ClientToken);

        var expectedHash = SHA256.HashData(rawBytes);

        await using var context = CreateContext();

        var stored = await context.RefreshTokens.SingleAsync();

        Assert.Equal(32, rawBytes.Length);
        Assert.Equal(32, stored.TokenHash.Length);
        Assert.Equal(expectedHash, stored.TokenHash);
        Assert.False(rawBytes.SequenceEqual(stored.TokenHash));
    }

    [Fact]
    public async Task CreateToken_HasCorrectLifetime()
    {
        var token = await CreateTokenAsync();

        Assert.Equal(TimeSpan.FromDays(30), token.Entity.ExpiredAt - token.Entity.CreatedAt);

        Assert.Equal(TimeSpan.FromDays(90), token.Entity.FamilyExpiredAt - token.Entity.CreatedAt);
    }

    [Fact]
    public async Task CreateToken_GeneratesIndependentFamilies()
    {
        var first = await CreateTokenAsync();
        var second = await CreateTokenAsync();

        Assert.NotEqual(first.ClientToken, second.ClientToken);

        Assert.NotEqual(first.Entity.FamilyId, second.Entity.FamilyId);
    }

    [Fact]
    public void CreateToken_EmptyDeviceId_Throws()
    {
        using var context = CreateContext();

        var service = CreateService(context);

        Assert.Throws<ArgumentException>(() => service.CreateInitialToken(_userId, Guid.Empty));
    }

    [Fact]
    public async Task Rotate_ValidToken_ReturnsNewTokenPair()
    {
        var original = await CreateTokenAsync();

        var result = await RotateAsync(original.ClientToken);

        Assert.NotNull(result);

        Assert.NotEqual(original.ClientToken, result.RefreshToken);

        Assert.False(string.IsNullOrWhiteSpace(result.AccessToken));

        await using var context = CreateContext();

        var tokens = await context.RefreshTokens.OrderBy(token => token.Id).ToListAsync();

        Assert.Equal(2, tokens.Count);

        Assert.NotNull(tokens[0].RotatedAt);
        Assert.Null(tokens[1].RotatedAt);
        Assert.Null(tokens[1].RevokedAt);

        Assert.Equal(tokens[0].FamilyId, tokens[1].FamilyId);
        Assert.Equal(tokens[0].DeviceId, tokens[1].DeviceId);
        Assert.Equal(tokens[0].UserId, tokens[1].UserId);

        Assert.Equal(tokens[0].FamilyExpiredAt, tokens[1].FamilyExpiredAt);
    }

    [Fact]
    public async Task Rotate_ExpiredToken_ReturnsNull()
    {
        var token = await CreateTokenAsync();

        _clock.Advance(TimeSpan.FromDays(30));

        var result = await RotateAsync(token.ClientToken);

        Assert.Null(result);

        await using var context = CreateContext();

        Assert.Equal(1, await context.RefreshTokens.CountAsync());
    }

    [Fact]
    public async Task Rotate_FamilyLifetime_CannotBeExtended()
    {
        var initial = await CreateTokenAsync();

        var currentToken = initial.ClientToken;

        for (var i = 0; i < 3; i++)
        {
            _clock.Advance(TimeSpan.FromDays(29));

            var result = await RotateAsync(currentToken);

            Assert.NotNull(result);

            currentToken = result.RefreshToken;
        }

        await using var context = CreateContext();

        var active = await context.RefreshTokens.SingleAsync(
            token => token.RotatedAt == null && token.RevokedAt == null);

        Assert.Equal(initial.Entity.FamilyExpiredAt, active.ExpiredAt);

        _clock.Advance(TimeSpan.FromDays(3));

        Assert.Null(await RotateAsync(currentToken));
    }

    [Fact]
    public async Task Rotate_ReusedToken_RevokesEntireFamily()
    {
        var original = await CreateTokenAsync();

        var rotated = await RotateAsync(original.ClientToken);

        Assert.NotNull(rotated);

        var replay = await RotateAsync(original.ClientToken);

        Assert.Null(replay);

        var next = await RotateAsync(rotated.RefreshToken);

        Assert.Null(next);

        await using var context = CreateContext();

        var family = await context.RefreshTokens.Where(token => token.FamilyId == original.Entity.FamilyId).ToListAsync();

        Assert.Equal(2, family.Count);

        Assert.All(family, token => Assert.NotNull(token.RevokedAt));
    }

    [Fact]
    public async Task Reuse_DoesNotRevokeOtherFamilies()
    {
        var first = await CreateTokenAsync();

        var second = await CreateTokenAsync(Guid.NewGuid());

        Assert.NotNull(await RotateAsync(first.ClientToken));

        Assert.Null(await RotateAsync(first.ClientToken));

        Assert.NotNull(await RotateAsync(second.ClientToken));
    }

    [Fact]
    public async Task Logout_RevokesRefreshToken()
    {
        var token = await CreateTokenAsync();

        await using var context = CreateContext();

        await CreateService(context).LogoutAsync(token.ClientToken, CancellationToken.None);

        Assert.Null(await RotateAsync(token.ClientToken));

        var stored = await context.RefreshTokens.AsNoTracking().SingleAsync();

        Assert.NotNull(stored.RevokedAt);
    }

    [Fact]
    public async Task Logout_IsIdempotent()
    {
        var token = await CreateTokenAsync();

        await using var context = CreateContext();

        var service = CreateService(context);

        await service.LogoutAsync(token.ClientToken, CancellationToken.None);

        await service.LogoutAsync(token.ClientToken, CancellationToken.None);

        Assert.Null(await RotateAsync(token.ClientToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid-token")]
    [InlineData("123456")]
    public async Task Rotate_InvalidToken_ReturnsNull(string token)
    {
        Assert.Null(await RotateAsync(token));
    }

    [Fact]
    public async Task Rotate_UnknownValidFormat_ReturnsNull()
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        Assert.Null(await RotateAsync(token));
    }

    [Fact]
    public async Task ConcurrentRotation_OnlyOneRequestSucceeds()
    {
        var original = await CreateTokenAsync();

        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<TokenResponse?> RunAsync()
        {
            await start.Task;

            return await RotateAsync(original.ClientToken);
        }

        var first = Task.Run(RunAsync);
        var second = Task.Run(RunAsync);

        start.SetResult(true);

        var results = await Task.WhenAll(first, second);

        var successful = Assert.Single(results, result => result is not null);

        Assert.Single(results, result => result is null);

        Assert.NotNull(successful);

        await using var context = CreateContext();

        var tokens = await context.RefreshTokens.ToListAsync();

        Assert.Equal(2, tokens.Count);

        Assert.All(tokens, token => Assert.NotNull(token.RevokedAt));

        Assert.Null(await RotateAsync(successful.RefreshToken));
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration)
        {
            _now = _now.Add(duration);
        }
    }
}