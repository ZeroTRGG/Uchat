using AeroChat.Shared.Auth;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;
using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;

namespace server.Auth;

internal sealed class AuthService(
    ApplicationDbContext context,
    JwtTokenService jwtTokenService,
    RefreshTokenService refreshTokenService,
    TimeProvider timeProvider)
{
    private const int MinPasswordLength = 3;
    private const int BcryptWorkFactor = 12;
    private const int SqliteConstraintUnique = 2067;

    public async Task<TokenResponse?> LoginAsync(
        LoginRequest request,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var email = request.Mail?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(email) ||
            string.IsNullOrEmpty(request.Password) ||
            request.DeviceId == Guid.Empty)
        {
            return null;
        }


        var account = await context.users
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (account is null || !BCrypt.Net.BCrypt.Verify(request.Password, account.PasswordHash))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var accessToken = jwtTokenService.CreateAccessToken(
            account.Id,
            request.DeviceId
        );

        var refreshToken = refreshTokenService.CreateInitialToken(
            account.Id,
            request.DeviceId
        );

        account.LastSeenAt = timeProvider.GetUtcNow().UtcDateTime;

        context.RefreshTokens.Add(refreshToken.Entity);

        await context.SaveChangesAsync(cancellationToken);

        return new TokenResponse
        {
            AccessToken = accessToken.AccessToken,
            RefreshToken = refreshToken.ClientToken,
            AccessTokenExpiresAtUtc = accessToken.ExpiresAtUtc
        };
    }

    public async Task<bool> RegisterAsync(
        RegisterRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var name = request.Name?.Trim() ?? string.Empty;
        var query = request.Mail?.Trim().ToLowerInvariant() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query))
        {
            return false;
        }
        if (password.Length < MinPasswordLength)
        {
            return false;
        }
        var checkEmailCorrect = new EmailAddressAttribute();

        if (!checkEmailCorrect.IsValid(query))
        {
            return false;
        }

        var nicknameCheck = await context.users.AnyAsync(user => user.Username == name, cancellationToken);
        if (nicknameCheck)
        {
            return false;
        }

        bool mailCheck = await context.users.AnyAsync(user => user.Email == query, cancellationToken);
        if (mailCheck)
        {
            return false;
        }

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: BcryptWorkFactor);
        var newUser = new user
        {
            Email = query,
            Username = name,
            PasswordHash = passwordHash,
            RegistredAt = timeProvider.GetUtcNow().UtcDateTime
        };

        context.users.Add(newUser);
        try
        {
            await context.SaveChangesAsync(cancellationToken);

            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException
        {
            SqliteExtendedErrorCode: SqliteConstraintUnique
        })
        {
            context.Entry(newUser).State = EntityState.Detached;

            return false;
        }
    }
}
