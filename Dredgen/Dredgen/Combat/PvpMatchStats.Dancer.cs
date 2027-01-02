namespace LocalToolkit;

internal sealed partial class PvpMatchStats
{
    private const uint Blade = 29422, BladeEnd = 29470;
    private (long At, uint Action, uint Sequence)? bladeRequest;
    private Window? bladeWindow;
    private int bladeTicks, bladeEnds;
    private long bladeDamage;

    private string BladeText => bladeDamage > 0 ?
        $"\n刃舞　无序号推定持续伤害 {bladeTicks} 次、刃舞·终 {bladeEnds} 次。共 {bladeDamage:N0} 点伤害效果，已按技能计入。推定不补游戏确认。" : "";

    // A numbered confirmation of the latest submitted action is required.
    // A manual start or finish also invalidates a still-unanswered request.
    private void BeginBlade(Request request)
    {
        bladeRequest = (request.At, request.Action, request.Sequence);
        bladeWindow = null;
    }

    private void CancelBlade(uint id, uint sequence)
    {
        if (bladeRequest is { } r && r.Action == id && r.Sequence == sequence) return;
        bladeRequest = null;
        bladeWindow = null;
    }

    private void ConfirmBlade(Request request, Reply e)
    {
        if (bladeRequest == (request.At, request.Action, request.Sequence))
            bladeWindow = new(e.At, request.At, e.Sequence);
    }

    private bool BladeEffect(Reply e)
    {
        // CN: 29558 hits about 0, 1 and 2 s after 29422. For an explicit
        // 29470 finish the variant first sends an empty packet, then damage
        // about 0.89 s later. No inferred finish from a start alone.
        var tick = e.Action == 29558;
        var parent = tick ? Blade : BladeEnd;
        if (e.Sequence != 0 || e.Error != 0 || e.Global == 0 || e.OwnedPet || e.OwnedTurret ||
            e.Hits <= 0 || e.Damage <= 0 || bladeRequest?.Action != parent || bladeWindow is not { } ticket)
            return false;
        var age = e.At - ticket.At;
        if (tick ? age is < 0 or > 3000 : age is < 350 or > 1500) return false;
        if (!NewEffect(e)) return false;
        if (tick) ++bladeTicks;
        else
        {
            ++bladeEnds;
            bladeWindow = null;
        }
        bladeDamage += e.Damage;
        CreditSpecial(e, parent, ticket, tick ? "刃舞持续伤害" : "刃舞·终");
        return true;
    }
}
