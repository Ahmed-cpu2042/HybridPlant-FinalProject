using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>
    /// Restores the assembled house model (House.fbx) on the residential feeder, replacing
    /// the exploded CAD copies. Same result as Hybrid Plant > CAD Swap > Houses.
    /// Menu: Hybrid Plant > Restore Assembled Houses
    /// Runs automatically once, then never again.
    /// </summary>
    public static class RestoreAssembledHouses
    {
        const string ScenePath = "Assets/HybridPlant/Scenes/HybridPlant.unity";
        const string HouseFbxPath = "Assets/HybridPlant/Models/House.fbx";
        const string Marker = "Library/AssembledHousesRestored.txt";
        static readonly string[] HouseMats = { "HouseA", "HouseB", "HouseC" };

        [MenuItem("Hybrid Plant/Restore Assembled Houses", priority = 62)]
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

            try
            {
                var scene = EditorSceneManager.GetActiveScene();
                if (scene.path != ScenePath)
                {
                    Debug.LogWarning("[HouseRestore] HybridPlant scene is not open.");
                    return;
                }

                AssetDatabase.ImportAsset(HouseFbxPath, ImportAssetOptions.ForceSynchronousImport);
                var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(HouseFbxPath);
                if (fbx == null) { Debug.LogError("[HouseRestore] House.fbx not imported"); return; }

                var res = scene.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(t => t.name == "F1_RESIDENTIAL");
                if (res == null) { Debug.LogError("[HouseRestore] F1_RESIDENTIAL not found"); return; }

                var feeder = res.GetComponent<FeederLoadView>();
                var glass = new List<Renderer>();
                int restored = 0;

                for (int i = 0; i < 9; i++)
                {
                    var h = res.Find("House" + i);
                    if (h == null) continue;

                    foreach (var nm in new[] { "CadHouse", "Body", "Roof", "WindowBand", "Door" })
                    {
                        var t = h.Find(nm);
                        if (t != null) Object.DestroyImmediate(t.gameObject);
                    }

                    var inst = Object.Instantiate(fbx);
                    inst.name = "CadHouse";
                    var it = inst.transform;
                    it.SetParent(h, false);
                    it.localPosition = Vector3.zero;
                    it.localRotation = Quaternion.identity;
                    it.localScale = Vector3.one;

                    var b = GetBounds(inst);
                    it.position += Vector3.up * (h.position.y - b.min.y);
                    it.position += new Vector3(h.position.x - GetBounds(inst).center.x, 0f, h.position.z - GetBounds(inst).center.z);

                    var wallMat = Mat(HouseMats[i % 3]);
                    foreach (var r in inst.GetComponentsInChildren<Renderer>())
                    {
                        string mn = r.sharedMaterial != null ? r.sharedMaterial.name : "";
                        if (mn.StartsWith("Wall")) r.sharedMaterial = wallMat;
                        else if (mn.StartsWith("Roof")) r.sharedMaterial = Mat("Roof");
                        else if (mn.StartsWith("Glass")) { r.sharedMaterial = Mat("Window"); glass.Add(r); }
                        else if (mn.StartsWith("Door")) r.sharedMaterial = Mat("GenDoor");
                        else r.sharedMaterial = Mat("Concrete");
                    }
                    restored++;
                }

                if (feeder != null)
                {
                    feeder.windows = glass.ToArray();
                    EditorUtility.SetDirty(feeder);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);

                File.WriteAllText(Marker, $"restored={restored} windows={glass.Count} at {System.DateTime.Now}");
                Debug.Log($"[HouseRestore] {restored} houses restored to assembled model, {glass.Count} window renderers wired. Scene saved.");
            }
            catch (System.Exception e)
            {
                Debug.LogError("[HouseRestore] FAILED: " + e);
            }
        }

        static Material Mat(string name) => AssetDatabase.LoadAssetAtPath<Material>($"Assets/HybridPlant/Materials/{name}.mat");

        static Bounds GetBounds(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return new Bounds(Vector3.zero, Vector3.zero);
            var b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            return b;
        }
    }
}
