using Whm = LocalToolkit.PvpWhiteMagePolicy;

namespace LocalToolkit;

internal sealed partial class PvpMatchStats
{
    internal enum WhiteEffect : byte { None, Heal, Miss, Transformed, Resisted }

    // CN 29224/29228 send a numbered acknowledgement, then a separate
    // unnumbered effect. Neither a missing effect nor a shield is a miss.
    internal static WhiteEffect DecodeWhite(uint id, byte type, uint value, byte flags) =>
        (flags & 0x80) != 0 ? WhiteEffect.None : (id, type, value) switch
        {
            (Whm.Cure, 4, _) => WhiteEffect.Heal,
            (Whm.Cure, 1, _) => WhiteEffect.Miss,
            (Whm.Miracle, 14, Whm.Transformed) => WhiteEffect.Transformed,
            (Whm.Miracle, 20, Whm.Transformed) => WhiteEffect.Resisted,
            _ => WhiteEffect.None,
        };

    private readonly record struct WhiteReceipt(long At, uint Target);
    private WhiteReceipt cureReceipt, miracleReceipt;
    // Valid only immediately after a numbered rejection of the newest aid request.
    internal long? AidRecheckAt { get; private set; }
    internal int CureHeals { get; private set; }
    internal int CureMisses { get; private set; }
    internal int MiracleApplied { get; private set; }
    internal int MiracleResisted { get; private set; }

    internal string WhiteEffects =>
        (rows.TryGetValue(Whm.Cure, out var c) && c.Confirmed > 0 ?
            $"　救疗效果回执　治疗 {CureHeals}、未命中 {CureMisses}、待核 {c.Confirmed - CureHeals - CureMisses}" : "") +
        (rows.TryGetValue(Whm.Miracle, out var m) && m.Confirmed > 0 ?
            $"　自然的奇迹效果回执　变形 {MiracleApplied}、无效 {MiracleResisted}、待核 {m.Confirmed - MiracleApplied - MiracleResisted}" : "");

    private ref WhiteReceipt Receipt(uint id) => ref (id == Whm.Cure ? ref cureReceipt : ref miracleReceipt);

    private bool WhiteReceived(Reply e)
    {
        ref var receipt = ref Receipt(e.Action);
        if (receipt.Target is 0 or 0xE0000000 || receipt.Target != e.EffectTarget ||
            e.At - receipt.At is < 0 or > 1800 || e.OwnedPet || e.OwnedTurret || e.Error != 0) return false;
        switch (e.Action, e.White)
        {
            case (Whm.Cure, WhiteEffect.Heal): ++CureHeals; break;
            case (Whm.Cure, WhiteEffect.Miss): ++CureMisses; break;
            case (Whm.Miracle, WhiteEffect.Transformed): ++MiracleApplied; break;
            case (Whm.Miracle, WhiteEffect.Resisted): ++MiracleResisted; break;
            default: return false;
        }
        receipt = default;
        return true;
    }
}
