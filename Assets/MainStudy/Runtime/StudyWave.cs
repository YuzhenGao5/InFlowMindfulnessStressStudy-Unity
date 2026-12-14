using System;
using System.Collections.Generic;
using System.Linq;

namespace InFlow.RouteStudy
{
    internal enum StudyCondition { Forward, Reverse, Random }

    [Serializable]
    internal sealed class StudyWaveData
    {
        public int version;
        public StudyClip[] clips;
    }

    [Serializable]
    internal sealed class StudyClip
    {
        public int startMs;
        public int durationMs;
        public string interpolation;
        public StudyTargets targets;
        public StudyKeyframe[] keyframes;
    }

    [Serializable]
    internal sealed class StudyTargets
    {
        public int[] VestBack;
        public int[] VestFront;
    }

    [Serializable]
    internal sealed class StudyKeyframe
    {
        public double time;
        public double intensity;
    }

    internal readonly struct StudyFrame
    {
        internal readonly int[] Back;
        internal readonly int[] Front;

        internal StudyFrame(int[] back, int[] front) { Back = back; Front = front; }
    }

    internal readonly struct StudyPulse
    {
        internal readonly int SourceIndex;
        internal readonly int StartMs;
        internal readonly StudyClip Clip;
        internal double AttackMs => Clip.durationMs * Clip.keyframes[1].time;
        internal double PeakMs => StartMs + AttackMs;
        internal double PeakLevel => Clip.keyframes[1].intensity;

        internal StudyPulse(int sourceIndex, int startMs, StudyClip clip)
        {
            SourceIndex = sourceIndex;
            StartMs = startMs;
            Clip = clip;
        }

        internal double LevelAt(double timeMs)
        {
            double age = timeMs - StartMs;
            if (age < 0d || age >= Clip.durationMs) return 0d;
            double time = age / Clip.durationMs;
            var keys = Clip.keyframes;
            int next = time <= keys[1].time ? 1 : 2;
            StudyKeyframe left = keys[next - 1];
            StudyKeyframe right = keys[next];
            double progress = (time - left.time) / (right.time - left.time);
            double weight = (1d - Math.Cos(Math.PI * progress)) * .5d;
            return left.intensity + (right.intensity - left.intensity) * weight;
        }
    }

    internal sealed class StudyWave
    {
        internal const int BandCount = 5;
        internal const int StepMs = 50;
        internal const int FrameMs = 100;
        private const int MotorsPerFace = 20;
        private static readonly int[][] RandomOrders = BuildRandomOrders();
        internal StudyPulse[] Pulses { get; }
        internal int DurationMs { get; }

        internal StudyWave(StudyWaveData data, StudyCondition condition, uint seed)
        {
            Validate(data);
            int[] order = condition switch
            {
                StudyCondition.Forward => Enumerable.Range(0, BandCount).ToArray(),
                StudyCondition.Reverse => Enumerable.Range(0, BandCount).Reverse().ToArray(),
                StudyCondition.Random => RandomOrders[RandomIndex(seed)],
                _ => throw new ArgumentOutOfRangeException(nameof(condition))
            };

            Pulses = new StudyPulse[BandCount];
            for (int slot = 0; slot < Pulses.Length; slot++)
            {
                int source = order[slot];
                Pulses[slot] = new StudyPulse(source, data.clips[slot].startMs, data.clips[source]);
            }
            StudyPulse last = Pulses[Pulses.Length - 1];
            DurationMs = last.StartMs + last.Clip.durationMs;
        }

        internal StudyFrame Sample(double timeMs)
        {
            var front = new int[MotorsPerFace];
            foreach (StudyPulse pulse in Pulses)
            {
                int level = (int)Math.Floor(pulse.LevelAt(timeMs) + .5d);
                foreach (int motor in pulse.Clip.targets.VestFront)
                    front[motor] = Math.Max(front[motor], level);
            }
            return new StudyFrame(new int[MotorsPerFace], front);
        }

        private static void Validate(StudyWaveData data)
        {
            if (data == null || data.version != 1 || data.clips?.Length != BandCount)
                throw new ArgumentException("DirectionalWave needs five front-panel clips.");
            int lastStart = -1;
            var motors = new HashSet<int>();
            foreach (StudyClip clip in data.clips)
            {
                if (clip == null || clip.startMs <= lastStart || clip.startMs % StepMs != 0 ||
                    clip.durationMs != 1000 || clip.interpolation != "cosine" ||
                    clip.targets?.VestBack?.Length != 0 || clip.targets.VestFront?.Length != 2 ||
                    clip.keyframes?.Length != 3 || clip.keyframes.Any(key => key == null) ||
                    clip.keyframes[0].time != 0d || clip.keyframes[0].intensity != 0d ||
                    clip.keyframes[1].time != .2d || !(clip.keyframes[1].intensity > 0d && clip.keyframes[1].intensity <= 100d) ||
                    clip.keyframes[2].time != 1d || clip.keyframes[2].intensity != 0d)
                    throw new ArgumentException("DirectionalWave needs ordered, one-second cosine clips with no rear motors.");
                if (clip.targets.VestFront.Any(motor => motor < 0 || motor >= MotorsPerFace || !motors.Add(motor)))
                    throw new ArgumentException("DirectionalWave needs distinct legacy front-panel motor pairs.");
                lastStart = clip.startMs;
            }
        }

        internal static int RandomIndex(uint seed)
        {
            uint value = seed == 0 ? 0x6D2B79F5u : seed;
            value ^= value << 13;
            value ^= value >> 17;
            value ^= value << 5;
            return (int)(value % (uint)RandomOrders.Length);
        }

        private static int[][] BuildRandomOrders()
        {
            var candidates = new List<int[]>();
            var order = new int[BandCount];
            var used = new bool[BandCount];
            Visit(0);
            return candidates.ToArray();

            void Visit(int slot)
            {
                if (slot == BandCount)
                {
                    // For five bands the absolute Spearman rank correlation must be at most 0.3.
                    int trend = 0;
                    for (int i = 0; i < order.Length; i++) trend += (i - 2) * (order[i] - 2);
                    if (Math.Abs(trend) <= 3) candidates.Add((int[])order.Clone());
                    return;
                }
                for (int band = 0; band < BandCount; band++)
                {
                    if (used[band]) continue;
                    if (slot >= 2 && Math.Sign(band - order[slot - 1]) == Math.Sign(order[slot - 1] - order[slot - 2]))
                        continue;
                    used[band] = true;
                    order[slot] = band;
                    Visit(slot + 1);
                    used[band] = false;
                }
            }
        }
    }
}
