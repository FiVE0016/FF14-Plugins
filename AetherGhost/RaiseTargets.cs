using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// Resolve at the request and again before dispatch. Never hold a character reference
// across frames or write a visible target, and never pick a replacement on retry.
internal sealed unsafe class RaiseTargets(IClientState client, IObjectTable objects, ITargetManager targets,
    IPartyList party, IDataManager data, ICondition condition)
{
    internal IDalamudPluginInterface? Plugins { get; init; }

    internal static uint ForJob(uint job) => job switch
    {
        6 or 24 => 125,
        26 or 27 or 28 => 173,
        33 => 3603,
        40 => 24287,
        35 => 7523,
        36 => 18317,
        _ => 0,
    };

    private static bool DutyRaise(uint id) => id is 29731 or 29734 or 41634 or 49070;

    internal static bool IsRaise(uint id) =>
        id is 125 or 173 or 3603 or 24287 or 7523 or 18317 || DutyRaise(id);

    // Wrath's Variant Raise preparation is restricted to casters. Variant Raise II
    // has its own short cast; Phantom Chemist and White Mage actions are instant.
    internal static bool CanSwiftcast(uint spell, uint job) => spell == 29731
        ? job is 7 or 25 or 26 or 27 or 35 or 42
        : spell != 0 && ForJob(job) == spell;

    internal bool TryResolve(uint spell, ulong requested, bool manual, out ulong target, out string reason) =>
        TryCheck(spell, requested, manual, out target, out reason, out _, out _);

    // A valid target can coexist with a nonzero status when a GCD is rolling.
    // The caller owns queue timing. Never turn a busy GCD into a target failure.
    internal bool TryCheck(uint spell, ulong requested, bool manual, out ulong target, out string reason,
        out uint status, out bool transient)
    {
        target = 0;
        status = 0;
        transient = false;
        reason = "角色或场景尚未就绪";
        if (!client.IsLoggedIn || client.IsPvP || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.LoggingOut] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.Mounted] ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0 } player) return false;

        reason = "复活技能或职业不匹配";
        if (!IsRaise(spell) || !DutyRaise(spell) && spell != ForJob(player.ClassJob.RowId) ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(spell) is not { IsPvP: false, DeadTargetBehaviour: 1,
                CanTargetParty: true, CanTargetHostile: false, TargetArea: false } skill) return false;
        reason = "复活检查接口未就绪";
        if (ActionManager.Addresses.Instance.Value == 0 ||
            ActionManager.MemberFunctionPointers.GetActionStatus == null ||
            ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null ||
            ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS == null) return false;
        var manager = ActionManager.Instance();
        if (manager == null) return false;
        if (player.Level < skill.ClassJobLevel) { reason = "等级不足"; return false; }
        if (spell == 18317 && !manager->BlueMageActions.Contains(spell))
        {
            reason = "未设置天使低语";
            return false;
        }
        if (DutyRaise(spell) && !DutyEquipped(spell)) { reason = "未设置对应任务技能"; return false; }
        if (skill.PrimaryCostType == 3)
        {
            // Query the actual cost, including Thin Air. Charge-based duty actions do not cost MP.
            if (ActionManager.MemberFunctionPointers.GetActionCost == null) return false;
            var cost = ActionManager.GetActionCost(ActionType.Action, spell, 0, 0, 0, 0);
            if (cost < 0 || player.CurrentMp < cost) { reason = "魔力不足或消耗未知"; return false; }
        }

        if (manual) requested = Mouseover(spell, requested);
        reason = manual ? "未找到可复活的目标" : "原目标已消失";
        var best = int.MaxValue;
        foreach (var ally in Candidates(requested, manual))
        {
            var rank = AllianceSupportPolicy.RaiseOrder(ally.ClassJob.RowId);
            if (rank >= best) continue;
            var failure = CheckRecipient(manager, spell, player, ally, out var code, out var busy);
            if (failure != null)
            {
                if (target == 0) (reason, status, transient) = (failure, code, busy);
                continue;
            }
            (target, status, transient) = (ally.GameObjectId, code, busy);
            best = rank;
            if (best == 0) break;
        }
        if (target == 0) return false;
        reason = transient ? $"等待技能可用（{status}）" : "";
        return true;
    }

    private static bool DutyEquipped(uint spell)
    {
        if (DutyActionManager.MemberFunctionPointers.GetInstanceIfReady == null) return false;
        var manager = DutyActionManager.GetInstanceIfReady();
        if (manager == null) return false;
        for (var i = 0; i < manager->NumValidSlots && i < manager->ActionId.Length; ++i)
            if (manager->ActionActive[i] && manager->ActionId[i] == spell)
                return true;
        return false;
    }

    private static bool HasId(ulong id) => id is not (0 or 0xE0000000 or ulong.MaxValue);

    // Preserve Reborn's UI mouseover preference on an ordinary button press only.
    // A macro's explicit override, a soft selection or a fixed retry takes precedence.
    private ulong Mouseover(uint spell, ulong requested)
    {
        if (Plugins == null || targets.SoftTarget != null ||
            requested != (targets.Target?.GameObjectId ?? 0xE0000000)) return requested;
        try
        {
            var module = PronounModule.Instance();
            if (module == null || module->UiMouseOverTarget == null ||
                objects.CreateObjectReference((nint)module->UiMouseOverTarget) is not
                    IPlayerCharacter { IsDead: true, IsTargetable: true } hovered ||
                !ActionManager.CanUseActionOnTarget(spell, module->UiMouseOverTarget)) return requested;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (BossModRotationBuild.IsReborn(assembly) && BossProvider.IsLoaded(Plugins, assembly) &&
                    assembly.GetType("BossMod.ActionManagerEx")?.GetField("Config") is { IsStatic: true } field &&
                    field.FieldType == assembly.GetType("BossMod.ActionTweaksConfig") &&
                    field.GetValue(null) is { } config &&
                    field.FieldType.GetField("PreferMouseover")?.GetValue(config) is true)
                    return hovered.GameObjectId;
        }
        catch (Exception) { /* Optional provider was unloaded. Keep the original request. */ }
        return requested;
    }

    private IEnumerable<IPlayerCharacter> Candidates(ulong requested, bool manual)
    {
        // An explicitly addressed KO'd player (including a stranger in town) is binding.
        // A missing player is never an invitation to switch to another corpse.
        if (HasId(requested))
        {
            var supplied = objects.SearchById(requested);
            if (supplied == null || supplied.GameObjectId != requested) yield break;
            if (supplied is IPlayerCharacter selected && (!manual || selected.IsDead))
            {
                yield return selected;
                yield break;
            }
        }
        if (!manual) yield break;
        if ((targets.SoftTarget ?? targets.Target) is IPlayerCharacter { IsDead: true } chosen)
        {
            var id = chosen.GameObjectId;
            if (HasId(id) && objects.SearchById(id) is IPlayerCharacter live && live.GameObjectId == id)
                yield return live;
            yield break;
        }

        // Only a fresh manual press can use this fallback. Alliance and external
        // automation supply their own exact recipient and keep their own policy.
        for (var i = 0; i < Math.Min(8, party.Length); ++i)
        {
            if (party[i] is not { } entry || !HasId(entry.EntityId) ||
                objects.SearchByEntityId(entry.EntityId) is not IPlayerCharacter { IsDead: true } ally ||
                ally.EntityId != entry.EntityId) continue;
            yield return ally;
        }
    }

    internal bool InParty(ulong target)
    {
        for (int i = 0; i < Math.Min(8, party.Length); i++)
            if (party[i] is { } row && row.EntityId == target) return true;
        return false;
    }

    internal bool HasPartyKo()
    {
        for (int i = 0; i < Math.Min(8, party.Length); i++)
            if (party[i] is { CurrentHP: 0 } row && HasId(row.EntityId)) return true;
        return false;
    }

    internal ulong PartyTarget(uint spell, bool supportOnly, RaiseFlow flow, long now, out bool transient)
    {
        ulong chosen = 0;
        int best = int.MaxValue;
        transient = false;
        for (int i = 0; i < Math.Min(8, party.Length); ++i)
        {
            if (party[i] is not { CurrentHP: 0 } row || !HasId(row.EntityId) ||
                objects.SearchByEntityId(row.EntityId) is not IPlayerCharacter { IsDead: true } ally ||
                ally.EntityId != row.EntityId || !flow.Eligible(now, ally.GameObjectId) ||
                supportOnly && !RaisePolicy.PartyJob(ally.ClassJob.RowId)) continue;
            var rank = AllianceSupportPolicy.RaiseOrder(ally.ClassJob.RowId);
            if (rank >= best || !TryCheck(spell, ally.GameObjectId, false, out var target, out _, out _, out var busy) ||
                target != ally.GameObjectId) continue;
            (chosen, best, transient) = (target, rank, busy);
            if (best == 0) break;
        }
        return chosen;
    }

    private static string? RecipientBlock(uint self, IPlayerCharacter ally)
    {
        if (ally.Address == 0 || !HasId(ally.GameObjectId) || !HasId(ally.EntityId) ||
            ally.EntityId == self || (ally.StatusFlags & StatusFlags.Hostile) != 0)
            return "不是可复活的友方玩家";
        if (!ally.IsDead || ally.CurrentHp != 0) return "目标并未倒地";
        return ally.IsTargetable ? null : "目标不可选中";
    }

    private string? CheckRecipient(ActionManager* manager, uint spell, IPlayerCharacter player, IPlayerCharacter ally,
        out uint status, out bool transient)
    {
        status = 0;
        transient = false;
        if (RecipientBlock(player.EntityId, ally) is { } invalid) return invalid;
        foreach (var effect in ally.StatusList)
            if (StatusBlock(spell, effect.StatusId) is { } block) return block;
        if (AlreadyCasting(player.EntityId, ally.GameObjectId)) return "已有其他玩家正在复活该目标";

        var recipient = (GameObject*)ally.Address;
        var range = ActionManager.GetActionInRangeOrLoS(spell, (GameObject*)player.Address, recipient);
        if (range != 0) return $"距离或视线检查 · {Explain(range)}";
        if (!ActionManager.CanUseActionOnTarget(spell, recipient)) return "游戏拒绝此技能选中该目标";

        status = manager->GetActionStatus(ActionType.Action, spell, ally.GameObjectId);
        var relaxed = status is 580 or 582
            ? manager->GetActionStatus(ActionType.Action, spell, ally.GameObjectId, false, false) : status;
        var ready = status is not (580 or 582) || spell is not (18317 or 29731 or 41634 or 49070) ||
            OwnCooldownReady(manager, spell);
        return Availability(status, relaxed, ready, out transient);
    }

    private bool AlreadyCasting(uint self, ulong target)
    {
        foreach (var obj in objects.CharacterManagerObjects)
            if (obj is IPlayerCharacter { IsCasting: true, IsDead: false, CastActionType: (byte)ActionType.Action } other &&
                other.EntityId != self && other.CastTargetObjectId == target &&
                // Also notice limited-use field operations casts without ever starting them.
                (IsRaise(other.CastActionId) || other.CastActionId is 12996 or 14481 or 20730 or 22345))
                return true;
        return false;
    }

    private static string? Availability(uint status, uint relaxed, bool ownReady, out bool transient)
    {
        transient = ownReady && status is 580 or 582 && relaxed is 0 or 580 or 582;
        if (relaxed != 0) return Explain(relaxed);
        if (!ownReady) return "复活技能的独立冷却尚未结束";
        if (status != 0 && !transient) return Explain(status);
        return null;
    }

    private static bool OwnCooldownReady(ActionManager* manager, uint spell) => RecastReady(manager, spell, false);

    internal static bool EndingRecast(ActionManager* manager, uint spell) => RecastReady(manager, spell, true);

    private static bool RecastReady(ActionManager* manager, uint spell, bool activeOnly)
    {
        if (ActionManager.MemberFunctionPointers.GetRecastGroup == null ||
            ActionManager.MemberFunctionPointers.GetRecastGroupDetail == null) return false;
        var group = manager->GetRecastGroup((int)ActionType.Action, spell);
        if (group is < 0 or >= 87) return false;
        var recast = manager->GetRecastGroupDetail(group);
        if (recast == null) return false;
        if (!activeOnly) return !recast->IsActive || recast->Total - recast->Elapsed <= .5f;
        return RaisePolicy.EndingRecast(recast->IsActive, recast->Total - recast->Elapsed);
    }

    private static string? StatusBlock(uint spell, uint status) => status switch
    {
        148 or 1140 => "已有复活邀请",
        418 or 2648 => "已在复活过程中",
        4263 => "目标无法复活",
        1755 or 2449 or 3380 or 4262 when spell is not (29734 or 41634 or 49070) => "目标限制复活",
        _ => null,
    };

    private static string Explain(uint status) => $"{RaiseFlow.Reason(status)}（{status}）";
}
