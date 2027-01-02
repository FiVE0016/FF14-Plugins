// Simulated host and sound source. The only real submissions are zero-filled PCM.
using LocalToolkit;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using System.Security.Cryptography;
using Dalamud.Plugin.Services;

internal unsafe class Program
{
    static int passed;
    static void Check(bool yes, string reason)
    {
        if (!yes) throw new Exception(reason);
        Console.WriteLine($"PASS {++passed} {reason}");
    }
    static void Main(string[] args)
    {
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) throw new ArgumentException("Pass an absolute scratch directory.");
        var scratch = Path.Combine(args[0], "samples-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string Valid(int durationMs)
        {
            var bytes = new byte[192 * durationMs];
            var id = Convert.ToHexStringLower(SHA256.HashData(bytes));
            File.WriteAllBytes(Path.Combine(scratch, id + ".pcm"), bytes);
            return id;
        }
        var id = Valid(40);
        var id2 = Valid(75);
        var absent = new string('a', 64);
        var invalid = new string('b', 64);
        File.WriteAllBytes(Path.Combine(scratch, invalid + ".pcm"), new byte[192 * 30]);
        var store = new RadarClipStore(scratch);
        var config = new ToolboxPreferences();
        var game = new IGameGui();
        var pluginLog = new IPluginLog();
        var provider = new IGameInteropProvider();
        var framework = new IFramework();
        (uint Zone, uint Job, uint Owner) scene = (777, 40, 456);
        var addon = new AddonLimitBreak();
        var different = new AddonLimitBreak();
        var addr = game.Real = (nint)(&addon);
        var otherAddr = (nint)(&different);
        var gauge = new LimitBreakController { IsPvP = true, BarCount = 1, BarUnits = 4000, CurrentUnits = 3200 };
        LimitBreakController.Gauge = &gauge;
        using var sound = new PvpLimitSound(provider, game, framework, pluginLog, config, store, () => scene, "2026.11.25.0000.0000");
        sound.FakeHooks();
        long now = 40000;
        void Tick() { sound.Update(++now); }
        void WaitReady(string label)
        {
            Check(SpinWait.SpinUntil(() => { Tick(); return sound.Available; }, 3000), label + " (" + sound.Status + ")");
        }
        void Bar() => sound.Bar(addr, () => sound.Emit());
        void Pass(Action callback, string label, uint id = 67)
        {
            var n = sound.Forwarded.Count;
            callback();
            Check(sound.Forwarded.Count == n + 1 && sound.Forwarded[^1] == id, label);
        }
        void Replace(string label)
        {
            var n = sound.Forwarded.Count;
            Bar();
            Check(sound.Forwarded.Count == n && !sound.Available && sound.InFlight, label);
        }
        void Select(string name, int gain = 60)
        {
            var cfg = new Configuration();
            cfg.SetLimitClip(0, name, "合成静音.wav");
            cfg.SetLimitVolume(0, 95);
            cfg.SetLimitVolume(-2, gain);
            config.Current = cfg;
        }
        Tick();
        Check(!sound.Active && !sound.Available, "unconfigured: no interception");
        Select(id);
        Tick();
        Pass(Bar, "preparation not yet published: original");
        WaitReady("ready on worker, global file, healer volume");
        Check(sound.Active && sound.PreparedGain == 60, "healer gain resolved on prepared voice");
        Pass(Bar, "PvP below full");
        gauge.CurrentUnits = gauge.BarUnits;
        Tick();
        Check(sound.Available && !sound.InFlight, "observing full does not start playback");
        Pass(() => sound.Emit(), "unscoped SE67");
        Pass(() => sound.Bar(otherAddr, () => sound.Emit()), "different addon SE67");
        Pass(() => sound.Bar(0, () => sound.Emit()), "no addon scope");
        Pass(() => sound.Bar(addr, () => sound.Emit(), 1), "second bar");
        Pass(() => sound.Bar(addr, () => sound.Emit(), 0, 9999), "bar just below full");
        Pass(() => sound.Bar(addr, () => sound.Emit(), 0, 10000, 1), "silent update");
        Pass(() => sound.Bar(addr, () => sound.Emit(68)), "another cue intact", 68);
        Pass(() => sound.Bar(addr, () => sound.Emit(67, 1)), "nonstandard flags");
        Pass(() => sound.Bar(addr, () => sound.Emit(67, 0, 1)), "first output pointer");
        Pass(() => sound.Bar(addr, () => sound.Emit(67, 0, 2)), "second output pointer");
        Pass(() => sound.Bar(addr, Bar), "nested same ID");
        Pass(() => sound.Bar(addr, () => Task.Run(() => sound.Emit()).GetAwaiter().GetResult()), "other thread same ID");
        try { sound.Bar(addr, () => throw new ArgumentException()); } catch (ArgumentException) { }
        Pass(() => sound.Emit(), "exception unwinds calling scope");
        game.Fail = true;
        Pass(Bar, "addon lookup exception");
        game.Fail = false;
        framework.IsInFrameworkUpdateThread = false;
        Pass(Bar, "not on framework thread");
        framework.IsInFrameworkUpdateThread = true;
        framework.IsFrameworkUnloading = true;
        Pass(Bar, "framework unloading");
        framework.IsFrameworkUnloading = false;
        gauge.IsPvP = false;
        Pass(Bar, "PvE even if same scene has not refreshed yet");
        gauge.IsPvP = true;
        gauge.BarCount = 2;
        Pass(Bar, "PvE multi-bar layout");
        gauge.BarCount = 1;
        LimitBreakController.Addresses.Instance.Value = 0;
        Pass(Bar, "unavailable game gauge");
        LimitBreakController.Addresses.Instance.Value = 1;
        scene.Zone = 0;
        Pass(Bar, "zone exited between frame and cue");
        scene.Zone = 777;
        scene.Job = 24;
        Pass(Bar, "different job even if identical file and gain");
        scene.Job = 40;
        scene.Owner = 888;
        Pass(Bar, "character changed");
        scene.Owner = 456;
        config.Current.PvpLimitSoundEnabled = false;
        Pass(Bar, "disabled between frame and cue");
        config.Current.PvpLimitSoundEnabled = true;
        config.Current.SetLimitVolume(40, 45);
        Pass(Bar, "new volume not yet prepared");
        config.Current.SetLimitVolume(40, null);
        Check(sound.Available, "original voice still ready");
        Tick();
        Replace("valid PvP full single segment, device accepted private silence");
        Pass(Bar, "duplicate same fill does not consume another voice");
        Tick();
        Check(pluginLog.Entries.Any(x => x.Contains("已替换原声") || x.Contains("设备已接受")), "same-frame repeated cue did not overwrite success");
        Check(pluginLog.Entries.Any(x => x.Contains("观测满槽")), "full-gauge telemetry present");
        gauge.CurrentUnits = 2800;
        WaitReady("after gauge reset, automatic re-arm");
        gauge.CurrentUnits = 4000;
        sound.RejectDevice(() => Pass(Bar, "waveOutWrite rejection preserves SE67"));
        Tick();
        Check(pluginLog.Entries.Any(x => x.Contains("设备拒绝")), "device refusal logged");
        Select(absent);
        Tick();
        Check(SpinWait.SpinUntil(() => { Tick(); return sound.Status.Contains("副本"); }, 3000), "missing copy diagnosed");
        Pass(Bar, "missing copy -> original");
        Select(invalid, 0);
        Tick();
        Check(SpinWait.SpinUntil(() => { Tick(); return sound.Status.Contains("副本"); }, 3000), "wrong hash diagnosed even at zero gain");
        Pass(Bar, "invalid copy with muted volume -> original");
        Select(id2, 0);
        WaitReady("verified muted file ready");
        Replace("volume zero intentional mute, no device");
        scene.Job = 25;
        WaitReady("caster selected in combat");
        Check(sound.PreparedGain == 95, "caster falls back to global gain");
        Select(id2);
        config.Current.SetLimitSource(25, false);
        Tick();
        Check(!sound.Active && !sound.Available, "caster job override to native sound");
        Pass(Bar, "native job override");
        Select(id);
        WaitReady("caster new file");
        sound.Invalidate(id);
        Pass(Bar, "reimport invalidation");
        WaitReady("after reimport");
        scene.Zone = 0;
        Tick();
        Check(!sound.Active && !sound.Available, "zone exit releases active and pending sound");
        Pass(Bar, "outside match passthrough");
        // A solo PLD in the Den. Only synthetic silence is submitted to WinMM.
        scene = (250, 19, 456);
        var den = new Configuration();
        den.SetLimitClip(-1, id2, "坦克.wav");
        den.SetLimitClip(19, id, "骑士.wav");
        den.SetLimitVolume(19, 72);
        var use = den.LimitProfile(true);
        Check(!use.LimitTone(19).UseFile, "no use cue from a charge-only setup");
        use.SetLimitClip(-1, id2, "施放.wav");
        use.SetLimitVolume(19, 37);
        Check(use.LimitTone(19).ClipId == id2 && use.LimitTone(19).Volume == 37 &&
            den.LimitTone(19).ClipId == id && den.LimitTone(19).Volume == 72, "PLD independent use and charge");
        config.Current = den;
        gauge.CurrentUnits = gauge.BarUnits;
        var before = sound.Forwarded.Count;
        WaitReady("full on entering Den");
        Check(!sound.InFlight && sound.Forwarded.Count == before && sound.PreparedGain == 72, "no synthetic full on entry");
        gauge.CurrentUnits = 5;
        Tick();
        Pass(Bar, "Den incomplete gauge");
        gauge.CurrentUnits = gauge.BarUnits;
        Replace("Den PLD original full request replaced");
        var used = new LimitUseSound();
        void RefreshUse() => used.Update(den, scene, ++now, store, pluginLog);
        Check(SpinWait.SpinUntil(() => { RefreshUse(); return used.Status.Contains("已就绪"); }, 3000),
            "Den PLD use cue ready");
        used.Confirm(891, 29069, 0x791A, now);
        Check(used.Take(now) == null, "other player ignored");
        used.Confirm(456, 29069, 0, now);
        Check(used.Take(now) == null, "zero-sequence effect ignored");
        used.Confirm(456, 29069, 0x791A, now);
        var confirmed = used.Take(now)!;
        used.Play(confirmed, pluginLog);
        Check(used.Status.Contains("设备已接受"), "PLD cast cue submitted");
        used.Confirm(456, 29069, 0x791A, now + 1);
        Check(used.Take(now + 1) == null, "duplicate confirmation ignored");
        used.Confirm(456, 29069, 0, now + 1066);
        Check(used.Take(now + 1066) == null, "observed PLD deferred effect ignored");
        now += 255400;
        used.Confirm(456, 29069, 0x7927, now);
        Check(used.Take(now)?.Sequence == 0x7927, "second genuine cast retained");
        used.Confirm(456, 29069, 0x7928, now + 5000);
        Check(used.Take(now + 5900) == null, "expired confirmation never played");
        used.Confirm(456, 29069, 0x7930, now + 6000);
        used.Reset();
        Check(!used.Active && used.Take(now + 6000) == null, "scene reset drops queued confirmation");
        scene.Zone = 0;
        Tick();
        scene.Zone = 777; scene.Job = 99;
        Tick();
        Check(!sound.Active && !sound.Available, "unknown job passthrough");
        scene.Job = 40;
        Select(id2);
        gauge.CurrentUnits = 250;
        WaitReady("restored match");
        gauge.CurrentUnits = gauge.BarUnits;
        Pass(() => sound.Bar(addr, () => sound.Emit(67, 0xff)), "non-default byte flags forwarded");
        Check(sound.OriginalFlags == 0xff, "all bits in native byte preserved");
        foreach (ushort units in new ushort[] { 2000, 3000, 4000, 5000 })
        {
            gauge.BarUnits = units;
            gauge.CurrentUnits = (ushort)(units - 1);
            WaitReady($"capacity {units} armed, one unit missing");
            Pass(Bar, $"capacity {units} not full");
            gauge.CurrentUnits = units;
            Tick();
            Replace($"capacity {units}: submitted");
            Tick();
            Check(pluginLog.Entries[^1].Contains("已替换原声") || pluginLog.Entries[^1].Contains("设备已接受"), "native submission telemetry for " + units);
        }
        Select(id);
        gauge.CurrentUnits = 700;
        WaitReady("before stale handle rotation");
        now += 46000;
        Tick();
        Check(sound.Available && sound.PendingWorker, "replacement endpoint prepared in background without losing prior valid voice");
        Check(SpinWait.SpinUntil(() => { Tick(); return !sound.PendingWorker && sound.Available; }, 3000), "replacement endpoint published");
        Select(id2);
        WaitReady("before stored copy failure");
        File.WriteAllBytes(Path.Combine(scratch, id2 + ".pcm"), Array.Empty<byte>());
        now += 46000;
        Tick();
        Check(SpinWait.SpinUntil(() => { Tick(); return !sound.PendingWorker && !sound.Available; }, 3000), "failed refresh retires old cached clip");
        gauge.CurrentUnits = gauge.BarUnits;
        Pass(Bar, "missing on refresh: original");
        Tick();
        Check(!sound.PendingWorker && !sound.Available, "no spin retry within cooldown");
        Check(Valid(75) == id2, "restored exact file");
        now += 11000;
        WaitReady("retry recovered");
        Replace("device resumes after repair");
        gauge.CurrentUnits = 600;
        Select(Valid(1500));
        WaitReady("long replacement ready");
        now += 46000;
        Tick();
        gauge.CurrentUnits = gauge.BarUnits;
        Replace("old ready accepted before endpoint rotation finished");
        var original = sound.CurrentVoice!;
        try
        {
            gauge.CurrentUnits = 600;
            Tick();
            Check(SpinWait.SpinUntil(() => { Tick(); return !sound.PendingWorker; }, 1000), "concurrent refresh settled");
            gauge.CurrentUnits = gauge.BarUnits;
            Pass(Bar, "sudden second fill while previous voice still playing");
            Check(sound.CurrentVoice == original, "original playing voice not lost or overwritten");
        }
        finally { if (sound.CurrentVoice != original) original.Dispose(); }
        scene.Zone = 0;
        Tick();
        Check(!sound.InFlight && !sound.Available && !sound.PendingWorker, "leaving during playback retires outstanding work");
        using (var wrong = new PvpLimitSound(provider, game, framework, pluginLog, config, store, () => ((uint)250, (uint)40, (uint)1), "test-invalid-version"))
        {
            wrong.Update(now);
            Check(!wrong.Active && !wrong.Available && !wrong.PendingWorker, "unverified client stays native");
        }
        sound.Dispose();
        Check(provider.Calls == 0, "no registration or game calls");
        File.WriteAllLines(Path.Combine(scratch, "trace.log"), pluginLog.Entries);
        Console.WriteLine($"PASS {passed} simulated host checks, real production C# files and all-zero WinMM submissions.");
        Thread.Sleep(150);
    }
}
