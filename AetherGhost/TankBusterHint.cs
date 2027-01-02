using System.Collections;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace LocalToolkit;

// The rotation manager can be recreated on plugin reload. Cache only its accessors,
// never the current actor, slot, timestamp or mutable list of predictions.
internal sealed partial class TankBusterHint
{
    private readonly ConditionalWeakTable<BossRotationTargetAdapter.Bindings, Reader> readers = new();

    internal long Read(object manager, BossRotationTargetAdapter.Bindings binding, uint player, long now)
    {
        if (player is 0 or 0xE0000000) return 0;
        var reader = readers.GetValue(binding, static b => new Reader(b));
        var (slot, actor, time, predictions) = reader.Frame(manager);
        if ((uint)slot >= 64 || actor != player) return 0;
        var bit = 1ul << slot;
        long earliest = long.MaxValue;
        for (var i = 0; i < predictions.Count; i++)
        {
            var (targets, activation) = reader.Prediction(predictions, i);
            if ((targets & bit) == 0) continue;
            var ticks = (activation - time).Ticks;
            if (ticks <= 0 || ticks > 3 * TimeSpan.TicksPerSecond || ticks >= earliest) continue;
            if (reader.Reborn is { } source && (targets != bit ||
                !source.Matches(manager, slot, player, time, activation))) continue;
            earliest = ticks;
        }
        // Round up so a positive fraction of a millisecond cannot become an expired hint.
        return earliest == long.MaxValue ? 0 : now + (earliest + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond;
    }

    private sealed class Reader
    {
        internal readonly Func<object, (int Slot, ulong Actor, DateTime Time, IList Predictions)> Frame;
        internal readonly Func<IList, int, (ulong Targets, DateTime Activation)> Prediction;
        internal readonly RebornSource? Reborn;

        internal Reader(BossRotationTargetAdapter.Bindings b)
        {
            if (!BossModRotationBuild.SupportsMain(b.Assembly))
                throw new NotSupportedException("尚未适配该版本的 BossMod 伤害预报。");
            if (BossModRotationBuild.IsReborn(b.Assembly)) Reborn = new(b);
            var obj = Expression.Parameter(typeof(object));
            var manager = Expression.Convert(obj, b.Update.DeclaringType!);
            var player = Expression.Property(manager, b.Player);
            var id = Expression.Condition(Expression.ReferenceEqual(player, Expression.Constant(null, player.Type)),
                Expression.Constant(0ul), Expression.Field(player, b.InstanceId));
            var time = Expression.Property(Expression.Property(manager, b.World), "CurrentTime");
            var predictions = Expression.Field(Expression.Field(manager, b.Hints), "PredictedDamage");
            Frame = Expression.Lambda<Func<object, (int, ulong, DateTime, IList)>>(
                Expression.New(typeof((int, ulong, DateTime, IList)).GetConstructors().Single(),
                    Expression.PropertyOrField(manager, "PlayerSlot"), id, time, predictions), obj).Compile();

            // Read the typed List<DamagePrediction> directly, avoiding per-entry boxing.
            var list = Expression.Parameter(typeof(IList));
            var index = Expression.Parameter(typeof(int));
            var at = Expression.Property(Expression.Convert(list, predictions.Type), "Item", index);
            var entry = Expression.Variable(at.Type);
            var kind = Expression.PropertyOrField(entry, "Type");
            var buster = Expression.Constant(Enum.Parse(kind.Type, "Tankbuster"));
            var eligible = Expression.Equal(kind, buster);
            if (Reborn == null)
                eligible = Expression.AndAlso(eligible, Expression.Equal(Expression.Property(entry, "Hits"), Expression.Constant(1)));
            var targets = Expression.PropertyOrField(Expression.Field(entry, "Players"), "Raw");
            var data = Expression.New(typeof((ulong, DateTime)).GetConstructors().Single(),
                targets, Expression.PropertyOrField(entry, "Activation"));
            Prediction = Expression.Lambda<Func<IList, int, (ulong, DateTime)>>(
                Expression.Block([entry], Expression.Assign(entry, at),
                    Expression.Condition(eligible, data, Expression.Default(data.Type))), list, index).Compile();
        }
    }
}
