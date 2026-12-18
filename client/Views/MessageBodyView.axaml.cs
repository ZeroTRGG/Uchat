using AeroChat.Models;
using AeroChat.Services;
using Avalonia;
using Avalonia.Controls;

namespace AeroChat.Views;

/// <summary>Shows a message body: text as before, a sticker as an image.</summary>
public partial class MessageBodyView : UserControl
{
    public static readonly StyledProperty<string?> BodyProperty =
        AvaloniaProperty.Register<MessageBodyView, string?>(nameof(Body));

    /// <summary>Plain text without the bubbleText style, for the classic theme.</summary>
    public static readonly StyledProperty<bool> PlainTextProperty =
        AvaloniaProperty.Register<MessageBodyView, bool>(nameof(PlainText));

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

    private void Update()
    {
        BodyText.Classes.Set("bubbleText", !PlainText);

        var rich = RichBody.Parse(Body);
        var sticker = rich.Kind == RichBodyKind.Sticker ? StickerCatalog.Load(rich.Value) : null;

        StickerImage.Source = sticker;
        StickerImage.IsVisible = sticker is not null;
        BodyText.IsVisible = sticker is null;
        BodyText.Text = rich.Kind switch
        {
            RichBodyKind.Sticker => "[sticker]",
            RichBodyKind.Gif => "[GIF]",
            _ => rich.Value
        };
    }
}
