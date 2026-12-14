// Run .\Tools\TimingTests\run-clock.ps1. All inputs and truth are synthetic.
// Injected ppm represents real drift in the fixture. The production mapping
// must NOT learn this slope or refit a frozen offset after calibration.
using System;
using System.Collections.Generic;
using System.Globalization;
using InFlow.MainStudy;

internal static class ClockChecks
{
    private const long UnixBaseMs = 1797180000000L;
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(UnixBaseMs);
    private static DateTimeOffset Time(double ms) => Start.AddTicks((long)Math.Round(ms * 10000));

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void ResetChecks()
    {
        var c = new StudySensorClock();
        void Reset(StudySensorClock.Estimate e, int epoch, string reason, double at)
        {
            Require(e.Epoch == epoch && e.Reason == reason && e.State == "warming", "Bad epoch or reason " + reason);
            Require(e.EndUtc == Time(at) && e.SpanMs == 0 && e.DriftPpm == 0, "Initial sample blocked or stale clock");
        }
        var auxiliary = c.Observe("a", 12, Time(-1), 4999, anchor:false);
        Require(auxiliary.Epoch == 0 && auxiliary.State == "unanchored" && auxiliary.EndUtc == Time(-1),
            "Auxiliary data started a clock without a primary signal");
        Reset(c.Observe("a", 45000, Time(0), 5000), 1, "new_connection", 0);
        for (int i = 1; i <= 240; i++)
        {
            var e = c.Observe("a", 45000 + i * 1000, Time(i * 1000.25), 5000 + i * 1000.25);
            Require(e.DriftPpm == 0, "Startup-only calibration must not fit a slope");
            if (i < 30) Require(e.State == "warming", "Premature offset freeze");
            if (i >= 31) Require(e.State == "fixed", "Expected a frozen startup offset");
        }
        Reset(c.Observe("b", 286000, Time(241000), 246000), 2, "new_connection", 241000);
        Reset(c.Observe("b", 4500, Time(241200), 246200), 3, "device_reset", 241200);
        Reset(c.Observe("b", 8500, Time(245200), 250200), 4, "stream_gap", 245200);
        Reset(c.Observe("b", 8600, Time(246300), 250300), 5, "host_clock_jump", 246300);
        Reset(c.Observe("b", 8700, Time(244400), 250400), 6, "host_clock_jump", 244400);
        Reset(c.Observe("b", 8750, Time(244450), 250450, reset:true), 7, "device_reset", 244450);
        var stale = c.Observe("b", 50, Time(244451), 250451, anchor:false);
        Require(stale.Epoch == 7 && stale.Reason == "" && stale.SpanMs == 0, "A delayed channel changed the clock");
        var normal = c.Observe("b", 8850, Time(244550), 250550);
        Require(normal.Epoch == 7 && normal.EndUtc == Time(244550), "Stale channel changed the next anchor");
        Require(normal.Csv().Split(',').Length == StudySensorClock.Estimate.Header.Split(',').Length, "Clock CSV columns");
        var rollover = new StudySensorClock();
        rollover.Observe("rollover", uint.MaxValue - 10, Time(0), 0);
        Reset(rollover.Observe("rollover", 20, Time(31), 31), 2, "device_reset", 31);
        Console.WriteLine("PASS immediate startup, no slope, reconnect, gap, reset, wall jumps, non-anchor, CSV");
    }

    private static void FrozenChecks()
    {
        var c = new StudySensorClock();
        // Same device time base but two different transport paths. The second
        // connection must calibrate again without borrowing the first minimum.
        for (int session = 1; session <= 2; session++)
        {
            int baseline = session == 1 ? 120 : 370;
            for (int f = 0; f < 120; f++)
            {
                double device = session * 120000 + f * 1000;
                bool fast = f == 35 || f == 90;
                double lag = fast ? 7 : baseline + (f == 5 ? 0 : 80);
                var rx = Time(device + lag);
                var e = c.Observe(session.ToString(), device, rx, 7500 + device + lag);
                Require(e.Epoch == session && e.DriftPpm == 0, "Wrong epoch or slope");
                if (f == 0)
                    Require(e.EndUtc == rx && e.Reason == "new_connection" && e.State == "warming",
                        "New session failed to begin immediately");
                if (f < 30)
                {
                    Require(e.State == "warming", "Offset locked before thirty seconds");
                    continue;
                }
                Require(e.State == "fixed", "Unexpected re-calibration");
                Require(e.EndUtc == (fast ? rx : Time(device + baseline)), "Fast packet changed the startup offset");
                Require(e.OffsetMs == UnixBaseMs + baseline, "Saved offset changed after startup");
                Require(e.ClampMs == (fast ? baseline - lag : 0), "Unexpected per-packet receipt cap");
                Require(e.ArrivalLagMs == (fast ? 0 : lag - baseline), "Unexpected excess arrival delay");
                if (f == 60)
                {
                    var aux = c.Observe(session.ToString(), device + 6000, rx.AddSeconds(6), 13500 + device + lag, anchor:false);
                    Require(aux.State == "fixed" && aux.Epoch == session && aux.Reason == "" && e.OffsetMs == aux.OffsetMs,
                        "Auxiliary packet changed clock state");
                }
            }
        }
        Console.WriteLine("PASS late fast packets capped individually, offset unchanged, second session re-calibrated");
    }

