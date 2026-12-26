using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>
    /// Replaces the visuals of every house in the residential feeder (F1_RESIDENTIAL)
    /// with copies of the CAD house (exploded_house_converted.fbx), keeping the existing
    /// House0..House8 objects, their grid positions and the FeederLoadView wiring.
    /// Menu: Hybrid Plant > Replace Houses With Exploded House
    /// Runs automatically once after the FBX is imported, then never again.
    /// </summary>
    public static class ReplaceHousesWithExploded
    {
        const string ScenePath = "Assets/HybridPlant/Scenes/HybridPlant.unity";
        const string FbxPath = "Assets/HybridPlant/Models/exploded_house_converted.fbx";
        const string DoneMarker = "Library/ExplodedHousesReplaced.txt";
        static readonly string[] WallMats = { "HouseA", "HouseB", "HouseC" };

        [MenuItem("Hybrid Plant/Replace Houses With Exploded House", priority = 61)]
        public static void RunFromMenu() => Run(true);

        [InitializeOnLoadMethod]
        static void AutoRunOnce()
        {
            if (File.Exists(DoneMarker)) return;
            EditorApplication.delayCall += () => Run(false);
        }

        static void Run(bool force)
        {
            if (!force && File.Exists(DoneMarker)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[HouseReplace] Skipped: editor is in play mode.");
                return;
            }

            try
            {
                var scene = EditorSceneManager.GetActiveScene();
                if (scene.path != ScenePath)
                {
                    Debug.LogWarning("[HouseReplace] HybridPlant scene is not open - open it and use Hybrid Plant > Replace Houses With Exploded House.");
                    return;
                }

                AssetDatabase.ImportAsset(FbxPath, ImportAssetOptions.ForceSynchronousImport);
                var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
                if (fbx == null) { Debug.LogError("[HouseReplace] FBX not imported: " + FbxPath); return; }

                var res = scene.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(t => t.name == "F1_RESIDENTIAL");
                if (res == null) { Debug.LogError("[HouseReplace] F1_RESIDENTIAL not found"); return; }

                var feeder = res.GetComponent<FeederLoadView>();

                // the single extra copy added earlier is not part of the original layout
                var extra = res.Find("House9_Exploded");
                if (extra != null) Object.DestroyImmediate(extra.gameObject);

                var glass = new List<Renderer>();
                int replaced = 0;

                for (int i = 0; i < 9; i++)
                {
                    var h = res.Find("House" + i);
                    if (h == null) continue;

                    // match the footprint of the house being replaced (never smaller than the 10 m grid pitch)
                    var oldB = GetBounds(h.gameObject);
                    float target = oldB.size.sqrMagnitude > 0.0001f ? Mathf.Max(oldB.size.x, oldB.size.z) : 10f;
                    target = Mathf.Max(target, 10f);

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

                    // 1) up = smallest extent axis
                    var b0 = GetBounds(inst);
                    it.rotation = Quaternion.FromToRotation(SmallestAxis(b0.size), Vector3.up);

                    // 2) scale to the old house footprint
                    var b1 = GetBounds(inst);
                    float s = target / Mathf.Max(0.001f, Mathf.Max(b1.size.x, b1.size.z));
                    it.localScale = it.localScale * s;

                    // 3) centre on the house slot, feet on the ground
                    var b2 = GetBounds(inst);
                    it.position += new Vector3(h.position.x - b2.center.x, h.position.y - b2.min.y, h.position.z - b2.center.z);

                    // 4) materials
                    var wallMat = Mat(WallMats[i % 3]);
                    var roofMat = Mat("Roof"); if (roofMat == null) roofMat = wallMat;
                    var glassMat = Mat("Window"); if (glassMat == null) glassMat = wallMat;
                    var doorMat = Mat("GenDoor"); if (doorMat == null) doorMat = wallMat;

                    var b3 = GetBounds(inst);
                    float roofCut = b3.max.y - b3.size.y * 0.25f;
                    foreach (var r in inst.GetComponentsInChildren<Renderer>())
                    {
                        string mn = (r.sharedMaterial != null ? r.sharedMaterial.name : "").ToLowerInvariant();
                        if (mn.Contains("glass") || mn.Contains("window") || mn.Contains("glaz")) { r.sharedMaterial = glassMat; glass.Add(r); }
                        else if (mn.Contains("door")) r.sharedMaterial = doorMat;
                        else if (mn.Contains("roof") || r.bounds.center.y >= roofCut) r.sharedMaterial = roofMat;
                        else r.sharedMaterial = wallMat;
                    }

                    replaced++;
                    Debug.Log($"[HouseReplace] House{i}: replaced, scale x{s:F4}, size {GetBounds(inst).size}");
                }

                if (feeder != null)
                {
                    feeder.windows = glass.ToArray();
                    EditorUtility.SetDirty(feeder);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);

                File.WriteAllText(DoneMarker, $"replaced={replaced} windows={glass.Count} at {System.DateTime.Now}");
                Debug.Log($"[HouseReplace] Done: {replaced} houses replaced, {glass.Count} window renderers rewired. Scene saved.");
            }
            catch (System.Exception e)
            {
                Debug.LogError("[HouseReplace] FAILED: " + e);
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

        static Vector3 SmallestAxis(Vector3 size)
        {
            if (size.x <= size.y && size.x <= size.z) return Vector3.right;
            if (size.y <= size.z) return Vector3.up;
            return Vector3.forward;
        }
    }
}
