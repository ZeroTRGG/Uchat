using System.Security.Cryptography;
using System.Text.Json;
using AeroChat.Shared.Crypto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;

namespace server.Crypto;

internal sealed class MlsMembershipChangedException(string message) : Exception(message);

internal sealed partial class MlsGroupService
{
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;

    internal sealed record GroupHead(
        byte[] GroupId,
        ulong Epoch,
        Dictionary<Guid, int> Owners
    );

    internal static async Task<GroupHead?> GetHeadAsync(ApplicationDbContext context, int chatId, CancellationToken cancellationToken)
    {
        var latest = await context.MlsGroupUpdates
            .AsNoTracking()
            .Where(update => update.ChatId == chatId)
            .OrderByDescending(update => update.Epoch)
            .FirstOrDefaultAsync(cancellationToken);

        if (latest is not null)
        {
            var update = JsonSerializer.Deserialize<MlsGroupUpdatePayload>(latest.Payload)
                    ?? throw new InvalidDataException("Invalid stored MLS update.");

            return new GroupHead(
                update.GroupId,
                update.Epoch,
                update.Members.ToDictionary(member => member.DeviceId, member => member.UserId));
        }

        var initial = await context.MlsGroups
            .AsNoTracking()
            .SingleOrDefaultAsync(
                group =>
                    group.ChatId == chatId &&
                    group.PublishedAt != null,
                cancellationToken);

        if (initial?.Payload is null)
        {
            return null;
        }

        var payload = JsonSerializer.Deserialize<MlsInvitationPayload>(initial.Payload) ?? throw new InvalidDataException("Invalid stored MLS invitation.");

        var invitation = payload.Invitation;

        var owners = invitation.Recipients.ToDictionary(recipient => recipient.DeviceId, recipient => recipient.UserId);

        owners.Add(initial.CreatorDeviceId, initial.CreatorUserId);

        return new GroupHead(invitation.GroupId, invitation.Epoch, owners);
    }

    public async Task<bool> PublishUpdateAsync(
        int chatId,
        int userId,
        Guid deviceId,
        PublishMlsGroupUpdateRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var devices = await deviceService.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);
        if (devices is null)
        {
            return false;
        }

        var author = devices.SingleOrDefault(device => device.UserId == userId && device.DeviceId == deviceId);

        if (author is null)
        {
            return false;
        }

        if (!MlsGroupUpdateProof.Verify(request.Payload, author.IdentityPublicKey, request.Signature))
        {
            throw new InvalidDataException("Invalid MLS update signature.");
        }

        var update = JsonSerializer.Deserialize<MlsGroupUpdatePayload>(request.Payload) ?? throw new InvalidDataException("Invalid MLS update.");

        if (update.OperationId == Guid.Empty ||
            update.ChatId != chatId ||
            update.AuthorUserId != userId ||
            update.AuthorDeviceId != deviceId ||
            update.GroupId is not { Length: > 0 } ||
            update.Commit is not { Length: > 0 } ||
            update.Members is not { Length: > 0 } ||
            update.AddedRecipients is null ||
            update.PreviousEpoch >= long.MaxValue ||
            update.Epoch != update.PreviousEpoch + 1)
        {
            throw new InvalidDataException("Invalid MLS update metadata.");
        }

