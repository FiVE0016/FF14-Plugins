using Dalamud.Interface.ImGuiFileDialog;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly CancellationTokenSource soundLifetime = new();
    private FileDialogManager? soundDialog;
    private RadarClipStore? soundStore;
    private RadarAudioBus? soundBus;
    private Configuration? appliedSounds;
    private RadarCue pendingCue;
    private int? pendingLimitScope;
    private bool pendingLimitUse;
    private Task<RadarClipStore.Clip>? pendingClip;
    private readonly HashSet<string> missingClips = new();
    private long nextAudioWarning;
    private long nextPackCheck;
    private bool hasSoundPack;
    internal string RadarAudioStatus { get; private set; } = "";

    private RadarClipStore ClipStore => soundStore ??= new(Path.Combine(pi.ConfigDirectory.FullName, "RadarSounds"))
    {
        PackPath = pi.AssemblyLocation.DirectoryName is { } dir ? Path.Combine(dir, SoundPack.FileName) : null
    };
    private RadarAudioBus AudioBus => soundBus ??= new(ClipStore, RadarWaveOutput.Play);

    // The file is optional. Probe only while drawing sound controls, not per row
    // or per frame. Keep selections intact across installs without the pack.
    internal bool HasSoundPack
    {
        get
        {
            var now = Environment.TickCount64;
            if (now >= nextPackCheck)
            {
                nextPackCheck = now + 2000;
                hasSoundPack = pi != null && ClipStore.HasPack;
            }
            return hasSoundPack;
        }
    }

    private static string CueName(RadarCue cue) => cue switch
    {
        RadarCue.Enter => "进入射程", RadarCue.Exit => "退出射程",
        RadarCue.Stay => "射程内可攻击", RadarCue.Blocked => "射程内不可攻击",
        RadarCue.Locked => "被敌人锁定", _ => "提示音"
    };

    internal void PickRadarFile(RadarCue cue) => PickAudioFile(cue, null);
    internal void PickLimitFile(int scope, bool use = false) => PickAudioFile(RadarCue.None, scope, use);
    private static string ImportName(RadarCue cue, int? scope, bool use) => scope is int index
        ? (use ? "极限技施放 · " : "极限技充能 · ") + MaintenancePanel.LimitScopeName(index) : CueName(cue);

    private void PickAudioFile(RadarCue cue, int? limitScope, bool use = false)
    {
        if (disposed) return;
        if (pendingClip != null)
        {
            RadarAudioStatus = "上一条音效仍在处理，请稍候。";
            return;
        }
        try
        {
            soundDialog ??= new FileDialogManager();
            soundDialog.OpenFileDialog("导入音效 · " + ImportName(cue, limitScope, use),
                "音频{.wav,.mp3,.ogg,.flac,.WAV,.MP3,.OGG,.FLAC},.*",
                (bool accepted, string path) =>
                {
                    if (!accepted || disposed || string.IsNullOrWhiteSpace(path)) return;
                    var store = ClipStore;
                    var token = soundLifetime.Token;
                    pendingCue = cue;
                    pendingLimitScope = limitScope;
                    pendingLimitUse = use;
                    pendingClip = Task.Run(() => store.ImportAsync(path, token), token);
                    RadarAudioStatus = $"正在导入「{ImportName(cue, limitScope, use)}」音效…";
                });
        }
        catch (Exception) { RadarAudioStatus = "打开音效选择窗口失败。"; }
    }

    internal void DrawRadarFilePicker()
    {
        if (soundDialog == null || disposed) return;
        try { soundDialog.Draw(); }
        catch (Exception)
        {
            soundDialog = null;
            RadarAudioStatus = "无法读取所选目录或音效，请重新选择本地文件。";
        }
    }

    private void FinishAudioImport(Task<RadarClipStore.Clip> task, RadarCue cue)
    {
        pendingClip = null;
        pendingCue = RadarCue.None;
        var scope = pendingLimitScope;
        pendingLimitScope = null;
        var use = pendingLimitUse;
        pendingLimitUse = false;
        var name = ImportName(cue, scope, use);
        try
        {
            var clip = task.GetAwaiter().GetResult();
            if (disposed) return;
            if (scope is int target)
            {
                Preferences.Update(n => n.LimitProfile(use).SetLimitClip(target, clip.Id, clip.Name));
                if (use) useSound.Reset();
                else limitSound?.Invalidate(clip.Id);
            }
            else
            {
                Preferences.Update(n => n.SetTone(cue, n.RawTone(cue) with
                {
                    ClipId = clip.Id, FileName = clip.Name, UseFile = true, PackId = ""
                }));
                AudioBus.Remember(clip);
            }
            missingClips.Remove(clip.Id);
            RadarAudioStatus = $"「{name}」已导入 {clip.Pcm.Length / 192000f:0.##} 秒音效。可点击试听。";
            log.Information("[{Feature}] {Event}已导入，时长 {Ms} 毫秒。",
                scope.HasValue ? "极限技音效" : "雷达音效", name, clip.Pcm.Length / 192);
        }
        catch (Exception e)
        {
            var reason = e switch
            {
                InvalidDataException => e.Message,
                FileNotFoundException { FileName: null } => "未找到解码器，请检查格式工厂或 FFmpeg 安装目录。",
                FileNotFoundException => "未找到源文件。",
                UnauthorizedAccessException => "请检查文件和配置目录的读写权限。",
                _ => "无法读取、解码或保存文件。"
            };
            RadarAudioStatus = $"「{name}」导入失败，原设置保留。{reason}";
        }
    }

    internal void RemoveRadarFile(RadarCue cue)
    {
        if (disposed) return;
        if (pendingCue == cue) { RadarAudioStatus = "该项正在导入，请完成后再解除关联。"; return; }
        try
        {
            Preferences.Update(n =>
            {
                var raw = n.RawTone(cue);
                n.SetTone(cue, raw with { UseFile = raw.PackId.Length != 0 && raw.UseFile, ClipId = "", FileName = "" });
            });
            RadarAudioStatus = $"「{CueName(cue)}」已解除本地文件关联，原始文件保留。";
        }
        catch (Exception) { RadarAudioStatus = "解除关联失败，原设置保留。"; }
    }

    internal void PreviewRadarSound(RadarCue cue)
    {
        if (disposed) return;
        try
        {
            CancelLimitPreview();
            soundBus?.StopPreview();
            var cfg = Preferences.Current;
            var tone = cfg.Tone(cue);
            if (tone.Volume == 0) { RadarAudioStatus = "该项音量为 0，调高后可试听。"; return; }
            if (tone.UseFile) missingClips.Remove(tone.ClipId);
            RadarAudioStatus = $"试听「{CueName(cue)}」，音量 {tone.Volume}%。";
            PlayRadarTone(cfg, cue, true);
        }
        catch (Exception) { RadarAudioStatus = "当前无法试听，请检查所选音效。"; }
    }

    internal void StopRadarPreview()
    {
        CancelLimitPreview();
        soundBus?.StopPreview();
        RadarAudioStatus = "已停止自定义试听。游戏短音效由游戏播完。";
    }

    private void StopRadarEvents() => soundBus?.StopEvents();

    private void PlayRadarTone(Configuration cfg, RadarCue cue, bool preview)
    {
        var tone = cfg.Tone(cue);
        if (tone.Volume <= 0) return;
        if (tone.UseFile && !missingClips.Contains(tone.ClipId) &&
            (!preview || tone.PackId.Length == 0 || HasSoundPack))
        {
            AudioBus.Play(cue, tone, preview);
            return;
        }
        if (!TryRadarSound(cfg.SoundId(cue), tone.Volume))
            RadarAudioStatus = $"「{CueName(cue)}」游戏音效当前不可用，请登录后再试。";
    }

    private void PlayRadarCues(Configuration cfg, RadarCue cues)
    {
        foreach (var cue in cfg.RadarSoundOrder)
            if ((cues & cue) != 0 && soundBus?.Admit(cfg, cue) != false)
                try { PlayRadarTone(cfg, cue, false); }
                catch (Exception) { RadarAudioStatus = $"「{CueName(cue)}」播放失败，请重新选择音效。"; }
    }

    // Poll completion on the framework thread instead of saving from a decoder
    // or a background playback worker. Closing the settings does not cancel a save.
    private void RefreshRadarAudio()
    {
        PollLimitPreview();
        if (pendingClip is { IsCompleted: true } done) FinishAudioImport(done, pendingCue);
        if (soundBus == null) return;
        var cfg = Preferences.Current;
        if (!ReferenceEquals(cfg, appliedSounds))
        {
            soundBus.Apply(cfg);
            appliedSounds = cfg;
        }
    }

    // Process disk failures after the current scan has cancelled inactive events.
    private void ReportRadarAudioIssues(long now)
    {
        if (soundBus == null) return;
        var cfg = Preferences.Current;
        while (soundBus.TryRead(out var issue))
        {
            var tone = cfg.Tone(issue.Cue);
            if (issue.Token.IsCancellationRequested || !tone.UseFile || tone.ClipId != issue.Clip) continue;
            var name = CueName(issue.Cue);
            RadarAudioStatus = issue.Missing
                ? SoundPack.Find(issue.Clip) != null ? $"「{name}」默认音效包不可用，自动提示暂用该行游戏音效。"
                    : $"「{name}」副本丢失或损坏，自动提示暂用该行游戏音效，请重新导入。"
                : $"「{name}」播放失败，请检查默认音频输出设备。";
            if (issue.Missing)
            {
                missingClips.Add(issue.Clip);
                if (issue.CanFallback(Environment.TickCount64) && (cfg.RadarCues & issue.Cue) != 0 &&
                    radarAlert.Active && soundBus.Admit(cfg, issue.Cue))
                    TryRadarSound(cfg.SoundId(issue.Cue), tone.Volume);
            }
            if (now >= nextAudioWarning)
            {
                log.Warning("[雷达音效] {Status}", RadarAudioStatus);
                nextAudioWarning = now + 10000;
            }
        }
    }

    private void DisposeRadarAudio()
    {
        try { soundDialog?.Reset(); } catch (Exception) { }
        soundDialog = null;
        CancelLimitPreview();
        soundLifetime.Cancel();
        if (pendingClip is { } pending)
        {
            _ = pending.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
            pendingClip = null;
        }
        soundBus?.Dispose();
        soundLifetime.Dispose();
    }
}
