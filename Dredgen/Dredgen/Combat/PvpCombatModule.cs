using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Smn = LocalToolkit.PvpSummonerPolicy;
using static LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule : IDisposable
{
    private const string Command = "/ltpvp";
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState identity;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IPartyList party;
    private readonly Func<ulong> visibleTarget;
    private readonly Func<ulong> focusTarget;
    private readonly Func<bool> hasSoftTarget;
    private readonly Func<ulong> softTargetId;
    private readonly IDataManager data;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Func<bool> ready;
    private readonly PvpHotbarIcon icon = new();
    private readonly IGameInteropProvider interop;
    private readonly IGameGui gameGui;
    private readonly ISigScanner scanner;
    private int lastIconChanges, lastIconSuppressed;
    private int summonerMountains, summonerWinds;
    private bool iconReady;
    private long nextIconProbe;
    private bool disposed, submitting, routing, wasLoggedIn;
    private long nextTick, holdUntil, failedUntil, nextReport;
    private int redirected, submitted;
    private string state = "自动循环已关闭。";
    internal ToolboxPreferences Preferences { get; }
    internal uint CurrentJob => objects.LocalPlayer?.ClassJob.RowId ?? 0;
    internal string ShortStatus => state;
    internal bool QuickOpen { get; set; }
    internal bool RotationEnabled { get; private set; }
    internal string Status => $"{state} {RangeStatus()} 本次指定攻击对象 {redirected} 次，自动提交 {submitted} 次，其中补充技能 {supplements} 次。"
        + (wrathMode.Buttons == null ? "" :
            $" Wrath 跨模式纠正 {wrathMode.Corrections} 次，异模式预设剩余 {wrathMode.LastForeign}。")
        + (iconReady ? icon.Found ? $" 单体键{(icon.Rendering ? "显示" : "槽位")}过滤中，图标变化 {icon.Changes} 次，过滤 {icon.Suppressed} 次。" :
            " 正在等待 Wrath 单体输出键显示技能。" : "")
        + $" 集火目标自动提交 {focusedCasts} 次，提前防御提交 {earlyGuards} 次。"
        + (stats?.Execution.Attempts > 0 ? " " + stats.ExecutionText : "")
        + (paladinLimits > 0 ? $" 骑士自动提交列阵 {paladinLimits} 次。" : "")
        + (warriorLimits > 0 ? $" 战士自动提交原初的怒号 {warriorLimits} 次。" : "")
        + (summonerMountains + summonerWinds > 0 ? $" 召唤师自动提交山崩 {summonerMountains} 次、螺旋气流 {summonerWinds} 次。" : "")
        + (summonerDragons + summonerBirds + summonerComets > 0 ?
            $" 龙神 {summonerDragons} 次、不死鸟 {summonerBirds} 次、彗星 {summonerComets} 次。" : "")
        + (turrets + scatterShots + limitBreaks > 0 ? $" 机工士自动提交炮塔 {turrets} 次、霰弹枪 {scatterShots} 次、魔弹射手 {limitBreaks} 次。" : "");

    internal PvpCombatModule(ToolboxPreferences preferences, IDalamudPluginInterface pi,
        IFramework framework, IClientState client, ICondition condition, IObjectTable objects, ITargetManager targets, IPartyList party,
        IDataManager data, ICommandManager commands, IChatGui chat, IPluginLog log, IDutyState duties,
        IGameInteropProvider interop, IGameGui gameGui, ISigScanner scanner, IPlayerState identity, Func<bool> ready)
    {
        Preferences = preferences;
        this.pi = pi;
        this.framework = framework;
        this.client = client;
        this.identity = identity;
        this.condition = condition;
        this.objects = objects;
        this.party = party;
        visibleTarget = () => targets.Target?.GameObjectId ?? 0;
        focusTarget = () => targets.FocusTarget?.GameObjectId ?? 0;
        hasSoftTarget = () => targets.SoftTarget != null;
        softTargetId = () => targets.SoftTarget?.GameObjectId ?? 0;
        this.data = data;
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        this.ready = ready;
        wrathPause = new(pi, log);
        solverRunning = pi.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive");
        this.duties = duties;
        this.interop = interop;
        this.gameGui = gameGui;
        this.scanner = scanner;
        rejectObserver = new(pi, reply => QueueReply(reply), QueueEffectConfirmation);
        if (!commands.AddHandler(Command, new CommandInfo(OnCommand)
            { AllowedInMacros = true, HelpMessage = "PvP 自动循环。/ltpvp on 开启，/ltpvp stop 停止，status 查看状态，stats 查看统计。" }))
            throw new InvalidOperationException("命令 /ltpvp 已占用。");
        // The dev loader can construct us off the framework thread while a
        // character is logged in. The first Update -> RefreshSession already
        // applies PvpStartEnabled when the actor is available and honors stop.
        var options = preferences.Current;
        log.Information("[机工士] 工具链快速推进 {Advance}，仅毒菌允许借防御推进 {Guard}，只对自动循环生效。",
            options.PvpMachinistAdvance, options.PvpMachinistAdvance && options.PvpMachinistGuardAdvance);
        var clientBuild = data.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version;
        log.Information("[前线位置] 客户端与标记布局校验 {Supported}，进入前线后仍需核对当前地图。",
            PvpFrontlineProbe.Supported(clientBuild));
        var verifiedLimit = PvpLimitSound.VerifiedSegment(clientBuild, scanner, out var verification) != 0;
        log.Information("[极限技音效] 满槽来源校验 {Verified}（{Check}），充能替换 {Enabled}，已配置 {Count} 层。本人施放提示 {Use}，已配置 {UseCount} 层。适用于 PvP 对局及狼狱停船场。",
            verifiedLimit, verification, options.PvpLimitSoundEnabled, options.PvpLimitSounds.Count,
            options.PvpLimitUseSoundEnabled, options.PvpLimitUseSounds.Count);
        log.Information("[PvP] 战术增强 斩杀 {Execute}、预防 {Guard}、衔接 {Cadence}、集火 {Focus}、爆发 {Burst}、极限技 {Limit}、观察 {Watch}、撤退 {Retreat}、雷达 {Radar}、浮层 {Hud}。",
            options.PvpExecute, options.PvpPredictGuard, options.PvpFastCadence, options.PvpSmartFocus, options.PvpSmartBurst,
            options.PvpSmartLimit, options.PvpEnemyWatch, options.PvpRetreat, options.PvpRadar, options.PvpTacticalHud);
        if (options.PvpThreatDiagnostics)
            log.Information("[战场威胁] 21 职业。关键冷却 {Cooldown}，爆发角标 {Burst}，锁定 {Lock}，集火 {Focus}，高威胁选敌 {Priority}。冷却为估算，不推测极限槽。",
                options.PvpCooldownWatch, options.PvpBurstWatch, options.PvpLockLinks, options.PvpFocusLinks, options.PvpHighThreat);
        log.Information("[战场雷达] 布局 {Style}，大小 {Size}%，位置锁定 {Lock}，固定角度 {Angle}°，跟随镜头 {Follow}。脚下圆点范围上方 {Above} 米、下方 {Below} 米。",
            options.PvpRadarStyle, options.PvpRadarSize, options.PvpRadarLocked, options.PvpRadarAngle, options.PvpRadarFollowCamera,
            options.PvpMap.TriangleAbove, options.PvpMap.TriangleBelow);
        log.Information("[战场雷达] 提示 {Cues}，进入 {Enter}，退出 {Exit}，圈内可攻击 {Stay}，圈内不可攻击 {Blocked}，被锁定 {Locked}，相互独立 {Independent}，视线过滤 {Visible}。",
            options.RadarCues, options.PvpRadarSoundId, options.PvpRadarExitSoundId, options.PvpRadarStaySoundId,
            options.PvpRadarBlockedSoundId, options.PvpRadarLockedSoundId, options.PvpRadarIndependentSounds, options.PvpRadarSoundVisibleOnly);
        log.Information("[战场雷达] 统一增减 {Offset} 米，独立射程 {Count} 个职业。",
            options.PvpRadarRangeOffset, options.PvpRadarRanges?.Count ?? 0);
        log.Information("[PvP] 跳过防御 {AvoidGuarded}，大招只打已交防 {BurstAfterGuard}，手动按键保护 {Manual}。",
            options.PvpAvoidGuarded, options.PvpBurstAfterGuard, options.PvpManualGuard);
        client.TerritoryChanged += OnZone;
        chat.LogMessage += FieldLog;
        chat.ChatMessage += FieldNotice;
        duties.DutyCompleted += OnCompleted;
        framework.Update += Update;
        log.Information("[伤害复核] 已启用对局后台复核，报告目录 DamageReview，局内匿名编号。");
        log.Information("[PvP] 按键选敌 {Enabled}，登录和重载时开启 {Startup}，在主线程确认角色与循环状态。",
            preferences.Current.PvpTargeting, preferences.Current.PvpStartEnabled);
        log.Information("[PvP] 跟随队友集火 {Focus}，自动防御 {Guard}，血量骤降时提前防御 {Burst}，常规阈值 {Threshold}%。",
            preferences.Current.PvpFocusFire, preferences.Current.PvpAutoGuard, preferences.Current.PvpBurstGuard,
            preferences.Current.PvpGuardThreshold);
        log.Information("[斩杀自救] 魔弹点名 {Spite}，天诛点名 {Ninja}，忍者锁定预防 {Preheal}，自动防御 {Guard}，自动自愈 {Heal}。仅自动循环生效。",
            options.PvpSpiteDefense, options.PvpNinjaDefense, options.PvpNinjaPreheal, options.PvpAutoGuard, options.PvpAutoRecuperate);
        log.Information("[PvP] 机工士自动使用全部攻击技能 {All}，收刀时也自动循环 {Sheathed}，可用总开关或 /dredgen stop 停止。",
            preferences.Current.PvpMachinistAllAttacks, preferences.Current.PvpWhileSheathed);
        log.Information("[PvP] 可骑乘地图自动骑乘 {Enabled}，骑乘保护 {Protection}，骑乘诊断 {Diagnostics}，敌人和可攻击资源共用自动坐骑范围 {RangeMode}。",
            options.PvpSealRockMount, options.PvpMountProtection, options.PvpMountDiagnostics, options.PvpDistances.MountMode);
        if (preferences.Current.PvpAutoSprint && preferences.Current.PvpSprintDiagnostics)
            log.Information("[冲刺] 自动补充已启用，撤离优先 {Retreat}，遮挡观察 {Grace} 毫秒，正式对局中记录。",
                preferences.Current.PvpRetreatSprint, PvpSprintWindow.GraceMs);
        log.Information("[PvP] 移动补冲刺 {Sprint}，安全站定 1 秒自动军用圣灵药 {Elixir}，大规模战场职能技 {Role}。",
            preferences.Current.PvpAutoSprint, preferences.Current.PvpAutoElixir, preferences.Current.PvpAutoRole);
        log.Information("[PvP 选敌] 手选优先 {Selected}，军用圣灵药读条优先 {Elixir}，两项都开启时手选在先。骑士卫护期间自动突进限制 {Distance} 米。",
            preferences.Current.PvpPreferSelected, preferences.Current.PvpPrioritizeElixir, PvpGuardianLink.MaxDistance);
        log.Information("[PvP] 召唤师自动极限技 {Limit}，自动彗星 {Comet}。",
            preferences.Current.PvpSummonerLimit, preferences.Current.PvpSummonerComet && preferences.Current.PvpAutoRole);
        log.Information("[PvP] 骑士自动列阵 {Phalanx}，战士自动原初的怒号 {Scream}，纷争前线主动献身 {Pull}。",
            preferences.Current.PvpPaladinLimit, preferences.Current.PvpWarriorLimit, preferences.Current.PvpWarriorFrontlinePull);
        log.Information("[PvP] 全职业自动技能 {All}，按键智能位移 {Smart}，位移加入自动循环 {Auto}。",
            options.PvpAllSkills, options.PvpSmartDash, options.PvpAutoDash);
        log.Information("[PvP] 预测伤害结算时间 {Timing}，敌方极限槽候选只作诊断。", preferences.Current.PvpImpactPrediction);
        log.Information("[进攻判断] 保护到期预测 {Protection}，待结算伤害选敌 {Pending}，野火跟进 {Wildfire}，机工魔弹按战场与目标职业估算。仅自动进攻。",
            options.PvpProtectionForecast, options.PvpArrivalPriority, options.PvpMachinistFollow);
        log.Information("[进攻判断] 自动读条 {Cast}，极限技生存 {Limit}，连段交防 {Combo}，提交复核 {Sight}，诊断 {Trace}。",
            preferences.Current.PvpCastSafety, preferences.Current.PvpLimitSafety, preferences.Current.PvpGuardComboRelief,
            preferences.Current.PvpOffenseRecheck, preferences.Current.PvpOffenseDiagnostics);
        log.Information("[进攻判断] 蝰蛇祖灵收尾 {Viper}，忍者三印 {Mudra}，天诛预测 {Execute}，减少近身误撤 {Retreat}。",
            options.PvpViperLimit, options.PvpNinjaNinjutsu, options.PvpNinjaExecution, options.PvpMeleeRetreat);
        log.Information("[进攻判断] 移动视线预测 {Moving}，待结算选敌 {Arrival}，自动斩杀 {Execute}。",
            preferences.Current.PvpMovingSight, preferences.Current.PvpArrivalPriority, preferences.Current.PvpExecute);
    }

    private void ApplyRotation(bool enabled)
    {
        if (disposed || RotationEnabled == enabled) return;
        RotationEnabled = enabled;
#if JOURNAL
        JournalNotice("自动循环",enabled ? "开始出招" : AutomationHeld ? "等待适用场景" : "停止出招");
#endif
        departure = default;
        if (!RotationEnabled) EndElixirPursuit();
        if (!RotationEnabled) ResetAwareness();
        ResetWarrior();
        ResetFullRotation();
        cometWindow.Reset();
        summonerStand.Reset();
        restWindow.Reset();
        sprintWindow.Clear();
        ResetMachinist();
        burst.Reset();
        nextTick = 0;
        rejectedAction = 0;
        retryRejected = 0;
        state = RotationEnabled ? "等待检查 PvP 连击。" : AutomationHeld ? "等待适用的 PvP 场景。" : "自动循环已停止。";
        log.Information("[PvP] 自动循环已{Mode}。", RotationEnabled ? "开启" : AutomationHeld ? "暂停出招" : "关闭");
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim();
        if (arg.Equals("combo", StringComparison.OrdinalIgnoreCase)) { RequestCombo(); return; }
        if (arg.Equals("stats", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in MatchReport.Split(Environment.NewLine)) chat.Print(line);
            return;
        }
        RunCommand(arg);
    }

    private bool InPvp() => client.IsLoggedIn && client.IsPvP && client.TerritoryType != 0 &&
        !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51] &&
        !condition[ConditionFlag.WatchingCutscene] && !condition[ConditionFlag.WatchingCutscene78] &&
        !condition[ConditionFlag.OccupiedInCutSceneEvent] && !condition[ConditionFlag.Mounted] &&
        (client.TerritoryType == Den || client.IsPvPExcludingDen);

    // The hotbar refreshes independently of the rotation's 90 ms polling.
    // Failure of this optional visual feature must never suspend the rotation.
    private void UpdateIcon(long now)
    {
        try
        {
            var cfg = Preferences.Current;
            if (!client.IsLoggedIn || !client.IsPvP ||
                condition[ConditionFlag.BetweenAreas] ||
                condition[ConditionFlag.BetweenAreas51] || objects.LocalPlayer?.ClassJob.RowId is not { } job ||
                !PvpIconFilter.Enabled(client.TerritoryType, job, cfg.PvpSealRockStableIcon, cfg.PvpMachinistStableIcon))
            {
                if (iconReady) icon.Clear();
                iconReady = false;
                return;
            }
            var sealRock = client.TerritoryType == PvpIconFilter.SealRock;
            if (now >= nextIconProbe)
            {
                nextIconProbe = now + 500;
                // Do not bind an action resolver or query a recommendation for display.
                iconReady = wrathMode.Buttons != null;
                if (!iconReady) icon.Clear();
            }
            if (!iconReady) return;
            icon.Update(job, sealRock, now, interop, log, data, gameGui, wrathMode.Buttons);
            if (statsOwner != 0 && icon.Found)
            {
                diagnostics.IconSeen = true;
                diagnostics.IconChanges += icon.Changes - lastIconChanges;
                diagnostics.FilteredIcons += icon.Suppressed - lastIconSuppressed;
            }
            lastIconChanges = icon.Changes;
            lastIconSuppressed = icon.Suppressed;
        }
        catch (Exception ex)
        {
            iconReady = false;
            nextIconProbe = now + 15000;
            icon.Clear();
            log.Debug("[PvP] 暂停单体图标过滤。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private static bool IsHostile(Skill row, uint jobId, bool automatic)
    {
        if (!row.IsPvP || !row.CanTargetHostile || row.CanTargetSelf || row.CanTargetParty ||
            row.CanTargetAlliance || row.CanTargetAlly || row.CanTargetOwnPet || row.CanTargetPartyPet ||
            row.TargetArea || row.DeadTargetBehaviour != 0 || row.Range is < 1 or > 50 ||
            row.ClassJobCategory.RowId == 0 || jobId == 0 ||
            (row.IsRoleAction ? !MatchesRole(row.ClassJobCategory.Value, jobId) : row.ClassJob.RowId != jobId))
            return false;
        if (automatic && (row.AffectsPosition || row.RowId == 29516)) return false;
        return row.ActionCategory.RowId is 2 or 3 or 4 || (!automatic && row.ActionCategory.RowId == 15);
    }

    private static bool MatchesRole(Lumina.Excel.Sheets.ClassJobCategory jobs, uint jobId) => jobId switch
    {
        19 => jobs.PLD, 21 => jobs.WAR, 32 => jobs.DRK, 37 => jobs.GNB,
        24 => jobs.WHM, 28 => jobs.SCH, 33 => jobs.AST, 40 => jobs.SGE,
        20 => jobs.MNK, 22 => jobs.DRG, 30 => jobs.NIN, 34 => jobs.SAM, 39 => jobs.RPR, 41 => jobs.VPR,
        23 => jobs.BRD, 31 => jobs.MCH, 38 => jobs.DNC,
        25 => jobs.BLM, 27 => jobs.SMN, 35 => jobs.RDM, 42 => jobs.PCT,
        _ => false,
    };

    private static int CopyStatuses(IBattleChara actor, Span<uint> buffer)
    {
        var count = 0;
        foreach (var entry in actor.StatusList)
        {
            if (count == buffer.Length) break;
            if (entry.StatusId != 0) buffer[count++] = entry.StatusId;
        }
        return count;
    }

    private bool probeDistant, probeImmune;

    // Secondary victims can be outside the spell's targeting range. InRadarReach
    // checks native hostility and sight using the search range plus the actual splash radius.
    private int AstrologianContacts(IPlayerCharacter player, Skill skill, Span<System.Numerics.Vector3> contacts,
        ReadOnlySpan<uint> self)
    {
        var reach = RotationRange(skill.Range) + PvpAstrologianArea.Radius(skill.RowId);
        var count = 0;
        Span<uint> storage = stackalloc uint[64];
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { IsDead: false, CurrentHp: > 0, Address: not 0 } enemy ||
                enemy.GameObjectId is 0 or 0xE0000000 || enemy.GameObjectId == player.GameObjectId ||
                !IsDuelOpponent(enemy.EntityId) ||
                !InRadarReach(player, enemy, skill, reach)) continue;
            var statuses = storage[..CopyEnemyStatuses(enemy, storage)];
            if (!PvpAstrologianArea.Eligible(skill.RowId, statuses, self)) continue;
            contacts[count++] = enemy.Position;
            if (count == contacts.Length) break;
        }
        return count;
    }

    // Never use virtual IDs for native range, line of sight or usability checks.
    private bool WaitForTarget(IPlayerCharacter player, IBattleChara enemy, int range, long now, Skill? attack = null)
    {
        if (routing || range <= 0 || !stats.TargetRetry.HasFailures) return false;
        var decision = stats.TargetRetry.Check(now, enemy.GameObjectId, range, Edge(player, enemy),
            player.Position, enemy.Position, attack.HasValue && UseMovingSight && enemy is IPlayerCharacter,
            AutomaticOffense && attack is { CanTargetHostile: true } ? guardWatch.LastEnd(enemy.EntityId) : 0);
        if (decision == PvpTargetRetry.Decision.VerifySight && attack is { } row &&
            StableEnemySight(player, enemy, row, now)) return false;
        if (decision == PvpTargetRetry.Decision.Allow ||
            decision == PvpTargetRetry.Decision.RecheckSight && GroundLineClear(player.Position, enemy.Position))
            return false;
        if (decision == PvpTargetRetry.Decision.Distance) probeDistant = true;
        else probeObstructed = true;
        return true;
    }

    // Snapshot the real directed target immediately before a submission. Self
    // casts, ground positions and friendly support can also have an enemy reference.
    private bool PrepareAttack(Skill skill, ulong target, long now, out PvpTargetRetry.Aim aim)
    {
        aim = default;
        if (ChitenHold(skill, target, now)) return false;
        if (target is 0 or 0xE0000000 || !skill.CanTargetHostile || skill.TargetArea || skill.Range <= 0) return true;
        var recheck = Preferences.Current.PvpOffenseRecheck && AutomaticOffense;
        PvpMovingSight.Forecast forecast = default;
        if (statsOwner == 0 && !recheck) return true;
        if (objects.LocalPlayer is not { Address: not 0 } player ||
            objects.SearchById(target) is not IBattleChara { Address: not 0 } enemy)
            return !recheck || RecheckFailed(skill.RowId, 563, now);
        if (recheck)
        {
            now = Environment.TickCount64;
            if (enemy.IsDead || !enemy.IsTargetable || enemy.CurrentHp == 0 || enemy.GameObjectId != target ||
                enemy is IPlayerCharacter && !EligibleEnemy(client.TerritoryType, enemy))
                return RecheckFailed(skill.RowId, 563, now);
            var id = skill.RowId;
            var origin = player.Position;
            var to = enemy.Position;
            if (localRetry.Hold(now, target, id, origin, to, guardWatch.LastEnd(enemy.EntityId))) return false;
            var check = CheckDirected(player, enemy, skill);
            var code = check.Code;
            TraceRange(now, skill, check, "提交前");
            if (code != 0)
            {
                localRetry.Block(now, target, id, origin, to, code);
                return RecheckFailed(id, code, now);
            }
            forecast = CheckMovingSight(player, enemy, skill, now, true);
            if (forecast.Risk)
            {
                var wait = sight.Defer(now, target, id, forecast);
                TraceMovingSight(now, id, forecast, wait);
                if (wait) return false;
            }
        }
        if (skill.RowId == PvpMachinistPolicy.Spite && !SpiteStillLethal(player, enemy, Environment.TickCount64) ||
            WaitForTarget(player, enemy, skill.Range, now, skill) ||
            HoldLateAttack(enemy, skill, Environment.TickCount64)) return false;
        aim = new(target, skill.Range, Edge(player, enemy), player.Position, enemy.Position) { Sight = forecast };
        return true;
    }

    private static bool DrinkingElixir(IBattleChara? enemy) =>
        enemy is IPlayerCharacter { IsCasting: true } && ActiveElixir(true, (uint)enemy.CastActionType,
            enemy.CastActionId, enemy.CurrentCastTime, enemy.TotalCastTime);

    private IBattleChara? Choose(IPlayerCharacter player, Skill skill, ulong preferred, bool automatic, float radius = 0,
        bool probe = false, bool role = false, bool finisher = false, ulong only = 0, bool opening = false,
        bool skipGuard = false, uint warriorCircle = 0, bool warriorSwing = false,
        ReadOnlySpan<PvpWarriorPolicy.Contact> screamContacts = default, bool frontlinePull = false,
        bool fullAttack = false, Field? limitField = null, uint selfAction = 0, bool guardHint = false,
        bool elixirOnly = false, bool smartDashPick = false)
    {
        selectionFailure = 0;
        probeDistant = probeImmune = probeObstructed = false;
        var origin = player.Position;
        var actor = (GameObject*)player.Address;
        var territory = client.TerritoryType;
        var config = Preferences.Current;
        var enemyDash = PvpDisplacementCatalog.Get(skill.RowId).EnemyTargeted;
        if (automatic && enemyDash && ObjectiveBlocksDash(skill.RowId)) return null;
        var guardian = enemyDash && (automatic || smartDashPick) ? GuardianLinkFor(player, skill.RowId, true) : default;
        if (enemyDash && preferred is not (0 or 0xE0000000))
        {
            if (only != 0 && only != preferred) return null;
            only = preferred;
        }
        var preferCurrent = config.PvpPreferSelected;
        var prioritizeElixir = config.PvpPrioritizeElixir && InPvpFight;
        var reach = RotationRange(skill.Range);
        var probeRange = ProbeRange(skill.Range);
        var tactics = (automatic || opening || finisher || !screamContacts.IsEmpty) && AllSkills;
        var useFocus = config.PvpFocusFire && WatchingFocus && territory == focusZone && territory != Den;
        var now = Environment.TickCount64;
        var manager = ActionManager.Instance();
        if (manager == null) return null;
        Span<uint> own = stackalloc uint[64], effects = stackalloc uint[64];
        var self = own[..CopyStatuses(player, own)];
        var actual = selfAction != 0 ? selfAction : warriorCircle != 0 ? warriorCircle : skill.RowId;
        // A dash, Deployment Tactics or Southern Cross also accepts allies.
        // Only a hostile-only button can prove that this is an enemy.
        var hostileCheck = skill.CanTargetHostile && (skill.CanTargetParty || skill.CanTargetAlly ||
            skill.CanTargetAlliance || skill.CanTargetSelf) ? BasicAttack(player.ClassJob.RowId) : skill.RowId;
        if (hostileCheck == 0) return null;
        var protect = (!routing || config.PvpManualGuard) && InPvpFight;
        var checkBurst = protect && (config.PvpBurstAfterGuard || PvpGuardRelief.IsStar(actual) && AutomaticOffense) &&
            PvpGuardImpact.CheckTarget(actual);
        var impact = checkBurst || protect && config.PvpAvoidGuarded && !PvpMitigation.BypassesGuard(actual)
            ? GuardImpact(actual) : 0;
        var directAuto = (automatic || opening || finisher) && radius == 0 && selfAction == 0 &&
            warriorCircle == 0 && !enemyDash && AutomaticOffense;
        var timedProtection = (automatic || finisher || opening || fullAttack) && ForecastProtection(actual);
        var blmAttack = directAuto && fullAttack && player.ClassJob.RowId == PvpBlackMagePolicy.Job &&
            skill.ClassJob.RowId == PvpBlackMagePolicy.Job;
        var blmArea = blmAttack && only == 0 && config.PvpBlackMageArea &&
            PvpBlackMageTactics.HasSplash(actual, self.Contains(4315u));
        var summoner = (opening || automatic) && player.ClassJob.RowId == Smn.Job;
        var preserveRuin = summoner && self.Contains(Smn.FurtherRuin);
        var area = summoner && automatic && Smn.Radius(skill.RowId) > 0 &&
            (skill.ActionCategory.RowId == 4 || GcdRemaining(manager) == 0);
        // Only the initial automatic search ranks targets. A pinned execute or
        // final recheck already has a single candidate and needs no extra scan.
        var astroArea = fullAttack && automatic && tactics && only == 0 && player.ClassJob.RowId == 33 &&
            PvpAstrologianArea.Radius(skill.RowId) != 0;
        Span<System.Numerics.Vector3> contacts = stackalloc System.Numerics.Vector3[area || astroArea ? 48 : 0];
        if (area) contacts = contacts[..SummonerContacts(player, skill, contacts, self)];
        else if (astroArea) contacts = contacts[..AstrologianContacts(player, skill, contacts, self)];
        Rank best = default, blocked = default, turnRank = default;
        var audit = automatic && directAuto && only == 0 && config.PvpHighThreat &&
            config.PvpThreatDiagnostics && AllSkills && !skill.TargetArea;
        ThreatAudit weights = default;
        if (audit) weightChange = default;
        IBattleChara? result = null, turn = null;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IBattleChara { IsTargetable: true, IsDead: false, Address: not 0, CurrentHp: > 0 } enemy ||
                (only != 0 && enemy.GameObjectId != only) ||
                enemy.GameObjectId == player.GameObjectId || enemy.GameObjectId is 0 or 0xE0000000 ||
                !EligibleEnemy(territory, enemy))
                continue;
            var drinking = prioritizeElixir && DrinkingElixir(enemy);
            if (elixirOnly && !drinking) continue;
            var delta = enemy.Position - origin;
            var d = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
            var edge = Math.Max(0f, d - enemy.HitboxRadius - player.HitboxRadius);
            if (!float.IsFinite(edge) || (radius > 0 && edge > radius)) continue;
            if (warriorCircle != 0 && (!PvpWarriorPolicy.Covers(delta.Length(), enemy.HitboxRadius, radius) ||
                WarriorMovingOut(enemy.GameObjectId, player.HitboxRadius, warriorCircle))) continue;
            var target = (GameObject*)enemy.Address;
            if (hostileCheck != skill.RowId && !ActionManager.CanUseActionOnTarget(hostileCheck, target)) continue;
            if (warriorCircle == 0 && edge > probeRange)
            {
                // One nearby hostile just past the rifle's range distinguishes
                // a retreating pack from empty terrain. Never cast on this probe.
                if (opening && (skill.RowId is PvpMachinistPolicy.Basic or Smn.Ruin || fullAttack) && !probeDistant && edge <= 35 &&
                    ActionManager.CanUseActionOnTarget(skill.RowId, target)) probeDistant = true;
                continue;
            }
            if (!ActionManager.CanUseActionOnTarget(skill.RowId, target)) continue;
            if (guardian.Required && !guardian.Allows(origin, enemy.Position, player.HitboxRadius + enemy.HitboxRadius)) continue;
            if (enemyDash && automatic && HoldRiskyDash(player, enemy, skill.RowId, edge, now)) continue;
            // Observe the end of Guard before checking a previous rejection.
            // A fresh opening still needs the real action's range and LOS.
            var statuses = effects[..CopyEnemyStatuses(enemy, effects)];
            if (radius == 0 && selfAction == 0 && warriorCircle == 0 &&
                WaitForTarget(player, enemy, skill.Range, now, skill)) continue;
            if (radius == 0 && selfAction == 0 && warriorCircle == 0 && config.PvpOffenseRecheck &&
                AutomaticOffense && localRetry.Hold(now, enemy.GameObjectId, actual, origin, enemy.Position,
                    guardWatch.LastEnd(enemy.EntityId))) continue;
            if (directAuto && fullAttack && actual == 29234 &&
                !OwnDeployment(enemy, player.EntityId, false)) continue;
            if (directAuto && fullAttack && actual == 29395 &&
                !PvpJobTiming.Nightfall(self, statuses, drinking || enemy.IsCasting,
                    Health(enemy) <= 35 || config.PvpSmartBurst && Awareness.Active && Awareness.Focus(enemy.EntityId) >= 2,
                    manager->GetAdjustedActionId(29391) == 29392)) continue;
            if (ChitenCandidate(player, enemy, skill, actual, statuses, now)) continue;
            if (timedProtection && HoldProtected(player, enemy, actual, statuses, self, now, false))
            {
                if (opening) probeImmune = true;
                continue;
            }
            if (automatic && actual == PvpWhiteMagePolicy.Miracle &&
                !WhiteMageCanTransform(enemy, statuses, now)) continue;
            // Hard exclusion before preferred target, focus, execution and all fallback passes.
            if (checkBurst && !CheckGuardWindow(player, enemy, impact, actual, statuses, self, AutomaticOffense))
                continue;
            var checkGuard = enemyDash ? PvpDisplacementPolicy.CheckGuard(routing, only != 0,
                config.PvpManualGuard, config.PvpAvoidGuarded) : config.PvpAvoidGuarded;
            var guarded = checkGuard && PvpGuardPolicy.Guarded(statuses);
            var marked = actual == 29537 && statuses.Contains(3202u) && OwnKuzushi(enemy, player.EntityId);
            if (actual == 29537 && automatic && fullAttack &&
                !SamuraiLimitTarget(player, enemy, statuses, self, territory)) continue;
            // Only a read-only Wrath probe may ask for a recommendation before the real skill is known.
            if (guardHint && (!probe || automatic || !guarded)) continue;
            if (!guardHint && guarded && PvpGuardPolicy.Skip(true, actual, enemy.CurrentHp, enemy.MaxHp,
                    enemy.ShieldPercentage, statuses, self, territory, marked))
            {
                if (opening) probeImmune = true;
                continue;
            }
            var limitPriority = 0;
            if (limitField is { } lf && config.PvpSmartLimit)
            {
                if (skill.RowId == 29537 && !marked)
                    for (var i = 0; i < statuses.Length; i++) if (statuses[i] == 3202) statuses[i] = 0;
                var percent = Health(enemy);
                if (!lf.Combat && skill.RowId != PvpAstrologianPolicy.Oracle &&
                    !ViperContinuation(lf.Job, skill.RowId, self) && (Awareness.Focus(enemy.EntityId) < 2 || percent > 50) ||
                    !PvpAllLimits.Allow(skill.RowId, lf.Hp, percent, lf.Enemies, lf.Hurt, edge, self, statuses,
                        lethalGuard: guarded, offset: ActiveOffset))
                {
                    if (preferCurrent && enemy.GameObjectId == preferred &&
                        PvpMitigation.DamageTaken(skill.RowId, statuses, self) > 0 &&
                        ActionManager.GetActionInRangeOrLoS(skill.RowId, actor, target) == 0) return null;
                    continue;
                }
                limitPriority = PvpTacticalPolicy.LimitPriority(skill.RowId, marked,
                    statuses.Contains(3054u) || statuses.Contains(3673u), percent);
            }
            if (frontlinePull && !PvpWarriorPolicy.CanPull(edge, statuses, self, ActiveOffset)) continue;
            if (skipGuard && !guarded && PvpPaladinPolicy.FullGuard(statuses) && !(preferCurrent && enemy.GameObjectId == preferred))
                continue;
            // Wrath pauses on a protected target during Further Ruin. Prefer
            // another eligible enemy before asking, never override a pause.
            if (preserveRuin && !guarded && Smn.Protected(statuses) && !(preferCurrent && enemy.GameObjectId == preferred))
            {
                probeImmune = true;
                continue;
            }
            var taken = finisher && skill.RowId == PvpMachinistPolicy.Spite && AutomaticOffense && config.PvpImpactPrediction
                ? SpiteTaken(enemy, statuses, self, SpiteHorizon(), now)
                : PvpMitigation.DamageTaken(skill.RowId, statuses, self);
            if (blmAttack && (taken <= 0 || statuses.Contains(3180u) || statuses.Contains(895u) ||
                statuses.Contains(394u))) continue;
            if (opening && taken <= 0 && edge <= reach) probeImmune = true;
            if (enemyDash && taken <= 0 && (!routing || only == 0)) continue;
            var hp = EffectiveHp(enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, taken);
            var vulnerable = (guarded || PvpMitigation.CanFocus(skill.RowId, statuses)) && taken > 0;
            var allies = useFocus && vulnerable
                ? focus.Count(now, enemy.EntityId) : 0;
            if (tactics && vulnerable && config.PvpFocusFire && config.PvpSmartFocus)
                allies = PvpTacticalPolicy.Votes(allies, Awareness.Focus(enemy.EntityId));
            if (warriorSwing && !PvpWarriorPolicy.Swing(statuses.Contains(3054u) || statuses.Contains(3673u),
                    allies, hp)) continue;
            if (actual == skill.RowId && (automatic || finisher || opening) && HoldLateAttack(enemy, skill, now))
            {
                if (preferCurrent && enemy.GameObjectId == preferred && taken > 0 &&
                    ActionManager.GetActionInRangeOrLoS(skill.RowId, actor, target) == 0) return null;
                continue;
            }
            if (finisher && !CanFinishAtImpact(enemy, now, hp, allies, self))
            {
                if (preferCurrent && enemy.GameObjectId == preferred && taken > 0 &&
                    ActionManager.GetActionInRangeOrLoS(skill.RowId, actor, target) == 0) return null;
                continue;
            }
            var leaving = (automatic || opening) && skill.RowId == PvpMachinistPolicy.Basic &&
                LeavingDuringCast(player, enemy, edge, now);
            if (opening && skill.RowId == PvpWarriorPolicy.HeavySwing && PvpMitigation.CanFocus(skill.RowId, statuses))
                leaving = WarriorMovingOut(enemy.GameObjectId, player.HitboxRadius, 0);
            var coverage = !area ? 0 : Smn.Protected(statuses) ? -1 :
                Smn.Coverage(skill.RowId, hp, enemy.Position, contacts);
            if (astroArea && taken > 0 && !PvpGuardPolicy.Guarded(statuses))
                coverage = PvpAstrologianArea.Coverage(skill.RowId, enemy.Position, contacts);
            if (!screamContacts.IsEmpty)
            {
                coverage = PvpWarriorPolicy.Coverage(enemy.GameObjectId, new(delta.X, delta.Z), statuses, screamContacts);
                if (tactics && config.PvpSmartLimit) limitPriority = coverage >= 2 ? coverage : 0;
            }
            var lethal = fullAttack && config.PvpExecute && vulnerable &&
                CanExecuteAtImpact(enemy, now, skill.RowId, hp, allies, self, territory);
            var window = tactics && vulnerable && (config.PvpSmartBurst || config.PvpSmartLimit && finisher) &&
                hp <= 40000 && Awareness.Exposed(enemy.EntityId) ? 1 : 0;
            var rank = enemyDash ? PvpDisplacementPolicy.EnemyRank(enemy.CurrentHp, edge, enemy.GameObjectId) :
                new Rank(hp, enemy.GameObjectId == preferred, edge, enemy.GameObjectId, allies, leaving,
                coverage, lethal, window, limitPriority, vulnerable && !guarded && impact > 0
                    ? guardWatch.Priority(enemy.EntityId, Environment.TickCount64, impact) : 0);
            if (enemyDash && limitField != null && actual is 29537 or 29485 && limitPriority > 0)
                rank = rank with { LimitPriority = limitPriority };
            if (directAuto && only == 0 && DirectHostile(skill))
                rank = rank.AttackProfile(delta.Y, Math.Max(0f, delta.Length() - enemy.HitboxRadius - player.HitboxRadius),
                    enemy.MaxHp, config.PvpExecute && vulnerable && !guarded);
            if (drinking && taken > 0) rank = rank with { Elixir = true };
            if (blmArea && !guarded)
                rank = rank with { Cluster = BlackMageGroup(enemy.Position).Rank(actual) };
            if (directAuto && vulnerable && !guarded && ArrivalRisk(enemy, skill, now))
                rank = rank with { Late = true, Lethal = false };
            if (skill.RowId is 29515 or 29516 && automatic && fullAttack && only == 0 &&
                limitField != null && config.PvpSmartLimit && NinjaArrivalRisk(enemy, skill.RowId, now))
                rank = rank with { Late = true, Lethal = false };
            if (directAuto && player.ClassJob.RowId == PvpMachinistPolicy.Job &&
                !MachinistCandidate(player, enemy, skill.RowId, edge, now, vulnerable && !guarded,
                    self, statuses, ref rank)) continue;
            if (directAuto && only == 0 && vulnerable && !guarded && enemy is IPlayerCharacter opponent)
                RankTeamTarget(opponent, actual, now, ref rank);
            if (role && !PvpAbilityPolicy.RoleAttack(skill.RowId, enemy.CurrentHp, enemy.MaxHp, hp)) continue;
            if (!rank.BetterThan(best, preferCurrent))
            {
                if (audit) weights.Consider(rank, 0, preferCurrent, false);
                continue;
            }
            // For a self-centred WAR effect use the actual radius and sight,
            // never Heavy Swing's facing arc. The native final target is self.
            if (warriorCircle != 0)
            {
                if (!InPvpSight(enemy)) { probeObstructed = true; continue; }
                best = rank;
                result = enemy;
                if (only != 0 || rank.CanStopAtSelected(preferCurrent)) break;
                continue;
            }
            var shared = directAuto && DirectHostile(skill);
            var check = shared ? CheckDirected(player, enemy, skill, targetChecked: true) : default;
            var code = shared ? check.Code : ActionManager.GetActionInRangeOrLoS(skill.RowId, actor, target);
            if (code == 0 && automatic)
                code = manager->GetActionStatus(ActionType.Action, skill.RowId, enemy.GameObjectId, false, false);
            if (shared && code != 0) TraceRange(now, skill, check, "选敌", check.Code == 0 ? code : 0);
            if (code != 0)
            {
                if (code == 562 && edge <= reach) probeObstructed = true;
                if (rank.BetterThan(blocked, preferCurrent))
                {
                    blocked = rank;
                    selectionFailure = code;
                }
                // An obstructed or distant enemy cannot displace a viable turn.
                if (code == 565 && (!role || rank.Elixir || preferCurrent && rank.Current))
                {
                    var dot = d > 0 ? (MathF.Sin(player.Rotation) * delta.X + MathF.Cos(player.Rotation) * delta.Z) / d : 1;
                    if (rank.BetterTurnThan(turnRank, preferCurrent, code, skill.NeedToFaceTarget,
                            Math.Min(reach, skill.Range), dot))
                    {
                        // Two different 565 candidates may be behind the player.
                        // Don't let an obscured one monopolise the single turn.
                        if ((player.ClassJob.RowId is PvpMachinistPolicy.Job or PvpPaladinPolicy.Job or PvpWarriorPolicy.Job || summoner || fullAttack) &&
                            !InPvpSight(enemy))
                        {
                            probeObstructed = true;
                            continue;
                        }
                        turnRank = rank;
                        turn = enemy;
                    }
                }
                continue;
            }
            // Only probe an otherwise winning, reachable candidate. Keep the
            // original fallback if no safer target of equal priority exists.
            if (directAuto && only == 0 && !rank.CanStopAtSelected(preferCurrent))
            {
                var forecast = CheckMovingSight(player, enemy, skill, now, false);
                if (forecast.Risk)
                {
                    rank = rank with { CoverRisk = true };
                    TraceMovingSight(now, actual, forecast, false);
                }
            }
            if (audit) weights.Consider(rank, enemy.ClassJob.RowId, preferCurrent, true);
            if (rank.CoverRisk && !rank.BetterThan(best, preferCurrent)) continue;
            best = rank;
            result = enemy;
            if (only != 0 || rank.CanStopAtSelected(preferCurrent)) break;
        }
        if (turn == null || !(enemyDash ? turnRank.BetterThan(best, false) :
                turnRank.PreferTurnOver(best, preferCurrent)))
        {
            if (audit && result != null && weights.Changed(best, preferCurrent))
                weightChange = new(actual, best.Id, weights.BaselineJob, result.ClassJob.RowId,
                    weights.Baseline.Hp, best.Hp, weights.Baseline.Threat, best.Threat);
#if JOURNAL
            if (automatic && !probe && result != null) JournalCandidate(actual,result,best,preferCurrent,false);
#endif
            return result;
        }
        // A probe doesn't authorize a turn or cast. The actual recommendation
        // must pass its own checks, even when the opening attack is directional.
        if (probe) return turn;
        if (!TryFace(manager, turn, skill, automatic)) return null;
        var retry = directAuto && DirectHostile(skill) ? CheckDirected(player, turn, skill).Code :
            ActionManager.GetActionInRangeOrLoS(skill.RowId, actor, (GameObject*)turn.Address);
        if (retry == 0 && automatic)
            retry = manager->GetActionStatus(ActionType.Action, skill.RowId, turn.GameObjectId, false, false);
        selectionFailure = retry;