        var existing = await context.MlsGroupUpdates
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.OperationId == update.OperationId, cancellationToken);

        if (existing is not null)
        {
            if (existing.ChatId != chatId ||
                existing.AuthorUserId != userId ||
                existing.AuthorDeviceId != deviceId ||
                !CryptographicOperations.FixedTimeEquals(existing.Payload, request.Payload))
            {
                throw new MlsConflictException("MLS operation identifier reused.");
            }

            return true;
        }

        var head = await GetHeadAsync(context, chatId, cancellationToken);

        if (head is null)
        {
            return false;
        }

        if (!head.GroupId.SequenceEqual(update.GroupId) || head.Epoch != update.PreviousEpoch)
        {
            throw new MlsConflictException("MLS epoch has changed.");
        }

        if (!head.Owners.TryGetValue(deviceId, out var previousOwner) || previousOwner != userId)
        {
            return false;
        }

        var currentOwners = new Dictionary<Guid, int>();

        foreach (var device in devices)
        {
            if (!currentOwners.TryAdd(device.DeviceId, device.UserId))
            {
                throw new InvalidDataException("Duplicate device identifier.");
            }
        }

        var chatMemberIds = await context.ChatMembers.Where(member => member.ChatId == chatId).Select(member => member.UserId).ToListAsync(cancellationToken);

        if (!chatMemberIds.ToHashSet().SetEquals(currentOwners.Values))
        {
            throw new MlsMembershipChangedException("Some members have no registered MLS device.");
        }

        ValidateUpdateMembers(update, head.Owners, currentOwners);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        await ValidateAddedRecipientsAsync(update, head.Owners, currentOwners, now, cancellationToken);

        var entity = new MlsGroupUpdate
        {
            ChatId = chatId,
            Epoch = checked((long)update.Epoch),
            OperationId = update.OperationId,
            AuthorUserId = userId,
            AuthorDeviceId = deviceId,
            Payload = request.Payload,
            Signature = request.Signature,
            CreatedAt = now
        };

        context.MlsGroupUpdates.Add(entity);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException
        {
            SqliteExtendedErrorCode: SqliteConstraintUnique or SqliteConstraintPrimaryKey
        })
        {
            context.Entry(entity).State = EntityState.Detached;

            throw new MlsConflictException("MLS update already published.");
        }

        return true;
    }

    private static void ValidateUpdateMembers(
        MlsGroupUpdatePayload update,
        IReadOnlyDictionary<Guid, int> previousOwners,
        IReadOnlyDictionary<Guid, int> currentOwners
    )
    {
        if (update.Members.Length != currentOwners.Count ||
            update.Members.Any(member =>
             member is null ||
             !currentOwners.TryGetValue(member.DeviceId, out var ownerId) ||
             ownerId != member.UserId)
        )
        {
            throw new MlsMembershipChangedException("MLS membership has changed.");
        }

        var seenDevices = new HashSet<Guid>();

        foreach (var member in update.Members)
        {
            if (member is null ||
                member.DeviceId == Guid.Empty ||
                member.SigningPublicKey is not { Length: 32 } ||
                !seenDevices.Add(member.DeviceId) ||
                !currentOwners.TryGetValue(
                    member.DeviceId,
                    out var ownerId) ||
                ownerId != member.UserId)
            {
                throw new InvalidDataException(
                    "Invalid MLS group member.");
            }

            if (previousOwners.TryGetValue(member.DeviceId, out var previousOwnerId) && previousOwnerId != member.UserId)
            {
                throw new InvalidDataException("MLS device owner changed.");
            }
        }
    }

    private async Task ValidateAddedRecipientsAsync(
        MlsGroupUpdatePayload update,
        IReadOnlyDictionary<Guid, int> previousOwners,
        IReadOnlyDictionary<Guid, int> currentOwners,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var addedDevices = currentOwners.Keys.Except(previousOwners.Keys).ToHashSet();

        if (addedDevices.Count != update.AddedRecipients.Length)
        {
            throw new MlsMembershipChangedException("MLS recipient list has changed.");
        }

        if (addedDevices.Count > 0 && update.Welcome is not { Length: > 0 })
        {
            throw new InvalidDataException("Missing MLS Welcome.");
        }

        if (addedDevices.Count == 0 && update.Welcome is not null)
        {
            throw new InvalidDataException("Unexpected MLS Welcome.");
        }

        foreach (var recipient in update.AddedRecipients)
        {
            if (recipient is null ||
                !addedDevices.Remove(recipient.DeviceId) ||
                currentOwners[recipient.DeviceId] != recipient.UserId ||
                string.IsNullOrWhiteSpace(recipient.Reference) ||
                recipient.PublicPackage is not { Length: > 0 } ||
                recipient.IdentitySignature is not { Length: 64 })
            {
                throw new InvalidDataException("Invalid MLS recipient.");
            }

            var package = await context.MlsKeyPackages.AsNoTracking().SingleOrDefaultAsync(item =>
                item.Reference == recipient.Reference &&
                item.UserId == recipient.UserId &&
                item.DeviceId == recipient.DeviceId &&
                item.ClaimedByUserId == update.AuthorUserId &&
                item.ClaimedByDeviceId == update.AuthorDeviceId &&
                item.ClaimedAt != null, cancellationToken
            );

            if (package is null ||
                package.IdentitySignature is null ||
                !package.PublicPackage.SequenceEqual(recipient.PublicPackage) ||
                !package.IdentitySignature.SequenceEqual(recipient.IdentitySignature))
            {
                throw new InvalidDataException("Invalid claimed KeyPackage.");
            }

            if (package.ExpiresAt <= now)
            {
                throw new MlsMembershipChangedException("Claimed KeyPackage has expired.");
            }
        }
    }

    public async Task<MlsGroupUpdateResponse?> GetNextUpdateAsync(int chatId, int userId, Guid deviceId, long after, CancellationToken cancellationToken)
    {
        if (after < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(after));
        }

        var devices = await deviceService.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);

        if (devices is null)
        {
            throw new UnauthorizedAccessException();
        }

        var update = await context.MlsGroupUpdates.AsNoTracking().Where(item =>
                item.ChatId == chatId &&
                item.Epoch > after)
            .OrderBy(item => item.Epoch)
            .FirstOrDefaultAsync(cancellationToken);

        if (update is null)
        {
            return null;
        }

        return new MlsGroupUpdateResponse(update.Payload, update.Signature);
    }
}