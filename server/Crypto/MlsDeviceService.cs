using Microsoft.EntityFrameworkCore;
using AeroChat.Shared.Crypto;
using Org.BouncyCastle.Math.EC.Rfc8032;
using server.Datainfo;
using Microsoft.Data.Sqlite;

namespace server.Crypto;

internal sealed class MlsDeviceService(ApplicationDbContext context, TimeProvider timeProvider, MlsDeviceChallenges challenges)
{
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;

    public Task RevokeDeviceAsync(int userId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        return RevokeAsync(userId, deviceId, cancellationToken);
    }

    public Task RevokeAllDevicesAsync(int userId, CancellationToken cancellationToken = default)
    {
        return RevokeAsync(userId, null, cancellationToken);
    }


    private async Task RevokeAsync(int userId, Guid? deviceId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        var devices = context.MlsDevices.Where(device => device.UserId == userId && device.RevokedAt == null);

        var refreshTokens = context.RefreshTokens.Where(token => token.UserId == userId && token.RevokedAt == null);

        if (deviceId is Guid targetDeviceId)
        {
            devices = devices.Where(device => device.DeviceId == targetDeviceId);

            refreshTokens = refreshTokens.Where(token => token.DeviceId == targetDeviceId);
        }

        await refreshTokens.ExecuteUpdateAsync(setters =>
            setters.SetProperty(token => token.RevokedAt, now), cancellationToken);

        await devices.ExecuteUpdateAsync(setters =>
            setters.SetProperty(device => device.RevokedAt, now), cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task RegisterAsync(int userId, Guid deviceId, RegisterMlsDeviceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        cancellationToken.ThrowIfCancellationRequested();

        if (deviceId == Guid.Empty ||
            request.IdentityPublicKey?.Length != Ed25519.PublicKeySize ||
            request.Signature?.Length != Ed25519.SignatureSize ||
            request.Challenge?.Length != DeviceRegistrationProof.ChallengeSizeBytes
        )
        {
            throw new InvalidDataException("Invalid device registration data.");
        }
        if (!challenges.TryConsume(userId, deviceId, request.Challenge))
        {
            throw new InvalidDataException("Invalid or expired challenge.");
        }
        if (!Ed25519.ValidatePublicKeyFull(request.IdentityPublicKey, 0))
        {
            throw new InvalidDataException("Invalid identity public key.");
        }

        var payload = DeviceRegistrationProof.CreatePayload(userId, deviceId, request.IdentityPublicKey, request.Challenge);

        var validSignature = Ed25519.Verify(request.Signature, 0, request.IdentityPublicKey, 0, payload, 0, payload.Length);

        if (!validSignature)
        {
            throw new InvalidDataException("Invalid device signature.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        var hasActiveToken = await context.RefreshTokens.AnyAsync(
                token =>
                    token.UserId == userId &&
                    token.DeviceId == deviceId &&
                    token.RotatedAt == null &&
                    token.RevokedAt == null &&
                    token.ExpiredAt > now &&
                    token.FamilyExpiredAt > now,
                    cancellationToken);


        if (!hasActiveToken)
        {
            throw new MlsConflictException("Device authorization is no longer active.");
        }

        var existingDevice = await context.MlsDevices.AsNoTracking().SingleOrDefaultAsync(device =>
            device.UserId == userId &&
            device.DeviceId == deviceId,
            cancellationToken);


        if (existingDevice is not null)
        {
            if (existingDevice.RevokedAt is not null || !existingDevice.IdentityPublicKey.SequenceEqual(request.IdentityPublicKey))
            {
                throw new MlsConflictException("Device registration conflict.");
            }

            await transaction.CommitAsync(cancellationToken);

            return;
        }

        var device = new MlsDevice
        {
            UserId = userId,
            DeviceId = deviceId,
            IdentityPublicKey = request.IdentityPublicKey,
            RegisteredAt = now
        };

        context.MlsDevices.Add(device);

        try
        {
            await context.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException
        {
            SqliteExtendedErrorCode: SqliteConstraintUnique or SqliteConstraintPrimaryKey
        }
        )
        {
            context.Entry(device).State = EntityState.Detached;

            throw new MlsConflictException("Device registration conflict.");
        }
    }

    public async Task<List<MlsDeviceResponse>?> GetChatDevicesAsync(int userId, Guid deviceId, int chatId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        var members = context.ChatMembers.Where(member => member.ChatId == chatId);

        var devices = await context.MlsDevices
            .AsNoTracking()
            .Where(device =>
                device.RevokedAt == null &&
                members.Any(member =>
                    member.UserId == device.UserId) &&
                members.Any(member =>
                    member.UserId == userId) &&
                context.MlsDevices.Any(current =>
                    current.UserId == userId &&
                    current.DeviceId == deviceId &&
                    current.RevokedAt == null))
            .OrderBy(device => device.UserId)
            .ThenBy(device => device.DeviceId)
            .Select(device => new MlsDeviceResponse
            {
                UserId = device.UserId,
                DeviceId = device.DeviceId,
                IdentityPublicKey = device.IdentityPublicKey
            })
            .ToListAsync(cancellationToken);

        return devices.Count == 0 ? null : devices;
    }
}