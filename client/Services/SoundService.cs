using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Platform;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Providers;
using SoundFlow.Structs;

namespace AeroChat.Services;

/// <summary>
/// Cross-platform sound notification service powered by SoundFlow (miniaudio).
/// </summary>
public sealed class SoundService : ISoundService
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan MaxPlaybackLifetime = TimeSpan.FromSeconds(15);

    private static readonly IReadOnlyDictionary<SoundEffect, Uri> EffectAssets =
        new Dictionary<SoundEffect, Uri>
        {
            [SoundEffect.MessageReceived] = new Uri("avares://AeroChat/Assets/Sound/messege_recieived.wav")
        };

    private readonly object _sync = new();
    private readonly ConcurrentDictionary<SoundEffect, byte[]> _assetCache = new();
    private readonly Dictionary<SoundEffect, DateTime> _lastPlayedUtc = new();
    private readonly HashSet<ActivePlayback> _activePlaybacks = new();

    private MiniAudioEngine? _engine;
    private AudioPlaybackDevice? _playbackDevice;
    private bool _isAudioUnavailable;
    private bool _disposed;
    private double _volume = 80;

    public bool IsEnabled { get; set; } = true;

    public double Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 100);
    }

    public void Play(SoundEffect effect)
    {
        if (_disposed || !IsEnabled || _volume <= 0)
        {
            return;
        }

        if (!EffectAssets.TryGetValue(effect, out var assetUri))
        {
            return;
        }

        var now = DateTime.UtcNow;
        lock (_sync)
        {
            if (_disposed || _isAudioUnavailable)
            {
                return;
            }

            if (_lastPlayedUtc.TryGetValue(effect, out var previous) && now - previous < Cooldown)
            {
                return;
            }

            _lastPlayedUtc[effect] = now;
        }

        var audioBytes = GetOrLoadAssetBytes(effect, assetUri);
        if (audioBytes is null || audioBytes.Length == 0)
        {
            return;
        }

        var gain = ComputeGain(_volume);

        Task.Run(() => PlayInternal(audioBytes, gain));
    }

    private void PlayInternal(byte[] audioBytes, float gain)
    {
        MemoryStream? stream = null;
        StreamDataProvider? provider = null;
        SoundPlayer? player = null;
        ActivePlayback? playback = null;
        var registered = false;

        try
        {
            AudioPlaybackDevice? device;
            MiniAudioEngine? engine;

            lock (_sync)
            {
                if (_disposed || _isAudioUnavailable)
                {
                    return;
                }

                if (!EnsureDeviceInitializedLocked())
                {
                    return;
                }

                engine = _engine!;
                device = _playbackDevice!;
            }

            stream = new MemoryStream(audioBytes, writable: false);
            provider = new StreamDataProvider(engine, device.Format, stream);
            player = new SoundPlayer(engine, device.Format, provider)
            {
                Volume = gain
            };

            playback = new ActivePlayback(player, provider, stream);
            var activePlayback = playback;

            activePlayback.AttachEndedHandler((_, _) => Task.Run(() => CleanupPlayback(activePlayback)));

            lock (_sync)
            {
                if (_disposed || _playbackDevice != device)
                {
                    playback.Dispose();
                    playback = null;
                    return;
                }

                _activePlaybacks.Add(playback);
                registered = true;
                device.MasterMixer.AddComponent(player);
            }

            player.Play();

            _ = Task.Delay(MaxPlaybackLifetime, activePlayback.CleanupToken).ContinueWith(
                _ => CleanupPlayback(activePlayback),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"SoundService playback failed: {ex.Message}");
            if (registered && playback is not null)
            {
                CleanupPlayback(playback);
            }
            else if (playback is not null)
            {
                playback.Dispose();
            }
            else
            {
                player?.Dispose();
                provider?.Dispose();
                stream?.Dispose();
            }
        }
    }

    private bool EnsureDeviceInitializedLocked()
    {
        if (_playbackDevice is not null && _engine is not null)
        {
            return true;
        }

        try
        {
            _engine = new MiniAudioEngine();

            var devices = _engine.PlaybackDevices;
            if (devices is null || devices.Length == 0)
            {
                Trace.TraceWarning("SoundService: No audio playback devices found.");
                _isAudioUnavailable = true;
                DisposeEngineLocked();
                return false;
            }

            var defaultDevice = devices.FirstOrDefault(d => d.IsDefault);
            if (string.IsNullOrEmpty(defaultDevice.Name))
            {
                defaultDevice = devices[0];
            }

            _playbackDevice = _engine.InitializePlaybackDevice(defaultDevice, AudioFormat.Dvd);
            _playbackDevice.Start();
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"SoundService initialization failed (audio disabled): {ex.Message}");
            _isAudioUnavailable = true;
            DisposeEngineLocked();
            return false;
        }
    }

    private void CleanupPlayback(ActivePlayback playback)
    {
        lock (_sync)
        {
            if (!_activePlaybacks.Remove(playback))
            {
                return;
            }

            try
            {
                _playbackDevice?.MasterMixer.RemoveComponent(playback.Player);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"SoundService cleanup warning: {ex.Message}");
            }
        }

        playback.Dispose();
    }

    private byte[]? GetOrLoadAssetBytes(SoundEffect effect, Uri uri)
    {
        if (_assetCache.TryGetValue(effect, out var cached))
        {
            return cached;
        }

        try
        {
            using var assetStream = AssetLoader.Open(uri);
            using var memory = new MemoryStream();
            assetStream.CopyTo(memory);
            var bytes = memory.ToArray();
            _assetCache[effect] = bytes;
            return bytes;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"SoundService failed to load asset '{uri}': {ex.Message}");
            return null;
        }
    }

    private static float ComputeGain(double volumePercent)
    {
        var normalized = (float)Math.Clamp(volumePercent / 100.0, 0.0, 1.0);
        return normalized * normalized;
    }

    private void DisposeEngineLocked()
    {
        try
        {
            _playbackDevice?.Stop();
            _playbackDevice?.Dispose();
        }
        catch
        {
            // Ignore disposal errors during fallback/shutdown.
        }
        finally
        {
            _playbackDevice = null;
        }

        try
        {
            _engine?.Dispose();
        }
        catch
        {
            // Ignore disposal errors during fallback/shutdown.
        }
        finally
        {
            _engine = null;
        }
    }

    public void Dispose()
    {
        List<ActivePlayback> toDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = [.. _activePlaybacks];
            _activePlaybacks.Clear();

            foreach (var playback in toDispose)
            {
                try
                {
                    _playbackDevice?.MasterMixer.RemoveComponent(playback.Player);
                }
                catch
                {
                    // Ignore cleanup errors on shutdown.
                }
            }

            DisposeEngineLocked();
        }

        foreach (var playback in toDispose)
        {
            playback.Dispose();
        }
    }

    private sealed class ActivePlayback(SoundPlayer player, StreamDataProvider provider, MemoryStream stream) : IDisposable
    {
        private readonly CancellationTokenSource _cleanupCts = new();
        private EventHandler<EventArgs>? _endedHandler;
        private int _disposed;

        public SoundPlayer Player { get; } = player;
        public CancellationToken CleanupToken => _cleanupCts.Token;

        public void AttachEndedHandler(EventHandler<EventArgs> handler)
        {
            _endedHandler = handler;
            Player.PlaybackEnded += handler;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_endedHandler is not null)
            {
                Player.PlaybackEnded -= _endedHandler;
                _endedHandler = null;
            }

            try
            {
                _cleanupCts.Cancel();
            }
            catch
            {
                // Ignore cancellation errors during cleanup.
            }

            _cleanupCts.Dispose();

            try
            {
                Player.Stop();
            }
            catch
            {
                // Ignore stop errors during cleanup.
            }

            Player.Dispose();
            provider.Dispose();
            stream.Dispose();
        }
    }
}
