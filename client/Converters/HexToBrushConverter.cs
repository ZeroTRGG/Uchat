using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace AeroChat.Converters;

/// <summary>
/// Turns a HEX avatar colour into a glossy vertical gradient (light top, deep bottom).
/// </summary>
public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly Color Fallback = Color.Parse("#4FA8E8");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var color = Fallback;
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                color = Color.Parse(hex);
            }
            catch (FormatException)
            {
                color = Fallback;
            }
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Lighten(color, 0.34), 0.0),
                new GradientStop(color, 0.52),
                new GradientStop(Darken(color, 0.16), 1.0)
            }
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)(color.R + (255 - color.R) * amount),
        (byte)(color.G + (255 - color.G) * amount),
        (byte)(color.B + (255 - color.B) * amount));

    private static Color Darken(Color color, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount)),
        (byte)(color.G * (1 - amount)),
        (byte)(color.B * (1 - amount)));
}
