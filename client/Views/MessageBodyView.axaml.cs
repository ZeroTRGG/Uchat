using AeroChat.Models;
using AeroChat.Services;
using AnimatedImage.Avalonia;
using Avalonia;
using Avalonia.Controls;

namespace AeroChat.Views;

/// <summary>Shows a message body: text as before, a sticker as an image, a GIF as an animation.</summary>
public partial class MessageBodyView : UserControl
{
    public static readonly StyledProperty<string?> BodyProperty =
        AvaloniaProperty.Register<MessageBodyView, string?>(nameof(Body));

    /// <summary>Plain text without the bubbleText style, for the classic theme.</summary>
    public static readonly StyledProperty<bool> PlainTextProperty =
        AvaloniaProperty.Register<MessageBodyView, bool>(nameof(PlainText));

    private CancellationTokenSource? _gifLoad;

    public MessageBodyView()
    {
        InitializeComponent();
        Update();
    }

    public string? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public bool PlainText
    {
        get => GetValue(PlainTextProperty);
        set => SetValue(PlainTextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BodyProperty || change.Property == PlainTextProperty)
        {
            Update();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _gifLoad?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_gifLoad?.IsCancellationRequested == true)
        {
            Update();
        }
    }

    private void Update()
    {
        BodyText.Classes.Set("bubbleText", !PlainText);

        _gifLoad?.Cancel();
        _gifLoad = null;
        GifView.IsVisible = false;
        ImageBehavior.SetAnimatedSource(GifView, null!);

        var rich = RichBody.Parse(Body);
        var sticker = rich.Kind == RichBodyKind.Sticker ? StickerCatalog.Load(rich.Value) : null;

        StickerImage.Source = sticker;
        StickerImage.IsVisible = sticker is not null;
        BodyText.IsVisible = sticker is null;
        BodyText.Text = rich.Kind switch
        {
            RichBodyKind.Sticker => "[sticker]",
            RichBodyKind.Gif => "GIF…",
            _ => rich.Value
        };

        if (rich.Kind == RichBodyKind.Gif)
        {
            _gifLoad = new CancellationTokenSource();
            _ = LoadGifAsync(rich.Value, _gifLoad.Token);
        }
    }

    private async Task LoadGifAsync(string url, CancellationToken cancellationToken)
    {
        var bytes = await GifClient.DownloadAsync(url, cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (bytes is null)
        {
            BodyText.Text = "[GIF]";
            return;
        }

        try
        {
            ImageBehavior.SetRepeatBehavior(GifView, RepeatBehavior.Forever);
            ImageBehavior.SetAnimatedSource(GifView, new AnimatedImageSourceStream(new MemoryStream(bytes, writable: false)));
            GifView.IsVisible = true;
            BodyText.IsVisible = false;
        }
        catch (Exception)
        {
            BodyText.Text = "[GIF]";
        }
    }
}
