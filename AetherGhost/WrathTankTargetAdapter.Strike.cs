using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;

namespace LocalToolkit;

internal sealed partial class WrathTankTargetAdapter
{
    private WrathStrikeSample strike;

    // Observe the result once, before ActionReady and any local ranged fallback.
    // A proposal alone does not authorize movement.
    private static void ObserveWrathStrike(uint button, uint action, IBattleChara? target)
    {
        var adapter = Volatile.Read(ref active);
        if (adapter == null || adapter.disposed || !adapter.framework.IsInFrameworkUpdateThread) return;
        try
        {
            if (!adapter.preferences.Current.MaintainCombatRange || !adapter.IsPvE() ||
                !adapter.condition[ConditionFlag.InCombat] || adapter.condition[ConditionFlag.Mounted] ||
                adapter.objects.LocalPlayer is not { IsDead: false, ClassJob.IsValid: true } player ||
                Enemy(target) is not IBattleNpc enemy || (enemy.StatusFlags & StatusFlags.InCombat) == 0) return;
            var sample = new WrathStrikeSample(Environment.TickCount64, enemy.GameObjectId, player.GameObjectId,
                adapter.client.TerritoryType, player.ClassJob.RowId, button, action);
            if (sample.Next(sample.At, sample.Target, sample.Player, sample.Territory, sample.Job) != default)
                adapter.strike = sample;
        }
        catch (Exception error) { adapter.Warn(error); }
    }

    internal ulong ProposedTarget(long now, ulong player, uint territory, uint job) =>
        NextStrike(now, strike.Target, player, territory, job) != default ? strike.Target : 0;

    internal (uint Base, uint Action) NextStrike(long now, ulong target, ulong player, uint territory, uint job)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread || !preferences.Current.MaintainCombatRange ||
            !IsPvE() || !condition[ConditionFlag.InCombat] || condition[ConditionFlag.Mounted] ||
            wrath == null || !ReferenceEquals(Volatile.Read(ref active), this)) return default;
        return strike.Next(now, target, player, territory, job);
    }
}
