using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using server.Auth;
using server.Auth.SigningKeys;

namespace AeroChat.Tests;

public sealed class JwtTokenServiceTests : IAsyncLifetime
{
    private const int UserId = 42;
    private readonly DirectoryInfo _tempDirectory = Directory.CreateTempSubdirectory("UchatJwtTests-");
    private readonly JwtSecurityTokenHandler _handler = new();
    private JwtTokenService _service = null!;
    private SigningKeyProvider _keyProvider = null!;
    private readonly JwtOptions _options = new()
    {
        Issuer = "TestIssuer",
        Audience = "TestAudience",
        AccessTokenLifetime = TimeSpan.FromMinutes(15),
        ClockSkew = TimeSpan.FromSeconds(30),
        KeyRotationInterval = TimeSpan.FromDays(30)
    };

    public async Task InitializeAsync()
    {
        var store = new LocalSigningKeyStore(new EphemeralDataProtectionProvider(), Path.Combine(_tempDirectory.FullName, "Keys"));

        var options = Options.Create(_options);

        _keyProvider = new SigningKeyProvider(TimeProvider.System, store, options);

        await _keyProvider.InitializeAsync(CancellationToken.None);

        _service = new JwtTokenService(_keyProvider, TimeProvider.System, options);
    }

    public Task DisposeAsync()
    {
        _tempDirectory.Delete(recursive: true);

        return Task.CompletedTask;
    }

    [Fact]
    public void CreateAccessToken_ContainsCorrectClaims()
    {
        var deviceId = Guid.NewGuid();

        var result = _service.CreateAccessToken(UserId, deviceId);

        var jwt = _handler.ReadJwtToken(result.AccessToken);

        Assert.Equal(UserId.ToString(), jwt.Subject);
        Assert.Equal(_options.Issuer, jwt.Issuer);
        Assert.Equal(_options.Audience, Assert.Single(jwt.Audiences));

        Assert.Contains(jwt.Claims, claim => claim.Type == "device_id" && claim.Value == deviceId.ToString());

        Assert.False(string.IsNullOrWhiteSpace(jwt.Id));
    }

    [Fact]
    public void CreateAccessToken_UsesHS256()
    {
        var result = _service.CreateAccessToken(
            UserId,
            Guid.NewGuid());

        var jwt = _handler.ReadJwtToken(result.AccessToken);

        Assert.Equal(SecurityAlgorithms.HmacSha256, jwt.Header.Alg);
    }

    [Fact]
    public void CreateAccessToken_ContainsActiveKeyId()
    {
        var result = _service.CreateAccessToken(UserId, Guid.NewGuid());

        var jwt = _handler.ReadJwtToken(result.AccessToken);

        var activeKey = _keyProvider.GetSigningCredentials().Key;

        Assert.Equal(activeKey.KeyId, jwt.Header.Kid);
    }

    [Fact]
    public void CreateAccessToken_HasCorrectLifetime()
    {
        var result = _service.CreateAccessToken(UserId, Guid.NewGuid());

        var jwt = _handler.ReadJwtToken(result.AccessToken);

        Assert.Equal(_options.AccessTokenLifetime, jwt.ValidTo - jwt.ValidFrom);

        Assert.Equal(result.ExpiresAtUtc, jwt.ValidTo);
    }

    [Fact]
    public void CreateAccessToken_GeneratesUniqueTokenIds()
    {
        var deviceId = Guid.NewGuid();

        var first = _service.CreateAccessToken(UserId, deviceId);
        var second = _service.CreateAccessToken(UserId, deviceId);

        var firstJwt = _handler.ReadJwtToken(first.AccessToken);
        var secondJwt = _handler.ReadJwtToken(second.AccessToken);

        Assert.NotEqual(firstJwt.Id, secondJwt.Id);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
    }

    [Fact]
    public void CreateAccessToken_HasValidSignature()
    {
        var result = _service.CreateAccessToken(UserId, Guid.NewGuid());

        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _keyProvider.GetSigningCredentials().Key,

            ValidateIssuer = true,
            ValidIssuer = _options.Issuer,

            ValidateAudience = true,
            ValidAudience = _options.Audience,

            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,

            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = _options.ClockSkew
        };

        var principal = _handler.ValidateToken(result.AccessToken, parameters, out var validatedToken);

        Assert.NotNull(validatedToken);
        Assert.True(principal.Identity?.IsAuthenticated == true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void CreateAccessToken_InvalidUserId_Throws(int userId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _service.CreateAccessToken(userId, Guid.NewGuid()));
    }

    [Fact]
    public void CreateAccessToken_EmptyDeviceId_Throws()
    {
        Assert.Throws<ArgumentException>(() => _service.CreateAccessToken(UserId, Guid.Empty));
    }

}