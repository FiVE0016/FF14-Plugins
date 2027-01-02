using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private sealed class LimitSoundEditor
    {
        internal int Scope, Frame = -5;
        internal int? Volume;
        internal string? Error;
    }
    private static readonly LimitSoundEditor chargeEditor = new(), useEditor = new();
    private static bool openLimitHelp;

    internal static string LimitScopeName(int scope) => scope switch
    {
        0 => "全局", -1 => "坦克", -2 => "治疗", -3 => "近战", -4 => "远敏", -5 => "法系",
        _ => PvpJobName((uint)scope)
    };

    private static void DrawLimitSound(PvpCombatModule combat)
    {
        var revealUse = ToolboxUi.Jump == ToolboxHelp.LimitSoundHelp["使用"];
        if (openLimitHelp)
        {
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            openLimitHelp = false;
        }
        if (ImGui.CollapsingHeader("极限技充能完成"))
            DrawLimitChannel(combat, chargeEditor, false);
        if (revealUse) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        if (ImGui.CollapsingHeader("本人使用极限技"))
            DrawLimitChannel(combat, useEditor, true);
    }

    private static void DrawLimitChannel(PvpCombatModule combat, LimitSoundEditor editor, bool use)
    {
        var frame = ImGui.GetFrameCount();
        if (frame - editor.Frame is < 0 or > 1) editor.Volume = null;
        editor.Frame = frame;
        var prefs = combat.Preferences;
        var cfg = prefs.Current;
        var profile = cfg.LimitProfile(use);
        var help = ToolboxHelp.LimitSoundHelp;
        var unit = ImGui.GetFontSize();
        var width = Math.Clamp(ImGui.GetContentRegionAvail().X - 6 * unit - ToolboxHelp.InlineWidth, 4 * unit, 14 * unit);
        var scope = editor.Scope;
        void Save(Action<Configuration> apply)
        {
            try
            {
                prefs.Update(apply);
                editor.Error = null;
            }
            catch (Exception e)
            {
                editor.Error = $"极限技音效保存失败，已保留原设置。{DiagnosticPrivacy.Error(e)}";
            }
        }
        void Choice(int key, string label)
        {
            if (ImGui.Selectable(label, key == scope))
            {
                editor.Scope = key;
                editor.Volume = null;
            }
            if (key == scope) ImGui.SetItemDefaultFocus();
        }

        ImGui.PushID(use ? "LimitUseSound" : "LimitSound");
        try
        {
            var on = use ? cfg.PvpLimitUseSoundEnabled : cfg.PvpLimitSoundEnabled;
            if (ToolboxUi.Toggle(use ? "本人使用 PvP 极限技时提示" : "仅替换 PvP 极限槽满提示音", ref on))
                Save(n =>
                {
                    if (use) n.PvpLimitUseSoundEnabled = on;
                    else n.PvpLimitSoundEnabled = on;
                });
            ToolboxHelp.Inline(help[use ? "使用" : "启用"]);
            ImGui.TextWrapped(use
                ? "游戏确认本人施放后额外播放一次，保留技能本身的声音。狼狱木人练习也生效。"
                : "适用于 PvP 对局、狼狱木人练习和单挑。开启时已经满槽不会补播。");
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("设置对象", LimitScopeName(scope)))
            {
                try
                {
                    Choice(0, "全局");
                    for (var role = -1; role >= -5; --role) Choice(role, "职能 · " + LimitScopeName(role));
                    ImGui.Separator();
                    foreach (var job in PvpRadarRange.Jobs)
                        Choice((int)job, LimitScopeName(Configuration.LimitRole((int)job)) + " · " + PvpJobName(job));
                }
                finally { ImGui.EndCombo(); }
            }
            ToolboxHelp.Inline(help["对象"]);
            ImGui.PushID(scope);
            try
            {
                var choice = profile.LimitChoice(scope);
                var tone = profile.LimitTone(scope);
                var sources = profile.LimitSources(scope);
                var file = choice.ClipId.Length > 0;
                var packed = choice.UseFile == true && choice.PackId.Length != 0;
                var unavailable = !combat.HasSoundPack && profile.LimitChoice(sources.File).PackId.Length != 0 && tone.UseFile;
                var original = use ? "无附加提示" : "游戏原声";
                var mode = packed ? (unavailable ? original : "默认音效包") : choice.UseFile == true && file ? "本地文件" :
                    choice.UseFile == null && scope != 0 ? "继承音效" : original;
                ImGui.SetNextItemWidth(width);
                if (ImGui.BeginCombo("提示音", mode))
                {
                    try
                    {
                        if (scope != 0 && ImGui.Selectable("继承音效", choice.UseFile == null))
                            Save(n => n.LimitProfile(use).SetLimitSource(scope, null));
                        if (ImGui.Selectable(original, mode == original))
                            Save(n => n.LimitProfile(use).SetLimitSource(scope, false));
                        if (file && ImGui.Selectable("本地文件", mode == "本地文件"))
                            Save(n => n.LimitProfile(use).SetLimitSource(scope, true));
                    }
                    finally { ImGui.EndCombo(); }
                }
                ToolboxHelp.Inline(help["音效"]);
                ToolboxHelp.SameLineIfFits(unit * 5 + ToolboxHelp.InlineWidth);
                if (ImGui.SmallButton(file ? "替换文件" : "导入文件")) combat.PickLimitFile(scope, use);
                ToolboxHelp.Inline(help["导入"]);
                if (SoundPackPicker(combat, LimitScopeName(scope) + (use ? " · 极限技施放" : " · 极限槽充满"), tone.Volume,
                        packed ? choice.PackId : "") is { } item)
                    Save(n => n.LimitProfile(use).SetLimitPack(scope, item.Id));
                if (file && mode != "本地文件") DrawPvpText("本层保留文件　" + choice.FileName);

                var volume = editor.Volume ?? tone.Volume;
                var commit = PvpNumber.Int("文件音量", ref volume, 0, 100, "%d%%", width, out var editing);
                editor.Volume = editing ? volume : null;
                if (commit && choice.Volume != volume) Save(n => n.LimitProfile(use).SetLimitVolume(scope, volume));
                ToolboxHelp.Inline(help["音量"]);
                ToolboxHelp.SameLineIfFits(unit * 6 + ToolboxHelp.InlineWidth);
                if (scope == 0)
                {
                    if (ImGui.SmallButton("还原音量"))
                    {
                        editor.Volume = null;
                        Save(n => n.LimitProfile(use).SetLimitVolume(scope, null));
                    }
                }
                else
                {
                    var independent = choice.Volume.HasValue;
                    if (ImGui.Checkbox("独立音量", ref independent))
                    {
                        editor.Volume = null;
                        Save(n => n.LimitProfile(use).SetLimitVolume(scope, independent ? tone.Volume : null));
                    }
                }
                ToolboxHelp.Inline(help["还原音量"]);

                var activeFile = tone.UseFile && !unavailable;
                DrawPvpText($"音效来自{LimitScopeName(sources.File)}　{(activeFile ? tone.FileName : original)}");
                DrawPvpText($"文件音量来自{LimitScopeName(sources.Volume)}　{tone.Volume}%" +
                    (activeFile ? "" : use ? "（选用音效后生效）" : "（原声沿用游戏音量）"));
                ImGui.BeginDisabled(unavailable || (use && !activeFile));
                if (ImGui.SmallButton("试听")) combat.PreviewLimitSound(scope, use);
                ImGui.EndDisabled();
                ToolboxHelp.Inline(help["试听"]);
                ToolboxHelp.SameLineIfFits(unit * 7 + ToolboxHelp.InlineWidth);
                if (ImGui.SmallButton("恢复本层默认"))
                {
                    editor.Volume = null;
                    Save(n => n.LimitProfile(use).ResetLimitScope(scope));
                }
                ToolboxHelp.Inline(help["恢复"]);
                if (!on) ImGui.TextWrapped(use ? "已关闭施放提示，保留已选音效。" : "替换已关闭，实战沿用原声。仍可按当前选择试听。");
                if (editor.Error != null) DrawPvpText(editor.Error);
                if ((use ? combat.LimitUseSoundStatus : combat.LimitSoundStatus) is { Length: > 0 } state) DrawPvpText(state);
            }
            finally { ImGui.PopID(); }
        }
        finally { ImGui.PopID(); }
        ImGui.Separator();
    }
}
