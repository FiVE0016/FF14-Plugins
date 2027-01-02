using System.Globalization;
using System.Text;
using Dalamud.Plugin.Services;

namespace LocalToolkit.MovementCast;

// Each decision gets its own row. Batch rows before handing them to the same
// bounded, asynchronous rotating writer as the monitor. No player identifiers.
internal sealed class CastJournal
{
    internal const string Header = "time,territory,job,action,sequence,source,event,reason,timer,clientMs,nativeMs,remainingMs,leewayMs,lock,moving";
    private readonly MonitorLogWriter writer;
    private readonly StringBuilder rows = new(2048);
    private int lines;
    private long firstAt;
    private readonly IPluginLog log;
    private long warnAfter;

    internal CastJournal(string directory, IPluginLog log)
    {
        this.log = log;
        writer = new(Path.Combine(directory, "cast-escape.csv"), Header,
            e => log.Warning("[机制避险优先于吟唱] 日志写入失败 {Error}", DiagnosticPrivacy.Error(e)), 32 * 1024 * 1024);
    }

    internal void Write(long now, uint territory, uint job, uint action, ushort sequence, string source,
        string decision, string reason, string timer, int client, int native, int remaining, int slack,
        int movementLock, bool moving)
    {
        if (lines == 0) firstAt = now;
        else rows.Append('\n');
        rows.Append(CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff},{territory},{job},{action},{sequence},{source},{decision},{reason},{timer},{client},{native},{remaining},{slack},{movementLock},{(moving ? 1 : 0)}");
        if (++lines >= 16 || now - firstAt >= 250) Flush();
    }

    internal void Flush()
    {
        if (lines == 0) return;
        var block = rows.ToString();
        rows.Clear();
        lines = 0;
        if (!writer.TryWrite(block) && Environment.TickCount64 >= warnAfter)
        {
            warnAfter = Environment.TickCount64 + 10000;
            log.Warning("[机制避险优先于吟唱] 判定记录队列已满，部分采样未写入。");
        }
    }

    internal void Close()
    {
        Flush();
        _ = writer.Complete();
    }
}
