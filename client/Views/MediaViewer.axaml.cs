using AeroChat.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AeroChat.Views;

public partial class MediaViewer : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);
    private static readonly double[] ZoomLevels = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5, 6, 7, 8];
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _offset = new();
    private readonly List<(Message Message, Attachment File)> _gallery = [];
    private CancellationTokenSource? _lifetime;
    private VideoPlayer? _video;
    private Point? _drag;
    private int _index;
    private long _lastInput;
    private long _started;
    private bool _updating;
    private bool _seeking;
    private bool? _paused;
    private double _volume = 80;
    private static readonly Geometry PauseSymbol = Geometry.Parse("M0 0H5V18H0ZM10 0H15V18H10Z");
    private static readonly Geometry PlaySymbol = Geometry.Parse("M0 0L16 9L0 18Z");

    public MediaViewer()
    {
        InitializeComponent();
        Picture.RenderTransform = new TransformGroup { Children = { _scale, _offset } };
        Stage.Focusable = true;
        Opened += (_, _) =>
        {
            Display();
            Stage.Focus();
        };
        Closed += (_, _) => Release();
        _timer.Tick += Tick;
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerMoved += (_, _) => Reveal();
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y == 0)
            {
                return;
            }

            if (_video != null)
            {
                Volume.Value += 5 * e.Delta.Y;
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                StepZoom(Math.Sign(e.Delta.Y), e.GetPosition(Stage));
            }
            else
            {
                return;
            }

            Reveal();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Stage.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(Stage).Properties.IsLeftButtonPressed)
            {
                return;
            }
            Reveal();
            if (e.ClickCount == 2)
            {
                if (_video != null)
                {
                    ToggleFullscreen();
                }
                else
                {
                    Zoom(_scale.ScaleX == 1 ? 2 : 1, e.GetPosition(Stage));
                }
            }
            else if (_video != null)
            {
                TogglePlayback();
            }
            else if (_scale.ScaleX > 1)
            {
                _drag = e.GetPosition(Stage);
                e.Pointer.Capture(Stage);
            }
        };
        Stage.PointerMoved += (_, e) =>
        {
            if (_drag is { } previous)
            {
                var point = e.GetPosition(Stage);
                Pan(_offset.X + point.X - previous.X, _offset.Y + point.Y - previous.Y);
                _drag = point;
            }
        };
        Stage.PointerReleased += (_, e) =>
        {
            _drag = null;
            e.Pointer.Capture(null);
        };
        Stage.PointerCaptureLost += (_, _) => _drag = null;
        Seek.AddHandler(PointerPressedEvent, (_, _) => _seeking = true, RoutingStrategies.Tunnel);
        Seek.AddHandler(PointerReleasedEvent, (_, _) => _seeking = false, RoutingStrategies.Tunnel);
        Seek.PointerCaptureLost += (_, _) => _seeking = false;
        Seek.ValueChanged += (_, _) =>
        {
            if (!_updating && _video != null)
            {
                _video.Position = Seek.Value;
            }
        };
        Volume.ValueChanged += (_, _) =>
        {
            if (_video != null)
            {
                _video.Volume = Volume.Value;
            }
            Sound.Opacity = Volume.Value == 0 ? 0.4 : 1;
        };
    }

    public void Open(Window owner, IEnumerable<Message> messages, Attachment selected)
    {
        foreach (var message in messages)
        {
            foreach (var file in message.Attachments.Where(f => f.IsMedia && f.LocalPath != null))
            {
                _gallery.Add((message, file));
            }
        }
        _index = _gallery.FindIndex(entry => entry.File == selected);
        if (_index < 0)
        {
            return;
        }
        Show(owner);
    }

    private void Release()
    {
        _timer.Stop();
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        if (_video != null)
        {
            Picture.Source = null;
            _video.Dispose();
            _video = null;
        }
        MediaPreview.Clear(Picture);
    }

    private void Display()
    {
        Release();
        _lifetime = new CancellationTokenSource();
        var (message, file) = _gallery[_index];
        Title = Filename.Text = file.FileName;
        Metadata.Text = $"{message.SenderName}   ·   {message.SentAt.ToLocalTime():dd MMM yyyy, HH:mm}   ·   {file.SizeLabel}";
        Counter.Text = $"{_index + 1} / {_gallery.Count}";
        CaptionPanel.IsVisible = !string.IsNullOrWhiteSpace(message.Body);
        Caption.Text = message.Body;
        Previous.IsVisible = _index > 0;
        Next.IsVisible = _index + 1 < _gallery.Count;
        Playback.IsVisible = file.IsVideo;
        ZoomBar.IsVisible = !file.IsVideo;
        Status.Text = "Loading…";
        _paused = null;
        _started = Environment.TickCount64;
        Reveal();
        Zoom(1);
        if (!file.IsVideo)
        {
            _ = MediaPreview.ShowAsync(Picture, file, true, _lifetime.Token, () => Status.Text = "",
                () => Status.Text = "Unable to display this image.");
            return;
        }
        try
        {
            _video = new VideoPlayer(file.LocalPath!);
            _video.Volume = Volume.Value;
            _timer.Start();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or InvalidOperationException)
        {
            ExternalPlayer();
        }
    }

    private void ExternalPlayer()
    {
        Release();
        var path = _gallery[_index].File.LocalPath!;
        if (MediaPreview.PlayVideo(path))
        {
            Close();
            return;
        }
        Playback.IsVisible = false;
        Status.Text = "Video unavailable. Save the file to open it in another player.";
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_video == null)
        {
            return;
        }
        try
        {
            if (_video.Frame() is { } frame)
            {
                Picture.Source = frame;
                Picture.InvalidateVisual();
                Status.Text = "";
            }
            else if (Picture.Source == null && Environment.TickCount64 - _started > 8000)
            {
                ExternalPlayer();
                return;
            }

            var paused = _video.Paused || _video.Ended;
            if (paused != _paused)
            {
                _paused = paused;
                PlayIcon.Data = paused ? PlaySymbol : PauseSymbol;
            }
            Chrome.IsVisible = paused || Environment.TickCount64 - _lastInput < 2500 || Playback.IsPointerOver;
            _updating = true;
            Seek.Maximum = Math.Max(0.01, _video.Duration);
            if (!_seeking)
            {
                Seek.Value = _video.Position;
            }
            Elapsed.Text = Clock(Seek.Value);
            Total.Text = Clock(Seek.Maximum);
        }
        catch (InvalidOperationException)
        {
            ExternalPlayer();
        }
        finally
        {
            _updating = false;
        }
    }

    private static string Clock(double seconds) =>
        TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");

    private void Reveal()
    {
        Chrome.IsVisible = true;
        _lastInput = Environment.TickCount64;
    }

    private void Move(int step)
    {
        if (_index + step >= 0 && _index + step < _gallery.Count)
        {
            _index += step;
            Display();
        }
    }

    private void TogglePlayback()
    {
        if (_video == null)
        {
            return;
        }
        if (_video.Ended)
        {
            _video.Position = 0;
            _video.Paused = false;
        }
        else
        {
            _video.Paused = !_video.Paused;
        }
        Reveal();
    }

    private void Pan(double x, double y)
    {
        var size = Picture.Source?.Size ?? new Size(1, 1);
        var fit = Math.Min(Stage.Bounds.Width / size.Width, Stage.Bounds.Height / size.Height);
        var maxX = Math.Max(0, (size.Width * fit * _scale.ScaleX - Stage.Bounds.Width) / 2);
        var maxY = Math.Max(0, (size.Height * fit * _scale.ScaleY - Stage.Bounds.Height) / 2);
        _offset.X = Math.Clamp(x, -maxX, maxX);
        _offset.Y = Math.Clamp(y, -maxY, maxY);
    }

    private void StepZoom(int direction, Point? anchor = null)
    {
        var index = Array.IndexOf(ZoomLevels, _scale.ScaleX);
        Zoom(ZoomLevels[Math.Clamp(index + direction, 0, ZoomLevels.Length - 1)], anchor);
    }

    private void Zoom(double next, Point? anchor = null)
    {
        var old = _scale.ScaleX;
        _scale.ScaleX = _scale.ScaleY = next;
        var relative = (anchor ?? Stage.Bounds.Center) - Stage.Bounds.Center;
        Pan((_offset.X - relative.X) * next / old + relative.X,
            (_offset.Y - relative.Y) * next / old + relative.Y);
        ScaleLabel.Content = $"{next * 100:0}%";
        Stage.Cursor = next > 1 ? PanCursor : Cursor.Default;
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        Reveal();
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.F: ToggleFullscreen(); break;
            case Key.M: Mute(this, e); break;
            case Key.Space: TogglePlayback(); break;
            case Key.Left: Move(-1); break;
            case Key.Right: Move(1); break;
            case Key.Add or Key.OemPlus when _video == null: StepZoom(1); break;
            case Key.Subtract or Key.OemMinus when _video == null: StepZoom(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ToggleFullscreen() => WindowState = WindowState == WindowState.FullScreen
        ? WindowState.Normal : WindowState.FullScreen;
    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
    private void Fullscreen(object? sender, RoutedEventArgs e) => ToggleFullscreen();
    private void Back(object? sender, RoutedEventArgs e) => Move(-1);
    private void Forward(object? sender, RoutedEventArgs e) => Move(1);
    private void Play(object? sender, RoutedEventArgs e) => TogglePlayback();
    private void Smaller(object? sender, RoutedEventArgs e) => StepZoom(-1);
    private void Larger(object? sender, RoutedEventArgs e) => StepZoom(1);
    private void Fit(object? sender, RoutedEventArgs e) => Zoom(1);

    private void Mute(object? sender, RoutedEventArgs e)
    {
        if (Volume.Value > 0)
        {
            _volume = Volume.Value;
            Volume.Value = 0;
        }
        else
        {
            Volume.Value = _volume;
        }
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        var file = _gallery[_index].File;
        try
        {
            using var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = Path.GetFileName(file.FileName.Replace('\\', '/'))
            });
            if (target == null)
            {
                return;
            }
            await using var input = File.OpenRead(file.LocalPath!);
            await using var output = await target.OpenWriteAsync();
            if (output.CanSeek)
            {
                output.SetLength(0);
            }
            await input.CopyToAsync(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status.Text = "Could not save this file.";
        }
    }
}
