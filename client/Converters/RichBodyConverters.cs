using System.Globalization;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Data.Converters;

namespace AeroChat.Converters;

/// <summary>Converters for message bodies that may hold a sticker or a GIF; use them with {x:Static}.</summary>
public static class RichBodyConverters
{
    /// <summary>Chat list preview: a sticker reads "🖼 Sticker", a GIF reads "GIF", text stays as it is.</summary>
    public static IValueConverter Preview { get; } = new FuncValueConverter<string?, string>(body =>
    {
        var rich = RichBody.Parse(body);
        return rich.Kind switch
        {
            RichBodyKind.Sticker => "🖼 Sticker",
            RichBodyKind.Gif => "GIF",
            _ => body ?? string.Empty
        };
    });

    /// <summary>The sticker bitmap for a body, or null when the body is not a known sticker.</summary>
    public static IValueConverter StickerImage { get; } = new FuncValueConverter<string?, object?>(body =>
    {
        var rich = RichBody.Parse(body);
        return rich.Kind == RichBodyKind.Sticker ? StickerCatalog.Load(rich.Value) : null;
    });
}
