using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Windows;

namespace AeroChat.Services;

internal static class CallAudio
{
    public static (IAudioSource, IAudioSink) CreateWindows(AudioEncoder encoder)
    {
        var audio = new WindowsAudioEndPoint(encoder);
        return (audio, audio);
    }

    public static (IAudioSource, IAudioSink) CreateSdl(AudioEncoder encoder) =>
        throw new PlatformNotSupportedException("This build requires Windows.");
}
