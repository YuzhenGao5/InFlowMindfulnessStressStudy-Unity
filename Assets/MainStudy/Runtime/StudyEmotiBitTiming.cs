using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using static InFlow.MainStudy.StudyPhysioRecording;

namespace InFlow.MainStudy
{
    // Keep the UDP arrival-labelled originals intact. This companion export
    // provides estimated sample times for physiological and motion records.
    internal sealed class StudyEmotiBitTiming : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly Dictionary<int, Connection> connections = new Dictionary<int, Connection>();
        private int latestGeneration = -1;
        private StudyTimingFile file;
        private DateTimeOffset start;
        private DateTimeOffset? rest, previousRest;
        private StudyPhysioTimeline timeline;
        private bool disabled;
        internal string State { get; private set; } = "warming";
        internal bool Failed => disabled || file?.Failed == true;

        private sealed class Connection
        {
            internal readonly string Id;
            internal readonly StudySensorClock Clock = new StudySensorClock();
            internal readonly Dictionary<string, Cadence> Channels = new Dictionary<string, Cadence>();
            internal Connection(int id) => Id = id.ToString(Inv);
        }

        private sealed class Cadence
        {
            private readonly double[] recent = new double[9], sorted = new double[9];
            private int n, at;
            internal double Period;
            internal uint? Last;
            internal DateTimeOffset? End;
            internal int Epoch = -1;
            internal void Reset(string tag, int epoch)
            {
                Last = null; End = null; Epoch = epoch; n = at = 0;
                // Starting guesses for this study's firmware. Regular channels
                // subsequently learn timing from their own packet end stamps.
                Period = tag == "EA" ? 1000d / 15 : 40;
            }

            internal void Learn(double candidate)
            {
                if (candidate < 1 || candidate > 500) return;
                recent[at] = candidate;
                at = (at + 1) % recent.Length;
                n = Math.Min(n + 1, recent.Length);
                if (n < 5) return;
                Array.Copy(recent, sorted, n);
                Array.Sort(sorted, 0, n);
                Period = sorted[n / 2];
            }
        }

        internal void Start(StudyPhysioRecording physio, string participant, string attempt, MainStudyVisit plan,
            StudyPhysioTimeline marks)
        {
            DateTimeOffset? transition = rest;
            Dispose();
            previousRest = transition;
            disabled = false;
            start = physio.StartedUtc;
            timeline = marks;
            file = new StudyTimingFile("emotibit-sync", physio, participant, attempt, plan,
                "connection_id,host_received_utc,device_packet_ms,packet_sequence,tag,samples_in_packet," +
                StudySensorClock.Estimate.Header + ",sample_index,value,device_sample_ms,sample_utc,sample_elapsed_s," +
                "phase,stage_task_form,cue_cycle,event_stage,event_utc,sample_method,packet_quality,compressed");
        }

        // Called in setup and breaks too. Setup consumes timing only. The
        // preceding participant's file stays open across the inter-round rest.
        internal void Observe(StudyEmotiBitPacket packet)
        {
            if (disabled || packet.Values == null || packet.Values.Length == 0) return;
            try { Process(packet); }
            catch (Exception ex)
            {
                disabled = true;
                UnityEngine.Debug.LogWarning("EmotiBit timing unavailable for this segment. " + ex.Message);
                Dispose();
            }
        }

        private void Process(StudyEmotiBitPacket p)
        {
            if (!connections.TryGetValue(p.Generation, out var session))
            {
                session = new Connection(p.Generation);
                // Older motion packets may drain after the new generation.
                if (p.Generation > latestGeneration)
                {
                    latestGeneration = p.Generation;
                    if (connections.Count > 3)
                    {
                        var old = new List<int>();
                        foreach (int id in connections.Keys) if (id < latestGeneration - 2) old.Add(id);
                        foreach (int id in old) connections.Remove(id);
                    }
                }
                connections[p.Generation] = session;
            }
            bool primary = p.Tag is "EA" or "PG" or "PI" or "PR";
            bool irregular = p.Tag is "HR" or "BI";
            var fit = session.Clock.Observe(session.Id, p.DeviceMs, p.ReceivedUtc,
                p.ReceivedTicks * (1000d / Stopwatch.Frequency), anchor: primary);
            if (p.Generation == latestGeneration && primary) State = fit.State;
            if (!session.Channels.TryGetValue(p.Tag, out var channel))
            {
                channel = new Cadence();
                session.Channels[p.Tag] = channel;
            }
            if (channel.Epoch != fit.Epoch) channel.Reset(p.Tag, fit.Epoch);

            int count = p.Values.Length;
            double delta = channel.Last.HasValue ? (double)p.DeviceMs - channel.Last.Value : 0;
            bool unordered = channel.Last.HasValue && delta <= 0;
            if (!irregular && delta > 0 && (fit.State == "warming" || fit.State == "unanchored")) channel.Learn(delta / count);
            double period = irregular ? 0 : channel.Period;
            string quality = unordered ? "duplicate_or_out_of_order" : !channel.Last.HasValue ? "first" : "ok";
            string method = irregular ? "derived_packet" : "estimated_period";
            if (!irregular && !unordered && channel.Last.HasValue)
            {
                if (Math.Abs(delta - count * period) <= Math.Max(2, period * .45))
                {
                    period = delta / count;
                    method = "adjacent_device_stamps";
                }
                else quality = delta > count * period ? "possible_gap" : "cadence_mismatch";
            }
            var previous = channel.End;
            if (!unordered)
            {
                channel.Last = p.DeviceMs;
                channel.End = fit.EndUtc;
            }
            if (file == null || file.Failed || p.ReceivedUtc < start) return;
            string common = string.Join(",", session.Id, Iso(p.ReceivedUtc), p.DeviceMs.ToString(Inv),
                p.Sequence.ToString(Inv), p.Tag, count.ToString(Inv), fit.Csv());
            for (int i = 0; i < count; i++)
            {
                double earlier = (count - 1 - i) * period;
                bool compressed = false;
                // No fictitious regularly spaced beats for derived HR and BI.
                var utc = irregular ? fit.EndUtc : StudySensorClock.MapSample(fit, unordered ? null : previous,
                    earlier, period * (count - 1), i, count, out compressed);
                bool before = utc < start;
                DateTimeOffset? restStart = before ? previousRest : rest;
                bool onBreak = restStart.HasValue && utc >= restStart.Value;
                var marker = onBreak ? new StudyPhysioTimeline.Marker(restStart.Value, "inter_round_rest") : timeline.At(utc);
                var stage = onBreak ? new StudyPhysioTimeline.StageMarker(restStart.Value, "inter_round_rest") : timeline.StageAt(utc);
                file.Write(string.Join(",", common, i.ToString(Inv), p.Values[i].ToString("R", Inv),
                    (p.DeviceMs - earlier).ToString("F3", Inv), Iso(utc), (utc - start).TotalSeconds.ToString("F6", Inv),
                    before && !onBreak ? "pre_segment" : Csv(marker.Phase), Csv(marker.TaskForm), marker.CueCycle?.ToString(Inv) ?? "",
                    Csv(stage.Name), stage.Name == null ? "" : Iso(stage.Utc), method, quality, compressed ? "1" : "0"));
            }
        }

        private static string Iso(DateTimeOffset utc) => utc.ToUniversalTime().ToString("O", Inv);

        internal static string Display(string state) => state == "fixed" ? "已校时" : "校时中";

        internal void Rest(DateTimeOffset utc) => rest = utc;

        public void Dispose()
        {
            file?.Dispose();
            file = null;
            timeline = null;
            rest = previousRest = null;
        }
    }
}