#if JOURNAL
        if (automatic && retry == 0) JournalCandidate(actual,turn,turnRank,preferCurrent,true);
#endif
        return retry == 0 ? turn : null;
    }

    // Only initial requests. Preserve native button IDs and explicit soft targets.
    // The caller forwards the resulting action and object ID together exactly once.
    internal bool TryRoute(ActionManager* manager, ref uint button, ref ulong target, out bool empty, out bool deferred)
    {
        empty = deferred = false;
        if (disposed || submitting || routing || manager == null || !framework.IsInFrameworkUpdateThread ||
            (!Preferences.Current.PvpTargeting && !RotationEnabled && Mode != PvpControlMode.OneKey)) return true;
        try
        {
            if (!InPvp() || objects.LocalPlayer is not { IsDead: false, Address: not 0 } player) return true;
            if (DuelBlocksPractice && !DuelTargetValid(0)) return true;
            if (button == SingleTarget && Mode == PvpControlMode.OneKey)
            {
                RequestCombo();
                return false;
            }
            // Explicit ally targets normally get an immediate manual pause.
            // Reject only these unusable PvE inputs before they can renew it.
            if (PvpSagePolicy.PveUtility(button) &&
                PvpSagePolicy.Active(InPvpFight, RotationEnabled || Mode == PvpControlMode.OneKey, player.ClassJob.RowId) && IsPveAction(button))
            {
                ++diagnostics.PveInputs;
                var count = button == PvpSagePolicy.PveKardia
                    ? ++diagnostics.SageKardiaInputs : ++diagnostics.SageEsunaInputs;
                if (count == 1)
                    log.Information("[贤者循环] 拦截 PvE 输入 {Action}，不延长手动暂停。{Origin}。",
                        button, PvpSagePolicy.InputOrigin(button));
                return false;
            }
            // An unusable external PvE attack must not restart the manual
            // pause on every tick. Leave unrelated duty and utility actions alone.
            if (InPvpFight && button is > 0 and < SingleTarget &&
                data.GetExcelSheet<Skill>().GetRowOrDefault(button) is
                    { IsPvP: false, CanTargetHostile: true, ActionCategory.RowId: 2 or 3 or 4 } wrong &&
                wrong.ClassJob.RowId == player.ClassJob.RowId)
            {
                ++diagnostics.PveInputs;
                return false;
            }
            var now = Environment.TickCount64;
            restWindow.Reset();
            cometWindow.Reset();
            sprintWindow.Reset();
            if (button == PvpAbilityPolicy.Sprint && RotationEnabled && Preferences.Current.PvpAutoSprint &&
                player.StatusList.Any(s => s.StatusId == 1342))
                sprintWindow.CancelByHand();
            var visible = visibleTarget();
            var soft = hasSoftTarget();
            var warrior = RotationEnabled && player.ClassJob.RowId == PvpWarriorPolicy.Job;
            if (AllSkills && !soft && fullJob == player.ClassJob.RowId && !manager->ActionQueued &&
                !PvpWarriorPolicy.ExplicitTarget(visible, target) && PvpFullRotation.IsBasic(fullJob, button))
            {
                var previous = lastBasicInput;
                lastBasicInput = now;
                if (now >= holdUntil && now >= failedUntil && manager->AnimationLock <= 0 &&
                    !player.IsCasting && PvpFullRotation.Reserve(now, previous, fullReadyAt, lastReserve))
                {
                    lastReserve = now;
                    nextTick = now;
                    if (statsOwner != 0) ++diagnostics.AutoPriority;
                    return false;
                }
            }
            if (AllSkills && !soft && (!PvpWarriorPolicy.ExplicitTarget(visible, target) || target == player.GameObjectId))
                deferred = button is not (PvpAbilityPolicy.Guard or PvpAbilityPolicy.Purify or PvpAbilityPolicy.Elixir);
            else if (warrior)
                deferred = PvpWarriorPolicy.DeferInput(button, soft, visible, target, player.GameObjectId);
            else
                deferred = (!soft && DeferManualPause(button, Preferences.Current.PvpTargeting, visible, target)) ||
                    (RotationEnabled && PvpMachinistPolicy.DeferInput(player.ClassJob.RowId, button, soft, visible, target));
            if (!deferred) holdUntil = now + 500;
            // A macro or explicit object may differ from the selected enemy.
            // Keep it for the independent manual check instead of reranking it.
            if ((warrior || AllSkills || (Preferences.Current.PvpManualGuard ||
                    Preferences.Current.PvpPrioritizeElixir) && InPvpFight) &&
                PvpWarriorPolicy.ExplicitTarget(visible, target)) return true;
            if (!Preferences.Current.PvpTargeting || now < failedUntil || button is 0 or > SingleTarget ||
                !CanQueryActions() || hasSoftTarget()) return true;
            routing = true;
            if (Preferences.Current.PvpFocusFire) RefreshFocus(now);
            var unselected = visible == 0 && target is 0 or 0xE0000000;
            var original = target;
            if (button == SingleTarget)
            {
                if (!WrathReady(now)) return true;
                if (!PlanCombo(manager, player, visible, false, out var plan))
                {
                    // A ground, healing or utility recommendation is left alone.
                    // Do not pass an empty hostile request to native auto-targeting.
                    var hint = manager->GetAdjustedActionId(button);
                    if (IsPveAction(hint))
                    {
                        ++diagnostics.PveInputs;
                        return false;
                    }
                    return !unselected || hint is 0 or >= SingleTarget ||
                        data.GetExcelSheet<Skill>().GetRowOrDefault(hint) is not { } row ||
                        !IsHostile(row, player.ClassJob.RowId, false);
                }
                if (visibleTarget() != visible || hasSoftTarget() || !DuelTargetValid(plan.Enemy)) return false;
                // Forward the resolved real action. Passing the virtual button again
                // would reuse Wrath's cached recommendation for the visible target.
                button = plan.Action;
                target = plan.Target;
                empty = visible == 0 && target == plan.Enemy;
            }
            else
            {
                var id = manager->GetAdjustedActionId(button);
                if (id is 0 or >= SingleTarget || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { } row ||
                    !IsHostile(row, player.ClassJob.RowId, false)) return true;
                var selected = Choose(player, row, visible, false);
                if (selected == null) return !unselected;
                if (!DuelTargetValid(selected.GameObjectId)) return false;
                target = selected.GameObjectId;
                empty = visible == 0;
            }
            if (original != target) ++redirected;
            return true;
        }
        catch (Exception ex) { Report(ex); return true; }
        finally { routing = false; }
    }

    internal void ObserveDeferredInput(bool accepted, uint resolved = 0, bool sent = false)
    {
        if (!accepted)
        {
            if (statsOwner != 0 && RotationEnabled) ++diagnostics.FailedInputs;
            return;
        }
        var now = Environment.TickCount64;
        holdUntil = AllSkills && sent && data.GetExcelSheet<Skill>().GetRowOrDefault(resolved)
            is { IsPvP: true, CanTargetHostile: true, ActionCategory.RowId: 2 or 3 or 4 }
            ? Math.Max(holdUntil, now + 200) : PvpWarriorPolicy.AfterInput(holdUntil, now, resolved, true, sent);
    }

    // First successful empty-target request in each mode per job. No target
    // identifiers, player names or positions are recorded.
    private uint manualJob, automaticJob, pendingObservation;
    internal void ObserveEmptyCast(uint action, bool automatic)
    {
        // TryRoute or ObserveDeferredInput already set the input pause.
        try
        {
            ref var previous = ref (automatic ? ref automaticJob : ref manualJob);
            var job = objects.LocalPlayer?.ClassJob.RowId ?? 0;
            if (job == 0 || previous == job) return;
            previous = job;
            pendingObservation = action;
            log.Information("[PvP] 空目标{Mode}提交成功，技能 {Action}，返回时主目标仍为空 {Empty}。",
                automatic ? "自动" : "按键", action, visibleTarget() == 0);
        }
        catch (Exception ex) { Report(ex); }
    }

    private void Report(Exception ex)
    {
        failedUntil = Environment.TickCount64 + 5000;
        state = "PvP 选敌暂时不可用，保留游戏原操作。";
        if (Environment.TickCount64 < nextReport) return;
        nextReport = Environment.TickCount64 + 15000;
#if JOURNAL
        JournalNotice("战斗检查异常","本轮已让出，等待重新核实",true);
#endif
        log.Warning("[PvP] 选敌暂停。{Error}", DiagnosticPrivacy.Error(ex));
    }

    public void Dispose()
    {
        disposed = true;
        EndElixirPursuit();
        VnavNavigation.ClearCache();
        NavexNavigation.ClearCache();
        FinishReview("插件卸载或重载，分段保存");
        ReleaseField();
        ResetAwareness();
        limitSound?.Dispose();
        useSound.Reset();
        DisposeRadarAudio();
        icon.Dispose();
        wrathMode.Reset();
        wrathPause?.Dispose();
        StopFocus();
        burst.Reset();
        RotationEnabled = false;
        framework.Update -= Update;
        client.TerritoryChanged -= OnZone;
        chat.LogMessage -= FieldLog;
        chat.ChatMessage -= FieldNotice;
        duties.DutyCompleted -= OnCompleted;
        FinishMatch();
        ResetRide();
        ClearWrath();
        commands.RemoveHandler(Command);
    }
}
