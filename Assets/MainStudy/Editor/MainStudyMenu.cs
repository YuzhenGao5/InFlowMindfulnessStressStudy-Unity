using UnityEditor;
using UnityEditor.SceneManagement;

namespace InFlow.MainStudy.Editor
{
    public static class MainStudyMenu
    {
        [MenuItem("InFlow Study/Open Mindfulness Stress Study")]
        public static void OpenScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene("Assets/MainStudy/Scenes/MindfulnessStressStudy.unity");
        }
    }
}
