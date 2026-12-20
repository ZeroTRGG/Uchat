using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AeroChat.Services;
using AeroChat.Shared.Crypto;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;

namespace AeroChat.Crypto;

internal sealed partial class MlsGroupService
{
    private readonly SemaphoreSlim _synchronizationGate = new(1, 1);

    private sealed record LocalGroupVersion(byte[] GroupId, ulong Epoch, MlsGroupUpdatePayload? PendingUpdate);


    public async Task<bool> SynchronizeGroupAsync(ChatDto chat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);

        const int maxAttempts = 3;

        await _synchronizationGate.WaitAsync(cancellationToken);

        try
        {
            if (!await EnsureGroupAsync(chat, cancellationToken))
            {
                return false;
            }

            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (attempt > 0)
                {
                    chat = await reloadChat(chat.Id, cancellationToken);
                }

                var local = await ReceiveUpdatesAsync(chat.Id, null, cancellationToken);

                MlsGroupUpdatePayload? update;

                try
                {
                    update = await PrepareUpdateAsync(chat, Guid.NewGuid(), cancellationToken);

                    if (update is null)
                    {
                        await ValidateCurrentMembersAsync(chat, cancellationToken);

                        return true;
                    }
                }
                catch (MlsRosterChangedException)
                {
                    continue;
                }

                bool published;

                try
                {
                    published = await PublishPreparedUpdateAsync(update, cancellationToken);
                }
                catch (MlsUpdateRejectedException)
                {
                    await DiscardRejectedUpdateAsync(update, CancellationToken.None);

                    continue;
                }

                var confirmed = await ReceiveUpdatesAsync(chat.Id, null, cancellationToken);

                if (confirmed.Epoch <= local.Epoch)
                {
                    throw new InvalidOperationException(published ? "MLS update was not confirmed." : "MLS conflict without a published update.");
                }

                try
                {
                    await ValidateCurrentMembersAsync(chat, cancellationToken);

                    return true;
                }
                catch (MlsRosterChangedException)
                {
                    continue;
                }
            }

