namespace LocalToolkit;

// Passive, per-match evidence. A numbered action reply, a damage slot and a
// visible status are separate observations. None is an HP application time.
internal sealed class PvpProtectionLog
{
    [Flags]
    internal enum State : ushort
    {
        None = 0, Guard = 1, WeakGuard = 2, Covered = 4, Hallowed = 8, Phalanx = 16,
        HpFloor = 32, SkyHigh = 64, Sage = 128, SageCountered = 256,
    }

    internal static State Visible(ReadOnlySpan<uint> target, bool pain)
    {
        var mask = State.None;
        foreach (var id in target)
            mask |= id switch
            {
                3054 => State.Guard, 3673 => State.WeakGuard, 1301 => State.Covered,
                1302 => State.Hallowed, 3210 => State.Phalanx, 3039 => State.HpFloor,
                3180 => State.SkyHigh, 3119 => pain ? State.SageCountered : State.Sage,
                _ => State.None,
            };
        return mask;
    }

    internal static bool Defensive(uint action) =>
        PvpGuardWatch.IsGuard(action) || action is 29069 or 29097 or 29497 or 29266 or 29267;

    // CN Action/ActionTransient. For these self-centred attacks the tracked
    // enemy is a reference. Neither the caster's shield nor another enemy's
    // splash can stand in for an actual effect on that reference.
    internal static bool ReferenceEnemy(uint action) => action is
        29736 or 41433 or 29499 or 29657 or 41438 or 29253 or 29527 or 29528;

    // A direct action can be ineligible for execution (self effects, LB
    // follow-ups). Do not add it to the execution table just to learn timing.
    // Both consumers require a numbered confirmation and a same-ID outcome.
    internal static bool CanInferFirstHit(uint action) => action switch
    {
        // One use of 和弦箭 may hit multiple times according to charges.
        41464 or 41465 or 41466 or 41964 => false,
        41480 or 41481 => true, // BLM stars, first direct hit only
        29071 or 29072 or 29073 => true, // PLD swords
        29084 or 41467 or 41437 or 41508 => true, // WAR, BRD, DRK, AST
        29554 or 39173 or 39216 => true, // RPR, VPR, PCT
        29415 or 29230 or 29515 or 29516 or 29537 or 41498 or 39190 => true,
        _ => ReferenceEnemy(action) || PvpExecution.Estimate(action, [], 0) > 0,
    };

    internal static bool Direct(uint action) => PvpGuardImpact.Valuable(action) && CanInferFirstHit(action);

    // Diagnostic attribution only. These attacks may be multi-hit, may cleave,
    // or have a conditional outcome. Require the packet's main target as well
    // as a matching recipient, never infer from the first target slot. Do not
    // enable them for generic execution or impact-time learning.
    internal static bool PrimaryReceipt(uint action) => action is 29404 or 41509 or 43248 or 41458;
    internal static bool CanMatchReceipt(uint action, uint primary, uint recipient) =>
        PrimaryReceipt(action) ? primary is not (0 or 0xE0000000) && primary == recipient : Direct(action);

    internal const int InferenceWindowMs = 3500;

    internal enum Avoided : byte { None = 0, Miss = 1, FullResist = 2, Invulnerable = 7 }

    // Source is nonzero for a defensive action by another player. Owner replies
    // use Target for the recipient of a damage slot or explicit avoidance.
    internal readonly record struct Effect(long At, uint Action, ushort Sequence,
        uint Source = 0, uint Target = 0, long? Damage = null, Avoided Avoid = Avoided.None, uint Global = 0,
        bool Execute = false, uint Primary = 0);

