using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Wayfinder;

// Keep the shared native controller independent of the rest of the quest model.
namespace Wayfinder
{
    internal enum TravelState { Waiting, Moving, Arrived, Blocked }
}

namespace LocalToolkit
{
    internal sealed partial class FlagTravel
    {
        internal enum RideStep { Ground, Mount, Fly, Wait, Stop }

        internal static RideStep SelectRide(float distance, bool mounted, bool flying, bool autoMount,
            bool flight, bool mayMount, bool mayFly, bool flyOnly = false)
        {
            if (!float.IsFinite(distance) || distance < 0) return RideStep.Stop;
            if (flying || flyOnly) return mounted && flight && mayFly ? RideStep.Fly : RideStep.Stop;
            if (flight && mayFly && mounted) return RideStep.Fly;
            if (!mounted && autoMount && mayMount && (flight && mayFly || distance > 35))
                return RideStep.Mount;
            return RideStep.Ground;
        }

        // A fresh controller per flag keeps the one-shot mount receipt scoped
        // to this character, destination and leg, including after teleport.
        internal sealed class Ride
        {
            private readonly FlagTravel owner;
            private readonly RideController control;
            private readonly int preference;
            private readonly bool autoMount, flight;
            private readonly uint initial;

            internal Ride(FlagTravel owner)
            {
                this.owner = owner;
                control = new(owner.flags, owner.objects, owner.client, owner.data);
                initial = control.CurrentMount;
                var config = owner.prefs.Current;
                preference = config.FlagMount;
                autoMount = config.FlagAutoMount;
                flight = config.FlagFlight;
            }
            internal bool Flying => control.Flying;
            internal bool Pending => control.Pending;
            internal bool GroundSafe => !control.Restricted && !control.Transition && !control.Flying && !control.InWater &&
                !owner.flags[ConditionFlag.Jumping] && !owner.flags[ConditionFlag.Jumping61] &&
                (!control.Mounted || control.Stable);
            internal string Status { get; private set; } = "骑乘或角色状态已变化，已停止。";

            internal RideStep Prepare(long now)
            {
                if (control.Restricted || control.InWater || owner.objects.LocalPlayer is not { } actor ||
                    owner.prefs.Current.FlagMount != preference || owner.prefs.Current.FlagAutoMount != autoMount ||
                    owner.prefs.Current.FlagFlight != flight) return RideStep.Stop;
                var distance = Vector2.Distance(owner.target, new(actor.Position.X, actor.Position.Z));
                RideStep Choose() => SelectRide(distance, control.Stable, control.Flying,
                    autoMount, flight, control.MayMount, control.MayFly, owner.mode == FlagMode.Fly);
                if (!control.Pending)
                {
                    if (control.Transition || initial != control.CurrentMount || control.Mounted && !control.Stable)
                        return RideStep.Stop;
                    var step = Choose();
                    if (step != RideStep.Mount) return step;
#if JOURNAL
                    JourneyJournal.Note("旗标准备骑乘", $"水平距离 {distance:F0} 米");
#endif
                    control.MountId = preference > 0 && RideController.Unlocked((uint)preference) &&
                        owner.data.GetExcelSheet<Lumina.Excel.Sheets.Mount>().GetRowOrDefault((uint)preference) != null
                            ? (uint)preference : 0;
                }
                switch (control.Mount(now))
                {
                    case TravelState.Arrived:
                        if (!control.Stable || control.MountId != 0 && control.MountId != control.CurrentMount)
                            return RideStep.Stop;
#if JOURNAL
                        JourneyJournal.Note("旗标骑乘已确认");
#endif
                        return Choose();
                    case TravelState.Waiting:
                        Status = control.MountId == 0 ? control.Status : $"正在确认指定坐骑 #{control.MountId}。";
                        return RideStep.Wait;
                    default:
                        Status = control.Status;
#if JOURNAL
                        JourneyJournal.Note("旗标骑乘未确认", "重新核对地面状态", true);
#endif
                        return GroundSafe && !control.Mounted && !actor.IsCasting && !owner.flags[ConditionFlag.Occupied]
                            ? RideStep.Ground : RideStep.Stop;
                }
            }
        }
    }
}
