using AeroChat.Models;

namespace AeroChat.Services;

public enum AuthFailureReason
{
    None,
    InvalidCredentials,
    RegistrationRejected,
    NetworkUnavailable,
    Timeout,
    UnexpectedResponse,
    LocalStorageUnavailable
}

public sealed record AuthOperationResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    AuthFailureReason FailureReason = AuthFailureReason.None);

public interface IAuthService
{
    UserProfile? CurrentUser { get; }
    bool IsAuthenticated { get; }
    event EventHandler<UserProfile?>? AuthStateChanged;
    string ServerAddress { get; }
    Guid DeviceId { get; }

    Task<AuthOperationResult> LoginAsync(string email, string password, bool rememberMe = false, CancellationToken cancellationToken = default);

    Task<AuthOperationResult> RegisterAsync(string displayName, string email, string password, CancellationToken cancellationToken = default);

    Task LogoutAsync(CancellationToken cancellationToken = default);

    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    Task<bool> RestoreAsync(CancellationToken cancellationToken = default);
}
