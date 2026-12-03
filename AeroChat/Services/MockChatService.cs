using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.Datainfo;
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


    private static Message In(string body, string time) =>
        new(body, time, isOutgoing: false, isRead: false);

    private static Message Out(string body, string time) =>
        new(body, time, isOutgoing: true, isRead: true);
}
