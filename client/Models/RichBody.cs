using System.Text.RegularExpressions;

namespace AeroChat.Models;

public enum RichBodyKind
{
    Text,
    Sticker,
    Gif
}

/// <summary>
/// A message body that may carry a sticker or a GIF instead of text.
/// The server only stores a string, so a sticker is the whole body "[[sticker:pack/name]]"
/// and a GIF is "[[gif:https://...]]". Anything else, or anything that fails validation, is plain text.
/// </summary>
public readonly record struct RichBody(RichBodyKind Kind, string Value)
{
    public const string StickerPrefix = "[[sticker:";
    public const string GifPrefix = "[[gif:";
    public const string Suffix = "]]";

    /// <summary>
    /// Hosts a GIF may be loaded from, comma separated. Another client must not be able to make
    /// this one fetch an arbitrary address, so a GIF from any other host is shown as text.
    /// These are KLIPY's media hosts from its network requirements page.
    /// </summary>
    public const string GifHosts = "static.klipy.com,static1.klipy.com,static2.klipy.com";

    private const int MaxGifUrlLength = 2048;

    private static readonly Regex StickerId = new(@"\A[a-z0-9_]+/[a-z0-9_]+\z", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedGifHosts = new(
        GifHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        StringComparer.OrdinalIgnoreCase);

    public bool IsText => Kind == RichBodyKind.Text;

    public static RichBody Parse(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return new RichBody(RichBodyKind.Text, string.Empty);
        }

        if (TryUnwrap(body, StickerPrefix, out var id) && IsValidStickerId(id))
        {
            return new RichBody(RichBodyKind.Sticker, id);
        }

        if (TryUnwrap(body, GifPrefix, out var url) && IsAllowedGifUrl(url))
        {
            return new RichBody(RichBodyKind.Gif, url);
        }

        return new RichBody(RichBodyKind.Text, body);
    }

    public static string StickerBody(string id) => StickerPrefix + id + Suffix;

    public static string GifBody(string url) => GifPrefix + url + Suffix;

    public static bool IsValidStickerId(string? id) => id is not null && StickerId.IsMatch(id);

    public static bool IsAllowedGifUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > MaxGifUrlLength || url.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
               && uri.Scheme == Uri.UriSchemeHttps
               && uri.IsDefaultPort
               && string.IsNullOrEmpty(uri.UserInfo)
               && AllowedGifHosts.Contains(uri.Host);
    }

    private static bool TryUnwrap(string body, string prefix, out string inner)
    {
        if (body.Length > prefix.Length + Suffix.Length
            && body.StartsWith(prefix, StringComparison.Ordinal)
            && body.EndsWith(Suffix, StringComparison.Ordinal))
        {
            inner = body.Substring(prefix.Length, body.Length - prefix.Length - Suffix.Length);
            return true;
        }

        inner = string.Empty;
        return false;
    }
}
