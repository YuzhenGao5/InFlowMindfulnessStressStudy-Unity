using System;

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
}
