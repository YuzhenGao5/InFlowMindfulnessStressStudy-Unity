using System;
using System.Collections.Generic;
using System.Globalization;

namespace InFlow.MainStudy
{
    /// <summary>Labels incoming EmotiBit packets using the timestamps committed to the Unity event log.</summary>
    internal sealed class StudyPhysioTimeline
    {
        private readonly List<Marker> markers = new List<Marker>();
        private readonly List<StageMarker> stages = new List<StageMarker>();
        private int? pausedCue;

        internal StudyPhysioTimeline(DateTimeOffset start) => markers.Add(new Marker(start, "setup"));

        internal void Mark(DateTimeOffset utc, string stage, string taskForm, string details)
        {
            stages.Add(new StageMarker(utc, stage));
            Marker last = markers[^1];
            if (stage == "device_pause")
            {
                pausedCue = last.CueCycle;
                markers.Add(new Marker(utc, "device_pause", taskForm, pausedCue));
                return;
            }
            if (stage is "device_resume" or "phase_restored")
            {
                string restored = ReadPhase(details);
                if (restored != null)
                    markers.Add(new Marker(utc, restored, taskForm, stage == "device_resume" ? pausedCue : null));
                pausedCue = null;
                return;
            }
            if (stage == "cue_missed")
            {
                if (last.Phase == "meditation") markers.Add(new Marker(utc, last.Phase));
                return;
            }
            if (stage == "cue_start")
            {
                if (last.Phase == "meditation" && TryGetCueCycle(details, out int cycle))
                    markers.Add(new Marker(utc, last.Phase, cueCycle: cycle));
                return;
            }

            string phase = stage switch
            {
                "visit_ready" => "ready",
                "session_baseline_instructions" => stage,
                "session_baseline_start" => "session_baseline",
                "session_baseline_end" => "session_baseline_transition",
                "T0_shown" => "T0",
                "task_practice_instructions" => stage,
                "task_practice_countdown_start" => "task_practice_countdown",
                "task_practice_start" => "task_practice",
                "task_practice_end" => "task_practice_transition",
                "task_instructions" => stage,
                "task_countdown_start" => "task_countdown",
                "task_start" => "task",
                "task_end" => "task_transition",
                "T1_shown" => "T1",
                "meditation_instructions" => stage,
                "meditation_countdown_start" => "meditation_countdown",
                "meditation_start" => "meditation",
                "haptic_pause" => "meditation_haptic_pause",
                "haptic_resume" => "meditation",
                "meditation_end" => "meditation_transition",
                "T2_shown" => "T2",
                _ => null
            };
            if (phase == null) return;
            string phaseForm = null;
            if (phase.StartsWith("task", StringComparison.Ordinal))
            {
                bool startsTaskScope = stage is "task_instructions" or "task_practice_instructions" or "task_practice_start";
                phaseForm = taskForm ?? (startsTaskScope ? null : last.TaskForm);
            }
            int? cycleDuringRecovery = stage is "haptic_pause" or "haptic_resume" ? last.CueCycle : null;
            markers.Add(new Marker(utc, phase, phaseForm, cycleDuringRecovery));
        }

        internal Marker At(DateTimeOffset utc)
        {
            for (int i = markers.Count - 1; i > 0; i--)
                if (markers[i].Utc <= utc) return markers[i];
            return markers[0];
        }

        internal StageMarker StageAt(DateTimeOffset utc)
        {
            for (int i = stages.Count - 1; i >= 0; i--)
                if (stages[i].Utc <= utc) return stages[i];
            return default;
        }

        private static bool TryGetCueCycle(string details, out int cycle)
        {
            cycle = 0;
            if (details == null || !details.StartsWith("cycle=", StringComparison.Ordinal)) return false;
            int end = details.IndexOf(';');
            string number = end < 0 ? details[6..] : details[6..end];
            return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out cycle) && cycle > 0;
        }

        private static string ReadPhase(string details)
        {
            if (details == null) return null;
            foreach (string field in details.Split(';'))
                if (field.StartsWith("phase=", StringComparison.Ordinal)) return field[6..];
            return null;
        }

        internal readonly struct Marker
        {
            internal Marker(DateTimeOffset utc, string phase, string taskForm = null, int? cueCycle = null)
            {
                Utc = utc;
                Phase = phase;
                TaskForm = taskForm;
                CueCycle = cueCycle;
            }

            internal DateTimeOffset Utc { get; }
            internal string Phase { get; }
            internal string TaskForm { get; }
            internal int? CueCycle { get; }
        }

        internal readonly struct StageMarker
        {
            internal readonly DateTimeOffset Utc;
            internal readonly string Name;

            internal StageMarker(DateTimeOffset utc, string name)
            {
                Utc = utc;
                Name = name;
            }
        }
    }
}
