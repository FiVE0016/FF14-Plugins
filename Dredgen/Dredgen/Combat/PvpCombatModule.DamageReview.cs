using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Review = LocalToolkit.PvpDamageReview;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private volatile ReviewSession? reviewSession;
    private bool reviewFailed;
    private long nextReviewSample;

    private sealed class ReviewSession(uint zone, uint owner, long origin, DateTimeOffset started, string directory)
    {
        internal readonly uint Zone = zone, Owner = owner;
        internal readonly long Origin = origin;
        internal readonly DateTimeOffset Started = started;
        internal readonly PvpDamageArchive Archive = new(directory, started, zone);
        internal readonly Review Review = new();
        internal readonly Dictionary<uint, Review.Skill> Skills = [];
        internal long Checkpoint = origin + 15000;
        internal readonly Queue<Review.Hit> Pending = new(128);
        internal bool Closed;
        internal int Lost;
    }

    // This runs in the existing receiver. Never look up objects or sheets, wait
    // for disk IO, or pass callback pointers across threads.
    private void QueueReview(uint source, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        var run = reviewSession;
        if (run == null || header == null || header->ActionType != 1 || header->NumTargets == 0 ||
            effects == null || targets == null || source is 0 or 0xE0000000) return;
        try
        {
            var now = Environment.TickCount64;
            var count = Math.Min(32, (int)header->NumTargets);
            if (count < header->NumTargets) Interlocked.Add(ref run.Lost, header->NumTargets - count);
            for (var i = 0; i < count; ++i)
            {
                var target = targets[i].ObjectId;
                if (target == source || target is 0 or 0xE0000000) continue;
                int amount = 0, slots = 0, type = 0;
                foreach (var e in effects[i].Effects)
                {
                    var value = Review.Damage(e.Type, e.Value, e.Param3, e.Param4);
                    if (value == 0) continue;
                    amount += value;
                    ++slots;
                    type = e.Type;
                }
                if (amount == 0) continue;
                lock (run.Pending)
                {
                    if (run.Closed) return;
                    if (run.Pending.Count >= 1024) { Interlocked.Increment(ref run.Lost); continue; }
                    run.Pending.Enqueue(new(now, source, target, header->ActionId, header->GlobalSequence,
                        amount, header->AnimationTargetId.ObjectId, header->NumTargets, slots, type, i));
                }
            }
        }
        catch (Exception) { Interlocked.Increment(ref run.Lost); }
    }

    // Deliberately narrow. A targeting row alone is not proof of direct damage.
    private static bool ReviewDirect(Skill row)
    {
        var job = row.ClassJob.RowId;
        var id = row.RowId;
        // Some nominally single-target rows have several legitimate hits per action.
        return PvpTargetPolicy.BasicAttack(job) != 0 && !row.IsRoleAction &&
            FocusAction(row) && IsHostile(row, job, true) && row.Cast100ms <= 20 &&
            id is not (41452 or 41464 or 41465 or 41466 or 41964) &&
            PvpExecution.HasDirectHit(id) && !PvpAllLimits.IsLimit(id) && !PvpDisplacementCatalog.Get(id).IsMovement;
    }

    private Review.Skill ReviewSkill(uint id)
    {
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { } row)
            return new("未知技能", 0, 0, "未找到技能资料", false);
        return DescribeDamage(row);
    }

    private static Review.Skill DescribeDamage(Skill row)
    {
        var id = row.RowId;
        var direct = ReviewDirect(row);
        var job = row.ClassJob.RowId;
        var timed = direct && row.Cast100ms == 0 && row.CooldownGroup == 58 && row.AdditionalCooldownGroup == 0 &&
            (PvpTargetPolicy.BasicAttack(job) == id || PvpFullRotation.Chain(job).Contains(id));
        var method = timed ? "瞬发基础公共冷却技能" :
            direct ? row.Cast100ms == 0 ? "瞬发单体直伤" : "读条单体直伤" :
            id == 29410 ? "野火延时爆炸" :
            id is 41452 or 41464 or 41465 or 41466 or 41964 ? "多段技能" :
            PvpAllLimits.IsLimit(id) ? "极限技" :
            row.AffectsPosition || PvpDisplacementCatalog.Get(id).IsMovement ? "位移或衍生技" :
            row.TargetArea || row.EffectRange > 0 ? "地面或范围伤害" :
            !row.IsPvP ? "场地或非玩家技能" : "其他技能或附加效果";
        return new(row.Name.ToString(), job, row.Range, method, direct, row.Cast100ms * 100, timed);
    }

    private void DrainReview(ReviewSession run, int budget)
    {
        while (budget-- > 0)
        {
            Review.Hit hit;
            lock (run.Pending)
                if (!run.Pending.TryDequeue(out hit)) break;
            if (!run.Skills.TryGetValue(hit.Action, out var skill))
                run.Skills[hit.Action] = skill = ReviewSkill(hit.Action);
            run.Review.Observe(hit, skill);
#if JOURNAL
            if (run.Zone == journalZone && (hit.Target == run.Owner || hit.Source == run.Owner))
                JournalHit(hit.Target == run.Owner,hit.Action,hit.Damage);
#endif
        }
    }

    private void SampleReview(ReviewSession run, long now)
    {
        var frame = run.Review.Frame(now);
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj.Address == 0 || obj.EntityId is 0 or 0xE0000000) continue;
            if (obj is not IPlayerCharacter player)
            {
                frame[obj.EntityId] = new(0, default, 0, Owner: obj.OwnerId);
                continue;
            }
            var covered = false;
            foreach (var status in player.StatusList)
                if (status.StatusId is PvpGuardianLink.Protecting or PvpGuardianLink.Protected)
                {
                    covered = true;
                    break;
                }
            frame[obj.EntityId] = new(player.ClassJob.RowId, player.Position, player.HitboxRadius,
                !player.IsDead && player.CurrentHp > 0, Covered: covered);
        }
    }

    private void RefreshReview(long now)
    {
        if (reviewFailed || now < nextReviewSample) return;
        nextReviewSample = now + 100;
        try
        {
            var zone = client.TerritoryType;
            var run = reviewSession;
            if (!client.IsLoggedIn || completed || zone is 0 or PvpTargetPolicy.Den || !client.IsPvPExcludingDen)
            {
                FinishReview("离开对局");
                return;
            }
            if (run != null && run.Zone != zone) { FinishReview("切换区域"); run = null; }
            if (objects.LocalPlayer is not { EntityId: not (0 or 0xE0000000) } player) return;
            if (run != null && run.Owner != player.EntityId) { FinishReview("本地角色变化"); run = null; }
            if (run == null)
            {
                run = new(zone, player.EntityId, now, DateTimeOffset.Now,
                    Path.Combine(pi.ConfigDirectory.FullName, "DamageReview"));
                reviewSession = run;
            }
            SampleReview(run, now);
            DrainReview(run, 256);
            if (now >= run.Checkpoint && !run.Archive.Busy)
            {
                run.Checkpoint = now + 45000;
                SaveReview(run, "记录中，未结算");
            }
        }
        catch (Exception ex)
        {
            reviewFailed = true;
            FinishReview("采样提前结束");
            log.Warning("[伤害复核] 本区域暂停采样。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void SaveReview(ReviewSession run, string phase)
    {
        var report = run.Review.Report(run.Started, run.Origin, run.Zone, phase, Volatile.Read(ref run.Lost),
            MaintenancePanel.PvpJobName);
        var logger = log;
        run.Archive.Save(report, ex => logger.Warning("[伤害复核] 写入失败。{Error}", DiagnosticPrivacy.Error(ex)));
    }

    private void FinishReview(string phase)
    {
        var run = reviewSession;
        if (run == null) return;
        reviewSession = null;
        lock (run.Pending) run.Closed = true;
        try
        {
            DrainReview(run, 1024);
            SaveReview(run, phase);
            log.Information("[伤害复核] {Phase}，局内线索 {Events} 条，待复核 {Players} 人。DamageReview/{File}",
                phase, run.Review.Clues, run.Review.Marked, run.Archive.Name);
        }
        catch (Exception ex) { log.Warning("[伤害复核] 结算未完成。{Error}", DiagnosticPrivacy.Error(ex)); }
    }
}
