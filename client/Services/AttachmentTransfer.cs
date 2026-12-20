using AeroChat.Crypto;
using AeroChat.Models;
using System.Security.Cryptography;

namespace AeroChat.Services;

public sealed partial class ChatConnection
{
    private const int DownloadBufferSize = 81920;

    private int _attachmentUser;

    private readonly SemaphoreSlim _downloads = new(3);

    private async Task<MlsAttachment> UploadEncryptedAsync(int chatId, Attachment attachment, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(attachment.LocalPath))
        {
            throw new FileNotFoundException("Attachment not found.");
        }

        var tempPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.encrypted");

        EncryptedAttachmentInfo? encryption = null;

        var completed = false;

        try
        {
            encryption = await AttachmentCryptoService.EncryptAsync(attachment.LocalPath, tempPath, cancellationToken);

            await using var stream = File.OpenRead(tempPath);

            using var content = new StreamContent(stream);

            using var response = await _http.PutAsync($"chats/{chatId}/attachments/{encryption.EncryptedHash}", content, cancellationToken);

            response.EnsureSuccessStatusCode();

            var result = new MlsAttachment(attachment.FileName, attachment.MimeType, encryption);

            completed = true;

            return result;
        }
        finally
        {
            if (!completed && encryption is not null)
            {
                CryptographicOperations.ZeroMemory(encryption.Key);
            }

            File.Delete(tempPath);
        }
    }

    public async Task<string> DownloadAsync(int user, Attachment file, CancellationToken cancellationToken = default)
    {
        await _downloads.WaitAsync(cancellationToken);

        try
        {
            if (_attachmentUser != user)
            {
                throw new OperationCanceledException();
            }

            var encryption = file.Encryption ?? throw new InvalidDataException("Missing attachment encryption metadata.");

            var path = LocalAttachmentStore.GetPath(user, encryption.EncryptedHash, sent: false);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = $"{path}.{Guid.NewGuid():N}.encrypted";

            try
            {
                var progress = new Progress<double>(value => file.Progress = value);

                await ReceiveAsync(tempPath, file.Id, encryption.EncryptedSize, progress, cancellationToken);

                if (_attachmentUser != user)
                {
                    throw new OperationCanceledException();
                }

                await AttachmentCryptoService.DecryptAsync(tempPath, path, encryption, cancellationToken);

                if (_attachmentUser != user)
                {
                    throw new OperationCanceledException();
                }

                return path;
            }
            finally
            {
                File.Delete(tempPath);
            }
        }
        finally
        {
            _downloads.Release();
        }
    }

    private async Task ReceiveAsync(
        string destinationPath,
        int attachmentId,
        long expectedSize,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"attachments/{attachmentId}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long length && length != expectedSize)
        {
            throw new InvalidDataException("Invalid attachment size.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);

        await using var output = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: DownloadBufferSize,
            useAsync: true
        );

        var buffer = new byte[DownloadBufferSize];

        var percent = 0;

        while (true)
        {
            var bytesRead = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            if (bytesRead > expectedSize - output.Position)
            {
                throw new InvalidDataException("Invalid attachment size.");
            }

            await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);

            var next = (int)(100d * output.Position / expectedSize);

            if (next != percent)
            {
                percent = next;
                progress.Report(percent);
            }
        }

        if (output.Position != expectedSize)
        {
            throw new InvalidDataException("Incomplete attachment.");
        }
    }
}