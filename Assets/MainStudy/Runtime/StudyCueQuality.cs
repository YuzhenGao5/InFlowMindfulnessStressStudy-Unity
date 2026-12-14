using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using InFlow.RouteStudy;

namespace InFlow.MainStudy
{
    public sealed partial class MindfulnessMainStudy
    {
        private StudyCueQuality cueQuality;

        // Also called on scene destruction, when an outstanding await may never resume.
        private void CloseCueQuality()
        {
            cueQuality?.Dispose();
            cueQuality = null;
        }
    }

    // This audit describes software dispatch only. A completed WebSocket send
    // is not acknowledgement that a motor actually moved.
    internal sealed class StudyCueQuality : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string Header =
            "participant_code,visit,attempt_id,stress_condition,direction,task_form,segment,cue_cycle," +
            "planned_ms,observed_ms,late_ms,duration_ms,step_ms,decision_utc,decision_ticks,ticks_per_second," +
            "cue_start_utc,first_send_utc,first_send_ticks,first_return_utc,first_return_ticks," +
            "first_send_late_ms,first_send_slot,max_send_gap_ms,max_send_wait_ms,frames_expected," +
            "frames_submitted,frames_missing,send_failures,pause_count,vest_disruption," +
            "outcome,quality,flags,physical_onset_verified";
        private readonly MainStudyLog log;
        private readonly string identity;
        private readonly int durationMs, expected;
        private StreamWriter writer;
        private Cycle active;

        internal readonly struct Stamp
        {
            internal readonly DateTimeOffset Utc;
            internal readonly long Ticks;
            private Stamp(DateTimeOffset utc, long ticks) { Utc = utc; Ticks = ticks; }
            internal static Stamp Now() => new Stamp(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp());
            internal double Since(Stamp previous) => (Ticks - previous.Ticks) * 1000d / Stopwatch.Frequency;
        }

        private sealed class Cycle
        {
            internal int Number, Planned, Submitted, Failed, Pauses, FirstSlot;
            internal double Observed, MaxGap, MaxWait, SendLate;
            internal Stamp Decision, FirstSend, FirstReturn, LastSend;
            internal DateTimeOffset? Logged;
            internal bool VestDisrupted, Missed, ResumedRemainder;
        }

