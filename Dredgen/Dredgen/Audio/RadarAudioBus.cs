using System.Collections.Concurrent;

namespace LocalToolkit;

// Framework thread owns the channel list. File I/O, private PCM scaling and
// WinMM waits run off thread. No worker touches Dalamud, the game or ImGui.
internal sealed class RadarAudioBus(RadarClipStore store,
    Action<byte[], int, CancellationToken> output) : IDisposable
{
    internal readonly record struct Issue(RadarCue Cue, string Clip, bool Preview, bool Missing,
        long Started, CancellationToken Token)
    {
        // A late disk error should not produce a warning sound after a reset,
        // a lost target or a long frame. Preview must expose the actual failure.
        internal bool CanFallback(long now) =>
            Missing && !Preview && !Token.IsCancellationRequested && now - Started is >= 0 and <= 350;
    }
    private sealed record Channel(RadarCue Cue, string Clip, int Volume, CancellationTokenSource Cancel, Task Done);
    private readonly Dictionary<RadarCue, Channel> channels = [];
    private readonly ConcurrentDictionary<string, byte[]> cache = new();
    private readonly ConcurrentQueue<Issue> issues = new();
    private bool disposed;
    // The configured bank is limited to five radar sounds, plus imports
    // and previews in flight. Enumerating pairs does not take all cache
    // locks like ConcurrentDictionary.Count/Values or copy the PCM arrays.
    internal (int Clips, long Bytes) CachedAudio()
    {
        int clips = 0;
        long bytes = 0;
        foreach (var pair in cache)
        {
            ++clips;
            bytes += pair.Value.LongLength;
        }
        return (clips, bytes);
    }

    internal bool TryRead(out Issue issue) => issues.TryDequeue(out issue);
    internal void Remember(RadarClipStore.Clip clip) => cache[clip.Id] = clip.Pcm;

    internal void Play(RadarCue cue, RadarTone tone, bool preview)
    {
        if (disposed || tone.Volume <= 0 || !tone.UseFile) return;
        var key = preview ? RadarCue.None : cue;
        var previous = Task.CompletedTask;
        if (channels.TryGetValue(key, out var channel))
        {
            // Long files do not stack or restart on each repeat tick.
            if (!preview && !channel.Done.IsCompleted && !channel.Cancel.IsCancellationRequested &&
                channel.Clip == tone.ClipId && channel.Volume == tone.Volume) return;
            End(channel);
            previous = channel.Done;
        }
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var started = Environment.TickCount64;
        var next = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            var loading = true;
            try
            {
                var data = cache.GetOrAdd(tone.ClipId, store.ReadClip);
                token.ThrowIfCancellationRequested();
                loading = false;
                output(data, tone.Volume, token);
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) issues.Enqueue(new(cue, tone.ClipId, preview, loading, started, token));
            }
        });
        channels[key] = new(cue, tone.ClipId, tone.Volume, cts, next);
    }

    private static void End(Channel channel)
    {
        channel.Cancel.Cancel();
        if (channel.Done.IsCompleted) channel.Cancel.Dispose();
        else _ = channel.Done.ContinueWith(_ => channel.Cancel.Dispose(), TaskScheduler.Default);
    }

    internal void StopPreview()
    {
        if (channels.TryGetValue(RadarCue.None, out var channel)) channel.Cancel.Cancel();
    }

    internal void StopEvents()
    {
        foreach (var (key, channel) in channels)
            if (key != RadarCue.None) channel.Cancel.Cancel();
    }

    internal void StopInactive(RadarCue present)
    {
        foreach (var (key, channel) in channels)
            if (key is RadarCue.Stay or RadarCue.Blocked or RadarCue.Locked && (present & key) == 0 &&
                !channel.Cancel.IsCancellationRequested) channel.Cancel.Cancel();
    }

    // Called on the framework thread before *both* custom and game sounds.
    // A higher-ranked alert can interrupt a long custom clip. Cancel lower
    // channels even when done, to invalidate any queued late fallback.
    // Preview has its own key and never participates in arbitration.
    internal bool Admit(Configuration cfg, RadarCue incoming)
    {
        if (cfg.PvpRadarIndependentSounds) return true;
        var lower = false;
        foreach (var key in cfg.RadarSoundOrder)
        {
            if (key == incoming) { lower = true; continue; }
            if (!channels.TryGetValue(key, out var channel) || channel.Cancel.IsCancellationRequested) continue;
            if (lower) channel.Cancel.Cancel();
            else if (!channel.Done.IsCompleted) return false;
        }
        return true;
    }

    internal void Apply(Configuration cfg)
    {
        foreach (var (key, channel) in channels)
        {
            var tone = cfg.Tone(channel.Cue);
            if (!tone.UseFile || channel.Clip != tone.ClipId || channel.Volume != tone.Volume ||
                key != RadarCue.None && (cfg.RadarCues & key) == 0)
                channel.Cancel.Cancel();
        }
        // Switching out of independent mode can leave several live voices.
        if (!cfg.PvpRadarIndependentSounds)
        {
            foreach (var key in cfg.RadarSoundOrder)
            {
                if (!channels.TryGetValue(key, out var channel) || channel.Cancel.IsCancellationRequested ||
                    channel.Done.IsCompleted) continue;
                Admit(cfg, key);
                break;
            }
        }
        // Sweep on preference changes only. The five installed sounds put a
        // fixed upper bound on the cache even after many file replacements.
        foreach (var id in cache.Keys)
        {
            var keep = false;
            foreach (var cue in cfg.RadarSoundOrder)
            {
                var raw = cfg.RawTone(cue);
                if (id == (raw.PackId.Length == 0 ? raw.ClipId : raw.PackId)) { keep = true; break; }
            }
            if (!keep) cache.TryRemove(id, out _);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var channel in channels.Values) End(channel);
        Task.WaitAll(channels.Values.Select(c => c.Done).ToArray(), 1000);
        channels.Clear();
        cache.Clear();
    }
}
