using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using server.Auth.SigningKeys;

namespace AeroChat.Tests;

public sealed class SigningKeyProviderTests : IAsyncLifetime
{
    private readonly TestTimeProvider _clock = new();

    private readonly DirectoryInfo _tempDirectory = Directory.CreateTempSubdirectory("UchatTests-");

    private readonly EphemeralDataProtectionProvider _protection = new();

    private readonly JwtOptions _options = new()
    {
        Issuer = "TestIssuer",
        Audience = "TestAudience",
        AccessTokenLifetime = TimeSpan.FromMinutes(15),
        ClockSkew = TimeSpan.FromSeconds(30),
        KeyRotationInterval = TimeSpan.FromDays(30)
    };

    private SigningKeyProvider _provider = null!;
    private LocalSigningKeyStore _store = null!;

    private SigningKeyProvider CreateProvider()
    {
        return new SigningKeyProvider(_clock, _store, Options.Create(_options));
    }

    public async Task InitializeAsync()
    {
        _store = new LocalSigningKeyStore(_protection, Path.Combine(_tempDirectory.FullName, "Keys"));

        _provider = CreateProvider();

        await _provider.InitializeAsync(CancellationToken.None);
    }

    public Task DisposeAsync()
    {
        _tempDirectory.Delete(recursive: true);

        return Task.CompletedTask;
    }

    [Fact]
    public void InitialKey_UsesHS256And256Bits()
    {
        var credentials = _provider.GetSigningCredentials();

        Assert.Equal(SecurityAlgorithms.HmacSha256, credentials.Algorithm);

        Assert.Equal(256, credentials.Key.KeySize);

        Assert.False(string.IsNullOrWhiteSpace(credentials.Key.KeyId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("unknown-key")]
    public void ResolveKey_InvalidKeyId_ReturnsNull(
        string? keyId)
    {
        Assert.Null(_provider.ResolveKey(keyId));
    }

    [Fact]
    public async Task Restart_PreservesSigningKey()
    {
        var original = Assert.IsType<SymmetricSecurityKey>(_provider.GetSigningCredentials().Key);

        var restarted = CreateProvider();

        await restarted.InitializeAsync(CancellationToken.None);

        var restored = Assert.IsType<SymmetricSecurityKey>(restarted.GetSigningCredentials().Key);

        Assert.Equal(original.KeyId, restored.KeyId);
        Assert.True(original.Key.SequenceEqual(restored.Key));
    }

    [Fact]
    public async Task Rotation_BeforeDeadline_KeepsCurrentKey()
    {
        var original = _provider.GetSigningCredentials().Key;

        _clock.Advance(TimeSpan.FromDays(29));

        await _provider.RotateAsync(CancellationToken.None);

        var current = _provider.GetSigningCredentials().Key;

        Assert.Equal(original.KeyId, current.KeyId);
    }

    [Fact]
    public async Task Rotation_AfterDeadline_CreatesNewKey()
    {
        var original = Assert.IsType<SymmetricSecurityKey>(_provider.GetSigningCredentials().Key);

        _clock.Advance(_options.KeyRotationInterval);

        await _provider.RotateAsync(CancellationToken.None);

        var current = Assert.IsType<SymmetricSecurityKey>(_provider.GetSigningCredentials().Key);

        Assert.NotEqual(original.KeyId, current.KeyId);
        Assert.False(original.Key.SequenceEqual(current.Key));

        Assert.NotNull(_provider.ResolveKey(original.KeyId));
        Assert.NotNull(_provider.ResolveKey(current.KeyId));
    }

    [Fact]
    public async Task RetiredKey_AfterValidationWindow_IsRejected()
    {
        var original = _provider.GetSigningCredentials().Key;

        _clock.Advance(_options.KeyRotationInterval);

        await _provider.RotateAsync(CancellationToken.None);

        var validationWindow = _options.AccessTokenLifetime + _options.ClockSkew;

        _clock.Advance(validationWindow - TimeSpan.FromTicks(1));

        Assert.NotNull(_provider.ResolveKey(original.KeyId));

        _clock.Advance(TimeSpan.FromTicks(1));

        Assert.Null(_provider.ResolveKey(original.KeyId));
    }

    [Fact]
    public async Task RevokeActiveKey_ImmediatelyReplacesIt()
    {
        var original = _provider.GetSigningCredentials().Key;

        await _provider.RevokeAsync(original.KeyId, CancellationToken.None);

        var current = _provider.GetSigningCredentials().Key;

        Assert.NotEqual(original.KeyId, current.KeyId);

        Assert.Null(_provider.ResolveKey(original.KeyId));
        Assert.NotNull(_provider.ResolveKey(current.KeyId));
    }

    [Fact]
    public async Task RevokedKey_RemainsRevokedAfterRestart()
    {
        var original = _provider.GetSigningCredentials().Key;

        await _provider.RevokeAsync(original.KeyId, CancellationToken.None);

        var restarted = CreateProvider();

        await restarted.InitializeAsync(CancellationToken.None);

        Assert.Null(restarted.ResolveKey(original.KeyId));
    }

    [Fact]
    public async Task ConcurrentRotation_CreatesOnlyOneNewKey()
    {
        const int ConcurrentRequests = 20;

        var original = _provider.GetSigningCredentials().Key;

        _clock.Advance(_options.KeyRotationInterval);

        var tasks = Enumerable.Range(0, ConcurrentRequests).Select(_ => _provider.RotateAsync(CancellationToken.None));

        await Task.WhenAll(tasks);

        var keys = await _store.LoadAsync(CancellationToken.None);

        Assert.Equal(2, keys.Count);

        var activeKey = Assert.Single(keys, key => key.Status == SigningKeyStatus.Active);

        var retiredKey = Assert.Single(keys, key => key.Status == SigningKeyStatus.Retired);

        Assert.Equal(original.KeyId, retiredKey.KeyId);
        Assert.NotEqual(original.KeyId, activeKey.KeyId);

        Assert.Equal(activeKey.KeyId, _provider.GetSigningCredentials().Key.KeyId);
    }

    [Fact]
    public async Task Cleanup_RemovesExpiredRetiredKeys()
    {
        var original = _provider.GetSigningCredentials().Key;

        _clock.Advance(_options.KeyRotationInterval);

        await _provider.RotateAsync(CancellationToken.None);

        _clock.Advance(_options.AccessTokenLifetime + _options.ClockSkew);

        await _provider.CleanupAsync(CancellationToken.None);

        var keys = await _store.LoadAsync(CancellationToken.None);

        var remainingKey = Assert.Single(keys);

        Assert.Equal(SigningKeyStatus.Active, remainingKey.Status);

        Assert.NotEqual(original.KeyId, remainingKey.KeyId);

        Assert.Null(_provider.ResolveKey(original.KeyId));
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