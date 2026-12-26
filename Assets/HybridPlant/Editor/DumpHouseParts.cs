using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>One-off dump of the CAD house part bounds, used to study the exploded offsets.</summary>
    public static class DumpHouseParts
    {
        const string ScenePath = "Assets/HybridPlant/Scenes/HybridPlant.unity";
        const string Marker = "Library/HousePartsDumped.txt";
        const string Csv = "Library/HousePartsDump.csv";

        [MenuItem("Hybrid Plant/Dump House Parts", priority = 70)]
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
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != ScenePath) return;

            var h = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "House0");
            var cad = h != null ? h.Find("CadHouse") : null;
            if (cad == null) { Debug.LogError("[DumpParts] House0/CadHouse not found"); return; }

            var sb = new StringBuilder("name,minx,miny,minz,maxx,maxy,maxz\n");
            int n = 0;
            foreach (var r in cad.GetComponentsInChildren<Renderer>())
            {
                var b = r.bounds;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1:F4},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4}",
                    r.name, b.min.x, b.min.y, b.min.z, b.max.x, b.max.y, b.max.z));
                n++;
            }
            File.WriteAllText(Csv, sb.ToString());
            File.WriteAllText(Marker, $"parts={n} at {System.DateTime.Now}");
            Debug.Log($"[DumpParts] {n} parts -> {Csv}");
        }
    }
}
