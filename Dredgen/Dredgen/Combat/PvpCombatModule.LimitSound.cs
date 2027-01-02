using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpLimitSound? limitSound;
    internal string LimitSoundStatus => limitSound?.Status ?? "";
    private readonly LimitUseSound useSound = new();
    internal string LimitUseSoundStatus => useSound?.Status ?? "";
    private CancellationTokenSource? limitPreviewCancel;
    private Task? limitPreview;
    private int previewScope;
    private bool previewUse;
    private RadarTone? previewTone;

    internal void PreviewLimitSound(int scope, bool use = false)
    {
        if (disposed) return;
        CancelLimitPreview();
        soundBus?.StopPreview();
        try
        {
            var selected = Preferences.Current.LimitProfile(use).LimitTone(scope);
            var name = MaintenancePanel.LimitScopeName(scope);
            if (!selected.UseFile)
            {
                if (use)
                {
                    RadarAudioStatus = "本人施放提示未选音效。请从音效包选用或导入文件。";
                    return;
                }
                if (client?.IsLoggedIn != true || framework.IsFrameworkUnloading ||
                    UIGlobals.MemberFunctionPointers.PlaySoundEffect == null)
                {
                    RadarAudioStatus = "原声试听需要登录游戏。";
                    return;
                }
                // Explicit previews do not originate from the charging gauge.
                UIGlobals.PlaySoundEffect(LimitSoundGate.SoundId, null, null, 0);
                RadarAudioStatus = $"正在试听「{name}」的极限技充能完成原声。";
                return;
            }
            if (selected.Volume == 0)
            {
                RadarAudioStatus = "该层生效的文件音量为 0，调高后可以试听。";
                return;
            }
            previewTone = selected;
            previewScope = scope;
            previewUse = use;
            StartFilePreview(selected.ClipId, selected.Volume);
            RadarAudioStatus = $"试听「{name}」极限技{(use ? "施放" : "充能")}音效，音量 {selected.Volume}%。";
        }
        catch (Exception) { RadarAudioStatus = "极限技音效试听失败，请检查文件和默认播放设备。"; }
    }

    internal void PreviewPack(SoundPack.Entry entry, int volume)
    {
        if (disposed) return;
        CancelLimitPreview();
        soundBus?.StopPreview();
        if (volume <= 0) { RadarAudioStatus = "当前音量为 0，调高后可试听。"; return; }
        try
        {
            missingClips.Remove(entry.Id);
            StartFilePreview(entry.Id, volume);
            RadarAudioStatus = $"试听「{entry.Label}」，音量 {volume}%。";
        }
        catch (Exception) { RadarAudioStatus = "默认音效试听失败，请检查音效包和播放设备。"; }
    }

    private void StartFilePreview(string id, int volume)
    {
        var store = ClipStore;
        limitPreviewCancel = new CancellationTokenSource();
        var token = limitPreviewCancel.Token;
        limitPreview = Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var pcm = store.ReadClip(id);
            token.ThrowIfCancellationRequested();
            RadarWaveOutput.Play(pcm, volume, token);
        }, token);
    }

    private void PollLimitPreview()
    {
        if (limitPreview is not { } task) return;
        if (task.IsCompleted)
        {
            if (task.IsFaulted)
                RadarAudioStatus = task.Exception?.GetBaseException() is IOException or InvalidDataException or UnauthorizedAccessException
                    ? previewTone == null || SoundPack.Find(previewTone.ClipId) != null
                        ? "默认音效包缺失或损坏，请检查 DREDGEN 安装目录。"
                        : "极限技音效副本不可用，请重新导入。实战会保留游戏原声。"
                    : "音效播放失败，请检查默认播放设备。";
            CancelLimitPreview();
        }
        else if (previewTone != null && Preferences.Current.LimitProfile(previewUse).LimitTone(previewScope) != previewTone)
            CancelLimitPreview();
    }

    private void CancelLimitPreview()
    {
        var task = limitPreview;
        limitPreview = null;
        previewTone = null;
        if (limitPreviewCancel is not { } cts) return;
        limitPreviewCancel = null;
        cts.Cancel();
        if (task == null) cts.Dispose();
        else _ = task.ContinueWith(t => { _ = t.Exception; cts.Dispose(); }, TaskScheduler.Default);
    }

    // Practice at the Den has a real PvP gauge. Never broaden InPvpFight,
    // which also controls targeting and automated actions.
    internal static bool LimitSoundArea(uint zone, bool pvp, bool excludingDen, bool finished) =>
        zone != 0 && pvp && !finished && (zone == PvpTargetPolicy.Den || excludingDen);

    private (uint Zone, uint Job, uint Owner) LimitScene()
    {
        if (disposed || !client.IsLoggedIn ||
            !LimitSoundArea(client.TerritoryType, client.IsPvP, client.IsPvPExcludingDen, completed) ||
            condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene78] ||
            objects.LocalPlayer is not { EntityId: not (0 or 0xE0000000) } self) return default;
        return (client.TerritoryType, self.ClassJob.RowId, self.EntityId);
    }

    private void UpdateLimitSound(long now)
    {
        try
        {
            var cfg = Preferences.Current;
            if (cfg.PvpLimitUseSoundEnabled && cfg.PvpLimitUseSounds.Count > 0)
            {
                var scene = LimitScene();
                if (scene.Zone != 0)
                {
                    useSound.Update(cfg, scene, now, ClipStore, log);
                    if (useSound.Take(now) is { } cue && PvpAllLimits.IsLimit(cue.Action) &&
                        data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(cue.Action) is
                            { IsPvP: true, PrimaryCostType: 14 } row && row.ClassJob.RowId == scene.Job)
                        useSound.Play(cue, log);
                }
                else if (useSound.Active) useSound.Reset();
            }
            else if (useSound.Active) useSound.Reset();
        }
        catch (Exception e)
        {
            useSound.Reset();
            if (now >= nextAudioWarning)
            {
                nextAudioWarning = now + 15000;
                log.Warning("[极限技音效] 暂停施放提示。{Error}", DiagnosticPrivacy.Error(e));
            }
        }
        try
        {
            var cfg = Preferences.Current;
            if (limitSound == null)
            {
                if (!cfg.PvpLimitSoundEnabled || cfg.PvpLimitSounds.Count == 0 || !client.IsLoggedIn) return;
                limitSound = new(interop, gameGui, framework, log, Preferences, ClipStore, LimitScene,
                    data.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version, scanner);
            }
            limitSound.Update(now);
        }
        catch (Exception e)
        {
            limitSound?.Reset();
            if (now < nextAudioWarning) return;
            nextAudioWarning = now + 15000;
            log.Warning("[极限技音效] 初始化或场景检查失败，保留原声。{Error}", DiagnosticPrivacy.Error(e));
        }
    }
}
