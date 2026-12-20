using System.Net;
using System.Net.Http.Json;
using AeroChat.Shared.Crypto;
using System.Security.Cryptography;

namespace AeroChat.Crypto;

internal sealed class MlsKeyPackageClient(HttpClient httpClient, DeviceKeyStore deviceKeyStore)
{
    private const int MaxResponseSizeBytes = 8192;

    private const string PublishEndpoint = "mls/key-packages/publish";
    private const string ClaimEndpoint = "mls/key-packages/claim";
    private const string CountEndpoint = "mls/key-packages/count";

    private const int MaxActivePackagesPerDevice = 20;
    private const int TargetPackageCount = 10;

    private readonly SemaphoreSlim _replenishLock = new(1, 1);

    private async Task PublishAsync(string serverAddress, int userId, Guid deviceId, byte[] publicPackage, CancellationToken cancellationToken)
    {
        var signature = await deviceKeyStore.SignKeyPackageAsync(serverAddress, userId, deviceId, publicPackage, cancellationToken);

        var request = new PublishKeyPackageRequest
        {
            PublicPackage = publicPackage,
            IdentitySignature = signature
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, PublishEndpoint)
        {
            Content = JsonContent.Create(request)
        };

        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    public async Task<KeyPackageResponse?> ClaimAsync(
        MlsDeviceResponse device,
        DeviceTrustStore trustStore,
        Guid requestId,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(trustStore);

        if (requestId == Guid.Empty)
        {
            throw new ArgumentException("Invalid request identifier.");
        }

        var trustedKey = await trustStore.GetTrustedKeyAsync(device.UserId, device.DeviceId, cancellationToken);

        if (trustedKey is not null && !CryptographicOperations.FixedTimeEquals(trustedKey, device.IdentityPublicKey))
        {
            throw new CryptographicException("Device identity key has changed.");
        }

        var verificationKey = trustedKey ?? device.IdentityPublicKey;

        var request = new ClaimKeyPackageRequest
        {
            TargetUserId = device.UserId,
            TargetDeviceId = device.DeviceId,
            RequestId = requestId
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, ClaimEndpoint)
        {
            Content = JsonContent.Create(request)
        };

        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(MaxResponseSizeBytes, cancellationToken);

        var package = await response.Content.ReadFromJsonAsync<KeyPackageResponse>(cancellationToken)
            ?? throw new InvalidDataException("Missing KeyPackage response.");

        if (package.UserId != device.UserId || package.DeviceId != device.DeviceId)
        {
            throw new InvalidDataException("KeyPackage owner mismatch.");
        }

        if (!KeyPackageProof.Verify(device.UserId, device.DeviceId, package.PublicPackage, verificationKey, package.IdentitySignature))
        {
            throw new CryptographicException("Invalid KeyPackage identity signature.");
        }

        var (actualReference, _) = KeyPackageValidator.Validate(package.PublicPackage, device.DeviceId, TimeProvider.System.GetUtcNow());

        if (!string.Equals(actualReference, package.Reference, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("KeyPackage reference mismatch.");
        }

        await trustStore.TrustOrVerifyAsync(device, cancellationToken);

        return package;
    }

    public async Task<int> GetAvailableCountAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(CountEndpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(MaxResponseSizeBytes, cancellationToken);

        var count = await response.Content.ReadFromJsonAsync<int>(cancellationToken);

        if (count < 0 || count > MaxActivePackagesPerDevice)
        {
            throw new InvalidDataException("Invalid available KeyPackage count.");
        }

        return count;
    }

    public async Task EnsureAvailableAsync(
        string serverAddress,
        int userId,
        Guid deviceId,
        MlsKeyPackageStore keyPackageStore,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(keyPackageStore);

        await _replenishLock.WaitAsync(cancellationToken);

        try
        {
            var availableCount = await GetAvailableCountAsync(cancellationToken);

            var missingCount = TargetPackageCount - availableCount;

            for (var i = 0; i < missingCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var package = await keyPackageStore.CreateAndSaveAsync(cancellationToken);

                await PublishAsync(serverAddress, userId, deviceId, package.PublicPackage, cancellationToken);
            }
        }
        finally
        {
            _replenishLock.Release();
        }
    }
}