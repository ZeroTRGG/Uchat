using System.Net;
using System.Text.Json;
using AeroChat.Models;

namespace AeroChat.Services;

public sealed record GifResult(string Id, string PreviewUrl, string Url, int Width, int Height);

/// <summary>
/// GIF search on KLIPY. KLIPY requires its API calls and media loads to come from the user's app,
/// so the client talks to it directly; the key is read from the user's machine and is never in the repository.
/// KLIPY also forbids keeping a cache of its media, so nothing is stored.
/// </summary>
public sealed class GifClient
{
    public const string KeyEnvironmentVariable = "KLIPY_API_KEY";

    private const string ApiBase = "https://api.klipy.com/api/v1/";
    private const int PerPage = 24;
    private const int MaxGifBytes = 3 * 1024 * 1024;

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public static GifClient Shared { get; } = new();

    /// <summary>Where the key may be stored instead of the environment variable.</summary>
    public static string KeyFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uchat", "klipy_api_key");

    public bool HasKey => !string.IsNullOrEmpty(ReadKey());

    public Task<IReadOnlyList<GifResult>> TrendingAsync(int page, CancellationToken cancellationToken) =>
        QueryAsync("gifs/trending", null, page, cancellationToken);

    public Task<IReadOnlyList<GifResult>> SearchAsync(string query, int page, CancellationToken cancellationToken) =>
        QueryAsync("gifs/search", query, page, cancellationToken);

    /// <summary>
    /// Downloads a GIF from an allowed host only, without following redirects, within the size limit.
    /// Returns null when the address is not allowed, the download fails or the file is too large.
    /// </summary>
    public static async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        if (!RichBody.IsAllowedGifUrl(url))
        {
            return null;
        }

        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxGifBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxGifBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    private static string? ReadKey()
    {
        var key = Environment.GetEnvironmentVariable(KeyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(key) && File.Exists(KeyFilePath))
        {
            key = File.ReadAllText(KeyFilePath);
        }

        key = key?.Trim();
        return string.IsNullOrEmpty(key) || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? null
            : key;
    }

    private static async Task<IReadOnlyList<GifResult>> QueryAsync(
        string path, string? query, int page, CancellationToken cancellationToken)
    {
        var key = ReadKey() ?? throw new InvalidOperationException("No KLIPY API key.");
        var url = $"{ApiBase}{Uri.EscapeDataString(key)}/{path}?page={Math.Max(1, page)}&per_page={PerPage}&format_filter=gif";
        if (query is not null)
        {
            url += "&q=" + Uri.EscapeDataString(query);
        }

        using var response = await Http.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return Parse(json.RootElement);
    }

    /// <summary>Reads data.data[] items, taking a small rendition for the grid and a medium one to send.</summary>
    private static IReadOnlyList<GifResult> Parse(JsonElement root)
    {
        var results = new List<GifResult>();
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("data", out var items) ||
            items.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("file", out var file))
            {
                continue;
            }

            var preview = Rendition(file, "sm") ?? Rendition(file, "xs") ?? Rendition(file, "md");
            var full = Rendition(file, "md") ?? Rendition(file, "sm") ?? Rendition(file, "hd");
            if (preview is null || full is null)
            {
                continue;
            }

            var id = item.TryGetProperty("id", out var idValue) ? idValue.ToString() : full.Value.Url;
            results.Add(new GifResult(id, preview.Value.Url, full.Value.Url, full.Value.Width, full.Value.Height));
        }

        return results;
    }

    private static (string Url, int Width, int Height)? Rendition(JsonElement file, string size)
    {
        if (!file.TryGetProperty(size, out var variant) || !variant.TryGetProperty("gif", out var gif) ||
            !gif.TryGetProperty("url", out var urlValue) || urlValue.GetString() is not { } url ||
            !RichBody.IsAllowedGifUrl(url))
        {
            return null;
        }

        var width = gif.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi) ? wi : 0;
        var height = gif.TryGetProperty("height", out var h) && h.TryGetInt32(out var hi) ? hi : 0;
        if (gif.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) && bytes > MaxGifBytes)
        {
            return null;
        }

        return (url, width, height);
    }
}
