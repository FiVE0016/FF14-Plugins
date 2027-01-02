namespace LocalToolkit;

internal static class PvpTargetPolicy
{
    internal const uint Den = 250, Dummy = 541, SingleTarget = 1_000_000;

    // A real hostile skill to validate reach for a self buff / point-blank AoE.
    // A missing or paused Wrath recommendation must never start a rotation.
    internal static uint BasicAttack(uint jobId) => jobId switch
    {
        19 => 29058, 21 => 29074, 32 => 29085, 37 => 29098,
        24 => 29223, 28 => 29231, 33 => 29242, 40 => 29256,
        20 => 29475, 22 => 29486, 30 => 29500, 34 => 29523, 39 => 29538, 41 => 39157,
        23 => 29391, 31 => 29402, 38 => 29416,
        25 => 29649, 27 => 29664, 35 => 41486, 42 => 39191,
        _ => 0,
    };

    internal const string StartMacro = "/dredgen start";
    internal const string StopHint = "可关闭自动循环总开关或输入 /dredgen stop 停止";

    internal static bool Preferred(bool enabled, ulong visible, ulong candidate) =>
        enabled && visible is not (0 or 0xE0000000) && visible == candidate;

    internal static bool CoversSelected(uint id, bool ground, int range, int radius, float distance,
        float ownRadius, float otherRadius, float lateral)
    {
        if (!float.IsFinite(distance) || distance < 0) return false;
        if (id == 29097 && (!float.IsFinite(lateral) || MathF.Abs(lateral) > 1 + otherRadius)) return false;
        if (ground && range > 0) return distance <= range + ownRadius + otherRadius;
        return radius > 0 ? distance <= radius + otherRadius :
            distance <= (id == 29662 ? 25 : 0) + ownRadius + otherRadius;
    }

    internal static bool DeferManualPause(uint button, bool targeting, ulong visible, ulong target) =>
        targeting && button == SingleTarget && visible == 0 && target is 0 or 0xE0000000;

    // Login defaults are independent of subsequent PvP scene transitions.
    internal static bool SessionEnabled(bool wasLoggedIn, bool loggedIn, bool startEnabled, bool current) =>
        loggedIn && (wasLoggedIn ? current : startEnabled);

    internal enum SessionAction { Usage, Status, Start, Stop, StopHint }
    internal static SessionAction SessionCommand(string argument, bool held) => argument.Trim().ToLowerInvariant() switch
    {
        "stop" => SessionAction.Stop,
        "toggle" or "off" when held => SessionAction.StopHint,
        "start" or "on" or "toggle" => SessionAction.Start,
        "" or "status" or "off" => SessionAction.Status,
        _ => SessionAction.Usage,
    };

    internal static bool MayRotate(bool enabled, bool pvp, uint territory, bool practice, bool drawn,
        bool casting, bool queued, bool locked, bool guarding, bool manual, bool whileSheathed = false,
        PvpDuel duel = default) =>
        enabled && pvp && territory != 0 && (territory != Den || (duel.BlocksPractice ? duel.CanFight : practice)) &&
        (drawn || whileSheathed) &&
        !casting && !queued && !locked && !guarding && !manual;

    internal static bool Eligible(uint territory, bool player, uint npcName, uint entity = 0, PvpDuel duel = default)
    {
        if (territory != Den) return territory != 0 && player;
        if (duel.BlocksPractice) return player && duel.Allows(entity);
        return !player && npcName == Dummy;
    }

    internal static bool IsMonkStep(uint action) => action is
        29475 or 29476 or 29477 or 41444 or 41445 or 41446 or 29478;

    // WAR's individual actions are not a transforming combo button. Resolve
    // route 51 from the client's live combo, including manual steps and expiry.
    internal static uint WarriorStep(uint previous, float remaining, bool innerRelease) =>
        innerRelease ? 29078u : !float.IsFinite(remaining) || remaining <= 0 ? 29074u :
        previous switch { 29074 => 29075u, 29075 => 29076u, _ => 29074u };

    // Never spend a movement action via the rotation. The limit break and
    // equipped role skill each have their own checks outside the combo.
    internal static bool WarriorNeedsStep(uint job, uint recommendation, bool automatic) =>
        automatic && job == 21 && recommendation is 29079 or 29084 or 29083 or 43244;

    // These enabled presets can hold the ST button indefinitely. Keep LB,
    // Thunderclap and Riddle of Earth manual while continuing normal attacks.
    internal static bool UseNormalAttack(uint job, uint recommendation) =>
        (job == 20 && recommendation is 29482 or 29483 or 29484 or 29485) ||
        (job == 31 && recommendation == 29415);

    // Never turn a heal, mobility tool or LB into an automatic hostile action.
    // Only offensive setup and point-blank actions need a self target.
    internal static bool OffensiveSelf(uint action) => action is
        29080 or 29082 or 29736 or 41433 or 29095 or 41438 or 41511 or 29253 or 29258 or
        29481 or 29496 or 29507 or 29511 or 29526 or 29527 or 29528 or 29536 or
        39189 or 29414 or 29422 or 29657 or 41494 or 39213 or 41476 or 41478 ||
        WrathSelfButton(action) != 0;

