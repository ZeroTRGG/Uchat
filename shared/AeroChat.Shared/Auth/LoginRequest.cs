namespace AeroChat.Shared.Auth;

public sealed class LoginRequest
{
    public required string Mail { get; init; }
    public required string Password { get; init; }
    public required Guid DeviceId { get; init; }
}