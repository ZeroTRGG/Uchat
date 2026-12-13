namespace AeroChat.Services;

/// <summary>
/// Cross-platform audio notification service.
/// </summary>
public interface ISoundService : IDisposable
{
    /// <summary>Gets or sets whether notification sounds are enabled.</summary>
    bool IsEnabled { get; set; }

    /// <summary>Gets or sets playback volume in the range [0, 100].</summary>
    double Volume { get; set; }

    /// <summary>Plays the specified sound effect without blocking the caller.</summary>
    void Play(SoundEffect effect);
}
