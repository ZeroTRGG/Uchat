using System;

namespace server.Datainfo;

public sealed class RefreshToken
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid FamilyId { get; set; }
    public Guid DeviceId { get; set; }
    public required byte[] TokenHash { get; set; }

    public DateTime ExpiredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime FamilyExpiredAt { get; set; }
    public DateTime? RotatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}