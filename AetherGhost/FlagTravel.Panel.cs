using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using MountRow = Lumina.Excel.Sheets.Mount;

namespace LocalToolkit;

internal sealed partial class FlagTravel
{
    private string filter = "";
    private string? saveIssue;
    private long refreshMounts;
    private ulong mountOwner;
    private (int Id, string Name)[] mounts = [];

    private static unsafe bool Unlocked(uint id)
    {
        if (id is 0 or > ushort.MaxValue || PlayerState.Addresses.Instance.Value == 0 ||
            PlayerState.MemberFunctionPointers.IsMountUnlocked == null) return false;
        var state = PlayerState.Instance();
        return state != null && state->IsMountUnlocked(id);
    }

    private string MountName(int id) => id switch
    {
        FlagRoute.Inherit => "自动选择",
        FlagRoute.Roulette => "随机坐骑",
        _ => data.GetExcelSheet<MountRow>().GetRowOrDefault((uint)id)?.Singular.ToString() ?? $"坐骑 #{id}",
    };

    private void Save(Action<Configuration> change)
    {
        try { prefs.Update(change); saveIssue = null; }
        catch (Exception ex)
        {
            saveIssue = "旗标设置保存失败，已保留原设置。请重新选择并保存后再出发。";
            log.Warning("[前往旗标] 保存失败。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void MountPicker(int current)
    {
        if (!ImGui.BeginCombo("旗标坐骑", MountName(current), ImGuiComboFlags.HeightLarge)) return;
        try
        {
            var now = Environment.TickCount64;
            var owner = client.IsLoggedIn ? player.ContentId : 0;
            if (mountOwner != owner || now >= refreshMounts)
            {
                mounts = owner == 0 ? [] : data.GetExcelSheet<MountRow>()
                    .Where(m => Unlocked(m.RowId))
                    .Select(m => (Id: (int)m.RowId, Name: m.Singular.ToString()))
                    .Where(m => !string.IsNullOrWhiteSpace(m.Name))
                    .OrderBy(m => m.Name, StringComparer.CurrentCulture).ThenBy(m => m.Id).ToArray();
                mountOwner = owner;
                refreshMounts = now + 5000;
            }
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##flagMountSearch", "搜索坐骑名称或编号", ref filter, 80);
            void Pick(int id, string name)
            {
                if (!ImGui.Selectable(name, id == current)) return;
                Save(c => c.FlagMount = id);
                filter = "";
            }
            Pick(FlagRoute.Inherit, MountName(FlagRoute.Inherit));
            Pick(FlagRoute.Roulette, MountName(FlagRoute.Roulette));
            ImGui.Separator();
            var found = false;
            foreach (var (id, name) in mounts)
            {
                if (!name.Contains(filter, StringComparison.OrdinalIgnoreCase) && !id.ToString().Contains(filter)) continue;
                Pick(id, $"{name}    #{id}");
                found = true;
            }
            if (!found) ImGui.TextDisabled("没有匹配的已解锁坐骑。");
        }
        finally { ImGui.EndCombo(); }
    }

    private static void Hint(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    internal void DrawToggle()
    {
        if (ImGui.Button(Busy ? "停止前往旗标###AGFlag" : "前往旗标###AGFlag")) ToggleFlag(true);
        Hint("面板、热键栏和 /agflag 共用旗标行程。再次按下可停止，等待恢复时也有效。\n手动移动后自动续行。/agflag stop 只停止，不会启动。");
        ImGui.TextWrapped(Status);
    }

    internal void DrawSettings()
    {
        PluginNotice.Draw(pi, PluginNeed.Travel, "跨区步行前往旗标");
        var em = ImGui.GetFontSize();
        var width = Math.Clamp(ImGui.GetContentRegionAvail().X - 8 * em, 4 * em, 15 * em);
        ImGui.BeginDisabled(Busy);
        try
        {
            var autoMount = prefs.Current.FlagAutoMount;
            if (ImGui.Checkbox("SPARROW 长途自动骑乘", ref autoMount)) Save(c => c.FlagAutoMount = autoMount);
            Hint("同区或水晶传送落地后，距离旗标超过 35 米时按偏好召唤一次。\n关闭后仍可沿用当前坐骑。通过步行出口换区时沿用地面路线。");
            var flight = prefs.Current.FlagFlight;
            if (ImGui.Checkbox("SPARROW 允许飞行", ref flight)) Save(c => c.FlagFlight = flight);
            Hint("已骑乘且在可飞区域时，远距离优先飞行。骑乘失败或无法起飞时尝试地面路线。\n已在空中时可直接飞往同区旗标。抵达后保留坐骑，请自行着陆。");
            ImGui.SetNextItemWidth(width);
            MountPicker(prefs.Current.FlagMount);
            Hint("已骑乘时沿用当前坐骑，跨区传送前请先下马。\n可搜索并指定已解锁坐骑。SPARROW 自动选择或指定坐骑未解锁时使用游戏坐骑轮盘。\n若使用 MTR，自动选择沿用该插件的设置。");
            var selected = prefs.Current.FlagFare;
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("费用策略##flagFare", FlagRoute.FareName(selected)))
            {
                try
                {
                    for (var i = FlagRoute.Fastest; i <= FlagRoute.FreeOnly; ++i)
                    {
                        if (!ImGui.Selectable(FlagRoute.FareName(i), selected == i)) continue;
                        var choice = i;
                        Save(c => c.FlagFare = choice);
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            Hint("优先使用 SPARROW。寻路失败或不可用时可改用探路者，由它选择坐骑和限制传送费。组队或不许付款时不调用探路者。\nSPARROW 按跨区次数和目的地距离估算耗时。最低费用先找免费路线，必要时仍会花钱。\n不许付款只允许免费路线，包含零报价的普通大水晶。组队时不发起大水晶传送。");
        }
        finally { ImGui.EndDisabled(); }
        if (saveIssue != null) ImGui.TextWrapped(saveIssue);
        else ImGui.TextWrapped(prefs.Current.FlagFare switch
        {
            FlagRoute.FreeOnly => "仅走免费路线，暂时无路时等待重试。",
            FlagRoute.Cheapest => "优先免费，没有免费路线时可能自动消耗金币。",
            _ => "优先节省时间，可能自动消耗金币。",
        });
    }
}
