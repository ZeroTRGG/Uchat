using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.Datainfo;
namespace AeroChat.Services;

/// <summary>
/// Conversation data contract. The mock implementation lives entirely in memory;
/// the production implementation can swap in REST/WebSocket calls without touching the view models.
/// </summary>
public interface IChatService
{
    /// <summary>Live, observable chat collection used by the UI.</summary>
    ObservableCollection<Chat> Chats { get; }

    /// <summary>Loads the conversation list.</summary>
    Task<IReadOnlyList<Chat>> GetChatsAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends an outgoing message, updates the chat preview and returns the stored message.</summary>
    Task<Message> SendMessageAsync(string chatId, string body, CancellationToken cancellationToken = default);

    /// <summary>Clears the unread counter for a conversation.</summary>
    void MarkAsRead(string chatId);

    /// <summary>Finds a conversation by id.</summary>
    Chat? GetChat(string chatId);

    /// <summary>Creates a new conversation with a contact.</summary>
    Task<Chat> CreateChatAsync(string displayName, string? avatarColor = null, CancellationToken cancellationToken = default);

    /// <summary>Updates notification and pin preferences for a conversation.</summary>
    Task UpdateChatSettingsAsync(string chatId, bool isMuted, bool isPinned, CancellationToken cancellationToken = default);

    /// <summary>Removes a conversation.</summary>
    Task DeleteChatAsync(string chatId, CancellationToken cancellationToken = default);
}
