using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace InFlow.MainStudy
{
    // Only the child process owns the radio. It sends samples through a private
    // stdout pipe, never a UDP listener, and receives no participant information.
    internal sealed class StudyPolarReader : IDisposable
    {
        internal readonly struct Entry
        {
            internal readonly string Kind, Session, Payload;
            internal readonly DateTimeOffset ReceivedUtc, SampleUtc;
            internal readonly int Missing;
            internal readonly StudySensorClock.Estimate Timing;
            internal readonly string Frame;
            internal readonly bool Compressed;

            private Entry(string kind, string session, DateTimeOffset rx, DateTimeOffset utc, string payload, int missing,
                StudySensorClock.Estimate timing = default, string frame = "", bool compressed = false)
            {
                Kind = kind; Session = session; ReceivedUtc = rx; SampleUtc = utc; Payload = payload; Missing = missing;
                Timing = timing; Frame = frame; Compressed = compressed;
            }

            internal static Entry State(string value, string session = "")
            {
                var now = DateTimeOffset.UtcNow;
                return new Entry("status", session, now, now, value, 0);
            }

            private static DateTimeOffset Utc(string us) =>
                DateTimeOffset.FromUnixTimeMilliseconds(0).AddTicks(checked(long.Parse(us, CultureInfo.InvariantCulture) * 10));

            internal static Entry Parse(string line, FrameMapper mapper = null)
            {
                var f = line.Split(',');
                if (f.Length == 3 && f[0] == "S") return State(f[1], f[2]);
                if (f.Length == 4 && f[0] == "H")
                {
                    DateTimeOffset rx = Utc(f[1]);
                    return new Entry("HR", f[2], rx, rx, new string(',', 11) + f[3], 0);
                }
                if ((f.Length != 15 && f.Length != 16) || f[0] != "P") throw new FormatException("Unexpected Polar message");
                // frame, last device ns, count, index, device ns, missing, Hz, PPG0/1/2, ambient, bpm
                string data = string.Join(",", f, 3, 5) + "," + string.Join(",", f, 9, 6) + ",";
                int missing = int.Parse(f[9], CultureInfo.InvariantCulture);
                DateTimeOffset received = Utc(f[1]);
                if (mapper == null) return new Entry("PPG", f[2], received, Utc(f[8]), data, missing);
                DateTimeOffset sample = mapper.Map(f, received, missing, out bool compressed);
                return new Entry("PPG", f[2], received, sample, data, missing, mapper.Fit, f[3], compressed);
            }
        }

        // Called on the pipe reader thread even before participant enrollment.
        // Fit once per physical frame. Never count every row as a clock anchor.
        internal sealed class FrameMapper
        {
            private readonly StudySensorClock source = new StudySensorClock();
            private DateTimeOffset? previous;
            private long lastNs;
            private double widthMs;
            private string session, frame;
            internal StudySensorClock.Estimate Fit { get; private set; }
            internal DateTimeOffset Map(string[] f, DateTimeOffset rx, int missing, out bool compressed)
            {
                int index = int.Parse(f[6], CultureInfo.InvariantCulture);
                int count = int.Parse(f[5], CultureInfo.InvariantCulture);
                long stamp = long.Parse(f[7], CultureInfo.InvariantCulture);
                if (count < 1 || count > 1024 || index < 0 || index >= count) throw new FormatException();
                if (session != f[2] || frame != f[3])
                {
                    long end = long.Parse(f[4], CultureInfo.InvariantCulture);
                    double mono = f.Length == 16 ? long.Parse(f[15], CultureInfo.InvariantCulture) / 1e6 :
                        long.Parse(f[1], CultureInfo.InvariantCulture) / 1000d;
                    var fit = source.Observe(f[2], end / 1e6, rx, mono, missing < 0);
                    previous = Fit.Epoch == fit.Epoch ? Fit.EndUtc : (DateTimeOffset?)null;
                    Fit = fit;
                    session = f[2]; frame = f[3]; lastNs = end;
                    widthMs = (lastNs - stamp) / 1e6;
                }
                if (lastNs < stamp) throw new FormatException();
                return StudySensorClock.MapSample(Fit, previous, (lastNs - stamp) / 1e6, widthMs, index, count, out compressed);
            }
        }

        private readonly string exePath, deviceId;
        private readonly Thread worker;
        private readonly Queue<Entry> queue = new Queue<Entry>();
        private readonly object processLock = new object();
        private readonly ManualResetEventSlim stop = new ManualResetEventSlim();
        private Process child;
        private volatile string state = "scanning";
        private volatile string clockState = "warming";
        internal string ClockState => clockState;
        private long lastPpgMs, dropped;
        internal long Dropped => Interlocked.Read(ref dropped);
        internal bool HasFreshSamples => state == "receiving" &&
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Interlocked.Read(ref lastPpgMs) < 3500;
        internal string Status => HasFreshSamples ? "Polar 已收 PPG · 55 Hz" : state switch
        {
            "unconfigured" => "Polar 未配置（可选）",
            "missing" => "Polar 采集程序缺失",
            "connecting" => "Polar 连接中（可选）",
            "scanning" => "Polar 搜索中（可选）",
            _ => "Polar 等待重连（可选）"
        };

        internal string DeviceIdSource { get; private set; } = "explicit";

        internal static StudyPolarReader Open(string streamingAssets)
        {
            string dir = Path.Combine(streamingAssets, "PolarBridge");
            string portable = Path.Combine(dir, "PolarVeritySense.txt");
            string id, source;
            // An explicitly bundled study sensor wins over stale per-user
            // defaults on a shared lab computer. Never guess a different arm band.
            if (File.Exists(portable))
            {
                id = File.ReadAllText(portable);
                source = "project";
            }
            else
            {
                id = Environment.GetEnvironmentVariable("INFLOW_POLAR_ID");
                source = "environment";
                if (string.IsNullOrWhiteSpace(id))
                {
                    string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "InFlowResearch", "PolarVeritySense.txt");
                    id = File.Exists(config) ? File.ReadAllText(config) : null;
                    source = id == null ? "none" : "local";
                }
            }
            return new StudyPolarReader(Path.Combine(dir, "InFlowPolar.exe"), id) { DeviceIdSource = source };
        }

        internal StudyPolarReader(string exePath, string deviceId)
        {
            this.exePath = exePath;
            this.deviceId = deviceId?.Trim();
            if (!Regex.IsMatch(this.deviceId ?? "", @"\A[0-9a-fA-F]{8}\z")) { state = "unconfigured"; return; }
            if (!File.Exists(exePath)) { state = "missing"; return; }
            worker = new Thread(Run) { IsBackground = true, Name = "InFlow Polar BLE" };
            worker.Start();
        }

        private void Enqueue(Entry item)
        {
            if (item.Kind == "PPG")
            {
                Interlocked.Exchange(ref lastPpgMs, item.ReceivedUtc.ToUnixTimeMilliseconds());
                clockState = item.Timing.State ?? "warming";
                state = "receiving";
            }
            else if (item.Kind == "status" && item.Payload != "bad_frame" && item.Payload != "hr_unavailable")
                state = item.Payload;
            lock (queue)
            {
                if (queue.Count >= 16384)
                {
                    queue.Dequeue();
                    Interlocked.Increment(ref dropped);
                }
                queue.Enqueue(item);
            }
        }

        internal bool TryRead(out Entry item)
        {
            lock (queue)
            {
                if (queue.Count > 0) { item = queue.Dequeue(); return true; }
            }
            item = default;
            return false;
        }

        private void Run()
        {
            var mapper = new FrameMapper();
            while (!stop.IsSet)
            {
                try
                {
                    var options = new ProcessStartInfo(exePath, deviceId)
                    {
                        WorkingDirectory = Path.GetDirectoryName(exePath),
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                        RedirectStandardInput = true, RedirectStandardError = true
                    };
                    using var process = new Process { StartInfo = options };
                    lock (processLock)
                    {
                        if (stop.IsSet) return;
                        process.Start();
                        child = process;
                    }
                    try
                    {
                        process.BeginErrorReadLine();
                        while (process.StandardOutput.ReadLine() is string line)
                        {
                            try { Enqueue(Entry.Parse(line, mapper)); }
                            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
                            { Enqueue(Entry.State("invalid_message")); }
                        }
                    }
                    finally
                    {
                        lock (processLock) child = null;
                        RequestStop(process);
                        if (!process.WaitForExit(1800)) process.Kill();
                    }
                }
                catch (Exception e) { Enqueue(Entry.State("bridge_error_" + e.GetType().Name)); }
                if (stop.IsSet) return;
                Enqueue(Entry.State("bridge_restarting"));
                stop.Wait(2500);
            }
        }

        private static void RequestStop(Process process)
        {
            try { process.StandardInput.WriteLine("STOP"); process.StandardInput.Flush(); }
            catch (Exception) { /* Receiver may already have closed the pipe. */ }
        }

        public void Dispose()
        {
            if (stop.IsSet) return;
            stop.Set();
            lock (processLock) { if (child != null) RequestStop(child); }
            if (worker != null && !worker.Join(2600))
            {
                lock (processLock) { try { child?.Kill(); } catch (Exception) { } }
                worker.Join(450);
            }
        }
    }
}
