namespace server.Auth.SigningKeys;

internal enum SigningKeyStatus
{
    Active = 1,
    Retired = 2,
    Revoked = 3
}

internal sealed class SigningKey
{
    public required string KeyId { get; init; }
    public required byte[] Secret { get; init; }
    public required SigningKeyStatus Status { get; set; }

    public required DateTime CreatedAt { get; init; }
    public DateTime? RetiredAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}