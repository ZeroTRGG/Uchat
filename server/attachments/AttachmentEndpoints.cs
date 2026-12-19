using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using server.Chats;

namespace server.attachments;


public static class AttachmentEndpoints
{
    private const long MaxFileSize = 500_000_000;


    public static void MapAttachmentEndpoints(this WebApplication app)
    {

        app.MapPut("/chats/{chatId:int}/attachments/{fileHash}",
            async (int chatId,string fileHash, ClaimsPrincipal user,HttpRequest request,AttachmentService attachments,ApplicationDbContext db,
            CancellationToken cancellationToken) =>
            {

                if (!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) //jwt
                {
                    return Results.Unauthorized();
                }


                var isMember = await db.ChatMembers.AnyAsync(m => m.ChatId == chatId && m.UserId == userId,cancellationToken);

                if (!isMember)
                {
                    return Results.Forbid();
                }


                if (fileHash is not { Length: 64 } || !fileHash.All(char.IsAsciiHexDigit))
                {
                    return Results.BadRequest("Invalid file hash");
                }

                if (request.ContentLength is null or <= 0 or > MaxFileSize)
                {
                    return Results.BadRequest("Invalid file size");
                }

                try
                {
                    await attachments.SaveAsync(
                        userId,
                        fileHash,
                        request.Body,
                        cancellationToken
                    );

                    return Results.Ok();
                }
                catch (InvalidDataException)
                {
                    return Results.BadRequest("File hash mismatch");
                }
            })
            .RequireAuthorization();
        
        app.MapGet("/attachments/{attachmentId:int}",
            async (int attachmentId,ClaimsPrincipal user,AttachmentService attachments,ChatService chats,CancellationToken cancellationToken) =>
            {
                if (!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    return Results.Unauthorized();
                }

                var file = await chats.FindAttachmentAsync(
                    userId,
                    attachmentId,
                    cancellationToken
                );

                if (file is null)
                {
                    return Results.NotFound();
                }

                if (!attachments.Exists(file.SenderId, file.Hash))
                {
                    return Results.NotFound();
                }

                var stream = attachments.OpenRead(file.SenderId, file.Hash);

                return Results.File(
                    stream,
                    "application/octet-stream",
                    enableRangeProcessing: true
                );
            })
            .RequireAuthorization();
    }
}
