using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;
using AeroChat.Shared.Crypto;

namespace AeroChat.Crypto;

internal sealed record DecryptedMlsMessage(
    Guid MessageId,
    Guid SenderDeviceId,
    string Body,
    int? EditMessageId = null,
    long? ExpectedVersion = null,
    MlsAttachment[]? Attachments = null
);

internal sealed record MlsMessagePayload(
    Guid MessageId,
    int ChatId,
    string Body,
    int? EditMessageId = null,
    long? ExpectedVersion = null,
    MlsAttachment[]? Attachments = null
);

internal sealed class MlsMessageService(MlsGroupStore groupStore, Guid deviceId, TimeProvider timeProvider)
{
    private const int MaxBodyLength = MlsMessageDefaults.MaxBodyLength;

    private const int MaxEncodedLength = MlsMessageDefaults.MaxEncodedLength;

    private const string MessagePrefix = MlsMessageDefaults.Prefix;

    private const int MaxFileNameLength = 255;

    private const int MaxMimeTypeLength = 127;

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
                    if (state.PendingUpdate is not null)
                    {
                        CryptographicOperations.ZeroMemory(state.PendingUpdate.NextGroupState);
                    }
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
        long? expectedVersion = null,
        MlsAttachment[]? attachments = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message identifier.");
        }
        if (editMessageId.HasValue != expectedVersion.HasValue || editMessageId is <= 0 || expectedVersion is <= 0)
        {
            throw new ArgumentException("Invalid edit metadata.");
        }

        ValidateContent(body, attachments);

        return UpdateGroupAsync(chatId, (group, state) =>
            {
                if (state.PendingUpdate is not null)
                {
                    throw new InvalidOperationException("MLS membership update is pending.");
                }

                var existing = state.Messages.SingleOrDefault(message => message.MessageId == messageId && message.SenderDeviceId == deviceId);

                if (existing is not null)
                {
                    if (existing.Body != body ||
                        existing.EditMessageId != editMessageId ||
                        existing.ExpectedVersion != expectedVersion ||
                        !AttachmentsEqual(existing.Attachments, attachments))
                    {
                        throw new InvalidOperationException("Message identifier has already been used.");
                    }

                    return existing.EncryptedBody;
                }

                var payload = new MlsMessagePayload(messageId, chatId, body, editMessageId, expectedVersion, attachments);

                var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload);

                try
                {
                    var encrypted = group.EncryptApplicationMessage(plaintext);

                    var serialized = TlsCodec.Serialize(encrypted.WriteTo);

                    var encoded = MessagePrefix + Convert.ToBase64String(serialized);

                    if (encoded.Length > MaxEncodedLength)
                    {
                        throw new InvalidDataException("Encrypted message is too large.");
                    }

                    state.Messages.Add(new MlsLocalMessage(
                        messageId,
                        deviceId,
                        body,
                        encoded,
                        timeProvider.GetUtcNow().UtcDateTime,
                        Pending: true,
                        EditMessageId: editMessageId,
                        ExpectedVersion: expectedVersion,
                        Attachments: attachments));

                    return encoded;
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
                    return new DecryptedMlsMessage(
                        existing.MessageId,
                        existing.SenderDeviceId,
                        existing.Body,
                        existing.EditMessageId,
                        existing.ExpectedVersion,
                        existing.Attachments
                    );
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
                        payload.EditMessageId.HasValue != payload.ExpectedVersion.HasValue ||
                        payload.EditMessageId is <= 0 ||
                        payload.ExpectedVersion is <= 0)
                    {
                        throw new InvalidDataException("Invalid decrypted message.");
                    }

                    ValidateContent(payload.Body, payload.Attachments);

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
                        ExpectedVersion: payload.ExpectedVersion,
                        Attachments: payload.Attachments
                        )
                    );

                    return new DecryptedMlsMessage(
                        payload.MessageId,
                        senderDeviceId,
                        payload.Body,
                        payload.EditMessageId,
                        payload.ExpectedVersion,
                        payload.Attachments
                    );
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

    private static void ValidateAttachments(MlsAttachment[]? attachments)
    {
        if (attachments is null)
        {
            return;
        }

        if (attachments.Length > MlsMessageDefaults.MaxAttachments)
        {
            throw new InvalidDataException("Too many attachments.");
        }

        var fileIds = new HashSet<Guid>();

        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var attachment in attachments)
        {
            if (attachment is null ||
                string.IsNullOrWhiteSpace(attachment.FileName) ||
                attachment.FileName.Length > MaxFileNameLength ||
                attachment.FileName is "." or ".." ||
                attachment.FileName.Contains('/') ||
                attachment.FileName.Contains('\\') ||
                attachment.FileName.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(attachment.MimeType) ||
                attachment.MimeType.Length > MaxMimeTypeLength ||
                attachment.MimeType.Any(char.IsControl))
            {
                throw new InvalidDataException("Invalid attachment metadata.");
            }

            var encryption = attachment.Encryption;

            if (encryption is null ||
                encryption.FileId == Guid.Empty ||
                !fileIds.Add(encryption.FileId) ||
                encryption.Key is not { Length: 32 } ||
                encryption.EncryptedHash is not { Length: 64 } ||
                !encryption.EncryptedHash.All(char.IsAsciiHexDigit) ||
                !hashes.Add(encryption.EncryptedHash))
            {
                throw new InvalidDataException("Invalid attachment encryption metadata.");
            }

            var expectedSize = AttachmentCryptoService.GetEncryptedSize(encryption.OriginalSize);

            if (encryption.EncryptedSize != expectedSize)
            {
                throw new InvalidDataException("Invalid encrypted attachment size.");
            }
        }
    }

    private static void ValidateContent(string body, MlsAttachment[]? attachments)
    {
        if (body is null || body.Length > MaxBodyLength)
        {
            throw new InvalidDataException("Invalid message body.");
        }

        if (string.IsNullOrWhiteSpace(body) && attachments is not { Length: > 0 })
        {
            throw new InvalidDataException("Message cannot be empty.");
        }

        ValidateAttachments(attachments);
    }

    private static bool AttachmentsEqual(MlsAttachment[]? first, MlsAttachment[]? second)
    {
        first ??= [];
        second ??= [];

        if (first.Length != second.Length)
        {
            return false;
        }

        for (var i = 0; i < first.Length; i++)
        {
            var left = first[i];
            var right = second[i];

            var leftInfo = left.Encryption;
            var rightInfo = right.Encryption;

            if (left.FileName != right.FileName ||
                left.MimeType != right.MimeType ||
                leftInfo.FileId != rightInfo.FileId ||
                leftInfo.OriginalSize != rightInfo.OriginalSize ||
                leftInfo.EncryptedSize != rightInfo.EncryptedSize ||
                leftInfo.EncryptedHash != rightInfo.EncryptedHash ||
                !CryptographicOperations.FixedTimeEquals(leftInfo.Key, rightInfo.Key))
            {
                return false;
            }
        }

        return true;
    }

    public async Task DiscardRejectedMessageAsync(int chatId, Guid messageId, string encryptedBody, CancellationToken cancellationToken = default)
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
                        throw new InvalidOperationException("Missing rejected message.");
                    }

                    var message = state.Messages[index];

                    if (!message.Pending ||
                        !string.Equals(message.EncryptedBody, encryptedBody, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Outgoing message state changed.");
                    }

                    state.Messages.RemoveAt(index);

                    return (JsonSerializer.SerializeToUtf8Bytes(state), true);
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
}