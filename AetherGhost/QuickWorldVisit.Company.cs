using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private CompanyStop company;
    private bool barracks, doorConfirmed;
    private ulong doorInstance;
    private long doorAt, companyRest;

    private void DrawCompany()
    {
        ImGui.TextWrapped("选择主城直达冒险者分队兵营或交军票的人事负责人。只进入所属军团的军营，其他军营停在门口。交军票只带到柜台，不会提交装备。");
        ImGui.TextWrapped("优先使用 SPARROW。寻路失败或不可用时，若费用设置允许，可改用探路者。");
        if (navigation.VisitNotice(panel: true) is { } notice)
            ImGui.TextWrapped($"跨区步行和海都上下层换乘可用 SPARROW。同区也支持 Navex 和 vnavmesh。{notice}");
        var member = player.GrandCompany.RowId;
        foreach (var stop in CompanyStop.All.OrderByDescending(s => s.Company == member))
        {
            ImGui.Separator();
            ImGui.PushID((int)stop.Company);
            try
            {
                var own = stop.Company == member;
                ImGui.TextColored(own ? ToolboxUi.Accent : ImGui.GetStyle().Colors[(int)ImGuiCol.Text],
                    $"{stop.City} · {stop.Name}" + (own ? " · 所属军团" : ""));
                if (ImGui.Button(own ? "冒险者分队兵营" : "冒险者分队兵营门口")) BeginCompany(stop, true);
                if (ImGui.GetContentRegionAvail().X > ImGui.GetFontSize() * 24) ImGui.SameLine();
                if (ImGui.Button("交军票 · 人事负责人")) BeginCompany(stop, false);
            }
            finally { ImGui.PopID(); }
        }
    }

    private void BeginCompany(CompanyStop stop, bool enter)
    {
        if (Active) return;
        company = stop;
        barracks = enter;
        BeginTravel(Trip.Company);
    }

    private void ContinueCompany(long now)
    {
        if (company.Company == 0) { End("未选定军团。"); return; }
        var zone = client.TerritoryType;
        if (barracks && zone == company.Barracks) { Finish($"已进入{company.Name}军营。"); return; }
        if (doorInstance != 0) { PollDoor(now); return; }
        var dest = barracks ? company.Entrance : company.Desk;
        var label = company.Name + (barracks ? "军营入口" : "人事负责人");
        if (transfer is { } direct)
        {
            if (flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || crystals.ConfirmPending) return;
            if (zone == direct.Origin && !sawLoading)
            {
                if (now - requested > 15000) End("未观察到传送完成，未重复提交。");
                return;
            }
            if (zone != company.Zone) { End("抵达区域与目标主城不符。"); return; }
#if JOURNAL
            JourneyJournal.Note("军团传送落点已核实");
#endif
            transfer = null;
            sawLoading = false;
        }
        var snapshot = navigation.Poll(true);
        if (route != null)
        {
            if (!route.IsCompleted)
            {
                if (provider != navigation.VisitProvider || !Owns() || snapshot.Navex.Yield || snapshot.Vnav.Yield || snapshot.Sparrow.Yield)
                    End("原行程已停止或其他导航接管。");
                return;
            }
#if JOURNAL
            JourneyJournal.Note("MTR 军团路线回执", route.IsCompletedSuccessfully ? "核对落点" :
                route.IsCanceled ? "已取消" : "未完成", !route.IsCompletedSuccessfully);
#endif
            if (!route.IsCompletedSuccessfully || zone != company.Zone)
            { End($"没有抵达{label}，已停止本次行程。"); return; }
            route = null;
            provider = null;
            atHub = true;
        }
        if (objects.LocalPlayer is not { } actor) return;
        var local = zone == company.Zone;
        if (local && Vector3.DistanceSquared(actor.Position, dest) <= 12.25f)
        {
            ground?.Release();
            ground = null;
            if (navigation.Poll(true).Yield) { End("其他导航正在工作，未操作军团入口。"); return; }
            if (!barracks)
            {
                if (menu.AtCompany(company, false))
                { Finish($"已到{company.Name}人事负责人交互范围，可在柜台交军票。"); return; }
                if (companyRest == 0) companyRest = now;
                if (now - companyRest < 900) return; // allow the NPC to stream in
                if (!atHub && !gui.GameUiHidden && !flags[ConditionFlag.Occupied] && !actor.IsCasting &&
                    prefs.ManualActions?.Holding != true && Vector3.DistanceSquared(actor.Position, dest) > 1.5f * 1.5f &&
                    TryWaypoint(now, company.Zone, dest, 1.5f, label, company.Hub)) return;
                Finish($"已到{company.Name}柜台附近，未确认人事负责人可交互。");
                return;
            }
            if (player.GrandCompany.RowId != company.Company)
            { Finish($"已到{label}。当前角色不属于该军团，停在门口。"); return; }
            if (companyRest == 0) companyRest = now;
            if (now - companyRest > 7000) { End($"已到{label}，未找到可用入口，请检查军衔和分队解锁进度。"); return; }
            if (now - companyRest >= 600) EnterDoor(now);
            return;
        }
        if (atHub) { End($"路线已结束，未到达{label}交互范围。"); return; }
        if (ground != null)
        {
            if (!local) { End("步行区域已变化。"); return; }
            var result = ground.Poll(now, actor.Position);
            if (result == GroundState.Stopped) { End(ground.Status); return; }
            if (result != GroundState.UseRealm) { Stage(ground.Status); return; }
            ground.Release();
            ground = null;
        }
        else
        {
            if (snapshot.Yield) { End("已有其他导航在工作，未接管。"); return; }
            if (prefs.ManualActions?.Holding == true && now - requested < 3000) return;
            if (flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || gui.GameUiHidden ||
                crystals.ConfirmPending || prefs.ManualActions?.Holding == true)
            { End("请先结束读条、对话或当前操作。"); return; }
            if (TryWaypoint(now, company.Zone, dest, 2.3f, label, company.Hub)) return;
            if (local && snapshot.LocalTravel(Vector3.Distance(actor.Position, dest), navigation.VisitProvider != null)
                is NavigationEngine.Sparrow or NavigationEngine.Navex or NavigationEngine.Vnav)
            {
                ground = new(navigation, dest, null);
#if JOURNAL
                JourneyJournal.Note("军团选路", "本地地面导航");
#endif
                Stage($"步行前往{label}。");
                return;
            }
        }
        if (!local && company.Zone != 128 && navigation.VisitProvider == null &&
            snapshot.Select(NavigationMode.PreferRealm) is NavigationEngine.Navex or NavigationEngine.Vnav)
        {
            var quote = FlagRoute.Direct(crystals.Read(), company.Zone, default, prefs.Current.FlagFare, company.Hub);
            if (quote == null) { End("没有符合费用策略的直达大水晶或可用的跨区步行路线。"); return; }
#if JOURNAL
            JourneyJournal.Note("请求军团传送", $"报价 {quote.Cost} 金币");
#endif
            if (!crystals.TryTeleport(quote, quote.Cost, out var reason)) { End(reason); return; }
            transfer = quote;
#if JOURNAL
            JourneyJournal.Note("军团传送已受理", "等待游戏落点");
#endif
            requested = now;
            nativeTeleport = new(now, client.TerritoryType, visitInputs);
            Stage(reason);
            return;
        }
        LaunchToPoint(company.Zone, dest, label, 2.3f);
    }

    private unsafe void EnterDoor(long now)
    {
        if (flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] || gui.GameUiHidden ||
            crystals.ConfirmPending || Window("SelectString") != null || Window("Talk") != null ||
            objects.LocalPlayer is not { Address: not 0, IsCasting: false } actor) return;
        var map = AgentMap.Instance();
        var fw = EventFramework.Instance();
        var system = TargetSystem.Instance();
        if (map == null || map->IsPlayerMoving || fw == null || system == null ||
            EventFramework.MemberFunctionPointers.CheckInteractRange == null ||
            TargetSystem.MemberFunctionPointers.InteractWithObject == null ||
            data.GetExcelSheet<EObj>().GetRowOrDefault(company.Door)?.Data.RowId != 721221) return;
        foreach (var o in objects)
        {
            if (o.ObjectKind != ObjectKind.EventObj || !o.IsTargetable || o.Address == 0 ||
                !company.CanEnter(player.GrandCompany.RowId, client.TerritoryType, o.BaseId) ||
                Vector3.DistanceSquared(o.Position, company.Entrance) > 9 ||
                o.GameObjectId is 0 or 0xE0000000 or ulong.MaxValue ||
                !fw->CheckInteractRange((NativeObject*)actor.Address, (NativeObject*)o.Address, 1, false)) continue;
            doorInstance = o.GameObjectId;
            doorAt = now;
            Stage($"正在进入{company.Name}军营。");
            system->InteractWithObject((NativeObject*)o.Address, false);
#if JOURNAL
            JourneyJournal.Note("已请求军营入口交互");
#endif
            return;
        }
    }

    private unsafe void PollDoor(long now)
    {
        if (client.TerritoryType != company.Zone || now - doorAt > 20000)
        { End("未确认进入军营，请检查军衔和分队解锁进度。"); return; }
        if (doorConfirmed || now - doorAt < 350 || player.GrandCompany.RowId != company.Company) return;
        var unit = Window("SelectYesno");
        if (!Visible(unit)) return;
        var dialog = (AddonSelectYesno*)unit;
        var fw = EventFramework.Instance();
        if (fw == null || dialog->PromptText == null || dialog->YesButton == null ||
            !dialog->YesButton->IsEnabled || objects.SearchById(doorInstance)?.BaseId != company.Door) return;
        bool Other(ulong id) => id is not (0 or 0xE0000000 or ulong.MaxValue) && id != doorInstance &&
            objects.SearchById(id)?.ObjectKind is ObjectKind.EventNpc or ObjectKind.EventObj;
        var unrelated = Other(fw->SceneGameObjectId.Id) || Other(fw->EventState1.ObjectId.Id) || Other(fw->EventState2.ObjectId.Id);
        if (!CompanyStop.Confirm(NodeText(dialog->PromptText), doorInstance != 0, unrelated)) return;
        doorConfirmed = true;
#if JOURNAL
        JourneyJournal.Note("军营入口确认通过", "请求进入");
#endif
        AtkValue yes = new() { Type = AtkValueType.Int, Int = 0 };
        unit->FireCallback(1, &yes, true);
    }
}
