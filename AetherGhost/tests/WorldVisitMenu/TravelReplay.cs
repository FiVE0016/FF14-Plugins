using LocalToolkit;
using static LocalToolkit.CrystalOpening.Decision;

// Sanitized timings from client logs. No character, server, housing address
// or client objects are needed to replay the decision that led to a stop.
internal static class TravelReplay
{
    // Optional local log arguments are read in place, including a live log.
    // Never print raw log text, actor details, destinations or user input.
    internal static void Logs(IEnumerable<string> paths, Action<bool, string> check)
    {
        int candidates = 0, hits = 0, retained = 0, cancelled = 0;
        foreach (var path in paths)
        {
            using var stream = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            DateTime start = default, seen = default;
            while (stream.ReadLine() is { } line)
            {
                if (line.Length < 24 || !line.Contains("[LocalToolkit]") ||
                    !DateTime.TryParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time)) continue;
                if (line.Contains("[快速跨服]") && line.Contains("已请求传送至") && !line.Contains("让出原因"))
                {
                    start = time;
                    seen = default;
                    candidates++;
                    continue;
                }
                if (start == default || time < start || time - start > TimeSpan.FromSeconds(6)) continue;
                if (line.Contains("[手动技能] 原生输入候选 5，")) seen = time;
                if (seen == default || time < seen || !line.Contains("[快速跨服]")) continue;
                var priorStop = line.Contains("让出原因 未能核实传送候选");
                if (!priorStop && !line.Contains("保留路线，等待实际落点")) continue;
                var lag = (long)(time - start).TotalMilliseconds;
                var sample = new VisitInputStamp().Next(5, VisitInputSource.NativeSpell);
                var receipt = new NativeTeleportReceipt(1000, 135, default);
                check(receipt.Review(sample, 1000 + lag, 135, true) != TransferInput.Interrupt &&
                    receipt.Review(sample.Next(5, VisitInputSource.Manual), 1000 + lag, 135, true) == TransferInput.Interrupt,
                    $"现场延迟 {lag} ms 且等待同区传送时保留，手动输入仍然中止");
                hits++;
                if (priorStop) cancelled++; else retained++;
                start = default;
            }
        }
        Console.WriteLine($"本机传送请求 {candidates}，可回放时序 {hits}（原记录停止 {cancelled}，保留 {retained}），其余缺少完整证据。");
    }

    internal static void Run(Action<bool, string> check)
    {
        const uint zone = 135;
        const long start = 1000;
        VisitInputStamp old = default;
        var delayed = old.Next(5, VisitInputSource.NativeSpell);
        var receipt = new NativeTeleportReceipt(start, zone, old);
        foreach (var (notice, decision) in new[] { (52, 138), (42, 85), (53, 77), (71, 92), (73, 88) })
        {
            var tick = start + decision;
            check(receipt.Review(delayed, start + notice, zone, true) == TransferInput.Own &&
                receipt.Accepts(delayed, tick, zone, true), $"传送回报 {notice}ms，判定 {decision}ms");
            check(receipt.Accepts(delayed.Next(5, VisitInputSource.BmrSpell), tick, zone, true) &&
                receipt.Review(delayed.Next(5, VisitInputSource.NativeSpell), tick, zone, true) == TransferInput.Observe,
                "两处观察同一次传送与重复信号分开处理");
            check(receipt.Review(delayed.Next(5, VisitInputSource.Manual), tick, zone, true) == TransferInput.Interrupt &&
                receipt.Review(delayed.Next(4, VisitInputSource.NativeSpell), tick, zone, true) == TransferInput.Interrupt &&
                receipt.Review(delayed, tick, zone, false) == TransferInput.Interrupt &&
                receipt.Review(delayed, tick, 129, true) == TransferInput.Interrupt, "手动接管、其他技能与无归属输入");
        }
        check(receipt.Review(delayed, start + 1501, zone, true) == TransferInput.Observe &&
              receipt.Review(delayed, start + 6001, zone, true) == TransferInput.Interrupt, "迟到信号只观察，超时退出");

        const ulong instance = 715;
        var gate = new CrystalOpening();
        gate.Begin(instance, 0);
        check(gate.ForeignEvent(true, instance) && !gate.ForeignEvent(false, instance),
            "打开水晶前的其他事件禁止接管");
        check(gate.Sample(120, instance, false, false, 0) == Waiting &&
              gate.Sample(360, instance, true, false, 0) == Waiting &&
              gate.Sample(760, instance, false, false, 0) == Waiting &&
              gate.Sample(840, instance, true, false, 0) == Waiting &&
              gate.Sample(1300, instance, true, false, 0) == Open, "短暂动作锁打断静止计时");
        check(!gate.ForeignEvent(true, instance) && gate.ForeignEvent(true, instance + 1),
            "水晶交互后事件占用只允许观察原对象");
        foreach (var interval in new[] { 159, 162 })
        {
            var crystal = new CrystalOpening();
            crystal.Begin(instance, 0);
            crystal.Sample(0, instance, true, false, 0);
            crystal.Sample(450, instance, true, false, 0);
            check(!crystal.ForeignEvent(true, instance) &&
                crystal.Sample(450 + interval, instance, false, true, 0) == Observe &&
                crystal.Sample(5000, instance, false, false, 0) == Observe && crystal.Attempts == 1,
                $"打开菜单后 {interval} ms 进入事件状态继续核对原窗口，不再提交");
        }
        // 12:11:18.071 interaction, 18.076 local status 579. The error
        // alone never licenses another interaction, even on a late frame.
        check(gate.Sample(1450, instance, true, false, 1305) == Waiting && gate.StateError &&
              gate.Sample(3700, instance, false, false, 1305) == Waiting &&
              gate.Sample(4000, instance, true, false, 1305) == Waiting &&
              gate.Sample(4450, instance, true, false, 1305) == Open, "579 后等待未出现窗口且动作已恢复");
        check(gate.Sample(4500, instance, false, true, 1305) == Observe &&
              gate.Sample(12000, instance, true, false, 1305) == Observe && gate.Attempts == 2,
              "菜单出现后不再交互，即使窗口随后消失");
        gate.Begin(instance, 100);
        check(gate.Sample(200, instance, true, true, 0) == Stop && gate.Attempts == 0,
            "已有窗口不接管");
        check(gate.Sample(400, instance + 1, true, false, 0) == Stop, "换对象拒绝重试");
        gate.Begin(instance, 100);
        var submitted = 0;
        for (var t = 100; t <= 15100; t += 150)
        {
            var result = gate.Sample(t, instance, true, false, 0);
            if (result == Open) submitted++;
            if (t == 15100) check(result == Stop, "菜单开不出按时结束");
        }
        check(submitted == 3, "任何一次打开菜单最多两次重试");
        foreach (var lag in new[] { 100, 900, 2399, 2400, 5000 })
        {
            gate.Begin(instance, 0);
            gate.Sample(0, instance, true, false, 0);
            gate.Sample(450, instance, true, false, 0);
            check(gate.Sample(450 + lag, instance, true, true, 0) == Observe && gate.Attempts == 1,
                "迟到菜单优先于重试 " + lag);
        }
    }
}
