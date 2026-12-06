using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace server.Chats;

public static class ChatEndpoints
{
    public static void MapChatEndpoints(this WebApplication app)
    {
        app.MapGet("/users/me", async (ClaimsPrincipal user, ChatService chats) =>
            await chats.GetUserAsync(GetUserId(user)) is { } me ? Results.Ok(me) : Results.Unauthorized())
            .RequireAuthorization();

        var group = app.MapGroup("/chats").RequireAuthorization();

        group.MapGet("", (ClaimsPrincipal user, ChatService chats) =>
            chats.GetChatsAsync(GetUserId(user)));

        group.MapPost("", async (CreateChatRequest request, ClaimsPrincipal user, ChatService chats,
            IHubContext<ChatHub, IChatClient> hub) =>
        {
            try
            {
                var (chat, created) = await chats.CreateChatAsync(GetUserId(user), request);
                if (created)
                {
                    var members = chat.Members.Select(m => m.Id.ToString()).ToList();
                    await hub.Clients.Users(members).ChatCreated(chat);
                }
                return Results.Ok(chat);
            }
            catch (ChatException e)
            {
                return Results.BadRequest(new { message = e.Message });
            }
        });

        group.MapGet("{chatId:int}/messages", async (int chatId, int? before, int? limit,
            ClaimsPrincipal user, ChatService chats) =>
        {
            try
            {
                return Results.Ok(await chats.GetHistoryAsync(GetUserId(user), chatId, before, limit ?? 50));
            }
            catch (ChatException e)
            {
                return Results.NotFound(new { message = e.Message });
            }
        });

        app.MapHub<ChatHub>("/hubs/chat");
    }

    private static int GetUserId(ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
