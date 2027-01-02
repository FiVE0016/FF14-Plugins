using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    // No new window, input capture, timer or texture. Rebuild strings only when the
    // displayed player, active window or whole-second countdown changes.
    private static PvpThreatView.Readout stripRow;
    private static string stripFull = "", stripShort = "", stripMinimal = "";

    internal static bool HasThreatStrip(PvpCombatModule combat)
    {
        if (combat.Threats is not { } view || !view.Fresh(Environment.TickCount64)) return false;
        var cfg = combat.Preferences.Current;
        return cfg.PvpTacticalHud && (cfg.PvpCooldownWatch && view.Summary.Timed ||
            cfg.PvpBurstWatch && view.Summary.Rank > 0);
    }

    internal static void DrawThreatStrip(ImDrawListPtr draw, PvpCombatModule combat, PvpRadarColors colors,
        Vector2 start, Vector2 end, float em)
    {
        if (!HasThreatStrip(combat) || !(em > 0 && end.X > start.X && end.Y > start.Y)) return;
        var cfg = combat.Preferences.Current;
        var row = combat.Threats.Summary with { Locks = 0, Hits = 0 };
        if (!cfg.PvpCooldownWatch) row = row with { Guard = 0, Purify = 0, Key = 0 };
        if (!cfg.PvpBurstWatch) row = row with { Rank = 0, Burst = null };
        if (stripRow != row)
        {
            stripRow = row;
            var job = PvpJobName(row.Job);
            var label = (row.Selected ? "选 " : "敌 ") + job;
            var danger = row.Rank > 0 ? " " + row.Burst : "";
            var key = row.Key > 0 ? $" {PvpThreatCatalog.Skill(row.Job).Name}≈{row.Key}s" : "";
            var guard = row.Guard > 0 ? $" 防≈{row.Guard}s" : "";
            var purify = row.Purify > 0 ? $" 净≈{row.Purify}s" : "";
            var timers = key + guard + purify;
            var single = key.Length > 0 ? key : guard.Length > 0 ? guard : purify;
            stripFull = label + danger + timers;
            stripShort = label + danger + single;
            stripMinimal = job + (danger.Length > 0 ? danger : single);
        }
        var maxWidth = end.X - start.X - .45f * em;
        var text = stripFull;
        var extent = ImGui.CalcTextSize(text);
        if (extent.X > maxWidth) extent = ImGui.CalcTextSize(text = stripShort);
        if (extent.X > maxWidth) extent = ImGui.CalcTextSize(text = stripMinimal);
        if (extent.X > maxWidth || extent.Y > end.Y - start.Y + 1) return;
        var offset = start + new Vector2(.22f * em, Math.Max(0, (end.Y - start.Y - extent.Y) * .5f));
        var back = new Vector2(offset.X + extent.X + .22f * em, end.Y);
        draw.AddRectFilled(start, back, PvpRadarColors.Opacity(colors.HudBack, 198), .2f * em);
        DredgenTheme.Label(draw, offset, row.Rank > 0 ? colors.Warning : colors.HudText, text);
    }
}
