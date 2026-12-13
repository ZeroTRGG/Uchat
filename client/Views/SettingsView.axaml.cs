using AeroChat.Services;
using System.ComponentModel;
using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AeroChat.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        foreach (var swatch in BackgroundSwatches.Children.OfType<Border>())
        {
            if (swatch.Tag is string name && ChatBackground.CreateGradientBrush(name) is { } brush)
            {
                swatch.Background = brush;
            }
        }

        MarkSelectedBackground();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ChatBackground.Instance.PropertyChanged += OnChatBackgroundChanged;
        MarkSelectedBackground();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ChatBackground.Instance.PropertyChanged -= OnChatBackgroundChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnChatBackgroundChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatBackground.Preset))
        {
            MarkSelectedBackground();
        }
    }

    /// <summary>Rings the swatch of the wallpaper in use (none for a custom picture).</summary>
    private void MarkSelectedBackground()
    {
        var current = ChatBackground.Instance.UseDefault ? ChatBackground.Default : ChatBackground.Instance.Preset;
        foreach (var swatch in BackgroundSwatches.Children.OfType<Border>())
        {
            swatch.Classes.Set("selected", Equals(swatch.Tag, current));
        }
    }

    private async void OnChangeAvatarClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose avatar image",
            AllowMultiple = false,
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
        });

        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path))
        {
            await viewModel.SetAvatarAsync(path);
        }
    }

    private void OnBackgroundSwatchTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.Tag is string name)
        {
            ChatBackground.Instance.SelectPreset(name);
        }
    }

    private async void OnChooseBackgroundImageClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose chat background",
            AllowMultiple = false,
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
        });

        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path) && !ChatBackground.Instance.SetCustom(path))
        {
            (DataContext as SettingsViewModel)?.ShowToast("This picture could not be used. Try another image.");
        }
    }
}
