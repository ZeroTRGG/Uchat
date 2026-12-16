
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.SignalR;

namespace server.Chats;

public static class ChatEndpoints
{
    public static void MapChatEndpoints(this WebApplication app)
    {
        app.MapGet("/users/me", async (ClaimsPrincipal user, ChatService chats) =>
            await chats.GetUserAsync(GetUserId(user)) is { } me ? Results.Ok(me) : Results.Unauthorized())
            .RequireAuthorization();

        app.MapPut("/users/me", async (ClaimsPrincipal user, UpdateProfileRequest request,
            ChatService chats, IHubContext<ChatHub, IChatClient> hub) =>
        {
            var username = request.Username?.Trim() ?? "";
            if (!Regex.IsMatch(username, "^[A-Za-z0-9_]{3,32}$"))
                return Results.BadRequest();

            UserDto? profile;
            try
            {
                profile = await chats.UpdateProfileAsync(GetUserId(user), username, request.DisplayName);
            }
            catch (DbUpdateException e) when (e.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
            {
                return Results.Conflict();
            }
            if (profile is null) return Results.Unauthorized();
            await chats.NotifyProfileAsync(profile, hub);
            return Results.Ok(profile);
        }).RequireAuthorization();

        app.MapGet("/calls", (ClaimsPrincipal user, CallService calls) =>
            calls.GetHistoryAsync(GetUserId(user)))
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

        group.MapPost("{chatId:int}/members", 
        async (int chatId, AddMembersRequest requst,
            ClaimsPrincipal user, ChatService chats, IHubContext<ChatHub, IChatClient> hub) =>
        {
            try
            {
                var (chat, added) = await chats.AddMemberAsync(GetUserId(user), chatId, requst.Usernames);
                var existing = chat.Members.Select(m => m.Id.ToString()).Except(added).ToList();
                await hub.Clients.Users(added).ChatCreated(chat);
                await hub.Clients.Users(existing).ChatUpdated(chat);
                return Results.Ok(chat);
            }
            catch (ChatException e)
            {
                return Results.BadRequest(new { message = e.Message });
            }
        });

        group.MapDelete("{chatId:int}/members/me", async (int chatId, ClaimsPrincipal user,
        ChatService chats, IHubContext<ChatHub, IChatClient> hub) =>
        {
            try
            {
                var userId = GetUserId(user);
                var chat = await chats.LeaveAsync(userId, chatId);
                await hub.Clients.User(userId.ToString()).ChatRemoved(chatId);
                var members = chat.Members.Select(m => m.Id.ToString()).ToList();
                await hub.Clients.Users(members).ChatUpdated(chat);
                return Results.NoContent();
            }
            catch (ChatException e)
            {
                return Results.BadRequest(new { message = e.Message });
            }
        });

        app.MapHub<ChatHub>("/hubs/chat", options =>
        {
            options.CloseOnAuthenticationExpiration = true;
        });
    }

    private static int GetUserId(ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
