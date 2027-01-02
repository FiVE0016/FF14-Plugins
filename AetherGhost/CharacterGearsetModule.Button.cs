using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.System.Input;

namespace LocalToolkit;

internal sealed unsafe partial class CharacterGearsetModule
{
    private bool buttonUnavailable;
    private bool observedHover, observedPress;

    // Reuse the native hit target. Adding a separate ImGui button here would
    // capture the press and prevent CharacterClass from receiving it.
    private void DrawRowButton()
    {
        if (!client.IsLoggedIn || gui.GameUiHidden) return;
        var game = Framework.Instance();
        if (game == null || !game->CursorInputs.IsGameWindowFocused) return;
        ref var mouse = ref game->CursorInputs;
        var hit = HitTest(mouse.PositionX, mouse.PositionY, out var page);
        if (hit == null || hit->NodeId is not (8 or 12)) return;
        var row = FindRow(page, hit);
        if (row == null || CharacterBusy() || objects.LocalPlayer is not { IsDead: false }) return;

        var same = pressed is { } key && key.Page == (nint)page && key.Id == page->Id &&
            key.Tab == page->TabIndex && key.Row == (nint)row && key.Hit == (nint)hit;
        var view = ImGui.GetMainViewport();
        // Use the same live client coordinates as HitTest, even if the mouse
        // has not moved since the game refreshed the character panel.
        var origin = new Vector2(hit->ScreenX, hit->ScreenY);
        var size = new Vector2(hit->Width * hit->Transform.M11, hit->Height * hit->Transform.M22);
        var held = (mouse.MouseButtonHeldFlags & MouseButtonFlags.LBUTTON) != 0;
        var state = ButtonState(new(mouse.PositionX, mouse.PositionY), origin, size, held, drawHeld, pressed.HasValue, same);
        if (state == 0) return;
        var draw = ImGui.GetBackgroundDrawList(view);
        if ((draw.Flags & ImDrawListFlags.AllowVtxOffset) == 0 && draw.VtxCurrentIdx > 64000) return;
        PaintButton(draw, view.Pos + origin, size, state == 2);
        if (state == 1 && !observedHover || state == 2 && !observedPress)
        {
            observedHover |= state == 1;
            observedPress |= state == 2;
            log.Information("[点击切职] 职业行首次显示{State}，热区 {Width}×{Height}。",
                state == 2 ? "按下" : "悬停", MathF.Round(size.X), MathF.Round(size.Y));
        }
    }

    internal static int ButtonState(Vector2 mouse, Vector2 origin, Vector2 size,
        bool held, bool drawHeld, bool pending, bool same)
    {
        var end = origin + size;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.Y < 8 || size.X < 3 * size.Y ||
            !(mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < end.X && mouse.Y < end.Y)) return 0;
        if (pending) return same ? 2 : 0;
        // Ignore a stale held flag from either input stream after release.
        return held && drawHeld ? 0 : 1;
    }

    // Coordinates are in the game's already-scaled collision rectangle. Keep
    // the label, icon and experience bars visible under a light gold bevel.
    internal static void PaintButton(ImDrawListPtr draw, Vector2 origin, Vector2 size, bool down)
    {
        var scale = size.Y / 32f;
        var line = MathF.Max(1, scale);
        var inset = new Vector2((down ? 2f : .5f) * scale);
        var a = origin + inset;
        var b = origin + size - inset;
        var radius = 5 * scale;
        draw.PushClipRect(origin, origin + size, true);
        try
        {
            draw.AddRectFilled(a, b, down ? 0x54263B51u : 0x2085D3FFu, radius);
            draw.AddRect(a, b, down ? 0xFF78CDFFu : 0xCB91CCEEu, radius, ImDrawFlags.None, line);
            var left = a.X + radius;
            var right = b.X - radius;
            var top = a.Y + line * 1.5f;
            var bottom = b.Y - line * 1.5f;
            draw.AddLine(new(left, top), new(right, top), down ? 0xC8101820u : 0x89DDF7FFu, line);
            draw.AddLine(new(left, bottom), new(right, bottom), down ? 0xC68ECFFFu : 0x86121D24u, line);

            // The right end of the hit target is clear of both progress bars.
            var center = origin + new Vector2(size.X - 13 * scale, size.Y * .5f);
            if (down) center += new Vector2(1.2f, 1.2f) * scale;
            var ink = down ? 0xFF294663u : 0xFFACDEFFu;
            draw.AddCircleFilled(center, 8.5f * scale, down ? 0xFF85D4FFu : 0xBA142333u);
            draw.AddCircle(center, 8.5f * scale, down ? 0xFFF0F8FFu : 0xC080B9DAu, 0, line);
            var tip = center + new Vector2(2f * scale, 0);
            draw.AddLine(center - new Vector2(1.6f, 3.6f) * scale, tip, ink, 1.8f * line);
            draw.AddLine(tip, center + new Vector2(-1.6f, 3.6f) * scale, ink, 1.8f * line);
        }
        finally { draw.PopClipRect(); }
    }
}
