namespace LocalToolkit;

internal readonly record struct MarketView(MarketResult First, MarketResult? HighQuality);

// Draw and framework updates share the cache and request budget. Network
// workers only complete tasks and never access Dalamud or the UI.
internal sealed class MarketLookup(Func<uint, bool?, CancellationToken, Task<MarketResult>> fetch) : IDisposable
{
    internal const int HoverMs = 240;
    internal const int IntervalMs = 550;
    internal const int Capacity = 128;

    private readonly record struct Key(uint Item, bool? Hq);
    private sealed record Request(Key Key, long Start, Task<MarketResult> Work, CancellationTokenSource Cancel);
    private readonly object sync = new();
    private readonly Dictionary<Key, (MarketResult Value, long Until)> cache = [];
    private volatile int publishedCount;
    internal int CachedResults => publishedCount;
    private const int Sale = 2;
    private readonly Request?[] pending = new Request?[3];
    private (uint Item, bool Split) hovered;
    private long hoveredSince, nextRequest, backoffUntil;
    private bool disposed;

    internal MarketView? Poll(uint item, bool split, long now)
    {
        lock (sync)
        {
            if (disposed) return null;
            Collect(now);
            if ((item, split) != hovered)
            {
                hovered = (item, split);
                hoveredSince = now;
            }
            if (item == 0 || now - hoveredSince < HoverMs) return null;
            // Both quality requests share one throttle window but complete independently.
            var ready = now >= nextRequest;
            var first = Read(new(item, split ? false : null), 0, ready, now);
            var hq = split ? Read(new(item, true), 1, ready, now) : null;
            return new(first, hq);
        }
    }

    internal MarketResult SaleQuote(uint item, long now)
    {
        lock (sync)
        {
            if (disposed || item is 0 or >= 500000) return MarketResult.Unavailable;
            Collect(now);
            if (pending[Sale] is { } old && old.Key.Item != item) Detach(Sale);
            return Read(new(item, false), Sale, now >= nextRequest, now);
        }
    }

    internal void CancelSaleQuote()
    {
        lock (sync) Detach(Sale);
    }

    private MarketResult Read(Key key, int lane, bool ready, long now)
    {
        if (cache.TryGetValue(key, out var match))
        {
            if (now < match.Until) return match.Value;
            cache.Remove(key);
            publishedCount = cache.Count;
        }
        // A normal-quality request can have two consumers. Attach even
        // during throttling so disabling either consumer leaves the other live.
        if (pending[lane]?.Key == key) return MarketResult.Loading;
        if (key.Hq == false && pending[lane == Sale ? 0 : Sale] is { } shared && shared.Key == key)
        {
            Detach(lane);
            pending[lane] = shared;
            return MarketResult.Loading;
        }
        if (now < backoffUntil) return MarketResult.Limited;
        if (!ready) return MarketResult.Loading;
        if (pending[lane] != null)
        {
            Detach(lane);
            return MarketResult.Loading;
        }
        var cancel = new CancellationTokenSource();
        nextRequest = now + IntervalMs;
        try
        {
            pending[lane] = new(key, now, fetch(key.Item, key.Hq, cancel.Token), cancel);
        }
        catch (Exception)
        {
            cancel.Dispose();
            return MarketResult.Unavailable;
        }
        return MarketResult.Loading;
    }

    private void Collect(long now)
    {
        for (var i = 0; i < pending.Length; ++i)
        {
            if (pending[i] is not { Work.IsCompleted: true } job) continue;
            pending[i] = null;
            if (ReferenceEquals(pending[0], job)) pending[0] = null;
            if (ReferenceEquals(pending[Sale], job)) pending[Sale] = null;
            job.Cancel.Dispose();
            if (job.Work.IsFaulted) _ = job.Work.Exception;
            var result = job.Work.IsCompletedSuccessfully ? job.Work.Result : MarketResult.Unavailable;
            if (result.BackoffMs > 0) backoffUntil = Math.Max(backoffUntil, now + result.BackoffMs);
            if (result.CacheMs <= 0 || job.Start + result.CacheMs <= now) continue;
            if (cache.Count >= Capacity) cache.Remove(cache.MinBy(pair => pair.Value.Until).Key);
            cache[job.Key] = (result, job.Start + result.CacheMs);
            publishedCount = cache.Count;
        }
    }

    private void Detach(int lane)
    {
        if (pending[lane] is not { } job) return;
        pending[lane] = null;
        if (ReferenceEquals(pending[0], job) || ReferenceEquals(pending[Sale], job)) return;
        job.Cancel.Cancel();
        job.Cancel.Dispose();
    }

    // Disabling the tooltip must not end a sale or discard a fresh quote.
    internal void Reset()
    {
        lock (sync)
        {
            hovered = default;
            Detach(0);
            Detach(1);
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            hovered = default;
            for (var i = 0; i < pending.Length; i++) Detach(i);
            cache.Clear();
            publishedCount = 0;
        }
    }
}
