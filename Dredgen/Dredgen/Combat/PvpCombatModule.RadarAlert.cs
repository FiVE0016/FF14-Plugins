using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpRadarAlert radarAlert = new();

    private readonly Dictionary<uint, int> radarBasicRanges = new();

    internal int RadarBasicRange(uint job)
    {
        if (data == null || job == 0) return 0;
        if (radarBasicRanges.TryGetValue(job, out var range)) return range;
        var id = PvpTargetPolicy.BasicAttack(job);
        if (id == 0 || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not
            { IsPvP: true, CanTargetHostile: true, Range: > 0 } row || row.ClassJob.RowId != job) return 0;
        return radarBasicRanges[job] = row.Range;
    }

    // Secondary splash contacts are not primary targets. The extended
    // radius here must not authorize an attack or a radar alert.
    private static bool InRadarReach(IPlayerCharacter player, IPlayerCharacter enemy, Skill skill, int range)
    {
        var distance = Edge(player, enemy);
        var target = (GameObject*)enemy.Address;
        if (!enemy.IsTargetable || !(distance <= range) ||
            !ActionManager.CanUseActionOnTarget(skill.RowId, target)) return false;
        if (distance <= skill.Range)
        {
            var result = ActionManager.GetActionInRangeOrLoS(skill.RowId, (GameObject*)player.Address, target);
            if (result != 565) return result == 0;
        }
        return BGCollisionModule.MemberFunctionPointers.RaycastMaterialFilter != null &&
            GroundLineClear(player.Position, enemy.Position);
    }

    private PvpRadarSight CheckRadarSight(IPlayerCharacter player, IPlayerCharacter enemy,
        Skill? basic, int range, bool checkCover)
    {
        if (basic is not { } skill || range <= 0) return default;
        // Callers already tested the configured horizontal ring. Even an
        // elevated target outside the estimated 3D radius gets a native check.
        var check = CheckDirected(player, enemy, skill, checkAmbiguousCover: checkCover);
        if (checkCover && check.Code != 0 && Environment.TickCount64 >= nextRadarRangeLog)
            TraceRange(Environment.TickCount64, skill, check, "雷达基础攻击");
        return PvpRadarSight.From(check.Result);
    }

    private bool TryRadarSound(int soundId, int volume)
    {
        try
        {
            if (soundId is < 1 or > Configuration.RadarSoundCount ||
                disposed || framework == null || framework.IsFrameworkUnloading || client?.IsLoggedIn != true ||
                UIGlobals.MemberFunctionPointers.PlaySoundEffect == null) return false;
            if (volume <= 0) return true;
            if (volume >= 100)
            {
                UIGlobals.PlayChatSoundEffect((uint)soundId);
                return true;
            }
            // API 15 PlayChatSoundEffect maps 1..16 to system sound 37..52.
            // This gain belongs to this voice only. Do not change any sound bus.
            if (SoundManager.Addresses.Instance.Value == 0 ||
                SoundManager.MemberFunctionPointers.PlaySystemSound == null) return false;
            var manager = SoundManager.Instance();
            return manager != null && manager->PlaySystemSound("sound/system/se_ui.scd"u8,
                volume / 100f, (uint)soundId + 36u, 0, true, SoundVolumeCategory.Player) != null;
        }
        catch (Exception) { return false; }
    }
}
