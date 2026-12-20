using CommunityToolkit.Mvvm.ComponentModel;
using AeroChat.Crypto;

namespace AeroChat.Models;

public partial class Attachment : ObservableObject
{
    public int Id { get; set; }

    public int MessageId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public long FileSize { get; set; }

    public string MimeType { get; set; } = string.Empty;

    public string FileHash { get; set; } = string.Empty;
    internal EncryptedAttachmentInfo? Encryption { get; set; }


    [ObservableProperty]
    private string? _localPath;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _isDownloaded;

    public string SizeLabel => FileSize >= 1048576 ? $"{FileSize / 1048576d:0.#} MB" : $"{Math.Max(1, FileSize / 1024d):0.#} KB";
    public bool IsMedia => IsImage || IsGif || IsVideo;

    public bool IsImage => MimeType.StartsWith("image/") && !IsGif;

    public bool IsGif => MimeType == "image/gif";

    public bool IsAudio => MimeType.StartsWith("audio/");

    public bool IsVideo => MimeType.StartsWith("video/");

    public bool IsDocument => !IsImage && !IsGif && !IsAudio && !IsVideo;
}