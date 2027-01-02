namespace LocalToolkit;

// Only a real game countdown completion can release the hold. Elapsed wall
// time, Aggro, DutyStarted and a disappearing timer can also mean cancellation.
internal sealed class DutyCountdownPolicy
{
    private uint content, territory;
    private long sequence;
    internal long CurrentInstance => InDuty ? sequence : 0;
    private bool cancelled;
    internal bool InDuty { get; private set; }
    internal bool Complete { get; private set; }
    internal bool Counting { get; private set; }
    internal bool Blocked(bool enabled) => enabled && InDuty && !Complete;

    internal bool CanPrepare(bool enabled, bool allow, bool pauseWhenSheathed, bool drawn, float? seconds) =>
        Blocked(enabled) && allow && pauseWhenSheathed && drawn && Counting && !cancelled &&
        seconds is > 0 and <= 30;

    internal void Sync(bool loggedIn, bool bound, bool changing, uint content, uint territory)
    {
        if (!loggedIn || (!bound && content == 0 && !changing))
        {
            InDuty = Counting = Complete = cancelled = false;
            this.content = this.territory = 0;
            return;
        }
        if (!bound && content == 0) return;
        // The duty ID can appear later than BoundByDuty. Keep a completed pull
        // through map changes, cutscenes, deaths and restarts of this instance.
        var entered = !InDuty || this.content != 0 && content != 0 && this.content != content;
        // Changing floors without a content ID must not count as a fresh entry for movement.
        if (entered) ++sequence;
        if (entered ||
            !changing && this.content == 0 && content == 0 && this.territory != 0 &&
            territory != 0 && this.territory != territory)
        {
            InDuty = true;
            Complete = Counting = cancelled = false;
        }
        if (content != 0) this.content = content;
        if (!changing && territory != 0) this.territory = territory;
    }

    internal static bool Relevant(uint id) => id is 1990 or 5255 or 5256 or 5257 or 5260 or 5261 or 5262 or 5263 or 5264;

    internal void Message(uint id)
    {
        if (!InDuty || Complete) return;
        switch (id)
        {
            case 1990 or 5255 or 5262:
                cancelled = false;
                Counting = true;
                break;
            case 5260 or 5261 or 5263 when !cancelled:
                Counting = true;
                break;
            case 5257:
                Counting = false;
                cancelled = true;
                break;
            case 5256 or 5264 when Counting:
                Counting = false;
                Complete = true;
                break;
        }
    }

    // Agent data can supplement a missed countdown announcement. Never let
    // the trailing active frame of a cancelled pull re-arm the old countdown.
    internal void Observe(float? activeSeconds)
    {
        if (!InDuty || Complete) return;
        if (activeSeconds == null) { cancelled = false; return; }
        if (!cancelled && activeSeconds is > 0 and <= 30) Counting = true;
    }
}
