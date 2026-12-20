using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AeroChat.Services;
using AeroChat.Shared.Crypto;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;

//this is counter of programmer who tried understand this code: 6
// if you cound't please increase it.

namespace AeroChat.Crypto;

internal sealed class MlsRosterChangedException() : InvalidOperationException("MLS membership has changed.");

internal sealed partial class MlsGroupService(
    string serverAddress,
    int userId,
    Guid deviceId,
    MlsDeviceClient deviceClient,
    MlsKeyPackageClient keyPackageClient,
    DeviceKeyStore deviceKeyStore,
    DeviceTrustStore trustStore,
    MlsGroupStore groupStore,
    MlsGroupClient groupClient,
    MlsKeyPackageStore keyPackageStore,
    Func<int, CancellationToken, Task<ChatDto>> reloadChat)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<MlsGroupInvitation> PrepareGroupAsync(ChatDto chat, Guid operationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat.Id);

        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid operation identifier.");
        }

        var devices = await deviceClient.GetChatDevicesAsync(chat.Id, cancellationToken);

        var memberIds = chat.Members.Select(member => member.Id).ToHashSet();

        if (!memberIds.SetEquals(devices.Select(device => device.UserId)))
        {
            throw new CryptographicException("Chat membership mismatch.");
        }

        if (devices.Select(device => device.DeviceId).Distinct().Count() != devices.Count)
        {
            throw new InvalidDataException("Duplicate MLS device identifier.");
        }

        var currentDevice = devices.SingleOrDefault(device => device.UserId == userId && device.DeviceId == deviceId);

        if (currentDevice is null)
        {
            throw new InvalidDataException("Current device is missing from the chat.");
        }

        var publicKey = await deviceKeyStore.GetOrCreatePublicKeyAsync(serverAddress, deviceId, cancellationToken);

        if (!CryptographicOperations.FixedTimeEquals(currentDevice.IdentityPublicKey, publicKey))
        {
            throw new CryptographicException("Current device identity mismatch.");
        }

        var packages = new List<KeyPackage>();
        var recipients = new List<MlsRecipient>();

        foreach (var device in devices)
        {
            if (device.DeviceId == deviceId)
            {
                continue;
            }

            var requestId = CreateClaimRequestId(operationId, device.UserId, device.DeviceId);

            var response = await keyPackageClient.ClaimAsync(device, trustStore, requestId, cancellationToken);

            if (response is null)
            {
                throw new InvalidOperationException("No available MLS KeyPackage.");
            }

            var reader = new TlsReader(response.PublicPackage);
            var package = KeyPackage.ReadFrom(reader);

            if (!reader.IsEmpty)
            {
                throw new InvalidDataException("Unexpected KeyPackage data.");
            }

            packages.Add(package);

            recipients.Add(new MlsRecipient(device.UserId, device.DeviceId, response.Reference, response.PublicPackage, response.IdentitySignature));
        }

        if (packages.Count == 0)
        {
            throw new InvalidOperationException("No devices available for invitation.");
        }

        return await groupStore.UpdateAsync<MlsGroupInvitation>(chat.Id, currentState =>
            {
                if (currentState is not null)
                {
                    throw new InvalidOperationException("MLS group already exists locally.");
                }

                return CreateGroup(operationId, packages, recipients);
            },
            cancellationToken);
    }
    private (byte[] NewState, MlsGroupInvitation Result) CreateGroup(Guid operationId, List<KeyPackage> packages, List<MlsRecipient> recipients)
    {
        var cipherSuite = new CipherSuite0x0001();

        var (privateKey, publicKey) = cipherSuite.GenerateSignatureKeyPair();

        try
        {
            var identity = Encoding.UTF8.GetBytes(deviceId.ToString("N"));

            var group = MlsGroup.CreateGroup(cipherSuite, identity, privateKey, publicKey);

            var proposals = group.ProposeAdd(packages.ToArray());

            var (_, welcome) = group.Commit(proposals);

            if (welcome is null)
            {
                throw new CryptographicException("Failed to create MLS Welcome.");
            }

            group.MergePendingCommit();

            var invitation = new MlsGroupInvitation(
                operationId,
                group.GroupId,
                group.Epoch,
                TlsCodec.Serialize(welcome.WriteTo),
                publicKey,
                recipients.ToArray()
            );

            var exportedState = group.Export();

            try
            {
                var owners = recipients.ToDictionary(recipient => recipient.DeviceId, recipient => recipient.UserId);

                owners.Add(deviceId, userId);

                var state = new MlsLocalGroupState(exportedState, invitation)
                {
                    DeviceOwners = owners
                };

                var serializedState = JsonSerializer.SerializeToUtf8Bytes(state);

                return (serializedState, invitation);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(exportedState);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    private static Guid CreateClaimRequestId(Guid operationId, int targetUserId, Guid targetDeviceId)
    {
        var identity = FormattableString.Invariant($"Uchat.Mls.Claim.v1\n{operationId:N}\n{targetUserId}\n{targetDeviceId:N}");

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));

        return new Guid(hash.AsSpan(0, 16));
    }

    private async Task<(bool Exists, MlsGroupInvitation? Pending)> GetGroupStatusAsync(int chatId, CancellationToken cancellationToken)
    {
        return await groupStore.ReadAsync<(bool Exists, MlsGroupInvitation? Pending)>(chatId, data =>
                {
                    if (data is null)
                    {
                        return (false, null);
                    }

                    var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

                    if (state.GroupState is not { Length: > 0 })
                    {
                        throw new InvalidDataException("Missing MLS group state.");
                    }

                    try
                    {
                        return (true, state.PendingInvitation);
                    }
                    finally
                    {
                        ClearGroupSecrets(state);
                    }
                },
            cancellationToken
        );
    }

    private async Task PublishInvitationAsync(int chatId, MlsGroupInvitation invitation, CancellationToken cancellationToken)
    {
        var payload = new MlsInvitationPayload(chatId, userId, deviceId, invitation);

        var serialized = JsonSerializer.SerializeToUtf8Bytes(payload);

        var signature = await deviceKeyStore.SignInvitationAsync(serverAddress, deviceId, serialized, cancellationToken);

        var request = new PublishMlsGroupRequest(serialized, signature);

        await groupClient.PublishAsync(chatId, request, cancellationToken);

        await ConfirmPublicationAsync(chatId, invitation.OperationId, cancellationToken);
    }

    private async Task ConfirmPublicationAsync(int chatId, Guid operationId, CancellationToken cancellationToken)
    {
        await groupStore.UpdateAsync<bool>(chatId, data =>
        {
            if (data is null)
            {
                throw new InvalidDataException("Missing local MLS group.");
            }

            var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

            try
            {
                if (state.PendingInvitation is null)
                {
                    return (data, true);
                }

                if (state.PendingInvitation.OperationId != operationId)
                {
                    throw new InvalidOperationException("MLS operation mismatch.");
                }

                var confirmed = state with
                {
                    PendingInvitation = null
                };

                return (JsonSerializer.SerializeToUtf8Bytes(confirmed), true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(state.GroupState);
            }
        },
        cancellationToken);
    }

    private async Task ProcessWelcomeAsync(ChatDto chat, MlsGroupResponse response, MlsGroupReservation reservation, CancellationToken cancellationToken)
    {
        var devices = await deviceClient.GetChatDevicesAsync(chat.Id, cancellationToken);

        var creator = devices.SingleOrDefault(device =>
            device.UserId == response.CreatorUserId &&
            device.DeviceId == response.CreatorDeviceId)
                ?? throw new CryptographicException("Unknown MLS group creator.");

        var trustedKey = await trustStore.GetTrustedKeyAsync(creator.UserId, creator.DeviceId, cancellationToken);

        if (trustedKey is not null && !CryptographicOperations.FixedTimeEquals(trustedKey, creator.IdentityPublicKey))
        {
            throw new CryptographicException("Group creator identity changed.");
        }
        if (!MlsInvitationProof.Verify(response.Payload, trustedKey ?? creator.IdentityPublicKey, response.Signature))
        {
            throw new CryptographicException("Invalid MLS invitation signature.");
        }

        var payload = JsonSerializer.Deserialize<MlsInvitationPayload>(response.Payload) ?? throw new InvalidDataException("Invalid MLS invitation.");

        var invitation = payload.Invitation;

        if (payload.ChatId != chat.Id ||
            payload.CreatorUserId != creator.UserId ||
            payload.CreatorDeviceId != creator.DeviceId ||
            reservation.CreatorUserId != creator.UserId ||
            reservation.CreatorDeviceId != creator.DeviceId ||
            invitation is null ||
            invitation.OperationId != reservation.OperationId ||
            invitation.Recipients is not { Length: > 0 } ||
            invitation.Recipients.Any(recipient => recipient is null) ||
            invitation.GroupId is not { Length: > 0 } ||
            invitation.Welcome is not { Length: > 0 } ||
            invitation.CreatorSigningPublicKey?.Length != 32)
        {
            throw new CryptographicException("MLS invitation metadata mismatch.");
        }

        var recipient = invitation.Recipients.SingleOrDefault(recipient =>
            recipient.UserId == userId &&
            recipient.DeviceId == deviceId)
                ?? throw new CryptographicException("Current device was not invited.");

        using var package = await keyPackageStore.LoadAsync(recipient.Reference, cancellationToken)
            ?? throw new CryptographicException("Missing private KeyPackage.");

        if (!package.ExportPublic().SequenceEqual(recipient.PublicPackage))
        {
            throw new CryptographicException("Local KeyPackage mismatch.");
        }

        var cipherSuite = new CipherSuite0x0001();

        var reader = new TlsReader(invitation.Welcome);

        var welcome = Welcome.ReadFrom(reader);

        if (!reader.IsEmpty)
        {
            throw new InvalidDataException("Unexpected Welcome data.");
        }

        var group = MlsGroup.ProcessWelcome(cipherSuite, welcome, package.Package, package.InitPrivateKey, package.HpkePrivateKey, package.SigningPrivateKey);

        if (!group.GroupId.SequenceEqual(invitation.GroupId) || group.Epoch != invitation.Epoch)
        {
            throw new CryptographicException("MLS group state mismatch.");
        }

        var initialDeviceIds = invitation.Recipients.Select(recipient => recipient.DeviceId).ToHashSet();

        initialDeviceIds.Add(creator.DeviceId);

        var initialDevices = devices.Where(device => initialDeviceIds.Contains(device.DeviceId)).ToList();

        if (initialDevices.Count != initialDeviceIds.Count)
        {
            throw new CryptographicException("Missing initial MLS participant identity.");
        }

        await ValidateGroupMembersAsync(chat, group, invitation, creator, initialDevices, cancellationToken);

        await SaveJoinedGroupAsync(chat.Id, group, initialDevices, cancellationToken);

        await keyPackageStore.DeleteAsync(recipient.Reference, cancellationToken);
    }

    private async Task ValidateGroupMembersAsync(
        ChatDto chat,
        MlsGroup group,
        MlsGroupInvitation invitation,
        MlsDeviceResponse creator,
        List<MlsDeviceResponse> devices,
        CancellationToken cancellationToken)
    {
        var memberIds = chat.Members.Select(member => member.Id).ToHashSet();

        if (devices.Any(device => !memberIds.Contains(device.UserId)))
        {
            throw new CryptographicException("Chat membership mismatch.");
        }

        if (devices.Select(device => device.DeviceId).Distinct().Count() != devices.Count)
        {
            throw new CryptographicException("Duplicate device identity.");
        }

        var expectedKeys = new Dictionary<Guid, byte[]>
        {
            [creator.DeviceId] = invitation.CreatorSigningPublicKey
        };

        var now = TimeProvider.System.GetUtcNow();

        foreach (var recipient in invitation.Recipients)
        {
            var device = devices.SingleOrDefault(device =>
                device.UserId == recipient.UserId &&
                device.DeviceId == recipient.DeviceId)
                    ?? throw new CryptographicException("Unknown MLS participant.");

            if (!KeyPackageProof.Verify(device.UserId, device.DeviceId, recipient.PublicPackage, device.IdentityPublicKey, recipient.IdentitySignature))
            {
                throw new CryptographicException("Invalid participant identity signature.");
            }

            var (reference, _) = KeyPackageValidator.Validate(recipient.PublicPackage, device.DeviceId, now);

            if (!string.Equals(reference, recipient.Reference, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException("Participant KeyPackage reference mismatch.");
            }

            var reader = new TlsReader(recipient.PublicPackage);
            var package = KeyPackage.ReadFrom(reader);

            if (!expectedKeys.TryAdd(device.DeviceId, package.LeafNode.SignatureKey))
            {
                throw new CryptographicException("Duplicate MLS participant.");
            }
        }

        var members = group.GetMembers();

        if (members.Count != expectedKeys.Count || members.Count != devices.Count)
        {
            throw new CryptographicException("Unexpected MLS group size.");
        }

        foreach (var (leafIndex, identity) in members)
        {
            var identityText = Encoding.UTF8.GetString(identity);

            if (!Guid.TryParseExact(identityText, "N", out var memberId) || !expectedKeys.Remove(memberId, out var expectedKey))
            {
                throw new CryptographicException("Unknown MLS leaf identity.");
            }

            var leaf = group.Tree.GetLeaf(leafIndex) ?? throw new CryptographicException("Missing MLS leaf.");

            if (!CryptographicOperations.FixedTimeEquals(leaf.SignatureKey, expectedKey))
            {
                throw new CryptographicException("MLS leaf signing key mismatch.");
            }

            if (leafIndex == group.MyLeafIndex && memberId != deviceId)
            {
                throw new CryptographicException("Local MLS identity mismatch.");
            }
        }

        foreach (var device in devices)
        {
            if (device.DeviceId == deviceId)
            {
                continue;
            }

            await trustStore.TrustOrVerifyAsync(device, cancellationToken);
        }
    }

    private async Task SaveJoinedGroupAsync(int chatId, MlsGroup group, List<MlsDeviceResponse> devices, CancellationToken cancellationToken)
    {
        var exportedState = group.Export();

        try
        {
            await groupStore.UpdateAsync<bool>(chatId, currentState =>
                {
                    if (currentState is not null)
                    {
                        throw new InvalidOperationException("MLS group already exists.");
                    }

                    var state = new MlsLocalGroupState(exportedState, null)
                    {
                        DeviceOwners = devices.ToDictionary(device => device.DeviceId, device => device.UserId)
                    };

                    return (JsonSerializer.SerializeToUtf8Bytes(state), true);
                },
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(exportedState);
        }
    }

    public async Task<bool> EnsureGroupAsync(ChatDto chat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);

        await _gate.WaitAsync(cancellationToken);

        try
        {
            var status = await GetGroupStatusAsync(chat.Id, cancellationToken);

            if (status.Exists && status.Pending is null)
            {
                return true;
            }

            var reservation = await groupClient.ReserveAsync(chat.Id, cancellationToken);

            var isCreator = reservation.CreatorUserId == userId && reservation.CreatorDeviceId == deviceId;

            if (status.Pending is not null)
            {
                if (!isCreator || status.Pending.OperationId != reservation.OperationId)
                {
                    throw new InvalidOperationException("Pending MLS reservation has been replaced.");
                }

                await PublishInvitationAsync(chat.Id, status.Pending, cancellationToken);

                return true;
            }

            if (!reservation.Published)
            {
                if (!isCreator)
                {
                    return false;
                }

                var invitation = await PrepareGroupAsync(chat, reservation.OperationId, cancellationToken);

                await PublishInvitationAsync(chat.Id, invitation, cancellationToken);

                return true;
            }

            if (isCreator)
            {
                throw new CryptographicException("Creator MLS state is missing.");
            }

            var response = await groupClient.GetAsync(chat.Id, cancellationToken);

            if (response is null)
            {
                return await TryJoinFromUpdatesAsync(chat.Id, cancellationToken);
            }

            await ProcessWelcomeAsync(chat, response, reservation, cancellationToken);

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Dictionary<Guid, int>> GetGroupOwnersAsync(int chatId, CancellationToken cancellationToken = default)
    {
        return await groupStore.ReadAsync<Dictionary<Guid, int>>(chatId, data =>
            {
                if (data is null)
                {
                    throw new InvalidOperationException("MLS group is missing.");
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                        ?? throw new InvalidDataException("Invalid MLS state.");

                try
                {
                    if (state.DeviceOwners.Count == 0)
                    {
                        throw new CryptographicException("Missing MLS device owners.");
                    }

                    return state.DeviceOwners;
                }
                finally
                {
                    ClearGroupSecrets(state);
                }
            },
            cancellationToken);
    }
    public async Task ValidateCurrentMembersAsync(ChatDto chat, CancellationToken cancellationToken = default)
    {
        var devices = await deviceClient.GetChatDevicesAsync(chat.Id, cancellationToken);

        var owners = await GetGroupOwnersAsync(chat.Id, cancellationToken);


        var current = devices.Select(device => (device.DeviceId, device.UserId)).ToHashSet();

        var expected = owners.Select(owner => (owner.Key, owner.Value)).ToHashSet();

        if (devices.Count != current.Count ||
            !current.SetEquals(expected) ||
            !chat.Members.Select(member => member.Id).ToHashSet().SetEquals(owners.Values))
        {
            throw new MlsRosterChangedException();
        }
    }
}