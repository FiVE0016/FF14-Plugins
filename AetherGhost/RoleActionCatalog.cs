using Lumina.Excel;
using Lumina.Excel.Sheets;
using GameAction = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// Explicit PvE families reviewed on the CN client. A cooldown group alone is not
// an identity: sprint, potions and unrelated GCD spells would otherwise overlap.
internal sealed class RoleActionCatalog(ExcelSheet<GameAction> actions)
{
    internal const uint Unmanaged = uint.MaxValue;
    internal const uint MissingIcon = 135; // GeneralAction 38「目标·禁止」的图标，不绑定该指令。
    private const uint AngelWhisper = 18317, MightyGuard = 11417;
    private bool angelEquipped, guardEquipped;
    private enum Family { Role, Raise, Stance }
    internal sealed record Group(string Label, uint Source);
    private readonly record struct Skill(uint Id, int Level, string Name);
    private readonly Dictionary<uint, Skill[]> byAction = [];
    internal readonly List<Group> Groups = [];

    internal static RoleActionCatalog Build(ExcelSheet<GameAction> actions)
    {
        var result = new RoleActionCatalog(actions);
        void Add(Family family, int group, params ReadOnlySpan<uint> members)
        {
            var targets = new Skill[44];
            var names = new List<string>();
            foreach (var id in members)
            {
                if (actions.GetRowOrDefault(id) is not { IsPvP: false, IsPlayerAction: true } row ||
                    row.ClassJobCategory.RowId == 0 || row.ClassJobLevel == 0 || row.Icon == 0) return;
                var valid = family switch
                {
                    Family.Role => row.IsRoleAction && row.ActionCategory.RowId == 4 &&
                        row.CooldownGroup == group && row.AdditionalCooldownGroup == 0,
                    Family.Raise => !row.IsRoleAction && row.ActionCategory.RowId == 2 &&
                        row.DeadTargetBehaviour == 1 && row.CanTargetParty && !row.CanTargetSelf,
                    Family.Stance => !row.IsRoleAction && row.ActionCategory.RowId == (id == MightyGuard ? 2u : 4u) &&
                        row.CanTargetSelf && !row.CanTargetParty && !row.CanTargetHostile,
                    _ => false,
                };
                if (!valid) return;
                var skill = new Skill(id, row.ClassJobLevel, row.Name.ToString());
                var category = row.ClassJobCategory.Value;
                var any = false;
                for (var job = 1; job < targets.Length; ++job)
                {
                    if (!Includes(category, job)) continue;
                    if (targets[job].Id != 0) return; // Never guess between multiple candidates.
                    any = true;
                    targets[job] = skill;
                }
                if (!any) return;
                names.Add(skill.Name);
            }
            foreach (var id in members) result.byAction.Add(id, targets);
            result.Groups.Add(new(string.Join(" / ", names), members[0]));
        }

        Add(Family.Role, 50, 7541, 7537, 7571);
        Add(Family.Role, 49, 7548, 7559);
        Add(Family.Role, 47, 7531, 7542, 7560);
        Add(Family.Role, 45, 7535, 7562);
        Add(Family.Role, 44, 7538, 7551, 7561, 7863);
        Add(Family.Role, 43, 7533, 7554);
        Add(Family.Role, 42, 7540, 7553);
        Add(Family.Raise, 0, 125, 173, 3603, 24287, 7523, AngelWhisper);
        // CommandId remains the base stance. The game resolves the active
        // stance's cancel action (32065–32068) and the corresponding icon.
        Add(Family.Stance, 0, 28, 48, 3629, 16142, MightyGuard);
        return result;
    }

    // BLU spells have a level of 1 even before learning or equipping them.
    // Read the active spellbook only. Do not change the user's loadout.
    internal void SetBlueMagic(ReadOnlySpan<uint> active)
    {
        angelEquipped = active.Contains(AngelWhisper);
        guardEquipped = active.Contains(MightyGuard);
    }

    private bool Equipped(uint id) => id switch
    {
        AngelWhisper => angelEquipped,
        MightyGuard => guardEquipped,
        _ => true,
    };

    // The nine families decide whether to swap the command. Other job skills
    // can still need a display-only marker. Look up the actual skill, never a
    // shared icon, recast group, target, MP cost or current availability.
    internal ExcelSheet<CraftAction>? CraftActions { private get; set; }

    internal bool IsForeignSkill(uint id, uint job, bool craft)
    {
        if (job is 0 or > 43 || id == 0) return false;
        if (craft)
        {
            if (CraftActions?.GetRowOrDefault(id) is not { } recipe || recipe.ClassJobCategory.RowId == 0)
                return false;
            return !Includes(recipe.ClassJobCategory.Value, (int)job);
        }
        if (actions.GetRowOrDefault(id) is not { IsPvP: false } row || row.ClassJobCategory.RowId == 0 ||
            (!row.IsPlayerAction && row.ClassJobLevel == 0)) return false;
        return !Includes(row.ClassJobCategory.Value, (int)job);
    }

    // Zero means no available equivalent. Unmanaged forbids command replacement.
    internal uint Resolve(uint source, uint job, int level)
    {
        if (!byAction.TryGetValue(source, out var choices)) return Unmanaged;
        if (job >= choices.Length) return 0;
        var skill = choices[job];
        return skill.Level <= level && Equipped(skill.Id) ? skill.Id : 0;
    }

    internal string Preview(Group group, uint job, int level)
    {
        var choices = byAction[group.Source];
        if (job >= choices.Length || choices[job].Id == 0) return "无对应技能";
        var skill = choices[job];
        if (!Equipped(skill.Id)) return $"{skill.Name}（未设置）";
        return level >= skill.Level ? skill.Name : $"{skill.Name}（{skill.Level} 级）";
    }

    // ClassJob.Role combines physical and magical ranged jobs. Use the action's
    // actual category including base classes, ACN, SCH and BLU.
    private static bool Includes(ClassJobCategory c, int job) => job switch
    {
        1 => c.GLA, 2 => c.PGL, 3 => c.MRD, 4 => c.LNC, 5 => c.ARC, 6 => c.CNJ, 7 => c.THM,
        8 => c.CRP, 9 => c.BSM, 10 => c.ARM, 11 => c.GSM, 12 => c.LTW, 13 => c.WVR,
        14 => c.ALC, 15 => c.CUL, 16 => c.MIN, 17 => c.BTN, 18 => c.FSH,
        19 => c.PLD, 20 => c.MNK, 21 => c.WAR, 22 => c.DRG, 23 => c.BRD, 24 => c.WHM,
        25 => c.BLM, 26 => c.ACN, 27 => c.SMN, 28 => c.SCH, 29 => c.ROG, 30 => c.NIN,
        31 => c.MCH, 32 => c.DRK, 33 => c.AST, 34 => c.SAM, 35 => c.RDM, 36 => c.BLU,
        37 => c.GNB, 38 => c.DNC, 39 => c.RPR, 40 => c.SGE, 41 => c.VPR, 42 => c.PCT,
        43 => c.Unknown0, // CN ClassJob 43 (ClassJobCategory 203).
        _ => false,
    };
}
