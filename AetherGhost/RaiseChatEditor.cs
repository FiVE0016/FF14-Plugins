using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed class RaiseChatEditor
{
    private uint job;
    private readonly Dictionary<uint, string> drafts = [];
    private static readonly RaiseChannel[] Channels = [RaiseChannel.Off, RaiseChannel.Party, RaiseChannel.Alliance, RaiseChannel.Say];

    internal void Draw(RaiseCoordinator manager)
    {
        var c = manager.Config;
        var enabled = c.RaiseChatEnabled;
        if (ToolboxUi.Toggle("复活队友时自动发言", ref enabled)) manager.Change(x => x.RaiseChatEnabled = enabled);
        ToolboxHelp.Inline(ToolboxHelp.RaiseChatEnabled);
        if (enabled) ImGui.TextWrapped(manager.Announcements?.Status ?? "动作回执接口不可用，不会发言。");
        if (ToolboxUi.Jump?.Topic == ToolboxHelp.RaiseChatOptions)
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        if (!ImGui.TreeNode("发言内容与频道")) return;
        try
        {
            ImGui.TextColored(ToolboxUi.Accent, "发言频道");
            ToolboxHelp.Inline(ToolboxHelp.RaiseChatOptions);
            Channel(manager, "24 人本", c.RaiseChatAllianceChannel, static (x, v) => x.RaiseChatAllianceChannel = v);
            Channel(manager, "小队本", c.RaiseChatPartyChannel, static (x, v) => x.RaiseChatPartyChannel = v);
            Channel(manager, "副本外", c.RaiseChatOutsideChannel, static (x, v) => x.RaiseChatOutsideChannel = v);
            if (c.RaiseChatAllianceChannel == RaiseChannel.Say || c.RaiseChatPartyChannel == RaiseChannel.Say ||
                c.RaiseChatOutsideChannel == RaiseChannel.Say)
                ImGui.TextWrapped("「说话」会公开给附近玩家。");
            ImGui.TextWrapped("只在本人给队友发出复活邀请后提交。没有所选频道时跳过。");
            ImGui.Separator();

            var f = ImGui.GetFontSize();
            ImGui.TextColored(ToolboxUi.Accent, "发言内容");
            ImGui.SetNextItemWidth(Math.Min(f * 17, ImGui.GetContentRegionAvail().X));
            if (ImGui.BeginCombo("##chatJob", Label(c, job), ImGuiComboFlags.HeightLarge))
            {
                try
                {
                    if (ImGui.Selectable("统一设置", job == 0)) job = 0;
                    foreach (var id in RaiseChat.Jobs)
                        if (ImGui.Selectable(Label(c, id), job == id)) job = id;
                }
                finally { ImGui.EndCombo(); }
            }
            var saved = job == 0 ? RaiseChat.Template(c, 0) : c.RaiseChatByJob?.GetValueOrDefault(job) ?? "";
            var edit = drafts.GetValueOrDefault(job, saved);
            ImGui.PushID((int)job);
            try
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##raiseText", job == 0 ? "输入统一内容" : "留空继承统一内容", ref edit, 501))
                    drafts[job] = edit;
            }
            finally { ImGui.PopID(); }
            ImGui.TextWrapped("可用 {目标}、{自己}、{职业}、{技能}。编辑后点「保存内容」生效。");

            var example = job == 0 ? 40u : job;
            var preview = RaiseChat.Format(string.IsNullOrWhiteSpace(edit) ?
                job == 0 ? RaiseChat.DefaultText : RaiseChat.Template(c, 0) : edit, example, "小队成员", "我");
            if (preview != null)
            {
                ImGui.TextDisabled(job == 0 ? "本地预览 · 以贤者为例" : "本地预览");
                ImGui.PushTextWrapPos(0);
                try { ImGui.TextUnformatted(preview); }
                finally { ImGui.PopTextWrapPos(); }
            }
            else ImGui.TextWrapped("请缩短为一行纯文本，检查占位符，勿用命令或游戏宏。");
            ImGui.BeginDisabled(preview == null || edit == saved);
            try
            {
                if (ImGui.SmallButton("保存内容")) Save(manager, edit);
            }
            finally { ImGui.EndDisabled(); }
            ToolboxHelp.SameLineIfFits(f * 6);
            if (ImGui.SmallButton(job == 0 ? "恢复默认" : "恢复统一")) Save(manager, "");
            if (drafts.ContainsKey(job))
            {
                ToolboxHelp.SameLineIfFits(f * 6);
                if (ImGui.SmallButton("撤销编辑")) drafts.Remove(job);
            }
        }
        finally { ImGui.TreePop(); }
    }

    private void Save(RaiseCoordinator manager, string text)
    {
        manager.Change(c => RaiseChat.Store(c, job, text));
        if (manager.Error == null) drafts.Remove(job);
    }

    private static string Label(Configuration c, uint job) => job == 0 ? "统一设置" :
        RaiseChat.JobName(job) + (string.IsNullOrWhiteSpace(c.RaiseChatByJob?.GetValueOrDefault(job)) ? " · 继承统一" : " · 单独设置");

    private static void Channel(RaiseCoordinator manager, string label, RaiseChannel current,
        Action<Configuration, RaiseChannel> set)
    {
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetFontSize() * 12, Math.Max(1,
            ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(label).X - ImGui.GetStyle().ItemInnerSpacing.X)));
        if (!ImGui.BeginCombo(label, RaiseChat.ChannelName(current))) return;
        try
        {
            foreach (var choice in Channels)
                if (ImGui.Selectable(RaiseChat.ChannelName(choice), choice == current) && choice != current)
                    manager.Change(c => set(c, choice));
        }
        finally { ImGui.EndCombo(); }
    }
}
