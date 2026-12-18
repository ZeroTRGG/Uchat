using AeroChat.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace AeroChat.Services;

public sealed partial class ChatConnection
{
    private int _attachmentUser;
    private readonly SemaphoreSlim _downloads = new(3);

    

    public async Task<string> DownloadAsync(int user, Attachment file)
    {
        await _downloads.WaitAsync();
        try
        {
            if (_attachmentUser != user)
            {
                throw new OperationCanceledException();
            }

            var path = LocalAttachmentStore.GetPath(user, file.FileHash, sent: false);
            if (File.Exists(path))
            {
                return path;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                var progress = new Progress<double>(value => file.Progress = value);
                await ReceiveAsync(temp, file, progress).ConfigureAwait(false);
                var hash = await LocalAttachmentStore.ComputeHashAsync(temp);
                if (!hash.Equals(file.FileHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException();
                }

                File.Move(temp, path, overwrite: true);
                return path;
            }
            finally
            {
                File.Delete(temp);
            }
        }
        finally
        {
            _downloads.Release();
        }
    }

    public async Task UploadAsync(int chatId, Attachment attachment)
    {
        if (string.IsNullOrWhiteSpace(attachment.LocalPath))
        {
            throw new FileNotFoundException("Attachment not found.");
        }

        await using var stream = File.OpenRead(attachment.LocalPath);

        using var content = new StreamContent(stream);

        using var response = await _http.PutAsync(
            $"chats/{chatId}/attachments/{attachment.FileHash}",
            content
        );

        response.EnsureSuccessStatusCode();
    }

    private async Task ReceiveAsync(string temp,Attachment file,IProgress<double> progress)
    {
        using var response = await _http.GetAsync(
            $"attachments/{file.Id}",
            HttpCompletionOption.ResponseHeadersRead
        );

        response.EnsureSuccessStatusCode();

        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(temp);

        var buffer = new byte[81920];
        var percent = 0;
        int bytesRead;

        while ((bytesRead = await input.ReadAsync(buffer)) > 0)
        {
            if (bytesRead > file.FileSize - output.Position)
            {
                throw new InvalidDataException("Invalid file size");
            }

            await output.WriteAsync(buffer.AsMemory(0, bytesRead));

            var next = (int)(100d * output.Position / file.FileSize);

            if (next != percent)
            {
                percent = next;
                progress.Report(percent);
            }
        }

        if (output.Position != file.FileSize)
        {
            throw new InvalidDataException("Incomplete file");
        }
    }

}