    // Extra Wrath recommendations are automatic only. Manual buttons keep
    // their original route, including Wrath's own handling of friendly targets.
    internal static bool AllowSelfRecommendation(uint action, bool automatic) =>
        OffensiveSelf(action) && (automatic || WrathSelfButton(action) == 0 && action is not (41476 or 41478));

    internal static uint WrathSelfButton(uint action) => action switch
    {
        29236 => 29236, 41442 => 29106, 39186 => 39185,
        >= 39200 and <= 39203 => 39204, 39214 => 39213,
        _ => 0,
    };

    internal static bool WrathSelfReady(uint action, uint native, ReadOnlySpan<uint> own,
        bool stationary, bool instant) => native == action && action switch
    {
        29236 => !own.Contains(3093u) && !own.Contains(3094u),
        41442 => own.Contains(4293u),
        39186 => own.Contains(4096u),
        >= 39200 and <= 39203 => own.Contains(4124u + (action - 39200u)) &&
            (stationary || instant && own.Contains(4324u)),
        39214 => !stationary && own.Contains(4102u),
        _ => false,
    };

    // Expedient's radius describes its party buff. Only the two direct
    // attacks require an enemy inside the actual circle around the player.
    internal static float WrathSelfRadius(uint action, float radius, bool practice, ReadOnlySpan<uint> own) =>
        action switch
        {
            39186 when practice && own.Contains(4098u) => 15,
            39186 or 41442 => radius,
            _ => 0,
        };

    internal static double EffectiveHp(uint hp, uint maxHp, int shieldPercent, double damageTaken)
    {
        if (hp == 0 || maxHp == 0 || !double.IsFinite(damageTaken) || damageTaken <= 0)
            return double.PositiveInfinity;
        return (hp + maxHp * (Math.Max(0, shieldPercent) / 100.0)) / damageTaken;
    }

    // Eligibility (hostility, sight, immunities and the current action's reach)
    // is still checked independently. A cached cast ID can outlive IsCasting.
    internal static bool ActiveElixir(bool casting, uint type, uint action, float elapsed, float total) =>
        casting && type == 1 && action == PvpAbilityPolicy.Elixir &&
        elapsed >= 0 && elapsed < total && float.IsFinite(total);

    // A drinker is observable even when no attack currently has line of sight.
    // Stay with an active pursuit through occlusion. A deliberately selected
    // second drinker can replace it. Rank fresh ties by visibility and distance.
    internal static bool PreferDrinker(ulong id, float edge, bool clear, ulong selected, ulong tracked,
        ulong best, float bestEdge, bool bestClear)
    {
        if (id is 0 or 0xE0000000 || !(edge is >= 0 and <= 40)) return false;
        if (best == 0) return true;
        if ((id == selected) != (best == selected)) return id == selected;
        if ((id == tracked) != (best == tracked)) return id == tracked;
        if (clear != bestClear) return clear;
        return edge != bestEdge ? edge < bestEdge : id < best;
    }

    internal static bool PursuitEmergency(bool critical, bool burst, bool focused, int hp, PvpDashSettings settings) =>
        critical || hp <= settings.DangerHp && (burst || focused && settings.EscapeFocus);

    // Only for an active drinker. Prefer the player's measured request-to-hit data.
    // The Viper fallbacks are approximate acknowledgement-to-effect medians plus
    // a request margin. Without samples the usual guard estimate ties all three.
    internal static int PursuitImpact(uint action, int observed, int normal, int cast)
    {
        var fallback = action switch
        {
            39166 => 1050,
            39167 => 1360,
            39168 => 740,
            39177 => 480,
            _ => normal,
        };
        return Math.Max(cast, observed > 0 ? observed : fallback);
    }

    internal static bool PursuitCanMove(bool clear, bool inReach, float edge, float secondsLeft, bool bound,
        bool holdPosition) => !bound && !holdPosition && edge is > 0 and <= 40 &&
        secondsLeft > .35f && float.IsFinite(secondsLeft) && !(clear && inReach);

    // Run complete direct-attack passes before comparing individual buttons.
    // A short-range button on a drinker must not consume a ready ranged shot
    // at the selected enemy. Every pass still validates the actual action.
    internal enum AttackPass : byte { Normal, Selected, Elixir }

    internal static ReadOnlySpan<AttackPass> DirectPasses(bool hasSelection, bool hasElixir) =>
        !hasElixir ? [] : hasSelection ? [AttackPass.Selected, AttackPass.Elixir] : [AttackPass.Elixir];

    internal static int CombatPriority(bool selected, bool elixir) => selected ? 2 : elixir ? 1 : 0;

    // Re-rank only verified choices. If pruning could hide a better baseline,
    // stay silent rather than spending another native LOS probe for diagnostics.
    internal struct ThreatAudit
    {
        private Rank baseline;
        private bool incomplete;
        internal uint BaselineJob { get; private set; }
        internal void Consider(in Rank candidate, uint job, bool preferCurrent, bool verified)
        {
            if (incomplete) return;
            var plain = candidate with { Threat = 0 };
            if (!plain.BetterThan(baseline with { Threat = 0 }, preferCurrent)) return;
            if (!verified) { incomplete = true; return; }
            baseline = candidate;
            BaselineJob = job;
        }

