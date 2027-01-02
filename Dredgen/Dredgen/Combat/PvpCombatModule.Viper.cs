using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Vpr = LocalToolkit.PvpViperPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpMeleeRetreat meleeRetreat = new();
    private long fourthUntil, nextViperLog, nextRetreatLog;
    private Vpr.Reason viperAim;
    private uint fourthOwner, fourthZone;

    private bool ViperEnabled(uint job) => job == Vpr.Job && Preferences.Current.PvpViperLimit && AllSkills && AutomaticOffense;

    private bool ViperContinuation(uint job, uint id, ReadOnlySpan<uint> self) =>
        ViperEnabled(job) && Vpr.Follow(id) && self.Contains(Vpr.Reawakened);

    private bool MeleeSamples(IPlayerCharacter player, long now) =>
        limitJob == player.ClassJob.RowId && limitZone == client.TerritoryType && limitMax != 0 &&
        limitMax == player.MaxHp && limitDamage.Owner == player.EntityId && now - lastLimitSample is >= 0 and <= 300;

    private int ViperLimits(ActionManager* manager, Field f, ReadOnlySpan<uint> self, Span<uint> result)
    {
        float seconds = 0;
        foreach (var s in f.Player.StatusList)
            if (s.StatusId == Vpr.Reawakened) { seconds = s.RemainingTime; break; }
        var combo = manager->Combo.Timer > 0 ? manager->Combo.Action : 0u;
        var end = f.Now + (long)(seconds * 1000);
        if (fourthOwner != f.Player.EntityId || fourthZone != client.TerritoryType ||
            f.Now > fourthUntil || end > fourthUntil + 500) fourthUntil = 0;
        if (self.Contains(4093u) || combo == 39172)
            (fourthUntil, fourthOwner, fourthZone) = (end, f.Player.EntityId, client.TerritoryType);
        var pressure = f.Focused || burst.Threatened || MeleeSamples(f.Player, f.Now) &&
            (100L * limitSafety.Loss >= 12L * limitMax || limitDamage.Pending(f.Now) > 0);
        var window = new Vpr.Window(seconds, f.Hp, pressure, f.Distance is >= 3.5f and <= 5f,
            fourthUntil > 0, combo, AdjustJobAction(manager, f.Job, 39157));
        var reason = Vpr.Aim(window);
        var n = Vpr.Order(result, self, window);
        if (Preferences.Current.PvpOffenseDiagnostics && (f.Now >= nextViperLog || reason != viperAim))
        {
            nextViperLog = f.Now + 2000;
            log.Information("[进攻判断] 蝰蛇祖灵降临 {Time:F2} 秒，体力 {Hp}%，近敌 {Distance:F1} 米，受压 {Pressure}，连段 {Combo}，收尾按钮 {Button}，优先候选 {First}，{Reason}。",
                seconds, f.Hp, f.Distance, pressure, combo, AdjustJobAction(manager, f.Job, 39166),
                n == 0 ? 0u : result[0], ViperReason(reason));
        }
        viperAim = reason;
        return n;
    }

    private static string ViperReason(Vpr.Reason reason) => reason switch
    {
        Vpr.Reason.Fourth => "四式后追击收尾",
        Vpr.Reason.Expiring => "祖灵即将结束",
        Vpr.Reason.LosingContact => "剩余机会有限",
        Vpr.Reason.Drain => "优先吸血",
        _ => "衔接祖灵之牙和祖灵之蛇"
    };

    private void TraceViperSubmission(Field f, uint id)
    {
        if (Preferences.Current.PvpOffenseDiagnostics)
            log.Information("[进攻判断] 蝰蛇自动提交 {Action}，{Reason}，体力 {Hp}%。游戏确认与伤害回执另计。",
                id, ViperReason(viperAim), f.Hp);
    }

    private bool MeleeContact(IPlayerCharacter player, ulong visible, ReadOnlySpan<uint> self)
    {
        var basic = PvpTargetPolicy.BasicAttack(player.ClassJob.RowId);
        if (basic == 0) return false;
        Span<uint> buffer = stackalloc uint[64];
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { IsTargetable: true, IsDead: false, CurrentHp: > 0, Address: not 0 } enemy ||
                enemy.EntityId == player.EntityId || !IsDuelOpponent(enemy.EntityId) ||
                !PvpDisplacementPolicy.AllowsTarget(visible, enemy.GameObjectId) ||
                Edge(player, enemy) > Math.Min(5, RotationRange(5)) ||
                !ActionManager.CanUseActionOnTarget(basic, (GameObject*)enemy.Address)) continue;
            var effects = buffer[..CopyEnemyStatuses(enemy, buffer)];
            if (!PvpGuardPolicy.Guarded(effects) && PvpMitigation.DamageTaken(basic, effects, self) > 0 &&
                InPvpSight(enemy)) return true;
        }
        return false;
    }

    private bool KeepMeleeContact(IPlayerCharacter player, uint action, ulong visible, long now,
        ReadOnlySpan<uint> self, PvpDashSettings options, bool retreat)
    {
        if (action is not (39184 or 29513) || !AutomaticOffense || !Preferences.Current.PvpMeleeRetreat) return false;
        var fresh = MeleeSamples(player, now) && Awareness.Active && now - Awareness.SampleTime is >= 0 and <= 300;
        var sample = new PvpMeleeRetreat.Sample(Health(player), options.EscapeLow ? options.EscapeHp : 0,
            fresh, retreat || burst.Threatened || Awareness.ShouldGuard || self.Contains(1344u) || self.Contains(1345u),
            fresh ? (int)(limitSafety.Loss * 100L / limitMax) : 100, fresh ? limitDamage.Pending(now) : 0,
            Awareness.Attackers, Awareness.Targeting, Awareness.Enemies >= Awareness.Allies + 3,
            self.Contains(Vpr.Reawakened) || self.Contains(3192u) || self.Contains(PvpNinjaPolicy.ThreeMudra));
        var contact = PvpMeleeRetreat.Stable(sample) && MeleeContact(player, visible, self);
        var hold = meleeRetreat.Hold(now, player.EntityId, client.TerritoryType, player.ClassJob.RowId, sample, contact);
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextRetreatLog)
        {
            nextRetreatLog = now + 1500;
            log.Information("[进攻判断] 自动撤离 {Action}，{Decision}，体力 {Hp}%，净掉血 {Loss}%，待同步 {Pending}，来袭 {Attackers}，锁定 {Locks}，紧急 {Urgent}，采样有效 {Fresh}，变招中 {Buff}。",
                action, hold ? "保留近身机会" : "保留撤离候选", sample.Hp, sample.LossPercent, sample.Pending,
                sample.Attackers, sample.Locks, sample.Urgent, fresh, sample.Transformed);
        }
        return hold;
    }
}
