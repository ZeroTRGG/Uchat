using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;

namespace AeroChat.Crypto;

internal sealed record DecryptedMlsMessage(
    Guid MessageId,
    Guid SenderDeviceId,
    string Body,
    int? EditMessageId = null,
    long? ExpectedVersion = null
);

internal sealed record MlsMessagePayload(
    Guid MessageId,
    int ChatId,
    string Body,
    int? EditMessageId = null,
    long? ExpectedVersion = null
);

internal sealed class MlsMessageService(MlsGroupStore groupStore, Guid deviceId, TimeProvider timeProvider)
{
    private const int MaxBodyLength = 4000;

    private const int MaxEncodedLength = 128 * 1024;

    private const string MessagePrefix = "mls:v1:";

    private Task<TResult> UpdateGroupAsync<TResult>(int chatId, Func<MlsGroup, MlsLocalGroupState, TResult> operation, CancellationToken cancellationToken)
    {
        return groupStore.UpdateAsync<TResult>(chatId, data =>
            {
                if (data is null)
                {
                    throw new InvalidOperationException("MLS group is not initialized.");
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

                if (state.GroupState is not { Length: > 0 })
                {
                    throw new InvalidDataException("Missing MLS group state.");
                }

                try
                {
                    if (state.PendingInvitation is not null)
                    {
                        throw new InvalidOperationException("MLS group is not published.");
                    }

                    var cipherSuite = new CipherSuite0x0001();

                    var group = MlsGroup.Import(state.GroupState, cipherSuite);

                    var result = operation(group, state);

                    var exportedState = group.Export();

                    try
                    {
                        var updatedState = state with
                        {
                            GroupState = exportedState
                        };

                        return (JsonSerializer.SerializeToUtf8Bytes(updatedState), result);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(exportedState);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(state.GroupState);
                }
            },
            cancellationToken);
    }

    public Task<string> EncryptAsync(
        int chatId,
        Guid messageId,
        string body,
        CancellationToken cancellationToken = default,
        int? editMessageId = null,
        long? expectedVersion = null
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message identifier.");
        }
        if (editMessageId.HasValue != expectedVersion.HasValue || editMessageId is <= 0 || expectedVersion is <= 0)
        {
            throw new ArgumentException("Invalid edit metadata.");
        }

        if (body.Length > MaxBodyLength)
        {
            throw new ArgumentException("Message is too long.");
        }

        return UpdateGroupAsync(chatId, (group, state) =>
            {
                var existing = state.Messages.SingleOrDefault(message => message.MessageId == messageId && message.SenderDeviceId == deviceId);

                if (existing is not null)
                {
                    if (existing.Body != body || existing.EditMessageId != editMessageId || existing.ExpectedVersion != expectedVersion)
                    {
                        throw new InvalidOperationException("Message identifier has already been used.");
                    }

                    return existing.EncryptedBody;
                }

                var payload = new MlsMessagePayload(messageId, chatId, body, editMessageId, expectedVersion);

                var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload);

                try
                {
                    var enrypted = group.EncryptApplicationMessage(plaintext);

                    var serialized = TlsCodec.Serialize(enrypted.WriteTo);

                    var encode = MessagePrefix + Convert.ToBase64String(serialized);

                    if (encode.Length > MaxEncodedLength)
                    {
                        throw new InvalidDataException("Encrypted message is too large.");
                    }

                    state.Messages.Add(new MlsLocalMessage(
                        messageId,
                        deviceId,
                        body,
                        encode,
                        timeProvider.GetUtcNow().UtcDateTime,
                        Pending: true,
                        EditMessageId: editMessageId,
                        ExpectedVersion: expectedVersion)
                    );

                    return encode;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            },
            cancellationToken);
    }

    public Task<DecryptedMlsMessage> DecryptAsync(int chatId, string encryptedBody, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedBody);

        if (encryptedBody.Length > MaxEncodedLength || !encryptedBody.StartsWith(MessagePrefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Invalid encrypted message format.");
        }

        var serialized = Convert.FromBase64String(encryptedBody[MessagePrefix.Length..]);

        return UpdateGroupAsync(chatId, (group, state) =>
            {
                var existing = state.Messages.FirstOrDefault(message => string.Equals(message.EncryptedBody, encryptedBody, StringComparison.Ordinal));

                if (existing is not null)
                {
                    return new DecryptedMlsMessage(existing.MessageId, existing.SenderDeviceId, existing.Body, existing.EditMessageId, existing.ExpectedVersion);
                }

                var reader = new TlsReader(serialized);

                var message = PrivateMessage.ReadFrom(reader);

                if (!reader.IsEmpty)
                {
                    throw new InvalidDataException("Unexpected MLS message data.");
                }

                var (plaintext, senderIndex) = group.DecryptApplicationMessage(message);

                try
                {
                    var payload = JsonSerializer.Deserialize<MlsMessagePayload>(plaintext)
                            ?? throw new InvalidDataException("Invalid MLS message payload.");

                    if (payload.ChatId != chatId ||
                        payload.MessageId == Guid.Empty ||
                        string.IsNullOrWhiteSpace(payload.Body) ||
                        payload.Body.Length > MaxBodyLength ||
                        payload.EditMessageId.HasValue != payload.ExpectedVersion.HasValue ||
                        payload.EditMessageId is <= 0 ||
                        payload.ExpectedVersion is <= 0
                    )
                    {
                        throw new InvalidDataException("Invalid decrypted message.");
                    }

                    var leaf = group.Tree.GetLeaf(senderIndex) ?? throw new CryptographicException("Unknown MLS sender.");

                    if (leaf.Credential is not BasicCredential credential)
                    {
                        throw new CryptographicException("Invalid MLS sender credential.");
                    }

                    var identity = Encoding.UTF8.GetString(credential.Identity);

                    if (!Guid.TryParseExact(identity, "N", out var senderDeviceId) || senderDeviceId == Guid.Empty)
                    {
                        throw new CryptographicException("Invalid sender device identifier.");
                    }


                    var duplicate = state.Messages.Any(message => message.MessageId == payload.MessageId && message.SenderDeviceId == senderDeviceId);

                    if (duplicate)
                    {
                        throw new CryptographicException("Conflicting MLS message identifier.");
                    }

                    state.Messages.Add(new MlsLocalMessage(
                        payload.MessageId,
                        senderDeviceId,
                        payload.Body,
                        encryptedBody,
                        timeProvider.GetUtcNow().UtcDateTime,
                        Pending: false,
                        EditMessageId: payload.EditMessageId,
                        ExpectedVersion: payload.ExpectedVersion)
                    );

                    return new DecryptedMlsMessage(payload.MessageId, senderDeviceId, payload.Body, payload.EditMessageId, payload.ExpectedVersion);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            },
            cancellationToken);
    }

    public async Task MarkAsSentAsync(int chatId, Guid messageId, CancellationToken cancellationToken = default)
    {
        await groupStore.UpdateAsync<bool>(chatId, data =>
            {
                if (data is null)
                {
                    throw new InvalidOperationException("MLS group is not initialized.");
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data)
                        ?? throw new InvalidDataException("Invalid local MLS state.");

                try
                {
                    var index = state.Messages.FindIndex(message => message.MessageId == messageId && message.SenderDeviceId == deviceId);

                    if (index < 0)
                    {
                        throw new InvalidOperationException("Unknown outgoing message.");
                    }

                    var message = state.Messages[index];

                    state.Messages[index] = message with
                    {
                        Pending = false
                    };

                    return (JsonSerializer.SerializeToUtf8Bytes(state), true);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(state.GroupState);
                }
            },
            cancellationToken);
    }

    public Task<MlsLocalMessage[]> GetPendingMessagesAsync(int chatId, CancellationToken cancellationToken = default)
    {
        return groupStore.ReadAsync<MlsLocalMessage[]>(chatId, data =>
            {
                if (data is null)
                {
                    return [];
                }

                var state = JsonSerializer.Deserialize<MlsLocalGroupState>(data) ?? throw new InvalidDataException("Invalid local MLS state.");

                try
                {
                    return state.Messages.Where(message =>
                        message.Pending &&
                        message.SenderDeviceId == deviceId
                            ).OrderBy(message => message.CreatedAt).ToArray();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(state.GroupState);
                }
            },
            cancellationToken);
    }
}