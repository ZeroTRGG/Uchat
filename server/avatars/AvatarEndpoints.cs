using System.Security.Claims;
using server.Chats;
using Microsoft.AspNetCore.SignalR;
using SixLabors.ImageSharp;

namespace server.Avatars;

public static class AvatarEndpoints
{
    const long maxSize = 5_000_000;
    public static void MapAvatarEndpoints(this WebApplication app)
    {
        app.MapGet("/users/{userId:int}/avatar",
            async (int userId, AvatarService avatars) =>
            {
                byte[]? avatar = await avatars.GetAvatarAsync(userId, isGroup: false);

                if (avatar is null)
                    return Results.NotFound();

                return Results.File(avatar, "image/webp");
            })
            .RequireAuthorization();

        app.MapPut("/users/me/avatar",
            async (ClaimsPrincipal user, AvatarService avatars, ChatService chats, HttpRequest request,
                IHubContext<ChatHub, IChatClient> hub) =>
            {
                int userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

                var form = await request.ReadFormAsync();
                var file = form.Files.GetFile("file");

                if (file is null)
                    return Results.BadRequest();

                if (file.Length > maxSize || file.Length == 0)
                    return Results.BadRequest("Invalid file size");

                await using var stream = file.OpenReadStream();

                try
                {
                    await avatars.SaveAvatarAsync(userId, stream, isGroup: false);
                }
                catch (Exception e) when (e is UnknownImageFormatException or InvalidImageContentException)
                {
                    return Results.BadRequest("Invalid image");
                }

                var profile = await chats.GetUserAsync(userId);
                if (profile is null)
                {
                        return Results.Unauthorized();
                }
                
                await chats.NotifyProfileAsync(profile, hub);
                return Results.Ok(profile);
            })
            .RequireAuthorization();


        app.MapDelete("/users/me/avatar",
            async (ClaimsPrincipal user, AvatarService avatars, ChatService chats,
                IHubContext<ChatHub, IChatClient> hub) =>
            {
                int userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

                avatars.DeleteAvatar(userId, isGroup: false);
                if (await chats.GetUserAsync(userId) is { } profile)
                    await chats.NotifyProfileAsync(profile, hub);

                return Results.NoContent();
            })
            .RequireAuthorization();


        //groups


        app.MapGet("/chats/{chatId:int}/avatar",
            async (int chatId, ClaimsPrincipal user,
                AvatarService avatars, ChatService chats) =>
            {
                int userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

                try
                {
                    await chats.GetGroupAsync(userId, chatId);
                }
                catch (ChatException)
                {
                    return Results.NotFound();
                }

                var avatar = await avatars.GetAvatarAsync(chatId, true);

                if (avatar is null)
                    return Results.NotFound();

                return Results.File(avatar, "image/webp");
            })
            .RequireAuthorization();


        app.MapDelete("/chats/{chatId:int}/avatar",
            async (int chatId, ClaimsPrincipal user, AvatarService avatars, ChatService chats,
                IHubContext<ChatHub, IChatClient> hub) =>
            {
                int userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

                try
                {
                    await chats.GetGroupAsync(userId, chatId);
                }
                catch (ChatException)
                {
                    return Results.NotFound();
                }

                avatars.DeleteAvatar(chatId, isGroup: true);
                await chats.NotifyGroupAsync(userId, chatId, hub);
                return Results.NoContent();
            })
            .RequireAuthorization();

        app.MapPut("/chats/{chatId:int}/avatar",
            async (int chatId, ClaimsPrincipal user, AvatarService avatars,
                ChatService chats, HttpRequest request,
                IHubContext<ChatHub, IChatClient> hub) =>
            {
                int userId = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

                try
                {
                    await chats.GetGroupAsync(userId, chatId);
                }
                catch (ChatException)
                {
                    return Results.NotFound();
                }


                var form = await request.ReadFormAsync();
                var file = form.Files.GetFile("file");

                if (file is null)
                    return Results.BadRequest();

                if (file.Length > maxSize || file.Length == 0)
                    return Results.BadRequest("Invalid file size");

                await using var stream = file.OpenReadStream();

                try
                {
                    await avatars.SaveAvatarAsync(chatId, stream, isGroup: true);
                }
                catch (Exception e) when (e is UnknownImageFormatException or InvalidImageContentException)
                {
                    return Results.BadRequest("Invalid image");
                }
                await chats.NotifyGroupAsync(userId, chatId, hub);

                return Results.NoContent();
            })
            .RequireAuthorization();

    }
}