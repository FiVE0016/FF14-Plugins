using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Capture only a numbered confirmation for the local character. A new scene
// gets a new mailbox, so a late packet can never leak into another job/zone.
internal sealed class LimitUseSound
{
    internal sealed record Cue(uint Action, uint Sequence, long At);
    private sealed class Mailbox((uint Zone, uint Job, uint Owner) key)
    {
        internal readonly (uint Zone, uint Job, uint Owner) Key = key;
        internal Cue? Pending;
    }

    private volatile Mailbox? box;
    private Configuration? applied;
    private RadarTone? tone;
    private Cue? last;
    private LimitSoundVoice? pending, ready, playing;
    private long nextAttempt;
    internal bool Active => box != null;
    internal string Status { get; private set; } = "";

    internal void Confirm(uint source, uint action, uint sequence, long at)
    {
        var target = box;
        if (target == null || source != target.Key.Owner || sequence == 0 || action == 0) return;
        Interlocked.CompareExchange(ref target.Pending, new(action, sequence, at), null);
    }

    internal Cue? Take(long now)
    {
        var current = box;
        if (current == null || Interlocked.Exchange(ref current.Pending, null) is not { } cue ||
            now - cue.At is < -100 or > 750 || last != null && (cue.At - last.At < 3000 ||
            cue.Sequence == last.Sequence && cue.At - last.At < 30000)) return null;
        return last = cue;
    }

    internal void Update(Configuration cfg, (uint Zone, uint Job, uint Owner) scene,
        long now, RadarClipStore store, IPluginLog log)
    {
        if (!cfg.PvpLimitUseSoundEnabled || scene.Zone == 0 || scene.Owner is 0 or 0xE0000000 ||
            Configuration.LimitRole((int)scene.Job) == 0) { Reset(); return; }
        if (!ReferenceEquals(cfg, applied) || box?.Key != scene)
        {
            var profile = cfg.LimitProfile(true);
            var selected = profile.LimitTone((int)scene.Job);
            if (box?.Key != scene || selected != tone)
            {
                Reset();
                tone = selected;
                box = new(scene);
                var layers = profile.LimitSources((int)scene.Job);
                Status = !selected.UseFile ? "当前职业未设置附加提示。" : selected.Volume == 0
                    ? "本人施放提示已静音。" : "正在准备本人施放提示。";
                log.Information("[极限技音效] 本人施放，区域 {Zone}，职业 {Job}，音效层 {File}，音量层 {Gain}，音量 {Volume}%，{State}",
                    scene.Zone, scene.Job, layers.File, layers.Volume, selected.Volume, Status);
            }
            applied = cfg;
        }
        if (tone is not { UseFile: true, Volume: > 0 }) return;
        if (playing?.Finished == true) { playing.Dispose(); playing = null; }
        if (pending?.Complete == true)
        {
            ready?.Dispose();
            ready = null;
            if (pending.Ready)
            {
                ready = pending;
                Status = "本人施放提示已就绪，等待游戏确认。";
            }
            else
            {
                Status = "本人施放提示未就绪，" + pending.Failure + "。";
                log.Warning("[极限技音效] {State}", Status);
                pending.Dispose();
                nextAttempt = now + 30000;
            }
            pending = null;
        }
        if (pending == null && playing == null && now >= nextAttempt &&
            (ready == null || now - ready.Created > 45000))
            pending = new LimitSoundVoice(store, tone, now);
    }

    internal void Play(Cue cue, IPluginLog log)
    {
        if (box == null || tone is not { UseFile: true, Volume: > 0 }) return;
        if (playing == null && ready?.Ready == true)
        {
            playing = ready;
            ready = null;
            Status = playing.TryStart() ? "设备已接受施放提示。" : "设备拒绝施放提示，未重播。";
        }
        else Status = "施放提示尚未就绪或上一次未播完，未补播。";
        log.Information("[极限技音效] 游戏确认本人施放，区域 {Zone}，职业 {Job}，技能 {Action}，序号 {Sequence}，{State}保留技能原声。",
            box.Key.Zone, box.Key.Job, cue.Action, cue.Sequence, Status);
    }

    internal void Reset()
    {
        box = null;
        pending?.Dispose();
        ready?.Dispose();
        playing?.Dispose();
        pending = ready = playing = null;
        tone = null;
        last = null;
        nextAttempt = 0;
        applied = null;
        Status = "";
    }
}
