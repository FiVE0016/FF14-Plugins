using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private const uint MountRoulette = 9;
    private const ulong NoMountTarget = 0xE0000000;
    // Keep the old preference keys, including the player's preferred mount.
    // The territory sheet determines map support. GetActionStatus below also
    // checks restrictions specific to the current phase, player and mount.
    private bool MountMap => statsOwner != 0 && statsZone == client.TerritoryType &&
        data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(statsZone)
            is { IsPvpZone: true, Mount: true };
    private bool AutoMount => PvpMountWindow.Enabled(RotationEnabled, Preferences.Current.PvpSealRockMount,
        client.IsPvPExcludingDen, MountMap, completed);

    internal uint RiddenMount => objects.LocalPlayer is { Address: not 0 } player
        ? ((Character*)player.Address)->Mount.MountId : 0u;

    internal string PreferredMountName => Preferences.Current.PvpSealRockMountId is > 0 and var id
        ? data.GetExcelSheet<Lumina.Excel.Sheets.Mount>().GetRowOrDefault(id)?.Singular.ExtractText(useSoftHyphen: false) ?? "随机坐骑"
        : "随机坐骑";

    private bool Mounting => condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71];

    private bool WaitingForMount(long now)
    {
        var protectedRide = ProtectRide && ride.Protected;
        if (!protectedRide && !MountMap) return false;
        var travel = diagnostics.Mount;
        var mounted = condition[ConditionFlag.Mounted] || RiddenMount != 0;
        if (!ProtectRide) travel.Observe(now, mounted, objects.LocalPlayer?.CurrentHp ?? 0);
        if (!Driving || !protectedRide && !AutoMount) return false;
        if (protectedRide || mounted || Mounting || travel.Pending)
        {
            ResetMachinist();
            burst.Reset();
            sprintWindow.Clear();
            restWindow.Reset();
            state = protectedRide ? $"{PvpMountProtection.Describe(ride.Current)}，自动技能暂停。" :
                mounted ? "骑乘中，下坐骑后自动继续。" : "等待上坐骑。";
            diagnostics.Wait(mounted || ride.Riding ? RotationCheck.Mounted : RotationCheck.Casting);
            return true;
        }
        return false;
    }

    private static float EnemyCheckRadius(Configuration cfg, uint job, int basicRange, bool forMount, float measured)
    {
        var d = cfg.PvpDistances;
        return forMount ? cfg.ResolveDistance(d.MountMode, d.Mount, job, basicRange, measured)
            : cfg.ResolveDistance(d.ResourceMode, d.Resource, job, basicRange, measured);
    }

    // Check hostile target eligibility, not whether a particular GCD could
    // land from here. The user-selected mount radius can exceed skill range.
    private static bool CanDamageResource(uint basic, IPlayerCharacter player, IBattleNpc npc)
    {
        if (!ActionManager.CanUseActionOnTarget(basic, (GameObject*)npc.Address)) return false;
        Span<uint> target = stackalloc uint[64], self = stackalloc uint[64];
        return PvpMitigation.DamageTaken(basic, target[..CopyStatuses(npc, target)],
            self[..CopyStatuses(player, self)]) > 0;
    }

    // Resource attacks check only for players. Mounting also checks live
    // resources, regardless of manual selection or automatic resource attacks.
    private bool AreaClear(IPlayerCharacter player, bool forMount)
    {
        if (ActionManager.MemberFunctionPointers.ClassifyTarget == null) return false;
        var job = player.ClassJob.RowId;
        var radius = EnemyCheckRadius(Preferences.Current, job, RadarBasicRange(job), forMount, MeasuredMinimapRange);
        var origin = player.Position;
        var zone = statsZone;
        var checkResources = forMount && PvpResourcePolicy.Zone(zone);
        var basic = checkResources ? PvpTargetPolicy.BasicAttack(job) : 0u;
        if (checkResources && (basic == 0 || ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null))
            return false;
        var resourceNearby = false;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (checkResources && !resourceNearby && obj is IBattleNpc npc && ActiveResource(zone, npc) &&
                PvpMountWindow.InsideRadius(origin, npc.Position, radius) && CanDamageResource(basic, player, npc))
                resourceNearby = true;

            // Give enemies priority in the summary, independent of table order.
            if (obj is not IPlayerCharacter { Address: not 0, IsDead: false, CurrentHp: > 0 } other ||
                other.EntityId is 0 or 0xE0000000 || other.EntityId == player.EntityId ||
                !PvpMountWindow.InsideRadius(origin, other.Position, radius)) continue;
            if (ActionManager.ClassifyTarget((Character*)other.Address) != ActionManager.TargetCategory.Enemy)
                continue;
            if (forMount) diagnostics.Mount.HoldForEnemy(radius);
            return false;
        }
        if (resourceNearby) diagnostics.Mount.HoldForResource(radius);
        return !resourceNearby;
    }

    // Reached after higher-priority actions. Stationary and moving players
    // share the same area scan, independent of the lingering combat flag.
    private bool TryPvpMount(ActionManager* manager, IPlayerCharacter player, long now)
    {
        if (!AutoMount || statsOwner != player.EntityId) return false;
        var travel = diagnostics.Mount;
        if (!travel.CanRequest(now, Mounting ||
                condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Jumping] ||
                condition[ConditionFlag.Jumping61] || condition[ConditionFlag.Occupied] ||
                condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent] ||
                condition[ConditionFlag.Occupied39] || condition[ConditionFlag.LoggingOut]) ||
            player.StatusList.Any(s => s.StatusId is 1778 or 1945 or 3620)) return false;

        var id = Preferences.Current.PvpSealRockMountId;
        var type = ActionType.Mount;
        if (id == 0 || PlayerState.Addresses.Instance.Value == 0 || PlayerState.Instance() == null ||
            PlayerState.MemberFunctionPointers.IsMountUnlocked == null ||
            data.GetExcelSheet<Lumina.Excel.Sheets.Mount>().GetRowOrDefault(id) == null ||
            !PlayerState.Instance()->IsMountUnlocked(id))
        {
            id = MountRoulette;
            type = ActionType.GeneralAction;
        }
        if (manager->GetActionStatus(type, id, NoMountTarget) != 0) return false;
        if (!InPvp() || RiddenMount != 0 || manager->ActionQueued || condition[ConditionFlag.Casting] ||
            player.IsCasting || player.IsDead || player.CurrentHp == 0 ||
            manager->AnimationLock > 0 || manager->AreaTargetingActionId != 0 ||
            hasSoftTarget() || now < holdUntil || !AreaClear(player, forMount: true)) return false;

        if (!TravelAllowsSubmission(manager, id, mounting: true)) return true;
        submitting = true;
        try
        {
            var accepted = SendRotationAction(manager, type, id, NoMountTarget);
            if (ProtectRide) ride.Request(now, false, accepted);
            travel.Submitted(now, accepted);
            statsDirty = true;
            restWindow.Reset();
            sprintWindow.Clear();
            state = accepted ? "已提交骑乘，等待确认。" : "骑乘未受理，稍后重试。";
#if JOURNAL
            JournalNotice("自动骑乘",accepted ? "本地受理，等待骑乘" : "本地未受理");
#endif
            return true;
        }
        finally { submitting = false; }
    }
}
