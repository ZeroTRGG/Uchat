using System.Collections.ObjectModel;
using AeroChat.Models;

namespace AeroChat.Services;

/// <summary>
/// In-memory implementation of <see cref="IChatService"/> used until the backend exists.
/// All state lives in observable collections, so the UI stays live without a server.
/// </summary>
public sealed class MockChatService : IChatService
{
    private static readonly string[] AvatarPalette =
    {
        "#4FA8E8", "#F07FB0", "#E8A93C", "#63C46B", "#8A7BE8", "#F07A4F", "#37BDB4"
    };

    public ObservableCollection<Chat> Chats { get; } = new();

    public MockChatService()
    {
        Seed();
    }

    public Task<IReadOnlyList<Chat>> GetChatsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<Chat>>(Chats.ToList());
    }

    public Task<Message> SendMessageAsync(string chatId, string body, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var chat = GetChat(chatId)
                   ?? throw new InvalidOperationException($"Chat '{chatId}' does not exist.");

        var trimmed = body.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Message body cannot be empty.", nameof(body));
        }

        var message = new Message
        {
            Body = trimmed,
            Timestamp = DateTime.Now.ToString("HH:mm"),
            IsOutgoing = true,
            IsRead = true
        };

        chat.Messages.Add(message);
        chat.PreviewText = message.Body;
        chat.LastMessageTime = message.Timestamp;
        chat.UnreadCount = 0;

        return Task.FromResult(message);
    }

    public void MarkAsRead(string chatId)
    {
        var chat = GetChat(chatId);
        if (chat is not null)
        {
            chat.UnreadCount = 0;
        }
    }

    public Chat? GetChat(string chatId) =>
        Chats.FirstOrDefault(chat => chat.Id == chatId);

    public Task<Chat> CreateChatAsync(string displayName, string? avatarColor = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var trimmed = displayName.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be empty.", nameof(displayName));
        }

        var initials = trimmed.Length >= 2 ? trimmed[..2].ToUpperInvariant() : "CH";
        var color = avatarColor ?? AvatarPalette[Math.Abs(trimmed.GetHashCode()) % AvatarPalette.Length];

        var chat = new Chat
        {
            Id = $"chat-{Guid.NewGuid():N}",
            DisplayName = trimmed,
            AvatarInitials = initials,
            AvatarColor = color,
            IsOnline = true,
            PreviewText = "Conversation started",
            LastMessageTime = DateTime.Now.ToString("HH:mm"),
            UnreadCount = 0
        };

        Chats.Insert(0, chat);
        return Task.FromResult(chat);
    }

    public Task UpdateChatSettingsAsync(string chatId, bool isMuted, bool isPinned, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var chat = GetChat(chatId);
        if (chat is not null)
        {
            chat.IsMuted = isMuted;
            chat.IsPinned = isPinned;

            // If pinned, reorder near the top of Chats
            if (isPinned && Chats.IndexOf(chat) > 0)
            {
                Chats.Remove(chat);
                Chats.Insert(0, chat);
            }
        }

        return Task.CompletedTask;
    }

    public Task DeleteChatAsync(string chatId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var chat = GetChat(chatId);
        if (chat is not null)
        {
            Chats.Remove(chat);
        }

        return Task.CompletedTask;
    }

    private void Seed()
    {
        var users = new[]
        {
            new User { Id = "u-alex",   DisplayName = "Alex Chen", AvatarInitials = "AC", AvatarColor = AvatarPalette[0], IsOnline = true },
            new User { Id = "u-maya",   DisplayName = "Maya",      AvatarInitials = "MA", AvatarColor = AvatarPalette[1], IsOnline = true },
            new User { Id = "u-jordan", DisplayName = "Jordan",    AvatarInitials = "JO", AvatarColor = AvatarPalette[2], IsOnline = false },
            new User { Id = "u-taylor", DisplayName = "Taylor",    AvatarInitials = "TA", AvatarColor = AvatarPalette[3], IsOnline = true },
            new User { Id = "u-riley",  DisplayName = "Riley",     AvatarInitials = "RI", AvatarColor = AvatarPalette[4], IsOnline = false },
            new User { Id = "u-casey",  DisplayName = "Casey",     AvatarInitials = "CA", AvatarColor = AvatarPalette[5], IsOnline = true },
            new User { Id = "u-sam",    DisplayName = "Sam",       AvatarInitials = "SA", AvatarColor = AvatarPalette[6], IsOnline = true }
        };

        Chats.Add(BuildChat(
            users[0], "chat-alex", unread: 0,
            preview: "Perfect — thanks! ☀️", time: "09:18",
            In("Morning! Did you see the new AeroChat build? 🌿", "09:12"),
            Out("Just installed it. The glass effects are unreal.", "09:13"),
            In("Right? It feels like 2007 in the best possible way.", "09:15"),
            Out("Exactly. Sending you the new wallpaper pack later.", "09:16"),
            In("Perfect — thanks! ☀️", "09:18")));

        Chats.Add(BuildChat(
            users[1], "chat-maya", unread: 2,
            preview: "I'll grab the corner table by the window.", time: "08:54",
            In("Hey! Are we still on for coffee at 4?", "08:42"),
            Out("Absolutely. The usual place?", "08:44"),
            In("Yes — the little café by the park ☕", "08:45"),
            Out("Perfect, see you there.", "08:47"),
            In("I'll grab the corner table by the window.", "08:54")));

        Chats.Add(BuildChat(
            users[2], "chat-jordan", unread: 0,
            preview: "Sent you the mix — track 4 is my favorite.", time: "18:31",
            Out("How's the new track coming along?", "18:20"),
            In("Almost done. Adding the final synth layer tonight.", "18:24"),
            Out("Can't wait to hear it.", "18:25"),
            In("Sent you the mix — track 4 is my favorite.", "18:31")));

        Chats.Add(BuildChat(
            users[3], "chat-taylor", unread: 1,
            preview: "Also — brunch on Sunday?", time: "Yesterday",
            In("The photos turned out so good! 📸", "16:05"),
            Out("The one by the lake is my favourite.", "16:07"),
            In("Same! I'll send you the full-resolution set.", "16:08"),
            In("Also — brunch on Sunday?", "16:12")));

        Chats.Add(BuildChat(
            users[4], "chat-riley", unread: 0,
            preview: "Works for me — 9:30?", time: "Tue",
            Out("Do you have the Q3 numbers handy?", "11:02"),
            In("Just pulled them. Sending over in a sec.", "11:04"),
            Out("Thanks! Let's sync tomorrow morning.", "11:05"),
            In("Works for me — 9:30?", "11:06")));

        Chats.Add(BuildChat(
            users[5], "chat-casey", unread: 3,
            preview: "That plugin is exactly what we needed 🎧", time: "Mon",
            In("Found a great audio plugin for the project 🎧", "19:32"),
            Out("Oh nice, which one?", "19:34"),
            In("AeroVerb. Lush, lightweight, and free.", "19:35"),
            In("That plugin is exactly what we needed 🎧", "19:40")));

        Chats.Add(BuildChat(
            users[6], "chat-sam", unread: 0,
            preview: "Thursday works for me.", time: "Mon",
            Out("Thanks for covering the standup earlier.", "09:02"),
            In("Anytime! Ping me when you're free.", "09:05"),
            Out("Will do. Coffee this week?", "09:07"),
            In("Thursday works for me.", "09:15")));
    }

    private static Chat BuildChat(
        User user,
        string id,
        int unread,
        string preview,
        string time,
        params Message[] messages)
    {
        return new Chat
        {
            Id = id,
            DisplayName = user.DisplayName,
            AvatarInitials = user.AvatarInitials,
            AvatarColor = user.AvatarColor,
            IsOnline = user.IsOnline,
            UnreadCount = unread,
            PreviewText = preview,
            LastMessageTime = time,
            Messages = new ObservableCollection<Message>(messages)
        };
    }

    private static Message In(string body, string time) =>
        new(body, time, isOutgoing: false, isRead: false);

    private static Message Out(string body, string time) =>
        new(body, time, isOutgoing: true, isRead: true);
}
