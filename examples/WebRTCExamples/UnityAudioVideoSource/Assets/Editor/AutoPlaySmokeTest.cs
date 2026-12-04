// Automation hook: prepares and opens the game scene, then enters play mode, so the
// WebRTC stream can be tested without the editor window:
//
//   Unity.exe -batchmode -projectPath <project> -executeMethod AutoPlaySmokeTest.Run
//
// (no -quit: the editor keeps playing until the process is stopped). Safe to delete.
using UnityEditor;
using UnityEditor.SceneManagement;

public static class AutoPlaySmokeTest
{
    public static void Run()
    {
        SIPSorcerySceneSetup.EnsureScene();
        EditorSceneManager.OpenScene(SIPSorcerySceneSetup.ScenePath);
        EditorApplication.EnterPlaymode();
    }
}
