using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using AeroChat.Shared.Crypto;
using server.Datainfo;

namespace server.Chats;

[Authorize]
public sealed partial class ChatHub(ChatService chats, CallService calls, SipEndpointRegistry sipEndpoints) : Hub<IChatClient>
{
    private int UserId => int.Parse(Context.UserIdentifier!);
    private Guid DeviceId
    {
        get
        {
            var value = Context.User?.FindFirst("device_id")?.Value;

            if (!Guid.TryParse(value, out var deviceId) || deviceId == Guid.Empty)
            {
                throw new HubException("Invalid device identity.");
            }

            return deviceId;
        }
    }

    public override async Task OnConnectedAsync()
    {
        await base.OnConnectedAsync();
        var change = sipEndpoints.Connect(UserId, Context.ConnectionId);
        try
        {
            if (change != null)
                await Clients.Users(await chats.DirectPeersAsync(UserId)).PresenceChanged(change);
        }
        catch
        {
            sipEndpoints.Disconnect(UserId, Context.ConnectionId);
            throw;
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var change = sipEndpoints.Disconnect(UserId, Context.ConnectionId);
        if (change != null)
            await Clients.Users(await chats.DirectPeersAsync(UserId)).PresenceChanged(change);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task<MessageAcknowledgement> SendMessage(SendEncryptedMessageRequest request)
    {
        try
        {
            var (message, created) = await chats.SendAsync(UserId, DeviceId, request, Context.ConnectionAborted);

            if (created)
            {
                var members = await chats.GetMemberIdsAsync(message.ChatId);

                await Clients.Users(members).MessageChanged(message);
            }

            return new MessageAcknowledgement(message.Id, request.ClientMessageId, message.Version);
        }
        catch (ChatException exception) when (exception.Message is "MLS_EPOCH_OUTDATED" or "MLS_MEMBERSHIP_OUTDATED")
        {
            return new MessageAcknowledgement(0, request.ClientMessageId, 0)
            {
                RequiresMlsSync = true
            };
        }
        catch (ChatException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public Task DeleteMessage(int messageId) =>
        PublishAsync(() => chats.DeleteAsync(UserId, messageId));

    public Task ToggleReaction(int messageId, string emoji) =>
        PublishAsync(() => chats.ToggleReactionAsync(UserId, messageId, emoji));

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
        sipEndpoints.Register(UserId, Context.ConnectionId, sipAddress);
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

            var address = sipEndpoints.GetAddress(member.Id);

            if (address != null)
                addresses[member.Id] = address;
        }

        return addresses;

    }

    public Task<CallDto> StartCall(int chatId) =>
        PublishCallAsync(() => calls.StartAsync(UserId, chatId));

    public Task<CallDto> AnswerCall(int callId) =>
        PublishCallAsync(() => calls.AnswerAsync(UserId, callId));

    public async Task<CallDto> EndCall(int callId)
    {
        try
        {
            var (call, message) = await calls.EndAsync(UserId, callId);
            await Clients.Users(call.CallerId.ToString(), call.CalleeId.ToString()).CallChanged(call);
            if (message is not null)
                await Clients.Users(call.CallerId.ToString(), call.CalleeId.ToString()).MessageChanged(message);
            return call;
        }
        catch (ChatException e)
        {
            throw new HubException(e.Message);
        }
    }

    public Task<CallDto?> GetIncomingCall() =>
        calls.GetIncomingAsync(UserId);

    private async Task<CallDto> PublishCallAsync(Func<Task<CallDto>> action)
    {
        try
        {
            var call = await action();
            await Clients.Users(call.CallerId.ToString(), call.CalleeId.ToString()).CallChanged(call);
            return call;
        }
        catch (ChatException e)
        {
            throw new HubException(e.Message);
        }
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
