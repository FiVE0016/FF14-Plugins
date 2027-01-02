using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;

namespace LocalToolkit;

// The background draw list has no ImGui mouse ownership. Dalamud
// drops uncaptured wheel events from ImGui's queue and passes them to the game.
// Subscribe after its own handler and claim only an otherwise unhandled wheel.
internal sealed class PvpCrystalWheel : IDisposable
{
    private const string Namespace = "Dalamud.Hooking.WndProcHook.";
    private const uint MouseWheel = 0x020A;
    private const int MaxAge = 90;
    private readonly Lock gate = new();
    private readonly Func<nint> window;
    private readonly Func<nint, int, int, Vector2?> project;
    private readonly Func<long> clock;
    private readonly IPluginLog? log;
    private Action? detach;
    private nint target;
    private Vector2 mouse;
    private long published;
    private int pending;

    // Left-button events are observed, never claimed. They already contain
    // client coordinates, unlike WM_MOUSEWHEEL (screen coordinates).
    private const uint LeftDown = 0x201, LeftUp = 0x202, LeftDouble = 0x203, Move = 0x200;
    private const uint KillFocus = 0x08, CancelMode = 0x1F, CaptureChanged = 0x215;
    private const int ClickAge = 200;
    private nint clickTarget;
    private long clickPublished;
    private Vector2 clickMouse, clickCenter;
    private float clickRadius, dragSquared;
    private bool clickSquare;
    private Vector2? pressed;
    private bool releasePending;
    private (Vector2 Down, Vector2 Up)? clicked;
    private readonly Func<nint>? foreground;
    private readonly Func<nint, Vector2?> readRelease;

    internal bool Active => Volatile.Read(ref detach) != null;

    internal PvpCrystalWheel(IDalamudPluginInterface pi, IPluginLog log)
        : this(() => pi.UiBuilder.WindowHandlePtr, ToClient, () => Environment.TickCount64, ReadLeftRelease)
    {
        this.log = log;
        foreground = GetForegroundWindow;
        try
        {
            var api = typeof(IDalamudPluginInterface).Assembly;
            if (!PvpClientCompatibility.SupportsWheel(api.GetName().Version))
                throw new NotSupportedException();
            var manager = api.GetType(Namespace + "WndProcHookManager", true)!;
            var service = api.GetType("Dalamud.Service`1", true)!.MakeGenericType(manager);
            var get = service.GetMethod("GetNullable", BindingFlags.Public | BindingFlags.Static)!;
            var none = Enum.Parse(get.GetParameters().Single().ParameterType, "None");
            Connect(get.Invoke(null, [none]) ?? throw new InvalidOperationException());
        }
        catch (Exception error)
        {
            log.Warning("[水晶小地图] 鼠标消息未接入，可使用加减按钮和 /dredgen area。{Error}", DiagnosticPrivacy.Error(error));
        }
    }

    private PvpCrystalWheel(Func<nint> window, Func<nint, int, int, Vector2?> project, Func<long> clock,
        Func<nint, Vector2?> readRelease)
    {
        this.window = window;
        this.project = project;
        this.clock = clock;
        this.readRelease = readRelease;
    }

    private static unsafe Vector2? ReadLeftRelease(nint hwnd)
    {
        var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (game == null || GetForegroundWindow() != hwnd) return null;
        ref var input = ref game->CursorInputs;
        if (!input.IsGameWindowFocused || input.MouseButtonHeldFlags != 0 ||
            (input.MouseButtonReleasedFlags & MouseButtonFlags.LBUTTON) == 0) return null;
        return new Vector2(input.PositionX, input.PositionY);
    }

