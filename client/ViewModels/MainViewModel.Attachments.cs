using AeroChat.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AeroChat.Services;
using Avalonia.Platform.Storage;

namespace AeroChat.ViewModels;

public partial class MainViewModel
{
    private static string MimeTypeFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".flac" => "audio/flac",
        ".ogg" => "audio/ogg",
        ".m4a" => "audio/mp4",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };

    private int _preparing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    private bool _isPreparingAttachments;

    private bool CanSendMessage() => !IsPreparingAttachments;

    public async Task AttachAsync(IEnumerable<IStorageItem> items)
    {
        _preparing++;
        IsPreparingAttachments = true;
        try
        {
            await PrepareFilesAsync(items);
        }
        finally
        {
            IsPreparingAttachments = --_preparing > 0;
        }
    }

    private async Task PrepareFilesAsync(IEnumerable<IStorageItem> items)
    {
        var chat = SelectedChat;
        var user = _currentUserId;
        foreach (var item in items.OfType<IStorageFile>())
        {
            if (chat is null || chat != SelectedChat || user != _currentUserId)
            {
                return;
            }
            if (PendingAttachments.Count >= 20)
            {
                ShowToast("Choose up to 20 attachments.");
                return;
            }

            try
            {
                if (item.TryGetLocalPath() is not { } path || new FileInfo(path).Length == 0)
                {
                    ShowToast("Choose a non-empty local file.");
                    continue;
                }

                var (hash, cached) = await LocalAttachmentStore.StageAsync(user, path);
                if (chat == SelectedChat && user == _currentUserId && PendingAttachments.Count < 20)
                {
                    PendingAttachments.Add(new Attachment
                    {
                        FileName = item.Name,
                        FileSize = new FileInfo(cached).Length,
                        MimeType = MimeTypeFor(item.Name),
                        FileHash = hash,
                        LocalPath = cached,
                        IsDownloaded = true
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ShowToast("Could not prepare " + item.Name);
            }
        }
    }

    private void ApplyAttachments(Message message, MessageDto dto, bool loadMedia)
    {
        foreach (var data in dto.Attachments ?? [])
        {
            if (message.Attachments.Any(f => f.Id == data.Id))
            {
                continue;
            }

            var file = new Attachment
            {
                Id = data.Id,
                MessageId = dto.Id,
                FileName = data.file_name,
                FileSize = data.file_size,
                FileHash = data.file_hash,
                MimeType = data.mime_type
            };
            var path = LocalAttachmentStore.GetPath(_currentUserId, file.FileHash, message.IsOutgoing);
            if (File.Exists(path))
            {
                file.LocalPath = path;
                file.IsDownloaded = true;
            }

            message.Attachments.Add(file);
            if (loadMedia && file.IsMedia && !file.IsDownloaded)
            {
                _ = FetchAsync(file, automatic: true);
            }
        }
    }

    private void LoadMedia(Chat chat)
    {
        foreach (var file in chat.Messages.SelectMany(m => m.Attachments).Where(f => f.IsMedia))
        {
            _ = FetchAsync(file, automatic: true);
        }
    }

    public async Task FetchAsync(Attachment file, bool automatic = false)
    {
        if (file.IsDownloading || file.IsDownloaded)
        {
            return;
        }

        file.IsDownloading = true;
        file.Progress = 0;
        try
        {
            file.LocalPath = await _chatConnection.DownloadAsync(_currentUserId, file);
            file.IsDownloaded = true;
        }
        catch (Exception ex) when (IsChatFailure(ex) || ex is UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            if (!automatic)
            {
                ShowToast("Download failed. Try again when the sender is online.");
            }
        }
        finally
        {
            file.IsDownloading = false;
        }
    }
}
