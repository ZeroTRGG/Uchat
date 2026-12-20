using System.Security.Claims;
using AeroChat.Shared.Crypto;

namespace server.Crypto;

internal sealed class ChallengeCapacityException() : Exception("Challenge storage is full.");

internal static class MlsEndpoints
{
    private const string DeviceIdClaim = "device_id";

    public static void MapMlsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/mls/key-packages").RequireAuthorization();

        group.MapPost("/publish", PublishAsync);
        group.MapPost("/claim", ClaimAsync);
        group.MapGet("/count", GetAvailableCountAsync);

        var devices = app.MapGroup("/mls/devices")
            .RequireAuthorization()
            .RequireRateLimiting("MlsDeviceRegistration");

        devices.MapPost("/challenge", CreateChallenge);
        devices.MapPost("/register", RegisterDeviceAsync);

        app.MapGet("/mls/chats/{chatId:int}/devices", GetChatDevicesAsync).RequireAuthorization();

        var groups = app.MapGroup("/mls/groups/{chatId:int:min(1)}").RequireAuthorization();

        groups.MapPost("/reserve", ReserveGroupAsync);
        groups.MapPost("/publish", PublishGroupAsync);
        groups.MapGet("", GetGroupAsync);
        groups.MapPost("/updates", PublishUpdateAsync);
        groups.MapGet("/updates", GetNextUpdateAsync);
    }

    private static bool TryGetIdentity(ClaimsPrincipal user, out int userId, out Guid deviceId)
    {
        var validUser = int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

        var validDevice = Guid.TryParse(user.FindFirstValue(DeviceIdClaim), out deviceId);

        return validUser && validDevice && userId > 0 && deviceId != Guid.Empty;
    }

    private static async Task<IResult> PublishAsync(
        PublishKeyPackageRequest request,
        ClaimsPrincipal user,
        MlsKeyPackageService service,
        CancellationToken cancellationToken
    )
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        try
        {
            await service.PublishAsync(userId, deviceId, request, cancellationToken);

            return Results.NoContent();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }
        catch (MlsConflictException)
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> ClaimAsync(
        ClaimKeyPackageRequest request,
        ClaimsPrincipal user,
        MlsKeyPackageService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        try
        {
            var package = await service.ClaimAsync(userId, deviceId, request, cancellationToken);

            return package is null ? Results.NotFound() : Results.Ok(package);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }
        catch (MlsConflictException)
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> GetAvailableCountAsync(
        ClaimsPrincipal user,
        MlsKeyPackageService service,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        var count = await service.GetAvailableCountAsync(userId, deviceId, cancellationToken);

        httpContext.Response.Headers.CacheControl = "no-store";

        return Results.Ok(count);
    }

    private static IResult CreateChallenge(ClaimsPrincipal user, MlsDeviceChallenges challenges, HttpContext httpContext)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        httpContext.Response.Headers.CacheControl = "no-store";

        try
        {
            var challenge = challenges.Create(userId, deviceId);

            return Results.Bytes(challenge, "application/octet-stream");
        }
        catch (ChallengeCapacityException)
        {
            return Results.StatusCode(
                StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> RegisterDeviceAsync(
        RegisterMlsDeviceRequest request,
        ClaimsPrincipal user,
        MlsDeviceService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        try
        {
            await service.RegisterAsync(userId, deviceId, request, cancellationToken);

            return Results.NoContent();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }
        catch (MlsConflictException)
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> GetChatDevicesAsync(
        int chatId,
        ClaimsPrincipal user,
        MlsDeviceService service,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        if (chatId <= 0)
        {
            return Results.BadRequest();
        }

        httpContext.Response.Headers.CacheControl = "no-store";

        var devices = await service.GetChatDevicesAsync(userId, deviceId, chatId, cancellationToken);

        return devices is null ? Results.NotFound() : Results.Ok(devices);
    }

    private static async Task<IResult> ReserveGroupAsync(int chatId, ClaimsPrincipal user, MlsGroupService service, CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        var reservation = await service.ReserveAsync(chatId, userId, deviceId, cancellationToken);

        return reservation is null ? Results.NotFound() : Results.Ok(reservation);
    }

    private static async Task<IResult> PublishGroupAsync(
        int chatId,
        PublishMlsGroupRequest request,
        ClaimsPrincipal user,
        MlsGroupService service,
        CancellationToken cancellationToken
    )
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        try
        {
            var published = await service.PublishAsync(chatId, userId, deviceId, request, cancellationToken);

            return published ? Results.NoContent() : Results.NotFound();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }
        catch (System.Text.Json.JsonException)
        {
            return Results.BadRequest();
        }
        catch (MlsConflictException)
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> GetGroupAsync(
        int chatId,
        ClaimsPrincipal user,
        MlsGroupService service,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        httpContext.Response.Headers.CacheControl = "no-store";

        var group = await service.GetAsync(chatId, userId, deviceId, cancellationToken);

        return group is null ? Results.NotFound() : Results.Ok(group);
    }

    private static async Task<IResult> PublishUpdateAsync(
        int chatId,
        PublishMlsGroupUpdateRequest request,
        ClaimsPrincipal user,
        MlsGroupService service,
        CancellationToken cancellationToken
    )
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        try
        {
            var published = await service.PublishUpdateAsync(chatId, userId, deviceId, request, cancellationToken);

            return published ? Results.NoContent() : Results.NotFound();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest();
        }
        catch (System.Text.Json.JsonException)
        {
            return Results.BadRequest();
        }
        catch (MlsMembershipChangedException)
        {
            return Results.UnprocessableEntity(new { code = "MLS_UPDATE_REJECTED" });
        }
        catch (MlsConflictException)
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> GetNextUpdateAsync(
        int chatId,
        long after,
        ClaimsPrincipal user,
        MlsGroupService service,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        if (!TryGetIdentity(user, out var userId, out var deviceId))
        {
            return Results.Unauthorized();
        }

        if (after < 0)
        {
            return Results.BadRequest();
        }

        httpContext.Response.Headers.CacheControl = "no-store";

        try
        {
            var update = await service.GetNextUpdateAsync(chatId, userId, deviceId, after, cancellationToken);

            return update is null ? Results.NoContent() : Results.Ok(update);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Forbid();
        }
    }
}