    internal sealed class Request(long at, uint action, ushort seq, uint victim, bool manual,
        uint job, State initial, string context)
    {
        internal readonly long At = at;
        internal readonly uint Action = action, Victim = victim, Job = job;
        internal readonly ushort Sequence = seq;
        internal readonly bool Manual = manual;
        internal readonly State Initial = initial;
        internal readonly string Context = context;
        internal long Confirmed, OutcomeAt, UsedAt, SeenAt;
        internal uint Used, OutcomeEvent;
        internal State Seen;
        internal long? Damage;
        internal Avoided Avoid;
        internal bool Inferred, Ambiguous, Execute;
        internal bool Interesting => Avoid != Avoided.None || Damage == 0 || Used != 0 || Seen != State.None || Initial != State.None ||
            PvpAllLimits.IsLimit(Action);

        internal void Sample(long now, uint job, State visible)
        {
            if (job != Job || now < At || SeenAt != 0 || now - At > Window ||
                OutcomeAt != 0 && now - OutcomeAt > Grace) return;
            var added = visible & ~Initial;
            if (added == State.None) return;
            Seen = added;
            SeenAt = now;
        }

        internal string Describe(string skill, string job, string defense)
        {
            var source = Manual ? "手动/其他请求" : "DREDGEN 自动提交";
            var reply = Confirmed == 0 ? "未见编号确认" : $"游戏确认 +{Confirmed - At}ms";
            var target = ReferenceEnemy(Action) ? "参考敌人" : "主目标";
            var impact = Avoid switch
            {
                Avoided.Miss => $"{target}未命中",
                Avoided.FullResist => $"{target}完全抵抗",
                Avoided.Invulnerable => $"{target}免疫回执",
                _ => Damage == null ? $"未见{target}伤害项" : $"{target}首个伤害回执 {Damage}",
            };
            if (Execute) impact = $"{target}处决效果 61，未判定击杀";
            if (OutcomeAt != 0) impact += $"（+{OutcomeAt - At}ms{(Inferred ? "，无序号推定" : "")}）";
            var use = UsedAt == 0 ? "" : $"，目标动作 {defense} +{UsedAt - At}ms";
            var status = SeenAt == 0 ? "" : $"，新见状态 {Label(Seen)} +{SeenAt - At}ms";
            var recipient = ReferenceEnemy(Action) ? $"自身范围，参考敌人 {job}" : $"→ {job}";
            var receipt = OutcomeEvent == 0 ? "" : $"，效果事件 {OutcomeEvent:X}";
            return $"{source} {skill} {recipient}，请求序号 {Sequence}{receipt}，请求附近状态 {Label(Initial)}，{Context}，{reply}，{impact}{use}{status}。" +
                "时间按本机收到动作效果和观察状态计算，不能确定实际扣血时刻或原因。";
        }
    }

    private static string Label(State mask)
    {
        if (mask == State.None) return "未见相关保护";
        var names = new List<string>(3);
        if (mask.HasFlag(State.Guard)) names.Add("防御");
        if (mask.HasFlag(State.WeakGuard)) names.Add("弱化防御");
        if (mask.HasFlag(State.Covered)) names.Add("被保护");
        if (mask.HasFlag(State.Hallowed)) names.Add("神圣领域");
        if (mask.HasFlag(State.Phalanx)) names.Add("列阵减伤");
        if (mask.HasFlag(State.HpFloor)) names.Add("暗骑锁血");
        if (mask.HasFlag(State.SkyHigh)) names.Add("龙骑滞空");
        if (mask.HasFlag(State.Sage)) names.Add("贤者结界保护");
        if (mask.HasFlag(State.SageCountered)) names.Add("贤者结界（我方有持续伤害状态）");
        return string.Join("、", names);
    }

    private const int Window = 9000, Grace = 200;
    private readonly List<Request> requests = new(16);
    internal IReadOnlyList<Request> Pending => requests;
    internal bool HasRequests => automatic + other > 0;
    private int automatic, other, confirmed, zero, inferredZero, missing, unknown;
    private int referenceConfirmed, referenceMissing;
    private readonly Queue<uint> recent = new(64);
    private int miss, resist, immune, inferredAvoid, executions;
    private long lastDetail;
    private int details;

    internal void Track(long at, uint action, ushort sequence, uint victim, bool manual,
        uint job, State initial, string context)
    {
        if (at <= 0 || sequence == 0 || victim is 0 or 0xE0000000 || job == 0 ||
            requests.Count >= 32 || !PvpGuardImpact.Valuable(action)) return;
        foreach (var r in requests)
            if (r.Sequence == sequence) return;
        requests.Add(new(at, action, sequence, victim, manual, job, initial, context));
        if (manual) ++other; else ++automatic;
    }

