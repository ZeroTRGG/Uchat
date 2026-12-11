using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace server.Chats;

[Authorize]
public sealed class ChatHub(ChatService chats) : Hub<IChatClient>
{
    private int UserId => int.Parse(Context.UserIdentifier!);

    public Task SendMessage(int chatId, string body) =>
        PublishAsync(() => chats.SendAsync(UserId, chatId, body));

    public Task EditMessage(int messageId, string body) =>
        PublishAsync(() => chats.EditAsync(UserId, messageId, body));

    public Task DeleteMessage(int messageId) =>
        PublishAsync(() => chats.DeleteAsync(UserId, messageId));

    public Task<List<MessageDto>> GetChanges(long afterVersion) =>
        chats.GetChangesAsync(UserId, afterVersion);

    private async Task PublishAsync(Func<Task<MessageDto>> action)
    {
        try
        {
            var message = await action();
            var members = await chats.GetMemberIdsAsync(message.ChatId);
            await Clients.Users(members).MessageChanged(message);
        }
        catch (ChatException e)
        {
            throw new HubException(e.Message);
        }
    }
}