    private void Connect(object manager)
    {
        var evt = manager.GetType().GetEvent("PreWndProc")!;
        var handlerType = evt.EventHandlerType!;
        var argsType = handlerType.GetMethod("Invoke")!.GetParameters().Single().ParameterType;
        if (argsType.FullName != Namespace + "WndProcEventArgs" || evt.RemoveMethod == null)
            throw new NotSupportedException();
        // Compile once. Other messages should not box native handles, allocate
        // reflection arguments, touch ImGui or take the lock.
        var args = Expression.Parameter(argsType);
        var handled = Expression.Property(args, "SuppressCall");
        var message = Expression.Property(args, "Message");
        var wheel = Expression.Equal(message, Expression.Constant(MouseWheel));
        Expression Native(string name, Type type) => Expression.Convert(Expression.Property(args, name), type);
        Func<nint, nuint, nint, bool> accept = TryAccept;
        var accepted = Expression.Invoke(Expression.Constant(accept), Native("Hwnd", typeof(nint)),
            Native("WParam", typeof(nuint)), Native("LParam", typeof(nint)));
        Action<nint, uint, nuint, nint, bool> observe = ObserveClick;
        var pointer = Expression.AndAlso(Expression.GreaterThanOrEqual(message, Expression.Constant(Move)),
            Expression.LessThanOrEqual(message, Expression.Constant(0x209u)));
        foreach (var cancel in new[] { KillFocus, CancelMode, CaptureChanged })
            pointer = Expression.OrElse(pointer, Expression.Equal(message, Expression.Constant(cancel)));
        var body = Expression.IfThenElse(wheel,
            Expression.IfThen(Expression.AndAlso(Expression.Not(handled), accepted),
                Expression.Assign(handled, Expression.Constant(true))),
            Expression.IfThen(pointer, Expression.Invoke(Expression.Constant(observe),
                Native("Hwnd", typeof(nint)), message, Native("WParam", typeof(nuint)),
                Native("LParam", typeof(nint)), handled)));
        var callback = Expression.Lambda(handlerType, body, args).Compile();
        Action release = () => evt.RemoveEventHandler(manager, callback);
        evt.AddEventHandler(manager, callback);
        Volatile.Write(ref detach, release);
    }

    // Only publish after checking the actual disk, modifiers, overlays and UI
    // visibility in Draw. Mouse coordinates are relative to the main viewport.
    internal void Publish(Vector2 localMouse)
    {
        if (!Active) return;
        var hwnd = window();
        lock (gate)
        {
            var now = clock();
            if (target != hwnd || now - published > MaxAge) pending = 0;
            target = Active && float.IsFinite(localMouse.LengthSquared()) ? hwnd : 0;
            mouse = localMouse;
            published = now;
            if (target == 0) pending = 0;
        }
    }

    private bool TryAccept(nint hwnd, nuint wParam, nint lParam)
    {
        var delta = unchecked((short)(wParam >> 16));
        if (delta == 0 || (wParam & 0x73) != 0) return false; // never during a mouse drag
        lock (gate)
        {
            if (target == 0 || hwnd != target || !Active || (ulong)(clock() - published) > MaxAge)
                return false;
            var point = project(hwnd, unchecked((short)lParam), unchecked((short)(lParam >> 16)));
            if (point == null || !(Vector2.DistanceSquared(mouse, point.Value) <= 9)) return false;
            pending = Math.Clamp(pending + delta, -12 * 120, 12 * 120);
            return true;
        }
    }

