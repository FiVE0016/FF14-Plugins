namespace LocalToolkit;

// A raise can sheath the weapon without a player command. Only bridge that
// change for the interrupted fight. Never own any rotation plugin's on/off switch.
internal sealed class RevivalWindow
{
    private (ulong Actor, uint Job, uint Zone, long Duty) scope;
    private bool dead, resume;
    internal bool Protected { get; private set; }
    internal bool JustRaised { get; private set; }
    internal bool Continuing => resume && !dead && !Protected;
    internal bool AllowMechanics => dead || Protected || resume;
    internal bool NeedsStatus => dead || Protected || resume || scope.Actor == 0;

    internal static bool IsProtection(uint id) => id is 418 or 2648;

    internal void Reset()
    {
        scope = default;
        dead = resume = Protected = JustRaised = false;
    }

    internal void Observe(ulong actor, uint job, uint zone, long duty, bool down, bool combat, bool drawn,
        bool wasAllowed, bool protectedNow)
    {
        var current = (actor, job, zone, duty);
        if (scope != current)
        {
            Reset();
            scope = current;
            wasAllowed = false;
        }
        JustRaised = dead && !down;
        if (down)
        {
            if (!dead) resume = wasAllowed || resume;
            dead = true;
            Protected = false;
            return;
        }

        dead = false;
        Protected = protectedNow;
        // First natural draw hands control back to normal sheathe rules.
        // Some revives publish the in-combat flag after the protective status.
        if (!Protected && (drawn || !combat)) resume = false;
    }
}