        internal bool Changed(in Rank winner, bool preferCurrent) =>
            !incomplete && baseline.Id != 0 && baseline.Id != winner.Id && winner.Threat > baseline.Threat &&
            winner.BetterThan(baseline, preferCurrent) &&
            (baseline with { Threat = 0 }).BetterThan(winner with { Threat = 0 }, preferCurrent);
        internal Rank Baseline => baseline;
    }

    internal readonly record struct Rank(double Hp, bool Current, float Distance, ulong Id, int Focus = 0,
        bool Leaving = false, int Coverage = 0, bool Lethal = false, int Window = 0, int LimitPriority = 0,
        int GuardWindow = 0, bool Elixir = false, bool CoverRisk = false, bool Late = false, int Cluster = 0,
        int RiflePriority = 0, int Team = 0, int Opening = 0, int Follow = 0)
    {
        internal int Threat { get; init; }
        internal int Pressure { get; private init; }
        internal bool Elevated { get; private init; }
        private bool Contact { get; init; }

        // Native reach is still determined for the real action on the flat
        // search radius. Height changes preference, never eligibility.
        internal Rank AttackProfile(float height, float spaceEdge, uint maxHp, bool execute)
        {
            var elevated = MathF.Abs(height) > 3 && spaceEdge > 3;
            return this with
            {
                Elevated = elevated,
                Contact = !elevated && spaceEdge <= 3,
                // Hp already includes shields and active damage mitigation.
                // A low-health band is not proof that a given action kills.
                Pressure = !execute || maxHp == 0 || Hp <= 0 ? 0 :
                    Hp <= maxHp * .25 ? 2 : Hp <= maxHp * .40 ? 1 : 0,
            };
        }

        private int Priority(bool preferCurrent) => CombatPriority(preferCurrent && Current, Elixir);

        // A turn may preempt a ready shot only for a strictly higher priority.
        // Only candidates that passed the facing and visibility checks reach here.
        internal bool PreferTurnOver(Rank ready, bool preferCurrent) =>
            Id != 0 && (ready.Id == 0 || Priority(preferCurrent) > ready.Priority(preferCurrent) ||
                Contact && ready.Elevated && !ready.Lethal && BetterThan(ready, preferCurrent));

        internal bool CanStopAtSelected(bool preferCurrent) => preferCurrent && Current;

        internal bool BetterTurnThan(Rank previous, bool preferCurrent, uint code, bool directional,
            float reach, float dot) => PvpAbilityPolicy.MayFace(code, directional, Distance, reach, dot) &&
            BetterThan(previous, preferCurrent);

        internal bool BetterThan(Rank other, bool preferCurrent)
        {
            if (!double.IsFinite(Hp) || !float.IsFinite(Distance)) return false;
            if (other.Id == 0) return true;
            var priority = Priority(preferCurrent);
            var previous = other.Priority(preferCurrent);
            if (priority != previous) return priority > previous;
            if (LimitPriority != other.LimitPriority) return LimitPriority > other.LimitPriority;
            if (CoverRisk != other.CoverRisk) return !CoverRisk;
            if (Late != other.Late) return !Late;
            if (Lethal != other.Lethal) return Lethal;
            if (Elevated != other.Elevated) return !Elevated;
            if (Pressure != other.Pressure) return Pressure > other.Pressure;
            if (RiflePriority != other.RiflePriority) return RiflePriority > other.RiflePriority;
            if (Cluster != other.Cluster) return Cluster > other.Cluster;
            if (Follow >= 2 || other.Follow >= 2)
            {
                if (Follow != other.Follow) return Follow > other.Follow;
            }
            if (Team != other.Team) return Team > other.Team;
            if (Focus != other.Focus) return Focus > other.Focus;
            if (Leaving != other.Leaving) return !Leaving;
            if (Coverage != other.Coverage) return Coverage > other.Coverage;
            if (Threat != other.Threat && Math.Floor(Hp / 6000) == Math.Floor(other.Hp / 6000))
                return Threat > other.Threat;
            if (Opening != other.Opening && Math.Floor(Hp / 10000) == Math.Floor(other.Hp / 10000))
                return Opening > other.Opening;
            if (Follow != other.Follow && Math.Floor(Hp / 6000) == Math.Floor(other.Hp / 6000))
                return Follow > other.Follow;
            if (GuardWindow != other.GuardWindow && Math.Floor(Hp / 10000) == Math.Floor(other.Hp / 10000))
                return GuardWindow > other.GuardWindow;
            // A short opening is only a tiebreaker among similarly injured targets.
            if (Window != other.Window && Math.Floor(Hp / 10000) == Math.Floor(other.Hp / 10000))
                return Window > other.Window;
            if (Hp != other.Hp) return Hp < other.Hp;
            if (Current != other.Current) return Current;
            return Distance != other.Distance ? Distance < other.Distance : Id < other.Id;
        }
    }
}
