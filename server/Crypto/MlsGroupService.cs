using System.Security.Cryptography;
using System.Text.Json;
using AeroChat.Shared.Crypto;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;

namespace server.Crypto;

internal sealed partial class MlsGroupService(ApplicationDbContext context, MlsDeviceService deviceService, TimeProvider timeProvider)
{
    private static readonly TimeSpan ReservationLifetime = TimeSpan.FromMinutes(5);

    public async Task<MlsGroupReservation?> ReserveAsync(int chatId, int userId, Guid deviceId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var devices = await deviceService.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);

        if (devices is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        var group = await context.MlsGroups.SingleOrDefaultAsync(group => group.ChatId == chatId, cancellationToken);

        if (group is null)
        {
            group = new MlsGroupRecord
            {
                ChatId = chatId,
                OperationId = Guid.NewGuid(),
                CreatorUserId = userId,
                CreatorDeviceId = deviceId,
                CreatedAt = now
            };

            context.MlsGroups.Add(group);
        }
        else if (group.PublishedAt is null && group.CreatedAt.Add(ReservationLifetime) <= now)
        {
            group.OperationId = Guid.NewGuid();
            group.CreatorUserId = userId;
            group.CreatorDeviceId = deviceId;
            group.CreatedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new MlsGroupReservation(group.OperationId, group.CreatorUserId, group.CreatorDeviceId, group.PublishedAt is not null);
    }

    public async Task<bool> PublishAsync(int chatId, int userId, Guid deviceId, PublishMlsGroupRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var devices = await deviceService.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);

        if (devices is null)
        {
            return false;
        }

        var group = await context.MlsGroups.SingleOrDefaultAsync(group => group.ChatId == chatId, cancellationToken);

        if (group is null || group.CreatorUserId != userId || group.CreatorDeviceId != deviceId)
        {
            return false;
        }

        var creator = devices.Single(device => device.UserId == userId && device.DeviceId == deviceId);

        if (!MlsInvitationProof.Verify(request.Payload, creator.IdentityPublicKey, request.Signature))
        {
            throw new InvalidDataException("Invalid invitation signature.");
        }

        var payload = JsonSerializer.Deserialize<MlsInvitationPayload>(request.Payload)
            ?? throw new InvalidDataException("Invalid invitation payload.");

        var invitation = payload.Invitation;

        if (payload.ChatId != chatId ||
            payload.CreatorUserId != userId ||
            payload.CreatorDeviceId != deviceId ||
            invitation is null ||
            invitation.OperationId != group.OperationId ||
            invitation.GroupId is not { Length: > 0 } ||
            invitation.Welcome is not { Length: > 0 } ||
            invitation.CreatorSigningPublicKey?.Length != 32 ||
            invitation.Recipients is not { Length: > 0 })
        {
            throw new InvalidDataException("Invalid invitation metadata.");
        }

        if (group.PublishedAt is not null)
        {
            if (group.Payload is null || !CryptographicOperations.FixedTimeEquals(group.Payload, request.Payload))
            {
                throw new MlsConflictException("Group already published.");
            }

            return true;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (group.CreatedAt.Add(ReservationLifetime) <= now)
        {
            throw new MlsConflictException("Group reservation expired.");
        }

        var expectedRecipients = devices.Where(device =>
            device.UserId != userId ||
            device.DeviceId != deviceId
            ).Select(device => (device.UserId, device.DeviceId)).ToHashSet();

        var recipients = invitation.Recipients;

        if (recipients.Length != expectedRecipients.Count ||
            recipients.Any(recipient => recipient is null ||
                string.IsNullOrWhiteSpace(recipient.Reference)))
        {
            throw new InvalidDataException("Invalid invitation recipients.");
        }

        foreach (var recipient in recipients)
        {
            if (!expectedRecipients.Remove((recipient.UserId, recipient.DeviceId)))
            {
                throw new InvalidDataException("Unexpected invitation recipient.");
            }

            var claimed = await context.MlsKeyPackages
                .AnyAsync(package =>
                    package.Reference == recipient.Reference &&
                    package.UserId == recipient.UserId &&
                    package.DeviceId == recipient.DeviceId &&
                    package.ClaimedByUserId == userId &&
                    package.ClaimedByDeviceId == deviceId &&
                    package.ClaimedAt != null &&
                    package.ExpiresAt > now,
                    cancellationToken);

            if (!claimed)
            {
                throw new InvalidDataException("Invalid claimed KeyPackage.");
            }
        }

        group.Payload = request.Payload;
        group.Signature = request.Signature;
        group.PublishedAt = now;

        await context.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    public async Task<MlsGroupResponse?> GetAsync(int chatId, int userId, Guid deviceId, CancellationToken cancellationToken)
    {
        var devices = await deviceService.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);

        if (devices is null)
        {
            return null;
        }

        var group = await context.MlsGroups.AsNoTracking().SingleOrDefaultAsync(group =>
            group.ChatId == chatId &&
            group.PublishedAt != null,
            cancellationToken);

        if (group?.Payload is null || group.Signature is null)
        {
            return null;
        }

        var payload = JsonSerializer.Deserialize<MlsInvitationPayload>(group.Payload)
            ?? throw new InvalidDataException("Invalid stored invitation.");

        var isCreator = group.CreatorUserId == userId && group.CreatorDeviceId == deviceId;

        var isRecipient = payload.Invitation.Recipients.Any(recipient => recipient.UserId == userId && recipient.DeviceId == deviceId);

        if (!isCreator && !isRecipient)
        {
            return null;
        }

        return new MlsGroupResponse(group.CreatorUserId, group.CreatorDeviceId, group.Payload, group.Signature);
    }
}