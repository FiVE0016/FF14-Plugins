using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using B = LocalToolkit.PvpBlackMagePolicy;
using Tactics = LocalToolkit.PvpBlackMageTactics;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly Tactics.Contact[] blackMageContacts = new Tactics.Contact[48];
    private readonly uint[] blackMageOwn = new uint[64];
    private int blackMageCount, blackMageOwnCount;
    private long blackMageScanAt, nextMageLog, nextDrainLog;
    private Tactics.Plan blackMagePlan;

    private void ResetBlackMageTactics()
    {
        blackMageCount = blackMageOwnCount = 0;
        blackMageScanAt = nextMageLog = nextDrainLog = 0;
        blackMagePlan = default;
    }

    // Use ScanField's live opponents once. Never start another object scan per
    // spell or for a pinned target recheck. Final range/LOS remains live.
    private bool BeginBlackMageScan(IPlayerCharacter player, long now)
    {
        var cfg = Preferences.Current;
        if (!AutomaticOffense || !cfg.PvpBlackMageArea && !cfg.PvpBlackMageElements)
        {
            blackMageCount = 0;
            blackMageScanAt = 0;
            return false;
        }
        if (blackMageScanAt != 0 && now - blackMageScanAt is >= 0 and < 120) return false;
        blackMageScanAt = now;
        blackMageCount = 0;
        blackMageOwnCount = CopyStatuses(player, blackMageOwn);
        return true;
    }

    private void BlackMageContact(IPlayerCharacter player, IPlayerCharacter enemy, float edge, long now)
    {
        if (blackMageCount == blackMageContacts.Length) return;
        Span<uint> storage = stackalloc uint[64];
        var target = storage[..CopyEnemyStatuses(enemy, storage)];
        if (!Tactics.Damageable(target, blackMageOwn.AsSpan(0, blackMageOwnCount),
                guardWatch.Pending(enemy.EntityId, now))) return;
        // A secondary victim may lie outside casting range. Never make that
        // victim a legal center. Respect floors and obstruction on both sides.
        var center = edge <= Math.Min(25, RotationRange(25));
        if (!InPvpSight(enemy)) return;
        blackMageContacts[blackMageCount++] = new(enemy.Position, Tactics.Freezable(target), center);
    }

    private Tactics.Group BlackMageGroup(Vector3 position) =>
        Tactics.Count(position, blackMageContacts.AsSpan(0, blackMageCount));

    private void PrepareBlackMage(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        blackMagePlan = default;
        if (!AutomaticOffense || f.AttackTarget is not { } nearest || f.Gcd > 0) return;
        var cfg = Preferences.Current;
        var player = f.Player;
        var now = f.Now;
        var preferred = f.SelectedEnemy ?? f.ElixirEnemy;
        var contact = preferred ?? f.AttackOpenTarget ?? nearest;
        var edge = DirectedEdge(player, contact);
        var pinned = preferred != null && edge <= Math.Min(25, RotationRange(25));
        var group = pinned ? BlackMageGroup(contact.Position) : Tactics.Best(blackMageContacts.AsSpan(0, blackMageCount));

        var tracking = limitJob == B.Job && limitDamage.Owner == player.EntityId && limitZone == client.TerritoryType &&
            now - lastLimitSample is >= 0 and <= 300 && player.MaxHp > 0;
        var pending = tracking ? (int)Math.Clamp(limitDamage.Pending(now) * 100L / player.MaxHp, 0L, 100L) : 0;
        var recent = tracking ? (int)(limitSafety.Loss * 100UL / player.MaxHp) : 0;
        var danger = BlackMagePressure(f);
        var charges = BlackMageCharges(manager);
        var drain = cfg.PvpBlackMageDrain ? Tactics.DrainPlan(new(f.Hp, player.CurrentMp, charges,
            player.ShieldPercentage, pending, recent, f.Focused, danger,
            Health(contact) <= 40 || cfg.PvpSmartBurst && HasBurstTarget(f, false))) : Tactics.Drain.Normal;

        var star = self.Contains(4317u);
        var urgent = false;
        if (star)
        {
            foreach (var status in player.StatusList)
                if (status.StatusId == 4317) { urgent = status.RemainingTime <= 5; break; }
        }
        var moving = !SummonerStationary();
        var pressure = f.Focused || ShouldAvoidEngage || pending >= 10 ||
            danger && (recent >= 10 || Awareness.Active && Awareness.Attackers >= 2);
        var chase = edge >= 21 && (sight.OpeningGap(now, player.GameObjectId, contact.GameObjectId,
            player.Position, contact.Position) || UseCastSafety && castSafety.StillMs < 350);
        var choice = cfg.PvpBlackMageElements
            ? Tactics.Element(moving, pressure, chase, group, star, self.Contains(3222u),
                self.Contains(3381u), self.Contains(3382u), urgent)
            : Tactics.Choice.Standard;
        // Never turn a nearly expired or immediately lethal star into a setup GCD.
        var secure = star && cfg.PvpExecute && CanKillWithStar(f, contact, self);
        blackMagePlan = new(choice, drain, group, recent, pending, !urgent && !secure);

        if (drain == Tactics.Drain.Hold && cfg.PvpOffenseDiagnostics && f.Now >= nextDrainLog && edge <= 25)
        {
            nextDrainLog = f.Now + 5000;
            log.Information("[进攻判断] 黑魔保留最后一次异言，体力 {Hp}%，魔力 {Mp}，近期净损失 {Loss}%，待同步 {Pending}%，受集火 {Focus}。可斩杀时复查。",
                f.Hp, player.CurrentMp, recent, pending, f.Focused);
        }
    }

    private bool CanKillWithStar(Field f, IPlayerCharacter contact, ReadOnlySpan<uint> self)
    {
        Span<uint> buf = stackalloc uint[64];
        var statuses = buf[..CopyEnemyStatuses(contact, buf)];
        var taken = PvpMitigation.DamageTaken(B.FlareStar, statuses, self);
        if (taken <= 0) return false;
        var hp = PvpTargetPolicy.EffectiveHp(contact.CurrentHp, contact.MaxHp, contact.ShieldPercentage, taken);
        return CanExecuteAtImpact(contact, f.Now, B.FlareStar, hp, FocusVotes(contact.EntityId, f.Now), self, client.TerritoryType);
    }

    private void TraceBlackMage(Field f, uint id, IBattleChara? enemy, ReadOnlySpan<uint> self)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics ||
            id is not (B.Resonance or B.FlareStar or B.FrostStar or B.Xenoglossy) && f.Now < nextMageLog) return;
        if (id is B.Lethargy or B.FireWreath or B.IceWreath) return;
        nextMageLog = f.Now + 1600;
        var splash = enemy != null && Tactics.HasSplash(id, self.Contains(4315u));
        var group = splash ? BlackMageGroup(enemy!.Position) : default;
        var choice = blackMagePlan.Reason switch
        {
            Tactics.Choice.Moving => "移动瞬发", Tactics.Choice.Pressure => "受压优先冰",
            Tactics.Choice.Chase => "射程边缘追击", Tactics.Choice.FreezeGroup => "准备群体冻结",
            Tactics.Choice.FireFinish => "保留高烈炎", Tactics.Choice.IceFinish => "保留高冰冻",
            _ => "常规顺序"
        };
        var drain = blackMagePlan.Drain switch
        {
            Tactics.Drain.Hold => "保留末次，斩杀例外", Tactics.Drain.Recover => "自救",
            Tactics.Drain.Spend => "充能或集火", _ => "常规判断"
        };
        log.Information("[进攻判断] 黑魔自动提交 {Action}，{Choice}，5 米预计覆盖 {Hits} 人，可冻结估计 {Control}，共鸣 {Resonance}，元素之星 {Star}，异言策略 {Drain}，体力 {Hp}%，近期净损失 {Loss}%，待同步 {Pending}%。确认与伤害另计。",
            id, choice, group.Hits, id == B.FrostStar ? group.Control : 0, self.Contains(3222u),
            self.Contains(4317u), drain, f.Hp, blackMagePlan.RecentLoss, blackMagePlan.Pending);
    }
}
