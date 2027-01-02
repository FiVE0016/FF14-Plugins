using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class NavigationManager
{
    private static readonly string[] Modes = ["自动 · 校验地面路径", "仅 MappingTheRealm", "仅 vnavmesh"];
    private string? saveError;

    private static string Describe(NavigationStatus value)
    {
        var status = value.State switch
        {
            NavigationState.Missing => "未加载",
            NavigationState.Loading => "准备中",
            NavigationState.Idle => "空闲",
            NavigationState.Calculating => "算路中",
            NavigationState.Moving => "路线执行中",
            NavigationState.Paused => "暂停",
            _ => "状态未知",
        };
        return value.Detail == null ? status : $"{status} · {value.Detail}";
    }

    private static void Row(string name, NavigationStatus value) => ImGui.TextWrapped($"{name}　{Describe(value)}");

    internal void Draw(CombatApproach? approach)
    {
        Volatile.Write(ref panelUntil, Environment.TickCount64 + 600);
        var snapshot = Snapshot;
        Row("SPARROW", snapshot.Sparrow);
        Row("探路者", snapshot.Pathfinder);
        Row("Navex", snapshot.Navex);
        Row("vnavmesh", snapshot.Vnav);
        Row("MappingTheRealm", snapshot.Realm);

        ImGui.Separator();
        ImGui.TextWrapped("旗标、跨服、住宅、旅馆和军团行程优先使用 SPARROW 和游戏交通。寻路失败或不可用且费用设置允许时，可改用探路者。组队时可自行传送，跨服使用游戏菜单。视线受阻时需要先核对地面路径，只走必要的距离。");
        if (Flag is { } flag)
        {
            flag.DrawSettings();
            flag.DrawToggle();
        }
        else ImGui.TextDisabled("前往旗标暂不可用。");
        ImGui.Separator();

        var mode = (int)Mode;
        ImGui.TextUnformatted("视线接近使用的引擎");
        ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 15f));
        if (ImGui.BeginCombo("##approachEngine", Modes[mode]))
        {
            for (var i = 0; i < Modes.Length; ++i)
            {
                if (!ImGui.Selectable(Modes[i], mode == i) || i == mode) continue;
                try
                {
                    var selected = i;
                    preferences.Update(c => c.ApproachNavigationMode = selected);
                    saveError = null;
                }
                catch (Exception ex)
                {
                    saveError = "无法保存寻路模式，已保留原设置。";
                    log.Warning("[统一寻路] 保存失败。{Error}", DiagnosticPrivacy.Error(ex));
                }
            }
            ImGui.EndCombo();
        }
        if (saveError != null) ImGui.TextWrapped(saveError);
        PluginNotice.Draw(pi, PluginNeed.Wrath, "视线受阻时自动接近", PluginNoticePolicy.Engine(Mode));

        var provider = approach?.ActiveProvider;
        var text = provider != null ? $"工具箱正在使用 {provider}。" :
            approach == null ? "自动接近模块未加载。" :
            !preferences.Current.ApproachBlockedTarget ? "「战斗目标 → 视线受阻时自动接近」已关闭。" :
            snapshot.Yield ? "其他导航占用、暂停或状态未知，工具箱暂不发起移动。" :
            snapshot.SelectFor(NavigationScene.Combat, Mode) switch
            {
                NavigationEngine.Sparrow => "自动接近优先由 SPARROW 校验地面路线。",
                NavigationEngine.Navex => "自动接近可使用 Navex。",
                NavigationEngine.Realm => "自动接近可使用 MappingTheRealm。",
                NavigationEngine.Vnav when Mode == NavigationMode.PreferRealm => "Navex 暂不可用，本次可回退到 vnavmesh。",
                NavigationEngine.Vnav => "自动接近仅使用 vnavmesh。",
                _ => "所选引擎尚未就绪，等待可用的地面路线。",
            };
        ImGui.TextWrapped(text);
        if (provider == null && preferences.Current.ApproachBlockedTarget && approachBlock is { } reason)
            ImGui.TextWrapped($"自动接近暂缓　{reason}。");
        ImGui.BeginDisabled(provider == null);
        if (ImGui.Button("停止工具箱本次接近")) approach?.CancelByUser();
        ImGui.EndDisabled();
        if (lastEvent is { } last) ImGui.TextWrapped($"最近记录　{last}");
        ImGui.TextWrapped("模式仅影响工具箱的视线接近。其他插件仍用各自的寻路引擎。");
    }
}
