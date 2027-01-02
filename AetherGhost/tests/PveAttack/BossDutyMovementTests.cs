using LocalToolkit;

internal static class BossDutyMovementTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ulong me = 0x10000001;
        var duty = new DutyCountdownPolicy();
        bool? on = false;
        bool paused = false, seen = false, throwAfterEnable = false;
        int reads = 0, sends = 0;
        long clock = 0;
        var log = new List<string>();
        BossDutyMovement Create(bool reload) => new(reload,
            () => { ++reads; return on; }, () => paused, id => id == me && seen,
            () => { ++sends; on = true; if (throwAfterEnable) throw new InvalidOperationException(); },
            log.Add);
        var move = Create(true);
        void Tick(bool enabled = true, bool pvp = false, ulong id = me, bool hold = false) =>
            move.Update(duty.CurrentInstance, enabled, pvp, id, hold, clock += 600);
        void Exit()
        {
            duty.Sync(true, false, false, 0, 100);
            Tick();
        }
        void Enter(uint content = 101) => duty.Sync(true, true, false, content, 501);

        check(BossDutyMovement.ContainsSelf("""[{"Slot":0,"ID":268435457}]""", me) &&
            !BossDutyMovement.ContainsSelf("""[{"Slot":0,"ID":0},{"Slot":1,"ID":268435457}]""", me) &&
            !BossDutyMovement.ContainsSelf("[]", me), "BMR slot zero must contain the current player");
        Exit();
        Enter(0);
        var first = duty.CurrentInstance;
        Tick(id: 0);
        check(first != 0 && reads == 0, "no movement request while the game is loading");
        on = null;
        Tick();
        on = false;
        Tick();
        check(sends == 0, "wait for the BMR IPC provider and the synchronized roster");
        seen = true;
        Tick(hold: true);
        check(sends == 0, "a countdown hold cannot start movement");
        Tick();
        check(sends == 1 && on == true && log.Count == 0, "entry switches on once, before reporting a result");
        Tick();
        check(log.Count == 1 && log[0].Contains("已开启并确认"), "entry confirms the actual BMR switch");
        var settled = reads;
        on = false;
        duty.Sync(true, false, true, 0, 0);
        Tick(id: 0);
        duty.Sync(true, true, false, 0, 502);
        Tick();
        Enter();
        Tick();
        Tick(id: 0);
        Tick();
        check(duty.CurrentInstance == first && reads == settled && sends == 1 && on == false,
            "late content, floor change and wipe leave a manual stop alone");
        move = Create(true);
        Tick();
        check(reads == settled && sends == 1, "a toolkit hot reload inside a duty is not another entry");
        Exit();
        Enter();
        Tick();
        check(sends == 2 && on == true && duty.CurrentInstance != first, "re-entering the same duty checks again");
        on = false;
        Tick();
        Tick();
        check(sends == 2 && on == false && log[^1].Contains("复核为关闭"),
            "a stop before confirmation never causes another start");
        Enter(102);
        on = true;
        paused = true;
        Tick();
        check(sends == 2 && paused && log[^1].Contains("保留移动暂停"),
            "already enabled and paused stays untouched");
        Exit();
        Enter();
        on = false;
        Tick(pvp: true);
        Tick();
        check(sends == 2, "PvP is excluded even while leaving the instance");
        Exit();
        Enter();
        Tick(hold: true);
        Tick(enabled: false);
        Tick();
        check(sends == 2, "turning off the option cancels a pending check");
        Exit();
        Enter();
        throwAfterEnable = true;
        Tick();
        Tick();
        check(sends == 3 && paused && log[^1].Contains("已开启并确认"),
            "an uncertain IPC result is checked without repeating the write or clearing pause");
        duty.Sync(false, true, true, 101, 502);
        Tick();
        check(duty.CurrentInstance == 0 && move.Status == null, "logout clears the entry status");
        TestRevival(check);
    }

    private sealed class Source : BossDutyMovement.IRecovery
    {
        public object Generation { get; set; } = new();
        public int Selected { get; set; }
        internal BossDutyMovement.Follow? Current;
        internal int Missing = -1;
        internal bool Synced = true;
        internal int Requests;
        internal ulong Target;
        public BossDutyMovement.Follow? Read() => Current;
        public bool SlotEmpty(int slot) => Missing == slot;
        public bool Ready(BossDutyMovement.Scene scene, BossDutyMovement.Follow prior) => Synced && Missing == -1;
        public bool Resume(ulong target)
        {
            ++Requests;
            Target = target;
            Current = new(0, target, 0, false);
            return true;
        }
    }

    private static void TestRevival(Action<bool, string> check)
    {
        const ulong me = 0x10000001, ally = 0x10000002;
        var self = new BossDutyMovement.Follow(0, me, 0, false);
        var teammate = new BossDutyMovement.Follow(3, ally, 0, false);
        var field = new BossDutyMovement.Scene(0, 501, me, 24);
        var duty = field with { Duty = 7 };
        var context = duty;
        var source = new Source();
        var paused = false;
        var log = new List<string>();
        BossDutyMovement Create() => new(true, () => source.Current.HasValue, () => paused,
            _ => throw new Exception("revival must not serialize the roster"),
            () => throw new Exception("revival must not default to the configured slot"), log.Add);
        var guard = Create();
        void Tick(bool dead = false, bool ready = true) =>
            guard.Observe(source, context, dead, !dead && ready);
        void Loss(BossDutyMovement.Follow active)
        {
            source.Current = active;
            Tick();
            source.Current = null;
            source.Missing = active.Slot;
            Tick(dead: true);
            source.Missing = -1;
        }
        Tick();
        Tick(dead: true);
        Tick();
        check(source.Requests == 0, "revival never enables a previously disabled AI");
        source.Current = self;
        Tick();
        Tick(dead: true);
        Tick();
        check(source.Requests == 0 && source.Current == self, "normal revival leaves a live controller intact");
        Tick(dead: true);
        source.Current = null;
        Tick(dead: true);
        Tick();
        check(source.Requests == 0, "a manual stop while dead survives revival");

        Loss(teammate);
        Tick(dead: true);
        source.Synced = false;
        Tick();
        source.Synced = true;
        Tick(ready: false);
        check(source.Requests == 0, "wait for BMR actors and the local hold without losing the follow choice");
        Tick();
        check(source.Requests == 1 && source.Target == ally && log.Count == 1,
            "follow the actual pre-death teammate on the first synchronized frame even if On was lost with death");
        source.Current = null;
        Tick();
        Tick();
        check(source.Requests == 1, "a player stop after recovery is never retried");

        context = field;
        Loss(self);
        Tick();
        check(source.Requests == 2 && source.Target == me,
            "same-field revival works independently of a duty or entry setting");
        Loss(self with { Paused = true });
        Tick();
        Loss(self);
        paused = true;
        Tick();
        paused = false;
        Tick();
        check(source.Requests == 2, "respect effective movement pause before death and at revival");
        Loss(self);
        source.Current = teammate;
        Tick(dead: true);
        Tick();
        check(source.Requests == 2 && source.Current == teammate, "a changed live follow target wins");

        foreach (var changed in new[] { duty with { Zone = 502 }, duty with { Duty = 8 },
            duty with { Job = 25 }, duty with { Player = ally }, default })
        {
            context = duty;
            Loss(self);
            context = changed;
            Tick();
            context = duty;
            Tick();
        }
        check(source.Requests == 2, "no revival state crosses a zone, duty, job, player, logout or PvP boundary");
        Loss(self);
        source.Generation = new();
        Tick();
        Loss(self);
        source.Selected = 1;
        Tick(ready: false);
        source.Selected = 0;
        Tick();
        check(source.Requests == 2, "provider reload and a changed selection cannot resurrect an old choice");
        Loss(self);
        for (int i = 0; i < 600; ++i) Tick(ready: false);
        Tick();
        check(source.Requests == 3, "a delayed return of control still recovers on the first valid frame");
        source.Current = null;
        guard = Create();
        Tick(dead: true);
        Tick();
        check(source.Requests == 3, "a hot reload while dead and off cannot infer an old On");
        guard = Create();
        source.Current = self;
        Tick(dead: true);
        source.Current = self with { Target = 0 };
        Tick(dead: true);
        source.Current = null;
        source.Missing = 0;
        Tick(dead: true);
        source.Missing = -1;
        Tick();
        check(source.Requests == 4 && source.Target == me,
            "a reload while dead preserves observed On when the actor vanishes before the slot is cleared");
    }
}
