using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Skill = Lumina.Excel.Sheets.Action;
using JobRow = Lumina.Excel.Sheets.ClassJob;
using Avoided = LocalToolkit.PvpProtectionLog.Avoided;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpProtectionLog protection = new();
    private readonly Queue<PvpProtectionLog.Effect> protectionEffects = new(128);
    private int protectionEpoch;
    private long nextProtectionScan;

    // Called by the existing action receiver. Only copy scalar values. Never
    // inspect an object, query the UI or format a log from this callback.
    private void ProtectionEffect(uint source, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        try
        {
            var epoch = Volatile.Read(ref protectionEpoch);
            var owner = statsOwner;
            if (owner == 0 || source is 0 or 0xE0000000 || header == null || header->ActionType != 1) return;
            var action = header->ActionId;
            var seq = header->SourceSequence;
            var count = targets == null || effects == null ? 0 : Math.Min(32, (int)header->NumTargets);
            var at = Environment.TickCount64;
            if (source != owner)
            {
                if (PvpProtectionLog.Defensive(action) &&
                    (seq != 0 || header->GlobalSequence != 0 && count > 0))
                    EnqueueProtection(epoch, owner, new(at, action, seq, Source: source));
                return;
            }
            var primary = header->AnimationTargetId.ObjectId;
            if (!PvpGuardImpact.Valuable(action) ||
                seq == 0 && (header->GlobalSequence == 0 ||
                    !PvpProtectionLog.Direct(action) && !PvpProtectionLog.PrimaryReceipt(action))) return;
            if (seq != 0) EnqueueProtection(epoch, owner, new(at, action, seq));
            for (int i = 0; i < count; ++i)
            {
                var id = targets[i].ObjectId;
                if (id is 0 or 0xE0000000 || id == owner) continue;
                if (seq == 0 && PvpProtectionLog.PrimaryReceipt(action) && primary != id) continue;
                long? damage = null;
                var avoid = Avoided.None;
                var execute = false;
                foreach (var effect in effects[i].Effects)
                {
                    if ((effect.Param4 & 0x80) != 0) continue;
                    if (action is 29515 or 29516 && effect.Type == 61) execute = true;
                    if (effect.Type is 1 or 2 or 7 && avoid == Avoided.None) avoid = (Avoided)effect.Type;
                    if (effect.Type is not (3 or 5 or 6)) continue;
                    damage = (damage ?? 0) + effect.Value + ((effect.Param4 & 0x40) != 0 ? effect.Param3 << 16 : 0);
                }
                // A resisted status may accompany a real hit. An explicit
                // damage entry takes precedence over a secondary effect.
                if (damage != null || avoid != Avoided.None || execute)
                    EnqueueProtection(epoch, owner, new(at, action, seq, Target: id, Damage: damage,
                        Avoid: avoid, Global: header->GlobalSequence, Execute: execute, Primary: primary));
            }
        }
        catch (Exception) { /* Optional diagnostics never interrupt the receiver. */ }
    }

    private void EnqueueProtection(int epoch, uint owner, PvpProtectionLog.Effect effect)
    {
        lock (protectionEffects)
            if (epoch == protectionEpoch && owner == statsOwner && protectionEffects.Count < 128)
                protectionEffects.Enqueue(effect);
    }

    private PvpProtectionLog.State ProtectionState(IPlayerCharacter target)
    {
        Span<uint> buffer = stackalloc uint[64];
        var visible = buffer[..CopyStatuses(target, buffer)];
        return PvpProtectionLog.Visible(visible, visible.Contains(3119u) &&
            objects.LocalPlayer?.StatusList.Any(s => s.StatusId == 3120) == true);
    }

    private void TrackProtection(long now, uint action, ushort sequence, uint victim, bool manual)
    {
        try
        {
            if (statsOwner == 0 || victim is 0 or 0xE0000000 || victim == statsOwner || sequence == 0 ||
                !PvpGuardImpact.Valuable(action) || !framework.IsInFrameworkUpdateThread ||
                statsZone != client.TerritoryType || !InPvpFight || !IsDuelOpponent(victim) ||
                objects.SearchById(victim) is not IPlayerCharacter { Address: not 0 } pc || pc.EntityId != victim) return;
            var state = ProtectionState(pc);
            var context = guardWatch.Describe(victim, now);
            foreach (ref readonly var c in Awareness.Contacts)
                if (c.Enemy && c.Id == victim && c.Job == pc.ClassJob.RowId && c.LimitAgo >= 0)
                {
                    context += $"，约 {c.LimitAgo:F1} 秒前见该目标极限技";
                    break;
                }
            var gauge = GaugeProbeFor(victim, now);
            protection.Track(now, action, sequence, victim, manual, pc.ClassJob.RowId, state,
                context + "，" + (string.IsNullOrEmpty(gauge) ? "敌方极限槽未知" : gauge));
            statsDirty = true;
        }
        catch (Exception) { /* Do not change the outcome of a submitted request. */ }
    }

    private void RefreshProtection(long now) => RefreshProtection(now, false);

    private void RefreshProtection(long now, bool finish)
    {
        if (statsOwner == 0) return;
        try
        {
            lock (protectionEffects)
                while (protectionEffects.TryDequeue(out var effect)) protection.Receive(effect);
            if (!finish && protection.Pending.Count > 0 && now >= nextProtectionScan &&
                client.IsLoggedIn && client.TerritoryType == statsZone && InPvpFight)
            {
                nextProtectionScan = now + 50;
                for (int i = 0; i < protection.Pending.Count; ++i)
                {
                    var r = protection.Pending[i];
                    if (r.SeenAt != 0 || objects.SearchById(r.Victim) is not IPlayerCharacter
                        { Address: not 0, IsDead: false } pc || pc.EntityId != r.Victim) continue;
                    r.Sample(Environment.TickCount64, pc.ClassJob.RowId, ProtectionState(pc));
                }
            }
            while (protection.Close(now, finish) is { } row)
            {
                statsDirty = true;
                if (!protection.LogDetail(row, now, Preferences.Current.PvpOffenseDiagnostics)) continue;
                var sheet = data.GetExcelSheet<Skill>();
                var name = sheet.GetRowOrDefault(row.Action)?.Name.ExtractText(useSoftHyphen: false) ?? "未知技能";
                var job = data.GetExcelSheet<JobRow>().GetRowOrDefault(row.Job)?.Name.ExtractText(useSoftHyphen: false) ?? "未知职业";
                var defense = row.Used == 0 ? "" : sheet.GetRowOrDefault(row.Used)?.Name.ExtractText(useSoftHyphen: false) ?? "未知技能";
                log.Information("[PvP] 高威力回执 {Detail}", row.Describe(name, job, defense));
            }
        }
        catch (Exception) { /* A transient read failure must not pause the rotation. */ }
    }

    private string ProtectionSummary() => protection.Summary();

    private void ResetProtection()
    {
        lock (protectionEffects)
        {
            Interlocked.Increment(ref protectionEpoch);
            protectionEffects.Clear();
        }
        protection = new();
        nextProtectionScan = 0;
    }
}
