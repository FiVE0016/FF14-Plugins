using LocalToolkit;

internal static class RecoveryTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ulong actor = 71;
        var hold = new TravelRecovery();
        long now = 2;
        for (int i = 0; i < 48; ++i)
        {
            hold.Defer(now);
            now += 12_000;
            check(!hold.Resume(now, actor, 0, 0, false, false) &&
                !hold.Resume(now, actor, 72, 340, true, false) &&
                !hold.Resume(now, actor, actor, 340, false, false), "丢失场景、换角色与战斗时等待");
            check(!hold.Resume(now, actor, actor, 340, true, false) &&
                !hold.Resume(now + 450, actor, actor, 340, true, true) &&
                !hold.Resume(now + 500, actor, actor, 340, true, false), "接管后重新计时");
            check(hold.Resume(now + 950, actor, actor, 340, true, false) &&
                !hold.Resume(now + 1000, actor, actor, 340, true, false), "每次暂停只恢复一次");
            now += 1000;
        }
        check(hold.Attempts == 48, "超过单步重试上限仍保留目的地");
        hold.Defer(now, 340);
        now += 3_600_000;
        check(!hold.Resume(now, actor, actor, 132, true, false) &&
            !hold.Resume(now + 5000, actor, actor, 132, true, false) &&
            !hold.Resume(now + 5100, actor, actor, 340, true, false) &&
            hold.Resume(now + 5600, actor, actor, 340, true, false), "等待已受理的传送，只在正确落点续行");
        foreach (uint landing in new uint[] { 0, 340 })
        {
            hold.Defer(now, landing);
            hold.Resume(now + 9500, actor, actor, 340, true, false);
            hold.Clear();
            check(!hold.Waiting && hold.Landing == 0 && hold.Attempts == 0 &&
                !hold.Resume(now + 9999999, actor, actor, 340, true, false), "stop 后到期回报不重新启动");
        }
        foreach (var (name, housing, expected) in new[]
        {
            ("SelectString", true, CrystalPage.Root), ("SelectString", false, CrystalPage.Root),
            ("HousingSelectBlock", true, CrystalPage.Ward), ("WorldTravelSelect", false, CrystalPage.WorldList)
        })
        {
            var probe = new DepartureSweep(0);
            var page = DepartureSweep.Match(name, housing, true, 1, 0);
            check(page == expected && probe.Tick(10, name, 3, true, page, true, out bool close) == DepartureStep.Reuse &&
                !close && probe.Page == expected, "沿用本次目标的大水晶菜单");
            check(DepartureSweep.Match(name, housing, false, 1, 0) == CrystalPage.None, "异城不沿用");
        }
        check(DepartureSweep.Match("SelectString", true, true, 0, 1) == CrystalPage.District &&
            DepartureSweep.Match("SelectString", true, true, 2, 0) == CrystalPage.None, "已展开的指定小区菜单和重复行");
        var opened = new CrystalOpening();
        opened.Begin(111, 5, alreadyOpen: true);
        check(!opened.ForeignEvent(true, 111) &&
            opened.Sample(100, 111, true, true, 0) == CrystalOpening.Decision.Observe &&
            opened.Sample(1800, 111, true, false, 0) == CrystalOpening.Decision.Observe &&
            opened.Attempts == 0, "预先打开时不重复点击");
        foreach (string name in new[] { "SelectYesno", "Trade", "Talk", "Request", "SelectString", "Shop" })
        {
            var probe = new DepartureSweep(0);
            var none = CrystalPage.None;
            check(probe.Tick(50, name, 5, false, none, true, out bool close) == DepartureStep.Waiting && !close &&
                probe.Tick(250, name, 5, true, none, true, out close) == DepartureStep.Waiting && close &&
                probe.Tick(1000, name, 5, true, none, true, out close) == DepartureStep.Waiting && !close,
                "延迟就绪只取消一次 " + name);
            check(probe.Tick(2000, null, 0, false, none, true, out _) == DepartureStep.Waiting &&
                probe.Tick(2400, null, 0, false, none, false, out _) == DepartureStep.Waiting &&
                probe.Tick(2650, null, 0, false, none, false, out _) == DepartureStep.Ready, "先确认交互解除再走");
        }
    }
}
