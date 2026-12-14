using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using static InFlow.MainStudy.StudyPhysioRecording;

namespace InFlow.MainStudy
{
    // One interval [Start, End) per EmotiBit segment. A PMD notification can
    // span a cue, a phase change, or the boundary between two files.
    internal sealed class StudyPolarRecording : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string Identity = "participant_code,visit,attempt_id,stress_condition,direction,task_form,segment,";
        private readonly string prefix;
        private readonly StreamWriter data, status;
        private readonly StudyTimingFile clockFile;
        private string lastFrame, frameSession;
        internal bool TimingFailed => clockFile?.Failed == true;
        private readonly StudyPhysioTimeline timeline;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly DateTimeOffset start;
        private DateTimeOffset? rest, end;
        private readonly long firstDropped;
        private long ppg, hr, missing, drops;
        private DateTimeOffset? lastPpg;
        private string previousSession;
        private bool stale;
        private bool disposed;
        internal bool Resting => rest.HasValue && !end.HasValue;
        internal bool Accepts(DateTimeOffset stamp) => stamp >= start && (!end.HasValue || stamp < end.Value);
        internal bool Finished(DateTimeOffset now) => end.HasValue && (now - end.Value).TotalSeconds >= 3;

        private static StreamWriter Open(string path) => new StreamWriter(
            new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(true), 32768);
        private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", Inv);
        private string Elapsed(DateTimeOffset value) => (value - start).TotalSeconds.ToString("F6", Inv);

        internal StudyPolarRecording(StudyPhysioRecording physio, string participant, string attempt,
            MainStudyVisit plan, StudyPhysioTimeline timeline, StudyPolarReader reader)
        {
            this.timeline = timeline;
            start = physio.StartedUtc;
            firstDropped = reader.Dropped;
            prefix = string.Join(",", Csv(participant), plan.Number.ToString(Inv), Csv(attempt),
                plan.Group.ToString(), plan.Direction.ToString(), Csv(plan.TaskForm), physio.Segment.ToString(Inv)) + ",";
            string folder = Path.GetDirectoryName(physio.Path);
            string suffix = Path.GetFileName(physio.Path)["physio-".Length..];
            try
            {
                data = Open(Path.Combine(folder, "polar-" + suffix));
                status = Open(Path.Combine(folder, "polar-status-" + suffix));
                data.WriteLine(Identity + "host_received_utc,host_elapsed_s,phase,stage_task_form,cue_cycle," +
                    "event_stage,event_utc,sample_utc,sample_elapsed_s,clock_source,ble_session,tag," +
                    "frame_index,device_frame_ns,samples_in_packet,sample_index,device_sample_ns,missing_before," +
                    "sampling_hz,ppg0,ppg1,ppg2,ambient,hr_bpm");
                status.WriteLine(Identity + "status_utc,event,ble_session,ppg_samples,hr_readings,estimated_missing_samples,queue_drops");
                Note(start, reader.HasFreshSamples ? "start_receiving" : "start_waiting");
                clockFile = new StudyTimingFile("clock-polar", physio, participant, attempt, plan,
                    "connection_id,frame_index,host_received_utc,estimated_frame_end_utc,compressed," +
                    StudySensorClock.Estimate.Header);
            }
            catch
            {
                try { data?.Dispose(); } finally { status?.Dispose(); }
                throw;
            }
        }

        private void Note(DateTimeOffset utc, string name, string session = "")
        {
            status.WriteLine(prefix + string.Join(",", Iso(utc), Csv(name), Csv(session), ppg.ToString(Inv),
                hr.ToString(Inv), missing.ToString(Inv), drops.ToString(Inv)));
            Flush();
        }

        internal void Rest(DateTimeOffset utc)
        {
            rest = utc;
            Note(utc, "inter_round_rest");
        }

        internal void End(DateTimeOffset utc) => end ??= utc;

        internal void Write(StudyPolarReader.Entry item)
        {
            DateTimeOffset utc = item.SampleUtc;
            if (!Accepts(utc)) return;
            if (item.Kind == "status") { Note(utc, item.Payload, item.Session); return; }
            bool onBreak = rest.HasValue && utc >= rest.Value;
            var marker = onBreak ? new StudyPhysioTimeline.Marker(rest.Value, "inter_round_rest") : timeline.At(utc);
            var stage = onBreak ? new StudyPhysioTimeline.StageMarker(rest.Value, "inter_round_rest") : timeline.StageAt(utc);
            bool optical = item.Kind == "PPG";
            data.WriteLine(prefix + string.Join(",", Iso(item.ReceivedUtc), Elapsed(item.ReceivedUtc), Csv(marker.Phase),
                Csv(marker.TaskForm), marker.CueCycle?.ToString(Inv) ?? "", Csv(stage.Name),
                stage.Name == null ? "" : Iso(stage.Utc), Iso(utc), Elapsed(utc),
                optical ? "estimated_from_device" : "host_receive", Csv(item.Session), item.Kind) + "," + item.Payload);
            if (!optical) { hr++; return; }
            if (item.Timing.Epoch > 0 && (item.Frame != lastFrame || item.Session != frameSession))
            {
                lastFrame = item.Frame;
                frameSession = item.Session;
                clockFile.Write(string.Join(",", item.Session, item.Frame, Iso(item.ReceivedUtc),
                    Iso(item.Timing.EndUtc), item.Compressed ? "1" : "0", item.Timing.Csv()));
            }
            ppg++;
            if (!lastPpg.HasValue) Note(utc, "ppg_first", item.Session);
            else if (previousSession != item.Session || stale || (utc - lastPpg.Value).TotalSeconds > 1.5)
                Note(utc, "ppg_resumed", item.Session);
            previousSession = item.Session;
            lastPpg = utc;
            stale = false;
            if (item.Missing == 0) return;
            if (item.Missing > 0) missing += item.Missing;
            Note(utc, item.Missing > 0 ? "sample_gap" : "device_clock_reset", item.Session);
        }

        internal void Tick(DateTimeOffset now, long dropped)
        {
            if (!end.HasValue && !stale && (now - (lastPpg ?? start)).TotalSeconds > 3.5)
            {
                stale = true;
                Note(now, lastPpg.HasValue ? "ppg_timeout" : "no_ppg_yet", previousSession);
            }
            if (dropped - firstDropped != drops)
            {
                drops = dropped - firstDropped;
                Note(now, "queue_overflow");
            }
            if (clock.ElapsedMilliseconds >= 1000) Flush();
        }

        private void Flush()
        {
            data.Flush();
            status.Flush();
            clock.Restart();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            clockFile?.Dispose();
            try
            {
                var stop = end ?? DateTimeOffset.UtcNow;
                // A device can fall silent just before the participant exits,
                // before the ordinary live timeout or a later frame reveals it.
                if (!lastPpg.HasValue) Note(stop, "ppg_empty_segment");
                else if ((stop - lastPpg.Value).TotalSeconds > 1.5) Note(stop, "ppg_tail_gap", previousSession);
                Note(stop, "recording_end");
            }
            finally { try { data.Dispose(); } finally { status.Dispose(); } }
        }
    }
}
