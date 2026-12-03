using AeroChat.Models;
using AeroChat.Datainfo;
namespace AeroChat.Services;

/// <summary>
/// Authentication service contract handling user sessions and profile states.
/// </summary>
public interface IAuthService
{
    /// <summary>Currently authenticated user, or null if logged out.</summary>
    user? CurrentUser { get; }

    /// <summary>Whether a user is currently logged in.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Raised whenever login/logout state changes.</summary>
    event EventHandler<user?>? AuthStateChanged;

    /// <summary>Logs in with username/email and password.</summary>
    Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    /// <summary>Registers a new account.</summary>
    Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    /// <summary>Logs out the current user.</summary>
    Task LogoutAsync(CancellationToken cancellationToken = default);
}
