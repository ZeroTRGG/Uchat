using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AeroChat.Views;

public partial class MainWindow
{
    /// <summary>Composer sticker button: opens or closes the sticker panel.</summary>
    private void OnStickerButtonClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<StickerPickerView>("StickerPicker")?.Toggle();
    }
}
