using System.Text.Json;

namespace LocalToolkit;

// Use the duty identity shared with the countdown monitor, never a combat, zone or wipe edge.
// A completed check gives control back to the player until the next instance.
internal sealed partial class BossDutyMovement(bool alreadyLoggedIn, Func<bool?> isEnabled,
    Func<bool> isPaused, Func<ulong, bool> hasPlayer, Action enable, Action<string> report)
{
    private long instance = alreadyLoggedIn ? -1 : 0;
    private long nextCheck;
    private bool complete;
    private bool requested;
    private bool warned;
    internal string? Status { get; private set; }

    internal void Update(long duty, bool option, bool pvp, ulong player, bool hold, long now)
    {
        if (instance != duty)
        {
            complete = instance < 0 && duty != 0;
            instance = duty;
            requested = warned = false;
            nextCheck = 0;
            Status = complete ? "副本内重载，保留当前自动移动状态。" : null;
        }
        if (duty == 0 || !option || pvp)
        {
            complete = true;
            Status = null;
            return;
        }
        if (complete || player == 0 || now < nextCheck) return;
        nextCheck = now + 500;
        try
        {
            var on = isEnabled();
            if (on == null)
            {
                Status = "等待 BMR 自动移动接口就绪。";
                return;
            }
            if (on.Value)
            {
                var result = requested ? "已开启并确认 BMR 自动移动。" : "BMR 自动移动已开启。";
                Finish(isPaused() ? result + "已保留移动暂停。" : result);
                return;
            }
            if (requested)
            {
                // Do not fight an explicit stop between the request and our next sample.
                Finish("开启后复核为关闭，保留当前状态。");
                return;
            }
            if (hold || !hasPlayer(player))
            {
                Status = hold ? "等待首次倒数放行。" : "等待 BMR 识别副本内角色。";
                return;
            }
            requested = true;
            nextCheck = now + 100;
            Status = "正在确认 BMR 自动移动。";
            enable();
        }
        catch (Exception error)
        {
            // An IPC provider may be changing. A write that threw can still have taken effect.
            Status = "暂时无法核实 BMR 自动移动，等待重新读取。";
            if (warned) return;
            warned = true;
            report(Status + " " + error.GetType().Name);
        }
    }

    private void Finish(string message)
    {
        complete = true;
        Status = message;
        report(message);
    }

    // BMR clears movement if the party slot is still empty in AIManager.Update.
    // PartyRoles.GetAll publishes only valid slots. Never store the roster.
    internal static bool ContainsSelf(string roster, ulong player)
    {
        if (player == 0 || string.IsNullOrEmpty(roster)) return false;
        using var doc = JsonDocument.Parse(roster);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
        foreach (var member in doc.RootElement.EnumerateArray())
            if (member.TryGetProperty("Slot", out var slot) && slot.TryGetInt32(out var index) && index == 0 &&
                member.TryGetProperty("ID", out var id) && id.TryGetUInt64(out var value) && value == player)
                return true;
        return false;
    }

    // Death normally leaves Beh running. The only automatic stop in .40's
    // AIManager.Update is a missing party slot. Never infer it from Off alone.
    internal readonly record struct Scene(long Duty, uint Zone, ulong Player, uint Job);
    internal readonly record struct Follow(int Slot, ulong Target, int Selected, bool Paused);
    internal interface IRecovery
    {
        object Generation { get; }
        int Selected { get; }
        Follow? Read();
        bool SlotEmpty(int slot);
        bool Ready(Scene scene, Follow prior);
        bool Resume(ulong target);
    }

    private object? generation;
    private Scene scene;
    private Follow? previous;
    private bool died, lost;

    internal void Observe(IRecovery? source, Scene current, bool dead, bool ready)
    {
        if (source == null || current.Player == 0 || current.Job == 0 || current.Zone == 0 ||
            scene != current || generation != source.Generation)
        {
            previous = null;
            died = lost = false;
            generation = source?.Generation;
            scene = current;
            if (source == null || current.Player == 0 || current.Job == 0 || current.Zone == 0) return;
        }

        // Capture the last live choice before either actor disappears. A load
        // during death can only adopt an observed On, never invent one.
        if (source.Read() is { } active)
        {
            lost = false;
            died = dead;
            if (active.Target != 0) previous = active;
            else if (previous?.Slot != active.Slot || active.Paused) previous = null;
            return;
        }
        if (previous is not { } prior) return;
        if (!lost)
        {
            if (!(dead || died) || prior.Paused || prior.Slot is < 0 or >= 8 ||
                prior.Slot == 0 && prior.Target != current.Player || !source.SlotEmpty(prior.Slot))
            {
                previous = null;
                return;
            }
            lost = true;
        }
        if (source.Selected != prior.Selected) { previous = null; return; }
        if (dead) { died = true; return; }
        died = false;
        if (!ready || !source.Ready(current, prior)) return;
        // Consume before dispatch. A stop after the request, including a
        // request that threw after delivery, must always win.
        previous = null;
        if (isPaused() || isEnabled() != false) return;
        if (source.Resume(prior.Target) && source.Read() is { } actual && actual.Target == prior.Target)
            report("复活后已恢复 BMR 自动移动和原跟随对象。");
    }
}