    internal void Receive(Effect e)
    {
        Request? match = null;
        foreach (var r in requests)
        {
            if (e.At - r.At is < 0 or > Window) continue;
            if (e.Source != 0)
            {
                if (e.Source == r.Victim && Defensive(e.Action) && r.UsedAt == 0 &&
                    (r.OutcomeAt == 0 || e.At - r.OutcomeAt <= Grace))
                    (r.Used, r.UsedAt) = (e.Action, e.At);
                continue;
            }
            if (r.Action != e.Action) continue;
            if (e.Sequence != 0)
            {
                if (r.Sequence != e.Sequence) continue;
                if (r.Confirmed == 0) r.Confirmed = e.At;
                match = r;
                break;
            }
            if (e.Target != r.Victim || e.Global == 0 || !CanMatchReceipt(e.Action, e.Primary, e.Target)) continue;
            if (match != null || r.Confirmed == 0)
            {
                BlockInference(e);
                return;
            }
            match = r;
        }
        if (e.Source != 0) return;
        if (match == null)
        {
            // An untracked use could own the next unnumbered effect.
            if (e.Sequence != 0) BlockInference(e);
            return;
        }
        var execute = e.Execute && e.Action is 29515 or 29516;
        if (match.Confirmed > e.At || match.OutcomeAt != 0 || e.Target != match.Victim ||
            e.Sequence == 0 && (match.Ambiguous || e.At - match.Confirmed > InferenceWindowMs) ||
            e.Damage is not >= 0 && e.Avoid == Avoided.None && !execute) return;
        if (e.Global != 0)
        {
            if (recent.Contains(e.Global)) return;
            if (recent.Count == 64) recent.Dequeue();
            recent.Enqueue(e.Global);
        }
        match.Execute = execute;
        match.Damage = e.Damage;
        match.Avoid = e.Damage == null ? e.Avoid : Avoided.None;
        match.OutcomeAt = e.At;
        match.OutcomeEvent = e.Global;
        match.Inferred = e.Sequence == 0;
    }

    private void BlockInference(Effect e)
    {
        foreach (var r in requests)
            if (r.At <= e.At && r.Action == e.Action && (e.Sequence != 0 || r.Victim == e.Target))
                r.Ambiguous = true;
    }

    internal Request? Close(long now, bool finish)
    {
        for (int i = requests.Count - 1; i >= 0; --i)
        {
            var r = requests[i];
            if (!finish && now - r.At < Window && (r.OutcomeAt == 0 || now - r.OutcomeAt < Grace)) continue;
            requests.RemoveAt(i);
            if (r.Confirmed == 0) ++unknown;
            else
            {
                ++confirmed;
                if (ReferenceEnemy(r.Action))
                {
                    ++referenceConfirmed;
                    if (r.Avoid == Avoided.None && r.Damage == null) ++referenceMissing;
                }
                if (r.Execute) ++executions;
                else if (r.Avoid != Avoided.None)
                {
                    if (r.Avoid == Avoided.Miss) ++miss;
                    else if (r.Avoid == Avoided.FullResist) ++resist;
                    else ++immune;
                    if (r.Inferred) ++inferredAvoid;
                }
                else if (r.Damage == null) ++missing;
                else if (r.Damage == 0)
                {
                    if (r.Inferred) ++inferredZero;
                    else ++zero;
                }
            }
            return r;
        }
        return null;
    }

    internal bool LogDetail(Request r, long now, bool diagnostics = false)
    {
        if ((!r.Interesting && !(diagnostics && PrimaryReceipt(r.Action))) ||
            details >= 72 || lastDetail > 0 && now - lastDetail < 500) return false;
        ++details;
        lastDetail = now;
        return true;
    }

    internal string Summary() => !HasRequests ? "" :
        $"高威力主目标回执　自动提交 {automatic}，手动/其他请求 {other}，待核对 {requests.Count}，" +
        $"已确认 {confirmed}，未见确认 {unknown}。已确认中首个伤害项为零 {zero}，另有无序号推定为零 {inferredZero}，" +
        $"未命中 {miss}，完全抵抗 {resist}，免疫 {immune}（三项中无序号推定 {inferredAvoid}），" +
        (executions == 0 ? "" : $"处决效果 {executions}（未判定击杀），") +
        $"未见匹配伤害项 {missing}。" +
        (referenceConfirmed == 0 ? "" : $"自身范围技确认 {referenceConfirmed} 次，未见参考敌人匹配项 {referenceMissing} 次，其他目标命中见技能统计。") +
        "仅计动作效果，未判断实际扣血或原因。";
}
