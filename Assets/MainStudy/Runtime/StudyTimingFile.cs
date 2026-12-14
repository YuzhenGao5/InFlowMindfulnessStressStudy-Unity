using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace InFlow.MainStudy
{
    // Timing exports must never stop the existing participant flow or take
    // down the original signal writer, even if this optional file is locked.
    internal sealed class StudyTimingFile : IDisposable
    {
        private readonly StreamWriter writer;
        private readonly Stopwatch flush = Stopwatch.StartNew();
        private readonly string prefix;
        private bool closed;
        internal bool Failed { get; private set; }

        internal StudyTimingFile(string kind, StudyPhysioRecording physio, string participant, string attempt,
            MainStudyVisit plan, string columns)
        {
            var inv = CultureInfo.InvariantCulture;
            prefix = string.Join(",", StudyPhysioRecording.Csv(participant), plan.Number.ToString(inv),
                attempt, plan.Group.ToString(), plan.Direction.ToString(), StudyPhysioRecording.Csv(plan.TaskForm),
                physio.Segment.ToString(inv)) + ",";
            FileStream stream = null;
            try
            {
                string suffix = Path.GetFileName(physio.Path)["physio-".Length..];
                string path = Path.Combine(Path.GetDirectoryName(physio.Path), kind + "-" + suffix);
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                writer = new StreamWriter(stream, new UTF8Encoding(true), 32768);
                writer.WriteLine("participant_code,visit,attempt_id,stress_condition,direction,task_form,segment," + columns);
                writer.Flush();
            }
            catch (Exception error)
            {
                try { stream?.Dispose(); } catch (Exception) { }
                Fail(error);
            }
        }

        internal void Write(string columns)
        {
            if (closed || Failed) return;
            try
            {
                writer.Write(prefix);
                writer.WriteLine(columns);
                if (flush.ElapsedMilliseconds >= 1000)
                {
                    writer.Flush();
                    flush.Restart();
                }
            }
            catch (Exception error) { Fail(error); }
        }

        private void Fail(Exception error)
        {
            Failed = true;
            UnityEngine.Debug.LogWarning("Timing export stopped. Check disk access. " + error.Message);
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try { writer?.Dispose(); }
            catch (Exception error) { Fail(error); }
        }
    }
}
