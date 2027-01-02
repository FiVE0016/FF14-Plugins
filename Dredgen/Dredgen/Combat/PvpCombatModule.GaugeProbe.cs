using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpGaugeProbe? gaugeProbe;
    private long nextGaugeProbe;
    private bool gaugeProbeStopped;
    private string gaugeProbeNote = "敌方极限槽未知";

    private void ResetGaugeProbe()
    {
        gaugeProbe = null;
        nextGaugeProbe = 0;
        gaugeProbeStopped = false;
        gaugeProbeNote = "敌方极限槽未知";
    }

    private string GaugeProbeFor(uint entityId, long now) =>
        "敌方极限槽" + (RotationEnabled && Awareness.Active && tacticalSelf == statsOwner && tacticalZone == statsZone
            ? gaugeProbe?.Describe(entityId, now) ?? "未知" : "未知");

    private string GaugeJob(uint job) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(job)?.Name.ExtractText(useSoftHyphen: false) ?? "未知职业";

    private bool GaugeTargetDead(uint entity) =>
        objects.SearchById(entity) is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter
            { Address: not 0, IsDead: true } target && target.EntityId == entity;

    private string GaugeProbeSummary()
    {
        if (gaugeProbe == null) return gaugeProbeNote;
        var snapshot = gaugeProbe.Snapshot(Environment.TickCount64, GaugeJob);
        return snapshot.Length == 0 ? gaugeProbe.Summary : gaugeProbe.Summary + Environment.NewLine + snapshot;
    }

    private void StopGaugeProbe(string note)
    {
        gaugeProbe = null;
        gaugeProbeStopped = true;
        gaugeProbeNote = $"敌方极限槽未知（{note}）";
    }

    // Called only from RefreshMatch on the framework thread. No addon changes,
    // subscriptions, memory searches or retained pointers. Raw HUD data stays here.
    private void SampleGaugeProbe(long now, int current, int max)
    {
        if (gaugeProbeStopped || now < nextGaugeProbe) return;
        nextGaugeProbe = now + 250;
        try
        {
            if (statsOwner == 0 || statsZone != client.TerritoryType || !InPvp() || !RotationEnabled ||
                !Awareness.Active || tacticalZone != statsZone || tacticalSelf != statsOwner ||
                max <= 0 || current < 0 || current > max)
            {
                gaugeProbe?.Invalidate();
                return;
            }
            if (gaugeProbe == null)
            {
                var zone = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(statsZone);
                // 149 is the old Wolves' Den arena, also tagged as use 28.
                if (statsZone == 149 || zone is not { IsPvpZone: true, TerritoryIntendedUse.RowId:
                    (uint)TerritoryIntendedUse.CrystallineConflict or (uint)TerritoryIntendedUse.CrystallineConflictCustomMatch })
                {
                    StopGaugeProbe(zone?.TerritoryIntendedUse.RowId == (uint)TerritoryIntendedUse.Frontline
                        ? "纷争前线不采样" : "仅水晶冲突采样");
                    return;
                }
                gaugeProbe = new();
            }

            if (AtkStage.StaticAddressPointers.ppInstance == null ||
                AtkArrayDataHolder.MemberFunctionPointers.GetNumberArrayData == null)
            {
                StopGaugeProbe("界面读取接口不可用，本局停止采样");
                return;
            }
            var stage = AtkStage.Instance();
            var arrays = stage != null ? stage->AtkArrayDataHolder : null;
            const int index = (int)NumberArrayType.PvPMKS;
            if (arrays == null || arrays->NumberArrays == null || arrays->NumberArrayKeys == null ||
                arrays->NumberArrayCount <= index)
            {
                gaugeProbe.Invalidate();
                return;
            }
            var hud = arrays->GetNumberArrayData(index);
            if (hud == null || hud->IntArray == null || hud->Size == 0 || hud->SubscribedAddonsCount == 0)
            {
                gaugeProbe.Invalidate();
                return;
            }
            if (hud->Size is < 0 or > PvpGaugeProbe.SizeLimit)
            {
                StopGaugeProbe("界面数据长度异常，本局停止采样");
                return;
            }
            var result = gaugeProbe.Sample(now, statsOwner, current, max,
                new ReadOnlySpan<int>(hud->IntArray, hud->Size), Awareness.Contacts, Awareness.SampleTime);
            if (result != null) log.Information("[PvP] 水晶冲突极限槽诊断　{Observation}", result);
            if (gaugeProbe.TrackPresence(now, Awareness.Contacts, GaugeTargetDead, GaugeJob) is { } change)
                log.Information("[PvP] 水晶冲突观察　{Change}", change);
            if (gaugeProbe.Periodic(now, GaugeJob) is { Length: > 0 } snapshot)
                log.Information("[PvP] 水晶冲突　{Snapshot}", snapshot);
        }
        catch (Exception)
        {
            // Optional diagnostics must never suspend a combat update or log native details.
            StopGaugeProbe("界面读取异常，本局停止采样");
        }
    }
}