    // The draw thread publishes an unobscured hit and consumes one release.
    // Keep this separate from wheel registration so zoom can be switched off.
    internal (Vector2 Down, Vector2 Up)? PollClick(Vector2 localMouse, Vector2 center, float radius,
        bool square, float threshold)
    {
        var hwnd = window();
        lock (gate)
        {
            var now = clock();
            if (!Active || hwnd == 0 || !float.IsFinite(localMouse.LengthSquared() + center.LengthSquared() +
                radius + threshold) || radius <= 0 || threshold <= 0 ||
                !PvpWorldMap.InMiniView(localMouse - center, radius, square))
            {
                ResetClick();
                return null;
            }
            if (hwnd != clickTarget || center != clickCenter || radius != clickRadius || square != clickSquare ||
                (ulong)(now - clickPublished) > ClickAge) ResetClick();
            clickTarget = hwnd;
            clickPublished = now;
            clickCenter = center;
            clickMouse = localMouse;
            clickRadius = radius;
            clickSquare = square;
            dragSquared = threshold * threshold;
            if (pressed is { } start && Vector2.DistanceSquared(start, localMouse) > dragSquared) pressed = null;
            if (releasePending)
            {
                // Some clients expose only the nested WM_CAPTURECHANGED.
                // Require a real release in this sample. Never infer a click from capture loss alone.
                releasePending = false;
                if (pressed is { } down && readRelease(hwnd) is { } up &&
                    PvpWorldMap.InMiniView(up - center, radius, square) &&
                    Vector2.DistanceSquared(down, up) <= dragSquared)
                    clicked = (down, up);
                pressed = null;
            }
            var result = clicked;
            clicked = null;
            return result;
        }
    }

    private void ObserveClick(nint hwnd, uint message, nuint keys, nint position, bool handled)
    {
        if (Volatile.Read(ref clickTarget) == 0) return;
        lock (gate)
        {
            if (hwnd != clickTarget || hwnd == 0 || !Active) return;
            if (message is KillFocus or CancelMode || (ulong)(clock() - clickPublished) > ClickAge)
            {
                ResetClick();
                return;
            }
            // Dalamud can release capture synchronously *inside* WM_LBUTTONUP,
            // before our listener receives the outer message. A transfer to
            // another window, in contrast, cancels the gesture immediately.
            if (message == CaptureChanged)
            {
                releasePending = pressed.HasValue && position == 0 && !handled;
                if (!releasePending) pressed = null;
                return;
            }
            if (message != Move) releasePending = false;
            if (message == Move && !pressed.HasValue) return;
            if (handled || (keys & 0x72) != 0 || message > LeftDouble ||
                (message != Move && foreground != null && foreground() != hwnd))
            {
                pressed = null;
                return;
            }
            var point = new Vector2(unchecked((short)position), unchecked((short)(position >> 16)));
            var inside = PvpWorldMap.InMiniView(point - clickCenter, clickRadius, clickSquare);
            if (message is LeftDown or LeftDouble)
            {
                pressed = inside && Vector2.DistanceSquared(point, clickMouse) <= Math.Max(144, dragSquared)
                    ? point : null;
                return;
            }
            if (pressed is not { } down) return;
            if (!inside || Vector2.DistanceSquared(down, point) > dragSquared ||
                message == Move && (keys & 1) == 0)
                pressed = null;
            else if (message == LeftUp)
            {
                clicked = (down, point);
                pressed = null;
            }
        }
    }

    internal void ClearClick()
    {
        lock (gate) ResetClick();
    }

    private void ResetClick()
    {
        clickTarget = 0;
        releasePending = false;
        pressed = null;
        clicked = null;
    }

    internal float Consume()
    {
        lock (gate)
        {
            var delta = pending;
            pending = 0;
            return delta / 120f;
        }
    }

    internal void Clear()
    {
        lock (gate)
        {
            target = 0;
            pending = 0;
        }
    }

    public void Dispose()
    {
        var release = Interlocked.Exchange(ref detach, null);
        Clear();
        ClearClick();
        try { release?.Invoke(); }
        catch (Exception error) { log?.Warning("[水晶小地图] 注销滚轮事件失败。{Error}", DiagnosticPrivacy.Error(error)); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref Point point);

    private static Vector2? ToClient(nint hwnd, int x, int y)
    {
        if (GetForegroundWindow() != hwnd || !ShortcutKeys.WheelAllowed()) return null;
        var point = new Point { X = x, Y = y };
        return ScreenToClient(hwnd, ref point) ? new Vector2(point.X, point.Y) : null;
    }
}
