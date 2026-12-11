using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace server.Chats;

[Authorize]
public sealed class ChatHub(ChatService chats, SipEndpointRegistry sipEndpoints) : Hub<IChatClient>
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

    const int max = 65535;
    const int min = 1;

    //here we get user up
    public void RegisterSipEndpoint(int port) //менять
    {
        if (port < min || port > max)
        {
            throw new HubException("invalid sip-port");
        }

        var address = Context.GetHttpContext()?.Connection.RemoteIpAddress;

        if (address == null)
        {
            throw new HubException("couldn't find");
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }


        string sipAddress = $"sip:{UserId}@{address}:{port}";
        sipEndpoints.Register(UserId, sipAddress);
    }

    public async Task<Dictionary<int, string>> GetSipDestinations(int chatId)
    {
        var myChats = await chats.GetChatsAsync(UserId);
        var chat = myChats.FirstOrDefault(c => c.Id == chatId);

        if (chat == null)
        {
            throw new HubException("you need dm!");
        }

        var peer = chat.Members.Single(m => m.Id != UserId);

        var addresses = new Dictionary<int, string>();

        foreach (var member in chat.Members)
        {
            if (member.Id == UserId)
                continue;

            var address = sipEndpoints.getAdress(member.Id);

            if (address != null)
                addresses[member.Id] = address;
        }

        return addresses;

    }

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
