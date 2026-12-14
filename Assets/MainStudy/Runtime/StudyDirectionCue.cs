using UnityEngine;

namespace InFlow.RouteStudy
{
    internal readonly struct StudyTreeFrame
    {
        internal readonly float Height;
        internal readonly float Level;
        internal readonly float FinishProgress;

        internal StudyTreeFrame(float height, float level, float finishProgress)
        {
            Height = height;
            Level = level;
            FinishProgress = finishProgress;
        }
    }

    /// <summary>Aligns the traveling light to the scheduled motor peaks, with a common light envelope.</summary>
    internal sealed class StudyDirectionCue
    {
        private static readonly float[] BandHeights = { .94f, .72f, .50f, .28f, .06f };
        private readonly StudyPulse[] pulses;
        private readonly double durationMs;

        internal StudyDirectionCue(StudyWave wave)
        {
            pulses = wave.Pulses;
            durationMs = wave.DurationMs;
        }

        internal StudyTreeFrame Sample(double timeMs)
        {
            StudyPulse first = pulses[0];
            float rise = Mathf.SmoothStep(0f, 1f, (float)((timeMs - first.StartMs) / first.AttackMs));
            double finalPeak = pulses[pulses.Length - 1].PeakMs;
            float tail = (float)((timeMs - finalPeak) / (durationMs - finalPeak));
            float fall = Mathf.SmoothStep(1f, 0f, tail);
            return new StudyTreeFrame(HeightAt(timeMs), rise * fall, tail < 0f ? -1f : Mathf.Clamp01(tail));
        }

        private float HeightAt(double timeMs)
        {
            if (timeMs <= pulses[0].PeakMs) return BandHeights[pulses[0].SourceIndex];
            for (int i = 1; i < pulses.Length; i++)
            {
                StudyPulse to = pulses[i];
                if (timeMs > to.PeakMs) continue;
                StudyPulse from = pulses[i - 1];
                float progress = (float)((timeMs - from.PeakMs) / (to.PeakMs - from.PeakMs));
                return Mathf.Lerp(BandHeights[from.SourceIndex], BandHeights[to.SourceIndex], progress);
            }
            return BandHeights[pulses[pulses.Length - 1].SourceIndex];
        }
    }
}
