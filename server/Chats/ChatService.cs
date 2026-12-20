using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;
using server.Avatars;
using Microsoft.AspNetCore.SignalR;
using AeroChat.Shared.Crypto;
using System.Security.Cryptography;
using System.Text;
using server.attachments;

namespace server.Chats;

public sealed class ChatException(string message) : Exception(message);


public sealed class ChatService(ApplicationDbContext db, AttachmentService attachmentService)
{
    private const int MaxPageSize = 100;
    private const int MaxGroupTitleLength = 50;

    private const int MaxAttachments = 20;

    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    private static readonly Expression<Func<Message, MessageDto>> ToDto =
    message => new MessageDto(
        message.Id,
        message.ChatId,
        message.SenderId,
        message.Sender.Username ?? message.Sender.Email,
        message.Body,
        message.SentAt,
        message.EditedAt,
        message.IsDeleted,
        message.Version,
        message.CallId,
        message.ClientMessageId,
        message.SenderDeviceId,
        message.Attachments.Select(attachment => new AttachmentDto
        {
            Id = attachment.Id,
            message_id = attachment.MessageId,
            file_name = attachment.file_name,
            file_size = attachment.FileSize,
            mime_type = attachment.mime_type,
            file_hash = attachment.file_hash
        }).ToList()
    );


    public async Task<UserDto?> GetUserAsync(int userId)
    {
        var user = await db.users.Where(u => u.Id == userId)
            .Select(u => new UserDto(u.Id, u.Username ?? u.Email, u.Email, null, u.DisplayName))
            .SingleOrDefaultAsync();

        return user is null ? null : user with { AvatarUrl = AvatarService.GetAvatarUrl(userId, isGroup: false) };
    }

    public async Task<UserDto?> UpdateProfileAsync(int userId, string username, string? displayName)
    {
        var account = await db.users.FindAsync(userId);
        if (account is null) return null;
        account.Username = username;
        account.DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        await db.SaveChangesAsync();
        return await GetUserAsync(userId);
    }

    public async Task NotifyProfileAsync(UserDto profile, IHubContext<ChatHub, IChatClient> hub)
    {
        var recipients = await db.ChatMembers
            .Where(m => m.Chat.Members.Any(other => other.UserId == profile.Id))
            .Select(m => m.UserId).Distinct().ToListAsync();
        if (!recipients.Contains(profile.Id)) recipients.Add(profile.Id);
        await hub.Clients.Users(recipients.ConvertAll(id => id.ToString())).ProfileChanged(profile);
    }

    public async Task<List<ChatDto>> GetChatsAsync(int userId)
    {
        var chats = await db.chats.AsNoTracking()
            .Include(c => c.Members).ThenInclude(m => m.User)
            .Where(c => c.Members.Any(m => m.UserId == userId))
            .ToListAsync();
        return chats.ConvertAll(ToChatDto);
    }

    public async Task<(ChatDto Chat, bool Created)> CreateChatAsync(int userId, CreateChatRequest request)
    {
        var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        if (title is { Length: > MaxGroupTitleLength }) throw new ChatException($"A group name must have at most {MaxGroupTitleLength} chars.");
        var names = request.Usernames
            .Select(n => n.Trim())
            .Where(n => n.Length > 0)
            .Distinct()
            .ToList();

        var others = await db.users
            .Where(u => u.Id != userId && u.Username != null && names.Contains(u.Username))
            .ToListAsync();
        if (others.Count == 0 || others.Count != names.Count)
            throw new ChatException("User not found.");

        if (title is null && others.Count == 1)
        {
            var otherId = others[0].Id;
            var existing = await db.chats
                .Include(c => c.Members).ThenInclude(m => m.User)
                .Where(c => c.Title == null && c.Members.Count == 2
                    && c.Members.Any(m => m.UserId == userId)
                    && c.Members.Any(m => m.UserId == otherId))
                .FirstOrDefaultAsync();
            if (existing is not null)
                return (ToChatDto(existing), false);
        }

        var chat = new Chat { Title = title };
        chat.Members.Add(new ChatMember { UserId = userId });
        chat.Members.AddRange(others.Select(u => new ChatMember { UserId = u.Id }));
        db.chats.Add(chat);
        await db.SaveChangesAsync();

        var created = await db.chats.AsNoTracking()
            .Include(c => c.Members).ThenInclude(m => m.User)
            .SingleAsync(c => c.Id == chat.Id);
        return (ToChatDto(created), true);
    }

