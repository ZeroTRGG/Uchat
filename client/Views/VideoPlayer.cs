using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AeroChat.Views;

// libmpv handles decoding, audio and synchronization. Its software renderer lets
// Avalonia draw the same overlay controls above video and still images.
internal sealed unsafe class VideoPlayer : IDisposable
{
    private nint _handle;
    private nint _renderer;
    private WriteableBitmap? _bitmap;

    static VideoPlayer()
    {
        NativeLibrary.SetDllImportResolver(typeof(VideoPlayer).Assembly, (name, assembly, search) =>
        {
            if (name == "mpv")
            {
                var library = OperatingSystem.IsWindows() ? "libmpv-2.dll" : "libmpv.so.2";
                if (NativeLibrary.TryLoad(library, assembly, search, out var handle))
                {
                    return handle;
                }
            }
            return 0;
        });
    }

    public VideoPlayer(string path)
    {
        _handle = mpv_create();
        if (_handle == 0)
        {
            throw new InvalidOperationException("Could not create player.");
        }

        try
        {
            Check(mpv_set_option_string(_handle, "vo", "libmpv"));
            Check(mpv_set_option_string(_handle, "keep-open", "yes"));
            Check(mpv_set_option_string(_handle, "audio-display", "no"));
            Check(mpv_set_option_string(_handle, "load-scripts", "no"));
            Check(mpv_set_option_string(_handle, "ytdl", "no"));
            Check(mpv_initialize(_handle));
            fixed (byte* sw = "sw\0"u8)
            {
                Param* options = stackalloc Param[] { new(1, sw), default };
                Check(mpv_render_context_create(out _renderer, _handle, options));
            }

            fixed (byte* command = "loadfile\0"u8)
            fixed (byte* file = System.Text.Encoding.UTF8.GetBytes(path + "\0"))
            {
                byte** args = stackalloc byte*[] { command, file, null };
                Check(mpv_command(_handle, args));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void Check(int code)
    {
        if (code < 0)
        {
            throw new InvalidOperationException($"Video playback failed ({code}).");
        }
    }

    private double Read(string property)
    {
        double value = 0;
        return mpv_get_property(_handle, property, 5, &value) >= 0 && double.IsFinite(value) ? value : 0;
    }

    private bool Flag(string property)
    {
        int value = 0;
        return mpv_get_property(_handle, property, 3, &value) >= 0 && value != 0;
    }

    public double Duration => Read("duration");
    public bool Ended => Flag("eof-reached");
    public bool Paused
    {
        get => Flag("pause");
        set
        {
            int flag = value ? 1 : 0;
            mpv_set_property(_handle, "pause", 3, &flag);
        }
    }

    public double Position
    {
        get => Read("time-pos");
        set => mpv_set_property(_handle, "time-pos", 5, &value);
    }

    public double Volume
    {
        set => mpv_set_property(_handle, "volume", 5, &value);
    }

    public WriteableBitmap? Frame()
    {
        if ((mpv_render_context_update(_renderer) & 1) == 0 && _bitmap != null)
        {
            return null;
        }
        if (_bitmap == null)
        {
            var width = Read("dwidth");
            var height = Read("dheight");
            if (width <= 0 || height <= 0)
            {
                return null;
            }
            var scale = Math.Min(1, 1920 / Math.Max(width, height));
            var size = new PixelSize(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
            _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using var frame = _bitmap.Lock();
        int* sizePair = stackalloc int[] { frame.Size.Width, frame.Size.Height };
        nuint stride = (nuint)frame.RowBytes;
        int block = 0;
        fixed (byte* format = "bgr0\0"u8)
        {
            // MPV_RENDER_PARAM_SW_SIZE, SW_FORMAT, SW_STRIDE, SW_POINTER, BLOCK_FOR_TARGET_TIME.
            Param* output = stackalloc Param[] { new(17, sizePair), new(18, format), new(19, &stride),
                new(20, (void*)frame.Address), new(12, &block), default };
            Check(mpv_render_context_render(_renderer, output));
        }
        // bgr0 leaves the high byte undefined. Skia blends that byte as alpha.
        for (int y = 0; y < frame.Size.Height; y++)
        {
            var row = (uint*)((byte*)frame.Address + y * frame.RowBytes);
            for (int x = 0; x < frame.Size.Width; x++)
            {
                row[x] |= 0xFF000000;
            }
        }
        return _bitmap;
    }

    public void Dispose()
    {
        if (_renderer != 0)
        {
            mpv_render_context_free(_renderer);
            _renderer = 0;
        }
        if (_handle != 0)
        {
            mpv_terminate_destroy(_handle);
            _handle = 0;
        }
        _bitmap?.Dispose();
        _bitmap = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Param(int type, void* data)
    {
        public readonly int Type = type;
        public readonly void* Data = data;
    }

    [DllImport("mpv")] private static extern nint mpv_create();
    [DllImport("mpv")] private static extern int mpv_initialize(nint handle);
    [DllImport("mpv")] private static extern void mpv_terminate_destroy(nint handle);
    [DllImport("mpv")] private static extern int mpv_set_option_string(nint handle, string key, string value);
    [DllImport("mpv")] private static extern int mpv_command(nint handle, byte** args);
    [DllImport("mpv")] private static extern int mpv_get_property(nint handle, string key, int format, void* value);
    [DllImport("mpv")] private static extern int mpv_set_property(nint handle, string key, int format, void* value);
    [DllImport("mpv")] private static extern int mpv_render_context_create(out nint context, nint handle, Param* options);
    [DllImport("mpv")] private static extern ulong mpv_render_context_update(nint context);
    [DllImport("mpv")] private static extern int mpv_render_context_render(nint context, Param* output);
    [DllImport("mpv")] private static extern void mpv_render_context_free(nint context);
}
