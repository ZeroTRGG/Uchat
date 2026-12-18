using System.Diagnostics;
using AeroChat.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace AeroChat.Views;

internal static class MediaPreview
{
    public static void Clear(Image image)
    {
        var bitmap = image.Source as Bitmap;
        image.Source = null;
        bitmap?.Dispose();
    }

    public static async Task ShowAsync(Image image, Attachment file, bool full, CancellationToken token, Action ready, Action? failed = null)
    {
        try
        {
            var path = file.LocalPath!;
            if (file.IsGif)
            {
                await AnimateAsync(image, path, token, ready);
                return;
            }

            var bitmap = file.IsVideo
                ? await PosterAsync(path, token)
                : await Task.Run(() =>
                {
                    using var input = File.OpenRead(path);
                    using var codec = SKCodec.Create(path) ?? throw new InvalidDataException();
                    var info = codec.Info;
                    if ((long)info.Width * info.Height > 60000000)
                    {
                        throw new InvalidDataException();
                    }
                    if (full)
                    {
                        return new Bitmap(input);
                    }
                    return info.Width >= info.Height
                        ? Bitmap.DecodeToWidth(input, Math.Min(info.Width, 720))
                        : Bitmap.DecodeToHeight(input, Math.Min(info.Height, 600));
                }, token);
            if (token.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }
            image.Source = bitmap;
            ready();
        }
        catch (Exception ex)
        {
            // Keep the file card usable when a codec or thumbnail is unavailable.
            Debug.WriteLine(ex.Message);
            if (!token.IsCancellationRequested)
            {
                failed?.Invoke();
            }
        }
    }

    private static async Task AnimateAsync(Image image, string path, CancellationToken token, Action ready)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException();
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if ((long)info.Width * info.Height > 16000000)
        {
            throw new InvalidDataException();
        }
        using var frame = new SKBitmap(info);
        var timings = codec.FrameInfo;
        var index = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            var result = codec.GetPixels(info, frame.GetPixels(), new SKCodecOptions(index));
            if (result != SKCodecResult.Success)
            {
                throw new InvalidDataException();
            }
            var next = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, frame.GetPixels(),
                new PixelSize(info.Width, info.Height), new Vector(96, 96), frame.RowBytes);
            var previous = image.Source as Bitmap;
            image.Source = next;
            previous?.Dispose();
            if (timings.Length <= 1)
            {
                ready();
                return;
            }
            if (previous == null)
            {
                ready();
            }
            await Task.Delay(Math.Max(30, timings[index].Duration), token);
            index = (index + 1) % timings.Length;
        } while (!token.IsCancellationRequested);
    }

    private static readonly SemaphoreSlim Posters = new(2);

    private static async Task<Bitmap> PosterAsync(string path, CancellationToken token)
    {
        await Posters.WaitAsync(token);
        try
        {
            var start = new ProcessStartInfo("ffmpeg")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file",
                    "-format_whitelist", "mov,matroska,webm,avi", "-i", path, "-frames:v", "1", "-vf", "scale=720:480:force_original_aspect_ratio=decrease",
                    "-f", "image2pipe", "-vcodec", "png", "-" }
            };
            using var process = Process.Start(start)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var registration = timeout.Token.Register(() =>
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            });
            using var png = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(png, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            png.Position = 0;
            return new Bitmap(png);
        }
        finally
        {
            Posters.Release();
        }
    }

    public static bool PlayVideo(string path)
    {
        foreach (var player in new[] { "mpv", "ffplay" })
        {
            try
            {
                var start = new ProcessStartInfo(player) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in player == "mpv"
                    ? new[] { "--fullscreen", "--no-config", "--", path }
                    : new[] { "-fs", "-autoexit", "-loglevel", "error", path })
                {
                    start.ArgumentList.Add(arg);
                }
                Process.Start(start)?.Dispose();
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Try the next installed player.
            }
        }
        return false;
    }
}
