using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using server.Auth.SigningKeys;

namespace server.Auth;

internal sealed class JwtTokenService(
    SigningKeyProvider keyProvider,
    TimeProvider timeProvider,
    IOptions<JwtOptions> options)
{
    private const string DeviceIdClaim = "device_id";

    public (string AccessToken, DateTime ExpiresAtUtc) CreateAccessToken(
        int userId,
        Guid deviceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException(
                "Device ID cannot be empty.", nameof(deviceId));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = now.Add(options.Value.AccessTokenLifetime);

        var credentials = keyProvider.GetSigningCredentials();

        var claims = new[]
        {
            new Claim(
                JwtRegisteredClaimNames.Sub,
                userId.ToString(CultureInfo.InvariantCulture)),

            new Claim(
                JwtRegisteredClaimNames.Jti,
                Guid.NewGuid().ToString("N")),

            new Claim(DeviceIdClaim, deviceId.ToString())
        };

        var header = new JwtHeader(credentials);

        var payload = new JwtPayload(
            issuer: options.Value.Issuer,
            audience: options.Value.Audience,
            claims: claims,
            notBefore: now,
            expires: expiresAt,
            issuedAt: now
        );

        var jwt = new JwtSecurityToken(header, payload);

        var accessToken = new JwtSecurityTokenHandler().WriteToken(jwt);

        return (accessToken, jwt.ValidTo);
    }
}