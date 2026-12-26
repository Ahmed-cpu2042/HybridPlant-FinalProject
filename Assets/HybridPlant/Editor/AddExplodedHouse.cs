using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>
    /// Adds the ready-made CAD house (exploded_house_converted.fbx) to the residential
    /// feeder in the HybridPlant scene: auto-orientes it, scales it to match the other
    /// houses, drops it on a free grid slot and assigns the scene materials.
    /// Menu: Hybrid Plant > Add Exploded House
    /// Runs automatically once after the FBX is imported, then never again.
    /// </summary>
    public static class AddExplodedHouse
    {
        const string ScenePath = "Assets/HybridPlant/Scenes/HybridPlant.unity";
        const string FbxPath = "Assets/HybridPlant/Models/exploded_house_converted.fbx";
        const string DoneMarker = "Library/ExplodedHousePlaced.txt";
        const string ObjectName = "House9_Exploded";
        static readonly Vector3 Slot = new Vector3(-38f, 0f, -142f);

        [MenuItem("Hybrid Plant/Add Exploded House", priority = 60)]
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
                Debug.LogWarning("[ExplodedHouse] Skipped: editor is in play mode.");
                return;
            }

            try
            {
                var scene = EditorSceneManager.GetActiveScene();
                if (scene.path != ScenePath)
                {
                    Debug.LogWarning("[ExplodedHouse] HybridPlant scene is not open - open it and use Hybrid Plant > Add Exploded House.");
                    return;
                }

                AssetDatabase.ImportAsset(FbxPath, ImportAssetOptions.ForceSynchronousImport);
                var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
                if (fbx == null)
                {
                    Debug.LogError("[ExplodedHouse] FBX not imported: " + FbxPath);
                    return;
                }

                var res = scene.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(t => t.name == "F1_RESIDENTIAL");
                if (res == null)
                {
                    Debug.LogError("[ExplodedHouse] F1_RESIDENTIAL not found in scene.");
                    return;
                }

                var old = res.Find(ObjectName);
                if (old != null) Object.DestroyImmediate(old.gameObject);

                var inst = Object.Instantiate(fbx);
                inst.name = ObjectName;
                var it = inst.transform;
                it.SetParent(res, false);
                it.localPosition = Vector3.zero;
                it.localRotation = Quaternion.identity;
                it.localScale = Vector3.one;

                // 1) up = smallest extent axis (same convention as CadModelSwap)
                var b0 = GetBounds(inst);
                if (b0.size.sqrMagnitude < 0.0001f)
                {
                    Debug.LogError("[ExplodedHouse] Model has no renderers.");
                    Object.DestroyImmediate(inst);
                    return;
                }
                it.rotation = Quaternion.FromToRotation(SmallestAxis(b0.size), Vector3.up);

                // 2) scale to the footprint of an existing house
                float target = 10f;
                var refHouse = res.Find("House0");
                if (refHouse != null)
                {
                    var r = GetBounds(refHouse.gameObject);
                    if (r.size.sqrMagnitude > 0.0001f) target = Mathf.Max(r.size.x, r.size.z);
                }
                var b1 = GetBounds(inst);
                float s = target / Mathf.Max(0.001f, Mathf.Max(b1.size.x, b1.size.z));
                it.localScale = it.localScale * s;

                // 3) centre on the free grid slot, feet on the ground (y = 0)
                var b2 = GetBounds(inst);
                it.position += new Vector3(Slot.x - b2.center.x, Slot.y - b2.min.y, Slot.z - b2.center.z);

                // 4) materials: roof-looking parts (upper band) get the roof material, rest walls
                var b3 = GetBounds(inst);
                var roofCut = b3.max.y - b3.size.y * 0.25f;
                var wallMat = Mat("HouseB");
                var roofMat = Mat("Roof");
                if (roofMat == null) roofMat = wallMat;
                var glassMat = Mat("Window");
                if (glassMat == null) glassMat = wallMat;
                var doorMat = Mat("GenDoor");
                if (doorMat == null) doorMat = wallMat;
                foreach (var r in inst.GetComponentsInChildren<Renderer>())
                {
                    string mn = r.sharedMaterial != null ? r.sharedMaterial.name : "";
                    if (mn.StartsWith("Glass") || mn.StartsWith("Window")) r.sharedMaterial = glassMat;
                    else if (mn.StartsWith("Door")) r.sharedMaterial = doorMat;
                    else if (mn.StartsWith("Roof") || r.bounds.center.y >= roofCut) r.sharedMaterial = roofMat;
                    else r.sharedMaterial = wallMat;
                }

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);

                var final = GetBounds(inst);
                File.WriteAllText(DoneMarker,
                    $"{ObjectName}: pos=({it.position.x:F1},{it.position.y:F1},{it.position.z:F1}) " +
                    $"scale=x{s:F4} size=({final.size.x:F1},{final.size.y:F1},{final.size.z:F1}) " +
                    $"parts={inst.GetComponentsInChildren<Renderer>().Length} at {System.DateTime.Now}");
                Debug.Log("[ExplodedHouse] Added " + ObjectName + $" at {it.position}, scale x{s:F4}, size {final.size}, parts {inst.GetComponentsInChildren<Renderer>().Length}. Scene saved.");
            }
            catch (System.Exception e)
            {
                Debug.LogError("[ExplodedHouse] FAILED: " + e);
            }
        }

        static Material Mat(string name)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>($"Assets/HybridPlant/Materials/{name}.mat");
            if (m == null) Debug.LogWarning("[ExplodedHouse] Material missing: " + name);
            return m;
        }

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
