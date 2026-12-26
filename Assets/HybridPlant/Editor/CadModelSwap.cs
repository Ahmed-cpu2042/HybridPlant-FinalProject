using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    /// <summary>
    /// Swaps the procedural unit visuals for the CAD (GrabCAD) FBX models while keeping
    /// every pivot / marker the view scripts use (Yaw, Rotor, BladePivots, Beacon ...).
    /// Menu: Hybrid Plant > CAD Swap
    /// </summary>
    public static class CadModelSwap
    {
        const string ScenePath = "Assets/HybridPlant/Scenes/HybridPlant.unity";
        const string WindFbxPath = "Assets/HybridPlant/Models/WindTurbineAssembly.fbx";
        const string GenFbxPath = "Assets/HybridPlant/Models/Generator.fbx";
        const string SolarFbxPath = "Assets/HybridPlant/Models/SolarPanel.fbx";
        const string HouseFbxPath = "Assets/HybridPlant/Models/House.fbx";

        [MenuItem("Hybrid Plant/CAD Swap/Dump Wind FBX", priority = 51)]
        public static void DumpWindFbx()
        {
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(WindFbxPath);
            if (fbx == null) { Debug.LogError("[CADDump] fbx missing"); return; }
            foreach (var t in fbx.GetComponentsInChildren<Transform>(true))
            {
                var r = t.GetComponent<Renderer>();
                Debug.Log($"[CADDump] NODE '{t.name}' renderer={(r != null ? r.GetType().Name : "-")} pos={t.position}");
            }
        }

        [MenuItem("Hybrid Plant/CAD Swap/Wind Turbines", priority = 50)]
        public static void SwapWindTurbines()
        {
            try
            {
                DoSwapWindTurbines();
            }
            catch (System.Exception e)
            {
                Debug.LogError("[CADSwap] FAILED: " + e);
                throw;
            }
        }

        static void DoSwapWindTurbines()
        {
            AssetDatabase.Refresh();
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(WindFbxPath);
            if (fbx == null) throw new System.Exception("FBX not imported: " + WindFbxPath);

            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath);

            var farm = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "WIND_FARM");
            if (farm == null) throw new System.Exception("WIND_FARM not found in scene");

            for (int i = 1; i <= 3; i++)
            {
                var wt = farm.Find("WT-" + i);
                if (wt == null) { Debug.LogWarning($"[CADSwap] WT-{i} not found"); continue; }
                SwapTurbine(wt, fbx);
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[CADSwap] Wind turbines done, scene saved.");
        }

        // ---------------------------------------------------------------- one turbine
        static void SwapTurbine(Transform wt, GameObject fbx)
        {
            var oldCad = wt.Find("CadTurbine");
            if (oldCad != null) Object.DestroyImmediate(oldCad.gameObject);

            // remove leftovers of a previous CAD swap (parts we reparented under the pivots)
            var yaw0 = wt.Find("Yaw");
            var body0 = yaw0 != null ? yaw0.Find("NacelleBody") : null;
            var rotor0 = body0 != null ? body0.Find("Rotor") : null;
            if (rotor0 != null)
            {
                for (int b = 0; b < 3; b++)
                {
                    var pv = rotor0.Find("BladePivot" + b);
                    if (pv == null) continue;
                    foreach (Transform ch in pv.Cast<Transform>().ToList()) Object.DestroyImmediate(ch.gameObject);
                }
                foreach (Transform ch in rotor0.Cast<Transform>().ToList())
                    if (!ch.name.StartsWith("BladePivot")) Object.DestroyImmediate(ch.gameObject);
            }
            if (body0 != null)
                foreach (Transform ch in body0.Cast<Transform>().ToList())
                    if (ch.name != "Beacon" && ch.name != "Rotor") Object.DestroyImmediate(ch.gameObject);

            var inst = Object.Instantiate(fbx);
            inst.name = "CadTurbine";
            var it = inst.transform;
            it.SetParent(wt, false);

            // 1) orient: mast axis -> world up
            var lowerMast = FindR(inst, "Turbine Lower Mast");
            var upperMast = FindR(inst, "Turbine Upper Mast");
            if (lowerMast == null || upperMast == null) throw new System.Exception($"{wt.name}: mast parts not found");
            Vector3 mastAxis = (upperMast.bounds.center - lowerMast.bounds.center).normalized;
            it.rotation = Quaternion.FromToRotation(mastAxis, Vector3.up);

            // 2) ground the model on the turbine base
            float minY = MinY(inst);
            it.position += Vector3.down * (minY - wt.position.y);

            // 3) scale so the hub sits at 58.5 m like the procedural tower
            Vector3 hub = HubCenter(inst);
            float hubH = hub.y - wt.position.y;
            float s = 58.5f / Mathf.Max(0.001f, hubH);
            it.localScale = Vector3.one * s;
            Debug.Log($"[CADSwap] {wt.name}: hubH before scale {hubH:F2} m -> scale x{s:F3}");

            // recompute after scaling
            hub = HubCenter(inst);
            mastAxis = (upperMast.bounds.center - lowerMast.bounds.center).normalized;
            Vector3 mastTop = new Vector3(upperMast.bounds.center.x, hub.y, upperMast.bounds.center.z);

            // 4) rotor frame
            var blades = FindAll(inst, "Turbine Blade");
            if (blades.Count < 3) throw new System.Exception($"{wt.name}: found {blades.Count} blades");
            Vector3 c0 = blades[0].bounds.center, c1 = blades[1].bounds.center, c2 = blades[2].bounds.center;
            Vector3 rotorAxis = Vector3.Cross(c1 - c0, c2 - c0).normalized;
            if (rotorAxis.y > 0.7f) rotorAxis = -rotorAxis; // keep it horizontal-ish

            Transform yaw = wt.Find("Yaw");
            Transform body = yaw.Find("NacelleBody");
            Transform rotor = body.Find("Rotor");
            if (yaw == null || body == null || rotor == null) throw new System.Exception($"{wt.name}: pivot hierarchy missing");

            // 5) place pivots
            yaw.position = mastTop;
            body.position = hub;
            body.rotation = Quaternion.LookRotation(rotorAxis, Vector3.up);
            rotor.localRotation = Quaternion.identity;
            rotor.position = hub;

            // 6) arrange blades on the pivots (rotor-local angle 120*i, +Y = blade 0)
            for (int i = 0; i < 3; i++)
            {
                var pv = rotor.Find("BladePivot" + i);
                pv.localPosition = Vector3.zero;
                pv.localRotation = Quaternion.Euler(0f, 0f, i * 120f);

                var blade = blades[i].transform;
                Vector3 radial = Vector3.ProjectOnPlane(blade.position - hub, rotorAxis).normalized;
                if (radial.sqrMagnitude < 0.001f) radial = Vector3.ProjectOnPlane(blade.GetComponent<Renderer>().bounds.center - hub, rotorAxis).normalized;
                Vector3 want = rotor.TransformDirection(Quaternion.Euler(0f, 0f, i * 120f) * Vector3.up);
                float delta = Vector3.SignedAngle(radial, want, rotorAxis);
                blade.RotateAround(hub, rotorAxis, delta);
                blade.SetParent(pv, true);
            }

            // 7) nacelle / hub / shaft / small parts
            Renderer nacRend = FindR(inst, "Turbine Nacelles");
            foreach (var r in inst.GetComponentsInChildren<Renderer>())
            {
                var t = r.transform;
                string n = t.name;
                if (n.StartsWith("Turbine Blade")) continue;          // done above
                if (n.Contains("Hub") || n.Contains("Shaft")) { t.SetParent(rotor, true); continue; }
                if (n.Contains("Nacelle") || n.Contains("BEARING") || n.Contains("SCREW") || n.Contains("RETAINING"))
                { t.SetParent(body, true); continue; }
                // base + masts stay static under CadTurbine
            }

            // 8) materials
            foreach (var r in inst.GetComponentsInChildren<Renderer>())
                r.sharedMaterial = PickMaterial(r.name);
            if (nacRend != null) nacRend.sharedMaterial = Mat("Nacelle");

            // 9) delete the old primitive visuals (keep pivots & beacon)
            Destroy(wt.Find("Foundation"));
            Destroy(wt.Find("TowerBase"));
            Destroy(wt.Find("TowerTop"));
            Destroy(wt.Find("Door"));
            Destroy(body.Find("Nacelle"));
            Destroy(body.Find("Cooler"));
            Destroy(rotor.Find("Spinner"));
            for (int b = 0; b < 3; b++)
            {
                var pv = rotor.Find("BladePivot" + b);
                foreach (var nm in new[] { "BladeRoot", "BladeMid", "BladeTip", "TipMark" }) Destroy(pv.Find(nm));
            }

            // 10) beacon on top of the nacelle + rewire the view
            var beacon = body.Find("Beacon");
            if (beacon != null && nacRend != null)
                beacon.position = new Vector3(nacRend.bounds.center.x, nacRend.bounds.max.y + 0.7f, nacRend.bounds.center.z);

            var view = wt.GetComponent<WindTurbineView>();
            if (view != null && nacRend != null) view.nacelleRenderer = nacRend;
            EditorUtility.SetDirty(wt.gameObject);
            Debug.Log($"[CADSwap] {wt.name}: swapped (nacelle '{nacRend?.name}', scale {s:F3}).");
            Debug.Log($"[CADSwap] {wt.name} Yaw[{Children(yaw)}] Body[{Children(body)}] Rotor[{Children(rotor)}] P0[{Children(rotor.Find("BladePivot0"))}]");
        }

        // ---------------------------------------------------------------- generator + solar
        [MenuItem("Hybrid Plant/CAD Swap/Generator + Solar", priority = 53)]
        public static void SwapGeneratorAndSolar()
        {
            try { DoSwapGenerator(); }
            catch (System.Exception e) { Debug.LogError("[CADSwap] Generator FAILED: " + e); }
            try { DoSwapSolar(); }
            catch (System.Exception e) { Debug.LogError("[CADSwap] Solar FAILED: " + e); }
        }

        static void DoSwapGenerator()
        {
            AssetDatabase.Refresh();
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(GenFbxPath);
            if (fbx == null) throw new System.Exception("FBX not imported: " + GenFbxPath);
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath);

            var root = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "BACKUP_GENERATOR");
            if (root == null) throw new System.Exception("BACKUP_GENERATOR not found");
            var body = root.Find("Body");
            if (body == null) throw new System.Exception("BACKUP_GENERATOR/Body not found");

            var old = root.Find("CadGenerator");
            if (old != null) Object.DestroyImmediate(old.gameObject);
            foreach (Transform ch in body.Cast<Transform>().ToList())
                if (ch.name != "Beacon" && ch.name != "ExhaustSmoke") Object.DestroyImmediate(ch.gameObject);

            var inst = Object.Instantiate(fbx);
            inst.name = "CadGenerator";
            var it = inst.transform;
            it.SetParent(root, false);

            // up = smallest extent axis
            var b0 = GetBounds(inst);
            it.rotation = Quaternion.FromToRotation(SmallestAxis(b0.size), Vector3.up);

            // ground on the pad (pad top = 0.3)
            var b1 = GetBounds(inst);
            it.position += Vector3.up * (root.position.y + 0.3f - b1.min.y);

            // scale: longest horizontal extent -> 12 m
            var b2 = GetBounds(inst);
            float s = 12f / Mathf.Max(0.001f, Mathf.Max(b2.size.x, b2.size.z));
            it.localScale = it.localScale * s;

            // centre on the pad (pad centre z = -3)
            var b3 = GetBounds(inst);
            var target = root.position + new Vector3(0f, 0f, -3f);
            it.position += new Vector3(target.x - b3.center.x, 0f, target.z - b3.center.z);

            foreach (var r in inst.GetComponentsInChildren<Renderer>())
                r.sharedMaterial = Mat("GenOlive");

            var b4 = GetBounds(inst);
            var beacon = body.Find("Beacon");
            if (beacon != null) beacon.position = new Vector3(b4.center.x, b4.max.y + 0.7f, b4.center.z);
            var smoke = body.Find("ExhaustSmoke");
            if (smoke != null) smoke.position = new Vector3(b4.center.x, b4.max.y + 0.3f, b4.center.z);
            var tank = root.Find("FuelTank");
            if (tank != null) tank.localPosition = new Vector3(tank.localPosition.x, tank.localPosition.y, -11f);
            var gauge = root.Find("FuelGauge");
            if (gauge != null) gauge.localPosition = new Vector3(gauge.localPosition.x, gauge.localPosition.y, -11f);

            EditorUtility.SetDirty(root.gameObject);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[CADSwap] Generator: parts={inst.GetComponentsInChildren<Renderer>().Length} scale={s:F3} bounds={b4.size}");
        }

        static void DoSwapSolar()
        {
            AssetDatabase.Refresh();
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(SolarFbxPath);
            if (fbx == null) throw new System.Exception("FBX not imported: " + SolarFbxPath);
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath);

            var root = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "SOLAR_PV_FARM");
            if (root == null) throw new System.Exception("SOLAR_PV_FARM not found");
            var tables = root.Find("PanelTables");
            var view = root.GetComponent<SolarFarmView>();

            var glass = new System.Collections.Generic.List<Renderer>();
            int placed = 0;
            foreach (Transform table in tables)
            {
                foreach (Transform ch in table.Cast<Transform>().ToList())
                    if (ch.name == "Panel" || ch.name.StartsWith("CadPanel")) Object.DestroyImmediate(ch.gameObject);

                for (int i = 0; i < 4; i++)
                {
                    var inst = Object.Instantiate(fbx);
                    inst.name = $"CadPanel_{i}";
                    var it = inst.transform;
                    it.SetParent(table, false);

                    var b0 = GetBounds(inst);
                    it.rotation = Quaternion.FromToRotation(SmallestAxis(b0.size), Vector3.up);
                    var b1 = GetBounds(inst);
                    if (b1.size.z > b1.size.x) it.Rotate(0f, 90f, 0f, Space.World);

                    var b2 = GetBounds(inst);
                    float s = 4.75f / Mathf.Max(0.001f, b2.size.x);
                    it.localScale = it.localScale * s;

                    it.rotation = Quaternion.Euler(-25f, 0f, 0f) * it.rotation;
                    it.localPosition = new Vector3(-7.125f + i * 4.75f, 2.4f, 0f);

                    foreach (var r in inst.GetComponentsInChildren<Renderer>())
                    {
                        bool isGlass = r.name.StartsWith("PanelGlass");
                        r.sharedMaterial = isGlass ? Mat("PVPanel") : Mat("PVFrame");
                        if (isGlass) glass.Add(r);
                    }
                    placed++;
                }
            }

            if (view != null)
            {
                view.panels = glass.ToArray();
                view.panelMaterial = Mat("PVPanel");
                EditorUtility.SetDirty(view);
            }
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[CADSwap] Solar: {placed} CAD panels placed, {glass.Count} glass renderers wired.");
        }

        [MenuItem("Hybrid Plant/CAD Swap/Houses", priority = 54)]
        public static void SwapHouses()
        {
            try { DoSwapHouses(); }
            catch (System.Exception e) { Debug.LogError("[CADSwap] Houses FAILED: " + e); }
        }

        static void DoSwapHouses()
        {
            AssetDatabase.Refresh();
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(HouseFbxPath);
            if (fbx == null) throw new System.Exception("FBX not imported: " + HouseFbxPath);
            var scene = EditorSceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath);

            var res = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true))
                .FirstOrDefault(t => t.name == "F1_RESIDENTIAL");
            if (res == null) throw new System.Exception("F1_RESIDENTIAL not found");
            var feeder = res.GetComponent<FeederLoadView>();
            var houseMats = new[] { "HouseA", "HouseB", "HouseC" };
            var glass = new System.Collections.Generic.List<Renderer>();
            int swapped = 0;

            for (int i = 0; i < 9; i++)
            {
                var h = res.Find("House" + i);
                if (h == null) continue;
                var old = h.Find("CadHouse");
                if (old != null) Object.DestroyImmediate(old.gameObject);
                Destroy(h.Find("Body"));
                Destroy(h.Find("Roof"));
                Destroy(h.Find("WindowBand"));
                Destroy(h.Find("Door"));

                var inst = Object.Instantiate(fbx);
                inst.name = "CadHouse";
                var it = inst.transform;
                it.SetParent(h, false);

                var b = GetBounds(inst);
                it.position += Vector3.up * (h.position.y - b.min.y);

                var wallMat = Mat(houseMats[i % 3]);
                foreach (var r in inst.GetComponentsInChildren<Renderer>())
                {
                    string mn = r.sharedMaterial != null ? r.sharedMaterial.name : "";
                    if (mn.StartsWith("Wall")) r.sharedMaterial = wallMat;
                    else if (mn.StartsWith("Roof")) r.sharedMaterial = Mat("Roof");
                    else if (mn.StartsWith("Glass")) { r.sharedMaterial = Mat("Window"); glass.Add(r); }
                    else if (mn.StartsWith("Door")) r.sharedMaterial = Mat("GenDoor");
                    else r.sharedMaterial = Mat("Concrete");
                }
                swapped++;
            }

            if (feeder != null)
            {
                var old = feeder.windows ?? new Renderer[0];
                feeder.windows = old.Where(w => w != null).Concat(glass).ToArray();
                EditorUtility.SetDirty(feeder);
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[CADSwap] Houses: {swapped} swapped, {glass.Count} window renderers wired.");
        }

        // ---------------------------------------------------------------- helpers
        static void Destroy(Transform t)
        {
            if (t != null) Object.DestroyImmediate(t.gameObject);
        }

        static string Children(Transform t) =>
            t == null ? "-" : string.Join(", ", t.Cast<Transform>().Select(c => c.name));

        static Renderer FindR(GameObject root, string prefix) =>
            root.GetComponentsInChildren<Renderer>().FirstOrDefault(r => r.name.StartsWith(prefix));

        static Transform FindT(GameObject root, string prefix) =>
            root.GetComponentsInChildren<Transform>().FirstOrDefault(r => r.name.StartsWith(prefix));

        static System.Collections.Generic.List<Renderer> FindAll(GameObject root, string prefix) =>
            root.GetComponentsInChildren<Renderer>().Where(r => r.name.StartsWith(prefix)).ToList();

        static Vector3 HubCenter(GameObject root)
        {
            var hubs = FindAll(root, "Turbine Hub");
            if (hubs.Count == 0) return Vector3.zero;
            var c = Vector3.zero;
            foreach (var h in hubs) c += h.bounds.center;
            return c / hubs.Count;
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

        static float MinY(GameObject root)
        {
            float m = float.MaxValue;
            foreach (var r in root.GetComponentsInChildren<Renderer>())
                m = Mathf.Min(m, r.bounds.min.y);
            return m;
        }

        static Material Mat(string name) =>
            AssetDatabase.LoadAssetAtPath<Material>($"Assets/HybridPlant/Materials/{name}.mat");

        static Material PickMaterial(string n)
        {
            if (n.Contains("Nacelle")) return Mat("Nacelle");
            if (n.Contains("Blade") || n.Contains("Hub") || n.Contains("Mast")) return Mat("TurbineWhite");
            if (n.Contains("Shaft") || n.Contains("BEARING") || n.Contains("SCREW") || n.Contains("RETAINING")) return Mat("Steel");
            if (n.Contains("Base")) return Mat("Concrete");
            return Mat("TurbineWhite");
        }
    }
}
