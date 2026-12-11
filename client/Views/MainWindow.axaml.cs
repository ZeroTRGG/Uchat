using AeroChat.Models;
using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AeroChat.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        ShellGrid.SizeChanged += (_, e) => ApplyChatListLimit(e.NewSize.Width);
    }

    /// <summary>The chat list may be dragged up to 75% of the window, keeping room for the conversation.</summary>
    private void ApplyChatListLimit(double totalWidth)
    {
        const double railAndSplitter = 64 + 5;
        const double minConversation = 240;

        var column = ShellGrid.ColumnDefinitions[1];
        var limit = Math.Min(totalWidth * 0.75, totalWidth - railAndSplitter - minConversation);
        column.MaxWidth = Math.Max(column.MinWidth, limit);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            UpdateWindowStateVisuals();
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        UpdateWindowStateVisuals();
        ScrollMessagesToEnd();
        TrySaveVerificationScreenshot();
    }

    private async void TrySaveVerificationScreenshot()
    {
        var path = Environment.GetEnvironmentVariable("AEROCHAT_SCREENSHOT");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var scenario = Environment.GetEnvironmentVariable("AEROCHAT_SCENARIO") ?? "login";
        if (_viewModel is not null)
        {
            if (scenario == "chat")
            {
                await _viewModel.AuthService.LoginAsync("alex.chen@aero.chat", "password");
            }
            else if (scenario == "settings")
            {
                await _viewModel.AuthService.LoginAsync("alex.chen@aero.chat", "password");
                _viewModel.ShowSettingsCommand.Execute(null);
            }
            else if (scenario == "calls")
            {
                await _viewModel.AuthService.LoginAsync("alex.chen@aero.chat", "password");
                _viewModel.ShowCallsCommand.Execute(null);
            }
        }

        await Task.Delay(1000);

        var width = (int)Math.Ceiling(WindowFrame.Bounds.Width);
        var height = (int)Math.Ceiling(WindowFrame.Bounds.Height);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
            new PixelSize(width, height),
            new Vector(96, 96));
        bitmap.Render(WindowFrame);
        bitmap.Save(path);

        if (Environment.GetEnvironmentVariable("AEROCHAT_EXIT_AFTER_SCREENSHOT") == "1")
        {
            Environment.Exit(0);
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
        }

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
        {
            _viewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
        }

        ScrollMessagesToEnd();
    }

    private void OnScrollToBottomRequested(object? sender, EventArgs e) => ScrollMessagesToEnd();

    private void ScrollMessagesToEnd()
    {
        Dispatcher.UIThread.Post(
            () =>
            {
                if (MessagesScrollViewer is null)
                {
                    return;
                }

                MessagesScrollViewer.UpdateLayout();
                MessagesScrollViewer.ScrollToEnd();
            },
            DispatcherPriority.Background);
    }

    private void UpdateWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;

        if (MaximizeGlyph is not null)
        {
            MaximizeGlyph.IsVisible = !maximized;
        }

        if (RestoreGlyph is not null)
        {
            RestoreGlyph.IsVisible = maximized;
        }

        if (WindowFrame is not null)
        {
            WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
        }

        if (RootLayout is not null)
        {
            RootLayout.Margin = maximized ? new Thickness(0) : new Thickness(14);
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // Let the caption buttons handle their own clicks.
        if (e.Source is Control source && source.FindAncestorOfType<Button>() is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnResizeHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: string tag })
        {
            return;
        }

        var edge = tag switch
        {
            "Top" => WindowEdge.North,
            "Bottom" => WindowEdge.South,
            "Left" => WindowEdge.West,
            "Right" => WindowEdge.East,
            "TopLeft" => WindowEdge.NorthWest,
            "TopRight" => WindowEdge.NorthEast,
            "BottomLeft" => WindowEdge.SouthWest,
            "BottomRight" => WindowEdge.SouthEast,
            _ => (WindowEdge?)null
        };

        if (edge is not null)
        {
            BeginResizeDrag(edge.Value, e);
        }
    }

    private void OnMessageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            if (_viewModel?.SendMessageCommand.CanExecute(null) == true)
            {
                _viewModel.SendMessageCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape && _viewModel is not null)
        {
            _viewModel.CancelComposerContextCommand.Execute(null);
            _viewModel.CloseEmojiPanelCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>The message a context-menu item belongs to (found through the bubble the menu was opened on).</summary>
    private static Message? MessageOf(object? sender)
    {
        if (sender is not Control item)
        {
            return null;
        }

        if (item.DataContext is Message direct)
        {
            return direct;
        }

        var menu = item.FindLogicalAncestorOfType<ContextMenu>();
        return (menu?.PlacementTarget as Control)?.DataContext as Message;
    }

    /// <summary>The "⋯" button: opens the same menu as a right click (for mice and trackpads without one).</summary>
    private void OnMessageMenuPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var bubble = (sender as Visual)?.GetVisualAncestors()
            .OfType<Border>()
            .FirstOrDefault(b => b.Classes.Contains("bubble"));

        if (bubble?.ContextMenu is { } menu)
        {
            menu.Open(bubble);
            e.Handled = true;
        }
    }

    /// <summary>Double click on a message starts a reply to it.</summary>
    private void OnMessageDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is Message message)
        {
            _viewModel?.StartReply(message);
            ComposerBox.Focus();
        }
    }

    private void OnReplyMessageClick(object? sender, RoutedEventArgs e)
    {
        if (MessageOf(sender) is { } message)
        {
            _viewModel?.StartReply(message);
            ComposerBox.Focus();
        }
    }

    private void OnEditMessageClick(object? sender, RoutedEventArgs e)
    {
        if (MessageOf(sender) is { } message)
        {
            _viewModel?.StartEdit(message);
            ComposerBox.Focus();
            ComposerBox.CaretIndex = ComposerBox.Text?.Length ?? 0;
        }
    }

    private void OnDeleteMessageClick(object? sender, RoutedEventArgs e)
    {
        if (MessageOf(sender) is { } message)
        {
            _viewModel?.RequestDelete(message);
        }
    }

    private async void OnCopyMessageClick(object? sender, RoutedEventArgs e)
    {
        if (MessageOf(sender) is { } message && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(message.Body);
        }
    }

    private void OnEmojiBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.CloseEmojiPanelCommand.Execute(null);
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e)
    {
        ToggleMaximize();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

}
