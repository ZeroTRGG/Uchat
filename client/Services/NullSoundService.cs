namespace AeroChat.Services;

/// <summary>
/// No-op sound service used as a safe fallback or in unit tests.
/// </summary>
public sealed class NullSoundService : ISoundService
{
    public static NullSoundService Instance { get; } = new();

    public bool IsEnabled { get; set; }
    public double Volume { get; set; }

    public void Play(SoundEffect effect)
    {
    }

    public void Dispose()
    {
    }
}
