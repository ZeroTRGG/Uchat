using System.ComponentModel;
using System.Diagnostics;
using AeroChat.Models;
using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace AeroChat.Views;

public partial class AttachmentTile : UserControl
{
    private Attachment? _file;
    private CancellationTokenSource? _preview;

    public AttachmentTile()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Bind(DataContext as Attachment);
        DetachedFromVisualTree += (_, _) => Bind(null);
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree())
            {
                Bind(DataContext as Attachment);
            }
        };
    }

    private void Bind(Attachment? file)
    {
        if (_file != null)
        {
            _file.PropertyChanged -= Changed;
        }
        _preview?.Cancel();
        _preview?.Dispose();
        MediaPreview.Clear(Picture);
        Preview.IsVisible = false;
        Card.IsVisible = true;
        _file = file;
        if (file != null)
        {
            file.PropertyChanged += Changed;
            _preview = new CancellationTokenSource();
            Refresh(file);
        }
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_file != null && e.PropertyName is nameof(Attachment.IsDownloading) or nameof(Attachment.IsDownloaded))
        {
            Refresh(_file);
        }
    }

    private void Refresh(Attachment file)
    {
        var action = file.IsDownloading ? "Downloading…" : file.IsDownloaded ? "Open" : "Download";
        Details.Text = $"{file.SizeLabel}  ·  {action}";
        Symbol.Data = Geometry.Parse(file.IsDownloaded
            ? "M1 0H12L18 6V22H1ZM3 2V20H16V8H10V2Z"
            : "M9 0H11V12L16 7L18 9L10 17L2 9L4 7L9 12ZM1 19H19V21H1Z");
        if (file.IsMedia && file.IsDownloaded && !file.IsDownloading && file.LocalPath != null)
        {
            _ = MediaPreview.ShowAsync(Picture, file, false, _preview!.Token, () =>
            {
                var scroll = this.FindAncestorOfType<ScrollViewer>();
                var follow = scroll != null && scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y < 60;
                Preview.IsVisible = true;
                Card.IsVisible = false;
                if (follow)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(scroll!.ScrollToEnd,
                        Avalonia.Threading.DispatcherPriority.Background);
                }
            });
        }
    }

    private async void Open(object? sender, RoutedEventArgs args)
    {
        if (_file is not { } file || TopLevel.GetTopLevel(this) is not Window { DataContext: MainViewModel vm } owner)
        {
            return;
        }

        try
        {
            await vm.FetchAsync(file);
            if (file.LocalPath is not { } path || file != _file)
            {
                return;
            }

            if (file.IsMedia && vm.SelectedChat is { } chat)
            {
                new MediaViewer().Open(owner, chat.Messages, file);
                return;
            }
            await OpenDocument(owner, file, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException)
        {
            vm.ShowToast("Could not open this attachment.");
        }
    }

    private static async Task OpenDocument(Window owner, Attachment file, string path)
    {
        // Never launch arbitrary executable extensions or trust a remote path.
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".opus"
            or ".pdf" or ".txt" or ".docx" or ".xlsx" or ".pptx" or ".odt" or ".zip"
            or ".mp4" or ".m4v" or ".avi" or ".mov" or ".mkv" or ".webm")
        {
            var local = path + ext;
            if (!File.Exists(local))
            {
                await using (var input = File.OpenRead(path))
                await using (var output = File.Create(local))
                {
                    await input.CopyToAsync(output);
                }
            }
            Process.Start(new ProcessStartInfo(local) { UseShellExecute = true })?.Dispose();
            return;
        }

        var target = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = Path.GetFileName(file.FileName.Replace('\\', '/'))
        });
        if (target != null)
        {
            await using var input = File.OpenRead(path);
            await using var output = await target.OpenWriteAsync();
            if (output.CanSeek)
            {
                output.SetLength(0);
            }
            await input.CopyToAsync(output);
        }
    }
}
