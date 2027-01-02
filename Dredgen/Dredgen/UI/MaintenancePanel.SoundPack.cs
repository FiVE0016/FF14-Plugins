using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static string packFilter = "";
    private static readonly string[] packGroups = ["全部", "猎人", "泰坦", "术士", "棱镜超凡"];
    private static int packGroup;

    // Enclosed by the caller's per-event or per-scope ID. Preview never updates
    // preferences or borrows an automatic event channel.
    private static SoundPack.Entry? SoundPackPicker(PvpCombatModule combat, string destination,
        int volume, string activeId)
    {
        if (!combat.HasSoundPack) return null;
        var em = ImGui.GetFontSize();
        const string popup = "##destiny-sounds";
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("音效包").X + 2 * ImGui.GetStyle().FramePadding.X +
            ToolboxHelp.InlineWidth);
        if (ImGui.SmallButton("音效包"))
        {
            packFilter = "";
            packGroup = 0;
            ImGui.OpenPopup(popup);
        }
        ToolboxHelp.Inline(ToolboxHelp.RadarToneHelp["音效包"]);
        if (!ImGui.IsPopupOpen(popup)) return null;
        var viewport = ImGui.GetMainViewport().WorkSize;
        var size = Vector2.Min(viewport * .9f, new Vector2(em * 32, em * 27));
        ImGui.SetNextWindowSize(size);
        if (!ImGui.BeginPopup(popup)) return null;
        SoundPack.Entry? picked = null;
        try
        {
            ImGui.TextColored(ToolboxUi.Accent, "命运 2  ·  默认音效包");
            ToolboxHelp.SameLineIfFits(7 * em);
            if (ImGui.SmallButton("停止试听")) combat.StopRadarPreview();
            ToolboxHelp.SameLineIfFits(4 * em);
            if (ImGui.SmallButton("关闭")) ImGui.CloseCurrentPopup();
            ImGui.TextWrapped($"用于{destination}　音量 {volume}%　选用后保存");
            ImGui.SetNextItemWidth(em * 8);
            var changed = ImGui.Combo("##group", ref packGroup, packGroups, packGroups.Length);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            changed |= ImGui.InputTextWithHint("##query", "搜索名称或分类", ref packFilter, 64);
            if (combat.RadarAudioStatus is { Length: > 0 } status) DrawPvpText(status);
            var visible = ImGui.BeginChild("##sounds", Vector2.Zero, true);
            try
            {
                if (visible)
                {
                    if (changed || ImGui.IsWindowAppearing()) ImGui.SetScrollY(0);
                    string? group = null;
                    foreach (var sound in SoundPack.Entries)
                    {
                        if (packGroup > 0 && sound.Group != packGroups[packGroup] ||
                            !sound.Label.Contains(packFilter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                        if (group != sound.Group)
                        {
                            group = sound.Group;
                            ImGui.Separator();
                            ImGui.TextColored(ToolboxUi.Accent, group);
                        }
                        ImGui.PushID(sound.Id);
                        try
                        {
                            if (ImGui.SmallButton("试听")) combat.PreviewPack(sound, volume);
                            ImGui.SameLine();
                            var active = sound.Id == activeId;
                            if (ImGui.SmallButton(active ? "已选" : "选用")) picked = sound;
                            ImGui.SameLine();
                            ImGui.TextDisabled(sound.Duration);
                            ImGui.SameLine();
                            if (active) ImGui.TextColored(ToolboxUi.Accent, sound.Name);
                            else ImGui.TextWrapped(sound.Name);
                        }
                        finally { ImGui.PopID(); }
                    }
                    if (group == null) ImGui.TextDisabled("此分类中没有匹配的音效。");
                }
            }
            finally { ImGui.EndChild(); }
            if (picked != null)
            {
                combat.StopRadarPreview();
                ImGui.CloseCurrentPopup();
            }
        }
        finally { ImGui.EndPopup(); }
        return picked;
    }
}
