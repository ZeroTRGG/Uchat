using System;

namespace server.Datainfo;


public class user
{
    public int Id { get; set; }

    public string Email { get; set; }
    public string Username { get; set; }

    public string PasswordHash { get; set; }

    public DateTime RegistredAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public string? AvatarPath { get; set; }
    public string? DisplayName { get; set; }

}