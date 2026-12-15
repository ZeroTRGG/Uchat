namespace AeroChat.Shared.Auth;

public sealed class RegisterRequest
{
    public required string Name { get; init; }
    public required string Mail { get; init; }
    public required string Password { get; init; }
}