using AeroChat.Shared.Crypto;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;

namespace server.Crypto;

internal sealed class MlsConflictException(string message) : Exception(message);

internal sealed class MlsKeyPackageService(ApplicationDbContext context, TimeProvider timeProvider)
{
    private const int MaxActivePackagesPerDevice = 20;

    public async Task PublishAsync(
        int userId,
        Guid deviceId,
        PublishKeyPackageRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentNullException.ThrowIfNull(request);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        var now = timeProvider.GetUtcNow();

        var (reference, expiresAt) = KeyPackageValidator.Validate(request.PublicPackage, deviceId, now);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var identityPublicKey = await context.MlsDevices
            .AsNoTracking()
            .Where(device =>
                device.UserId == userId &&
                device.DeviceId == deviceId &&
                device.RevokedAt == null)
            .Select(device => device.IdentityPublicKey)
            .SingleOrDefaultAsync(cancellationToken);

        if (identityPublicKey is null)
        {
            throw new MlsConflictException("Device is not registered or has been revoked.");
        }

        if (!KeyPackageProof.Verify(userId, deviceId, request.PublicPackage, identityPublicKey, request.IdentitySignature))
        {
            throw new InvalidDataException("Invalid KeyPackage identity signature.");
        }

        var existing = await context.MlsKeyPackages.AsNoTracking().SingleOrDefaultAsync(package => package.Reference == reference, cancellationToken);

        if (existing is not null)
        {
            if (existing.UserId != userId || existing.DeviceId != deviceId)
            {
                throw new MlsConflictException("KeyPackage belongs to another device.");
            }
            if (existing.IdentitySignature is null)
            {
                throw new MlsConflictException("Unsigned legacy KeyPackage.");
            }

            await transaction.CommitAsync(cancellationToken);

            return;
        }

        var activePackageCount = await GetAvailableCountAsync(userId, deviceId, cancellationToken);

        if (activePackageCount >= MaxActivePackagesPerDevice)
        {
            throw new MlsConflictException("Active KeyPackage limit exceeded.");
        }

        var package = new MlsKeyPackage
        {
            UserId = userId,
            DeviceId = deviceId,
            Reference = reference,
            PublicPackage = request.PublicPackage,
            IdentitySignature = request.IdentitySignature,
            CreatedAt = now.UtcDateTime,
            ExpiresAt = expiresAt
        };

        context.MlsKeyPackages.Add(package);

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<KeyPackageResponse?> ClaimAsync(int userId, Guid deviceId, ClaimKeyPackageRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.TargetUserId);

        if (deviceId == Guid.Empty || request.TargetDeviceId == Guid.Empty || request.RequestId == Guid.Empty)
        {
            throw new ArgumentException("Invalid KeyPackage claim identifiers.");
        }

        if (userId == request.TargetUserId && deviceId == request.TargetDeviceId)
        {
            throw new ArgumentException("Cannot claim a KeyPackage for the same device.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (!await IsDeviceActiveAsync(userId, deviceId, cancellationToken) ||
            !await IsDeviceActiveAsync(request.TargetUserId, request.TargetDeviceId, cancellationToken))
        {
            return null;
        }

        var hasSharedChat = await context.ChatMembers.AnyAsync(member =>
            member.UserId == userId &&
            member.Chat.Members.Any(other =>
                other.UserId == request.TargetUserId),
            cancellationToken);

        if (!hasSharedChat)
        {
            return null;
        }

        var existingClaim = await context.MlsKeyPackages.AsNoTracking().SingleOrDefaultAsync(package =>
            package.ClaimedByUserId == userId &&
            package.ClaimedByDeviceId == deviceId &&
            package.ClaimRequestId == request.RequestId,
            cancellationToken);

        if (existingClaim is not null)
        {
            if (existingClaim.UserId != request.TargetUserId || existingClaim.DeviceId != request.TargetDeviceId)
            {
                throw new MlsConflictException("Request identifier has already been used.");
            }
            if (existingClaim.ExpiresAt <= now)
            {
                throw new MlsConflictException("Previously claimed KeyPackage has expired.");
            }
            if (existingClaim.IdentitySignature is null)
            {
                throw new MlsConflictException("Unsigned legacy KeyPackage.");
            }

            await transaction.CommitAsync(cancellationToken);

            return ToResponse(existingClaim);
        }

        var availablePackages = context.MlsKeyPackages
            .Where(package =>
                package.UserId == request.TargetUserId &&
                package.DeviceId == request.TargetDeviceId &&
                package.IdentitySignature != null &&
                package.ClaimedAt == null &&
                package.ExpiresAt > now);

        var selectedPackage = await availablePackages
            .AsNoTracking()
            .OrderBy(package => package.ExpiresAt)
            .ThenBy(package => package.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (selectedPackage is null)
        {
            return null;
        }

        var affectedRows = await availablePackages
            .Where(package => package.Id == selectedPackage.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(package => package.ClaimedAt, now)
                .SetProperty(package => package.ClaimedByUserId, userId)
                .SetProperty(package => package.ClaimedByDeviceId, deviceId)
                .SetProperty(package => package.ClaimRequestId, request.RequestId),
                cancellationToken);

        if (affectedRows != 1)
        {
            throw new MlsConflictException("KeyPackage is no longer available.");
        }

        await transaction.CommitAsync(cancellationToken);

        return ToResponse(selectedPackage);
    }

    private static KeyPackageResponse ToResponse(MlsKeyPackage package)
    {
        return new KeyPackageResponse
        {
            UserId = package.UserId,
            DeviceId = package.DeviceId,
            Reference = package.Reference,
            PublicPackage = package.PublicPackage,
            IdentitySignature = package.IdentitySignature ?? throw new InvalidDataException("Missing KeyPackage signature.")
        };
    }

    public Task<int> GetAvailableCountAsync(int userId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        return context.MlsKeyPackages.CountAsync(package =>
            package.UserId == userId &&
            package.DeviceId == deviceId &&
            package.IdentitySignature != null &&
            package.ClaimedAt == null &&
            package.ExpiresAt > now,
            cancellationToken);
    }

    private Task<bool> IsDeviceActiveAsync(int userId, Guid deviceId, CancellationToken cancellationToken)
    {
        return context.MlsDevices.AnyAsync(device =>
            device.UserId == userId &&
            device.DeviceId == deviceId &&
            device.RevokedAt == null,
        cancellationToken);
    }

}