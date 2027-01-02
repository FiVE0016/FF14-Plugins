using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace LocalToolkit.WinMan;

internal sealed unsafe class ResizeTrace : IDisposable
{
    // Keep the existing lower-case jsonl keys. No anonymous plugin objects
    // should reach the default resolver, even during a short diagnostic.
    internal sealed record ViewportSample(int id, float[] pos, float[] size, float[] lastPlatformSize,
        bool requestSize, bool requestMove, int windowId, float[]? windowSize, int border, uint flags,
        int[]? clientSize, int[]? outerRect, uint dpi, int monitor);
    internal sealed record Frame(string time, string phase, int frame, float[] mouse, bool left, int activeId,
        int activeWindow, int suppressedRequests, List<ViewportSample> viewports);

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    private readonly string? directory;
    private readonly IPluginLog log;
    private readonly WindowDiagnosticIds ids;
    private StreamWriter? writer;
    private DateTime until, nextBefore, nextEnd;
    public string Status { get; private set; } = "尚未记录缩放诊断";

    public ResizeTrace(string? directory, IPluginLog log, WindowDiagnosticIds ids)
    {
        this.directory = directory;
        this.log = log;
        this.ids = ids;
    }

    public void Start()
    {
        Dispose();
        if (directory == null) return;
        try
        {
            Directory.CreateDirectory(directory);
            var name = "resize-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".jsonl";
            writer = new StreamWriter(Path.Combine(directory, name), false, new UTF8Encoding(false)) { AutoFlush = true };
            until = DateTime.UtcNow.AddSeconds(15); nextBefore = nextEnd = DateTime.MinValue;
            Status = "正在记录 15 秒：请拖动外层组合及原窗口边缘";
            log.Information("缩放诊断开始，文件 {File}", name);
        }
        catch (Exception ex) { Status = "诊断文件创建失败：" + ex.GetType().Name; log.Warning("缩放诊断未开始，错误类型 {ErrorType}", ex.GetType().Name); }
    }

    public void Capture(string phase, int suppressedRequests)
    {
        if (writer == null) return;
        try
        {
            var now = DateTime.UtcNow;
            if (now >= until || writer.BaseStream.Position > 4 * 1024 * 1024)
            {
                Dispose(); Status = "缩放诊断记录完成，可继续反馈现象"; return;
            }
            if (phase == "before") { if (now < nextBefore) return; nextBefore = now.AddMilliseconds(50); }
            else { if (now < nextEnd) return; nextEnd = now.AddMilliseconds(50); }
            var context = ImGui.GetCurrentContext();
            var io = ImGui.GetIO();
            var samples = new List<ViewportSample>();
            var viewports = context.Viewports;
            for (var i = 1; i < viewports.Size && samples.Count < 16; i++)
            {
                var viewport = viewports[i];
                if (viewport.Handle == null) continue;
                ImGuiViewportPtr basic = &viewport.Handle->ImGuiViewport;
                var window = viewport.Window;
                var hwnd = (nint)basic.PlatformHandle;
                var hasClient = hwnd != 0 && GetClientRect(hwnd, out _);
                var client = default(NativeRect); var outer = default(NativeRect);
                if (hasClient) { GetClientRect(hwnd, out client); GetWindowRect(hwnd, out outer); }
                samples.Add(new ViewportSample(ids.ImGuiId(basic.ID), [basic.Pos.X, basic.Pos.Y], [basic.Size.X, basic.Size.Y],
                    [viewport.LastPlatformSize.X, viewport.LastPlatformSize.Y], basic.PlatformRequestResize,
                    basic.PlatformRequestMove, window.Handle == null ? 0 : ids.ImGuiId(window.ID),
                    window.Handle == null ? null : [window.SizeFull.X, window.SizeFull.Y],
                    window.Handle == null ? -1 : window.ResizeBorderHeld,
                    window.Handle == null ? 0u : (uint)window.Flags,
                    hasClient ? [client.Right - client.Left, client.Bottom - client.Top] : null,
                    hasClient ? [outer.Left, outer.Top, outer.Right, outer.Bottom] : null,
                    hasClient ? GetDpiForWindow(hwnd) : 0, viewport.PlatformMonitor));
            }
            var record = new Frame(DateTimeOffset.UtcNow.ToString("O"), phase, context.FrameCount,
                [io.MousePos.X, io.MousePos.Y], ImGui.IsMouseDown(ImGuiMouseButton.Left), ids.ImGuiId(context.ActiveId),
                context.ActiveIdWindow.Handle == null ? 0 : ids.ImGuiId(context.ActiveIdWindow.ID),
                suppressedRequests, samples);
            writer.WriteLine(JsonSerializer.Serialize(record, WindowRecordJson.Default.Frame));
        }
        catch (Exception ex) { Dispose(); Status = "诊断记录停止：" + ex.GetType().Name; log.Warning("缩放诊断停止，窗口管理继续运行。错误类型 {ErrorType}", ex.GetType().Name); }
    }

    public void Dispose()
    {
        var previous = writer; writer = null;
        try { previous?.Dispose(); }
        catch (Exception ex) { log.Warning("关闭缩放诊断文件失败，错误类型 {ErrorType}", ex.GetType().Name); }
    }
}
