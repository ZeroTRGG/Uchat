namespace AeroChat.Services;

public interface ISoundService : IDisposable
{
    bool IsEnabled { get; set; }
    double Volume { get; set; }
    void Play(SoundEffect effect);
    void StartLoop(SoundEffect effect);
    void StopLoop(SoundEffect effect);
    void StopAllLoops();
}