            throw new InvalidOperationException("Could not synchronize MLS group membership.");
        }
        finally
        {
            _synchronizationGate.Release();
        }
    }

    private Task<LocalGroupVersion?> GetLocalVersionAsync(int chatId, CancellationToken cancellationToken)
    {
        return groupStore.ReadAsync<LocalGroupVersion?>(chatId, data =>
            {
                if (data is null)
                {
                    return null;
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                    ?? throw new InvalidDataException("Invalid MLS group state.");

                try
                {
                    var group = MlsGroup.Import(state.GroupState, new CipherSuite0x0001());

                    return new LocalGroupVersion(group.GroupId.ToArray(), group.Epoch, state.PendingUpdate?.Update);
                }
                finally
                {
                    ClearGroupSecrets(state);
                }
            },
            cancellationToken
        );
    }

    private static void ClearGroupSecrets(MlsLocalGroupState state)
    {
        CryptographicOperations.ZeroMemory(state.GroupState);

        if (state.PendingUpdate is not null)
        {
            CryptographicOperations.ZeroMemory(state.PendingUpdate.NextGroupState);
        }
    }

    private Dictionary<Guid, int> ValidateUpdatedTree(MlsGroup group, MlsGroupUpdatePayload update)
    {
        if (!group.GroupId.SequenceEqual(update.GroupId) || group.Epoch != update.Epoch)
        {
            throw new CryptographicException("MLS group or epoch mismatch.");
        }

        var indices = GetLeafIndices(group);

        if (indices.Count != update.Members.Length)
        {
            throw new CryptographicException("Unexpected MLS group size.");
        }

        var owners = new Dictionary<Guid, int>();

        foreach (var member in update.Members)
        {
            if (member is null ||
                member.UserId <= 0 ||
                member.DeviceId == Guid.Empty ||
                member.SigningPublicKey is not { Length: 32 } ||
                !owners.TryAdd(member.DeviceId, member.UserId) ||
                !indices.TryGetValue(member.DeviceId, out var leafIndex))
            {
                throw new CryptographicException("Invalid MLS group member.");
            }

            var leaf = group.Tree.GetLeaf(leafIndex) ?? throw new CryptographicException("Missing MLS leaf.");

            if (!CryptographicOperations.FixedTimeEquals(leaf.SignatureKey, member.SigningPublicKey))
            {
                throw new CryptographicException("MLS signing key mismatch.");
            }
        }

        if (!owners.TryGetValue(deviceId, out var ownerId) ||
            ownerId != userId ||
            !indices.TryGetValue(deviceId, out var ownIndex) ||
            ownIndex != group.MyLeafIndex)
        {
            throw new CryptographicException("Local device is missing from the MLS group.");
        }

        return owners;
    }

    private async Task<MlsGroupUpdatePayload> VerifyUpdateAsync(int chatId, MlsGroupUpdateResponse response, CancellationToken cancellationToken)
    {
        if (response.Payload is not { Length: > 0 } ||
            response.Payload.Length > MlsGroupUpdateProof.MaxPayloadSizeBytes ||
            response.Signature is not { Length: 64 })
        {
            throw new InvalidDataException("Invalid MLS update response.");
        }

        var update = JsonSerializer
            .Deserialize<MlsGroupUpdatePayload>(response.Payload)
                ?? throw new InvalidDataException("Invalid MLS update payload.");

        if (update.ChatId != chatId ||
            update.OperationId == Guid.Empty ||
            update.AuthorUserId <= 0 ||
            update.AuthorDeviceId == Guid.Empty ||
            update.GroupId is not { Length: > 0 } ||
            update.Commit is not { Length: > 0 } ||
            update.Members is not { Length: > 0 } ||
            update.AddedRecipients is null ||
            update.PreviousEpoch >= long.MaxValue ||
            update.Epoch != update.PreviousEpoch + 1)
        {
            throw new InvalidDataException("Invalid MLS update metadata.");
        }

        var devices = await deviceClient.GetChatDevicesAsync(chatId, cancellationToken);

        var author = devices.SingleOrDefault(device => device.UserId == update.AuthorUserId && device.DeviceId == update.AuthorDeviceId);

        var trustedKey = await trustStore.GetTrustedKeyAsync(update.AuthorUserId, update.AuthorDeviceId, cancellationToken);

        if (author is not null &&
            trustedKey is not null &&
            !CryptographicOperations.FixedTimeEquals(trustedKey, author.IdentityPublicKey))
        {
            throw new CryptographicException("MLS author identity changed.");
        }

        var verificationKey = trustedKey ??
            author?.IdentityPublicKey ??
            throw new CryptographicException("Unknown MLS update author.");

        if (!MlsGroupUpdateProof.Verify(response.Payload, verificationKey, response.Signature))
        {
            throw new CryptographicException("Invalid MLS update signature.");
        }

        var addedIds = new HashSet<Guid>();

        foreach (var recipient in update.AddedRecipients)
        {
            if (recipient is null || recipient.UserId <= 0 || recipient.DeviceId == Guid.Empty || !addedIds.Add(recipient.DeviceId))
            {
                throw new CryptographicException("Invalid MLS update recipient.");
            }

            var device = devices.SingleOrDefault(item => item.UserId == recipient.UserId && item.DeviceId == recipient.DeviceId);

            var trustedRecipientKey = await trustStore.GetTrustedKeyAsync(recipient.UserId, recipient.DeviceId, cancellationToken);

            var identityKey = trustedRecipientKey
                ?? device?.IdentityPublicKey
                ?? throw new CryptographicException("Unknown recipient identity.");

            if (!KeyPackageProof.Verify(recipient.UserId, recipient.DeviceId, recipient.PublicPackage, identityKey, recipient.IdentitySignature))
            {
                throw new CryptographicException("Invalid recipient identity signature.");
            }

            var reader = new TlsReader(recipient.PublicPackage);

            var package = KeyPackage.ReadFrom(reader);

            if (!reader.IsEmpty)
            {
                throw new InvalidDataException("Unexpected KeyPackage data.");
            }

            var cipherSuite = new CipherSuite0x0001();

            MlsGroup.ValidateKeyPackage(cipherSuite, package);

            var reference = KeyPackageRef.Compute(cipherSuite, recipient.PublicPackage);

            if (!string.Equals(Convert.ToHexString(reference.Value), recipient.Reference, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException("Invalid KeyPackage reference.");
            }

            var member = update.Members.SingleOrDefault(item => item is not null && item.DeviceId == recipient.DeviceId && item.UserId == recipient.UserId);

            if (member is null ||
                member.SigningPublicKey is not { Length: 32 } ||
                !CryptographicOperations.FixedTimeEquals(package.LeafNode.SignatureKey, member.SigningPublicKey))
            {
                throw new CryptographicException("New MLS member signing key mismatch.");
            }

            var expectedIdentity = Encoding.UTF8.GetBytes(recipient.DeviceId.ToString("N"));

            if (package.LeafNode.Credential is not BasicCredential credential || !credential.Identity.SequenceEqual(expectedIdentity))
            {
                throw new CryptographicException("Invalid MLS recipient credential.");
            }

            if (device is not null)
            {
                await trustStore.TrustOrVerifyAsync(device, cancellationToken);
            }
        }

        if (author is not null)
        {
            await trustStore.TrustOrVerifyAsync(author, cancellationToken);
        }

        return update;
    }

    private async Task ApplyUpdateAsync(int chatId, MlsGroupUpdateResponse response, CancellationToken cancellationToken)
    {
        var update = await VerifyUpdateAsync(chatId, response, cancellationToken);

        await groupStore.UpdateAsync<bool>(chatId, data =>
            {
                if (data is null)
                {
                    throw new InvalidOperationException("Missing local MLS group.");
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                    ?? throw new InvalidDataException("Invalid MLS group state.");

                try
                {
                    var cipherSuite = new CipherSuite0x0001();

                    var group = MlsGroup.Import(state.GroupState, cipherSuite);

                    if (!group.GroupId.SequenceEqual(update.GroupId))
                    {
                        throw new CryptographicException("MLS group identifier mismatch.");
                    }

                    if (group.Epoch >= update.Epoch)
                    {
                        return (data, false);
                    }

                    if (group.Epoch != update.PreviousEpoch)
                    {
                        throw new CryptographicException("Missing intermediate MLS epoch.");
                    }

                    if (!state.DeviceOwners.TryGetValue(update.AuthorDeviceId, out var authorId) || authorId != update.AuthorUserId)
                    {
                        throw new CryptographicException("Unauthorized MLS update author.");
                    }

                    var pending = state.PendingUpdate;

                    if (pending is not null && pending.Update.OperationId == update.OperationId)
                    {
                        var expectedPayload = JsonSerializer.SerializeToUtf8Bytes(pending.Update);

                        if (!CryptographicOperations.FixedTimeEquals(expectedPayload, response.Payload))
                        {
                            throw new CryptographicException("Pending MLS update mismatch.");
                        }

                        group = MlsGroup.Import(pending.NextGroupState, cipherSuite);
                    }
                    else
                    {
                        var reader = new TlsReader(update.Commit);

                        var commit = PrivateMessage.ReadFrom(reader);

                        if (!reader.IsEmpty ||
                            commit.ContentType != DotnetMls.Types.ContentType.Commit ||
                            commit.Epoch != group.Epoch ||
                            !commit.GroupId.SequenceEqual(group.GroupId))
                        {
                            throw new InvalidDataException("Invalid MLS Commit.");
                        }

                        group.ProcessCommit(commit);
                    }

                    var owners = ValidateUpdatedTree(group, update);

                    var actualAdded = owners.Keys.Except(state.DeviceOwners.Keys).ToHashSet();

                    var declaredAdded = update.AddedRecipients.Select(recipient => recipient.DeviceId).ToHashSet();

                    if (!actualAdded.SetEquals(declaredAdded))
                    {
                        throw new CryptographicException("MLS recipient list mismatch.");
                    }

                    var historicalOwners = new Dictionary<Guid, int>(state.HistoricalDeviceOwners);

                    foreach (var (id, owner) in state.DeviceOwners)
                    {
                        historicalOwners[id] = owner;
                    }

                    foreach (var (id, owner) in owners)
                    {
                        if (historicalOwners.TryGetValue(id, out var previousOwner) && previousOwner != owner)
                        {
                            throw new CryptographicException("MLS device owner changed.");
                        }
                    }

                    var exported = group.Export();

                    try
                    {
                        var updatedState = state with
                        {
                            GroupState = exported,
                            DeviceOwners = owners,
                            HistoricalDeviceOwners = historicalOwners,
                            PendingUpdate = null
                        };

                        return (JsonSerializer.SerializeToUtf8Bytes(updatedState), true);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(exported);
                    }
                }
                finally
                {
                    ClearGroupSecrets(state);
                }
            },
            cancellationToken
        );
    }

    private async Task JoinUpdatedGroupAsync(int chatId, MlsGroupUpdateResponse response, CancellationToken cancellationToken)
    {
        var update = await VerifyUpdateAsync(chatId, response, cancellationToken);

        var recipient = update.AddedRecipients.SingleOrDefault(item => item.DeviceId == deviceId && item.UserId == userId)
                ?? throw new CryptographicException("Current device was not invited.");

        if (update.Welcome is not { Length: > 0 })
        {
            throw new InvalidDataException("Missing MLS Welcome.");
        }

        using var package = await keyPackageStore.LoadAsync(recipient.Reference, cancellationToken)
                ?? throw new CryptographicException("Missing private KeyPackage.");

        if (!package.ExportPublic().SequenceEqual(recipient.PublicPackage))
        {
            throw new CryptographicException("Local KeyPackage mismatch.");
        }

        var reader = new TlsReader(update.Welcome);

        var welcome = Welcome.ReadFrom(reader);

        if (!reader.IsEmpty)
        {
            throw new InvalidDataException("Unexpected MLS Welcome data.");
        }

        var group = MlsGroup.ProcessWelcome(new CipherSuite0x0001(), welcome, package.Package, package.InitPrivateKey, package.HpkePrivateKey, package.SigningPrivateKey);

        var owners = ValidateUpdatedTree(group, update);

        var exported = group.Export();

        try
        {
            await groupStore.UpdateAsync<bool>(chatId, currentState =>
                {
                    if (currentState is not null)
                    {
                        throw new InvalidOperationException("MLS group already exists locally.");
                    }

                    var state = new MlsLocalGroupState(exported, null)
                    {
                        DeviceOwners = owners
                    };

                    return (JsonSerializer.SerializeToUtf8Bytes(state), true);
                },
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(exported);
        }

        await keyPackageStore.DeleteAsync(recipient.Reference, cancellationToken);
    }

    private async Task<bool> TryJoinFromUpdatesAsync(int chatId, CancellationToken cancellationToken)
    {
        ulong cursor = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = await groupClient.GetNextUpdateAsync(chatId, cursor, cancellationToken);

            if (response is null)
            {
                return false;
            }

            if (response.Payload is not { Length: > 0 } || response.Payload.Length > MlsGroupUpdateProof.MaxPayloadSizeBytes)
            {
                throw new InvalidDataException("Invalid MLS update.");
            }

            var update = JsonSerializer.Deserialize<MlsGroupUpdatePayload>(response.Payload) ?? throw new InvalidDataException("Invalid MLS update.");

            if (update.ChatId != chatId || update.Epoch <= cursor || update.Epoch > long.MaxValue || update.AddedRecipients is null)
            {
                throw new InvalidDataException("Invalid MLS update sequence.");
            }

            var invited = update.AddedRecipients.Any(recipient => recipient is not null && recipient.UserId == userId && recipient.DeviceId == deviceId);

            if (invited)
            {
                await JoinUpdatedGroupAsync(chatId, response, cancellationToken);

                return true;
            }

            cursor = update.Epoch;
        }
    }

    private async Task<LocalGroupVersion> ReceiveUpdatesAsync(int chatId, ulong? targetEpoch, CancellationToken cancellationToken)
    {
        var local = await GetLocalVersionAsync(chatId, cancellationToken) ?? throw new InvalidOperationException("Missing MLS group.");

        while (targetEpoch is null || local.Epoch < targetEpoch.Value)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = await groupClient.GetNextUpdateAsync(chatId, local.Epoch, cancellationToken);

            if (response is null)
            {
                if (targetEpoch.HasValue)
                {
                    throw new InvalidOperationException("Required MLS epoch is unavailable.");
                }

                break;
            }

            var previousEpoch = local.Epoch;

            await ApplyUpdateAsync(chatId, response, cancellationToken);

            local = await GetLocalVersionAsync(chatId, cancellationToken) ?? throw new InvalidOperationException("Missing MLS group.");

            if (local.Epoch != checked(previousEpoch + 1))
            {
                throw new CryptographicException("Invalid MLS epoch transition.");
            }
        }

        return local;
    }

    private static (byte[] GroupId, ulong Epoch) ReadMessageHeader(string encryptedBody)
    {
        if (string.IsNullOrWhiteSpace(encryptedBody) ||
            encryptedBody.Length > MlsMessageDefaults.MaxEncodedLength ||
            !encryptedBody.StartsWith(MlsMessageDefaults.Prefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Invalid MLS message.");
        }

        var bytes = Convert.FromBase64String(encryptedBody[MlsMessageDefaults.Prefix.Length..]);

        var reader = new TlsReader(bytes);

        var message = PrivateMessage.ReadFrom(reader);

        if (!reader.IsEmpty ||
            message.ContentType != DotnetMls.Types.ContentType.Application ||
            message.GroupId.Length == 0 ||
            message.Epoch > long.MaxValue)
        {
            throw new InvalidDataException("Invalid MLS message header.");
        }

        return (message.GroupId.ToArray(), message.Epoch);
    }

    private Task<DecryptedMlsMessage?> ReadHistoricalMessageAsync(MessageDto message, CancellationToken cancellationToken)
    {
        return groupStore.ReadAsync<DecryptedMlsMessage?>(message.ChatId, data =>
            {
                if (data is null)
                {
                    return null;
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                        ?? throw new InvalidDataException("Invalid MLS state.");

                try
                {
                    var cached = state.Messages.FirstOrDefault(item =>
                        string.Equals(item.EncryptedBody, message.Body, StringComparison.Ordinal));

                    if (cached is null)
                    {
                        return null;
                    }

                    if (!state.DeviceOwners.TryGetValue(cached.SenderDeviceId, out var ownerId) &&
                        !state.HistoricalDeviceOwners.TryGetValue(cached.SenderDeviceId, out ownerId))
                    {
                        throw new CryptographicException("Unknown historical sender.");
                    }

                    if (ownerId != message.SenderId || cached.MessageId != message.ClientMessageId || cached.SenderDeviceId != message.SenderDeviceId)
                    {
                        throw new CryptographicException("Invalid historical message identity.");
                    }

                    return new DecryptedMlsMessage(
                        cached.MessageId,
                        cached.SenderDeviceId,
                        cached.Body,
                        cached.EditMessageId,
                        cached.ExpectedVersion,
                        cached.Attachments);
                }
                finally
                {
                    ClearGroupSecrets(state);
                }
            },
            cancellationToken);
    }

    public async Task<DecryptedMlsMessage?> ReadMessageAsync(
        ChatDto chat,
        MessageDto message,
        MlsMessageService messageService,
        CancellationToken cancellationToken = default
    )
    {
        if (message.ChatId != chat.Id)
        {
            throw new InvalidDataException("Chat identifier mismatch.");
        }

        var header = ReadMessageHeader(message.Body);

        await _synchronizationGate.WaitAsync(cancellationToken);

        try
        {
            if (!await EnsureGroupAsync(chat, cancellationToken))
            {
                return null;
            }

            var local = await GetLocalVersionAsync(chat.Id, cancellationToken)
                ?? throw new InvalidOperationException("Missing MLS group.");

            if (!local.GroupId.SequenceEqual(header.GroupId))
            {
                throw new CryptographicException("MLS message belongs to another group.");
            }

            if (header.Epoch > local.Epoch)
            {
                local = await ReceiveUpdatesAsync(chat.Id, header.Epoch, cancellationToken);
            }

            if (header.Epoch < local.Epoch)
            {
                return await ReadHistoricalMessageAsync(message, cancellationToken);
            }

            var owners = await GetGroupOwnersAsync(chat.Id, cancellationToken);

            if (message.SenderDeviceId is not Guid senderDeviceId || !owners.TryGetValue(senderDeviceId, out var ownerId) || ownerId != message.SenderId)
            {
                throw new CryptographicException("Invalid MLS sender identity.");
            }

            return await messageService.DecryptAsync(chat.Id, message.Body, cancellationToken);
        }
        finally
        {
            _synchronizationGate.Release();
        }
    }

    private async Task DiscardRejectedUpdateAsync(MlsGroupUpdatePayload rejected, CancellationToken cancellationToken)
    {
        await groupStore.UpdateAsync<bool>(rejected.ChatId, data =>
            {
                if (data is null)
                {
                    throw new InvalidOperationException("Missing MLS group.");
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                    ?? throw new InvalidDataException("Invalid MLS group state.");

                try
                {
                    var pending = state.PendingUpdate;

                    if (pending is null || pending.Update.OperationId != rejected.OperationId)
                    {
                        return (data, false);
                    }

                    if (!pending.CanDiscard)
                    {
                        throw new InvalidOperationException("Legacy pending MLS update requires recovery.");
                    }

                    var updated = state with
                    {
                        PendingUpdate = null
                    };

                    return (JsonSerializer.SerializeToUtf8Bytes(updated), true);
                }
                finally
                {
                    ClearGroupSecrets(state);
                }
            },
            cancellationToken);
    }
}