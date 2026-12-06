using AeroChat.Models;
namespace AeroChat.Services;

public interface IAuthService
{
    UserProfile? CurrentUser { get; }

    bool IsAuthenticated { get; }

    string ServerHost { get; }

    int ServerPort { get; }

    void SetServer(string host, int port);

    event EventHandler<UserProfile?>? AuthStateChanged;

    Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    Task LogoutAsync(CancellationToken cancellationToken = default);
}
