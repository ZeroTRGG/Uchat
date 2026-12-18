using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AeroChat.Views;

public partial class AttachmentComposer : UserControl
{
    public AttachmentComposer() => InitializeComponent();

    public static void Connect(Grid conversation, Button button)
    {
        button.Click += async (_, _) =>
        {
            if (conversation.DataContext is not MainViewModel vm ||
                TopLevel.GetTopLevel(button) is not { } window)
            {
                return;
            }

            var chat = vm.SelectedChat;
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Attach files",
                AllowMultiple = true
            });
            if (vm.SelectedChat == chat)
            {
                await vm.AttachAsync(files);
            }
        };

        var hint = new Border
        {
            IsVisible = false,
            IsHitTestVisible = false,
            Background = Brush.Parse("#EA183B55"),
            BorderBrush = Brush.Parse("#68C4FC"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(12),
            ZIndex = 100,
            Child = new TextBlock
            {
                Text = "Drop files to attach",
                FontSize = 21,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetRowSpan(hint, conversation.RowDefinitions.Count);
        conversation.Children.Add(hint);
        conversation.Background ??= Brushes.Transparent;
        DragDrop.SetAllowDrop(conversation, true);

        void Drag(object? sender, DragEventArgs e)
        {
            if (CanDrop(e.Data))
            {
                e.DragEffects = DragDropEffects.Copy;
                hint.IsVisible = true;
                e.Handled = true;
            }
        }

        // Avalonia drag events bubble from the actual hit target, including the text box.
        conversation.AddHandler(DragDrop.DragEnterEvent, Drag, RoutingStrategies.Bubble, true);
        conversation.AddHandler(DragDrop.DragOverEvent, Drag, RoutingStrategies.Bubble, true);
        conversation.AddHandler(DragDrop.DragLeaveEvent, (_, _) => hint.IsVisible = false,
            RoutingStrategies.Bubble, true);
        conversation.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            hint.IsVisible = false;
            if (!CanDrop(e.Data) || conversation.DataContext is not MainViewModel vm ||
                TopLevel.GetTopLevel(conversation) is not { } window)
            {
                return;
            }

            e.Handled = true;
            e.DragEffects = DragDropEffects.Copy;
            var chat = vm.SelectedChat;
            try
            {
                var files = e.Data.GetFiles()?.OfType<IStorageFile>().ToList() ?? [];
                if (files.Count == 0)
                {
                    // Some Linux file managers only offer a URI list.
                    var raw = e.Data.Get("text/uri-list");
                    var text = raw is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) :
                        raw as string ?? e.Data.GetText();
                    foreach (var line in (text ?? "").Split('\n', StringSplitOptions.TrimEntries))
                    {
                        if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile &&
                            !uri.IsUnc && await window.StorageProvider.TryGetFileFromPathAsync(uri) is { } file)
                        {
                            files.Add(file);
                        }
                    }
                }
                if (files.Count == 0)
                {
                    vm.ShowToast("Drop local files, not folders.");
                }
                else if (vm.SelectedChat == chat)
                {
                    await vm.AttachAsync(files);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                vm.ShowToast("Could not read the dropped files.");
            }
        }, RoutingStrategies.Bubble, true);
    }

    private static bool CanDrop(IDataObject data) =>
        data.Contains(DataFormats.Files) || data.Contains("text/uri-list") ||
        data.GetText()?.StartsWith("file://", StringComparison.OrdinalIgnoreCase) == true;
}
