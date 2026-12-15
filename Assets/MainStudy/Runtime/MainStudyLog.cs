using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace InFlow.MainStudy
{
    internal sealed class MainStudyLog : IDisposable
    {
        private const string RecordEnd = "ok";
        private const string BaseHeader =
            "event,utc,elapsed_ms,participant_code,mode,assignment_block,visit,attempt_id,stress_condition," +
            "direction_order,direction,task_form,stage,details,stage_task_form,pressure_0_100," +
            "sam_valence_1_9,sam_arousal_1_9,congruence_1_7,presence_1_7,ssq_nausea_0_3," +
            "ssq_dizziness_0_3,ssq_eye_strain_0_3,ssq_headache_0_3";
        private static readonly string Header = BaseHeader + "," +
            string.Join(",", Enumerable.Range(1, StudyTms.ItemCount).Select(item =>
                "tms_" + item.ToString("00", CultureInfo.InvariantCulture) + "_0_4")) +
            ",attention_return_1_7,attention_return_status,progress_json,record_end";
        private static readonly int ColumnCount = Header.Count(character => character == ',') + 1;
        private static readonly string EmptyTms = new string(',', StudyTms.ItemCount - 1);
        private static readonly string[] RatingStages = { "T0", "T1", "T2" };

        private readonly MainStudySchedule schedule;
        private readonly MainStudyAssignment assignment;
        private readonly MainStudyVisit visit;
        private readonly FileStream visitLock;
        private readonly FileStream stream;
        private readonly StreamWriter writer;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly string attemptId;
        private readonly long elapsedOffsetMs;
        private bool closed;
        private int nextRating;
        private string lastProgressJson;
        private MainStudySession session;

        internal string Path { get; }
        internal string TmsVersion { get; }
        internal const string FeedbackVersion = "pressure-feedback-v1";
        internal string ArithmeticVersion { get; }
        internal string AttemptId => attemptId;
        internal MainStudyProgress Progress => lastProgressJson == null
            ? null : JsonUtility.FromJson<MainStudyProgress>(lastProgressJson);
        internal event Action<DateTimeOffset, string, string, string> StageWritten;

        private MainStudyLog(MainStudySchedule schedule, MainStudyAssignment assignment, MainStudyVisit visit,
            string directory, FileStream visitLock, AttemptState resume)
        {
            this.schedule = schedule;
            this.assignment = assignment;
            this.visit = visit;
            this.visitLock = visitLock;
            AttemptState prior = resume ?? FindPreviousVisit(directory, visit.Number);
            TmsVersion = prior == null ? StudyTms.Version : prior.TmsVersion ?? StudyTms.LegacyVersion;
            // A participant who started on the earlier task keeps that interface, even after a restart.
            ArithmeticVersion = prior == null ? FeedbackVersion : prior.ArithmeticVersion ?? "deadline-only";
            attemptId = resume?.AttemptId ?? Guid.NewGuid().ToString("N");
            Path = resume?.Path ?? System.IO.Path.Combine(directory, "visit-" + visit.Number + "-" + attemptId + ".csv");
            nextRating = resume?.RatingCount ?? 0;
            elapsedOffsetMs = resume?.ElapsedMs ?? 0;
            lastProgressJson = resume?.ProgressJson;
            stream = new FileStream(Path, resume == null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.Write, FileShare.Read);
            try
            {
                if (resume != null)
                {
                    stream.SetLength(resume.CommittedBytes);
                    stream.Position = resume.CommittedBytes;
                }
                writer = new StreamWriter(stream, new UTF8Encoding(true), 1024, true);
                if (resume == null)
                {
                    writer.WriteLine(Header);
                    Write("visit_start", "visit", details:
                        $"design={schedule.Protocol};condition_order={assignment.ConditionOrder};t2={TmsVersion};arithmetic_feedback={ArithmeticVersion}");
                }
                else
                {
                    Write("visit_resumed", "visit", details:
                        $"prior_elapsed_ms={elapsedOffsetMs.ToString(CultureInfo.InvariantCulture)};completed_ratings={Format(nextRating)}");
                }
            }
            catch
            {
                try { writer?.Dispose(); }
                finally { stream.Dispose(); }
                throw;
            }
        }

        internal static MainStudyLog Begin(MainStudySchedule schedule, MainStudyAssignment assignment, int visit,
            string profile = null, MainStudySession session = null)
        {
            MainStudyVisit plan = assignment.Visit(visit);
            string directory = schedule.ParticipantDirectory(assignment);
            Directory.CreateDirectory(directory);
            FileStream ownedLock = MainStudySchedule.OpenLock(System.IO.Path.Combine(directory, "visit.lock"));
            try
            {
                if (schedule.NextVisit(assignment) != visit)
                    throw new InvalidOperationException("Only the next unfinished visit can start.");
                AttemptState resume = FindResumableAttempt(directory, assignment, plan, schedule.Mode, profile);
                if (session != null && (session.participantCode != assignment.Code || session.nextStep == 0 ||
                    session.NextVisit != visit || session.nextStep != SectionNumber(visit, resume)))
                    throw new InvalidOperationException("该编号的进度已变化，请重新打开步骤页。");
                return new MainStudyLog(schedule, assignment, plan, directory, ownedLock, resume) { session = session };
            }
            catch
            {
                ownedLock.Dispose();
                throw;
            }
        }

        private static int SectionNumber(int visit, AttemptState state)
        {
            if (visit > 1) return visit + 1;
            if (state?.ProgressJson == null) return 1;
            var step = JsonUtility.FromJson<MainStudyProgress>(state.ProgressJson).Step;
            return step is StudyStep.Baseline or StudyStep.Practice ? 1 : 2;
        }

        // Inspect only committed rows. Opening the step menu never opens a study attempt.
        internal static MainStudySession Inspect(MainStudySchedule schedule, MainStudyAssignment assignment, string profile)
        {
            string directory = schedule.ParticipantDirectory(assignment);
            Directory.CreateDirectory(directory);
            using var guard = MainStudySchedule.OpenLock(System.IO.Path.Combine(directory, "visit.lock"));
            var state = new MainStudySession(schedule, assignment, profile);
            int next = schedule.NextVisit(assignment);
            for (int i = 1; i <= MainStudySchedule.VisitCount && (next == 0 || i < next); i++)
            {
                var done = FindPreviousVisit(directory, i + 1);
                state.steps[i].attemptId = done.AttemptId;
                if (i == 1) state.steps[0].attemptId = done.AttemptId;
            }
            if (next == 0) state.Advance(0, false, null);
            else
            {
                var attempt = FindResumableAttempt(directory, assignment, assignment.Visit(next), schedule.Mode, profile);
                int section = SectionNumber(next, attempt);
                var saved = attempt == null ? null : JsonUtility.FromJson<MainStudyProgress>(attempt.ProgressJson);
                if (next == 1) state.steps[0].attemptId = attempt?.AttemptId;
                bool started = saved != null && (section == 1 || attempt.RoundStarted || saved.Step != StudyStep.T0 ||
                    saved.SurveyIndex > 0 || saved.Answers?.Any(value => value >= 0) == true);
                if (started) state.steps[section - 1].attemptId = attempt.AttemptId;
                state.Advance(section, started, saved);
            }
            state.Save(directory);
            return state;
        }

        // The baseline uses the first visit's identity, but its recording ends here.
        // A T0 checkpoint lets the first round reopen that visit in a new sensor segment.
        internal void EndBaseline()
        {
            if (visit.Number != 1 || nextRating != 0 || Progress?.Step != StudyStep.T0)
                throw new InvalidOperationException("Cannot close an unfinished baseline.");
            Write("section_complete", "baseline");
            Close();
        }

        internal void Event(string stage, string details = null, string taskForm = null, MainStudyProgress progress = null) =>
            Write("stage", stage, taskForm, details, progress: progress);

        internal void SaveProgress(MainStudyProgress progress)
        {
            if (progress == null) throw new ArgumentNullException(nameof(progress));
            Write("checkpoint", "progress", progress: progress);
        }

        internal void Rating(string stage, int pressure, int? valence = null, int? arousal = null,
            int? congruence = null, int? presence = null, int? nausea = null, int? dizziness = null,
            int? eyeStrain = null, int? headache = null, int?[] tms = null, int? attentionReturn = null,
            MainStudyProgress progress = null)
        {
            if (nextRating >= RatingStages.Length || stage != RatingStages[nextRating])
                throw new InvalidOperationException("Ratings must be recorded once in T0, T1, T2 order.");
            RequireRange(nameof(pressure), pressure, 0, 100);
            if (stage == "T1")
            {
                if (valence.HasValue || arousal.HasValue)
                    throw new ArgumentException("Only pressure is collected at T1.");
            }
            else
            {
                RequireRange(nameof(valence), valence, 1, 9);
                RequireRange(nameof(arousal), arousal, 1, 9);
            }
            if (stage == "T2")
            {
                RequireRange(nameof(congruence), congruence, 1, 7);
                RequireRange(nameof(presence), presence, 1, 7);
                RequireRange(nameof(nausea), nausea, 0, 3);
                RequireRange(nameof(dizziness), dizziness, 0, 3);
                RequireRange(nameof(eyeStrain), eyeStrain, 0, 3);
                RequireRange(nameof(headache), headache, 0, 3);
                // Zero is the UI choice for not applicable and is exported as a blank score.
                RequireRange(nameof(attentionReturn), attentionReturn, 0, 7);
                if (tms == null || tms.Length != StudyTms.ItemCount)
                    throw new ArgumentException("All TMS items are required at T2.", nameof(tms));
                foreach (int? item in tms) RequireRange(nameof(tms), item, 0, StudyTms.Maximum);
            }
            else if (congruence.HasValue || presence.HasValue || nausea.HasValue || dizziness.HasValue ||
                eyeStrain.HasValue || headache.HasValue || tms != null || attentionReturn.HasValue)
                throw new ArgumentException("Congruence, presence, SSQ symptoms, TMS and attention return are T2 responses.");

            Write("rating", stage, pressure: pressure, valence: valence, arousal: arousal,
                congruence: congruence, presence: presence, nausea: nausea, dizziness: dizziness,
                eyeStrain: eyeStrain, headache: headache, tms: tms, attentionReturn: attentionReturn,
                progress: progress);
            nextRating++;
        }

        internal void Complete()
        {
            if (nextRating != RatingStages.Length)
                throw new InvalidOperationException("T0, T1 and T2 are required before completing a visit.");
            Write("visit_complete", "visit");
            Close();
        }

        internal void Interrupt(string reason)
        {
            if (closed) return;
            try { Write("visit_interrupted", "visit", details: reason); }
            finally { Close(); }
        }

        public void Dispose() => Interrupt("closed_before_completion");

        internal static bool HasCompleted(string directory, int visit)
        {
            if (!Directory.Exists(directory)) return false;
            foreach (string file in Directory.EnumerateFiles(directory, "visit-" + visit + "-*.csv"))
            {
                AttemptState state = ReadAttempt(file, visit);
                if (state?.Completed == true) return true;
            }
            return false;
        }

        // Reconstruct the assigned order from the conditions actually logged. A visit counts
        // only after T0, T1, T2 and visit_complete were committed. No device files are read.
        internal static MainStudyAssignment RecordedOrder(string folder, string code, bool simulation, out bool complete)
        {
            MainStudyAssignment result = null;
            int completed = 0;
            for (int round = 1; round <= MainStudySchedule.VisitCount; round++)
            {
                bool finished = false;
                foreach (string path in Directory.EnumerateFiles(folder, $"visit-{round}-*.csv"))
                {
                    var a = ReadAttempt(path, round);
                    if (a?.ParticipantCode == null || a.Mode != (simulation ? "simulation" : "hardware")) continue;
                    if (a.ParticipantCode != code) throw new InvalidDataException($"编号 {code} 与日志不符，请核对文件夹。");
                    if (result == null)
                    {
                        for (int seq = 1; seq <= MainStudyAssignment.SequenceCount && result == null; seq++)
                            for (int rot = 0; rot < MainStudyAssignment.FormRotationCount; rot++)
                            {
                                var candidate = new MainStudyAssignment(code, a.Block, seq, rot, simulation, a.FirstUtc);
                                var v = candidate.Visit(round);
                                if (v.Group.ToString() != a.StressCondition || v.Direction.ToString() != a.Direction ||
                                    v.TaskForm != a.TaskForm) continue;
                                result = candidate;
                                break;
                            }
                    }
                    var expected = result?.Visit(round);
                    if (expected == null || expected.Group.ToString() != a.StressCondition ||
                        expected.Direction.ToString() != a.Direction || expected.TaskForm != a.TaskForm)
                        throw new InvalidDataException($"编号 {code} 的实际顺序或题本冲突，请核对第 {round} 轮。");
                    finished |= a.Completed;
                }
                if (finished) completed++;
            }
            complete = completed == MainStudySchedule.VisitCount;
            return result;
        }

        private static AttemptState FindResumableAttempt(string directory, MainStudyAssignment assignment,
            MainStudyVisit visit, string mode, string profile)
        {
            AttemptState latest = null;
            foreach (string file in Directory.EnumerateFiles(directory, $"visit-{visit.Number}-*.csv"))
            {
                AttemptState candidate = ReadAttempt(file, visit.Number);
                if (candidate == null || candidate.Completed || candidate.ProgressJson == null) continue;
                if (candidate.ParticipantCode != assignment.Code || candidate.Mode != mode ||
                    candidate.StressCondition != visit.Group.ToString() ||
                    candidate.Direction != visit.Direction.ToString() || candidate.TaskForm != visit.TaskForm)
                    throw new InvalidDataException("Saved visit checkpoint does not match its assigned condition.");

                MainStudyProgress progress = JsonUtility.FromJson<MainStudyProgress>(candidate.ProgressJson);
                if (progress == null) throw new InvalidDataException("Saved visit checkpoint is unreadable.");
                if (profile != null && profile != progress.Profile) continue;
                if (latest == null || candidate.LastUtc > latest.LastUtc) latest = candidate;
            }
            return latest;
        }

        private static AttemptState FindPreviousVisit(string directory, int visit)
        {
            if (visit > 1)
            {
                // Keep both questionnaire wording and arithmetic feedback consistent across rounds.
                int previous = visit - 1;
                foreach (string file in Directory.EnumerateFiles(directory, $"visit-{previous}-*.csv"))
                {
                    AttemptState state = ReadAttempt(file, previous);
                    if (state?.Completed == true)
                        return state;
                }
            }
            return null;
        }

        private static AttemptState ReadAttempt(string path, int visit)
        {
            string prefix = $"visit-{visit}-";
            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[prefix.Length..], "N", out Guid attempt)) return null;

            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                bytes = buffer.ToArray();
            }

            int lineEnd = Array.IndexOf(bytes, (byte)'\n');
            if (lineEnd < 0) return null;
            int bom = (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) ? 3 : 0;
            if (ReadLine(bytes, bom, lineEnd) != Header) return null;
            var state = new AttemptState(path, attempt.ToString("N"), lineEnd + 1);
            bool foundPartialLine = false;
            int offset = lineEnd + 1;
            while ((lineEnd = Array.IndexOf(bytes, (byte)'\n', offset)) >= 0)
            {
                string line = ReadLine(bytes, offset, lineEnd);
                offset = lineEnd + 1;
                if (!line.EndsWith("," + RecordEnd, StringComparison.Ordinal))
                {
                    foundPartialLine = true;
                    continue;
                }
                if (foundPartialLine)
                    throw new InvalidDataException("Saved visit has an incomplete row before committed data: " + path);

                string[] fields = ReadCsvFields(line);
                if (fields.Length != ColumnCount || fields[7] != state.AttemptId || fields[6] != Format(visit) ||
                    !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long elapsedMs) ||
                    elapsedMs < state.ElapsedMs ||
                    !DateTimeOffset.TryParseExact(fields[1], "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateTimeOffset utc))
                    throw new InvalidDataException("Saved visit contains an invalid committed row: " + path);

                if (state.ParticipantCode == null)
                {
                    if (fields[0] != "visit_start")
                        throw new InvalidDataException("Saved visit is missing its initial record: " + path);
                    state.ParticipantCode = fields[3];
                    state.FirstUtc = fields[1];
                    state.Block = int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out int b) ? b : 1;
                    state.Mode = fields[4];
                    state.StressCondition = fields[8];
                    state.Direction = fields[10];
                    state.TaskForm = fields[11];
                    const string feedbackKey = "arithmetic_feedback=";
                    string feedback = fields[13].Split(';').FirstOrDefault(part =>
                        part.StartsWith(feedbackKey, StringComparison.Ordinal));
                    state.ArithmeticVersion = feedback?[feedbackKey.Length..];
                }
                else if (fields[3] != state.ParticipantCode || fields[4] != state.Mode ||
                    fields[8] != state.StressCondition || fields[10] != state.Direction || fields[11] != state.TaskForm)
                    throw new InvalidDataException("Saved visit changes identity or study condition: " + path);

                if (fields[0] == "rating")
                {
                    if (state.RatingCount >= RatingStages.Length || fields[12] != RatingStages[state.RatingCount])
                        throw new InvalidDataException("Saved visit ratings are out of order: " + path);
                    state.RatingCount++;
                }
                if (fields[12] == "T0_shown" || fields[12] == "section_start" && fields[13].StartsWith("kind=round;"))
                    state.RoundStarted = true;
                if (fields[0] == "visit_complete")
                {
                    if (state.RatingCount != RatingStages.Length)
                        throw new InvalidDataException("Saved visit is missing completion ratings: " + path);
                    state.Completed = true;
                }
                if (state.TmsVersion == null && (fields[0] == "visit_start" || fields[12] == "visit_ready"))
                {
                    const string prefixTms = "t2=";
                    string item = fields[13].Split(';').FirstOrDefault(part => part.StartsWith(prefixTms, StringComparison.Ordinal));
                    state.TmsVersion = item?[prefixTms.Length..];
                }
                if (fields[^2].Length > 0) state.ProgressJson = fields[^2];
                state.LastUtc = utc;
                state.ElapsedMs = elapsedMs;
                state.CommittedBytes = offset;
            }
            return state;
        }

        private static string ReadLine(byte[] bytes, int offset, int end)
        {
            int count = Math.Max(0, end - offset);
            if (count > 0 && bytes[end - 1] == (byte)'\r') count--;
            return Encoding.UTF8.GetString(bytes, offset, count);
        }

        private static string[] ReadCsvFields(string row)
        {
            var fields = new List<string>(ColumnCount);
            int index = 0;
            while (true)
            {
                if (index < row.Length && row[index] == '"')
                {
                    var field = new StringBuilder();
                    bool closed = false;
                    for (index++; index < row.Length; index++)
                    {
                        char character = row[index];
                        if (character != '"')
                        {
                            field.Append(character);
                            continue;
                        }
                        index++;
                        if (index < row.Length && row[index] == '"')
                        {
                            field.Append('"');
                            continue;
                        }
                        closed = true;
                        break;
                    }
                    if (!closed || (index < row.Length && row[index] != ','))
                        throw new InvalidDataException("Saved visit has an invalid quoted CSV field.");
                    fields.Add(field.ToString());
                }
                else
                {
                    int start = index;
                    while (index < row.Length && row[index] != ',') index++;
                    fields.Add(row[start..index]);
                }
                if (index == row.Length) return fields.ToArray();
                index++;
            }
        }

        private sealed class AttemptState
        {
            internal readonly string Path;
            internal readonly string AttemptId;
            internal int CommittedBytes;
            internal string FirstUtc;
            internal int Block;
            internal string ParticipantCode, Mode, StressCondition, Direction, TaskForm, ProgressJson;
            internal string TmsVersion, ArithmeticVersion;
            internal DateTimeOffset LastUtc;
            internal long ElapsedMs;
            internal int RatingCount;
            internal bool Completed, RoundStarted;

            internal AttemptState(string path, string attemptId, int committedBytes)
            {
                Path = path;
                AttemptId = attemptId;
                CommittedBytes = committedBytes;
            }
        }

        private void Write(string eventName, string stage, string taskForm = null, string details = null,
            int? pressure = null, int? valence = null, int? arousal = null, int? congruence = null,
            int? presence = null, int? nausea = null, int? dizziness = null, int? eyeStrain = null, int? headache = null,
            int?[] tms = null, int? attentionReturn = null, MainStudyProgress progress = null)
        {
            if (closed) throw new ObjectDisposedException(nameof(MainStudyLog));
            string tmsFields = tms == null ? EmptyTms : string.Join(",", tms.Select(Format));
            string attentionStatus = attentionReturn switch { null => "", 0 => "not_applicable", _ => "scored" };
            string progressJson = progress == null ? null : JsonUtility.ToJson(progress);
            DateTimeOffset utc = DateTimeOffset.UtcNow;
            writer.WriteLine(string.Join(",", eventName, utc.ToString("O", CultureInfo.InvariantCulture),
                (elapsedOffsetMs + clock.ElapsedMilliseconds).ToString(CultureInfo.InvariantCulture),
                assignment.Code, schedule.Mode,
                Format(assignment.Block), Format(visit.Number), attemptId, visit.Group.ToString(),
                assignment.DirectionOrder, visit.Direction.ToString(),
                visit.TaskForm, Csv(stage), Csv(details), Csv(taskForm), Format(pressure), Format(valence),
                Format(arousal), Format(congruence), Format(presence), Format(nausea), Format(dizziness),
                Format(eyeStrain), Format(headache), tmsFields, Format(attentionReturn > 0 ? attentionReturn : null),
                attentionStatus, Csv(progressJson), RecordEnd));
            writer.Flush();
            stream.Flush(true);
            if (progressJson != null) lastProgressJson = progressJson;
            if (eventName is "stage" or "rating") StageWritten?.Invoke(utc, stage, taskForm, details);
            // Do not put a second filesystem operation between a cue timestamp and the first
            // vest command. The next one-second snapshot includes all cue indices.
            if (session != null && (eventName == "visit_complete" ||
                progress != null && stage is not ("cue_start" or "cue_missed")))
            {
                int number = session.nextStep;
                if (number > 0) session.steps[number - 1].attemptId = attemptId;
                if (eventName == "visit_complete") session.Advance(visit.Number == MainStudySchedule.VisitCount ? 0 : visit.Number + 2, false, null);
                else if (stage == "session_baseline_end") session.Advance(2, false, progress);
                else session.Advance(number, true, progress);
                session.Save(System.IO.Path.GetDirectoryName(Path));
            }
        }

        private void Close()
        {
            closed = true;
            try { writer.Dispose(); }
            finally
            {
                try { stream.Dispose(); }
                finally { visitLock.Dispose(); }
            }
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string text = value.Replace('\r', ' ').Replace('\n', ' ');
            string trimmed = text.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

        private static void RequireRange(string name, int? value, int min, int max)
        {
            if (!value.HasValue || value.Value < min || value.Value > max)
                throw new ArgumentOutOfRangeException(name, "Value must be between " + min + " and " + max + ".");
        }
    }
}
