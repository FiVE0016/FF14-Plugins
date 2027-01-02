using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Smn = LocalToolkit.PvpSummonerPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly IDutyState duties;
    private readonly PvpRejectObserver rejectObserver;
    private readonly record struct ObservedReply(PvpMatchStats.Reply Reply, uint Pet, uint[]? Victims,
        PvpImpactTiming.Outcome[]? Outcomes);
    private readonly Queue<ObservedReply> replies = new(64);
    private readonly Queue<PvpImpactTiming.Applied> confirmations = new(64);
    private PvpImpactTiming impactTiming = new();
    private PvpMatchStats stats = new();
    private PvpMatchDiagnostics diagnostics = new();
    private volatile uint statsOwner;
    private uint statsZone;
    private bool statsDirty, completed;
    private long lastReportUpdate;
    private string currentStats = "", previousStats = "";
    internal string MatchReport => currentStats.Length > 0 ? currentStats :
        previousStats.Length > 0 ? previousStats : "还没有对战记录。狼狱练习不计入比赛。";

    private void QueueEffectConfirmation(uint target, uint global, int index)
    {
        SettleLimitDamage(target, global, index);
        if (statsOwner == 0 || global == 0 || target is 0 or 0xE0000000 || target == statsOwner) return;
        lock (replies)
        {
            if (statsOwner == 0 || confirmations.Count >= 512) return;
            confirmations.Enqueue(new(Environment.TickCount64, target, global, index));
        }
    }

    private void QueueReply(PvpMatchStats.Reply reply, uint pet = 0, uint[]? victims = null,
        PvpImpactTiming.Outcome[]? outcomes = null)
    {
        lock (replies)
        {
            if (statsOwner == 0 || replies.Count >= 128) return;
            replies.Enqueue(new(reply, pet, victims, outcomes));
        }
    }

    // The existing receiver may run outside the framework. Copy numeric values
    // only; verify ownership of pet effects back on the framework thread.
    internal void ObserveResult(uint source, ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects,
        FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId* targetEntityIds)
    {
        if (header != null && header->ActionType == 1 && header->SourceSequence != 0 &&
            PvpAllLimits.IsLimit(header->ActionId))
            useSound.Confirm(source, header->ActionId, header->SourceSequence, Environment.TickCount64);
        QueueReview(source, header, effects, targetEntityIds);
        QueueTacticalEffect(source, header, effects, targetEntityIds);
        QueueLimitDamage(source, header, effects, targetEntityIds);
        var owner = statsOwner;
        if (owner == 0 || header == null || header->ActionType != 1) return;
        ProtectionEffect(source, header, effects, targetEntityIds);
        var at = Environment.TickCount64;
        if (source != owner && PvpGuardWatch.IsGuard(header->ActionId))
        {
            if (guardActions.Count < 128 && (header->SourceSequence != 0 || header->NumTargets > 0 &&
                targetEntityIds != null && effects != null))
            {
                var key = header->SourceSequence != 0 ? header->SourceSequence :
                    header->GlobalSequence == 0 ? 0UL : (1UL << 32) | header->GlobalSequence;
                guardActions.Enqueue((source, at, key));
            }
            return;
        }
        if (source != owner && header->ActionId != 29413 &&
            (header->SourceSequence != 0 || PvpMatchStats.SummonFor(header->ActionId) == 0)) return;
        var hits = 0;
        uint[]? victims = null;
        PvpImpactTiming.Outcome[]? outcomes = null;
        var track = source == owner && header->SourceSequence != 0 && targetEntityIds != null &&
            PvpGuardImpact.Valuable(header->ActionId);
        long damage = 0, sourceHeal = 0;
        var scale = header->ActionId is 39187 or 39188;
        var ninja = header->ActionId is 29515 or 29516;
        var ninjaEffect = PvpMatchStats.NinjaEffect.None;
        var one = header->NumTargets == 1 && targetEntityIds != null;
        var marker = scale && one && effects != null && targetEntityIds[0].ObjectId == owner;
        var white = source == owner && targetEntityIds != null &&
            header->ActionId is PvpWhiteMagePolicy.Cure or PvpWhiteMagePolicy.Miracle;
        var effect = PvpMatchStats.WhiteEffect.None;
        var recipient = ninja && one && targetEntityIds[0].ObjectId != owner ? targetEntityIds[0].ObjectId : 0u;
        var scream = header->ActionId == PvpWarriorPolicy.Scream && header->SourceSequence == 0;
        PvpMatchStats.ScreamEffects control = default;
        if (effects != null)
            for (int i = 0; i < Math.Min(32, (int)header->NumTargets); ++i)
            {
                var before = damage;
                var resolved = false;
                foreach (var e in effects[i].Effects)
                {
                    if (scream) control.Observe(i, e.Type, e.Value, e.Param4);
                    if (white && effect == PvpMatchStats.WhiteEffect.None)
                    {
                        effect = PvpMatchStats.DecodeWhite(header->ActionId, e.Type, e.Value, e.Param4);
                        if (effect != PvpMatchStats.WhiteEffect.None) recipient = targetEntityIds[i].ObjectId;
                    }
                    if (scale)
                    {
                        if (e.Type != 0) marker = false;
                        sourceHeal += PvpMatchStats.ScaleHealing(e.Type, e.Value, e.Param3, e.Param4);
                    }
                    if (source == owner && header->ActionId == PvpAbilityPolicy.Recuperate)
                        sourceHeal += PvpSelfHeal.Effect(e.Type, e.Value, e.Param3, e.Param4,
                            targetEntityIds != null && targetEntityIds[i].ObjectId == owner);
                    if ((e.Param4 & 0x80) != 0) continue;
                    if (e.Type == 4 && source == owner && targetEntityIds != null &&
                        header->ActionId is PvpWhiteMagePolicy.Cure or PvpWhiteMagePolicy.CureArea &&
                        targetEntityIds[i].ObjectId == owner)
                        sourceHeal += e.Value + ((e.Param4 & 0x40) != 0 ? e.Param3 << 16 : 0);
                    if (ninja && one)
                    {
                        var slot = PvpMatchStats.NinjaSlot(e.Type, e.Param4);
                        if (slot == PvpMatchStats.NinjaEffect.Execute || ninjaEffect == PvpMatchStats.NinjaEffect.None ||
                            slot == PvpMatchStats.NinjaEffect.Damage && ninjaEffect != PvpMatchStats.NinjaEffect.Execute)
                            ninjaEffect = slot;
                    }
                    resolved |= e.Type is 1 or 2 or 3 or 5 or 6 or 7;
                    if (e.Type is 3 or 5 or 6)
                        damage += e.Value + ((e.Param4 & 0x40) != 0 ? e.Param3 << 16 : 0);
                }
                if (resolved && source == owner && targetEntityIds != null)
                {
                    outcomes ??= new PvpImpactTiming.Outcome[Math.Min(32, (int)header->NumTargets)];
                    outcomes[i] = new(targetEntityIds[i].ObjectId, i, damage > before);
                }
                if (damage <= before) continue;
                if (track)
                {
                    victims ??= new uint[Math.Min(32, (int)header->NumTargets)];
                    victims[hits] = targetEntityIds[i].ObjectId;
                }
                ++hits;
            }
        if (source != owner && damage == 0) return;
        QueueReply(new(at, header->ActionId, header->SourceSequence,
            Hits: hits, Damage: damage, ScreamTargets: control.Count, White: effect, EffectTarget: recipient,
            Global: header->GlobalSequence, SourceHeal: sourceHeal, SelfMarker: marker, Ninja: ninjaEffect),
            source == owner ? 0 : source, victims, outcomes);
    }

    private uint tracedAction, tracedSequence;
    private long tracedAt;

    // Framework snapshots only. The network callback never accesses live
    // objects, and a missing victim is not evidence that the player died.
    private void TraceNinjaHealth(long at, uint id, uint sequence, uint target, string stage)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics || statsOwner == 0 || statsZone != client.TerritoryType) return;
        var health = objects.SearchById(target) is IPlayerCharacter { Address: not 0 } pc && pc.EntityId == target
            ? $"{pc.CurrentHp}/{pc.MaxHp}，护盾 {pc.ShieldPercentage}%，{(pc.IsDead ? "已见倒地" : "未见倒地")}"
            : "当前不可见";
        log.Information("[进攻判断] 星遁天诛 {Action} 请求序号 {Sequence}，{Stage}，事件后 {Delay} 毫秒采样，目标 {Health}。仅为本地观察。",
            id, sequence, stage, Math.Max(0, Environment.TickCount64 - at), health);
    }

    private void TraceOffense(long at, uint id, uint sequence, ulong target)
    {
        if (id is 29515 or 29516)
        {
            TraceNinjaHealth(at, id, sequence, (uint)target, pressed ? "一键请求" : "自动请求");
            return;
        }
        if (target == 0 || at < nextOffenseLog && id != PvpMachinistPolicy.Spite || !Preferences.Current.PvpOffenseDiagnostics ||
            !AutomaticOffense || objects.SearchById(target) is not IPlayerCharacter enemy) return;
        nextOffenseLog = at + 3000;
        if (id == PvpMachinistPolicy.Spite && objects.LocalPlayer is { } actor)
        {
            Span<uint> own = stackalloc uint[64], targetStates = stackalloc uint[64];
            var self = own[..CopyStatuses(actor, own)];
            var delay = Preferences.Current.PvpImpactPrediction ? SpiteHorizon() : 0;
            var taken = SpiteTaken(enemy, targetStates[..CopyStatuses(enemy, targetStates)], self, delay, at);
            var limit = Preferences.Current.PvpImpactPrediction ?
                PvpImpactProtection.SpiteLimit(client.TerritoryType, enemy.ClassJob.RowId, self) : 40000;
            log.Information("[进攻判断] [魔弹斩杀线] 已请求 #{Sequence}，区域 {Zone}，目标职业 {Job}，体力 {Hp}，盾 {Shield}%，估算伤害 {Damage:F0}，增伤核对时距 {Delay} 毫秒，游戏确认与扣血另核。",
                sequence, client.TerritoryType, enemy.ClassJob.RowId, enemy.CurrentHp, enemy.ShieldPercentage, limit * taken, delay);
        }
        tracedAction = id;
        tracedSequence = sequence;
        tracedAt = at;
        var reason = Preferences.Current.PvpPreferSelected && visibleTarget() == target ? "手选优先" :
            Preferences.Current.PvpPrioritizeElixir && DrinkingElixir(enemy) ? "圣灵药优先" : "自动选敌";
        var sources = finisherHistory.TryGetValue(target, out var policy) ? policy.Sources(at) : 0;
        log.Information("[进攻判断] 自动请求 {Action} 序号 {Seq}，{Reason}，目标体力 {HP}/{Max}，护盾 {Shield}%，近期其他伤害来源 {Sources}（最多计 4），同招典型延迟 {Delay} 毫秒（0 表示样本不足）。",
            id, sequence, reason, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, sources, impactTiming.Typical(id));
    }

    private void DrainReplies()
    {
        DrainGuardActions();
        while (true)
        {
            ObservedReply entry;
            lock (replies)
                if (!replies.TryDequeue(out entry)) break;
            var (reply, pet, victims, outcomes) = entry;
            if (pet == 0 && healingTiming.Sequence != 0)
                healingTiming.Reply(reply.At, reply.Action, reply.Sequence, reply.Error, reply.SourceHeal > 0);
            if (pet == 0)
                impactTiming.Receive(reply.At, reply.Action, reply.Sequence, reply.Error, reply.Global, outcomes);
            if (pet != 0)
            {
                if (objects.SearchById(pet)?.OwnerId != statsOwner) continue;
                reply = reply.Action == 29413 ? reply with { OwnedTurret = true } : reply with { OwnedPet = true };
            }
            if (pet == 0 && reply.Sequence != 0)
            {
                departure = departure.Receive(statsOwner, statsZone, reply);
                warriorTiming.ObserveReply(reply.Sequence, reply.At);
                ObserveDefenseReply(reply);
                if (reply.Action == PvpMachinistPolicy.Bio && toolReceipt.At != 0 &&
                    toolReceipt.Seq == reply.Sequence && reply.At - toolReceipt.At is >= 0 and <= 3000 &&
                    toolReceipt.Owner == statsOwner && toolReceipt.Zone == statsZone)
                {
                    if (reply.Error == 0) toolReceipt.Confirmed = true;
                    else
                    {
                        if (Preferences.Current.PvpOffenseDiagnostics)
                            log.Information("[机工士] [工具推进] 毒菌 #{Seq} 被拒绝，错误码 {Code}。", reply.Sequence, reply.Error);
                        toolReceipt = default;
                    }
                }
                ResolveCastSafety(reply);
                if (victims != null && statsZone == client.TerritoryType)
                    foreach (var id in victims.AsSpan(0, reply.Hits))
                        if (id is not (0 or 0xE0000000) && objects.SearchById(id) is IPlayerCharacter
                            { Address: not 0, IsDead: false, CurrentHp: > 0 } pc) ObserveGuard(pc, Environment.TickCount64);
                if (guardHits.Resolve(reply.At, reply.Action, reply.Sequence, reply.Error, victims, guardWatch))
                    statsDirty = true;
            }
            if (!stats.Receive(reply)) continue;
#if JOURNAL
            JournalReply(reply);
#endif
            if (pet == 0 && reply.Action == PvpDancerPolicy.Limit && reply.Sequence != 0)
                dancerLimitAt = reply.Error == 0 && AutomaticOffense && AllSkills &&
                    Preferences.Current.PvpSmartLimit ? reply.At : 0;
            if (pet == 0 && reply.Error == 0 && reply.Sequence != 0 &&
                reply.Action is PvpSagePolicy.Dosis or PvpSagePolicy.EukrasianDosis)
                sageTiming.Confirm(reply.Action, reply.At);
            if (stats.NinjaReceipt is { } nin)
            {
                var stage = reply.Error != 0 ? $"游戏拒绝 {reply.Error}" :
                    reply.Sequence == 0 ? "无序号效果推定" :
                    stats.LastAttribution != null ? "游戏确认并见效果" : "游戏确认";
                TraceNinjaHealth(reply.At, reply.Action, nin.Sequence, nin.Target, stage);
            }
            if (stats.LastAttribution is { } credit && Preferences.Current.PvpOffenseDiagnostics)
                log.Information("[进攻判断] 技能 {Parent} 请求序号 {Seq}，请求后 {Delay} 毫秒见效果 {Action} 全局序号 {Global}，{Mode}，{Outcome}，命中 {Hits}，伤害效果 {Damage}，自身回复效果 {Heal}。实际体力和击杀另核。",
                    credit.Parent, credit.Sequence, credit.Delay, reply.Action, reply.Global, reply.Sequence == 0 ? "无序号推定" : "编号回执",
                    credit.Outcome, reply.Hits, reply.Damage, reply.SourceHeal);
            if (pet == 0) ResolveSight(reply);
            if (pet == 0 && reply.Sequence != 0 && reply.Sequence == tracedSequence &&
                reply.Action == tracedAction && reply.At - tracedAt is >= 0 and <= 6000)
            {
                tracedSequence = 0;
                if (Preferences.Current.PvpOffenseDiagnostics)
                    log.Information("[进攻判断] 技能 {Action} 序号 {Seq}，{Result}，错误码 {Error}，请求后 {Delay} 毫秒，伤害效果合计 {Value}，目标实际扣血另核。",
                        reply.Action, reply.Sequence, reply.Error == 0 ? "游戏确认" : "游戏拒绝",
                        reply.Error, reply.At - tracedAt, reply.Damage);
            }
            if (pet == 0 && reply.Action == PvpAbilityPolicy.Sprint)
                SprintReply(reply);
            if (pet == 0) whiteCast.Resolved(reply.Action, reply.Sequence);
            if (stats.AidRecheckAt is long at)
            {
                // The failed patient still has its own sight/range backoff.
                nextSupport = Math.Min(nextSupport, at);
                if (retryFull.TryGetValue(reply.Action, out var retry)) retryFull[reply.Action] = Math.Min(retry, at);
                if (nextSupplement.TryGetValue(reply.Action, out var supplement))
                    nextSupplement[reply.Action] = Math.Min(supplement, at);
            }
            if (reply.Error == 579 && nextSupplement.TryGetValue(reply.Action, out var normal))
                nextSupplement[reply.Action] = stats.SupplementReadyAt(reply.Action, normal);
            warriorTiming.Receive(reply);
            if (reply.Action == PvpPaladinPolicy.Confiteor && reply.Error == 0 && reply.Sequence != 0)
                lastConfiteorConfirmed = reply.At;
            statsDirty = true;
            if (reply.Error != 0 && reply.Action != PvpAbilityPolicy.Sprint)
                log.Information("[PvP] 自动技能 {Action} 被游戏拒绝，返回值 {Code}。", reply.Action, reply.Error);
        }
        // A BossMod confirmation can already be queued when the damage event is drained.
        lock (replies)
            while (confirmations.TryDequeue(out var confirmation)) impactTiming.Confirm(confirmation);
    }

    internal void ObserveManualAttack(uint id, ulong target, ushort sequence)
    {
        if (statsOwner == 0 || !PvpGuardImpact.Valuable(id)) return;
        var now = Environment.TickCount64;
        if (objects.SearchById(target) is IPlayerCharacter { Address: not 0 } pc) ObserveGuard(pc, now);
        guardHits.Track(now, id, sequence, (uint)target, true);
        TrackProtection(now, id, sequence, (uint)target, true);
    }

    private bool RecordAttempt(ActionManager* manager, uint action, long now, ushort previous, bool sent,
        ulong victim = 0, long requestAt = 0, bool ground = false, PvpTargetRetry.Aim aim = default,
        string? movePurpose = null)
    {
        var seq = manager->LastUsedActionSequence;
        if (pressed)
            log.Information("[一键连招] 单次提交 {Action}，本地受理 {Accepted}，新请求序号 {Sequence}，确认另计。",
                action, sent, previous == seq ? 0u : seq);
        if (sent && statsOwner != 0 && seq != previous)
        {
            var at = requestAt == 0 ? now : requestAt;
            whiteCast.Submitted(at, action, seq);
            if (action is PvpWhiteMagePolicy.Cure or PvpWhiteMagePolicy.CureArea && AutomaticOffense)
                healingTiming.Submit(at, action, seq, aim.Target, statsOwner);
            TrackCastSafety(at, action, seq);
            RecordSightRequest(at, action, seq, aim);
            guardHits.Track(at, action, seq, (uint)victim, false);
            // Ground placements have an aiming reference, not a primary victim.
            if (!ground && (uint)victim != statsOwner && victim != 0)
            {
                var auto = AutomaticOffense;
                impactTiming.Track(at, action, seq, (uint)victim, auto && Preferences.Current.PvpComboFollow);
                if (auto) ObserveTeamRequest(at, action, seq, victim);
                TraceOffense(at, action, seq, victim);
                TraceMachinistChoice(at, action, seq, victim);
                TrackProtection(at, action, seq, (uint)victim, false);
            }
        }
        if (sent && statsOwner != 0 && seq != previous && (AllSkills || CurrentJob == PvpWarriorPolicy.Job))
            warriorTiming.Submit(now, action, seq);
        sprintWindow.Reset();
        if (action is 29515 or 29516 && aim.Target == 0) aim = aim with { Target = victim };
        if (!sent && (previous != seq || manager->ActionQueued))
            stats.Uncertain(now, action);
        else stats.Submit(now, action, previous == seq ? 0u : seq, sent, aim);
#if JOURNAL
        JournalAttempt(action,sent,previous!=seq,ground,aim,movePurpose);
#endif
        if (action == PvpAbilityPolicy.Sprint)
            SprintAttempt(now, sent, previous != seq);
        statsDirty = true;
        return sent;
    }

    private void RefreshMatch(long now)
    {
        if (statsOwner != 0)
        {
            DrainReplies();
            if (!client.IsLoggedIn || client.TerritoryType != statsZone || !client.IsPvP)
                FinishMatch();
            else if (now - lastReportUpdate >= (statsDirty ? 500 : 1000))
            {
                currentStats = ReportText(false);
                statsDirty = false;
                lastReportUpdate = now;
            }
        }
        if (completed || !client.IsLoggedIn || !InPvpFight ||
            (!RotationEnabled && !Preferences.Current.PvpManualGuard && statsOwner == 0 &&
             !(Mode == PvpControlMode.OneKey && CurrentJob == PvpWhiteMagePolicy.Job))) return;
        if (statsOwner == 0 && objects.LocalPlayer is { EntityId: > 0 and not 0xE0000000 } player)
        {
            statsZone = client.TerritoryType;
            statsOwner = player.EntityId;
        }
        if (statsOwner == 0) return;
        var gauge = LimitBreakController.Addresses.Instance.Value != 0 ? LimitBreakController.Instance() : null;
        diagnostics.SampleGauge(now, gauge == null ? 0 : gauge->CurrentUnits, gauge == null ? 0 : gauge->BarUnits,
            condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted]);
        SampleGaugeProbe(now, gauge == null ? 0 : gauge->CurrentUnits, gauge == null ? 0 : gauge->BarUnits);
        try { rejectObserver.Refresh(now); }
        catch (Exception e) { log.Debug("[PvP] 拒绝统计暂不可用。{Error}", DiagnosticPrivacy.Error(e)); }
    }

    private string ReportText(bool finished)
    {
        if (stats.Rows.Count == 0 && diagnostics.Capacity == 0 && !diagnostics.HasChecks &&
            !guardHits.HasHits && !protection.HasRequests) return "";
        var text = new StringBuilder(finished ? "上一场" : "本场");
        if (statsZone == PvpTargetPolicy.Den) text.Append("单挑");
        var rows = stats.Rows.Values;
        text.Append($"自动操作　尝试 {rows.Sum(x => x.Attempts)}　确认 {rows.Sum(x => x.Confirmed)}")
            .Append($"　拒绝 {rows.Sum(x => x.LocalRejects + x.ServerRejects)}　未确认 {rows.Sum(x => x.Unknown)}")
            .Append($"　命中 {rows.Sum(x => x.Hits)}　伤害 {rows.Sum(x => x.Damage):N0}");
        var gaugeText = diagnostics.GaugeText + stats.ScreamText + stats.WhiteEffects + stats.SpecialText;
        text.AppendLine().Append(gaugeText);
        text.AppendLine().Append(diagnostics.ElixirText());
        var rotation = diagnostics.RotationText();
        if (stats.Execution.Attempts > 0) rotation += "  " + stats.ExecutionText;
        text.AppendLine().Append(rotation);
        text.AppendLine().Append("技能　尝试 / 确认 / 本地拒绝 / 游戏拒绝 / 未确认 / 命中人次 / 伤害");
        var sheet = data.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        var table = new List<MatchLine>();
        IEnumerable<uint> skills = stats.Rows.Keys;
        if (skills.Any(PvpMachinistPolicy.PlayerSkill))
            skills = skills.Union([PvpMachinistPolicy.Scatter, PvpMachinistPolicy.Turret, PvpMachinistPolicy.Spite]);
        if (stats.Rows.Keys.Any(id => sheet.GetRowOrDefault(id) is { IsPvP: true, ClassJob.RowId: Smn.Job }))
            skills = skills.Union([Smn.Bahamut, Smn.Phoenix]);
        foreach (var id in skills.Order())
        {
            var r = stats.Rows.GetValueOrDefault(id) ?? new PvpMatchStats.Row();
            var name = sheet.GetRowOrDefault(id)?.Name.ExtractText(useSoftHyphen: false);
            if (id is 29515 or 29516) name += id == 29515 ? "（首发）" : "（追击）";
            table.Add(new(name ?? id.ToString(), r.Attempts, r.Confirmed, r.LocalRejects,
                r.ServerRejects, r.Unknown, r.Hits, r.Damage));
            text.AppendLine().Append($"{name ?? id.ToString()}　{r.Attempts} / {r.Confirmed} / {r.LocalRejects} / {r.ServerRejects} / {r.Unknown} / {r.Hits} / {r.Damage:N0}");
        }
        if (!rejectObserver.Bound) text.AppendLine().Append("未接入游戏拒绝事件，缺少回执的请求列为未确认。");
        var guard = guardHits.Describe(id => sheet.GetRowOrDefault(id)?.Name.ExtractText(useSoftHyphen: false) ?? id.ToString());
        if (guard.Length > 0) text.AppendLine().Append(guard);
        var timing = impactTiming.Describe(id => sheet.GetRowOrDefault(id)?.Name.ExtractText(useSoftHyphen: false) ?? id.ToString(),
            rejectObserver.EffectBound, Preferences.Current.PvpImpactPrediction);
        var protectionText = ProtectionSummary();
        var evidence = GaugeProbeSummary() + (protectionText.Length > 0 ? Environment.NewLine + protectionText : "");
        text.AppendLine().Append(timing).AppendLine().Append(evidence);
        var view = new MatchView(finished, table.OrderByDescending(r => r.Damage).ToArray(),
            gaugeText, diagnostics.ElixirText(), rotation, rejectObserver.Bound)
            { Guard = guard, Timing = timing, Evidence = evidence, Duel = statsZone == PvpTargetPolicy.Den };
        if (finished) previousView = view;
        else currentView = view;
        return text.ToString();
    }

    private void FinishMatch()
    {
        try
        {
            if (statsOwner != 0)
            {
                DrainReplies();
                RefreshProtection(Environment.TickCount64, true);
                ReportSprint(Environment.TickCount64, true);
                if (stats.Rows.Count != 0 || diagnostics.Peak > 0 || diagnostics.HasChecks || guardHits.HasHits ||
                    protection.HasRequests)
                {
                    previousStats = ReportText(true);
                    log.Information("[PvP] {Stats}", previousStats.ReplaceLineEndings(" | "));
                }
            }
        }
        catch (Exception ex) { log.Debug("[PvP] 结算统计中断。{Error}", DiagnosticPrivacy.Error(ex)); }
        finally
        {
#if JOURNAL
            if(statsOwner!=0 && journalZone!=0 && statsZone==journalZone)
                foreach(var (skill,row) in stats.Rows)
                    JournalNotice("本场技能统计",$"技能 {skill}，尝试 {row.Attempts}，编号确认 {row.Confirmed}，"+
                        $"本地未受理 {row.LocalRejects}，游戏拒绝 {row.ServerRejects}，未确认 {row.Unknown}，"+
                        $"命中 {row.Hits}，总伤害 {row.Damage}");
            JournalFinish();
#endif
            statsOwner = statsZone = 0;
            dancerLimitAt = 0;
            lock (replies)
            {
                replies.Clear();
                confirmations.Clear();
            }
            impactTiming = new();
            ResetGaugeProbe();
            ResetProtection();
            guardActions.Clear();
            guardWatch = new();
            guardHits = new();
            nextGuardPrune = nextManualGuardScan = 0;
            stats = new();
            diagnostics = new();
            sprintReport = new();
            sprintWindow.Clear();
            statsDirty = false;
            lastReportUpdate = 0;
            currentStats = "";
            currentView = null;
            try { rejectObserver.Dispose(); }
            catch (Exception ex) { log.Debug("[PvP] 拒绝观察已停止。{Error}", DiagnosticPrivacy.Error(ex)); }
        }
    }

    private void OnZone(uint _)
    {
        FinishReview("切换区域");
        reviewFailed = false;
        nextReviewSample = 0;
        limitSound?.Reset();
        useSound.Reset();
        originalMapZone = 0;
        ReleaseField();
        distanceLens = null;
        ResetMapFrame();
        scene.Reset();
        ResetAwareness();
        wrathMode.ZoneChanged();
        icon.Clear();
        iconReady = false;
        nextIconProbe = 0;
        FinishMatch();
        ResetFight();
    }

    private void ResetFight()
    {
        ResetControl();
        whiteCast.Reset();
        healingTiming.Reset();
        ResetSageTiming();
        ResetRide();
        dashIntents.Clear();
        departure = default;
        completed = false;
        cadence.Reset();
        burst.Reset();
        rejectedAction = pendingObservation = 0;
        retryRejected = nextFace = 0;
        waitingForTurn = false;
        restWindow.Reset();
        cometWindow.Reset();
        summonerStand.Reset();
        nextSummonerCheck = 0;
        sprintWindow.Clear();
        ResetMachinist();
        nextSupplement.Clear();
        ResetFullRotation();
        lastConfiteorRequest = lastConfiteorConfirmed = 0;
        ResetWarrior();
        nextScream = nextSpite = nextTurret = holdUntil = nextTick = 0;
    }

    private void OnCompleted(IDutyStateEventArgs _)
    {
        if (client.TerritoryType == PvpTargetPolicy.Den || !client.IsPvPExcludingDen && statsOwner == 0) return;
        completed = true;
        ResetControl();
        EndElixirPursuit();
        departure = default;
        FinishReview("对局结束");
        limitSound?.Reset();
        useSound.Reset();
        ReleaseField();
        ResetMapFrame();
        ResetAwareness();
        FinishMatch();
    }

    private void ResetMachinist()
    {
        ResetFinisher();
        localRetry.Clear();
        sight.Clear();
        Array.Clear(sightRequests);
        tracedSequence = 0;
        ResetTurret();
    }
}
