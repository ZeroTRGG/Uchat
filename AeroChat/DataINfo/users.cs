using System;

namespace AeroChat.Datainfo;


public class user
{
    public int Id { get; set; }

    // public string? avatarPath { get; set; }
    public string Email { get; set; }
    public string? Username { get; set; }
    public string? Name { get; set; }
    
    public string PasswordHash { get; set; }

    public DateTime RegistredAt { get; set; }

    public DateTime LastSeenAt { get; set; }

}