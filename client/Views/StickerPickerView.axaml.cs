using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AeroChat.Models;
using AeroChat.Services;
using AeroChat.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AeroChat.Views;

/// <summary>
/// Sticker panel above the composer. A click on a sticker sends it right away.
/// Closes on Esc, on a click outside, on a chat or tab change and when the emoji picker opens.
/// </summary>
public partial class StickerPickerView : UserControl
{
    /// <summary>Name of the composer button that toggles the panel; a press on it is not a click outside.</summary>
    public const string ToggleButtonName = "StickerButton";

    private readonly ObservableCollection<GifItem> _gifs = new();
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private CancellationTokenSource? _gifQuery;
    private bool _gifsLoaded;
    private MainViewModel? _viewModel;
    private TopLevel? _topLevel;

    public StickerPickerView()
    {
        InitializeComponent();

        StickerList.ItemsSource = StickerCatalog.All
            .Select(id => new StickerItem(id, id[(id.IndexOf('/') + 1)..], StickerCatalog.Load(id)))
            .Where(item => item.Image is not null)
            .ToList();

        GifList.ItemsSource = _gifs;
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            _ = LoadGifsAsync(GifSearchBox.Text);
        };

        DataContextChanged += (_, _) => AttachViewModel(DataContext as MainViewModel);
    }

    public sealed record StickerItem(string Id, string Name, Bitmap? Image);

    /// <summary>A GIF search result; its still preview is filled in once downloaded.</summary>
    public sealed partial class GifItem(string url) : ObservableObject
    {
        public string Url { get; } = url;

        [ObservableProperty]
        private Bitmap? _preview;
    }

    public bool IsOpen => IsVisible;

    public void Open()
    {
        if (_viewModel?.SelectedChat is null)
        {
            return;
        }

        _viewModel.IsEmojiPickerOpen = false;
        _viewModel.IsChatSettingsOpen = false;
        ShowStickers();
        IsVisible = true;
    }

    public void Close() => IsVisible = false;

    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            Open();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _topLevel?.AddHandler(PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _topLevel?.RemoveHandler(PointerPressedEvent, OnTopLevelPointerPressed);
        _topLevel = null;

        base.OnDetachedFromVisualTree(e);
    }

    private void AttachViewModel(MainViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        Close();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SelectedChat):
            case nameof(MainViewModel.ActiveTab):
                Close();
                break;
            case nameof(MainViewModel.IsEmojiPickerOpen) when _viewModel?.IsEmojiPickerOpen == true:
                Close();
                break;
        }
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsOpen && e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsOpen || e.Source is not Visual source)
        {
            return;
        }

        var inside = source == this || this.IsVisualAncestorOf(source);
        var onToggle = source.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Any(control => control.Name == ToggleButtonName);
        if (!inside && !onToggle)
        {
            Close();
        }
    }

    private void OnStickersTabClick(object? sender, RoutedEventArgs e) => ShowStickers();

    private void OnGifTabClick(object? sender, RoutedEventArgs e)
    {
        StickersPage.IsVisible = false;
        GifPage.IsVisible = true;
        GifSearchBox.Focus();
        if (!_gifsLoaded)
        {
            _ = LoadGifsAsync(GifSearchBox.Text);
        }
    }

    /// <summary>The request waits until the user stops typing for a moment.</summary>
    private void OnGifSearchChanged(object? sender, TextChangedEventArgs e)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private async Task LoadGifsAsync(string? query)
    {
        _gifQuery?.Cancel();
        var cancel = _gifQuery = new CancellationTokenSource();
        _gifsLoaded = true;
        _gifs.Clear();

        if (!GifClient.Shared.HasKey)
        {
            ShowGifStatus($"GIF search needs a KLIPY API key. Set {GifClient.KeyEnvironmentVariable} or put the key in {GifClient.KeyFilePath}.");
            return;
        }

        ShowGifStatus("Loading…");
        IReadOnlyList<GifResult> results;
        try
        {
            results = string.IsNullOrWhiteSpace(query)
                ? await GifClient.Shared.TrendingAsync(1, cancel.Token)
                : await GifClient.Shared.SearchAsync(query.Trim(), 1, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            if (!cancel.IsCancellationRequested)
            {
                _gifsLoaded = false;
                ShowGifStatus("Could not load GIFs. Check the connection and the KLIPY key.");
            }

            return;
        }

        if (cancel.IsCancellationRequested)
        {
            return;
        }

        ShowGifStatus(results.Count == 0 ? "Nothing found." : null);
        var items = results.Select(result => (Item: new GifItem(result.Url), result.PreviewUrl)).ToList();
        foreach (var (item, _) in items)
        {
            _gifs.Add(item);
        }

        foreach (var (item, previewUrl) in items)
        {
            var bytes = await GifClient.DownloadAsync(previewUrl, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                return;
            }

            if (bytes is not null)
            {
                try
                {
                    using var stream = new MemoryStream(bytes);
                    item.Preview = Bitmap.DecodeToWidth(stream, 160);
                }
                catch (Exception)
                {
                    // A preview that cannot be decoded just stays empty.
                }
            }
        }
    }

    private void ShowGifStatus(string? text)
    {
        GifStatus.Text = text ?? string.Empty;
        GifStatus.IsVisible = text is not null;
    }

    private async void OnGifClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string url } && RichBody.IsAllowedGifUrl(url))
        {
            await SendAsync(RichBody.GifBody(url));
        }
    }

    private void ShowStickers()
    {
        StickersPage.IsVisible = true;
        GifPage.IsVisible = false;
    }

    private async void OnStickerClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string id } && RichBody.IsValidStickerId(id))
        {
            await SendAsync(RichBody.StickerBody(id));
        }
    }

    /// <summary>
    /// Sends a special body through the normal send command, keeping what the user was typing:
    /// the draft is put aside, the code is sent, and the draft comes back even if sending failed.
    /// </summary>
    private async Task SendAsync(string body)
    {
        var viewModel = _viewModel;
        if (viewModel is null || viewModel.SendMessageCommand.IsRunning)
        {
            return;
        }

        var draft = viewModel.MessageText;
        viewModel.MessageText = body;
        try
        {
            await viewModel.SendMessageCommand.ExecuteAsync(null);
        }
        catch (Exception)
        {
            // The view model reports send failures itself; nothing more to do here.
        }
        finally
        {
            if (string.IsNullOrEmpty(viewModel.MessageText) || viewModel.MessageText == body)
            {
                viewModel.MessageText = draft;
            }
        }
    }
}
