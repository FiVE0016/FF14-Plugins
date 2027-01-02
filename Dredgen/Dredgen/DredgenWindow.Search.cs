using Dalamud.Bindings.ImGui;
using Page = LocalToolkit.MaintenancePanel.PvpPage;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private sealed record SearchRoute(FeatureSearch.Entry Index, Page Page, HelpTopic? Topic, uint Job = 0,
        int ManualPage = -1)
    {
        internal string Title => Index.Title;
        internal string Path => Index.Path;
    }

    private static readonly Lazy<SearchRoute[]> Catalog = new(BuildCatalog);
    private SearchRoute[] matches = [];
    private bool resetSearchScroll, scrollToStart;
    private string? returnQuery;

    private static string JobAliases(uint job) => job switch
    {
        19 => "PLD 奶骑", 21 => "WAR", 32 => "DRK 黑骑", 37 => "GNB 枪刃",
        24 => "WHM 白魔", 28 => "SCH", 33 => "AST 占星", 40 => "SGE",
        20 => "MNK", 22 => "DRG 龙骑", 30 => "NIN", 34 => "SAM", 39 => "RPR 镰刀", 41 => "VPR 蝰蛇",
        23 => "BRD 诗人", 31 => "MCH 机工 枪手", 38 => "DNC",
        25 => "BLM 黑魔", 27 => "SMN 召唤", 35 => "RDM 赤魔", 42 => "PCT 绘灵 画家",
        _ => ""
    };

    private static string Aliases(HelpTopic topic) =>
        topic == ToolboxHelp.PvpMapControls ? "原图 原版 小地图 大地图 矢量地图 切换" :
        topic == ToolboxHelp.RadarViewHelp["向上三角高差"] || topic == ToolboxHelp.RadarViewHelp["向下三角高差"]
            ? "玩家高差 高度差 脚下 高低差 同一水平面 圆点 圆圈 三角形" :
        topic == ToolboxHelp.PvpRadarSound ? "自定义音效 声音 警报 音效包" :
        topic == ToolboxHelp.PvpRadarColors ? "自定义颜色 主题色 地图颜色" :
        topic == ToolboxHelp.PvpSealRockMount ? "自动骑乘 上马 坐骑 场景资源" :
        topic == ToolboxHelp.PvpNeutralResources ? "场景资源 打冰 打无人机" :
        topic == ToolboxHelp.PvpCombo ? "一键连击 宏" :
        topic == ToolboxHelp.PvpAutoRecuperate ? "回血 自疗" :
        topic == ToolboxHelp.PvpSmartDash ? "突进 跳跃" :
        topic == ToolboxHelp.PvpHoldObjective ? "水晶冲突 站点 占点 占领区域" :
        topic == ToolboxHelp.PvpCooldownWatch ? "敌方CD 冷却时间" :
        topic == ToolboxHelp.PvpHighThreat ? "威胁目标" :
        topic == ToolboxHelp.PvpPursueElixir ? "追击 喝药 全速 圣灵药 打断 冲刺 绕墙 位移 寻路" :
        topic == ToolboxHelp.PvpPrioritizeElixir ? "圣灵药优先 喝药" :
        topic == InputSettingsPage.Hotbar ? "拖动 拖拽 技能栏 快捷栏" :
        topic == InputSettingsPage.Keys ? "改键 自定义按键 ALT CTRL SHIFT" :
        topic == ToolboxHelp.MouseClickThrough ? "取消穿透 点击穿透" :
        topic == ToolboxHelp.PvpMachinistAdvance ? "毒菌冲击 工具链 空气锚" :
        topic == ToolboxHelp.PvpSageKardia ? "心关" :
        ToolboxHelp.LimitSoundHelp.ContainsValue(topic) ? "LB 大招 音效 声音" : "";

    private static SearchRoute[] BuildCatalog()
    {
        var items = new List<SearchRoute>();
        items.Add(new(FeatureSearch.Index("功能介绍", "使用说明", "功能说明 /dredgen help"), Page.Manual, null, ManualPage: 0));
        items.Add(new(FeatureSearch.Index(GuideTitle, "使用说明", "入门 快速上手 /dredgen guide"), Page.Manual, null, ManualPage: 1));
        items.Add(new(FeatureSearch.Index("更新历史", "使用说明", "版本 更新记录"), Page.Manual, null, ManualPage: 2));
        items.Add(new(FeatureSearch.Index("致谢", "使用说明", "作者 贡献者"), Page.Manual, null, ManualPage: 3));
        items.Add(new(FeatureSearch.Index("插件推荐", "使用说明", "订阅 DR Daily Routines 兼容公告"), Page.Manual, null, ManualPage: 4));
        foreach (var (page, _, _, title, subtitle) in Navigation)
            items.Add(new(FeatureSearch.Index(title, "主菜单", subtitle), page, null));
        foreach (var topic in Topics)
        {
            var page = MaintenancePanel.PageFor(topic);
            var job = MaintenancePanel.JobFor(topic);
            var path = Navigation[(int)page].Name;
            if (page == Page.Tactics && MaintenancePanel.TacticalPath(topic) is { } tab) path += " › " + tab;
            if (job != 0) path += " › " + MaintenancePanel.PvpJobName(job);
            if (topic == ToolboxHelp.Appearance || topic == ToolboxHelp.MouseClickThrough) path = "界面设置";
            if (topic == ToolboxHelp.SearchGuide || topic == ToolboxHelp.FavoritesGuide || topic == ToolboxHelp.QuickPanel ||
                topic == ToolboxHelp.CopyToggle || topic == ToolboxHelp.PvpRotation) path = "快捷操作";
            var keys = string.Join(" ", JobAliases(job), Aliases(topic), PreviousTitle(topic), topic.Purpose, topic.Scope,
                string.Join(" ", topic.Commands ?? []), string.Join(" ", topic.Steps));
            items.Add(new(FeatureSearch.Index(topic.Title, path, keys), page, topic));
        }

        foreach (var job in PvpRadarRange.Jobs)
        {
            var name = MaintenancePanel.PvpJobName(job);
            var alias = JobAliases(job);
            var strategy = MaintenancePanel.SpecialJob(job) ? "职业专属策略" : "通用策略";
            items.Add(new(FeatureSearch.Index(name, "职业与技能 › " + strategy, alias + " 自动循环"), Page.Jobs,
                ToolboxHelp.JobPreview, job));
            items.Add(new(FeatureSearch.Index(name + " · 射程", "战术与地图 › 射程设置", alias + " 雷达 攻击距离"),
                Page.Tactics, ToolboxHelp.RadarRangeHelp["射程职业"], job));
            items.Add(new(FeatureSearch.Index(name + " · 极限技充能音效", "战术与地图 › 提示音", alias + " LB 满槽 大招"),
                Page.Tactics, ToolboxHelp.LimitSoundHelp["启用"], job));
            items.Add(new(FeatureSearch.Index(name + " · 极限技使用音效", "战术与地图 › 提示音", alias + " LB 施放 释放 大招"),
                Page.Tactics, ToolboxHelp.LimitSoundHelp["使用"], job));
        }
        return items.ToArray();
    }

    private void RefreshSearch()
    {
        var key = view == View.Favorites ? null : search;
        var favorites = key == null ? preferences.Current.FavoriteTools : null;
        if (lastQuery == key && ReferenceEquals(lastFavorites, favorites)) return;
        matches = key == null
            ? Catalog.Value.Where(r => r.Topic != null && r.Job == 0 && IsFavorite(favorites, r.Topic)).ToArray()
            : Catalog.Value.Select(r => (Route: r, Score: FeatureSearch.Score(r.Index, key)))
                .Where(r => r.Score >= 0).OrderByDescending(r => r.Score).Select(r => r.Route).ToArray();
        results = matches.Where(r => r.Topic != null).Select(r => r.Topic!).Distinct().ToArray();
        lastQuery = key;
        lastFavorites = favorites;
        resetSearchScroll = true;
    }

    private void OpenResult(int index)
    {
        if ((uint)index >= (uint)matches.Length) return;
        var previous = search;
        var result = matches[index];
        if (result.ManualPage >= 0) OpenManual(result.ManualPage);
        else if (result.Topic is { } topic)
        {
            Visit(topic);
            if (result.Job != 0) MaintenancePanel.PreviewSearchJob(topic, result.Job, combat.CurrentJob);
        }
        else SelectPage(result.Page);
        if (!focusSearch && !string.IsNullOrWhiteSpace(previous))
            returnQuery = previous;
        scrollToStart = true;
    }

    private void DrawResults()
    {
        RefreshSearch();
        if (resetSearchScroll) { ImGui.SetScrollY(0); resetSearchScroll = false; }
        ImGui.TextDisabled($"{matches.Length} 项  ·  点击标题跳转" + (view == View.Favorites ? "" : "，回车打开首项"));
        ToolboxHelp.Inline(view == View.Favorites ? ToolboxHelp.FavoritesGuide : ToolboxHelp.SearchGuide);
        if (matches.Length == 0)
            ImGui.TextWrapped(view == View.Favorites ? "点击选项旁的「?」，在说明中收藏常用功能。" :
                "没有匹配项。可试试「机工 野火」「贤者 射程」或命令。");
        for (var i = 0; i < matches.Length; i++)
        {
            var row = matches[i];
            ImGui.PushID(i);
            try
            {
                ImGui.Separator();
                if (ImGui.Selectable(row.Title)) { OpenResult(i); return; }
                if (ImGui.IsItemHovered() && ImGui.CalcTextSize(row.Title).X > ImGui.GetContentRegionAvail().X)
                    ImGui.SetTooltip(row.Title);
                ImGui.TextDisabled(row.Path);
                if (row.Topic is not { } topic) continue;
                ToolboxHelp.Inline(topic);
                if (row.Job == 0)
                {
                    ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 6);
                    DrawFavorite(topic);
                }
            }
            finally { ImGui.PopID(); }
        }
    }
}
