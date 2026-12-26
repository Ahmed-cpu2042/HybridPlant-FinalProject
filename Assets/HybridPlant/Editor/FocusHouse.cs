using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>One-off: selects House0/CadHouse and frames it in the scene view for inspection.</summary>
    public static class FocusHouse
    {
        const string Marker = "Library/HouseFocused.txt";

        [MenuItem("Hybrid Plant/Focus House0", priority = 71)]
        public static void RunFromMenu() => Run(true);

        [InitializeOnLoadMethod]
        static void AutoRunOnce()
        {
            if (File.Exists(Marker)) return;
            EditorApplication.delayCall += () => Run(false);
        }

        static void Run(bool force)
        {
            if (!force && File.Exists(Marker)) return;
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != "Assets/HybridPlant/Scenes/HybridPlant.unity") return;

            var h = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "House0");
            var cad = h != null ? h.Find("CadHouse") : null;
            if (cad == null) return;

            Selection.activeGameObject = cad.gameObject;
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                sv.LookAt(cad.position + Vector3.up * 3f, Quaternion.Euler(20f, -135f, 0f), 14f);
                sv.Repaint();
            }
            File.WriteAllText(Marker, "focused at " + System.DateTime.Now);
            Debug.Log("[FocusHouse] House0 framed in scene view.");
        }
    }
}
