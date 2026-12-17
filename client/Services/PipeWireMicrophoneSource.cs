using FFmpeg.AutoGen;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;

namespace AeroChat.Services;

/// <summary>Captures the default PulseAudio/PipeWire input using FFmpeg.</summary>
public sealed class PipeWireMicrophoneSource : FFmpegAudioSource
{

    public unsafe PipeWireMicrophoneSource(
    IAudioEncoder encoder,
    string deviceName = "default")
    : base(encoder, 960) // 20 ms at the negotiated Opus sample rate of 48 kHz.
    {
        var input = ffmpeg.av_find_input_format("pulse");
        if (input == null)
            throw new NotSupportedException(
                "This FFmpeg build does not support PulseAudio input.");

        CreateAudioDecoder(deviceName, input, false, true);
    }

    public unsafe PipeWireMicrophoneSource(IAudioEncoder encoder)
        : base(encoder, 960) // 20 ms at the negotiated Opus sample rate of 48 kHz.
    {
        var input = ffmpeg.av_find_input_format("pulse");
        if (input == null)
            throw new NotSupportedException("This FFmpeg build does not support PulseAudio input.");

        CreateAudioDecoder("default", input, false, true);
    }
}
