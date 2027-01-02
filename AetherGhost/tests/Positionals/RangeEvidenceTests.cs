using LocalToolkit;

internal static class RangeEvidenceTests
{
    internal static void Run(Action<bool, string> check)
    {
        var evidence = new CombatRangeEvidence();
        const uint player = 0x10000002, zone = 1368, job = 19;
        const ulong a = 0x40000001, b = 0x40000002;
        CombatRangeEvidence.Sample At(long now) => evidence.Read(player, zone, job, now);
        evidence.SetScope(player, zone, job);
        var receiver = evidence.Watch(player)!;
        check(receiver != null && evidence.Watch(1) == null && At(3) == default, "range requires an attack by this player");
        foreach (ulong bad in new ulong[] { 0, player, 0xE0000000, uint.MaxValue, 0x100000001, ulong.MaxValue })
        {
            receiver!.Accepted(10, 9, bad);
            receiver.Effect(10, 9, 1, 2, bad, [(bad, 800)]);
        }
        check(At(10) == default, "range rejects self, default, empty and invalid target IDs");
        receiver!.Effect(11, 9, 0, 3, a, [(a, 200)]);
        receiver.Effect(12, 7, 1, 4, a, [(a, 100)]);
        receiver.Effect(13, 9, 1, 5, a, [(a, 0), (b, 400)]);
        receiver.Effect(14, 7381, 1, 6, player, [(a, 300)]);
        check(At(14) == default, "range ignores periodic ticks, passive swings, immune primary and self-centred splash");
        receiver.Accepted(30, 9, a);
        check(At(30) == new CombatRangeEvidence.Sample(a, 9, 30, false) && At(1229).Target == a &&
            At(29) == default && At(1231) == default, "accepted single target GCD is a short provisional signal only");
        receiver.Effect(1300, 24, 5, 7, b, [(a, 200), (b, 450)]);
        receiver.Effect(1400, 24, 5, 7, b, [(b, 450)]);
        check(At(1450) == new CombatRangeEvidence.Sample(b, 24, 1300, true) &&
            At(4800).Target == b && At(4801) == default, "positive primary hit is fresh for 3500 ms without duplicate extension");
        check(evidence.Read(player, zone + 1, job, 1450) == default &&
            evidence.Read(player + 1, zone, job, 1450) == default &&
            evidence.Read(player, zone, job + 1, 1450) == default, "range evidence must match the exact player, job and zone");
        evidence.SetScope(player, zone, job);
        check(evidence.Watch(player) == receiver, "range reuses the same battle observer");
        evidence.Reset();
        evidence.SetScope(player, zone, job);
        receiver.Effect(5000, 9, 8, 8, a, [(a, 200)]);
        check(At(5001) == default, "a late callback cannot revive evidence after manual clear or combat exit");
        foreach (var action in new uint[] { 164, 17864, 17865, 16540, 3599, 3608, 16554, 24293, 24308, 24314 })
            check(!CombatRangeEvidence.DirectGcd(action, 2, 1, 5), $"range ignores DoT-only application {action}");
        check(!CombatRangeEvidence.DirectGcd(7381, 3, 2, 1) && !CombatRangeEvidence.DirectGcd(7533, 4, 1, 0) &&
            CombatRangeEvidence.DirectGcd(9, 3, 1, uint.MaxValue) && CombatRangeEvidence.DirectGcd(24283, 2, 1, 5),
            "range accepts direct GCDs, not area attacks or Provoke");
    }
}
