using AeroChat.Models;

namespace AeroChat.Services;

public enum AuthFailureReason
{
    None,
    InvalidCredentials,
    RegistrationRejected,
    NetworkUnavailable,
    Timeout,
    UnexpectedResponse
}

public sealed record AuthOperationResult(
    bool IsSuccess,
    string? ErrorMessage = null,
    AuthFailureReason FailureReason = AuthFailureReason.None);

public interface IAuthService
{
    UserProfile? CurrentUser { get; }

    bool IsAuthenticated { get; }

    string? AccessToken { get; }

    event EventHandler<UserProfile?>? AuthStateChanged;

    Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);

    Task<AuthOperationResult> LoginWithResultAsync(string email, string password, CancellationToken cancellationToken = default) =>
        WrapAsync(() => LoginAsync(email, password, cancellationToken), AuthFailureReason.InvalidCredentials, "Invalid email or password.");

    Task<AuthOperationResult> RegisterWithResultAsync(string displayName, string email, string password, CancellationToken cancellationToken = default) =>
        WrapAsync(() => RegisterAsync(displayName, email, password, cancellationToken), AuthFailureReason.RegistrationRejected, "Could not create account.");

    Task LogoutAsync(CancellationToken cancellationToken = default);

    private static async Task<AuthOperationResult> WrapAsync(
        Func<Task<bool>> action,
        AuthFailureReason failureReason,
        string fallbackError)
    {
        var ok = await action();
        return ok
            ? new AuthOperationResult(true)
            : new AuthOperationResult(false, fallbackError, failureReason);
    }
}
