using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace LocalToolkit;

internal sealed partial class TankBusterHint
{
    // Reborn has no hit count. A single Tankbuster row can describe
    // even a five-hit sequence (UCOB P2BahamutsClaw). Require an independent
    // match against an active component, its target, timestamp and action ID.
    private sealed class RebornSource
    {
        // IDs shared by Reborn's standard single-target components and 7.5.8.29
        // BossMod.Modules SingleTargetCast / SingleTargetInstant families whose
        // AddAIHints reports Tankbuster with Hits=1. Excludes custom predictors,
        // other damage types and unknown skills. These are forecasts, not hits.
        // tests/Positionals/BossBusterCatalogTests.cs rebuilds this intersection.
        private static readonly uint[] CommonHits =
        [
            919, 1085, 1394, 1696, 1715, 2293, 3217, 3432, 4029, 5153, 5556, 6313, 6400, 7110, 7193,
            7320, 7346, 7348, 7362, 7974, 8189, 8314, 8331, 8857, 9362, 9363, 9405, 9487, 9736, 9738,
            9773, 9803, 10092, 10282, 10403, 10542, 11326, 11354, 11377, 11483, 11634, 12623, 12741, 13217, 13311,
            13342, 13364, 13367, 13371, 13385, 13401, 13438, 13732, 14121, 14122, 14137, 14190, 14506, 14644, 14661,
            15319, 15320, 15466, 15497, 15505, 15513, 15589, 15595, 15611, 15626, 15635, 15699, 15700, 15777, 15812,
            15823, 15831, 15949, 15950, 16031, 16964, 17356, 17433, 17488, 17860, 17873, 18203, 18276, 18281, 18601,
            18638, 18672, 18677, 19340, 19363, 19437, 19930, 20130, 20153, 20171, 20318, 20373, 20427, 20527, 20534,
            20588, 20816, 20957, 21631, 21673, 21699, 21703, 21710, 21716, 21721, 21734, 22094, 22802, 23384,
            23467, 23469, 23630, 23827, 23900, 23901, 23961, 23985, 24020, 24085, 24093, 24123, 25141, 25154, 25171,
            25182, 25248, 25257, 25280, 25290, 25525, 25686, 25700, 25743, 25920, 25949, 26099, 26434, 26449, 26510,
            26535, 26997, 27007, 27078, 27273, 27304, 27323, 27348, 27361, 27379, 27441, 27477, 27617, 27981, 28368,
            28447, 28461, 28483, 28494, 28530, 28545, 28547, 28645, 28659, 28732, 28764, 28785, 28798, 28906, 29023,
            29209, 29214, 29340, 29596, 29602, 29620, 29824, 29903, 30193, 30205, 30295, 30448, 30449, 30507, 30704,
            31365, 31445, 31802, 31837, 32141, 32200, 32206, 32211, 32218, 32228, 32238, 32245, 32255, 32265, 32275,
            32290, 32297, 32306, 32330, 33073, 33252, 33253, 33345, 33368, 33705, 34750, 34884, 34942, 35112, 35204,
            35491, 36339, 36347, 36437, 36447, 36518, 36595, 36597, 36602, 36726, 37162, 37706, 37715, 37754, 38201,
            38261, 38468, 38540, 39132, 39242, 39489, 39776, 40591, 40594, 40602, 40619, 40658, 41172, 41189, 41301,
            41332, 41380, 42231, 42245, 42548, 43136, 43344, 43799, 44305, 45305, 45356, 45742, 45997, 46645, 46646,
            46906, 46934, 46935, 47459, 48138, 48337, 48563, 49189, 50276, 50278, 50296,
        ];

        // Formless Judgment moved from a 22643 cast to icon-based tracking of
        // 22646/22645 in .40. Neither new event has a corroborated hit count.
        private static readonly uint[] LegacyHits = CommonHits.Append(22643u).Order().ToArray();
        private static uint[] SingleHits(Assembly assembly) =>
            assembly.GetName().Version?.Revision is 37 or 39 ? LegacyHits : CommonHits;

