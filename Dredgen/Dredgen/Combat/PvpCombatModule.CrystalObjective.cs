using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private int crystalIndex = -1, crystalHome;
    private uint crystalEntity, crystalLocal;
    private long nextCrystalScan, nextCrystalTrace;
    private Vector2? crystalPosition;

    private void ResetCrystal()
    {
        crystalPosition = null;
        crystalIndex = -1;
        crystalHome = 0;
        crystalEntity = crystalLocal = 0;
        nextCrystalScan = nextCrystalTrace = 0;
    }

    // One object slot per frame, including when the map is closed. Re-acquire
    // the NPC by both CN identifiers if the slot is recycled. No pointer retained.
    private void ReadCrystal(PvpCrystalCourse course, long now)
    {
        crystalPosition = null;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            objects.LocalPlayer is not IPlayerCharacter { Address: not 0, EntityId: not (0 or 0xE0000000) } me) return;
        if (crystalLocal != me.EntityId)
        {
            ResetCrystal();
            crystalLocal = me.EntityId;
        }
        if (crystalHome == 0)
            crystalHome = course.Spawn(new(me.Position.X, me.Position.Z));
        if ((uint)crystalIndex < (uint)objects.Length)
        {
            var obj = (GameObject*)objects.GetObjectAddress(crystalIndex);
            if (obj != null && obj->EntityId == crystalEntity)
            {
                var pos = (Vector3)obj->Position;
                if (float.IsFinite(pos.LengthSquared())) crystalPosition = new(pos.X, pos.Z);
            }
        }
        if (crystalPosition == null && now >= nextCrystalScan)
        {
            nextCrystalScan = now + 250;
            foreach (var obj in objects.CharacterManagerObjects)
            {
                if (obj is not IBattleNpc { Address: not 0, BaseId: PvpCrystalCourse.Base, NameId: PvpCrystalCourse.Name,
                    EntityId: not (0 or 0xE0000000) } crystal || !float.IsFinite(crystal.Position.LengthSquared())) continue;
                crystalIndex = crystal.ObjectIndex;
                crystalEntity = crystal.EntityId;
                crystalPosition = new(crystal.Position.X, crystal.Position.Z);
                nextCrystalTrace = 0;
                break;
            }
        }
        if (now < nextCrystalTrace || !Preferences.Current.PvpOffenseDiagnostics) return;
        nextCrystalTrace = now + 30000;
        log.Information("[战术水晶] 区域 {Zone}，已定位 {Seen}，已核实阵营 {Team}，人数事件 {Signal}，占点仅撤离 {Hold}，本人在圈内 {Inside}。",
            PvPMapZone, crystalPosition.HasValue, crystalHome != 0, mapDirector?.CrystalSignal >= 0,
            Preferences.Current.PvpHoldObjective, crystalPosition is { } at &&
                PvpCrystalCourse.Inside(new(me.Position.X, me.Position.Z), at));
    }

    private PvpCrystalCourse.Sample? CrystalSample(uint zone, IPlayerCharacter me, Vector3 origin,
        ReadOnlySpan<PvpAwareness.Contact> players)
    {
        if (completed || mapDirector?.Zone != zone || crystalLocal != me.EntityId ||
            crystalPosition is not { } at || !Preferences.Current.PvpMap.CrystalCapture) return null;
        var signal = mapDirector.CrystalSignal;
        var own = new Vector2(origin.X, origin.Z);
        var ally = !me.IsDead && me.CurrentHp > 0 && PvpCrystalCourse.Inside(own, at);
        var enemy = false;
        if (signal < 0 || crystalHome == 0)
            foreach (ref readonly var p in players)
            {
                if (p.Hp <= 0 || !PvpCrystalCourse.Inside(own + new Vector2(p.X, p.Z), at)) continue;
                if (p.Enemy) enemy = true;
                else ally = true;
            }
        return new(at, PvpCrystalCourse.Occupancy(signal, crystalHome, ally, enemy));
    }

    private bool HoldObjectivePosition()
    {
        if (!AutomaticOffense || !Preferences.Current.PvpHoldObjective || completed ||
            objects.LocalPlayer is not IPlayerCharacter { Address: not 0, IsDead: false, CurrentHp: > 0 } me)
            return false;
        var zone = PvPMapZone;
        if (PvpCrystalCourse.Find(zone) == null) return InsideFrontlineObjective(me, zone);
        return mapDirector?.Zone == zone && crystalLocal == me.EntityId && crystalPosition is { } at &&
            PvpCrystalCourse.Inside(new(me.Position.X, me.Position.Z), at);
    }
}
