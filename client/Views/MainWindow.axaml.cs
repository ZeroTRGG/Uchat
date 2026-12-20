using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AeroChat.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;
    private readonly ResourceInclude _classicBlue = new(new Uri("avares://Uchat/"))
    {
        Source = new Uri("avares://Uchat/Styles/ClassicBlue.axaml")
    };
    private readonly ResourceInclude _midnight = new(new Uri("avares://Uchat/"))
    {
        Source = new Uri("avares://Uchat/Styles/Midnight.axaml")
    };
    private readonly ResourceInclude _teaGarden = new(new Uri("avares://Uchat/"))
    {
        Source = new Uri("avares://Uchat/Styles/TeaGarden.axaml")
    };
    private GridLength _directoryWidth = new(280);
    private ResourceInclude? _activePalette;

    public MainWindow()
    {
        InitializeComponent();
        AttachmentComposer.Connect(ConversationBody, AttachButton);

        Styles.Add(new Style(x => x.OfType<FlyoutPresenter>().Class("reactionMenu"))
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty, new CornerRadius(16)),
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(6, 4)),
                new Setter(Avalonia.Layout.Layoutable.MinWidthProperty, 0.0),
                new Setter(Avalonia.Layout.Layoutable.MinHeightProperty, 0.0)
            }
        });

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        MainShell.SizeChanged += (_, e) => ApplyChatListLimit(e.NewSize.Width);
        MessagesScrollViewer.ScrollChanged += (_, _) => OnMessagesScrolled();
    }

    /// <summary>The chat list may be dragged up to 75% of the window, keeping room for the conversation.</summary>
    private void ApplyChatListLimit(double totalWidth)
    {
        const double railAndSplitter = 64 + 5;
        const double minConversation = 240;

        var column = MainShell.ColumnDefinitions[1];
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

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        UpdateWindowStateVisuals();

        if (_viewModel is not null)
        {
            await _viewModel.InitializeAsync();
        }

        ScrollMessagesToEnd();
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
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
            _viewModel.ScrollToMessageRequested -= OnScrollToMessageRequested;
            _viewModel.MessageSearchFocusRequested -= OnMessageSearchFocusRequested;
            _viewModel.IncomingMessageShown -= OnIncomingMessageShown;
            _viewModel.SettingsViewModel.Settings.PropertyChanged -= OnAppearanceChanged;
        }

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
            _viewModel.ScrollToMessageRequested += OnScrollToMessageRequested;
            _viewModel.MessageSearchFocusRequested += OnMessageSearchFocusRequested;
            _viewModel.IncomingMessageShown += OnIncomingMessageShown;
            _viewModel.SettingsViewModel.Settings.PropertyChanged += OnAppearanceChanged;
        }

        ApplyTheme();
        ScrollMessagesToEnd();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ActiveTab) or nameof(MainViewModel.IsChatsTab))
            UpdateDirectoryVisibility();
    }

    private void OnAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Models.AppSettings.ThemeName))
            ApplyTheme();
    }

    private void ApplyTheme()
    {
        var theme = _viewModel?.SettingsViewModel.Settings.ThemeName;
        var midnight = theme == Models.AppSettings.Midnight;
        var teaGarden = theme == Models.AppSettings.TeaGarden;
        var classic = midnight || theme == Models.AppSettings.ClassicBlue;
        var palette = theme switch
        {
            Models.AppSettings.Midnight => _midnight,
            Models.AppSettings.TeaGarden => _teaGarden,
            _ => null
        };
        // Both themes use the same base resources for shadows and wallpaper.
        if (_activePalette != null && _activePalette != palette)
            Resources.MergedDictionaries.Remove(_activePalette);
        if (classic && !Resources.MergedDictionaries.Contains(_classicBlue))
            Resources.MergedDictionaries.Add(_classicBlue);
        else if (!classic)
            Resources.MergedDictionaries.Remove(_classicBlue);
        if (palette != null && palette != _activePalette)
            Resources.MergedDictionaries.Add(palette);
        _activePalette = palette;
        RequestedThemeVariant = midnight ? ThemeVariant.Dark : ThemeVariant.Light;
        var vk2010 = theme == Models.AppSettings.ClassicBlue;
        Classes.Set("vk2010", vk2010);
        // Keep the definitions in place: changing their count during a theme switch
        // invalidates Avalonia's cached cell ranges while controls move between rows.
        WindowBody.RowDefinitions[0].Height = new GridLength(vk2010 ? 42 : 32);
        WindowBody.RowDefinitions[2].Height = new GridLength(midnight ? 24 : 0);
        MainShell.ColumnDefinitions[0].Width = new GridLength(vk2010 ? 150 : 64);
        UpdateDirectoryVisibility();
        StandardChatHost.IsVisible = !vk2010;
        ClassicChatHost.IsVisible = vk2010;
        Classes.Set("tea", teaGarden);
        Classes.Set("classic", classic);
        Classes.Set("midnight", midnight);
        UpdateWindowStateVisuals();
    }

    private void UpdateDirectoryVisibility()
    {
        var vk2010 = _viewModel?.SettingsViewModel.Settings.ThemeName == Models.AppSettings.ClassicBlue;
        var showDirectory = !vk2010 && (_viewModel?.IsChatsTab ?? true);

        var directory = MainShell.ColumnDefinitions[1];
        if (!showDirectory && DirectoryPage.IsVisible && directory.Width.Value > 0)
            _directoryWidth = directory.Width;

        directory.MinWidth = showDirectory ? 200 : 0;
        if (!showDirectory)
            directory.Width = new GridLength(0);
        else if (!DirectoryPage.IsVisible)
            directory.Width = _directoryWidth;

        MainShell.ColumnDefinitions[2].Width = new GridLength(showDirectory ? 5 : 0);
        DirectorySplitter.IsVisible = showDirectory;
        DirectoryPage.IsVisible = showDirectory;

        if (showDirectory && MainShell.Bounds.Width > 0)
            ApplyChatListLimit(MainShell.Bounds.Width);
    }

    private void OnClassicBackToChats(object? sender, RoutedEventArgs e)
    {
        if (Classes.Contains("vk2010") && _viewModel is not null)
            _viewModel.SelectedChat = null;
    }

    private void OnMessageContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Border { DataContext: Models.Message {IsCall: false,
            IsEditing: false, IsConfirmingDelete: false, IsSaving: false } message } bubble)
            return;

        var flyout = new Flyout();
        flyout.FlyoutPresenterClasses.Add("reactionMenu");

        var root = new StackPanel { Spacing = 2 };

        var reactionBar = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 2
        };

        foreach (var item in message.QuickReactions)
        {
            var button = new Button
            {
                Content = item.Emoji,
                FontSize = 16,
                Padding = new Thickness(0),
                MinWidth = 32,
                MinHeight = 32,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Background = Avalonia.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(16)
            };
            button.Click += (_, _) =>
            {
                flyout.Hide();
                _viewModel?.ToggleReactionCommand.Execute(item);
            };
            reactionBar.Children.Add(button);
        }

        root.Children.Add(reactionBar);

        if (message.IsOutgoing)
        {
            root.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(4, 3),
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(45, 128, 128, 128))
            });

            root.Children.Add(CreateMenuButton("Edit", () =>
            {
                flyout.Hide();
                message.BeginEditCommand.Execute(null);
            }));

            root.Children.Add(CreateMenuButton("Delete", () =>
            {
                flyout.Hide();
                message.BeginDeleteCommand.Execute(null);
            }, isDanger: true));
        }

        flyout.Content = root;
        flyout.ShowAt(bubble, showAtPointer: true);
        e.Handled = true;

        static Button CreateMenuButton(string text, Action onClick, bool isDanger = false)
        {
            var btn = new Button
            {
                Content = text,
                FontSize = 13,
                Padding = new Thickness(10, 6),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Background = Avalonia.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8)
            };
            if (isDanger)
                btn.Foreground = Avalonia.Media.Brush.Parse("#D9534F");
            btn.Click += (_, _) => onClick();
            return btn;
        }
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

    private void OnMessageSearchFocusRequested(object? sender, EventArgs e)
    {
        if (!StandardChatHost.IsVisible)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            MessageSearchBox.Focus();
            MessageSearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnScrollToMessageRequested(object? sender, Models.Message message)
    {
        if (!StandardChatHost.IsVisible)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var index = _viewModel?.SelectedChat?.Messages.IndexOf(message) ?? -1;
            if (index < 0)
            {
                return;
            }

            MessagesItemsControl.UpdateLayout();
            var container = MessagesItemsControl.ContainerFromIndex(index);
            container?.BringIntoView();
        }, DispatcherPriority.Background);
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

    private sealed record ProfileCard(string Name, string? Username, string Initials, Avalonia.Media.IImage? Avatar)
    {
        public string? Handle => string.IsNullOrWhiteSpace(Username) ? null : "@" + Username;
    }

    internal void OnProfileTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control target || DataContext is not MainViewModel vm) return;

        var settings = vm.SettingsViewModel;
        ProfileCard? card = target.DataContext switch
        {
            Models.Message m => new(m.SenderName, m.SenderUsername,
                m.SenderAvatarInitials, m.SenderAvatar),
            MainViewModel when target.Tag is SettingsViewModel => new(settings.ProfileTitle, settings.Profile?.Username,
                settings.AvatarInitials, target.FindDescendantOfType<Image>()?.Source),
            MainViewModel when vm.SelectedChat is { IsGroup: false } chat =>
                new(chat.DisplayName, chat.PeerUsername, chat.AvatarInitials, chat.Avatar),
            _ => null
        };
        if (card is null) return;

        MiniProfile.DataContext = card;
        MiniProfile.PlacementTarget = target;
        MiniProfile.IsOpen = true;
        e.Handled = true;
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
            WindowFrame.CornerRadius = new CornerRadius(maximized || Classes.Contains("classic") ? 0 : 12);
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
