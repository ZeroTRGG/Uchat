using System.Net;
using System.Net.Http.Json;
using AeroChat.Shared.Crypto;


namespace AeroChat.Crypto;

internal sealed class MlsGroupClient(HttpClient httpClient)
{
    private const int MaxResponseSizeBytes = 1024 * 1024;

    public async Task<MlsGroupReservation> ReserveAsync(int chatId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        using var response = await httpClient.PostAsync($"mls/groups/{chatId}/reserve", null, cancellationToken);

        response.EnsureSuccessStatusCode();

        var reservation = await response.Content.ReadFromJsonAsync<MlsGroupReservation>(cancellationToken) ?? throw new InvalidDataException("Missing MLS reservation.");

        if (reservation.OperationId == Guid.Empty || reservation.CreatorUserId <= 0 || reservation.CreatorDeviceId == Guid.Empty)
        {
            throw new InvalidDataException("Invalid MLS reservation.");
        }

        return reservation;
    }

    public async Task PublishAsync(int chatId, PublishMlsGroupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        using var response = await httpClient.PostAsJsonAsync($"mls/groups/{chatId}/publish", request, cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    public async Task<MlsGroupResponse?> GetAsync(int chatId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);

        using var response = await httpClient.GetAsync($"mls/groups/{chatId}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(MaxResponseSizeBytes, cancellationToken);

        return await response.Content.ReadFromJsonAsync<MlsGroupResponse>(cancellationToken) ?? throw new InvalidDataException("Missing MLS invitation.");
    }
}