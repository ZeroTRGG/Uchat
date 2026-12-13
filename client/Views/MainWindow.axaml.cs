using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        MessagesScrollViewer.ScrollChanged += (_, _) => OnMessagesScrolled();
        ShellGrid.SizeChanged += (_, e) => ApplyChatListLimit(e.NewSize.Width);
    }

    /// <summary>The chat list may be dragged up to 75% of the window, keeping room for the conversation.</summary>
    private void ApplyChatListLimit(double totalWidth)
    {
        const double railAndSplitter = 64 + 5;
        const double minConversation = 360;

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
            _viewModel.IncomingMessageShown -= OnIncomingMessageShown;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
        {
            _viewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
            _viewModel.IncomingMessageShown += OnIncomingMessageShown;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateContentPlacement();

        ScrollMessagesToEnd();
    }

    // ------------------------------------------------ "Scroll to newest" button

    /// <summary>Closer to the end than this counts as reading the newest messages.</summary>
    private const double BottomThreshold = 60;

    /// <summary>Messages from others that arrived while the reader was scrolled up.</summary>
    private int _unseenCount;

    private bool IsNearBottom =>
        MessagesScrollViewer.Offset.Y
        >= MessagesScrollViewer.Extent.Height - MessagesScrollViewer.Viewport.Height - BottomThreshold;

    private void OnScrollToBottomRequested(object? sender, EventArgs e)
    {
        _unseenCount = 0;
        ScrollMessagesToEnd();
    }

    private void OnIncomingMessageShown(object? sender, EventArgs e)
    {
        // Checked before the new message is laid out, so this is where the reader was.
        if (IsNearBottom)
        {
            ScrollMessagesToEnd();
            return;
        }

        _unseenCount++;
        UpdateScrollDownButton();
    }

    private void OnMessagesScrolled()
    {
        if (IsNearBottom)
        {
            _unseenCount = 0;
        }

        UpdateScrollDownButton();
    }

    private void OnScrollDownTapped(object? sender, TappedEventArgs e)
    {
        _unseenCount = 0;
        ScrollMessagesToEnd();
        e.Handled = true;
    }

    private void UpdateScrollDownButton()
    {
        ScrollDownButton.IsVisible = !IsNearBottom;
        UnseenBadge.IsVisible = _unseenCount > 0;
        UnseenCount.Text = _unseenCount > 99 ? "99+" : _unseenCount.ToString();
    }

    /// <summary>Below this width the Call / Video buttons drop their labels so the chat name stays readable.</summary>
    private const double CompactHeaderWidth = 480;

    private void OnChatHeaderSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ChatHeaderGrid.Classes.Set("compactHeader", e.NewSize.Width < CompactHeaderWidth);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsChatsTab))
        {
            UpdateContentPlacement();
        }
    }

    /// <summary>
    /// The chat list (and its splitter) is only shown on the Chats tab; on the other tabs the
    /// content spreads over its column too, instead of leaving an empty strip there.
    /// </summary>
    private void UpdateContentPlacement()
    {
        var chatsTab = _viewModel?.IsChatsTab ?? true;
        Grid.SetColumn(ContentPanel, chatsTab ? 3 : 1);
        Grid.SetColumnSpan(ContentPanel, chatsTab ? 1 : 3);
    }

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
