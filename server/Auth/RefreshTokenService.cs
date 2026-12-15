using System.Buffers.Text;
using System.Security.Cryptography;
using AeroChat.Shared.Auth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;

namespace server.Auth;

internal sealed class RefreshTokenService(
    TimeProvider timeProvider,
    ApplicationDbContext context,
    JwtTokenService jwtTokenService)
{
    private const int TokenSizeBytes = 32;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan FamilyLifetime = TimeSpan.FromDays(90);

    public (RefreshToken Entity, string ClientToken) CreateInitialToken(int userId, Guid deviceId)
    {
        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device ID cannot be empty.", nameof(deviceId));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        return CreateToken(
            userId,
            deviceId,
            Guid.NewGuid(),
            now.Add(FamilyLifetime),
            now
        );
    }

    private static (RefreshToken Entity, string ClientToken) CreateToken(
        int userId,
        Guid deviceId,
        Guid familyId,
        DateTime familyExpiredAt,
        DateTime now)
    {
        var tokenBytes = RandomNumberGenerator.GetBytes(TokenSizeBytes);

        var expiresAt = now.Add(TokenLifetime);

        var entity = new RefreshToken
        {
            UserId = userId,
            DeviceId = deviceId,
            FamilyId = familyId,
            TokenHash = SHA256.HashData(tokenBytes),
            CreatedAt = now,
            ExpiredAt = expiresAt < familyExpiredAt ? expiresAt : familyExpiredAt,
            FamilyExpiredAt = familyExpiredAt
        };

        return (entity, WebEncoders.Base64UrlEncode(tokenBytes));
    }

    private static byte[]? GetTokenHash(string? clientToken)
    {
        if (string.IsNullOrWhiteSpace(clientToken) ||
            clientToken.Length != Base64Url.GetEncodedLength(TokenSizeBytes))
        {
            return null;
        }

        var tokenBytes = new byte[TokenSizeBytes];

        if (!Base64Url.TryDecodeFromChars(
                clientToken,
                tokenBytes,
                out var bytesWritten) ||
            bytesWritten != TokenSizeBytes)
        {
            return null;
        }

        return SHA256.HashData(tokenBytes);
    }

    private async Task RevokeFamilyAsync(
        Guid familyId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await context.RefreshTokens
            .Where(token =>
                token.FamilyId == familyId &&
                token.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    token => token.RevokedAt,
                    now),
                cancellationToken);
    }

    public async Task<TokenResponse?> RotateAsync(
    string clientToken,
    CancellationToken cancellationToken)
    {
        var tokenHash = GetTokenHash(clientToken);
        if (tokenHash is null)
        {
            return null;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        var affectedRows = await context.RefreshTokens
            .Where(token =>
                token.TokenHash.SequenceEqual(tokenHash) &&
                token.RotatedAt == null &&
                token.RevokedAt == null &&
                token.ExpiredAt > now &&
                token.FamilyExpiredAt > now
            ).ExecuteUpdateAsync(
                setters =>
                setters.SetProperty(token => token.RotatedAt, now),
                cancellationToken
            );

        var currentToken = await context.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(
            token => token.TokenHash.SequenceEqual(tokenHash),
            cancellationToken
        );

        if (currentToken is null)
        {
            return null;
        }

        if (affectedRows == 0)
        {
            if (currentToken.RotatedAt is not null && currentToken.RevokedAt is null && currentToken.FamilyExpiredAt > now)
            {
                await RevokeFamilyAsync(currentToken.FamilyId, now, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }

            return null;
        }

        var refreshToken = CreateToken(
            currentToken.UserId,
            currentToken.DeviceId,
            currentToken.FamilyId,
            currentToken.FamilyExpiredAt,
            now
        );

        var accessToken = jwtTokenService.CreateAccessToken(
            currentToken.UserId,
            currentToken.DeviceId
        );

        context.RefreshTokens.Add(refreshToken.Entity);

        await context.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new TokenResponse
        {
            AccessToken = accessToken.AccessToken,
            RefreshToken = refreshToken.ClientToken,
            AccessTokenExpiresAtUtc = accessToken.ExpiresAtUtc
        };

    }

    public async Task LogoutAsync(
    string clientToken,
    CancellationToken cancellationToken)
    {
        var tokenHash = GetTokenHash(clientToken);

        if (tokenHash is null)
        {
            return;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var token = await context.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(
                token => token.TokenHash.SequenceEqual(tokenHash),
                cancellationToken
            );

        if (token is null)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        await RevokeFamilyAsync(token.FamilyId, now, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }
}