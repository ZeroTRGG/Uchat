using AeroChat.Models;

namespace AeroChat.Services;

/// <summary>
/// Authentication service contract handling user sessions and profile states.
/// </summary>
public interface IAuthService
{
    /// <summary>Currently authenticated user, or null if logged out.</summary>
    User? CurrentUser { get; }

    /// <summary>Whether a user is currently logged in.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Raised whenever login/logout state changes.</summary>
    event EventHandler<User?>? AuthStateChanged;

    /// <summary>Logs in with username/email and password.</summary>
    Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    /// <summary>Registers a new account.</summary>
    Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    /// <summary>Updates the current user's profile (name, status text and avatar image path; null avatar removes it).</summary>
    Task UpdateProfileAsync(string displayName, string statusMessage, string? avatarUri, CancellationToken cancellationToken = default);

    /// <summary>Logs out the current user.</summary>
    Task LogoutAsync(CancellationToken cancellationToken = default);
}
