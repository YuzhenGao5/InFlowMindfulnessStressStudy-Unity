namespace InFlow.MainStudy
{
    /// <summary>Plain-language project translation of the 13 state TMS items, in Lau et al. (2006) order.</summary>
    internal static class StudyTms
    {
        internal const string Version = "tms-state-lau2006-zh-project-v3";
        internal const string LegacyVersion = "tms-state-lau2006-zh-project-v2";
        internal const int Maximum = 4;
        internal static readonly string[] Items =
        {
            "我能把自己和一时的想法、感受分开看。",
            "我愿意体会当时的感受，让它保持原样。",
            "我好奇，留意自己对想法、情绪和身体感觉的反应，能让我多了解自己什么。",
            "我把脑中的想法看成念头，也知道它们未必是事实。",
            "我好奇自己的脑子里每一刻在发生什么。",
            "我对出现的每个想法和感受都很好奇。",
            "我愿意观察让我不舒服的想法和感受，让它们保持原样。",
            "体验一出现，我会先看看它是什么样子，少去琢磨它的意思。",
            "舒服也好，不舒服也好，我都试着接受当时的感受。",
            "每出现一种体验，我都好奇它是什么样的。",
            "我留意到自己的想法和感受，知道它们只是我的一部分。",
            "我好奇自己对当时发生的事有什么反应。",
            "我好奇，看看什么吸引了我的注意，能让我多了解自己什么。"
        };

        internal static readonly string[] Options =
        {
            "完全不符合", "有一点符合", "中等符合", "很符合", "非常符合"
        };

        internal static readonly string[] LegacyItems =
        {
            "我感到，自己和那些在变化的想法、感受是分开的。",
            "比起控制或改变当时的体验，我更愿意体会它原本的样子。",
            "我好奇，留意自己对想法、情绪或身体感觉的反应，能让我对自己多了解些什么。",
            "我把想法看成脑海里出现的念头，也知道事情可能和我想的不一样。",
            "我好奇，自己的脑海里每一刻都在发生什么。",
            "当时出现的每个想法和感受，都让我好奇。",
            "我愿意观察让我不舒服的想法和感受，先让它们保持原样。",
            "比起琢磨当时的体验代表什么，我更愿意看看它出现时是什么样子。",
            "不管当时的体验让我舒服还是不舒服，我都试着接受它。",
            "每当有一种体验出现，我都好奇它是什么样的。",
            "我注意到了自己的想法和感受，也没有把它们当成自己的全部。",
            "我好奇自己对当时发生的事是怎么反应的。",
            "我好奇，只是留意什么吸引了我的注意力，能让我对自己多了解些什么。"
        };

        internal static int ItemCount => Items.Length;
    }
}
