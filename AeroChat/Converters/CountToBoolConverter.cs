using System.Globalization;
using Avalonia.Data.Converters;

namespace AeroChat.Converters;

/// <summary>True when a numeric count is greater than zero (used for unread badges).</summary>
public sealed class CountToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int count && count > 0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
