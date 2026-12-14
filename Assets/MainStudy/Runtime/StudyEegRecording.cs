using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace InFlow.MainStudy
{
    internal sealed class StudyEegRecording : IDisposable
    {
        private const string Header =
            "participant_code,visit,attempt_id,stress_condition,direction,task_form," +
            "brainlife_received_utc,brainlife_received_unix_ms,phase,stage_task_form," +
            "cue_cycle,brainlife_session,channel,source_row,raw_adc_counts";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        // BrainLife writes in batches. Keep accepting rows timestamped inside this visit briefly after it ends.
        internal static readonly TimeSpan FileDrainGrace = TimeSpan.FromSeconds(3);

        private readonly StudyPhysioTimeline timeline;
        private readonly DateTimeOffset start;
        private readonly string identity;
        private readonly Stopwatch flushClock = Stopwatch.StartNew();
        private DateTimeOffset? end;
        private StreamWriter writer;

        internal string Path { get; }

        internal StudyEegRecording(MainStudyLog log, string participantCode, MainStudyVisit visit,
            StudyPhysioTimeline timeline, DateTimeOffset startedUtc, int segment = 1)
        {
            this.timeline = timeline;
            start = startedUtc;
            string number = visit.Number.ToString(Invariant);
            identity = string.Join(",", participantCode, number, log.AttemptId,
                visit.Group.ToString(), visit.Direction.ToString(), visit.TaskForm);
            string suffix = segment == 1 ? "" : $"-segment-{segment}";
            Path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(log.Path),
                $"eeg-{number}-{log.AttemptId}{suffix}.csv");
        }

        internal bool Covers(DateTimeOffset utc) => utc >= start && (!end.HasValue || utc < end.Value);

        internal void End(DateTimeOffset utc) => end ??= utc;

        internal bool ReadyToClose(DateTimeOffset utc) => end.HasValue && utc - end.Value >= FileDrainGrace;

        internal void Sample(StudyBrainLifeSample sample)
        {
            if (writer == null) Open();
            StudyPhysioTimeline.Marker marker = timeline.At(sample.SourceUtc);
            writer.WriteLine(string.Join(",", identity, sample.SourceUtc.ToUniversalTime().ToString("O", Invariant),
                sample.SourceUtc.ToUnixTimeMilliseconds().ToString(Invariant), marker.Phase, marker.TaskForm ?? "",
                marker.CueCycle?.ToString(Invariant) ?? "", sample.Session, sample.Channel,
                sample.SourceRow.ToString(Invariant), sample.Value.ToString("R", Invariant)));
            if (flushClock.ElapsedMilliseconds >= 1000)
            {
                writer.Flush();
                flushClock.Restart();
            }
        }

        private void Open()
        {
            var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                writer = new StreamWriter(stream, new UTF8Encoding(true), 16 * 1024);
                writer.WriteLine(Header);
                writer.Flush();
                flushClock.Restart();
            }
            catch
            {
                stream.Dispose();
                writer = null;
                throw;
            }
        }

        public void Dispose()
        {
            StreamWriter owned = writer;
            writer = null;
            owned?.Dispose();
        }
    }
}
