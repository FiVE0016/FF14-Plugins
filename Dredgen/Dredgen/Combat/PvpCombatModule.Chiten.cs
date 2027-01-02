using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpChiten.Contact[] chitenContacts = new PvpChiten.Contact[48];
    private long chitenFrame, nextChitenLog;
    private uint chitenOwner, chitenZone;
    private int chitenCount;
    private (uint Owner, uint Zone, long At, Vector3 Point) saltedGround;

    // This feature never hooks game input, redirects manual targets or touches
    // either action queue. Recommendations and one-key actions keep their rules.
    private bool AvoidChiten => Preferences.Current.PvpChitenProtection && AutomaticOffense;

    private bool ChitenDirect(ReadOnlySpan<uint> statuses) => PvpChiten.Direct(statuses) && AvoidChiten;

    private static bool ChitenStatus(IBattleChara actor, uint id)
    {
        foreach (var effect in actor.StatusList)
            if (effect.StatusId == id) return true;
        return false;
    }

    // Keep only value types and share the list between candidates in one
    // framework update. Refresh at actual submission, even within the same frame.
    private ReadOnlySpan<PvpChiten.Contact> ChitenContacts(IPlayerCharacter player, bool refresh)
    {
        var frame = framework.LastUpdateUTC.Ticks;
        var zone = client.TerritoryType;
        if (!refresh && frame != 0 && frame == chitenFrame && chitenOwner == player.EntityId && chitenZone == zone)
            return chitenContacts.AsSpan(0, chitenCount);
        chitenFrame = frame;
        chitenZone = zone;
        chitenOwner = player.EntityId;
        chitenCount = 0;
        var basic = PvpTargetPolicy.BasicAttack(player.ClassJob.RowId);
        if (basic == 0 || ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null) return default;
        foreach (var actor in objects.CharacterManagerObjects)
        {
            if (actor is not IPlayerCharacter { Address: not 0, IsDead: false, CurrentHp: > 0,
                    IsTargetable: true, ClassJob.RowId: 34 } sam ||
                sam.EntityId == player.EntityId || !IsDuelOpponent(sam.EntityId) ||
                !ChitenStatus(sam, PvpChiten.Status) ||
                !ActionManager.CanUseActionOnTarget(basic, (GameObject*)sam.Address)) continue;
            chitenContacts[chitenCount++] = new(sam.Position, sam.HitboxRadius);
            if (chitenCount == chitenContacts.Length) break;
        }
        return chitenContacts.AsSpan(0, chitenCount);
    }

    private bool ChitenVeto(uint id, long now, bool submit, bool primary)
    {
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextChitenLog)
        {
            nextChitenLog = now + 2000;
            log.Information("[地天保护] 自动攻击 {Action}，{Stage}发现{Reason}，跳过本次候选，未发出请求。",
                id, submit ? "提交复核" : "选敌", primary ? "主目标地天" : "预计波及地天武士");
        }
        return true;
    }

    private bool ChitenSplash(IPlayerCharacter player, Skill row, Vector3 aim, long now, bool submit)
    {
        var id = row.RowId;
        var fire = player.ClassJob.RowId == PvpBlackMagePolicy.Job &&
            PvpBlackMageTactics.HasSplash(id, true) && ChitenStatus(player, 4315);
        var area = PvpChiten.Footprint(id, row.CastType, row.EffectRange, row.XAxisModifier, row.CanTargetHostile,
            fire, id == 39186 && ChitenStatus(player, 4098));
        if (area.Shape == PvpChiten.Shape.None) return false;
        var origin = player.Position;
        var face = player.Rotation;
        foreach (var sam in ChitenContacts(player, submit))
            if (PvpChiten.Covers(area, origin, aim, face, sam))
                return ChitenVeto(id, now, submit, false);
        return false;
    }

    private bool ChitenCandidate(IPlayerCharacter player, IBattleChara enemy, Skill row, uint actual,
        ReadOnlySpan<uint> statuses, long now)
    {
        if (!AvoidChiten) return false;
        if (PvpChiten.Direct(statuses)) return ChitenVeto(actual, now, false, true);
        // A self-centred action can be using a basic attack only to find a
        // nearby contact. Never infer its geometry from that probe.
        if (actual != row.RowId) return false;
        return ChitenSplash(player, row, row.CanTargetHostile ? enemy.Position : player.Position, now, false);
    }

    private bool ChitenHold(Skill row, ulong target, long now)
    {
        if (!AvoidChiten || objects.LocalPlayer is not { Address: not 0 } player) return false;
        var id = row.RowId;
        // Earth's Reply doubles as an emergency heal. Preserve that use.
        if (id == 29483 && Health(player) <= 65) return false;
        if (id is 41470 or 41457)
            target = MarkedVictim(player.EntityId, id == 41470 ? 1323u : 3206u);
        var aim = player.Position;
        if (target is not (0 or 0xE0000000) && target != player.GameObjectId &&
            objects.SearchById(target) is IBattleChara { Address: not 0 } victim)
        {
            if (ChitenStatus(victim, PvpChiten.Status)) return ChitenVeto(id, now, true, true);
            aim = victim.Position;
        }
        else if (row.CanTargetHostile || id is 41470 or 41457) return false;
        if (id == 29095 && saltedGround.Owner == player.EntityId && saltedGround.Zone == client.TerritoryType &&
            now - saltedGround.At is >= 0 and <= 10500) aim = saltedGround.Point;
        return ChitenSplash(player, row, aim, now, true);
    }

    private bool ChitenGround(IPlayerCharacter player, uint id, Vector3 point, long now) =>
        AvoidChiten && data.GetExcelSheet<Skill>().GetRowOrDefault(id) is { IsPvP: true } row &&
        ChitenSplash(player, row, point, now, true);
}
