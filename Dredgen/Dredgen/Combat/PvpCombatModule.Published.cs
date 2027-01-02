using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // Copy public marker values during the UI draw only. A different area,
    // closed map, stale frame or hidden UI must never keep old symbols alive.
    private sealed record PublishedSnapshot(uint Zone, long Time, PvpFieldMarker[] Markers);
    private volatile PublishedSnapshot? published, miniPublished;
    private long nextPublishedReport;
    private string? FieldVersion => data.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version;

    private void ResetPublished()
    {
        published = miniPublished = null;
        nextPublishedReport = nextMapScan = 0;
    }

    private static PublishedSnapshot? Fresh(PublishedSnapshot? value, uint zone, long now) =>
        value != null && value.Zone == zone && now - value.Time is >= 0 and < 350 ? value : null;

    private void PublishMarkers(uint zone, AddonAreaMap* window, PvpNativeArea area, Vector2 origin)
    {
        if (completed || !Preferences.Current.PvpMap.FieldMarkers ||
            PvpMapSheet.Find(zone) is not { IsLargeBattle: true } sheet ||
            !PvpMapImageLease.SameMap(sheet, AgentMap.Instance(), false))
        {
            published = null;
            return;
        }
        var now = Environment.TickCount64;
        if (Fresh(published, zone, now) is { } last && now - last.Time < 100) return;
        try
        {
            var markers = PvpPublishedMap.ReadArea(window, area, origin, FieldVersion);
            if (published == null) nextMapScan = 0;
            published = new(zone, now, markers);
        }
        catch (Exception error)
        {
            published = null;
            PublishedFailure(error, now);
        }
    }

    private void PublishMini(uint zone, AddonNaviMap* window)
    {
        if (completed || !Preferences.Current.PvpMap.FieldMarkers ||
            PvpMapSheet.Find(zone) is not { IsLargeBattle: true } sheet ||
            !PvpMapImageLease.SameMap(sheet, AgentMap.Instance(), true))
        {
            miniPublished = null;
            return;
        }
        var now = Environment.TickCount64;
        if (Fresh(miniPublished, zone, now) is { } last && now - last.Time < 100) return;
        try
        {
            miniPublished = new(zone, now, PvpPublishedMap.ReadMini(window, FieldVersion));
        }
        catch (Exception error)
        {
            miniPublished = null;
            PublishedFailure(error, now);
        }
    }

    private void PublishedFailure(Exception error, long now)
    {
        if (now < nextPublishedReport) return;
        nextPublishedReport = now + 15000;
        log.Warning("[战场标记] 原版界面标记暂不可用，继续读取前线位置和独立点位。{Error}", DiagnosticPrivacy.Error(error));
    }
}
