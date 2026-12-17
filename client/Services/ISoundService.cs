namespace AeroChat.Services;

public interface ISoundService : IDisposable
{
    bool IsEnabled { get; set; }
    double Volume { get; set; }
    void Play(SoundEffect effect);
}