    public async Task<List<MessageDto>> GetHistoryAsync(int userId, int chatId, int? before, int limit)
    {
        await EnsureMemberAsync(userId, chatId);

        var page = await db.messages
            .Where(m => m.ChatId == chatId && !m.IsDeleted && (before == null || m.Id < before))
            .OrderByDescending(m => m.Id)
            .Take(Math.Clamp(limit, 1, MaxPageSize))
            .Select(ToDto)
            .ToListAsync();
        page.Reverse();
        return page;
    }

    public Task<List<MessageDto>> GetChangesAsync(int userId, long afterVersion) =>
        db.messages
            .Where(m => m.Version > afterVersion && m.Chat.Members.Any(cm => cm.UserId == userId))
            .OrderBy(m => m.Version)
            .Take(MaxPageSize)
            .Select(ToDto)
            .ToListAsync();

    public async Task<(MessageDto Message, bool Created)> SendAsync(
        int userId,
        Guid deviceId,
        SendEncryptedMessageRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ChatId <= 0 || request.ClientMessageId == Guid.Empty || deviceId == Guid.Empty)
        {
            throw new ChatException("Invalid message identifiers.");
        }

        ValidateEncryptedBody(request.Body);

        if (request.EditMessageId.HasValue !=
            request.ExpectedVersion.HasValue ||
            request.EditMessageId is <= 0 ||
            request.ExpectedVersion is <= 0)
        {
            throw new ChatException("Invalid edit metadata.");
        }

        var requestData = FormattableString
            .Invariant($"Uchat.Message.v1\n{request.ChatId}\n{request.EditMessageId}\n{request.ExpectedVersion}\n{request.Body}");

        var requestHash = SHA256.HashData(Encoding.UTF8.GetBytes(requestData));

        await WriteLock.WaitAsync(cancellationToken);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var authorized = await db.ChatMembers.AnyAsync(member =>
                member.ChatId == request.ChatId &&
                member.UserId == userId &&
                db.MlsDevices.Any(device =>
                    device.UserId == userId &&
                    device.DeviceId == deviceId &&
                    device.RevokedAt == null),
                cancellationToken);

            if (!authorized)
            {
                throw new ChatException("Chat or device is unavailable.");
            }

            var existing = await FindExistingOperationAsync(userId, deviceId, request.ClientMessageId, request.ChatId, requestHash, cancellationToken);

            if (existing is not null)
            {
                return (existing, false);
            }

            var published = await db.MlsGroups.AnyAsync(group => group.ChatId == request.ChatId && group.PublishedAt != null, cancellationToken);

            if (!published)
            {
                throw new ChatException("MLS group is not initialized.");
            }

            Message message;

            if (request.EditMessageId is int editMessageId)
            {
                message = await db.messages.SingleOrDefaultAsync(
                    item =>
                        item.Id == editMessageId &&
                        item.ChatId == request.ChatId &&
                        item.SenderId == userId &&
                        !item.IsDeleted &&
                        item.CallId == null,
                    cancellationToken)
                    ?? throw new ChatException("Message not found.");

                if (message.Version != request.ExpectedVersion)
                {
                    throw new ChatException("Message has already been modified.");
                }

                message.EditedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                message = new Message
                {
                    ChatId = request.ChatId,
                    SenderId = userId,
                    SentAt = DateTimeOffset.UtcNow
                };

                db.messages.Add(message);
            }

            var version = await db.messages.MaxAsync(item => (long?)item.Version, cancellationToken) ?? 0;

            message.SenderDeviceId = deviceId;
            message.ClientMessageId = request.ClientMessageId;
            message.Body = request.Body;
            message.Version = checked(version + 1);

            var operation = new MessageOperation
            {
                UserId = userId,
                DeviceId = deviceId,
                OperationId = request.ClientMessageId,
                ChatId = request.ChatId,
                Message = message,
                RequestHash = requestHash
            };

