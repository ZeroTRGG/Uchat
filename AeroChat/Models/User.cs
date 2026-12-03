using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

/// <summary>
/// A person that can take part in a conversation.
/// </summary>
public partial class User : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _avatarInitials = string.Empty;

    /// <summary>Base avatar colour as a HEX string, e.g. "#4FA8E8".</summary>
    [ObservableProperty]
    private string? _avatarColor;

    [ObservableProperty]
    private bool _isOnline;

    /// <summary>Optional future avatar image. Not used by the mock build.</summary>
    [ObservableProperty]
    private string? _avatarUri;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _email = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>Builds up to two uppercase initials from a display name.</summary>
    public static string BuildInitials(string? name)
    {
        var words = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
        {
            return string.Concat(words[0][0], words[1][0]).ToUpperInvariant();
        }

        if (words.Length == 1)
        {
            var word = words[0];
            return (word.Length >= 2 ? word[..2] : word).ToUpperInvariant();
        }

        return "?";
    }
}
