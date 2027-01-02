using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// The error toast can be emitted synchronously, even before the game creates an
// action request. Timing alone cannot identify its author or a server rejection.
internal sealed class ManualActionDiagnostics : IDisposable
{
    private readonly record struct Attempt(long At, string Source, uint Action, bool HasTarget, string Stage, uint Status);
    private readonly Attempt[] history = new Attempt[24];
    private readonly object gate = new();
    private readonly IToastGui toasts;
    private readonly IPluginLog log;
    private readonly ToolboxPreferences prefs;
    private sealed class Prompt(string label)
    {
        internal readonly string Label = label;
        internal long Total, LastAt, NextLog;
        internal int Burst;
        internal string Evidence = "";

        internal void ClearEvidence()
        {
            NextLog = Burst = 0;
            Evidence = "";
        }

        internal string Describe() => $"{Label}最近一轮 {Burst} 次。{Evidence}";
    }

    private readonly Prompt target = new("目标错误（563）"), state = new("状态错误（579）");
    private int cursor, count;
    private volatile bool disposed;
    private const string Waiting = "等待本机目标或状态错误提示。";
    private string? summary = Waiting;

    internal ManualActionDiagnostics(IToastGui toasts, IPluginLog log, ToolboxPreferences prefs)
    {
        this.toasts = toasts;
        this.log = log;
        this.prefs = prefs;
        toasts.ErrorToast += Observe;
    }

    internal long LastInvalidAt => Volatile.Read(ref target.LastAt);
    internal long TargetErrors => Volatile.Read(ref target.Total);
    internal long StateErrors => Volatile.Read(ref state.Total);

    internal string Status
    {
        get
        {
            if (!prefs.Current.ManualActionDiagnostics) return "手动技能诊断已关闭。";
            lock (gate)
            {
                return summary ??= target.Burst == 0 ? state.Describe() :
                    state.Burst == 0 ? target.Describe() : target.Describe() + "\n" + state.Describe();
            }
        }
    }

    // Callers pass only fixed internal tags, never chat, actor names or exception text.
    // A raw target is classified once and is not retained, even in the ring buffer.
    internal void Record(string source, uint action, ulong target, string stage, uint status = 0)
    {
        if (disposed || !prefs.Current.ManualActionDiagnostics || action == 0) return;
        var hasTarget = target is not (0 or 0xE0000000 or ulong.MaxValue);
        lock (gate)
        {
            if (disposed) return;
            var now = Environment.TickCount64;
            var item = new Attempt(now, source, action, hasTarget, stage, status);
            if (count != 0)
            {
                var previous = (cursor + history.Length - 1) % history.Length;
                var last = history[previous];
                if (now - last.At < 120 && last with { At = now } == item)
                {
                    history[previous] = item;
                    return;
                }
            }
            history[cursor] = item;
            cursor = (cursor + 1) % history.Length;
            if (count < history.Length) ++count;
        }
    }

    private Prompt? Classify(string? text)
    {
        var body = text.AsSpan().Trim().TrimEnd("。.!！".AsSpan());
        if (body.SequenceEqual("无法指定目标".AsSpan())) return target;
        if (body.SequenceEqual("当前状态无法使用".AsSpan())) return state;
        return null;
    }

    private string Nearby(long now)
    {
        Attempt? last = null;
        string text = "";
        for (var i = 1; i <= count; ++i)
        {
            var item = history[(cursor + history.Length - i) % history.Length];
            if (now - item.At > 1200) break;
            if (last is { } newer && item.Source == newer.Source && item.Action == newer.Action) continue;
            var target = item.HasTarget ? "指定目标" : "无明确目标";
            var status = item.Status == 0 ? "" : $" 状态码 {item.Status}";
            var line = $"前 {now - item.At} 毫秒 {item.Source} 技能 {item.Action} {item.Stage} {target}{status}";
            if (last != null) return text + "。另有 " + line + "。";
            text = "仅时间相关，未判定来源。" + line + "。";
            last = item;
        }
        return last == null ? "近 1.2 秒无已记录的技能操作，来源未定。" : text;
    }

    private void Observe(ref SeString message, ref bool handled)
    {
        // Never change the message, suppress its display or undo another listener's choice.
        if (disposed) return;
        try
        {
            if (Classify(message?.TextValue) is not { } prompt) return;
            lock (gate)
            {
                if (disposed) return;
                var now = Environment.TickCount64;
                var previous = prompt.LastAt;
                Volatile.Write(ref prompt.LastAt, now);
                // A millisecond timestamp cannot distinguish two synchronous errors.
                // Keep per-code sequence numbers even when logging is disabled.
                Interlocked.Increment(ref prompt.Total);
                if (!prefs.Current.ManualActionDiagnostics)
                {
                    Clear();
                    return;
                }
                if (previous == 0 || now - previous > 1200) prompt.Burst = 0;
                ++prompt.Burst;
                summary = null;
                if (prompt.Burst != 1 && now < prompt.NextLog) return;
                prompt.NextLog = now + 1500;
                prompt.Evidence = Nearby(now);
                log.Information("[手动技能诊断] 本机{Label}提示，当前一轮 {Count} 次。{Evidence}",
                    prompt.Label, prompt.Burst, prompt.Evidence);
            }
        }
        catch (Exception) { /* An optional observer must never interrupt the game's error path. */ }
    }

    private void Clear()
    {
        Array.Clear(history);
        cursor = count = 0;
        target.ClearEvidence();
        state.ClearEvidence();
        summary = Waiting;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Volatile.Write(ref target.LastAt, 0);
            Volatile.Write(ref state.LastAt, 0);
            Clear();
        }
        toasts.ErrorToast -= Observe;
    }
}
