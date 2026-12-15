using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Windows;

namespace AeroChat.Services;

internal static class CallAudio
{
    public static (IAudioSource, IAudioSink) CreateWindows(AudioEncoder encoder)
    {
        var audio = new WindowsAudioEndPoint(
            audioEncoder: encoder
        );

        var opusMono = audio.GetAudioSourceFormats()
            .First(f => f.Codec == AudioCodecsEnum.OPUS);

        opusMono.ChannelCount = 1;


        audio.SetAudioSourceFormat(opusMono);
        audio.SetAudioSinkFormat(opusMono);
        return (audio, audio);
    }

    public static (IAudioSource, IAudioSink) CreateSdl(AudioEncoder encoder) =>
        throw new PlatformNotSupportedException("This build requires Windows.");
}
