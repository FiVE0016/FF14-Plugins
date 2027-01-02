#if JOURNAL
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // Framework-side observations only. Do not serialize game objects, Rank,
    // Aim, Reply or UI status strings: they can contain private identifiers.
    private uint journalZone, journalJob;
    private BattleArchive.HealSampler journalHeals;
    private long journalNextFrame, journalNextDamage;
    private int journalAttempts, journalOneKey, journalRefused, journalConfirmed, journalRejected, journalDeaths;
    private int journalReceivedHits, journalDealtHits;
    private uint journalLastIncoming, journalLastOutgoing;
    private long journalReceived, journalDealt;
    private bool journalDown, journalRetreat, journalHold, journalSolver;
    private PvpPursuitInput journalYield;
    private string journalDrive = "";
    private readonly BattleArchive.ExternalSamples journalExternal = new();
    private string journalPause = "";
    private enum Feed
    {
        Candidate, Check, Pause, Move, Pursuit, Route, Problem, Attempt, Reply, Rest, Cleanse,
        Track, Steering, Yield, Resume, RouteRequest, RouteUpdate, RouteActive, RouteEnd, Turn, DashTurn, DashRequest, DashReply, Count
    }
    private readonly long[] journalNext = new long[(int)Feed.Count];

    private bool JournalDue(Feed kind, int interval)
    {
        if (journalZone == 0) return false;
        long now = Environment.TickCount64;
        if (now < journalNext[(int)kind]) return false;
        journalNext[(int)kind] = now + interval;
        return true;
    }

    private void JournalNotice(string label, string detail = "", bool fault = false, string source = "Dredgen")
    {
        if (journalZone == 0 || fault && !JournalDue(Feed.Problem,3000)) return;
        try { global::JourneyJournal.Note(label,detail,fault,source:source); }
        catch (Exception) { }
    }

    internal void JournalPanel(string operation) => JournalNotice("面板操作", operation, source:"玩家输入");

    // DREDGEN asks the client to face or cast and delegates walking to a route
    // provider. None of these operations writes a movement axis directly.
    private void JournalMotion(Feed channel, string action, string detail, int interval = 350)
    {
        try
        {
            if (!previewing && global::JourneyJournal.Enabled && JournalDue(channel, interval))
                global::JourneyJournal.Motion(action, detail, zone: journalZone);
        }
        catch (Exception) { }
    }

    private static string JournalDashKind(PvpDisplacementKind kind) => kind switch
    {
        PvpDisplacementKind.Enemy => "对敌突进",
        PvpDisplacementKind.Backstep => "对敌后跃",
        PvpDisplacementKind.Protect => "保护位移",
        PvpDisplacementKind.Ally => "目标位移",
        PvpDisplacementKind.Forward => "向前突进",
        PvpDisplacementKind.Backward => "向后跳跃",
        PvpDisplacementKind.Ground => "地面位移",
        PvpDisplacementKind.Return => "返回原点",
        _ => "位移"
    };

    private static bool? JournalMoving()
    {
        try
        {
            var map = AgentMap.Instance();
            return map == null ? null : map->IsPlayerMoving;
        }
        catch (Exception) { return null; }
    }

    // Do not query action readiness here. A skipped check is distinct from
    // status 0 (ready) and an unmeasured cooldown is distinct from zero.
    private void JournalHeal(long now, IPlayerCharacter player, string reason, bool? moving = null,
        uint? status = null, float remaining = -1, string result = "跳过")
    {
        if (journalZone == 0 || previewing || !global::JourneyJournal.Enabled) return;
        try
        {
            var cfg = Preferences.Current;
            var observation = new BattleArchive.HealDecision(player.CurrentHp, player.MaxHp, player.CurrentMp,
                player.MaxMp, cfg.PvpAutoRecuperate, cfg.PvpHealThreshold, cfg.PvpSmartRecovery,
                cfg.PvpRecoveryBudget, moving ?? JournalMoving(), reason, status, remaining, result);
            if (journalHeals.Take(now, observation)) JournalNotice("自愈判断", observation.Detail());
        }
        catch (Exception) { }
    }

    // Drain on the framework thread. A foreign request alone cannot prove a key press.
    private void JournalExternal()
    {
        var now = Environment.TickCount64;
        while (journalExternal.Take(now, out var action))
            JournalNotice(action.Type, $"技能 {action.Skill}，" + (action.Sent ? "已观察到提交" : "提交未确认"),
                source: action.Source);
    }

    private void JournalYield(PvpPursuitInput reason)
    {
        if (journalZone == 0 || journalYield == reason) return;
        journalYield = reason;
        if (reason == PvpPursuitInput.Free)
        {
            JournalMotion(Feed.Resume, "追击恢复检查", "重新检查当前读条和路线");
            JournalNotice("恢复追击检查");
            return;
        }
        var cause = reason switch
        {
            PvpPursuitInput.Steering => "前台移动输入",
            PvpPursuitInput.OtherAction => "动作或队列占用",
            PvpPursuitInput.Unavailable => "无法核实输入",
            _ => "路线中断或归属变化"
        };
        JournalMotion(reason == PvpPursuitInput.Steering ? Feed.Steering : Feed.Yield, "让出追击", cause, 200);
        JournalNotice("暂让追击移动", cause, source:reason == PvpPursuitInput.Steering ? "玩家输入" : "来源未明");
    }

    private void JournalSample(long now)
    {
        if (now < journalNextFrame) return;
        journalNextFrame = now + 250;
        try
        {
            if (!client.IsLoggedIn || !InPvpFight || completed)
            {
                // The match ledger drains its final replies before End.
                if (statsOwner == 0 && (!client.IsLoggedIn || completed || client.TerritoryType != PvpTargetPolicy.Den))
                    JournalFinish();
                return;
            }
            uint zone = client.TerritoryType;
            if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                objects.LocalPlayer is not { Address: not 0 } player || zone == 0) return;
            var position = player.Position;
            if (!float.IsFinite(position.LengthSquared())) return;
            uint job = player.ClassJob.RowId;
            if (journalZone != zone)
            {
                JournalFinish();
                global::JourneyJournal.Begin(zone == PvpTargetPolicy.Den ? "狼狱单挑" : "PvP 对局",
                    $"区域 {zone}，职业 {job}");
                journalZone = zone;
                journalJob = job;
                journalAttempts = journalOneKey = journalRefused = journalConfirmed = journalRejected = journalDeaths = 0;
                journalHeals = default;
                journalDown = journalRetreat = journalHold = journalSolver = false;
                journalPause = journalDrive = "";
                journalYield = default;
                Array.Clear(journalNext);
                journalNextDamage = now+500;
            }
            JournalExternal();
            if (journalHold != (now < holdUntil))
            {
                journalHold = now < holdUntil;
                JournalNotice(journalHold ? "动作输入暂让" : "输入保护期结束", source:journalHold ? "来源未明" : "Dredgen");
            }
            if (journalSolver != yieldToSolver)
            {
                journalSolver = yieldToSolver;
                JournalNotice(journalSolver ? "外部循环开启或状态不明，暂让出招" : "外部循环限制解除");
            }
            if (job != journalJob)
            {
                JournalNotice("职业变化",$"{journalJob} → {job}");
                journalJob = job;
                journalHeals = default;
            }
            bool down = player.IsDead || player.CurrentHp == 0;
            if (down != journalDown)
            {
                journalDown = down;
                if (down) journalDeaths++;
                JournalNotice(down ? "本人倒地" : "本人恢复行动");
            }
            bool retreat = Awareness.Active && Awareness.Retreat;
            if (retreat != journalRetreat)
            {
                journalRetreat = retreat;
                JournalNotice(retreat ? "出现撤退提示" : "撤退提示解除",
                    $"附近敌方 {Awareness.Enemies}，友方 {Awareness.Allies}，被锁定 {Awareness.Targeting}");
            }
            if (now >= journalNextDamage) { journalNextDamage=now+500; JournalFlushHits(); }
            var mode = Mode switch
            {
                PvpControlMode.OneKey => "一键", PvpControlMode.Recommend => "推荐",
                PvpControlMode.Automatic when RotationEnabled => "自动", _ => "未出招"
            };
            var activity = down ? "倒地" : condition[ConditionFlag.Mounted] ? "骑乘" :
                yieldToSolver ? "让出循环" : now < failedUntil ? "接口暂停" : now < holdUntil ? "动作暂让" :
                player.IsCasting ? "读条" : condition[ConditionFlag.InCombat] ? "战斗" : "脱战";
            var pressure = Awareness.Active ? $"，敌友 {Awareness.Enemies}/{Awareness.Allies}，锁定 {Awareness.Targeting}" : "";
            global::JourneyJournal.Frame(zone,position,
                $"职业 {job}，体力 {player.CurrentHp}/{player.MaxHp}，魔力 {player.CurrentMp}/{player.MaxMp}，" +
                $"移动 {BattleArchive.MovingText(JournalMoving())}，盾 {player.ShieldPercentage}%，{mode}，{activity}{pressure}",
                source:!down && !journalHold && !yieldToSolver && pvpGround?.Active == true ? journalDrive : "来源未明");
        }
        catch (Exception) { }
    }

    private void JournalFinish()
    {
        if (journalZone == 0) return;
        try
        {
            JournalExternal();
            JournalFlushHits();
            var reason = disposed ? "插件卸载" : completed ? "对局完成" : !client.IsLoggedIn ? "退出登录" :
                journalZone == client.TerritoryType && journalZone == PvpTargetPolicy.Den ? "单挑结束" : "离开战场";
            global::JourneyJournal.End(reason,$"尝试 {journalAttempts}，自动尝试 {journalAttempts-journalOneKey}，" +
                $"一键尝试 {journalOneKey}，本地未受理 {journalRefused}，" +
                $"编号确认 {journalConfirmed}，游戏拒绝 {journalRejected}，倒地 {journalDeaths}");
        }
        catch (Exception) { }
        finally { journalZone = 0; journalExternal.Clear(); journalNextFrame = 0; }
    }

    private void JournalPause(string reason)
    {
        if (journalZone == 0 || journalPause == reason) return;
        journalPause = reason;
        if (reason.Length > 0 && JournalDue(Feed.Pause,1000)) JournalNotice("等待出招",reason);
    }

    private void JournalCandidate(uint skill, IBattleChara enemy, PvpTargetPolicy.Rank rank, bool prefer, bool turned)
    {
        if (previewing || !JournalDue(Feed.Candidate,450)) return;
        try
        {
            string reason = prefer && rank.Current ? "当前目标优先" : rank.Elixir ? "圣灵药读条" :
                rank.LimitPriority > 0 ? "极限技优先" : rank.Lethal ? "预计可击倒" :
                rank.Team > 0 ? "团队优先" : rank.Focus > 0 ? "集火" : "综合排序";
            JournalNotice("选敌候选",$"技能 {skill}，{reason}，距离 {rank.Distance:F1} 米，" +
                $"体力 {enemy.CurrentHp}/{enemy.MaxHp}，盾 {enemy.ShieldPercentage}%，" +
                $"集火 {rank.Focus}，覆盖 {rank.Coverage}，威胁 {rank.Threat}" +
                (turned ? "，已转向" : "") + (rank.CoverRisk ? "，有遮挡风险" : "") + (rank.Late ? "，可能过晚" : ""));
        }
        catch (Exception) { }
    }

    private void JournalCheck(uint skill,uint code,string reason)
    {
        if (previewing || !JournalDue(Feed.Check,800)) return;
        JournalNotice("技能复核未通过",$"技能 {skill}，{reason}，状态码 {code}");
    }

    private void JournalAttempt(uint skill,bool accepted,bool numbered,bool ground,PvpTargetRetry.Aim aim,string? movePurpose)
    {
        if (journalZone == 0 || previewing) return;
        journalAttempts++;
        if (pressed) journalOneKey++;
        if (!accepted) journalRefused++;
        if (global::JourneyJournal.Enabled && PvpDisplacementCatalog.Get(skill) is { IsMovement: true } dash)
        {
            // The rotation can also submit a gap closer without going through SubmitMove.
            var purpose = movePurpose is "打断圣灵药" or "追击" or "突进" or "保护队友" or "撤离" ? movePurpose : "攻击循环";
            var request = !accepted ? "本地未受理" : numbered ? "已提交，等待游戏回执" : "本地受理，提交未确认";
            JournalMotion(Feed.DashRequest, "位移技能请求",
                $"{(pressed ? "一键" : "自动")}，{purpose}，{JournalDashKind(dash.Kind)}，{request}", 150);
        }
        if (!JournalDue(Feed.Attempt,70)) return;
        var range = aim.Range > 0 && float.IsFinite(aim.Edge) ? $"，距离 {aim.Edge:F1}/{aim.Range} 米" : "";
        var result = !accepted ? "本地未受理" : numbered ? "已提交，等待确认" : "本地受理，未见新序号";
        JournalNotice(pressed ? "一键技能尝试" : "自动技能尝试",
            $"技能 {skill}，{result}{(ground ? "，地面施放" : "")}{range}");
    }

    // Only replies accepted by PvpMatchStats are attributed to the rotation.
    private void JournalReply(PvpMatchStats.Reply reply)
    {
        if (journalZone == 0) return;
        if (reply.Error!=0) journalRejected++;
        else if (reply.Sequence!=0) journalConfirmed++;
        if (reply.Sequence != 0 && !reply.OwnedPet && !reply.OwnedTurret && global::JourneyJournal.Enabled &&
            PvpDisplacementCatalog.Get(reply.Action) is { IsMovement: true } dash)
            JournalMotion(Feed.DashReply, "位移技能回执", JournalDashKind(dash.Kind) +
                (reply.Error != 0 ? "，游戏拒绝" : "，游戏已确认技能，实际位移另核"), 100);
        bool recuperate = reply.Action == PvpAbilityPolicy.Recuperate;
        if (!recuperate && reply.Error == 0 && !JournalDue(Feed.Reply,50)) return;
        try
        {
            var source = stats.LastAttribution is { } credit ? $"，源技能 {credit.Parent}，延迟 {credit.Delay} 毫秒" : "";
            var result = reply.Error!=0 ? "游戏拒绝" : reply.Sequence!=0 ? "技能确认" : "后续效果";
            var heal = recuperate ? BattleArchive.HealEffect(reply.Error == 0 ? reply.SourceHeal : 0)
                : reply.SourceHeal > 0 ? $"自身回复效果 {reply.SourceHeal}" : "自身回复效果未观测";
            JournalNotice(result,$"技能 {reply.Action}，返回码 {reply.Error}，命中 {reply.Hits}，" +
                $"伤害效果 {reply.Damage}，{heal}{source}");
        }
        catch (Exception) { }
    }

    // Aggregate observed combat effects, not reconstructed HP changes.
    private void JournalHit(bool incoming,uint action,int damage)
    {
        if (journalZone == 0) return;
        if (incoming) { journalReceived+=damage; journalReceivedHits++; journalLastIncoming=action; }
        else { journalDealt+=damage; journalDealtHits++; journalLastOutgoing=action; }
    }

    private void JournalFlushHits()
    {
        if (journalReceivedHits == 0 && journalDealtHits == 0) return;
        string taken = journalReceivedHits>0 ? $"承受 {journalReceived}（{journalReceivedHits} 次，末次技能 {journalLastIncoming}）" : "";
        string sent = journalDealtHits>0 ? $"造成 {journalDealt}（{journalDealtHits} 次，末次技能 {journalLastOutgoing}）" : "";
        JournalNotice("本人伤害效果",taken + (taken.Length>0 && sent.Length>0 ? "，" : "") + sent, source:"来源未明");
        journalReceived = journalDealt = 0;
        journalReceivedHits = journalDealtHits = 0;
    }

    private void JournalMove(uint skill,Vector3 from,Vector3 to,bool advance,bool pursuing,bool focused,bool retreat,bool sent)
    {
        if (!JournalDue(Feed.Move,250)) return;
        var purpose = pursuing ? "追击" : retreat ? "撤退" : advance ? "接近" : "防御位移";
        JournalNotice("位移尝试",$"技能 {skill}，{purpose}，预计 {Vector3.Distance(from,to):F1} 米，" +
            (focused ? "被集火，" : "") + (sent ? "本地受理" : "本地未受理"));
    }

    private void JournalPursuit(string reason,float edge,float remaining,bool clear)
    {
        if (JournalDue(Feed.Pursuit,350)) JournalNotice("圣灵药追击",
            $"{reason}，距离 {edge:F1} 米，剩余 {remaining:F1} 秒，" + (clear ? "视线通畅" : "视线受阻"),
            source:reason == "移动按键接管" ? "玩家输入" : reason is "其他操作接管" or "无法确认输入状态" or "路线中断或归属变化"
                ? "来源未明" : "Dredgen");
    }

    private void JournalRoute(PvpPursuitStep step)
    {
        if (pvpGround is { JournalRetarget: not PathfinderResult.None } updated)
        {
            var result = updated.JournalRetarget;
            updated.JournalRetarget = PathfinderResult.None;
            JournalMotion(Feed.RouteUpdate, "更新追击目的地", "TanLuZhe，" + (result switch
            {
                PathfinderResult.Running => "已更新原行程",
                PathfinderResult.Busy => "仍在等待更新",
                PathfinderResult.Arrived => "已到原目的地，重新核对目标",
                PathfinderResult.Failed => "未接受更新，重新选路",
                _ => "原行程已让出"
            }), 180);
        }
        if (pvpGround is { JournalRequest.Length: > 0 } ground)
        {
            var provider = ground.JournalRequest;
            ground.JournalRequest = "";
            JournalMotion(Feed.RouteRequest, "委托地面追击", provider + "，请求接近圣灵药读条目标" +
                (step is PvpPursuitStep.Active or PvpPursuitStep.Finished ? "" : "，未确认接手"), 150);
        }
        var driver = step == PvpPursuitStep.Active ? pvpGround?.JournalDriver ?? "" : "";
        if (driver != journalDrive)
        {
            if (driver != "")
                JournalMotion(Feed.RouteActive, "地面追击受理", driver + "，导航已接手", 150);
            else JournalMotion(Feed.RouteEnd, "地面追击结束", journalDrive + (step switch
            {
                PvpPursuitStep.Finished => "，已抵达",
                PvpPursuitStep.NextSegment => "，重新检查路线",
                _ => "，路线中断或归属变化"
            }), 150);
            journalDrive = driver;
            if (driver != "") JournalNotice("已确认地面追击路线", driver, source: driver);
        }
        if (step is PvpPursuitStep.Waiting or PvpPursuitStep.Active || !JournalDue(Feed.Route,600)) return;
        JournalNotice("地面追击",step switch
        {
            PvpPursuitStep.Declined => "未找到有效通路", PvpPursuitStep.Finished => "已抵达",
            PvpPursuitStep.NextSegment => "接续下一段", _ => "路线中断或归属变化"
        });
    }
}
#endif
