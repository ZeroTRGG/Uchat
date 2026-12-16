using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;
using SIPSorceryMedia.SDL2;

namespace AeroChat.Services;

internal static class CallAudio
{
    public static (IAudioSource, IAudioSink) CreateWindows(AudioEncoder encoder) =>
        throw new PlatformNotSupportedException("Use the Windows build of AeroChat.");

    public static (IAudioSource, IAudioSink) CreateSdl(AudioEncoder encoder)
    {
        FFmpegInit.Initialise(libPath: FFmpeg.AutoGen.ffmpeg.RootPath);
        SDL2Helper.InitSDL();
        IAudioSource microphone = OperatingSystem.IsLinux()
            ? new PipeWireMicrophoneSource(encoder)
            : new FFmpegMicrophoneSource("default", encoder, 960);
        return (microphone, new SDL2AudioEndPoint(null!, encoder));
    }
}
