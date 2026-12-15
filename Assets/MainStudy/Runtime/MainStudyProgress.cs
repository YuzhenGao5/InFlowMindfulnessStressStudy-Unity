using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace InFlow.MainStudy
{
    // Keep the serialized values of existing checkpoints, including the retired opening practice step.
    internal enum StudyStep { Practice, Baseline, T0, Arithmetic, T1, Meditation, T2, Complete }
    internal enum StageIntro { Instructions, Countdown, Active }

    [Serializable]
    internal sealed class MainStudyProgress
    {
        public string Profile;
        public StudyStep Step;
        public double Elapsed;
        public double ItemElapsed;
        public int Item;
        public bool ItemStarted;
        public int Answered;
        public int Correct;
        public int Timeouts;
        public int SurveyIndex;
        public int[] Answers;
        public int NextCue;
        public int NextReminder;
        public StageIntro Intro;
        public double IntroElapsed;
    }

    // Human-readable participant index. The flushed visit records are the journal, so
    // a missing, truncated or stale JSON file never resets a completed section.
    [Serializable]
    internal sealed class MainStudySession
    {
        [Serializable]
        internal sealed class Section
        {
            public int step, visit;
            public string kind, status, pressure, direction, form, attemptId;
        }

        public int schema = 1;
        public string participantCode, protocol, mode, profile, updatedUtc, stage;
        public int nextStep; // 1 = baseline, 2–5 = rounds 1–4, 0 = finished
        public Section[] steps = new Section[MainStudySchedule.VisitCount + 1];
        public MainStudyProgress checkpoint;
        internal int NextVisit => Math.Max(1, nextStep - 1);
        internal bool Resuming => nextStep > 0 && steps[nextStep - 1].status == "in_progress";

        internal MainStudySession(MainStudySchedule schedule, MainStudyAssignment assignment, string profile)
        {
            participantCode = assignment.Code;
            protocol = schedule.Protocol;
            mode = schedule.Mode;
            this.profile = profile;
            steps[0] = new Section { step = 1, kind = "baseline" };
            for (int i = 1; i < steps.Length; i++)
            {
                var visit = assignment.Visit(i);
                steps[i] = new Section { step = i + 1, kind = "round", visit = i,
                    pressure = visit.Group.ToString(), direction = visit.Direction.ToString(), form = visit.TaskForm };
            }
        }

        internal void Advance(int next, bool started, MainStudyProgress saved)
        {
            nextStep = next;
            checkpoint = saved;
            stage = saved?.Step.ToString() ?? (next == 0 ? "Complete" : next == 1 ? "Baseline" : "T0");
            foreach (var s in steps)
                s.status = next == 0 || s.step < next ? "completed" :
                    s.step == next ? (started ? "in_progress" : "ready") : "locked";
        }

        internal void Save(string folder)
        {
            updatedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            string path = Path.Combine(folder, "session-progress.json");
            string temporary = path + ".tmp";
            // The participant's visit.lock covers both writing and replacing this snapshot.
            File.WriteAllText(temporary, JsonUtility.ToJson(this), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
    }
}