            db.MessageOperations.Add(operation);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new ChatException("Message has already been modified.");
            }

            var result = await db.messages.AsNoTracking().Where(item => item.Id == message.Id).Select(ToDto).SingleAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return (result, true);
        }
        finally
        {
            WriteLock.Release();
        }
    }
    public sealed record AttachmentSource(int SenderId, string Hash, long Size);

    public Task<AttachmentSource?> FindAttachmentAsync(int userId, int id, CancellationToken cancellation)
    {
        return db.attachments
            .Where(a => a.Id == id && !a.Message.IsDeleted &&
                db.ChatMembers.Any(m => m.ChatId == a.Message.ChatId && m.UserId == userId))
            .Select(a => new AttachmentSource(a.Message.SenderId, a.file_hash, a.FileSize))
            .SingleOrDefaultAsync(cancellation);
    }

    public async Task<MessageDto> SendWithAttachmentsAsync(int userId, int chatId, string? body, IReadOnlyList<AttachmentDto> attachments)
    {
        if (!string.IsNullOrEmpty(body))
        {
            throw new ChatException("Attachment captions must be encrypted.");
        }

        if (attachments is null || attachments.Count == 0)
        {
            throw new ChatException("Attachments are required.");
        }

        await EnsureMemberAsync(userId, chatId);

        CheckAttachments(userId, attachments);

        var message = new Message
        {
            ChatId = chatId,
            SenderId = userId,
            Body = string.Empty,
            SentAt = DateTimeOffset.UtcNow,

            Attachments = attachments.Select(attachment => new Attachment
            {
                file_name = attachment.file_name!,
                FileSize = attachment.file_size,
                mime_type = attachment.mime_type,
                file_hash = attachment.file_hash
            }).ToList()
        };

        db.messages.Add(message);

        return await SaveAsync(message);
    }

    private void CheckAttachments(int userId, IReadOnlyList<AttachmentDto>? attachments)
    {
        if (attachments is null)
        {
            return;
        }

        if (attachments.Count > MaxAttachments)
        {
            throw new ChatException($"Maximum {MaxAttachments} attachments allowed.");
        }

        foreach (var attachment in attachments)
        {
            if (attachment is null)
            {
                throw new ChatException("Invalid attachment.");
            }

            if (string.IsNullOrWhiteSpace(attachment.file_name))
            {
                throw new ChatException("File name is required.");
            }

            if (attachment.file_size <= 0)
            {
                throw new ChatException("Invalid file size.");
            }

            if (string.IsNullOrWhiteSpace(attachment.mime_type))
            {
                throw new ChatException("MIME type is required.");
            }

            if (!IsValidHash(attachment.file_hash))
            {
                throw new ChatException("Invalid file hash.");
            }

            var path = attachmentService.GetPath(userId, attachment.file_hash);
            var file = new FileInfo(path);

            if (!file.Exists)
            {
                throw new ChatException("Attachment not found.");
            }

            if (file.Length != attachment.file_size)
            {
                throw new ChatException("Invalid attachment size.");
            }
        }
    }

    private static bool IsValidHash(string? hash)
    {
        return hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    }

    public async Task<MessageDto> DeleteAsync(int userId, int messageId)
    {
        var message = await GetOwnMessageAsync(userId, messageId);
        message.Body = string.Empty;
        message.IsDeleted = true;
        return await SaveAsync(message);
    }

    public Task<List<string>> GetMemberIdsAsync(int chatId) =>
        db.ChatMembers
            .Where(m => m.ChatId == chatId)
            .Select(m => m.UserId.ToString())
            .ToListAsync();

    public async Task<(ChatDto Chat, List<string> AddedIds)> AddMemberAsync(int userId, int chatId, List<string> usernames)
    {
        var chat = await GetGroupAsync(userId, chatId);

        var names = usernames.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct().ToList();
        var users = await db.users
            .Where(u => u.Username != null && names.Contains(u.Username))
            .ToListAsync();
        if (names.Count == 0 || users.Count != names.Count) throw new ChatException("User not found");

        var added = users.Where(u => chat.Members.All(m => m.UserId != u.Id)).ToList();
        foreach (var user in added)
        {
            chat.Members.Add(new ChatMember { UserId = user.Id, User = user });
        }
        await db.SaveChangesAsync();

        return (ToChatDto(chat), added.ConvertAll(u => u.Id.ToString()));
    }

    public async Task<ChatDto> RenameGroupAsync(int userId, int chatId, string? title)
    {
        var group = await GetGroupAsync(userId, chatId);
        var name = title?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxGroupTitleLength)
            throw new ChatException($"A group name must contain 1–{MaxGroupTitleLength} characters.");

        group.Title = name;
        await db.SaveChangesAsync();
        return ToChatDto(group);
    }

    public async Task<ChatDto> LeaveAsync(int userId, int ChatId)
    {
        var chat = await GetGroupAsync(userId, ChatId);
        chat.Members.RemoveAll(m => m.UserId == userId);
        await db.SaveChangesAsync();
        return ToChatDto(chat);
    }

    public async Task<Chat> GetGroupAsync(int userId, int chatId)
    {
        var chat = await db.chats
            .Include(c => c.Members).ThenInclude(m => m.User)
            .SingleOrDefaultAsync(c => c.Id == chatId && c.Members.Any(m => m.UserId == userId))
            ?? throw new ChatException("Chat not found");
        if (chat.Title is null) throw new ChatException("This is not a group");
        return chat;
    }

    private async Task EnsureMemberAsync(int userId, int chatId)
    {
        if (!await db.ChatMembers.AnyAsync(m => m.ChatId == chatId && m.UserId == userId))
            throw new ChatException("Chat not found.");
    }

    private async Task<Message> GetOwnMessageAsync(int userId, int messageId) =>
        await db.messages.SingleOrDefaultAsync(m => m.Id == messageId
        && m.SenderId == userId
        && !m.IsDeleted
        && m.CallId == null
        && m.Chat.Members.Any(cm => cm.UserId == userId))
        ?? throw new ChatException("Message not found.");

    public async Task<MessageDto> AddCallMessageAsync(int chatId, int senderId, int callId, string body, DateTimeOffset sentAt)
    {
        var message = new Message
        {
            ChatId = chatId,
            SenderId = senderId,
            Body = body,
            SentAt = sentAt,
            CallId = callId
        };
        db.messages.Add(message);
        return await SaveAsync(message);
    }

    private async Task<MessageDto> SaveAsync(Message message)
    {
        await WriteLock.WaitAsync();
        try
        {
            message.Version = (await db.messages.MaxAsync(m => (long?)m.Version) ?? 0) + 1;
            await db.SaveChangesAsync();
        }
        finally
        {
            WriteLock.Release();
        }

        return await db.messages.Where(m => m.Id == message.Id).Select(ToDto).SingleAsync();
    }

    private static ChatDto ToChatDto(Chat chat)
    {
        string? avatarUrl = null;

        if (chat.Title is not null)
        {
            avatarUrl = AvatarService.GetAvatarUrl(chat.Id, true);
        }

        return new ChatDto(
            chat.Id,
            chat.Title,
            chat.Members.ConvertAll(m => new UserDto(
                m.UserId,
                m.User.Username ?? m.User.Email,
                m.User.Email,
                AvatarService.GetAvatarUrl(m.UserId, false),
                m.User.DisplayName)),
            avatarUrl);
    }

    public async Task NotifyGroupAsync(
        int userId,
        int chatId,
        IHubContext<ChatHub, IChatClient> hub)
    {
        var chat = await GetGroupAsync(userId, chatId);
        var dto = ToChatDto(chat);

        var members = dto.Members.Select(m => m.Id.ToString()).ToList();

        await hub.Clients.Users(members).ChatUpdated(dto);
    }

    private static void ValidateEncryptedBody(string? body)
    {
        if (string.IsNullOrEmpty(body) ||
        body.Length > MlsMessageDefaults.MaxEncodedLength ||
        !body.StartsWith(MlsMessageDefaults.Prefix, StringComparison.Ordinal))
        {
            throw new ChatException("Invalid encrypted message format.");
        }

        var encoded = body[MlsMessageDefaults.Prefix.Length..];

        try
        {
            var bytes = Convert.FromBase64String(encoded);

            if (bytes.Length == 0 || !string.Equals(Convert.ToBase64String(bytes), encoded, StringComparison.Ordinal))
            {
                throw new ChatException("Invalid encrypted message encoding.");
            }
        }
        catch (FormatException)
        {
            throw new ChatException("Invalid encrypted message encoding.");
        }
    }

    private async Task<MessageDto?> FindExistingOperationAsync(
        int userId,
        Guid deviceId,
        Guid operationId,
        int chatId,
        byte[] requestHash,
        CancellationToken cancellationToken
    )
    {
        var operation = await db.MessageOperations.AsNoTracking().SingleOrDefaultAsync(operation =>
            operation.UserId == userId &&
            operation.DeviceId == deviceId &&
            operation.OperationId == operationId,
            cancellationToken
        );

        if (operation is null)
        {
            return null;
        }

        if (operation.ChatId != chatId || !CryptographicOperations.FixedTimeEquals(operation.RequestHash, requestHash))
        {
            throw new ChatException("Message identifier has already been used.");
        }

        return await db.messages.AsNoTracking().Where(message => message.Id == operation.MessageId).Select(ToDto).SingleAsync(cancellationToken);
    }

}