        private StudyCueQuality(StudyPhysioRecording physio, string participant, MainStudyLog log,
            MainStudyVisit plan, int durationMs)
        {
            this.log = log;
            this.durationMs = durationMs;
            expected = (durationMs + StudyWave.StepMs - 1) / StudyWave.StepMs;
            identity = string.Join(",", StudyPhysioRecording.Csv(participant), plan.Number.ToString(Inv),
                log.AttemptId, plan.Group.ToString(), plan.Direction.ToString(),
                StudyPhysioRecording.Csv(plan.TaskForm), physio.Segment.ToString(Inv));
            string suffix = Path.GetFileName(physio.Path)["physio-".Length..];
            string path = Path.Combine(Path.GetDirectoryName(physio.Path), "cue-quality-" + suffix);
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                writer = new StreamWriter(stream, new UTF8Encoding(true));
                writer.WriteLine(Header);
                writer.Flush();
                log.StageWritten += OnStage;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        internal static StudyCueQuality Open(StudyPhysioRecording physio, string participant, MainStudyLog log,
            MainStudyVisit plan, int durationMs)
        {
            if (physio == null || log == null) return null;
            try { return new StudyCueQuality(physio, participant, log, plan, durationMs); }
            catch (Exception error) { Warn(error); return null; }
        }

        private static void Warn(Exception error) =>
            UnityEngine.Debug.LogWarning("Cue timing audit unavailable: " + error.Message);

        internal void Begin(int cycle, int plannedMs, double observedMs)
        {
            if (writer == null) return;
            active = new Cycle
            {
                Decision = Stamp.Now(), Number = cycle, Planned = plannedMs, Observed = observedMs
            };
        }

        internal void ResumedRemainder(int cycle, int plannedMs)
        {
            Begin(cycle, plannedMs, 0);
            if (active == null) return;
            active.ResumedRemainder = true;
            Finish();
        }

        private void OnStage(DateTimeOffset utc, string stage, string taskForm, string details)
        {
            if (active == null) return;
            if (stage == "cue_start") active.Logged = utc;
            if (stage == "cue_missed") active.Missed = true;
            if (stage == "device_pause") active.Pauses++;
            if (stage == "haptic_reconnect_retry" ||
                ((stage == "device_pause" || stage == "device_pause_changed") &&
                 details?.IndexOf("vest", StringComparison.Ordinal) >= 0))
                active.VestDisrupted = true;
        }

        internal static bool HasDrive(StudyFrame frame)
        {
            foreach (int level in frame.Front) if (level > 0) return true;
            foreach (int level in frame.Back) if (level > 0) return true;
            return false;
        }

        internal void Sent(int slot, bool nonzero, Stamp call, double activeMs)
        {
            if (active == null) return;
            Stamp returned = Stamp.Now();
            if (active.Submitted > 0) active.MaxGap = Math.Max(active.MaxGap, call.Since(active.LastSend));
            active.MaxWait = Math.Max(active.MaxWait, returned.Since(call));
            active.LastSend = call;
            active.Submitted++;
            if (!nonzero || active.FirstSend.Ticks != 0) return;
            active.FirstSend = call;
            active.FirstReturn = returned;
            active.FirstSlot = slot;
            active.SendLate = activeMs - active.Planned;
        }

        internal void SendFailed()
        {
            if (active == null) return;
            active.Failed++;
            active.VestDisrupted = true;
        }

        private static string Time(DateTimeOffset utc) => utc.ToUniversalTime().ToString("O", Inv);
        private static string Ms(double value) => value.ToString("F3", Inv);

        // One flushed row after each cue, never on the path to the first frame.
        internal void Finish(bool interrupted = false)
        {
            var c = active;
            active = null;
            if (c == null || writer == null) return;
            try
            {
                bool sent = c.FirstSend.Ticks != 0;
                bool resumed = c.ResumedRemainder;
                int missing = expected - c.Submitted;
                string outcome = resumed ? "resume_remainder" : interrupted ? "interrupted" :
                    c.Missed || !sent ? "missed" : missing > 0 ? "partial" : "full";
                var flags = new List<string>();
                if (outcome != "full") flags.Add(outcome);
                // Engineering thresholds use the waveform's own 50 ms step
                // and 100 ms hold. They do not decide research exclusions.
                if (!resumed && c.Observed - c.Planned >= StudyWave.StepMs) flags.Add("schedule_late");
                if (sent && c.SendLate >= StudyWave.StepMs) flags.Add("dispatch_late");
                if (!resumed && !sent) flags.Add("no_nonzero_send");
                if (c.MaxGap > StudyWave.FrameMs) flags.Add("send_gap");
                if (c.MaxWait >= StudyWave.StepMs) flags.Add("slow_send");
                if (c.Failed > 0) flags.Add("send_failure");
                if (c.Pauses > 0) flags.Add("paused");
                if (c.VestDisrupted) flags.Add("vest_disruption");
                writer.WriteLine(string.Join(",", identity, c.Number.ToString(Inv), c.Planned.ToString(Inv),
                    resumed ? "" : Ms(c.Observed), resumed ? "" : Ms(c.Observed - c.Planned),
                    durationMs.ToString(Inv), StudyWave.StepMs.ToString(Inv), Time(c.Decision.Utc),
                    c.Decision.Ticks.ToString(Inv), Stopwatch.Frequency.ToString(Inv),
                    c.Logged.HasValue ? Time(c.Logged.Value) : "",
                    sent ? Time(c.FirstSend.Utc) : "", sent ? c.FirstSend.Ticks.ToString(Inv) : "",
                    sent ? Time(c.FirstReturn.Utc) : "", sent ? c.FirstReturn.Ticks.ToString(Inv) : "",
                    sent ? Ms(c.SendLate) : "", sent ? c.FirstSlot.ToString(Inv) : "",
                    c.Submitted > 1 ? Ms(c.MaxGap) : "", c.Submitted > 0 ? Ms(c.MaxWait) : "",
                    resumed ? "" : expected.ToString(Inv), resumed ? "" : c.Submitted.ToString(Inv),
                    resumed ? "" : missing.ToString(Inv), c.Failed.ToString(Inv), c.Pauses.ToString(Inv),
                    c.VestDisrupted ? "1" : "0", outcome, flags.Count > 0 ? "review" : "ok",
                    string.Join("|", flags), "0"));
                writer.Flush();
            }
            catch (Exception error)
            {
                Warn(error);
                Dispose();
            }
        }

        public void Dispose()
        {
            if (writer == null) return;
            log.StageWritten -= OnStage;
            Finish(interrupted: true);
            try { writer?.Dispose(); }
            catch (Exception error) { Warn(error); }
            writer = null;
        }
    }
}
