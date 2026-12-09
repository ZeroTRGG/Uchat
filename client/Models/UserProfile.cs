using System;

public class UserProfile
{
    public int Id { get; set; }

    public string Email { get; set; } = string.Empty;
    public string? Username { get; set; }

    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_displayName))
            {
                return _displayName;
            }

            if (!string.IsNullOrWhiteSpace(Username))
            {
                return Username;
            }

            if (!string.IsNullOrWhiteSpace(Email))
            {
                var atIndex = Email.IndexOf('@');
                return atIndex > 0 ? Email[..atIndex] : Email;
            }

            return "Aero User";
        }
        set => _displayName = value;
    }

    private string? _displayName;

    public string AvatarColor { get; set; } = "#4FA8E8";

    public string AvatarInitials
    {
        get => string.IsNullOrWhiteSpace(_avatarInitials)
            ? ComputeInitials(DisplayName)
            : _avatarInitials;
        set => _avatarInitials = value;
    }

    private string? _avatarInitials;

    public string StatusMessage { get; set; } = "Online";

    public static string ComputeInitials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "AU";
        }

        var parts = name.Trim().Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        }

        var single = parts[0];
        return single.Length >= 2
            ? $"{char.ToUpperInvariant(single[0])}{char.ToUpperInvariant(single[1])}"
            : char.ToUpperInvariant(single[0]).ToString();
    }
}