        private readonly uint[] singleHits;
        private readonly Type cast, instant;
        private readonly Func<object, IList?> components;
        private readonly Func<object, IList> casters, targets;
        private readonly Func<object, uint> watched;
        private readonly Func<object, (uint Action, ulong Target, float Remaining)> casting;
        private readonly Func<IList, int, (int Slot, DateTime At, ulong Target)> delayed;

        internal RebornSource(BossRotationTargetAdapter.Bindings b)
        {
            singleHits = SingleHits(b.Assembly);
            var obj = Expression.Parameter(typeof(object));
            var manager = Expression.Convert(obj, b.Update.DeclaringType!);
            var module = Expression.Property(Expression.Property(manager, "Bossmods"), "ActiveModule");
            var list = Expression.Field(module, "Components");
            components = Expression.Lambda<Func<object, IList?>>(Expression.Condition(
                Expression.ReferenceEqual(module, Expression.Constant(null, module.Type)),
                Expression.Default(list.Type), list), obj).Compile();

            cast = b.Assembly.GetType("BossMod.Components.SingleTargetCast", true)!;
            instant = b.Assembly.GetType("BossMod.Components.SingleTargetInstant", true)!;
            var instantModule = Expression.Convert(obj, instant);
            var entries = Expression.Field(instantModule, "Targets");
            targets = Expression.Lambda<Func<object, IList>>(entries, obj).Compile();
            watched = Expression.Lambda<Func<object, uint>>(
                Expression.Field(instantModule, "WatchedAction"), obj).Compile();
            var items = Expression.Parameter(typeof(IList));
            var index = Expression.Parameter(typeof(int));
            var at = Expression.Property(Expression.Convert(items, entries.Type), "Item", index);
            var entry = Expression.Variable(at.Type);
            delayed = Expression.Lambda<Func<IList, int, (int, DateTime, ulong)>>(
                Expression.Block([entry], Expression.Assign(entry, at),
                    Expression.New(typeof((int, DateTime, ulong)).GetConstructors().Single(),
                        Expression.Field(entry, "Item1"), Expression.Field(entry, "Item2"), Expression.Field(entry, "Item3"))),
                items, index).Compile();

            casters = Expression.Lambda<Func<object, IList>>(
                Expression.Field(Expression.Convert(obj, cast), "Casters"), obj).Compile();
            var actor = Expression.Convert(obj, b.Player.PropertyType);
            var spell = Expression.Field(actor, "CastInfo");
            var target = Expression.Field(spell, "TargetID");
            // Same self-target fallback and NPC delay as SingleTargetCast.AddAIHints.
            var data = Expression.New(typeof((uint, ulong, float)).GetConstructors().Single(),
                Expression.Field(Expression.Field(spell, "Action"), "ID"),
                Expression.Condition(Expression.Equal(target, Expression.Field(actor, "InstanceID")),
                    Expression.Field(actor, "TargetID"), target),
                Expression.Property(spell, "NPCRemainingTime"));
            casting = Expression.Lambda<Func<object, (uint, ulong, float)>>(Expression.Condition(
                Expression.ReferenceEqual(spell, Expression.Constant(null, spell.Type)),
                Expression.Default(data.Type), data), obj).Compile();
        }

        internal bool Matches(object manager, int slot, ulong player, DateTime time, DateTime activation)
        {
            if (components(manager) is not { } active) return false;
            for (var i = 0; i < active.Count; i++)
            {
                if (active[i] is not { } component) continue;
                if (cast.IsInstanceOfType(component))
                {
                    var actors = casters(component);
                    for (var j = 0; j < actors.Count; j++)
                    {
                        if (actors[j] is not { } actor) continue;
                        var (action, target, remaining) = casting(actor);
                        if (target == player && remaining is > 0 and <= 3 && time.AddSeconds(remaining) == activation &&
                            Array.BinarySearch(singleHits, action) >= 0) return true;
                    }
                }
                else if (instant.IsInstanceOfType(component) && Array.BinarySearch(singleHits, watched(component)) >= 0)
                {
                    var entries = targets(component);
                    for (var j = 0; j < entries.Count; j++)
                        if (delayed(entries, j) == (slot, activation, player)) return true;
                }
            }
            return false;
        }
    }
}
