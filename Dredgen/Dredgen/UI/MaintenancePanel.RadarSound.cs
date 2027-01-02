using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly string[] RadarSoundNames = Enumerable.Range(1, Configuration.RadarSoundCount)
        .Select(id => $"<se.{id}>").ToArray();
    private static readonly int?[] radarVolumeDraft = new int?[5];
    private static readonly float?[] radarSecondsDraft = new float?[5];
    private static int radarToneFrame = -5;
    private static bool showRadarOrder;

    private static void DrawRadarSoundOrder(PvpCombatModule combat)
    {
        var prefs = combat.Preferences;
        var cfg = prefs.Current;
        var order = cfg.RadarSoundOrder;
        static string Label(RadarCue id) => id switch
        {
            RadarCue.Locked => "被敌人锁定", RadarCue.Stay => "射程内可攻击",
            RadarCue.Blocked => "射程内不可攻击", RadarCue.Enter => "进入射程",
            RadarCue.Exit => "退出射程", _ => ""
        };
        if (ToolboxUi.Jump == ToolboxHelp.RadarToneHelp["优先级"]) showRadarOrder = true;
        if (ImGui.SmallButton(showRadarOrder ? "收起优先级" : "调整优先级")) showRadarOrder = !showRadarOrder;
        ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp["优先级"]);
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 12);
        if (cfg.PvpRadarIndependentSounds) ImGui.TextDisabled("独立播放中，排序暂不生效");
        else ImGui.TextWrapped($"最高优先级　{Label(order[0])}");
        if (!showRadarOrder) return;
        CombatNote("第一项优先。静音或禁用的事件会跳过。");
        void Save(Action<Configuration> change)
        {
            try { prefs.Update(change); radarTestError = null; }
            catch (Exception e) { radarTestError = $"优先级保存失败，已保留原顺序。{DiagnosticPrivacy.Error(e)}"; }
        }
        for (var i = 0; i < order.Length; ++i)
        {
            var index = i;
            ImGui.PushID((int)order[i]);
            try
            {
                ImGui.TextDisabled($"{i + 1}.");
                ImGui.SameLine();
                ImGui.BeginDisabled(i == 0);
                if (ImGui.SmallButton("上移")) Save(n => n.MoveRadarSound(index, index - 1));
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.BeginDisabled(i == order.Length - 1);
                if (ImGui.SmallButton("下移")) Save(n => n.MoveRadarSound(index, index + 1));
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.TextUnformatted(Label(order[i]));
            }
            finally { ImGui.PopID(); }
        }
        ImGui.BeginDisabled(cfg.RadarSoundOrderIsDefault);
        if (ImGui.SmallButton("恢复默认顺序")) Save(static n => n.ResetRadarSoundOrder());
        ImGui.EndDisabled();
        ImGui.Separator();
    }

    private static void DrawRadarAudioStatus(PvpCombatModule combat)
    {
        DrawRadarSoundOrder(combat);
        if (ImGui.SmallButton("停止试听")) combat.StopRadarPreview();
        ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp["停止试听"]);
        var formats = combat.HasSoundPack ? "默认音效包 33 条　可导入 WAV、MP3、OGG、FLAC" : "可导入 WAV、MP3、OGG、FLAC";
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(formats).X);
        CombatNote(formats);
        if (combat.RadarAudioStatus is { Length: > 0 } message) DrawPvpText(message);
        if (radarTestError != null) ImGui.TextWrapped(radarTestError);
    }

    private static void DrawRadarSoundPicker(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        var c = preferences.Current;
        var frame = ImGui.GetFrameCount();
        if (frame - radarToneFrame is < 0 or > 1)
        {
            Array.Clear(radarVolumeDraft);
            Array.Clear(radarSecondsDraft);
        }
        radarToneFrame = frame;
        void Save(Action<Configuration> edit)
        {
            try { preferences.Update(edit); radarTestError = null; }
            catch (Exception error)
            {
                radarTestError = $"提示音保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(error)}";
            }
        }

        var unit = ImGui.GetFontSize();
        var space = ImGui.GetStyle().ItemSpacing.X;
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        var pad = 2 * ImGui.GetStyle().FramePadding.X;
        var help = ToolboxHelp.InlineWidth;
        var width = ImGui.GetContentRegionAvail().X;
        var numberLabel = gap + Math.Max(ImGui.CalcTextSize("音量").X, ImGui.CalcTextSize("间隔").X) + help;
        var pairFits = width >= 2 * (9 * unit + numberLabel) + space;
        var box = Math.Clamp((pairFits ? (width - space) * .5f : width) - numberLabel - 2, unit * 4, unit * 13);

        void Picker(RadarCue cue, string label, int selected, bool enabled, Action<Configuration, int> choose,
            Action<Configuration, bool> toggle)
        {
            var index = System.Numerics.BitOperations.TrailingZeroCount((uint)cue);
            var tone = c.RawTone(cue);
            var imported = !string.IsNullOrWhiteSpace(tone.FileName);
            var packSelected = tone.UseFile && tone.PackId.Length != 0;
            var pack = packSelected && combat.HasSoundPack ? SoundPack.Find(tone.PackId) : null;
            var local = imported && tone.UseFile && !packSelected;
            if (cue != RadarCue.Enter)
            {
                var start = ImGui.GetCursorScreenPos() - new System.Numerics.Vector2(0, ImGui.GetStyle().ItemSpacing.Y * .5f);
                ImGui.GetWindowDrawList().AddLine(start, start + new System.Numerics.Vector2(width, 0),
                    ImGui.GetColorU32(ImGuiCol.Separator));
            }
            ImGui.PushID(label);
            try
            {
                var available = width - ImGui.CalcTextSize(label).X - gap - help;
                ImGui.SetNextItemWidth(Math.Clamp(available, unit * 4, unit * 7));
                if (ImGui.BeginCombo(label, pack != null ? "默认音效包" : local ? "本地文件" : RadarSoundNames[selected - 1]))
                {
                    var original = packSelected ? -1 : local ? 0 : selected;
                    var choice = original;
                    try
                    {
                        if (imported)
                        {
                            if (ImGui.Selectable("本地文件", local)) choice = 0;
                            if (local) ImGui.SetItemDefaultFocus();
                        }
                        for (var id = 1; id <= RadarSoundNames.Length; id++)
                        {
                            var active = original == id;
                            if (ImGui.Selectable(RadarSoundNames[id - 1], active)) choice = id;
                            if (active) ImGui.SetItemDefaultFocus();
                        }
                    }
                    finally { ImGui.EndCombo(); }
                    if (choice != original)
                        Save(n =>
                        {
                            if (choice != 0) choose(n, choice);
                            n.SetTone(cue, n.RawTone(cue) with { UseFile = choice == 0, PackId = "" });
                        });
                }
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label]);
                ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("试听").X + pad + help);
                if (ImGui.SmallButton("试听")) combat.PreviewRadarSound(cue);
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label + "试听"]);
                ToolboxHelp.SameLineIfFits(ImGui.GetFrameHeight() + gap + ImGui.CalcTextSize("启用").X + help);
                if (ImGui.Checkbox("启用", ref enabled)) Save(n => toggle(n, enabled));
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label + "启用"]);
                var import = imported ? "替换文件" : "导入文件";
                ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(import).X + pad + help);
                if (ImGui.SmallButton(import)) combat.PickRadarFile(cue);
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label + "导入"]);
                if (SoundPackPicker(combat, label, tone.Volume, pack?.Id ?? "") is { } entry)
                    Save(n => n.SetRadarPack(cue, entry.Id));
                if (cue == RadarCue.Locked && combat.RadarLockCount > 0)
                {
                    var count = $"当前 {combat.RadarLockCount} 人锁定";
                    ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(count).X);
                    ImGui.TextColored(ToolboxUi.Accent, count);
                }

                var volume = radarVolumeDraft[index] ?? tone.Volume;
                var commit = PvpNumber.Int("音量", ref volume, 0, 100, "%d%%", box, out var editing);
                radarVolumeDraft[index] = editing ? volume : null;
                if (commit && volume != tone.Volume)
                    Save(n => n.SetTone(cue, n.RawTone(cue) with { Volume = volume }));
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label + "音量"]);

                if (pairFits) ToolboxHelp.SameLineIfFits(box + numberLabel);
                var seconds = radarSecondsDraft[index] ?? tone.IntervalMs / 1000f;
                commit = PvpNumber.Float("间隔", ref seconds, 0, 60, "%.2f 秒", box, out editing);
                radarSecondsDraft[index] = editing ? seconds : null;
                if (commit)
                {
                    var ms = seconds <= 0 ? 0 : Math.Max(100, (int)MathF.Round(seconds * 1000));
                    if (ms != tone.IntervalMs) Save(n => n.SetTone(cue, n.RawTone(cue) with { IntervalMs = ms }));
                }
                ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp[label + "间隔"]);

                var remove = ToolboxHelp.RadarToneHelp[label + "移除"];
                if (pack != null) DrawPvpText("使用中　" + pack.Label + "　" + pack.Duration);
                if (imported)
                {
                    if (ImGui.SmallButton("解除关联")) combat.RemoveRadarFile(cue);
                    ToolboxHelp.Inline(remove);
                    ToolboxHelp.SameLineIfFits(unit * 8);
                    DrawPvpText((local ? "使用中　" : "已保留　") + tone.FileName);
                }
                else ToolboxUi.Reveal(remove);
            }
            finally { ImGui.PopID(); }
        }

        Picker(RadarCue.Enter, "进入射程", c.PvpRadarSoundId, c.PvpRadarEnterSound,
            static (n, id) => n.PvpRadarSoundId = id, static (n, on) => n.PvpRadarEnterSound = on);
        Picker(RadarCue.Exit, "退出射程", c.PvpRadarExitSoundId, c.PvpRadarExitSound,
            static (n, id) => n.PvpRadarExitSoundId = id, static (n, on) => n.PvpRadarExitSound = on);
        Picker(RadarCue.Stay, "射程内可攻击", c.PvpRadarStaySoundId, c.PvpRadarStaySound,
            static (n, id) => n.PvpRadarStaySoundId = id, static (n, on) => n.PvpRadarStaySound = on);
        Picker(RadarCue.Blocked, "射程内不可攻击", c.PvpRadarBlockedSoundId, c.PvpRadarBlockedSound,
            static (n, id) => n.PvpRadarBlockedSoundId = id, static (n, on) => n.PvpRadarBlockedSound = on);
        Picker(RadarCue.Locked, "被敌人锁定", c.PvpRadarLockedSoundId, c.PvpRadarLockedSound,
            static (n, id) => n.PvpRadarLockedSoundId = id, static (n, on) => n.PvpRadarLockedSound = on);
        var independent = c.PvpRadarIndependentSounds;
        if (ToolboxUi.Toggle("五种音效相互独立（不设优先级）", ref independent))
            Save(n => n.PvpRadarIndependentSounds = independent);
        ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp["独立播放"]);
        var visible = c.PvpRadarSoundVisibleOnly;
        if (ToolboxUi.Toggle("进出提示仅计可选中且视线可达的敌人", ref visible))
            Save(n => n.PvpRadarSoundVisibleOnly = visible);
        ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp["视线过滤"]);
        ImGui.Spacing();
        CombatNote("间隔为 0 时，进出射程不设冷却，圈内条件首次满足时响一次，锁定仅在新增锁定时响。");
        if (!independent)
            CombatNote("高优先级事件可打断低优先级的音频文件，游戏短音效由游戏播完。");
        CombatNote("进出与可攻击提示排除超距目标。可攻击仅表示基础攻击通过游戏的射程和视线检查，技能可能仍在冷却。");
        CombatNote("保护实线、地形虚线和两种超距标记都会触发不可攻击提示。仅有防御描边时不触发。");
    }
}
