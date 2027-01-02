using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace LocalToolkit;

internal sealed unsafe partial class PvpLimitSound(
    IGameInteropProvider interop, IGameGui gameGui, IFramework framework,
    IPluginLog log, ToolboxPreferences preferences, RadarClipStore store,
    Func<(uint Zone, uint Job, uint Owner)> scene, string? gameVersion, ISigScanner? scanner = null) : IDisposable
{
    private (uint Zone, uint Job, uint Owner) current;
    private Configuration? applied;
    private RadarTone? tone;
    private LimitSoundVoice? pending, ready, playing;
    private readonly record struct Notice(uint Zone, uint Job, int Units, int Capacity, int Volume, string Result);
    private readonly Queue<Notice> notices = new(8);
    private long retryAt, nextFailureLog;
    private bool fullBefore, attempted, disposed;
    internal string Status { get; private set; } = "";

    private static bool FullGauge(out int units, out int capacity)
    {
        units = capacity = 0;
        if (LimitBreakController.Addresses.Instance.Value == 0) return false;
        var gauge = LimitBreakController.Instance();
        if (gauge == null) return false;
        units = gauge->CurrentUnits;
        capacity = gauge->BarUnits;
        return LimitSoundGate.Full(gauge->IsPvP, gauge->BarCount, units, capacity);
    }

    // The native sound callback never reads a file, opens a device or logs.
    // Check scene, job and the current file/volume again at the point of use.
    private bool ReplaceNow()
    {
        if (disposed || !framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading) return false;
        var snapshot = scene();
        var cfg = preferences.Current;
        var selected = cfg.LimitTone((int)snapshot.Job);
        var full = FullGauge(out var units, out var capacity);
        if (!LimitSoundGate.CanReplace(snapshot.Zone != 0, snapshot == current,
                cfg.PvpLimitSoundEnabled, full, ready?.Ready == true && !attempted && playing == null, selected, ready?.Tone))
        {
            Record(!full ? "未确认 PvP 满槽，放行原声" : attempted ? "本轮已处理，放行原声" :
                playing != null ? "上次音效仍在播放，放行原声" :
                "场景、配置变更或副本未就绪，放行原声", units, capacity);
            return false;
        }
        attempted = true;
        var voice = ready!;
        ready = null;
        playing = voice;
        if (!voice.TryStart())
        {
            Record("设备拒绝提交，放行原声", units, capacity);
            return false;
        }
        Record(selected.Volume == 0 ? "有效文件音量为零，按设置静音" : "设备已接受自定义音效，已替换原声", units, capacity);
        return true;
    }

    private void Record(string result, int units = 0, int capacity = 0)
    {
        if (notices.Count == 8) notices.Dequeue();
        notices.Enqueue(new(current.Zone, current.Job, units, capacity, tone?.Volume ?? 0, result));
    }

    private void LogReport()
    {
        while (notices.TryDequeue(out var item))
        {
            Status = item.Result;
            log.Information("[极限技音效] 极限槽请求 67，区域 {Zone}，职业 {Job}，槽量 {Units}/{Capacity}，文件音量 {Volume}%。{Result}。",
                item.Zone, item.Job, item.Units, item.Capacity, item.Volume, item.Result);
        }
    }

    internal void Update(long now)
    {
        if (disposed || unsupported) return;
        LogReport();
        var cfg = preferences.Current;
        var active = cfg.PvpLimitSoundEnabled ? scene() : default;
        if (active.Zone == 0 || Configuration.LimitRole((int)active.Job) == 0)
        {
            if (current != default) Reset();
            return;
        }

        if (active != current || !ReferenceEquals(applied, cfg))
        {
            var selection = cfg.LimitTone((int)active.Job);
            if (active != current || selection != tone)
            {
                Reset();
                current = active;
                tone = selection;
                var sources = cfg.LimitSources((int)active.Job);
                Status = !selection.UseFile ? "当前职业使用游戏原声。" : "正在准备当前职业的极限技音效。";
                log.Information("[极限技音效] 进入或切换，区域 {Zone}，职业 {Job}，文件层 {File}，音量层 {Gain}，音量 {Volume}%，充能音效 {Choice}。",
                    active.Zone, active.Job, sources.File, sources.Volume, selection.Volume, !selection.UseFile ? "游戏原声" :
                    SoundPack.Find(selection.ClipId)?.Label ?? "本地文件");
            }
            applied = cfg;
        }
        if (tone is not { UseFile: true } || !EnableNative()) return;
        var full = FullGauge(out var amount, out var max);
        if (!full && max > 0 && amount == max && !fullBefore)
            log.Information("[极限技音效] 槽量 {Units}/{Capacity}，未确认 PvP 单格，保留原声。", amount, max);
        if (full && !fullBefore)
            log.Information("[极限技音效] 观测满槽，区域 {Zone}，职业 {Job}，槽量 {Units}/{Capacity}，已预备 {Ready}。仅统计，不主动播放。",
                active.Zone, active.Job, amount, max, ready?.Ready == true || attempted);
        fullBefore = max > 0 && amount == max;
        if (max > 0 && amount < max) attempted = false;
        if (playing?.Finished == true)
        {
            playing.Dispose();
            playing = null;
        }
        if (pending?.Complete == true)
        {
            var wasReady = ready?.Ready == true;
            ready?.Dispose();
            ready = null;
            if (pending.Ready)
            {
                if (!wasReady)
                    log.Information("[极限技音效] 充能音效已就绪，区域 {Zone}，职业 {Job}，当前 {Units}/{Capacity}，等待极限槽的下一次原声请求。",
                        active.Zone, active.Job, amount, max);
                ready = pending;
                Status = "当前职业的极限技音效已准备好。";
                retryAt = 0;
            }
            else
            {
                Status = pending.Failure + "，已保留游戏原声。";
                pending.Dispose();
                retryAt = now + 10000;
                if (now >= nextFailureLog)
                {
                    log.Warning("[极限技音效] 职业 {Job}，{Status}", current.Job, Status);
                    nextFailureLog = now + 30000;
                }
            }
            pending = null;
        }
        // Refresh long-lived prepared handles off thread. Do not interrupt a
        // playing sound, overlap a previous one, or queue a missed notification.
        if (!attempted && pending == null && playing == null && now >= retryAt &&
            (ready == null || now - ready.Created > 45000))
            pending = new LimitSoundVoice(store, tone, now);
    }

    internal void Invalidate(string clip)
    {
        if (tone?.ClipId == clip) Reset();
    }

    internal void Reset()
    {
        if (notices.Count != 0)
        {
            try { LogReport(); } catch (Exception) { notices.Clear(); }
        }
        DisableNative();
        pending?.Dispose();
        ready?.Dispose();
        playing?.Dispose();
        pending = ready = playing = null;
        applied = null;
        tone = null;
        current = default;
        fullBefore = attempted = false;
        retryAt = 0;
        if (!unsupported) Status = "";
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
        ReleaseNative();
    }
}
