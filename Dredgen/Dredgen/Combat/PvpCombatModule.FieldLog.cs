using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextResourceScan;
    private long nextSiteError;
    private readonly PvpPublishedObjectives supplementalSites = new();
    private long nextSupplementReport;
    private uint sealInteraction;
    private readonly List<Site> borderResources = new();
    private Site[]? lastBorderSites, mergedBorderSites;

    private void FieldLog(ILogMessage message)
    {
        if (disposed || completed || mapDirector is not { } observer) return;
        try
        {
            if (PvpMapDirector.Parameters(observer.Zone, message.LogMessageId) != 0 && observer.Zone == PvPMapZone)
                observer.Message(message);
        }
        catch (Exception ex) { SiteFailure(ex); }
    }

    private void FieldNotice(IHandleableChatMessage message)
    {
        if (disposed || completed || mapDirector is not { Zone: 1273 or 431 or 554 } observer) return;
        try
        {
            if (message.LogKind == XivChatType.SystemMessage && message.OriginalSender.IsEmpty && observer.Zone == PvPMapZone)
                observer.Notice(message.OriginalMessage.ExtractText(useSoftHyphen: false));
        }
        catch (Exception ex) { SiteFailure(ex); }
    }

    private void SiteFailure(Exception ex)
    {
        var now = Environment.TickCount64;
        if (now < nextSiteError) return;
        nextSiteError = now + 15000;
        log.Warning("[战场据点] 本次更新不可用，仍可使用战术地图。{Error}", DiagnosticPrivacy.Error(ex));
    }

    private void UpdateField(long now)
    {
        var zone = PvPMapZone;
        if (mapDirector != null && (mapDirector.Zone != zone || completed)) ReleaseField();
        var course = PvpCrystalCourse.Find(zone);
        if (completed || course == null && zone is not (431 or 554 or 888 or 1273 or 1313)) return;
        try
        {
            if (mapDirector == null)
            {
                mapDirector = new(pi, log, zone);
                log.Information("[战场据点] 区域 {Zone} 开始同步，查看原图时继续记录。", zone);
            }
            mapDirector.Refresh(now);
            if (course != null)
            {
                ReadCrystal(course, now);
                return;
            }
            if (zone == 431 && now >= nextResourceScan)
            {
                nextResourceScan = now + MapIntervalMs;
                sealInteraction = 0;
                if (Preferences.Current.PvpHoldObjective &&
                    !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] &&
                    !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51] &&
                    objects.LocalPlayer is IPlayerCharacter { Address: not 0, IsDead: false } self &&
                    PvpFrontlineObjective.NearSeal(self.Position) is { } key && key != 0)
                {
                    // A nearby usable switch is independent evidence even with
                    // both maps hidden. It cannot supply a rank or an owner.
                    foreach (var obj in objects.EventObjects)
                    {
                        if (obj.Address == 0 || obj.BaseId != key || !obj.IsTargetable ||
                            obj.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj ||
                            PvpFrontlineObjective.NearSeal(obj.Position) != key) continue;
                        sealInteraction = key;
                        break;
                    }
                }
                return;
            }
            if (zone is not (554 or 1273) || now < nextResourceScan) return;
            nextResourceScan = now + MapIntervalMs;
            borderResources.Clear();
            if (!condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] &&
                !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51] &&
                objects.LocalPlayer is IPlayerCharacter { Address: not 0 })
            {
                foreach (var obj in objects.CharacterManagerObjects)
                {
                    if (obj is not IBattleNpc { Address: not 0, OwnerId: 0 or 0xE0000000 } npc ||
                        !PvpResourcePolicy.Objective(zone, npc.BaseId, npc.NameId, npc.OwnerId, npc.MaxHp)) continue;
                    var position = npc.Position;
                    var at = new Vector2(position.X, position.Z);
                    if (!float.IsFinite(at.LengthSquared())) continue;
                    var available = npc.IsTargetable && !npc.IsDead && npc.CurrentHp > 0;
                    if (zone == 554)
                        mapDirector.ObserveIce(npc.BaseId, npc.NameId, at, available, npc.IsDead, npc.CurrentHp, npc.MaxHp);
                    else if (available)
                        borderResources.Add(new(10 + borderResources.Count, at, -1, false, npc.BaseId switch
                            { 3096 => 'X', 18365 => '+', _ => 'D' })
                            { ResourceHealth = Site.Remaining(npc.CurrentHp, npc.MaxHp) });
                }
            }
            mergedBorderSites = null;
        }
        catch (Exception ex)
        {
            borderResources.Clear();
            mergedBorderSites = null;
            sealInteraction = 0;
            supplementalSites.Reset();
            SiteFailure(ex);
        }
    }

    private Site[] ActiveSites(uint zone)
    {
        if (mapDirector == null || mapDirector.Zone != zone || completed) return [];
        var sites = mapDirector.Snapshot;
        if (zone is 431 or 888 or 1313)
            return supplementalSites.Current(zone, sites, Environment.TickCount64);
        if (zone != 1273 || borderResources.Count == 0) return sites;
        if (mergedBorderSites == null || !ReferenceEquals(lastBorderSites, sites))
        {
            lastBorderSites = sites;
            mergedBorderSites = [.. sites, .. borderResources];
        }
        return mergedBorderSites;
    }
}
