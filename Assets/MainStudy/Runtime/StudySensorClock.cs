using System;
using System.Globalization;

namespace InFlow.MainStudy
{
    // Only the first 30 s of a connection estimate the offset. Acquisition
    // starts with the first packet. The fixed mapping includes unknown minimum
    // transport latency. This does not set the hardware or Windows clock.
    internal sealed class StudySensorClock
    {
        private const double CalibrationMs = 30000;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly long UnixTicks = DateTimeOffset.FromUnixTimeMilliseconds(0).UtcDateTime.Ticks;

        internal readonly struct Estimate
        {
            internal readonly DateTimeOffset EndUtc;
            internal readonly string Reason, State;
            internal readonly int Epoch;
            internal readonly double SpanMs, ArrivalLagMs, HostMonoMs, OffsetMs, ClampMs;
            internal double DriftPpm => 0;  // No online rate adjustment.
            internal Estimate(DateTimeOffset utc, int epoch, string reason, string state, double span,
                double excess, double mono, double offset)
            {
                EndUtc = utc; Epoch = epoch; Reason = reason; State = state;
                SpanMs = span; ArrivalLagMs = Math.Max(0, excess); ClampMs = Math.Max(0, -excess);
                HostMonoMs = mono; OffsetMs = offset;
            }

            internal const string Header =
                "clock_epoch,clock_state,clock_reset,clock_span_s,arrival_excess_ms,host_monotonic_ms,device_to_unix_ms,receipt_clamp_ms";
            internal string Csv() => string.Join(",", Epoch.ToString(Inv), State, Reason,
                (SpanMs / 1000).ToString("F3", Inv), ArrivalLagMs.ToString("F3", Inv),
                HostMonoMs.ToString("F3", Inv), OffsetMs.ToString("F3", Inv), ClampMs.ToString("F3", Inv));
        }

        private int epoch;
        private string connection;
        private double firstMono, lastMono, lastDevice, offset;
        private DateTimeOffset lastUtc;
        private bool locked, initialized;

        // Use the monotonic pair only to detect discontinuities and delimit
        // startup. Auxiliary channels neither contribute nor restart the clock.
        internal Estimate Observe(string session, double deviceMs, DateTimeOffset rx, double monoMs,
            bool reset = false, bool anchor = true)
        {
            string reason = "";
            double observed = (rx.UtcDateTime.Ticks - UnixTicks) / 10000d - deviceMs;
            if (!initialized || session != connection)
            {
                if (!anchor) return new Estimate(rx, 0, "", "unanchored", 0, 0, monoMs, observed);
                reason = "new_connection";
            }
            else if (anchor)
            {
                if (reset || deviceMs < lastDevice - 2000) reason = "device_reset";
                else if (monoMs - lastMono > 3500) reason = "stream_gap";
                else if (monoMs >= lastMono && (rx < lastUtc ||
                    Math.Abs((rx - lastUtc).TotalMilliseconds - (monoMs - lastMono)) > 100))
                    reason = "host_clock_jump";
            }
            if (reason.Length != 0)
            {
                epoch++;
                connection = session;
                initialized = true;
                locked = false;
                firstMono = lastMono = monoMs;
                lastDevice = deviceMs;
                lastUtc = rx;
                offset = observed;
            }

            if (anchor && monoMs >= lastMono)
            {
                if (!locked)
                {
                    if (monoMs - firstMono >= CalibrationMs) locked = true;
                    else offset = Math.Min(offset, observed);
                }
                lastMono = monoMs;
                lastUtc = rx;
                lastDevice = Math.Max(deviceMs, lastDevice);
            }

            // A faster packet after locking is flagged and capped at its own
            // arrival, without changing the offset used by subsequent packets.
            double excess = observed - offset;
            var end = rx.AddTicks(-(long)Math.Round(Math.Max(excess, 0) * 10000));
            return new Estimate(end, epoch, reason, locked ? "fixed" : "warming", lastMono - firstMono,
                excess, monoMs, offset);
        }

        // Keep all mapped samples in their original order, including when a
        // newly observed faster packet moves the estimated endpoint earlier.
        // Preserve the device stamps separately for all inter-beat calculations.
        internal static DateTimeOffset MapSample(Estimate fit, DateTimeOffset? previousEnd,
            double beforeEndMs, double frameWidthMs, int index, int count, out bool compressed)
        {
            var end = fit.EndUtc;
            const double scale = 1d;
            compressed = previousEnd.HasValue &&
                (end - previousEnd.Value).TotalMilliseconds <= frameWidthMs * scale;
            if (compressed)
            {
                long span = (end - previousEnd.Value).Ticks;
                // Same host receive tick: mark compression and allow ties rather
                // than backwards or invented future timestamps.
                if (span >= 0)
                    return previousEnd.Value.AddTicks(span * (index + 1) / count);
            }
            return end.AddTicks(-(long)Math.Round(beforeEndMs * scale * 10000));
        }
    }
}
