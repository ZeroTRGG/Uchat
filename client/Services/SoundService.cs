using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Platform;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Providers;
using SoundFlow.Structs;

namespace AeroChat.Services;

public sealed class SoundService : ISoundService
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan MaxPlaybackLifetime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LoopPause = TimeSpan.FromMilliseconds(500);

    private static readonly IReadOnlyDictionary<SoundEffect, Uri> EffectAssets =
        new Dictionary<SoundEffect, Uri>
        {
            [SoundEffect.MessageReceived] = new Uri("avares://AeroChat/Assets/Sound/messege_recieived.wav"),
            [SoundEffect.IncomingCall] = new Uri("avares://AeroChat/Assets/Sound/ringtone.wav")
        };

    private readonly object _sync = new();
    private readonly ConcurrentDictionary<SoundEffect, byte[]> _assetCache = new();
    private readonly Dictionary<SoundEffect, DateTime> _lastPlayedUtc = new();
    private readonly HashSet<ActivePlayback> _activePlaybacks = new();
    private readonly Dictionary<SoundEffect, ActiveLoop> _activeLoops = new();

    private MiniAudioEngine? _engine;
    private AudioPlaybackDevice? _playbackDevice;
    private bool _isAudioUnavailable;
    private bool _disposed;
    private bool _isEnabled = true;
    private double _volume = 80;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            _isEnabled = value;
            if (!value)
            {
                StopAllLoops();
            }
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            var gain = ComputeGain(_volume);
            lock (_sync)
            {
                foreach (var loop in _activeLoops.Values)
                {
                    if (loop.CurrentPlayback is { } playback)
                    {
                        playback.Player.Volume = gain;
                    }
                }
            }
        }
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

    public void StartLoop(SoundEffect effect)
    {
        if (_disposed || !IsEnabled || _volume <= 0)
        {
            return;
        }

        if (!EffectAssets.TryGetValue(effect, out var assetUri))
        {
            return;
        }

        var audioBytes = GetOrLoadAssetBytes(effect, assetUri);
        if (audioBytes is null || audioBytes.Length == 0)
        {
            return;
        }

        ActiveLoop loop;
        lock (_sync)
        {
            if (_disposed || _isAudioUnavailable || _activeLoops.ContainsKey(effect))
            {
                return;
            }

            loop = new ActiveLoop();
            _activeLoops[effect] = loop;
        }

        Task.Run(() => RunLoopAsync(effect, loop, audioBytes));
    }

    public void StopLoop(SoundEffect effect)
    {
        ActiveLoop? loop;
        ActivePlayback? playback = null;

        lock (_sync)
        {
            if (!_activeLoops.Remove(effect, out loop))
            {
                return;
            }

            playback = DetachLoopPlaybackLocked(loop);
        }

        loop.Cancel();
        playback?.Dispose();
    }

    public void StopAllLoops()
    {
        List<(ActiveLoop Loop, ActivePlayback? Playback)> toStop;

        lock (_sync)
        {
            if (_activeLoops.Count == 0)
            {
                return;
            }

            toStop = new List<(ActiveLoop, ActivePlayback?)>(_activeLoops.Count);
            foreach (var loop in _activeLoops.Values)
            {
                toStop.Add((loop, DetachLoopPlaybackLocked(loop)));
            }

            _activeLoops.Clear();
        }

        foreach (var (loop, playback) in toStop)
        {
            loop.Cancel();
            playback?.Dispose();
        }
    }

    private async Task RunLoopAsync(SoundEffect effect, ActiveLoop loop, byte[] audioBytes)
    {
        var token = loop.Token;

        try
        {
            while (!token.IsCancellationRequested)
            {
                MemoryStream? stream = null;
                StreamDataProvider? provider = null;
                SoundPlayer? player = null;
                ActivePlayback? playback = null;

                try
                {
                    AudioPlaybackDevice? device;
                    MiniAudioEngine? engine;
                    float gain;

                    lock (_sync)
                    {
                        if (_disposed || _isAudioUnavailable || token.IsCancellationRequested)
                        {
                            return;
                        }

                        if (!EnsureDeviceInitializedLocked())
                        {
                            return;
                        }

                        engine = _engine!;
                        device = _playbackDevice!;
                        gain = ComputeGain(_volume);
                    }

                    stream = new MemoryStream(audioBytes, writable: false);
                    provider = new StreamDataProvider(engine, device.Format, stream);
                    player = new SoundPlayer(engine, device.Format, provider)
                    {
                        Volume = gain
                    };

                    playback = new ActivePlayback(player, provider, stream);
                    player = null;
                    provider = null;
                    stream = null;

                    var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    playback.AttachEndedHandler((_, _) => endedTcs.TrySetResult());

                    var attached = false;
                    lock (_sync)
                    {
                        if (!_disposed && !token.IsCancellationRequested && _playbackDevice == device
                            && _activeLoops.TryGetValue(effect, out var current) && ReferenceEquals(current, loop))
                        {
                            loop.CurrentPlayback = playback;
                            device.MasterMixer.AddComponent(playback.Player);
                            attached = true;
                        }
                    }

                    if (!attached)
                    {
                        playback.Dispose();
                        playback = null;
                        return;
                    }

                    playback.Player.Play();
                    await endedTcs.Task.WaitAsync(token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    ActivePlayback? toDispose = null;
                    lock (_sync)
                    {
                        if (playback is not null && ReferenceEquals(loop.CurrentPlayback, playback))
                        {
                            toDispose = DetachLoopPlaybackLocked(loop);
                        }
                    }

                    if (toDispose is not null)
                    {
                        toDispose.Dispose();
                    }
                    else if (playback is null)
                    {
                        player?.Dispose();
                        provider?.Dispose();
                        stream?.Dispose();
                    }
                }

                if (!token.IsCancellationRequested)
                {
                    await Task.Delay(LoopPause, token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SoundService loop playback failed: {ex.Message}");
        }
        finally
        {
            ActivePlayback? remaining = null;
            lock (_sync)
            {
                if (_activeLoops.TryGetValue(effect, out var current) && ReferenceEquals(current, loop))
                {
                    _activeLoops.Remove(effect);
                }

                remaining = DetachLoopPlaybackLocked(loop);
            }

            remaining?.Dispose();
            loop.Dispose();
        }
    }

    private ActivePlayback? DetachLoopPlaybackLocked(ActiveLoop loop)
    {
        var playback = loop.CurrentPlayback;
        if (playback is null)
        {
            return null;
        }

        loop.CurrentPlayback = null;
        try
        {
            _playbackDevice?.MasterMixer.RemoveComponent(playback.Player);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SoundService loop cleanup warning: {ex.Message}");
        }

        return playback;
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

            var cleanupToken = activePlayback.CleanupToken;
            player.Play();

            _ = Task.Delay(MaxPlaybackLifetime, cleanupToken).ContinueWith(
                _ => CleanupPlayback(activePlayback),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SoundService playback failed: {ex.Message}");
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
                Debug.WriteLine("SoundService: No audio playback devices found.");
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
            Debug.WriteLine($"SoundService initialization failed (audio disabled): {ex.Message}");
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
                Debug.WriteLine($"SoundService cleanup warning: {ex.Message}");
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
            Debug.WriteLine($"SoundService failed to load asset '{uri}': {ex.Message}");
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
        }
        finally
        {
            _engine = null;
        }
    }

    public void Dispose()
    {
        List<ActivePlayback> toDispose;
        List<ActiveLoop> loopsToCancel;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = [.. _activePlaybacks];
            _activePlaybacks.Clear();

            loopsToCancel = [.. _activeLoops.Values];
            _activeLoops.Clear();

            foreach (var playback in toDispose)
            {
                try
                {
                    _playbackDevice?.MasterMixer.RemoveComponent(playback.Player);
                }
                catch
                {
                }
            }

            foreach (var loop in loopsToCancel)
            {
                if (DetachLoopPlaybackLocked(loop) is { } loopPlayback)
                {
                    toDispose.Add(loopPlayback);
                }
            }
        }

        foreach (var loop in loopsToCancel)
        {
            loop.Cancel();
        }

        foreach (var playback in toDispose)
        {
            playback.Dispose();
        }

        lock (_sync)
        {
            DisposeEngineLocked();
        }
    }

    private sealed class ActiveLoop : IDisposable
    {
        private readonly object _cancelLock = new();
        private readonly CancellationTokenSource _cts = new();
        private bool _disposed;

        public CancellationToken Token => _cts.Token;
        public ActivePlayback? CurrentPlayback { get; set; }

        public void Cancel()
        {
            lock (_cancelLock)
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    _cts.Cancel();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            lock (_cancelLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                try
                {
                    _cts.Cancel();
                }
                catch
                {
                }

                _cts.Dispose();
            }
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
            }

            _cleanupCts.Dispose();

            try
            {
                Player.Stop();
            }
            catch
            {
            }

            Player.Dispose();
            provider.Dispose();
            stream.Dispose();
        }
    }
}
