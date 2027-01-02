namespace LocalToolkit;

internal static partial class BattleArchive
{
    // Preserve the exact synchronous action scope from the hook. No actor or
    // target identifiers, time-window guesses or third-party strings survive.
    internal sealed class ExternalSamples
    {
        internal const int Capacity = 16;
        internal readonly record struct Sample(long At, uint Skill, string Type, bool Sent, string Source);
        private readonly Queue<Sample> pending = new(Capacity);

        internal void Add(long now, uint skill, bool dash, bool sent, bool routing, string? owner)
        {
            if (skill == 0) return;
            var assisted = owner == null && dash && routing;
            var source = owner is "Dredgen" or "Sparrow" or "Wayfinder" or "LocalToolkit"
                ? owner : assisted ? "混合输入" : "来源未明";
            var kind = assisted ? "辅助位移" : dash ? "外部位移" : "外部技能";
            lock (pending)
            {
                if (pending.Count == Capacity) pending.Dequeue();
                pending.Enqueue(new(now, skill, kind, sent, source));
            }
        }

        internal bool Take(long now, out Sample sample)
        {
            lock (pending)
            {
                while (pending.TryDequeue(out sample))
                    if (now - sample.At is >= 0 and <= 1000) return true;
            }
            sample = default;
            return false;
        }

        internal void Clear()
        {
            lock (pending) pending.Clear();
        }
    }
}
