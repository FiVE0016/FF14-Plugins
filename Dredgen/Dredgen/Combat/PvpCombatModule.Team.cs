using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;
using Mch = LocalToolkit.PvpMachinistPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextTeamTrace, teamEpoch;
    private (ulong Id, long At) wildfireTarget;

    // This only ranks viable offensive candidates. Never write the player's target.
    private void RankTeamTarget(IPlayerCharacter enemy, uint action, long now, ref Rank rank)
    {
        var cfg = Preferences.Current;
        var team = cfg.PvpTeamAssist && cfg.PvpFocusFire && cfg.PvpSmartFocus && AllSkills;
        var last = impactTiming.LastHit;
        var follow = cfg.PvpComboFollow && last.Target == enemy.EntityId && last.At > teamEpoch &&
            now - last.At is >= 0 and <= PvpTeamPolicy.AfterHitMs;
        var read = cfg.PvpResourceRead && AllSkills;
        var slow = cfg.PvpSmartFinisher && (action == Mch.Spite || action == PvpNinjaExecution.Opener);
        var threat = cfg.PvpHighThreat && AllSkills ? Threats.Priority(enemy.EntityId, now) : 0;
        if (!team && !follow && !read && !slow && threat == 0) return;
        var seen = Awareness.Evidence(enemy.EntityId, now);
        var coordinated = team ? PvpTeamPolicy.Team(rank.Focus, seen, false) : 0;
        var risk = rank.Late || (slow || follow || coordinated > 0) && FinisherAtRisk(enemy, action, now, 0);
        var key = follow && (PvpAllLimits.IsLimit(last.Action) || last.Action == Mch.Spite);
        // A late forecast is never a veto on an otherwise valid basic attack.
        rank = rank with
        {
            Team = risk ? 0 : coordinated,
            Threat = risk ? 0 : threat,
            Follow = follow ? PvpTeamPolicy.Follow(now, last.At, rank.Hp, key, risk) : 0,
            Opening = read ? PvpTeamPolicy.Opening(seen, enemy.CurrentMp, enemy.MaxMp, rank.Hp, risk) : 0,
            Focus = team && risk ? 0 : rank.Focus,
            Late = risk || rank.Late,
            Lethal = !risk && rank.Lethal
        };
    }

    private void ObserveTeamRequest(long at, uint action, uint sequence, ulong id)
    {
        var cfg = Preferences.Current;
        if (cfg.PvpThreatDiagnostics && cfg.PvpHighThreat && AllSkills && id != 0 &&
            weightChange.Action == action && weightChange.Target == id)
        {
            var change = weightChange;
            weightChange = default;
            log.Information("[战场威胁] 同轮威胁加权改变首选，自动请求 {Action} #{Sequence}，职业 {Before}→{After}，有效体力 {OldHp:F0}→{NewHp:F0}，同档威胁 {OldRank}→{NewRank}，仅已核实候选。游戏确认另计。",
                action, sequence, change.Before, change.After, change.BeforeHp, change.AfterHp, change.BeforeWeight, change.AfterWeight);
        }
        if (cfg.PvpThreatDiagnostics && cfg.PvpHighThreat && AllSkills && id != 0 && at >= nextPriorityLog)
            TraceThreatRequest(at, action, sequence, (uint)id);
        if (action == Mch.Wildfire && cfg.PvpComboFollow && cfg.PvpMachinistFollow)
            wildfireTarget = (id, at);
        if (!cfg.PvpOffenseDiagnostics || !cfg.PvpTeamAssist && !cfg.PvpResourceRead && !cfg.PvpComboFollow ||
            id == 0 || objects.SearchById(id) is not IPlayerCharacter target ||
            !EligibleEnemy(client.TerritoryType, target)) return;
        var previous = impactTiming.LastHit;
        var follow = cfg.PvpComboFollow && previous.At > teamEpoch && previous.Target == target.EntityId &&
            at - previous.At is >= 0 and <= PvpTeamPolicy.AfterHitMs && target.CurrentHp <= 12000;
        if (at < nextTeamTrace && !follow) return;
        nextTeamTrace = at + 2600;
        var seen = Awareness.Evidence(target.EntityId, at);
        log.Information("[进攻判断] [协同] 自动请求 {Action} #{Sequence}，目标职业 {Job}，友方选中 {Aiming}，近期主目标伤害来源 {Sources}，体力 {HP}，盾 {Shield}%，MP {Mp}，距上次观察防御/净化/极限 {Guard:F1}/{Purify:F1}/{Limit:F1} 秒（负数未知），此前低血跟进 {Follow}。确认与效果另核。",
            action, sequence, target.ClassJob.RowId, seen.Aiming, seen.Striking, target.CurrentHp,
            target.ShieldPercentage, target.CurrentMp, seen == default ? -1 : seen.GuardAgo, seen == default ? -1 : seen.PurifyAgo,
            seen == default ? -1 : seen.LimitAgo, follow);
        if (follow)
            log.Information("[进攻判断] [补刀] 上一击 {Action} #{Sequence}，效果距今 {Elapsed} 毫秒，配对推定 {Inferred}，收到目标效果确认 {Applied}。本次请求不代表击杀。",
                previous.Action, previous.Sequence, at - previous.At, previous.Inferred, previous.Applied);
    }

    private bool TryWildfireFollow(ActionManager* manager, Field f, ReadOnlySpan<uint> self, ReadOnlySpan<uint> actions)
    {
        var cfg = Preferences.Current;
        if (!cfg.PvpMachinistFollow || !cfg.PvpComboFollow || !AutomaticOffense ||
            !self.Contains(2018u) || f.SelectedEnemy != null || f.ElixirEnemy != null ||
            wildfireTarget.Id == 0 || f.Now - wildfireTarget.At is < 0 or > 10000 ||
            objects.SearchById(wildfireTarget.Id) is not IPlayerCharacter
                { IsDead: false, IsTargetable: true, Address: not 0, CurrentHp: > 0 } enemy ||
            !OwnWildfire(f.Player.EntityId, enemy, out var left, out var stacks) || HasActiveGuard(enemy))
            return false;
        var boosted = f.Gcd == 0 ? Mch.BoostedTool(self, actions) : 0;
        var sheet = data.GetExcelSheet<Skill>();
        // Respect the existing resolved buttons, weaving rules and tool transformations.
        // A bad rifle path can still leave a shorter or instant builder available.
        foreach (var id in actions)
        {
            if (!Mch.CanBuild(id) || sheet.GetRowOrDefault(id) is not { CanTargetHostile: true, TargetArea: false } row ||
                !CanTry(manager, f, row)) continue;
            var gcd = row.CooldownGroup == 58 || row.AdditionalCooldownGroup == 58;
            if (!gcd && (!cfg.PvpAutoAbilities || f.Gcd > 0 && !PvpAbilityPolicy.Weave(f.Gcd))) continue;
            var delay = cfg.PvpImpactPrediction ? impactTiming.Typical(id) : 0;
            var edge = DirectedEdge(f.Player, enemy);
            var risk = id == Mch.Basic && cfg.PvpOffenseRecheck && cfg.PvpMovingSight &&
                Mch.RifleRisk(edge, RifleSpeed(f.Player, enemy, edge, f.Now));
            if (!PvpTeamPolicy.Build(true, false, risk, false, boosted != 0 && boosted != id,
                    id, left, stacks, delay) || FinisherAtRisk(enemy, id, f.Now, delay) ||
                CheckDirected(f.Player, enemy, row).Result != PvpAttackRange.Result.Reachable ||
                CheckMovingSight(f.Player, enemy, row, f.Now, false).Risk) continue;
            if (TryOffensiveButton(manager, f, self, id, buildOn: enemy.GameObjectId) || waitingForTurn)
            {
                TraceWildfire(f.Now, id, "优先跟进候选，受理与效果另核", left, stacks);
                return true;
            }
        }
        return false;
    }
}