    private static void BurstChecks()
    {
        const int samples = 3;
        foreach (int freeTicks in new[]{0, 2, 3, 240000})
        {
            var clock = new StudySensorClock();
            var first = clock.Observe("burst", 1000, Start, 5000);
            var rx = Start.AddTicks(freeTicks);
            var second = clock.Observe("burst", 1120, rx, 5000 + freeTicks / 10000d);
            if (first.Epoch != second.Epoch)
            {
                Require(second.Reason != "", "Unlabelled discontinuity");
                continue;
            }
            var prev = first.EndUtc;
            for (int i = 0; i < samples; i++)
            {
                var s = StudySensorClock.MapSample(second, first.EndUtc, (samples - 1 - i) * 40, 80, i, samples, out bool compressed);
                Require(compressed && s <= rx, "Lost receipt bound on compressed packet");
                // When host ticks run out, permit tied but never reversed times.
                Require(freeTicks >= samples ? s > prev : s >= prev, "Mapped packet went backwards or collapsed unnecessarily");
                prev = s;
            }
            Require(prev == second.EndUtc, "Compressed packet lost its endpoint");
        }
        Console.WriteLine("PASS compressed bursts, including tied host arrival times");
    }

    // Include both recurring low-delay and uniform-jitter traces. Report
    // expected residual drift without claiming measured hardware precision.
    private static void Run(bool ble, int ppm, bool fastPath)
    {
        int count = ble ? 42 : 3;
        double period = ble ? 1000d / 55 : 40;
        double width = (count - 1) * period;
        double baseLatency = ble ? 29 : 5;
        double jitter = ble ? 500 : 94;
        var c = new StudySensorClock();
        var rng = new Random(666);
        DateTimeOffset? previous = null;
        var errors = new List<double>();
        int compressedFrames = 0;
        double? fixedOffset = null;
        double? recordedOffset = null;
        int cappedFrames = 0;
        StudySensorClock.Estimate last = default;
        for (int f = 0; f * period * count < 900000; f++)
        {
            double elapsed = f * period * count;
            double device = (ble ? 842456789123.456 : 23000) + elapsed;
            double truth = elapsed * (1 + ppm / 1e6);
            double delay = jitter * rng.NextDouble();
            if (f == 0 || (elapsed >= 35000 && !fixedOffset.HasValue)) delay = jitter;
            else if (fastPath && f % 7 == 0) delay = 0;
            double received = truth + baseLatency + delay;
            var fit = c.Observe("run", device, Time(received), 43500000 + received);
            Require(fit.Epoch == 1 && fit.EndUtc <= Time(received) && fit.ArrivalLagMs >= 0, $"Causality at frame {f}");
            Require(fit.DriftPpm == 0, "Slope fitted during fixed-offset run");
            if (elapsed >= 35000)
            {
                Require(fit.State == "fixed", "Expected startup calibration to remain fixed");
                fixedOffset ??= (fit.EndUtc - Start).TotalMilliseconds - elapsed;
                recordedOffset ??= fit.OffsetMs;
                Require(fit.OffsetMs == recordedOffset, "Reported offset drifted after the calibration period");
                double fixedEnd = elapsed + fixedOffset.Value;
                if (fixedEnd > received) cappedFrames++;
                var expected = Time(Math.Min(fixedEnd, received));
                Require(Math.Abs((fit.EndUtc - expected).Ticks) <= 5, $"Frozen mapping changed at frame {f}");
                Require(Math.Abs(fit.ClampMs - Math.Max(0, fixedEnd - received)) < .001, "Receipt cap was not logged");
            }
            if (elapsed > 360000)
                errors.Add(Math.Abs((fit.EndUtc - Time(truth + baseLatency)).TotalMilliseconds));
            var previousEnd = previous;
            for (int i = 0; i < count; i++)
            {
                var sample = StudySensorClock.MapSample(fit, previousEnd, (count - 1 - i) * period, width, i, count, out bool compressed);
                if (i == 0 && compressed) compressedFrames++;
                Require(!previous.HasValue || sample > previous.Value, $"Non-increasing timestamp at {f}/{i}");
                Require(sample <= fit.EndUtc && sample <= Time(received), "Future sample");
                previous = sample;
            }
            Require(previous == fit.EndUtc, "Packet endpoint changed");
            last = fit;
        }
        errors.Sort();
        double p95 = errors[(int)(errors.Count * .95)];
        Console.WriteLine($"{(ble ? "BLE" : "UDP")} fast={fastPath} injected={ppm} ppm, fit={last.DriftPpm:F2} ppm, " +
            $"abs endpoint error excluding fixed delay median={errors[errors.Count / 2]:F3} ms p95={p95:F3} ms, " +
            $"compressed={compressedFrames}, capped={cappedFrames}");
        if (ppm < 0) Require(cappedFrames > 0, "Trace did not exercise a receipt bound");
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        ResetChecks();
        FrozenChecks();
        BurstChecks();
        foreach (bool fast in new[]{true, false})
            foreach (bool ble in new[]{true, false})
                foreach (int drift in new[]{-220, 250}) Run(ble, drift, fast);
        Console.WriteLine("PASS synthetic 15-minute traces, positive and negative drift, packet jitter, order and no future samples.");
    }
}
