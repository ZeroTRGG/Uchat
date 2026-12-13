using AeroChat.Models;
namespace AeroChat.Services;

public interface IAuthService
{
    UserProfile? CurrentUser { get; }

    bool IsAuthenticated { get; }

    event EventHandler<UserProfile?>? AuthStateChanged;

    Task<bool> LoginAsync(string usernameOrEmail, string password, bool rememberMe = false, CancellationToken cancellationToken = default);

    Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    Task LogoutAsync(CancellationToken cancellationToken = default);

    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    Task<bool> RestoreAsync(CancellationToken cancellationToken = default);
}
