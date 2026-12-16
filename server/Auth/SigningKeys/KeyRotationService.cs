namespace server.Auth.SigningKeys;

internal sealed class KeyRotationService(
    SigningKeyProvider keyProvider,
    TimeProvider timeProvider,
    ILogger<KeyRotationService> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(
       CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(CheckInterval, timeProvider);

        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                await keyProvider.RotateAsync(cancellationToken);

                await keyProvider.CleanupAsync(cancellationToken);
            }
            catch (IOException exception)
            {
                logger.LogError(exception, "Failed to update signing keys.");
            }
        }
    }

}