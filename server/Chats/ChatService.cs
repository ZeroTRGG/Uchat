using System.Linq.Expressions;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using server.Datainfo;
using server.Avatars;
using Microsoft.AspNetCore.SignalR;
using server.attachments;

namespace server.Chats;

public sealed class ChatException(string message) : Exception(message);


public sealed class ChatService(ApplicationDbContext db, AttachmentService attachmentService, SipEndpointRegistry endpoints)
{
    private static readonly HashSet<string> AllowedReactions =
    [
        "👍", "❤️", "😂", "🔥", "😮", "😢"
    ];
    private const int MaxBodyLength = 4000;
    private const int MaxPageSize = 100;
    private const int MaxGroupTitleLength = 50;

    private const int MaxAttachments = 20;

    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    private static readonly Expression<Func<Message, MessageDto>> ToDto = m => new MessageDto(
    m.Id, m.ChatId, m.SenderId, m.Sender.Username ?? m.Sender.Email, m.Body,
    m.SentAt, m.EditedAt, m.IsDeleted, m.Version, m.CallId,
    m.Attachments.Select(a => new AttachmentDto
        {
            Id = a.Id,
            message_id = a.MessageId,
            file_name = a.file_name,
            file_size = a.FileSize,
            mime_type = a.mime_type,
            file_hash = a.file_hash
        }).ToList(),
        m.Reactions.Select(r => new ReactionDto(r.Emoji, r.UserId)).ToList()
    );


    public async Task<MessageDto> ToggleReactionAsync(int userId, int messageId, string? emoji)
    {
        var value = emoji?.Trim() ?? string.Empty;
        if (!AllowedReactions.Contains(value))
            throw new ChatException("Invalid reaction.");

        var message = await db.messages
            .SingleOrDefaultAsync(m => m.Id == messageId
                && !m.IsDeleted
                && m.Chat.Members.Any(cm => cm.UserId == userId))
            ?? throw new ChatException("Message not found.");

        var existing = await db.MessageReactions.FindAsync(messageId, userId, value);
        if (existing is not null)
        {
            db.MessageReactions.Remove(existing);
        }
        else
        {
            db.MessageReactions.Add(new MessageReaction
            {
                MessageId = messageId,
                UserId = userId,
                Emoji = value
            });
        }
        return await SaveAsync(message);
    }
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

    public Task<List<string>> DirectPeersAsync(int userId) =>
        db.ChatMembers.Where(m => m.UserId != userId && m.Chat.Title == null &&
            m.Chat.Members.Count == 2 && m.Chat.Members.Any(other => other.UserId == userId))
            .Select(m => m.UserId.ToString()).Distinct().ToListAsync();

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

    public sealed record AttachmentSource(int SenderId, string Hash, long Size);

    public Task<AttachmentSource?> FindAttachmentAsync(int userId, int id, CancellationToken cancellation)
    {
        return db.attachments
            .Where(a => a.Id == id && !a.Message.IsDeleted &&
                db.ChatMembers.Any(m => m.ChatId == a.Message.ChatId && m.UserId == userId))
            .Select(a => new AttachmentSource(a.Message.SenderId, a.file_hash, a.FileSize))
            .SingleOrDefaultAsync(cancellation);
    }

    public async Task<MessageDto> SendAsync(int userId, int chatId, string? body, IReadOnlyList<AttachmentDto>? attachments = null)
    {
        var  text = CheckBody(body, attachments?.Count > 0);

        await EnsureMemberAsync(userId, chatId);

        CheckAttachments(userId, attachments);

        var message = new Message
        {
            ChatId = chatId,
            SenderId = userId,
            Body = text,
            SentAt = DateTimeOffset.UtcNow,
            Attachments = attachments?.Select(a => new Attachment
            {
                file_name = a.file_name!,
                FileSize = a.file_size,
                mime_type = a.mime_type,
                file_hash = a.file_hash
            }).ToList() ?? new List<Attachment>()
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



    public async Task<MessageDto> EditAsync(int userId, int messageId, string? body)
    {
        var text = CheckBody(body);
        var message = await GetOwnMessageAsync(userId, messageId);
        message.Body = text;
        message.EditedAt = DateTimeOffset.UtcNow;
        return await SaveAsync(message);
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

    private static string CheckBody(string? body, bool hasAttachments = false)
    {
        var text = body?.Trim() ?? string.Empty;

        if (text.Length == 0 && !hasAttachments)
    
        {
            throw new ChatException("Message cannot be empty.");

        }
        if (text.Length > MaxBodyLength)
        {
            throw new ChatException($"Message cannot exceed {MaxBodyLength} characters.");
        }

        return text;
    }




    private ChatDto ToChatDto(Chat chat)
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
                m.User.DisplayName,
                chat.Title is null && chat.Members.Count == 2 ? endpoints.Snapshot(m.UserId) : null)),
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

}