using AeroChat.Models;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AeroChat.Services;

/// <summary>
/// Stickers bundled as resources under Assets/Stickers/&lt;pack&gt;/&lt;name&gt;.png.
/// A sticker id is "pack/name"; decoded bitmaps are cached for the lifetime of the app.
/// </summary>
public static class StickerCatalog
{
    private const string Root = "avares://AeroChat/Assets/Stickers/";

    private static readonly Lazy<IReadOnlyList<string>> Ids = new(Discover);
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>All sticker ids, sorted by pack and name.</summary>
    public static IReadOnlyList<string> All => Ids.Value;

    public static bool Contains(string id) => All.Contains(id, StringComparer.Ordinal);

    /// <summary>The sticker's bitmap, or null when there is no such sticker or it cannot be decoded.</summary>
    public static Bitmap? Load(string id)
    {
        if (!Contains(id))
        {
            return null;
        }

        lock (Gate)
        {
            if (Cache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            Bitmap? bitmap;
            try
            {
                using var stream = AssetLoader.Open(new Uri(Root + id + ".png"));
                bitmap = new Bitmap(stream);
            }
            catch (Exception)
            {
                bitmap = null;
            }

            Cache[id] = bitmap;
            return bitmap;
        }
    }

    private static IReadOnlyList<string> Discover()
    {
        try
        {
            return AssetLoader.GetAssets(new Uri(Root), null)
                .Select(uri => Uri.UnescapeDataString(uri.AbsolutePath))
                .Select(path => path[(path.IndexOf("/Assets/Stickers/", StringComparison.Ordinal) + "/Assets/Stickers/".Length)..])
                .Where(path => path.EndsWith(".png", StringComparison.Ordinal))
                .Select(path => path[..^".png".Length])
                .Where(RichBody.IsValidStickerId)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }
}
