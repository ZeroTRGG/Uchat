namespace AeroChat.Services;

public sealed class NullSoundService : ISoundService
{
    public static NullSoundService Instance { get; } = new();

    public bool IsEnabled { get; set; }
    public double Volume { get; set; }

    public void Play(SoundEffect effect)
    {
    }

    public void StartLoop(SoundEffect effect)
    {
    }

    public void StopLoop(SoundEffect effect)
    {
    }

    public void StopAllLoops()
    {
    }

    public void Dispose()
    {
    }
}
