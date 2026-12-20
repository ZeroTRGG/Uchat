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
    private static Dictionary<Guid, uint> GetLeafIndices(MlsGroup group)
    {
        var indices = new Dictionary<Guid, uint>();

        foreach (var (leafIndex, identity) in group.GetMembers())
        {
            var identityText = Encoding.UTF8.GetString(identity);

            if (!Guid.TryParseExact(identityText, "N", out var memberDeviceId) || memberDeviceId == Guid.Empty || !indices.TryAdd(memberDeviceId, leafIndex))
            {
                throw new CryptographicException("Invalid MLS leaf identity.");
            }
        }

        return indices;
    }

    private static MlsGroupMember[] GetGroupMembers(MlsGroup group, IReadOnlyDictionary<Guid, int> owners)
    {
        var indices = GetLeafIndices(group);

        if (indices.Count != owners.Count)
        {
            throw new CryptographicException("Unexpected MLS group size.");
        }

        var members = new List<MlsGroupMember>(owners.Count);

        foreach (var (memberDeviceId, leafIndex) in indices)
        {
            if (!owners.TryGetValue(memberDeviceId, out var ownerId))
            {
                throw new CryptographicException("Unknown MLS device owner.");
            }

            var leaf = group.Tree.GetLeaf(leafIndex) ?? throw new CryptographicException("Missing MLS leaf.");

            members.Add(new MlsGroupMember(ownerId, memberDeviceId, leaf.SignatureKey.ToArray()));
        }

        return members.ToArray();
    }

    private async Task<Dictionary<Guid, MlsDeviceResponse>> GetUpdateDevicesAsync(ChatDto chat, CancellationToken cancellationToken)
    {
        var devices = await deviceClient.GetChatDevicesAsync(chat.Id, cancellationToken);

        var members = chat.Members.Select(member => member.Id).ToHashSet();

        if (!members.SetEquals(devices.Select(device => device.UserId)))
        {
            throw new MlsRosterChangedException();
        }

        var result = new Dictionary<Guid, MlsDeviceResponse>();

        foreach (var device in devices)
        {
            if (device.DeviceId == Guid.Empty || device.IdentityPublicKey is not { Length: 32 } || !result.TryAdd(device.DeviceId, device))
            {
                throw new CryptographicException("Invalid MLS device.");
            }

            if (device.DeviceId == deviceId)
            {
                continue;
            }

            var trustedKey = await trustStore.GetTrustedKeyAsync(device.UserId, device.DeviceId, cancellationToken);

            if (trustedKey is not null && !CryptographicOperations.FixedTimeEquals(trustedKey, device.IdentityPublicKey))
            {
                throw new CryptographicException("Device identity has changed.");
            }
        }

        if (!result.TryGetValue(deviceId, out var currentDevice) || currentDevice.UserId != userId)
        {
            throw new CryptographicException("Current MLS device is missing.");
        }

        var publicKey = await deviceKeyStore.GetOrCreatePublicKeyAsync(serverAddress, deviceId, cancellationToken);

        if (!CryptographicOperations.FixedTimeEquals(publicKey, currentDevice.IdentityPublicKey))
        {
            throw new CryptographicException("Local device identity mismatch.");
        }

        return result;
    }

    private async Task<MlsRecipient[]> ClaimUpdatePackagesAsync(
        Guid operationId,
        IReadOnlyCollection<MlsDeviceResponse> addedDevices,
        CancellationToken cancellationToken
    )
    {
        var recipients = new List<MlsRecipient>(addedDevices.Count);

        foreach (var device in addedDevices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var requestId = CreateClaimRequestId(operationId, device.UserId, device.DeviceId);

            var package = await keyPackageClient.ClaimAsync(device, trustStore, requestId, cancellationToken);

            if (package is null)
            {
                throw new InvalidOperationException("No available MLS KeyPackage.");
            }

            recipients.Add(new MlsRecipient(device.UserId, device.DeviceId, package.Reference, package.PublicPackage, package.IdentitySignature));
        }

        return recipients.ToArray();
    }


    private (PendingMlsGroupUpdate Pending, byte[] CurrentState) CreatePendingUpdate(
        int chatId,
        Guid operationId,
        MlsLocalGroupState state,
        IReadOnlyDictionary<Guid, int> nextOwners,
        MlsRecipient[] addedRecipients
    )
    {
        var cipherSuite = new CipherSuite0x0001();

        var group = MlsGroup.Import(state.GroupState, cipherSuite);

        var previousEpoch = group.Epoch;

        var indices = GetLeafIndices(group);

        if (!indices.Keys.ToHashSet().SetEquals(state.DeviceOwners.Keys))
        {
            throw new CryptographicException("Local MLS membership mismatch.");
        }

        if (!indices.TryGetValue(deviceId, out var ownIndex) || ownIndex != group.MyLeafIndex || !nextOwners.TryGetValue(deviceId, out var ownUserId) || ownUserId != userId)
        {
            throw new CryptographicException("Invalid local MLS identity.");
        }

        var proposals = new List<Proposal>();

        foreach (var (memberDeviceId, leafIndex) in indices)
        {
            if (nextOwners.ContainsKey(memberDeviceId))
            {
                continue;
            }

            proposals.Add(group.ProposeRemove(leafIndex));
        }

        var packages = new List<KeyPackage>();

        foreach (var recipient in addedRecipients)
        {
            var reader = new TlsReader(recipient.PublicPackage);

            var package = KeyPackage.ReadFrom(reader);

            if (!reader.IsEmpty)
            {
                throw new InvalidDataException("Unexpected KeyPackage data.");
            }

            packages.Add(package);
        }

        if (packages.Count > 0)
        {
            proposals.AddRange(group.ProposeAdd(packages.ToArray()));
        }

        if (proposals.Count == 0)
        {
            throw new InvalidOperationException("MLS membership has not changed.");
        }

        var (commit, welcome) = group.Commit(proposals);

        if (addedRecipients.Length > 0 && welcome is null)
        {
            throw new CryptographicException("Missing MLS Welcome.");
        }

        var commitBytes = TlsCodec.Serialize(commit.WriteTo);

        var welcomeBytes = welcome is null ? null : TlsCodec.Serialize(welcome.WriteTo);

        var currentState = group.Export();

        try
        {
            group.MergePendingCommit();

            if (group.Epoch != checked(previousEpoch + 1))
            {
                throw new CryptographicException("Unexpected MLS epoch.");
            }

            var members = GetGroupMembers(group, nextOwners);

            var update = new MlsGroupUpdatePayload(
                operationId,
                chatId,
                userId,
                deviceId,
                group.GroupId.ToArray(),
                previousEpoch,
                group.Epoch,
                commitBytes,
                welcomeBytes,
                addedRecipients,
                members
            );

            var pending = new PendingMlsGroupUpdate(update, group.Export(), CanDiscard: true);

            return (pending, currentState);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(currentState);
            throw;
        }
    }

    public async Task<MlsGroupUpdatePayload?> PrepareUpdateAsync(ChatDto chat, Guid operationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat.Id);

        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid operation identifier.");
        }

        await _gate.WaitAsync(cancellationToken);

        try
        {
            var snapshot = await groupStore.ReadAsync(chat.Id, data =>
                {
                    if (data is null)
                    {
                        throw new InvalidOperationException("MLS group is missing.");
                    }

                    var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

                    try
                    {
                        if (state.PendingInvitation is not null)
                        {
                            throw new InvalidOperationException("MLS group is not published.");
                        }

                        var group = MlsGroup.Import(state.GroupState, new CipherSuite0x0001());

                        return (
                            Owners: state.DeviceOwners,
                            Epoch: group.Epoch,
                            GroupId: group.GroupId.ToArray(),
                            Pending: state.PendingUpdate?.Update
                        );
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(state.GroupState);

                        if (state.PendingUpdate is not null)
                        {
                            CryptographicOperations.ZeroMemory(state.PendingUpdate.NextGroupState);
                        }
                    }
                },
                cancellationToken);

            if (snapshot.Pending is not null)
            {
                return snapshot.Pending;
            }

            var devices = await GetUpdateDevicesAsync(chat, cancellationToken);

            var nextOwners = devices.ToDictionary(pair => pair.Key, pair => pair.Value.UserId);

            foreach (var (memberDeviceId, ownerId) in snapshot.Owners)
            {
                if (nextOwners.TryGetValue(memberDeviceId, out var nextOwnerId) && nextOwnerId != ownerId)
                {
                    throw new CryptographicException("MLS device owner changed.");
                }
            }

            var addedDevices = devices.Values.Where(device => !snapshot.Owners.ContainsKey(device.DeviceId)).ToArray();

            var removedDevices = snapshot.Owners.Keys.Except(nextOwners.Keys).ToArray();

            if (addedDevices.Length == 0 && removedDevices.Length == 0)
            {
                return null;
            }

            var recipients = await ClaimUpdatePackagesAsync(operationId, addedDevices, cancellationToken);

            return await groupStore.UpdateAsync<MlsGroupUpdatePayload>(chat.Id, data =>
                {
                    if (data is null)
                    {
                        throw new InvalidOperationException("MLS group is missing.");
                    }

                    var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

                    try
                    {
                        if (state.PendingInvitation is not null)
                        {
                            throw new InvalidOperationException("MLS group is not published.");
                        }

                        if (state.PendingUpdate is not null)
                        {
                            return (data, state.PendingUpdate.Update);
                        }

                        var currentGroup = MlsGroup.Import(state.GroupState, new CipherSuite0x0001());

                        if (currentGroup.Epoch != snapshot.Epoch ||
                            !currentGroup.GroupId.SequenceEqual(
                                snapshot.GroupId) ||
                            state.DeviceOwners.Count !=
                                snapshot.Owners.Count ||
                            state.DeviceOwners.Any(pair =>
                                !snapshot.Owners.TryGetValue(
                                    pair.Key,
                                    out var ownerId) ||
                                pair.Value != ownerId)
                            )
                        {
                            throw new InvalidOperationException("MLS group changed during update.");
                        }

                        var (pending, currentState) = CreatePendingUpdate(chat.Id, operationId, state, nextOwners, recipients);

                        try
                        {
                            var updatedState = state with
                            {
                                GroupState = currentState,
                                PendingUpdate = pending
                            };

                            var serialized = JsonSerializer.SerializeToUtf8Bytes(updatedState);

                            return (serialized, pending.Update);
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(currentState);
                            CryptographicOperations.ZeroMemory(pending.NextGroupState);
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(state.GroupState);

                        if (state.PendingUpdate is not null)
                        {
                            CryptographicOperations.ZeroMemory(state.PendingUpdate.NextGroupState);
                        }
                    }
                },
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> PublishPreparedUpdateAsync(MlsGroupUpdatePayload update, CancellationToken cancellationToken)
    {
        if (update.AuthorUserId != userId || update.AuthorDeviceId != deviceId)
        {
            throw new CryptographicException("Invalid MLS update author.");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(update);

        var signature = await deviceKeyStore.SignGroupUpdateAsync(serverAddress, deviceId, payload, cancellationToken);

        var request = new PublishMlsGroupUpdateRequest(payload, signature);

        return await groupClient.PublishUpdateAsync(update.ChatId, request, cancellationToken);
    }
}