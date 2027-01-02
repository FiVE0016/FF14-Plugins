namespace LocalToolkit;

internal sealed partial class PvpMatchStats
{
    // These action effects are emitted by the player. No pet, status tick or
    // hypothetical HP change is attributed. Replay source sequences are zero.
    internal enum NinjaEffect : byte { None, Miss, Resist, Damage, Immune = 7, Execute = 61 }
    internal static NinjaEffect NinjaSlot(byte type, byte param4) => (param4 & 0x80) != 0 ? NinjaEffect.None :
        type switch
        {
            1 or 2 or 7 or 61 => (NinjaEffect)type,
            3 or 5 or 6 => NinjaEffect.Damage,
            _ => NinjaEffect.None
        };

    internal static long ScaleHealing(byte type, ushort value, byte param3, byte param4) =>
        type == 4 && (param4 & 0x80) != 0 ? value + ((param4 & 0x40) != 0 ? param3 << 16 : 0) : 0;

    private readonly record struct Window(long At, long RequestedAt, uint Sequence, uint Target = 0);
    private (long At, uint Sequence)? lastScale;
    private readonly Dictionary<uint, Window> special = [];
    private readonly Queue<uint> recentEffects = new(64);
    private int scaleEffects, ninjaExecutions, ninjaDamage, ninjaMiss, ninjaResist, ninjaImmune, ninjaInferred;
    private long scaleHealing, scaleDamage;
    private int hollowEffects, wreathEffects;
    private long hollowDamage, wreathDamage;
    internal readonly record struct Attribution(uint Parent, uint Sequence, long Delay, string Outcome);
    internal Attribution? LastAttribution { get; private set; }
    internal (uint Target, uint Sequence)? NinjaReceipt { get; private set; }

    internal string SpecialText =>
        BladeText +
        (rows.ContainsKey(39186) ? $"\n蛇鳞击　无序号推定 {scaleEffects} 次，伤害效果 {scaleDamage:N0} 已计入，自身回复效果 {scaleHealing:N0}，推定不补游戏确认。" : "") +
        (hollowEffects > 0 ? $"\n幻影野槌　无序号推定 {hollowEffects} 次，伤害效果 {hollowDamage:N0} 已计入土遁之术。" : "") +
        (wreathEffects > 0 ? $"\n烈火环　无序号推定追加 {wreathEffects} 次，伤害效果 {wreathDamage:N0} 已计入烈火环。" : "") +
        (rows.ContainsKey(29515) || rows.ContainsKey(29516)
            ? $"\n星遁天诛　处决效果 {ninjaExecutions}，普通伤害项 {ninjaDamage}，未命中 {ninjaMiss}，完全抵抗 {ninjaResist}，免疫 {ninjaImmune}。其中无序号推定 {ninjaInferred} 次，处决不折算伤害或击杀。" : "");

    private bool NewEffect(Reply e)
    {
        if (e.Global == 0) return e.Sequence != 0;
        if (recentEffects.Contains(e.Global)) return false;
        if (recentEffects.Count == 64) recentEffects.Dequeue();
        recentEffects.Enqueue(e.Global);
        return true;
    }

    // Called on an untracked numbered use, e.g. manual input or another queue.
    private void CancelSpecial(uint id, uint sequence)
    {
        if (special.TryGetValue(id, out var ticket) && ticket.Sequence != sequence)
            special.Remove(id);
    }

    private void ConfirmSpecial(Request request, Reply e)
    {
        var id = e.Action;
        if (id is 29514 or 41476)
            special[id] = new(e.At, request.At, e.Sequence);
        if (id is not (29515 or 29516)) return;
        var target = (uint)request.Aim.Target;
        if (target is 0 or 0xE0000000) target = e.EffectTarget;
        if (target is 0 or 0xE0000000 || e.EffectTarget != 0 && e.EffectTarget != target ||
            special.TryGetValue(id, out var old) && e.At - old.At is >= 0 and <= 2500)
        {
            special.Remove(id);
            return;
        }
        special[id] = new(e.At, request.At, e.Sequence, target);
        NinjaReceived(e);
    }

    private bool NinjaReceived(Reply e)
    {
        if (!special.TryGetValue(e.Action, out var ticket) || e.At - ticket.At is < 0 or > 2500 ||
            e.EffectTarget != ticket.Target || e.Ninja == NinjaEffect.None || !NewEffect(e)) return false;
        special.Remove(e.Action);
        NinjaReceipt = (ticket.Target, ticket.Sequence);
        if (e.Sequence == 0) ++ninjaInferred;
        string result;
        switch (e.Ninja)
        {
            case NinjaEffect.Execute: ++ninjaExecutions; result = "处决效果 61，未判定击杀"; break;
            case NinjaEffect.Miss: ++ninjaMiss; result = "未命中"; break;
            case NinjaEffect.Resist: ++ninjaResist; result = "完全抵抗"; break;
            case NinjaEffect.Immune: ++ninjaImmune; result = "免疫"; break;
            default: ++ninjaDamage; result = "普通伤害项"; break;
        }
        CreditSpecial(e, e.Action, ticket, result);
        return true;
    }

    private void CreditSpecial(Reply e, uint id, Window ticket, string outcome)
    {
        var row = rows[id];
        if (e.Hits > 0 && e.Damage > 0)
        {
            row.Hits += e.Hits;
            row.Damage += e.Damage;
        }
        LastAttribution = new(id, ticket.Sequence, e.At - ticket.RequestedAt, outcome);
    }

    private bool FollowUp(Reply e)
    {
        if (e.OwnedPet || e.OwnedTurret || e.Error != 0 || e.Sequence != 0 || e.Global == 0) return false;
        if (e.Action is 39187 or 39188)
        {
            // An expiring 39185 can burst without a 39186 request. Require one
            // numbered request AND its prompt, empty self marker for this variant.
            // Neither is a game confirmation. Leave open/last/retries untouched.
            if (e.SelfMarker)
            {
                if (!NewEffect(e)) return false;
                special.Remove(39186);
                Request? candidate = null;
                foreach (var r in open)
                {
                    if (r.Action != 39186 || e.At - r.At is < 0 or > 500) continue;
                    if (candidate != null || r.Sequence == 0) return false;
                    candidate = r;
                }
                if (candidate is { } req && lastScale != (req.At, req.Sequence))
                {
                    lastScale = (req.At, req.Sequence);
                    special[39186] = new(e.At, req.At, req.Sequence, e.Action);
                }
                return false;
            }
            if (!special.TryGetValue(39186, out var scale) || scale.Target != e.Action ||
                e.At - scale.At is < 350 or > 1500 || e.Hits <= 0 || e.Damage <= 0 || !NewEffect(e)) return false;
            special.Remove(39186);
            ++scaleEffects;
            scaleDamage += e.Damage;
            scaleHealing += e.SourceHeal;
            CreditSpecial(e, 39186, scale, "蛇鳞击");
            return true;
        }

        // Both fields last 10 s. A separate application packet may arrive
        // after confirmation. Never renew the window on a damage tick.
        var id = e.Action == 29559 ? 29514u : 41476u;
        if (!special.TryGetValue(id, out var field) || e.At - field.At is < 0 or > 10000 ||
            e.Hits <= 0 || e.Damage <= 0 || !NewEffect(e)) return false;
        if (id == 29514) { ++hollowEffects; hollowDamage += e.Damage; }
        else { ++wreathEffects; wreathDamage += e.Damage; }
        CreditSpecial(e, id, field, id == 29514 ? "幻影野槌" : "烈火环追加");
        return true;
    }
}
