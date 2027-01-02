using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private uint fieldProbeZone;
    private long nextFieldProbe, nextProbeReport, nextProbeWarning;
    private int fieldSamples, slotPeak, enemyPeak, publishedPeak;

    private void StopFieldDiagnostics()
    {
        if (fieldSamples > 0)
            log.Information("[前线位置] 区域 {Zone} 结束，共 {Samples} 次有效采样。48 槽中有效位置峰值 {Valid}，与已加载敌方标识匹配峰值 {Enemies}，与原生发布点匹配峰值 {Published}。",
                fieldProbeZone, fieldSamples, slotPeak, enemyPeak, publishedPeak);
        fieldProbeZone = 0;
        fieldSamples = slotPeak = enemyPeak = publishedPeak = 0;
        nextFieldProbe = nextProbeReport = nextProbeWarning = 0;
    }

    private void ProbeUnavailable(long now, string reason)
    {
        if (now < nextProbeWarning) return;
        nextProbeWarning = now + 30000;
        log.Information("[前线位置] 区域 {Zone} 跳过本次采样，{Reason}。本次不计为零人。", fieldProbeZone, reason);
    }

    // Deliberately independent of map opening, tactical mode and the drawing callback.
    // The framework thread retains only counts, even when switching back to the game map.
    private void SampleFieldDiagnostics(long now)
    {
        var zone = PvPMapZone;
        if (completed || !Preferences.Current.PvpMap.FieldDiagnostics || PvpFrontlineProbe.Expected(zone).Map == 0)
        {
            if (fieldProbeZone != 0) StopFieldDiagnostics();
            return;
        }
        if (fieldProbeZone != zone)
        {
            StopFieldDiagnostics();
            fieldProbeZone = zone;
        }
        if (now < nextFieldProbe) return;
        nextFieldProbe = now + 1000;
        try
        {
            if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                condition[ConditionFlag.LoggingOut] || objects.LocalPlayer is not { Address: not 0 } self) return;
            var version = data.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version;
            if (!PvpFrontlineProbe.Supported(version))
            {
                ProbeUnavailable(now, "客户端或卫月结构版本尚未核实");
                return;
            }
            if (EventFramework.StaticAddressPointers.ppInstance == null ||
                EventFramework.MemberFunctionPointers.GetContentDirector == null ||
                ActionManager.MemberFunctionPointers.ClassifyTarget == null)
            {
                ProbeUnavailable(now, "战场接口未就绪");
                return;
            }
            var events = EventFramework.Instance();
            var director = events == null ? null : events->GetContentDirector();
            var agent = AgentMap.Instance();
            Span<PvpFrontlineProbe.Known> loaded = stackalloc PvpFrontlineProbe.Known[72];
            var used = 0;
            foreach (var entry in objects.CharacterManagerObjects)
            {
                if (entry is not IPlayerCharacter { Address: not 0, EntityId: not (0 or 0xE0000000) } actor ||
                    actor.EntityId == self.EntityId) continue;
                var character = (Character*)actor.Address;
                loaded[used++] = new(actor.GameObjectId, character->ContentId,
                    ActionManager.ClassifyTarget(character) == ActionManager.TargetCategory.Enemy);
                if (used == loaded.Length) break;
            }
            if (!PvpFrontlineProbe.TryMeasure(version, zone, director, agent, loaded[..used], out var counts))
            {
                ProbeUnavailable(now, "战场编号、地图或事件列表尚未就绪");
                return;
            }
            fieldSamples++;
            slotPeak = Math.Max(slotPeak, counts.Valid);
            enemyPeak = Math.Max(enemyPeak, counts.Enemy);
            publishedPeak = Math.Max(publishedPeak, counts.PublishedMatches);
            if (now < nextProbeReport) return;
            nextProbeReport = now + 30000;
            log.Information("[前线位置] 区域 {Zone}，48 槽有图标 {Occupied}，有效位置 {Valid}，与已加载敌方标识匹配 {Enemies}，未确认 {Unknown}，与原生发布点匹配 {Matches}。事件表 {Rows}，发布 {Published}，本图有效 {Current}，零半径点 {Points}，其中按区域匹配 {Territory}。累计采样 {Samples}，有效位置峰值 {Peak}，敌方匹配峰值 {EnemyPeak}。",
                zone, counts.Occupied, counts.Valid, counts.Enemy, counts.Unconfirmed, counts.PublishedMatches,
                counts.Backing, counts.Published, counts.Current, counts.Points, counts.ByTerritory, fieldSamples, slotPeak, enemyPeak);
        }
        catch (Exception ex)
        {
            ProbeUnavailable(now, DiagnosticPrivacy.Error(ex));
        }
    }
}
