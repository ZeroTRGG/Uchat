using System.Net;
using System.Net.Http.Json;
using AeroChat.Shared.Crypto;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace AeroChat.Crypto;

internal sealed class MlsDeviceClient(HttpClient httpClient, DeviceKeyStore deviceKeyStore)
{
    private const string ChallengeEndpoint = "mls/devices/challenge";

    private const string RegisterEndpoint = "mls/devices/register";

    private const int MaxDeviceResponseBytes = 1024 * 1024;

    private async Task<byte[]> GetChallengeAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ChallengeEndpoint);

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(DeviceRegistrationProof.ChallengeSizeBytes, cancellationToken);

        var challenge = await response.Content.ReadAsByteArrayAsync(cancellationToken);

        if (challenge.Length != DeviceRegistrationProof.ChallengeSizeBytes)
        {
            throw new InvalidDataException("Invalid registration challenge.");
        }

        return challenge;
    }

    public async Task RegisterAsync(string serverAddress, int userId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        var challenge = await GetChallengeAsync(cancellationToken);

        var registration = await deviceKeyStore.CreateRegistrationAsync(serverAddress, userId, deviceId, challenge, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, RegisterEndpoint)
        {
            Content = JsonContent.Create(registration)
        };

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            throw new InvalidDataException("Unexpected device registration response.");
        }
    }

    public async Task<List<MlsDeviceResponse>> GetChatDevicesAsync(int chatId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        using var response = await httpClient.GetAsync($"mls/chats/{chatId}/devices", HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(MaxDeviceResponseBytes, cancellationToken);

        var devices = await response.Content.ReadFromJsonAsync<List<MlsDeviceResponse>>(cancellationToken)
            ?? throw new InvalidDataException("Missing device list.");

        if (devices.Count == 0)
        {
            throw new InvalidDataException("Empty device list.");
        }

        var uniqueDevices = new HashSet<(int, Guid)>();

        foreach (var device in devices)
        {
            if (device is null ||
                device.UserId <= 0 ||
                device.DeviceId == Guid.Empty ||
                device.IdentityPublicKey?.Length != Ed25519.PublicKeySize ||
                !Ed25519.ValidatePublicKeyFull(device.IdentityPublicKey, 0) ||
                !uniqueDevices.Add((device.UserId, device.DeviceId)))
            {
                throw new InvalidDataException("Invalid device identity.");
            }
        }

        return devices;
    }
}