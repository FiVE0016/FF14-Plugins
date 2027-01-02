using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Skill = Lumina.Excel.Sheets.Action;
using Mch = LocalToolkit.PvpMachinistPolicy;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextRifleLog, nextWildfireLog, nextWildfireChoiceLog;
    private (long At, ulong Owner, ulong Target, uint Zone, uint Sequence, float Edge) rifleWindow;

    // Observe once near the typical cancellation time. The sample does
    // not alter facing, enqueue anything or assume a cast was cancelled.
    private void TraceRifleWindow(IPlayerCharacter player, long now)
    {
        var entry = rifleWindow;
        if (entry.At == 0 || now - entry.At < 900) return;
        rifleWindow = default;
        if (now - entry.At > 1300 || player.GameObjectId != entry.Owner ||
            client.TerritoryType != entry.Zone || !Preferences.Current.PvpOffenseDiagnostics ||
            !AutomaticOffense || !player.IsTargetable || player.IsDead) return;
        var casting = player.IsCasting && player.CastActionId == Mch.Basic;
        if (objects.SearchById(entry.Target) is not IPlayerCharacter { Address: not 0 } enemy ||
            enemy.GameObjectId != entry.Target || enemy.IsDead || !enemy.IsTargetable)
        {
            log.Information("[机工士] 蓄力冲击 #{Sequence}，提交后 {Age} 毫秒，仍在读条 {Casting}，未见可选中的存活目标。",
                entry.Sequence, now - entry.At, casting);
            return;
        }
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(Mch.Basic) is not { } skill) return;
        var check = CheckDirected(player, enemy, skill);
        log.Information("[机工士] 蓄力冲击 #{Sequence}，提交后 {Age} 毫秒，仍在读条 {Casting}，边距 {From:F2} → {To:F2} 米，高差 {Height:F2} 米，原生检查码 {Code}。仅为本地采样，取消与确认另核。",
            entry.Sequence, now - entry.At, casting, entry.Edge, check.Distance.FlatEdge, check.Distance.Height, check.Code);
    }

    private static bool OwnWildfire(uint owner, IBattleChara enemy, out float seconds, out int stacks)
    {
        foreach (var s in enemy.StatusList)
        {
            if (s.StatusId != 1323 || s.SourceId != owner || !(s.RemainingTime > 0)) continue;
            seconds = s.RemainingTime;
            stacks = s.Param & 255;
            return true;
        }
        seconds = 0;
        stacks = 0;
        return false;
    }

    // Reuse the turret's 450ms snapshots. No additional object scans.
    private float RifleSpeed(IPlayerCharacter player, IBattleChara enemy, float edge, long now)
    {
        if (turretOwner != player.GameObjectId || turretZone != client.TerritoryType) return 0;
        var latest = now - turretSample >= 200;
        var samples = latest ? turretLatest : turretPrevious;
        if (!samples.TryGetValue(turretOwner, out var self) ||
            !samples.TryGetValue(enemy.GameObjectId, out var target)) return 0;
        var delta = target - self;
        var previous = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z) -
            player.HitboxRadius - enemy.HitboxRadius;
        return Mch.RifleSpeed(edge, previous, now - (latest ? turretSample : turretPreviousAt));
    }

    // Called only by automatic direct selection. A poor rifle target is
    // still usable when it is the only one, or explicitly selected.
    private bool MachinistCandidate(IPlayerCharacter player, IBattleChara enemy, uint id, float edge,
        long now, bool open, ReadOnlySpan<uint> self, ReadOnlySpan<uint> statuses, ref Rank rank)
    {
        if (id != Mch.Wildfire && !Mch.CanBuild(id)) return true;
        var cfg = Preferences.Current;
        var follow = cfg.PvpMachinistAllAttacks && cfg.PvpMachinistFollow;
        if (id == Mch.Wildfire)
        {
            if (!follow || rank.Elixir || rank.Current && cfg.PvpPreferSelected) return true;
            var speed = RifleSpeed(player, enemy, edge, now);
            if (!Mch.PoorOpening(edge, speed)) return true;
            if (cfg.PvpOffenseDiagnostics && now >= nextWildfireLog)
            {
                nextWildfireLog = now + 2500;
                log.Information("[机工士] 野火暂缓挂标，边距 {Edge:F2} 米，双方拉开速度 {Speed:F2} 米/秒。继续检查其他敌人或技能。", edge, speed);
            }
            return false;
        }

        var risk = false;
        if (id == Mch.Basic && cfg.PvpOffenseRecheck && cfg.PvpMovingSight)
        {
            var speed = edge >= 16 ? RifleSpeed(player, enemy, edge, now) : 0;
            risk = Mch.RifleRisk(edge, speed);
            if (risk && cfg.PvpOffenseDiagnostics && now >= nextRifleLog)
            {
                nextRifleLog = now + 2000;
                log.Information("[机工士] 蓄力冲击候选可能离开射程，边距 {Edge:F2} 米，拉开 {Speed:F2} 米/秒，预计 940 毫秒后 {Future:F2} 米。优先稳定目标，保留单目标及移动施法。",
                    edge, speed, edge + .94f * speed);
            }
        }

        float left = 0;
        var stacks = 0;
        var marked = follow && open && self.Contains(2018u) && statuses.Contains(1323u) &&
            OwnWildfire(player.EntityId, enemy, out left, out stacks);
        var priority = Mch.RiflePriority(id, risk, marked, left, stacks,
            marked && cfg.PvpImpactPrediction ? impactTiming.Typical(id) : 0);
        if (priority != 0)
            rank = rank with { RiflePriority = priority, Lethal = !risk && rank.Lethal };
        return true;
    }

    private void TraceWildfire(long now, uint id, string decision, float seconds, int stacks)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics || now < nextWildfireChoiceLog) return;
        nextWildfireChoiceLog = now + 600;
        log.Information("[机工士] 野火 {Decision}，技能 {Action}，本人标记 {Stacks} 层，剩余 {Seconds:F2} 秒。请求、确认与伤害分别核对。",
            decision, id, stacks, seconds);
    }

    private void TraceMachinistChoice(long at, uint id, uint sequence, ulong victim)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics || !Preferences.Current.PvpMachinistAllAttacks ||
            !AutomaticOffense || id != Mch.Wildfire && !Mch.CanBuild(id) ||
            objects.LocalPlayer is not { Address: not 0 } player || player.ClassJob.RowId != Mch.Job ||
            objects.SearchById(victim) is not IBattleChara { Address: not 0 } enemy) return;
        if (id == Mch.Basic && enemy is IPlayerCharacter)
            rifleWindow = (at, player.GameObjectId, enemy.GameObjectId, client.TerritoryType, sequence,
                DirectedEdge(player, enemy));
        if (!Preferences.Current.PvpMachinistFollow) return;
        if (id == Mch.Wildfire)
        {
            log.Information("[机工士] 野火请求 #{Sequence}，目标边距 {Edge:F2} 米。收到本人标记后再检查跟进。", sequence, DirectedEdge(player, enemy));
            return;
        }
        if (!player.StatusList.Any(s => s.StatusId == 2018)) return;
        if (OwnWildfire(player.EntityId, enemy, out var seconds, out var stacks))
            TraceWildfire(at, id, "对标记目标提交攻击", seconds, stacks);
        else if (at >= nextWildfireChoiceLog)
        {
            nextWildfireChoiceLog = at + 600;
            log.Information("[机工士] 野火期间改打其他目标，技能 {Action}，手选 {Selected}，圣灵药 {Elixir}。",
                id, enemy.GameObjectId == visibleTarget(), DrinkingElixir(enemy));
        }
    }
}
