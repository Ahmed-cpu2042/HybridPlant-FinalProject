using System.Collections.Generic;
using System.IO;
using HybridPlant.Mqtt;
using HybridPlant.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// ============================================================================
//  Menu:  Hybrid Plant > Build Scene
//  Procedurally builds the complete Hybrid Power Plant Digital Twin scene:
//  Solar PV farm, 3 wind turbines, backup genset, BESS, substation & busbar,
//  3 load feeders (residential / industrial / hospital), energy-flow cables,
//  sky/weather, post-processing, camera rig, SCADA controller, MQTT and HUD.
// ============================================================================
namespace HybridPlant.EditorTools
{
    public static class HybridPlantBuilder
    {
        const string Root = "Assets/HybridPlant";
        const string MatDir = Root + "/Materials";
        const string TexDir = Root + "/Textures";
        const string SceneDir = Root + "/Scenes";
        const string ScenePath = SceneDir + "/HybridPlant.unity";

        static readonly Dictionary<string, Material> Mats = new Dictionary<string, Material>();
        static Shader _lit, _unlit, _particles;

        // hill under the wind farm
        static readonly Vector3 HillCenter = new Vector3(0f, -8f, 150f);
        const float HillRx = 140f, HillRz = 55f, HillH = 15f;

        [MenuItem("Hybrid Plant/Build Scene", priority = 0)]
        public static void BuildScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Directory.CreateDirectory(MatDir);
            Directory.CreateDirectory(TexDir);
            Directory.CreateDirectory(SceneDir);
            Mats.Clear();
            _lit = Shader.Find("Universal Render Pipeline/Lit");
            _unlit = Shader.Find("Universal Render Pipeline/Unlit");
            _particles = Shader.Find("Universal Render Pipeline/Particles/Unlit");

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            CreateTextures();
            CreateMaterials();

            var env = BuildEnvironment();
            var site = new GameObject("SITE").transform;
            BuildGround(site);
            var solar = BuildSolar(site);
            var turbines = BuildWind(site);
            BuildGenerator(site);
            BuildBess(site);
            BuildSubstation(site);
            BuildLoads(site);
            BuildDecor(site);
            BuildFlows(site);
            BuildLabelsAndFocus(site);
            BuildTwin(env);

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.52f, 0.64f, 0.82f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.48f, 0.5f);
            RenderSettings.ambientGroundColor = new Color(0.25f, 0.24f, 0.2f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = 0.0011f;
            RenderSettings.fogColor = new Color(0.68f, 0.76f, 0.86f);

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urp.shadowDistance = 450f;
                EditorUtility.SetDirty(urp);
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.RemoveAll(s => s.path == ScenePath);
            list.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
            AssetDatabase.SaveAssets();
            Debug.Log("[HybridPlant] Scene built and saved to " + ScenePath + " - press Play.");
        }

        // =====================================================================
        //  ASSETS
        // =====================================================================
        static void CreateTextures()
        {
            // PV cells
            var pv = new Texture2D(256, 128, TextureFormat.RGBA32, true);
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 256; x++)
                {
                    bool line = (x % 32) < 2 || (y % 32) < 2;
                    bool busbar = (x % 32) == 11 || (x % 32) == 21;
                    float n = Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.06f;
                    Color c = line ? new Color(0.78f, 0.8f, 0.84f) : busbar ? new Color(0.35f, 0.4f, 0.5f) : new Color(0.06f + n, 0.1f + n, 0.24f + n);
                    pv.SetPixel(x, y, c);
                }
            SaveTex(pv, "PVCells.png", false);

            // grass noise
            var g = new Texture2D(256, 256, TextureFormat.RGBA32, true);
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                {
                    float n = Mathf.PerlinNoise(x * 0.04f, y * 0.04f) * 0.6f + Mathf.PerlinNoise(x * 0.2f, y * 0.2f) * 0.4f;
                    g.SetPixel(x, y, Color.Lerp(new Color(0.75f, 0.78f, 0.62f), new Color(1.1f, 1.05f, 0.85f), n));
                }
            SaveTex(g, "GroundNoise.png", false);

            // soft particle
            var p = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), new Vector2(31.5f, 31.5f)) / 32f;
                    float a = Mathf.Clamp01(1f - d);
                    p.SetPixel(x, y, new Color(1, 1, 1, a * a));
                }
            SaveTex(p, "SoftParticle.png", true);
        }

        static void SaveTex(Texture2D t, string file, bool alpha)
        {
            t.Apply();
            string path = TexDir + "/" + file;
            File.WriteAllBytes(path, t.EncodeToPNG());
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = alpha ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            imp.alphaIsTransparency = alpha;
            imp.mipmapEnabled = true;
            imp.SaveAndReimport();
        }

        static Texture2D Tex(string file) => AssetDatabase.LoadAssetAtPath<Texture2D>(TexDir + "/" + file);

        static Material Lit(string name, Color c, float metallic = 0f, float smooth = 0.3f, Texture2D tex = null, Vector2? tiling = null, bool emissive = false)
        {
            var m = new Material(_lit) { name = name };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smooth);
            if (tex != null)
            {
                m.SetTexture("_BaseMap", tex);
                m.mainTexture = tex;
                if (tiling.HasValue) { m.SetTextureScale("_BaseMap", tiling.Value); m.mainTextureScale = tiling.Value; }
            }
            if (emissive)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", Color.black);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
            return Save(m);
        }

        static Material Unlit(string name, Color c)
        {
            var m = new Material(_unlit) { name = name };
            m.SetColor("_BaseColor", c);
            return Save(m);
        }

        static Material Particle(string name, Color c)
        {
            var m = new Material(_particles) { name = name };
            m.SetColor("_BaseColor", c);
            m.SetTexture("_BaseMap", Tex("SoftParticle.png"));
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)RenderQueue.Transparent;
            return Save(m);
        }

        static Material Save(Material m)
        {
            string path = $"{MatDir}/{m.name}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                existing.shader = m.shader;
                existing.CopyPropertiesFromMaterial(m);
                existing.shaderKeywords = m.shaderKeywords;
                existing.renderQueue = m.renderQueue;
                EditorUtility.SetDirty(existing);
                Mats[m.name] = existing;
                return existing;
            }
            AssetDatabase.CreateAsset(m, path);
            Mats[m.name] = m;
            return m;
        }

        static Material M(string name) => Mats[name];

        static void CreateMaterials()
        {
            Lit("Grass", new Color(0.30f, 0.40f, 0.20f), 0f, 0.12f, Tex("GroundNoise.png"), new Vector2(200, 200));
            Lit("Hill", new Color(0.33f, 0.42f, 0.22f), 0f, 0.1f, Tex("GroundNoise.png"), new Vector2(12, 6));
            Lit("Gravel", new Color(0.46f, 0.44f, 0.41f), 0f, 0.15f, Tex("GroundNoise.png"), new Vector2(10, 10));
            Lit("Asphalt", new Color(0.16f, 0.17f, 0.18f), 0f, 0.25f);
            Lit("Concrete", new Color(0.62f, 0.62f, 0.6f), 0f, 0.2f);
            Lit("Steel", new Color(0.62f, 0.64f, 0.66f), 0.85f, 0.55f);
            Lit("DarkSteel", new Color(0.2f, 0.22f, 0.24f), 0.7f, 0.45f);
            Lit("TurbineWhite", new Color(0.92f, 0.93f, 0.94f), 0.1f, 0.6f);
            Lit("Nacelle", new Color(0.9f, 0.91f, 0.92f), 0.15f, 0.6f, null, null, true);
            Lit("PVPanel", new Color(1f, 1f, 1f), 0.7f, 0.92f, Tex("PVCells.png"), new Vector2(6, 2), true);
            Lit("PVFrame", new Color(0.75f, 0.77f, 0.8f), 0.9f, 0.6f);
            Lit("InverterWhite", new Color(0.88f, 0.9f, 0.9f), 0.2f, 0.45f, null, null, true);
            Lit("TransformerGrey", new Color(0.36f, 0.42f, 0.4f), 0.55f, 0.45f, null, null, true);
            Lit("Bushing", new Color(0.45f, 0.22f, 0.12f), 0.1f, 0.8f);
            Lit("GenOlive", new Color(0.32f, 0.38f, 0.24f), 0.4f, 0.4f);
            Lit("GenDoor", new Color(0.26f, 0.3f, 0.2f), 0.4f, 0.4f);
            Lit("Exhaust", new Color(0.25f, 0.24f, 0.23f), 0.8f, 0.4f, null, null, true);
            Lit("FuelTank", new Color(0.78f, 0.76f, 0.7f), 0.6f, 0.5f);
            Lit("Container", new Color(0.93f, 0.94f, 0.95f), 0.3f, 0.45f, null, null, true);
            Lit("Lamp", new Color(0.3f, 0.3f, 0.3f), 0f, 0.8f, null, null, true);
            Lit("Window", new Color(0.12f, 0.14f, 0.18f), 0.3f, 0.9f, null, null, true);
            Lit("Roof", new Color(0.55f, 0.24f, 0.16f), 0f, 0.3f);
            Lit("RoofGrey", new Color(0.3f, 0.32f, 0.34f), 0.4f, 0.4f);
            Lit("HouseA", new Color(0.92f, 0.86f, 0.72f), 0f, 0.2f);
            Lit("HouseB", new Color(0.82f, 0.88f, 0.92f), 0f, 0.2f);
            Lit("HouseC", new Color(0.95f, 0.78f, 0.7f), 0f, 0.2f);
            Lit("Factory", new Color(0.7f, 0.72f, 0.74f), 0.3f, 0.35f);
            Lit("Hospital", new Color(0.95f, 0.96f, 0.97f), 0.05f, 0.4f);
            Lit("RedCross", new Color(0.9f, 0.1f, 0.1f), 0f, 0.4f, null, null, true);
            Lit("Trunk", new Color(0.35f, 0.25f, 0.16f), 0f, 0.2f);
            Lit("LeavesA", new Color(0.2f, 0.42f, 0.18f), 0f, 0.15f);
            Lit("LeavesB", new Color(0.28f, 0.48f, 0.16f), 0f, 0.15f);
            Lit("Cloud", new Color(0.9f, 0.91f, 0.93f), 0f, 0.05f);
            Lit("Glass", new Color(0.15f, 0.3f, 0.38f), 0.6f, 0.95f, null, null, true);
            Lit("Pole", new Color(0.45f, 0.36f, 0.26f), 0f, 0.2f);
            Unlit("FlowLine", new Color(0.2f, 0.2f, 0.2f));
            Unlit("FlowPulse", Color.white);
            Unlit("GaugeBack", new Color(0.05f, 0.06f, 0.08f));
            Particle("Smoke", new Color(0.55f, 0.55f, 0.58f, 0.45f));
            Particle("Rain", new Color(0.7f, 0.78f, 0.9f, 0.35f));

            var sky = new Material(Shader.Find("Skybox/Procedural")) { name = "PlantSky" };
            sky.SetFloat("_SunSize", 0.035f);
            sky.SetFloat("_AtmosphereThickness", 1.0f);
            sky.SetFloat("_Exposure", 1.2f);
            sky.SetColor("_GroundColor", new Color(0.42f, 0.47f, 0.42f));
            Save(sky);
        }

        // =====================================================================
        //  PRIMITIVE HELPERS
        // =====================================================================
        static GameObject Prim(PrimitiveType t, string name, Transform parent, Vector3 localPos, Vector3 scale, string mat,
                               Vector3? euler = null, bool keepCollider = false)
        {
            var go = GameObject.CreatePrimitive(t);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            if (euler.HasValue) go.transform.localRotation = Quaternion.Euler(euler.Value);
            if (mat != null) go.GetComponent<Renderer>().sharedMaterial = M(mat);
            if (!keepCollider) Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 size, string mat, Vector3? euler = null, bool collider = false)
            => Prim(PrimitiveType.Cube, name, parent, pos, size, mat, euler, collider);

        /// <summary>Cylinder primitive: height = 2 * scale.y</summary>
        static GameObject Cyl(string name, Transform parent, Vector3 pos, float diameter, float height, string mat, Vector3? euler = null, bool collider = false)
            => Prim(PrimitiveType.Cylinder, name, parent, pos, new Vector3(diameter, height * 0.5f, diameter), mat, euler, collider);

        static GameObject Ball(string name, Transform parent, Vector3 pos, float d, string mat, bool collider = false)
            => Prim(PrimitiveType.Sphere, name, parent, pos, Vector3.one * d, mat, null, collider);

        static Transform Group(string name, Transform parent, Vector3 pos = default)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            return go.transform;
        }

        static float HillY(float x, float z)
        {
            float u = x / HillRx, v = (z - HillCenter.z) / HillRz;
            float k = 1f - u * u - v * v;
            return k > 0f ? Mathf.Max(0f, HillCenter.y + HillH * Mathf.Sqrt(k)) : 0f;
        }

        // =====================================================================
        //  ENVIRONMENT
        // =====================================================================
        static EnvironmentController BuildEnvironment()
        {
            var envT = new GameObject("ENVIRONMENT").transform;
            var sunGo = new GameObject("Sun");
            sunGo.transform.SetParent(envT);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.5f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sunGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var moonGo = new GameObject("Moon");
            moonGo.transform.SetParent(envT);
            var moon = moonGo.AddComponent<Light>();
            moon.type = LightType.Directional;
            moon.color = new Color(0.55f, 0.65f, 1f);
            moon.intensity = 0f;
            moon.shadows = LightShadows.None;

            RenderSettings.skybox = M("PlantSky");
            RenderSettings.sun = sun;

            // post-processing volume
            string profPath = Root + "/PlantVolumeProfile.asset";
            AssetDatabase.DeleteAsset(profPath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profPath);
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.Override(1.0f);
            bloom.intensity.Override(0.9f);
            bloom.scatter.Override(0.65f);
            var tm = profile.Add<Tonemapping>(true);
            tm.mode.Override(TonemappingMode.ACES);
            var vig = profile.Add<Vignette>(true);
            vig.intensity.Override(0.22f);
            var ca = profile.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0.15f);
            ca.contrast.Override(12f);
            ca.saturation.Override(4f);
            foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
            EditorUtility.SetDirty(profile);
            var volGo = new GameObject("PostProcess Volume");
            volGo.transform.SetParent(envT);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = profile;

            // clouds
            var clouds = Group("Clouds", envT);
            var cloudRenderers = new List<Renderer>();
            var rnd = new System.Random(7);
            for (int i = 0; i < 16; i++)
            {
                var c = Group("Cloud" + i, clouds, new Vector3(rnd.Next(-380, 380), 115 + rnd.Next(0, 40), rnd.Next(-380, 380)));
                int parts = 3 + rnd.Next(0, 3);
                for (int k = 0; k < parts; k++)
                {
                    var s = Prim(PrimitiveType.Sphere, "Puff", c, new Vector3(rnd.Next(-30, 30), rnd.Next(-3, 5), rnd.Next(-18, 18)),
                        new Vector3(40 + rnd.Next(0, 35), 12 + rnd.Next(0, 8), 26 + rnd.Next(0, 20)), "Cloud");
                    var r = s.GetComponent<Renderer>();
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    cloudRenderers.Add(r);
                }
            }
            clouds.gameObject.SetActive(false);

            // rain
            var rainGo = new GameObject("Rain");
            rainGo.transform.SetParent(envT);
            rainGo.transform.position = new Vector3(0, 110, 0);
            var rain = rainGo.AddComponent<ParticleSystem>();
            var main = rain.main;
            main.startLifetime = 2.4f;
            main.startSpeed = 55f;
            main.startSize = 0.18f;
            main.maxParticles = 8000;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new Color(0.75f, 0.82f, 0.95f, 0.4f);
            var shape = rain.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(520, 1, 520);
            shape.rotation = new Vector3(90, 0, 0);
            var em = rain.emission;
            em.rateOverTime = 0f;
            var pr = rainGo.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Stretch;
            pr.lengthScale = 6f;
            pr.sharedMaterial = M("Rain");

            var ec = envT.gameObject.AddComponent<EnvironmentController>();
            ec.sun = sun;
            ec.moon = moon;
            ec.cloudLayer = clouds;
            ec.cloudRenderers = cloudRenderers.ToArray();
            ec.rain = rain;
            return ec;
        }

        static void BuildGround(Transform site)
        {
            var g = Group("Ground", site);
            Prim(PrimitiveType.Plane, "Terrain", g, Vector3.zero, new Vector3(300, 1, 300), "Grass");
            var hill = Prim(PrimitiveType.Sphere, "WindHill", g, HillCenter, new Vector3(HillRx * 2f, HillH * 2f, HillRz * 2f), "Hill");
            hill.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            // plant yard and roads
            Box("PlantYard", g, new Vector3(5f, 0.04f, -5f), new Vector3(150f, 0.08f, 80f), "Gravel");
            Box("SolarYard", g, new Vector3(-115f, 0.03f, 0f), new Vector3(125f, 0.06f, 112f), "Gravel");
            Box("Road_Main", g, new Vector3(0f, 0.07f, -60f), new Vector3(9f, 0.06f, 70f), "Asphalt");
            Box("Road_Ring", g, new Vector3(0f, 0.07f, -92f), new Vector3(240f, 0.06f, 9f), "Asphalt");
            Box("Road_East", g, new Vector3(38f, 0.08f, -10f), new Vector3(8f, 0.06f, 50f), "Asphalt");
            Box("Road_West", g, new Vector3(-45f, 0.08f, -35f), new Vector3(8f, 0.06f, 40f), "Asphalt");
            Box("Road_Wind", g, new Vector3(0f, 0.08f, 55f), new Vector3(7f, 0.06f, 70f), "Asphalt");
        }

        // =====================================================================
        //  SOLAR PV FARM
        // =====================================================================
        static SolarFarmView BuildSolar(Transform site)
        {
            var root = Group("SOLAR_PV_FARM", site);
            var ct = root.gameObject.AddComponent<ClickTarget>();
            ct.focusKey = PlantIds.SOLAR;
            var panels = new List<Renderer>();
            var tables = Group("PanelTables", root);
            for (int r = 0; r < 8; r++)
            {
                float z = -42f + r * 12f;
                for (int j = 0; j < 5; j++)
                {
                    float x = -168f + j * 22f + 9.5f;
                    var t = Group($"Table_{r}_{j}", tables, new Vector3(x, 0, z));
                    var panel = Box("Panel", t, new Vector3(0, 2.4f, 0), new Vector3(19f, 0.14f, 5.2f), "PVPanel", new Vector3(-25f, 0, 0), true);
                    panels.Add(panel.GetComponent<Renderer>());
                    Box("Rail", t, new Vector3(0, 2.25f, 0), new Vector3(19.2f, 0.12f, 0.2f), "PVFrame", new Vector3(-25f, 0, 0));
                    for (int k = -1; k <= 1; k++)
                    {
                        Cyl("PostFront", t, new Vector3(k * 7.5f, 0.75f, -1.6f), 0.18f, 1.5f, "Steel");
                        Cyl("PostBack", t, new Vector3(k * 7.5f, 1.35f, 1.6f), 0.18f, 2.7f, "Steel");
                    }
                }
            }
            // central inverter station
            var inv = Group("InverterStation", root, new Vector3(-52, 0, 0));
            var body = Box("InverterBody", inv, new Vector3(0, 1.7f, 0), new Vector3(3.2f, 3.2f, 6.5f), "InverterWhite", null, true);
            Box("InverterPad", inv, new Vector3(0, 0.1f, 0), new Vector3(4.5f, 0.2f, 8f), "Concrete");
            Box("Vent", inv, new Vector3(-1.62f, 1.9f, 0), new Vector3(0.05f, 1.4f, 4.5f), "DarkSteel");
            var lamp = Ball("StatusLamp", inv, new Vector3(0, 3.7f, -2.6f), 0.6f, "Lamp");
            // pyranometer mast
            var met = Group("PyranometerMast", root, new Vector3(-58, 0, -48));
            Cyl("Mast", met, new Vector3(0, 3, 0), 0.15f, 6f, "Steel");
            Box("Sensor", met, new Vector3(0, 6.1f, 0), new Vector3(0.6f, 0.2f, 0.6f), "InverterWhite");
            // fence
            Fence(root, new Vector2(-176, -52), new Vector2(-58, 52), 2f);

            var v = root.gameObject.AddComponent<SolarFarmView>();
            v.panels = panels.ToArray();
            v.panelMaterial = M("PVPanel");
            v.inverterLamp = lamp.GetComponent<Renderer>();
            v.inverterBody = body.GetComponent<Renderer>();
            return v;
        }

        static void Fence(Transform parent, Vector2 min, Vector2 max, float h)
        {
            var f = Group("Fence", parent);
            float cx = (min.x + max.x) * 0.5f, cz = (min.y + max.y) * 0.5f;
            float w = max.x - min.x, d = max.y - min.y;
            Box("N", f, new Vector3(cx, h * 0.5f, max.y), new Vector3(w, h, 0.08f), "Steel");
            Box("S", f, new Vector3(cx, h * 0.5f, min.y), new Vector3(w, h, 0.08f), "Steel");
            Box("E", f, new Vector3(max.x, h * 0.5f, cz), new Vector3(0.08f, h, d), "Steel");
            Box("W", f, new Vector3(min.x, h * 0.5f, cz), new Vector3(0.08f, h, d), "Steel");
            for (float x = min.x; x <= max.x + 0.1f; x += 10f)
            {
                Cyl("P", f, new Vector3(x, h * 0.55f, min.y), 0.15f, h * 1.1f, "DarkSteel");
                Cyl("P", f, new Vector3(x, h * 0.55f, max.y), 0.15f, h * 1.1f, "DarkSteel");
            }
        }

        // =====================================================================
        //  WIND FARM
        // =====================================================================
        static readonly Vector3[] TurbinePos = { new Vector3(-75, 0, 145), new Vector3(0, 0, 162), new Vector3(75, 0, 145) };

        static List<WindTurbineView> BuildWind(Transform site)
        {
            var root = Group("WIND_FARM", site);
            var list = new List<WindTurbineView>();
            for (int i = 0; i < 3; i++)
            {
                var p = TurbinePos[i];
                p.y = HillY(p.x, p.z);
                var t = Group($"WT-{i + 1}", root, p);
                var ct = t.gameObject.AddComponent<ClickTarget>();
                ct.focusKey = $"WT-{i + 1}";
                Cyl("Foundation", t, new Vector3(0, 0.4f, 0), 9f, 0.8f, "Concrete");
                Cyl("TowerBase", t, new Vector3(0, 15f, 0), 4.2f, 30f, "TurbineWhite", null, true);
                Cyl("TowerTop", t, new Vector3(0, 44f, 0), 3.2f, 28f, "TurbineWhite", null, true);
                Box("Door", t, new Vector3(0, 1.8f, -2.05f), new Vector3(1.1f, 2.2f, 0.1f), "DarkSteel");
                Box("PadTransformer", t, new Vector3(6, 1.2f, -2), new Vector3(2.6f, 2.4f, 2.2f), "TransformerGrey");

                var yaw = Group("Yaw", t, new Vector3(0, 58.5f, 0));
                var body = Group("NacelleBody", yaw);
                var nac = Box("Nacelle", body, new Vector3(0, 0.8f, -2.5f), new Vector3(4.2f, 4.2f, 11f), "Nacelle", null, true);
                Box("Cooler", body, new Vector3(0, 3.1f, -6.5f), new Vector3(2.4f, 0.4f, 1.6f), "DarkSteel");
                var beacon = Ball("Beacon", body, new Vector3(0, 3.4f, -7.2f), 0.9f, "Lamp");
                var rotor = Group("Rotor", body, new Vector3(0, 0.8f, 3.4f));
                Prim(PrimitiveType.Sphere, "Spinner", rotor, new Vector3(0, 0, 0.8f), new Vector3(3.4f, 3.4f, 4.6f), "TurbineWhite");
                var pivots = new Transform[3];
                for (int b = 0; b < 3; b++)
                {
                    var pv = Group("BladePivot" + b, rotor);
                    pv.localRotation = Quaternion.Euler(0, 0, b * 120f);
                    Box("BladeRoot", pv, new Vector3(0, 5.5f, 0), new Vector3(2.3f, 8f, 0.55f), "TurbineWhite");
                    Box("BladeMid", pv, new Vector3(0, 14f, 0), new Vector3(1.7f, 9f, 0.38f), "TurbineWhite");
                    Box("BladeTip", pv, new Vector3(0, 22.5f, 0), new Vector3(1.0f, 8f, 0.25f), "TurbineWhite");
                    Box("TipMark", pv, new Vector3(0, 25.6f, 0), new Vector3(1.02f, 1.6f, 0.27f), "RedCross");
                    pivots[b] = pv;
                }
                yaw.rotation = Quaternion.Euler(0, 300f, 0);

                var v = t.gameObject.AddComponent<WindTurbineView>();
                v.turbineIndex = i;
                v.yawPivot = yaw;
                v.rotor = rotor;
                v.bladePivots = pivots;
                v.nacelleBody = body;
                v.beacon = beacon.GetComponent<Renderer>();
                v.nacelleRenderer = nac.GetComponent<Renderer>();
                list.Add(v);
            }
            // collector kiosk
            var kiosk = Group("WindCollectorKiosk", root, new Vector3(0, 0, 92));
            Box("Kiosk", kiosk, new Vector3(0, 1.6f, 0), new Vector3(4, 3.2f, 3), "TransformerGrey");
            // met mast
            Cyl("MetMast", root, new Vector3(30, HillY(30, 120) + 20, 120), 0.3f, 40f, "Steel");
            return list;
        }

        // =====================================================================
        //  GENERATOR
        // =====================================================================
        static void BuildGenerator(Transform site)
        {
            var root = Group("BACKUP_GENERATOR", site, new Vector3(55, 0, -30));
            var ct = root.gameObject.AddComponent<ClickTarget>();
            ct.focusKey = PlantIds.GEN;
            Box("Pad", root, new Vector3(0, 0.15f, -3), new Vector3(20, 0.3f, 18), "Concrete");
            var body = Group("Body", root);
            Box("Skid", body, new Vector3(0, 0.5f, 0), new Vector3(15, 0.4f, 5.6f), "DarkSteel");
            Box("Enclosure", body, new Vector3(0, 3f, 0), new Vector3(14, 4.6f, 5), "GenOlive", null, true);
            for (int i = -1; i <= 1; i++)
            {
                Box("DoorS", body, new Vector3(i * 4f, 2.8f, -2.53f), new Vector3(2.8f, 3.4f, 0.08f), "GenDoor");
                Box("DoorN", body, new Vector3(i * 4f, 2.8f, 2.53f), new Vector3(2.8f, 3.4f, 0.08f), "GenDoor");
            }
            Box("Radiator", body, new Vector3(-7.5f, 3f, 0), new Vector3(1.2f, 4.2f, 4.6f), "DarkSteel");
            var fan = Cyl("RadiatorFan", body, new Vector3(-8.15f, 3f, 0), 3.4f, 0.1f, "Steel", new Vector3(0, 0, 90));
            var sp = fan.AddComponent<Spinner>();
            sp.axis = Vector3.up;
            sp.degreesPerSecond = 720f;
            Cyl("Silencer", body, new Vector3(4.5f, 5.9f, 1f), 1.5f, 3.5f, "Exhaust", new Vector3(0, 0, 90));
            Cyl("Stack", body, new Vector3(5.8f, 8.3f, 1f), 0.9f, 5f, "Exhaust");
            var tip = Cyl("StackTip", body, new Vector3(5.8f, 10.9f, 1f), 1.05f, 0.3f, "Exhaust");
            var beacon = Ball("Beacon", body, new Vector3(-4f, 5.6f, 0), 0.75f, "Lamp");

            // fuel tank + gauge
            var tank = Group("FuelTank", root, new Vector3(0, 0, -9));
            Cyl("Tank", tank, new Vector3(0, 2.3f, 0), 3.2f, 10f, "FuelTank", new Vector3(0, 0, 90), true);
            Box("SaddleA", tank, new Vector3(-3, 0.6f, 0), new Vector3(0.6f, 1.2f, 2.8f), "DarkSteel");
            Box("SaddleB", tank, new Vector3(3, 0.6f, 0), new Vector3(0.6f, 1.2f, 2.8f), "DarkSteel");
            var gauge = Group("FuelGauge", root, new Vector3(7.5f, 0, -9));
            Box("Back", gauge, new Vector3(0, 3.2f, 0.15f), new Vector3(1.2f, 6.2f, 0.25f), "GaugeBack");
            var fillPivot = Group("FillPivot", gauge, new Vector3(0, 0.3f, -0.05f));
            var fill = Box("Fill", fillPivot, new Vector3(0, 2.8f, 0), new Vector3(0.8f, 5.6f, 0.25f), "Lamp");

            // smoke
            var smokeGo = new GameObject("ExhaustSmoke");
            smokeGo.transform.SetParent(body, false);
            smokeGo.transform.localPosition = new Vector3(5.8f, 11.2f, 1f);
            smokeGo.transform.localRotation = Quaternion.Euler(-90, 0, 0);
            var ps = smokeGo.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.startLifetime = 5f;
            main.startSpeed = 3.5f;
            main.startSize = new ParticleSystem.MinMaxCurve(1.2f, 2.4f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 400;
            main.startColor = new Color(0.55f, 0.55f, 0.58f, 0.45f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 8f;
            shape.radius = 0.3f;
            var em = ps.emission;
            em.rateOverTime = 0f;
            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.6f, 1, 3.2f));
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                         new[] { new GradientAlphaKey(0.9f, 0), new GradientAlphaKey(0f, 1) });
            col.color = grad;
            var force = ps.forceOverLifetime;
            force.enabled = true;
            force.x = new ParticleSystem.MinMaxCurve(1.2f);
            smokeGo.GetComponent<ParticleSystemRenderer>().sharedMaterial = M("Smoke");

            var v = root.gameObject.AddComponent<GeneratorView>();
            v.beacon = beacon.GetComponent<Renderer>();
            v.smoke = ps;
            v.body = body;
            v.fuelGaugeFill = fillPivot;
            v.fuelGaugeRenderer = fill.GetComponent<Renderer>();
            v.stackTip = tip.GetComponent<Renderer>();
            v.radiatorFan = sp;
        }

        // =====================================================================
        //  BESS
        // =====================================================================
        static void BuildBess(Transform site)
        {
            var root = Group("BESS_BATTERY", site, new Vector3(55, 0, 0));
            var ct = root.gameObject.AddComponent<ClickTarget>();
            ct.focusKey = PlantIds.BESS;
            Box("Pad", root, new Vector3(0, 0.15f, 13), new Vector3(17, 0.3f, 32), "Concrete");
            var leds = new List<Renderer>();
            var containers = new List<Renderer>();
            var fans = new List<Spinner>();
            for (int k = 0; k < 4; k++)
            {
                float z = 3f + k * 6.8f;
                var c = Box($"Container{k + 1}", root, new Vector3(0, 1.85f, z), new Vector3(12, 3f, 2.6f), "Container", null, true);
                containers.Add(c.GetComponent<Renderer>());
                leds.Add(Box("LED_S", root, new Vector3(0, 3.0f, z - 1.33f), new Vector3(10.5f, 0.2f, 0.06f), "Lamp").GetComponent<Renderer>());
                leds.Add(Box("LED_N", root, new Vector3(0, 3.0f, z + 1.33f), new Vector3(10.5f, 0.2f, 0.06f), "Lamp").GetComponent<Renderer>());
                for (int d = -2; d <= 2; d++)
                    Box("Door", root, new Vector3(d * 2.2f, 1.75f, z - 1.32f), new Vector3(1.5f, 2.3f, 0.05f), "Steel");
                foreach (var hx in new[] { -3.5f, 3.5f })
                {
                    Box("HVAC", root, new Vector3(hx, 3.8f, z), new Vector3(1.8f, 0.9f, 1.6f), "Steel");
                    var fan = Cyl("HVACFan", root, new Vector3(hx, 4.27f, z), 1.2f, 0.05f, "DarkSteel");
                    var s = fan.AddComponent<Spinner>();
                    s.degreesPerSecond = 540f;
                    fans.Add(s);
                }
            }
            // SoC gauge tower
            var tower = Group("SoCTower", root, new Vector3(9.5f, 0, -1.5f));
            Box("Back", tower, new Vector3(0, 6.3f, 0.2f), new Vector3(2.4f, 12.2f, 0.3f), "GaugeBack");
            Box("Cap", tower, new Vector3(0, 12.5f, 0.1f), new Vector3(2.6f, 0.3f, 0.6f), "DarkSteel");
            var pivot = Group("FillPivot", tower, new Vector3(0, 0.4f, -0.05f));
            var fill = Box("Fill", pivot, new Vector3(0, 5.8f, 0), new Vector3(1.8f, 11.6f, 0.3f), "Lamp");
            for (int i = 1; i < 10; i++)
                Box("Tick", tower, new Vector3(-1.05f, 0.4f + i * 1.16f, -0.12f), new Vector3(0.4f, 0.06f, 0.05f), "Steel");

            var v = root.gameObject.AddComponent<BatteryView>();
            v.socFill = pivot;
            v.socFillRenderer = fill.GetComponent<Renderer>();
            v.ledStrips = leds.ToArray();
            v.containers = containers.ToArray();
            v.hvacFans = fans.ToArray();
        }

        // =====================================================================
        //  SUBSTATION
        // =====================================================================
        static void BuildSubstation(Transform site)
        {
            var root = Group("SUBSTATION", site);
            Box("Pad", root, new Vector3(0, 0.1f, -5), new Vector3(56, 0.2f, 46), "Gravel");
            Fence(root, new Vector2(-28, -28), new Vector2(28, 18), 2.2f);

            // main busbar gantry (0.69 kV collection bus)
            var bus = Group("MainBusbar", root);
            foreach (var x in new[] { -24f, -12f, 0f, 12f, 24f })
            {
                Box("Post", bus, new Vector3(x, 5f, 6f), new Vector3(0.45f, 10f, 0.45f), "Steel");
                Box("Brace", bus, new Vector3(x, 5f, 6f), new Vector3(0.12f, 9f, 1.6f), "Steel");
            }
            Box("Beam", bus, new Vector3(0, 10.2f, 6f), new Vector3(49, 0.45f, 0.5f), "Steel");
            var busbars = new List<Renderer>();
            foreach (var z in new[] { 5.3f, 6f, 6.7f })
                busbars.Add(Cyl("Phase", bus, new Vector3(0, 9f, z), 0.22f, 48f, "Lamp", new Vector3(0, 0, 90)).GetComponent<Renderer>());

            Breaker(root, PlantIds.CB_PV, new Vector3(-18, 0, 12));
            Breaker(root, PlantIds.CB_WIND, new Vector3(-6, 0, 12));
            Breaker(root, PlantIds.CB_GEN, new Vector3(6, 0, 12));
            Breaker(root, PlantIds.CB_BESS, new Vector3(18, 0, 12));
            Breaker(root, PlantIds.CB_TR, new Vector3(0, 0, 0.5f));

            // main transformer
            var tr = Group("MainTransformer", root, new Vector3(0, 0, -9));
            var ct = tr.gameObject.AddComponent<ClickTarget>();
            ct.focusKey = PlantIds.SUB;
            Box("Plinth", tr, new Vector3(0, 0.25f, 0), new Vector3(8.5f, 0.5f, 6), "Concrete");
            var body = Box("Tank", tr, new Vector3(0, 3f, 0), new Vector3(6.5f, 5f, 4.4f), "TransformerGrey", null, true);
            var fans = new List<Spinner>();
            foreach (var side in new[] { -1f, 1f })
            {
                for (int i = 0; i < 8; i++)
                    Box("Fin", tr, new Vector3(side * 4.1f, 3f, -1.75f + i * 0.5f), new Vector3(1.5f, 4f, 0.1f), "TransformerGrey");
                foreach (var fz in new[] { -1f, 1f })
                {
                    var f = Cyl("CoolingFan", tr, new Vector3(side * 5.05f, 2.6f, fz), 1.5f, 0.08f, "DarkSteel", new Vector3(0, 0, 90));
                    var s = f.AddComponent<Spinner>();
                    s.degreesPerSecond = 900f;
                    fans.Add(s);
                }
            }
            for (int i = -1; i <= 1; i++)
            {
                Cyl("HVBushing", tr, new Vector3(i * 1.6f, 6.4f, 1.2f), 0.45f, 1.8f, "Bushing");
                Cyl("LVBushing", tr, new Vector3(i * 1.4f, 6.0f, -1.1f), 0.35f, 1.0f, "Bushing");
            }
            Cyl("Conservator", tr, new Vector3(-0.2f, 7.6f, 0.1f), 1.1f, 4.6f, "TransformerGrey", new Vector3(0, 0, 90));
            Box("ConsSupport", tr, new Vector3(-2f, 6.4f, 0.1f), new Vector3(0.3f, 1.6f, 0.3f), "Steel");

            // feeder (11 kV) bus
            var fbus = Group("FeederBus", root);
            foreach (var x in new[] { -16f, 0f, 16f })
                Box("Post", fbus, new Vector3(x, 4.5f, -18f), new Vector3(0.4f, 9f, 0.4f), "Steel");
            Box("Beam", fbus, new Vector3(0, 9.1f, -18f), new Vector3(33, 0.4f, 0.45f), "Steel");
            var fbars = new List<Renderer>();
            foreach (var z in new[] { -18.6f, -18f, -17.4f })
                fbars.Add(Cyl("Phase", fbus, new Vector3(0, 8f, z), 0.2f, 32f, "Lamp", new Vector3(0, 0, 90)).GetComponent<Renderer>());
            Breaker(root, PlantIds.CB_F1, new Vector3(-12, 0, -22));
            Breaker(root, PlantIds.CB_F2, new Vector3(0, 0, -22));
            Breaker(root, PlantIds.CB_F3, new Vector3(12, 0, -22));

            // control room
            var cr = Group("SCADA_ControlRoom", site, new Vector3(-45, 0, -20));
            Box("Building", cr, new Vector3(0, 2.6f, 0), new Vector3(10, 5.2f, 14), "Concrete", null, true);
            Box("Roof", cr, new Vector3(0, 5.35f, 0), new Vector3(10.6f, 0.3f, 14.6f), "RoofGrey");
            Box("GlassE", cr, new Vector3(5.02f, 3f, 0), new Vector3(0.06f, 1.8f, 11f), "Glass");
            Box("GlassW", cr, new Vector3(-5.02f, 3f, 0), new Vector3(0.06f, 1.8f, 11f), "Glass");
            Cyl("Antenna", cr, new Vector3(3, 9.5f, 5), 0.15f, 8f, "Steel");
            Ball("Dish", cr, new Vector3(-2.5f, 6.2f, -4.5f), 1.4f, "InverterWhite");

            var v = root.gameObject.AddComponent<SubstationView>();
            v.transformerBody = body.GetComponent<Renderer>();
            v.coolingFans = fans.ToArray();
            v.busbars = busbars.ToArray();
            v.feederBusbars = fbars.ToArray();
        }

        static void Breaker(Transform parent, string id, Vector3 pos)
        {
            var b = Group(id, parent, pos);
            var ct = b.gameObject.AddComponent<ClickTarget>();
            ct.breakerId = id;
            Box("Pedestal", b, new Vector3(0, 1.1f, 0), new Vector3(1.4f, 2.2f, 1.4f), "Steel", null, true);
            Cyl("Tank", b, new Vector3(0, 3.0f, 0), 1.2f, 1.6f, "TransformerGrey", null, true);
            Cyl("Insulator", b, new Vector3(0, 4.6f, 0), 0.45f, 1.6f, "Bushing");
            var lamp = Ball("Lamp", b, new Vector3(0, 5.9f, 0), 0.85f, "Lamp", true);
            var handle = Group("Handle", b, new Vector3(0.75f, 1.6f, 0));
            Box("Lever", handle, new Vector3(0.08f, 0.5f, 0), new Vector3(0.14f, 1.0f, 0.14f), "RedCross");
            var bl = b.gameObject.AddComponent<BreakerLamp>();
            bl.breakerId = id;
            bl.lamp = lamp.GetComponent<Renderer>();
            bl.handle = handle;
        }

        // =====================================================================
        //  LOADS (FEEDERS)
        // =====================================================================
        static void BuildLoads(Transform site)
        {
            // ---- F1 residential
            var res = Group("F1_RESIDENTIAL", site);
            res.gameObject.AddComponent<ClickTarget>().focusKey = PlantIds.F1;
            var win1 = new List<Renderer>();
            var lights1 = new List<Light>();
            string[] houseMats = { "HouseA", "HouseB", "HouseC" };
            int n = 0;
            for (int ix = 0; ix < 3; ix++)
                for (int iz = 0; iz < 3; iz++)
                {
                    var p = new Vector3(-95 + ix * 19, 0, -108 - iz * 17);
                    var h = Group("House" + n, res, p);
                    Box("Body", h, new Vector3(0, 2.3f, 0), new Vector3(8, 4.6f, 7), houseMats[n % 3], null, true);
                    Box("Roof", h, new Vector3(0, 4.6f, 0), new Vector3(5.8f, 5.8f, 7.6f), "Roof", new Vector3(0, 0, 45));
                    win1.Add(Box("WindowBand", h, new Vector3(0, 2.6f, 0), new Vector3(8.08f, 1.1f, 7.08f), "Window").GetComponent<Renderer>());
                    Box("Door", h, new Vector3(1.8f, 1.1f, -3.52f), new Vector3(1.2f, 2.2f, 0.06f), "GenDoor");
                    n++;
                }
            for (int i = 0; i < 4; i++)
            {
                var lp = new Vector3(-104 + i * 19, 0, -116.5f);
                Cyl("StreetPole", res, lp + new Vector3(0, 3, 0), 0.18f, 6f, "DarkSteel");
                win1.Add(Ball("StreetLamp", res, lp + new Vector3(0, 6.2f, 0), 0.6f, "Window").GetComponent<Renderer>());
                var lgo = new GameObject("StreetLight");
                lgo.transform.SetParent(res, false);
                lgo.transform.localPosition = lp + new Vector3(0, 5.8f, 0);
                var l = lgo.AddComponent<Light>();
                l.type = LightType.Point;
                l.range = 22f;
                l.intensity = 25f;
                l.color = new Color(1f, 0.8f, 0.55f);
                l.shadows = LightShadows.None;
                lights1.Add(l);
            }
            var b1 = Ball("ShedBeacon", res, new Vector3(-70, 7.5f, -100), 1.1f, "Lamp");
            Cyl("PoleTransformer", res, new Vector3(-70, 5.5f, -100.8f), 1.2f, 1.8f, "TransformerGrey");
            var f1 = res.gameObject.AddComponent<FeederLoadView>();
            f1.feederId = PlantIds.F1;
            f1.windows = win1.ToArray();
            f1.shedBeacon = b1.GetComponent<Renderer>();
            f1.streetLights = lights1.ToArray();

            // ---- F2 industrial
            var ind = Group("F2_INDUSTRIAL", site);
            ind.gameObject.AddComponent<ClickTarget>().focusKey = PlantIds.F2;
            var win2 = new List<Renderer>();
            Box("Hall", ind, new Vector3(0, 6, -128), new Vector3(42, 12, 22), "Factory", null, true);
            Box("HallRoof", ind, new Vector3(0, 12.3f, -128), new Vector3(43, 0.6f, 23), "RoofGrey");
            for (int i = 0; i < 6; i++)
                Box("Skylight", ind, new Vector3(-17.5f + i * 7f, 12.9f, -128), new Vector3(4.5f, 0.8f, 18), "Glass", new Vector3(0, 0, 12));
            win2.Add(Box("WindowBand1", ind, new Vector3(0, 4f, -128), new Vector3(42.1f, 1.4f, 22.1f), "Window").GetComponent<Renderer>());
            win2.Add(Box("WindowBand2", ind, new Vector3(0, 8.5f, -128), new Vector3(42.1f, 1.4f, 22.1f), "Window").GetComponent<Renderer>());
            Box("Office", ind, new Vector3(27, 4.5f, -124), new Vector3(12, 9, 12), "Concrete", null, true);
            win2.Add(Box("OfficeBand1", ind, new Vector3(27, 3f, -124), new Vector3(12.1f, 1.3f, 12.1f), "Window").GetComponent<Renderer>());
            win2.Add(Box("OfficeBand2", ind, new Vector3(27, 6.5f, -124), new Vector3(12.1f, 1.3f, 12.1f), "Window").GetComponent<Renderer>());
            Cyl("Chimney1", ind, new Vector3(-12, 21, -134), 2.2f, 18f, "Concrete");
            Cyl("Chimney2", ind, new Vector3(-5, 19, -134), 1.8f, 14f, "Concrete");
            Box("ChimneyBand", ind, new Vector3(-12, 28.5f, -134), new Vector3(2.4f, 0.8f, 2.4f), "RedCross");
            Cyl("Silo1", ind, new Vector3(-28, 7, -122), 6f, 14f, "Steel", null, true);
            Cyl("Silo2", ind, new Vector3(-28, 7, -133), 6f, 14f, "Steel", null, true);
            var b2 = Ball("ShedBeacon", ind, new Vector3(0, 14.5f, -116.5f), 1.2f, "Lamp");
            var f2 = ind.gameObject.AddComponent<FeederLoadView>();
            f2.feederId = PlantIds.F2;
            f2.windows = win2.ToArray();
            f2.shedBeacon = b2.GetComponent<Renderer>();

            // ---- F3 hospital (critical)
            var hos = Group("F3_HOSPITAL", site);
            hos.gameObject.AddComponent<ClickTarget>().focusKey = PlantIds.F3;
            var win3 = new List<Renderer>();
            Box("Tower", hos, new Vector3(84, 13, -120), new Vector3(16, 26, 16), "Hospital", null, true);
            for (int f = 0; f < 7; f++)
                win3.Add(Box("FloorBand" + f, hos, new Vector3(84, 2.4f + f * 3.4f, -120), new Vector3(16.1f, 1.3f, 16.1f), "Window").GetComponent<Renderer>());
            Box("Wing", hos, new Vector3(64, 5, -118), new Vector3(26, 10, 13), "Hospital", null, true);
            win3.Add(Box("WingBand1", hos, new Vector3(64, 3f, -118), new Vector3(26.1f, 1.3f, 13.1f), "Window").GetComponent<Renderer>());
            win3.Add(Box("WingBand2", hos, new Vector3(64, 6.8f, -118), new Vector3(26.1f, 1.3f, 13.1f), "Window").GetComponent<Renderer>());
            Box("CrossH", hos, new Vector3(84, 26.3f, -120), new Vector3(7, 0.5f, 2.2f), "RedCross");
            Box("CrossV", hos, new Vector3(84, 26.3f, -120), new Vector3(2.2f, 0.5f, 7), "RedCross");
            Box("SignH", hos, new Vector3(84, 22f, -128.1f), new Vector3(4, 1.3f, 0.1f), "RedCross");
            Box("SignV", hos, new Vector3(84, 22f, -128.1f), new Vector3(1.3f, 4, 0.1f), "RedCross");
            Box("Canopy", hos, new Vector3(64, 3.2f, -125.5f), new Vector3(10, 0.3f, 3), "Steel");
            var b3 = Ball("ShedBeacon", hos, new Vector3(70, 7.5f, -100), 1.1f, "Lamp");
            Cyl("PoleTransformer", hos, new Vector3(70, 5.5f, -100.8f), 1.2f, 1.8f, "TransformerGrey");
            var f3 = hos.gameObject.AddComponent<FeederLoadView>();
            f3.feederId = PlantIds.F3;
            f3.windows = win3.ToArray();
            f3.shedBeacon = b3.GetComponent<Renderer>();
        }

        // =====================================================================
        //  DECOR (trees)
        // =====================================================================
        static void BuildDecor(Transform site)
        {
            var trees = Group("Trees", site);
            var rnd = new System.Random(42);
            int placed = 0;
            for (int i = 0; i < 400 && placed < 70; i++)
            {
                float a = (float)rnd.NextDouble() * Mathf.PI * 2f;
                float r = 140f + (float)rnd.NextDouble() * 160f;
                float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r * 0.85f;
                if (Mathf.Abs(x) < 125 && z > 85 && z < 215) continue;   // wind farm
                if (x < -50 && x > -185 && Mathf.Abs(z) < 65) continue;  // solar
                if (Mathf.Abs(x) < 120 && z < -80 && z > -150) continue; // loads
                var t = Group("Tree", trees, new Vector3(x, HillY(x, z), z));
                float s = 0.8f + (float)rnd.NextDouble() * 0.7f;
                Cyl("Trunk", t, new Vector3(0, 2f * s, 0), 0.6f * s, 4f * s, "Trunk");
                Prim(PrimitiveType.Sphere, "Crown", t, new Vector3(0, 6.5f * s, 0), new Vector3(5.5f, 6.5f, 5.5f) * s, rnd.Next(2) == 0 ? "LeavesA" : "LeavesB");
                placed++;
            }
            // a few trees near the houses
            for (int i = 0; i < 6; i++)
            {
                var t = Group("YardTree", trees, new Vector3(-112 + i * 8, 0, -146));
                Cyl("Trunk", t, new Vector3(0, 1.5f, 0), 0.5f, 3f, "Trunk");
                Prim(PrimitiveType.Sphere, "Crown", t, new Vector3(0, 5f, 0), new Vector3(4.5f, 5.2f, 4.5f), "LeavesB");
            }
        }

        // =====================================================================
        //  ENERGY FLOWS
        // =====================================================================
        static void BuildFlows(Transform site)
        {
            var root = Group("ENERGY_FLOWS", site);
            Flow(root, "Flow_PV", FlowChannel.PV, Palette.Solar, 700f, 12,
                new Vector3(-50.3f, 1.2f, 0), new Vector3(-36, 1.2f, 0), new Vector3(-36, 1.2f, 15), new Vector3(-18, 1.2f, 15),
                new Vector3(-18, 6.3f, 12), new Vector3(-18, 9f, 6.7f));

            for (int i = 0; i < 3; i++)
            {
                var p = TurbinePos[i];
                var start = new Vector3(p.x + 6, 0, p.z - 2);
                var pts = GroundPath(start, new Vector3(0, 0, 92), 10, 1.2f);
                var ch = i == 0 ? FlowChannel.WT1 : i == 1 ? FlowChannel.WT2 : FlowChannel.WT3;
                Flow(root, $"Flow_WT{i + 1}", ch, Palette.Wind, 300f, 8, pts.ToArray());
            }
            Flow(root, "Flow_Wind", FlowChannel.Wind, Palette.Wind, 900f, 14,
                new Vector3(0, 1.2f, 90.5f), new Vector3(0, 1.2f, 40), new Vector3(-6, 1.2f, 20), new Vector3(-6, 1.2f, 15),
                new Vector3(-6, 6.3f, 12), new Vector3(-6, 9f, 6.7f));
            Flow(root, "Flow_Gen", FlowChannel.Generator, Palette.Gen, 600f, 12,
                new Vector3(47, 1.2f, -30), new Vector3(31, 1.2f, -30), new Vector3(31, 1.2f, 10), new Vector3(6, 1.2f, 10),
                new Vector3(6, 6.3f, 12), new Vector3(6, 9f, 6.7f));
            Flow(root, "Flow_BESS", FlowChannel.Bess, Palette.Bess, 500f, 10,
                new Vector3(48.5f, 1.2f, 13), new Vector3(36, 1.2f, 16.5f), new Vector3(18, 1.2f, 16.5f),
                new Vector3(18, 6.3f, 12), new Vector3(18, 9f, 6.7f));
            Flow(root, "Flow_Bus_TR", FlowChannel.BusToTransformer, Palette.Grid, 900f, 10,
                new Vector3(0, 9f, 5.3f), new Vector3(0, 6.3f, 0.5f), new Vector3(0, 7.4f, -7.8f), new Vector3(0, 6.6f, -10f),
                new Vector3(0, 8f, -17.4f));

            var f1 = new[] { new Vector3(-12, 8, -18), new Vector3(-12, 6.3f, -22), new Vector3(-12, 8, -32), new Vector3(-38, 8, -58), new Vector3(-62, 8, -86), new Vector3(-70, 6.5f, -100) };
            var f2 = new[] { new Vector3(0, 8, -18), new Vector3(0, 6.3f, -22), new Vector3(0, 8, -32), new Vector3(2, 8, -60), new Vector3(2, 8, -88), new Vector3(0, 12f, -116.5f) };
            var f3 = new[] { new Vector3(12, 8, -18), new Vector3(12, 6.3f, -22), new Vector3(12, 8, -32), new Vector3(38, 8, -58), new Vector3(62, 8, -86), new Vector3(70, 6.5f, -100) };
            Flow(root, "Flow_F1", FlowChannel.F1, Palette.Load, 450f, 12, f1);
            Flow(root, "Flow_F2", FlowChannel.F2, Palette.Load, 450f, 12, f2);
            Flow(root, "Flow_F3", FlowChannel.F3, Palette.Load, 300f, 12, f3);
            var poles = Group("DistributionPoles", root);
            foreach (var line in new[] { f1, f2, f3 })
                for (int i = 2; i < line.Length - 1; i++)
                {
                    var p = line[i];
                    Cyl("Pole", poles, new Vector3(p.x + 0.6f, 4.3f, p.z), 0.35f, 8.6f, "Pole");
                    Box("CrossArm", poles, new Vector3(p.x + 0.6f, 8.2f, p.z), new Vector3(3f, 0.2f, 0.2f), "Pole");
                }
        }

        static List<Vector3> GroundPath(Vector3 a, Vector3 b, int samples, float height)
        {
            var pts = new List<Vector3>();
            for (int i = 0; i <= samples; i++)
            {
                var p = Vector3.Lerp(a, b, i / (float)samples);
                p.y = HillY(p.x, p.z) + height;
                pts.Add(p);
            }
            return pts;
        }

        static void Flow(Transform parent, string name, FlowChannel ch, Color c, float maxKW, int pulses, params Vector3[] pts)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = pts.Length;
            lr.SetPositions(pts);
            lr.widthMultiplier = 0.2f;
            lr.sharedMaterial = M("FlowLine");
            lr.shadowCastingMode = ShadowCastingMode.Off;
            var f = go.AddComponent<EnergyFlowLine>();
            f.channel = ch;
            f.points = pts;
            f.color = c;
            f.maxKW = maxKW;
            f.pulseCount = pulses;
            f.lineMaterial = M("FlowLine");
            f.pulseMaterial = M("FlowPulse");
        }

        // =====================================================================
        //  LABELS, FOCUS POINTS
        // =====================================================================
        static void BuildLabelsAndFocus(Transform site)
        {
            var labels = Group("LABELS", site);
            Label(labels, PlantIds.SOLAR, new Vector3(-110, 14, 0));
            for (int i = 0; i < 3; i++)
            {
                var p = TurbinePos[i];
                Label(labels, $"WT-{i + 1}", new Vector3(p.x, HillY(p.x, p.z) + 92, p.z));
            }
            Label(labels, PlantIds.GEN, new Vector3(55, 17, -30));
            Label(labels, PlantIds.BESS, new Vector3(55, 13, 14));
            Label(labels, PlantIds.SUB, new Vector3(0, 19, -5));
            Label(labels, PlantIds.F1, new Vector3(-76, 16, -124));
            Label(labels, PlantIds.F2, new Vector3(0, 24, -128));
            Label(labels, PlantIds.F3, new Vector3(76, 34, -120));

            var fp = Group("FOCUS_POINTS", site);
            Focus(fp, "OVERVIEW", "Overview", new Vector3(0, 10, 5), 330, 27, -28);
            Focus(fp, PlantIds.SOLAR, "Solar PV farm", new Vector3(-110, 0, -2), 115, 33, 25);
            Focus(fp, PlantIds.WIND, "Wind farm", new Vector3(0, 40, 150), 200, 10, 135);
            for (int i = 0; i < 3; i++)
            {
                var p = TurbinePos[i];
                Focus(fp, $"WT-{i + 1}", $"Wind turbine WT-{i + 1}", new Vector3(p.x, HillY(p.x, p.z) + 50, p.z), 80, 6, 130);
            }
            Focus(fp, PlantIds.GEN, "Backup generator", new Vector3(55, 4, -33), 48, 22, -50);
            Focus(fp, PlantIds.BESS, "Battery storage", new Vector3(55, 3, 12), 58, 25, -58);
            Focus(fp, PlantIds.SUB, "Substation", new Vector3(0, 4, -4), 72, 32, -30);
            Focus(fp, PlantIds.F1, "Residential feeder", new Vector3(-76, 2, -122), 85, 30, 15);
            Focus(fp, PlantIds.F2, "Industrial feeder", new Vector3(0, 4, -126), 95, 25, -15);
            Focus(fp, PlantIds.F3, "Hospital feeder", new Vector3(76, 6, -118), 95, 22, -35);
        }

        static void Label(Transform parent, string key, Vector3 pos)
        {
            var go = new GameObject("Label_" + key);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.AddComponent<WorldLabel>().key = key;
        }

        static void Focus(Transform parent, string key, string display, Vector3 pos, float dist, float pitch, float yaw)
        {
            var go = new GameObject("Focus_" + key);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            var f = go.AddComponent<FocusPoint>();
            f.key = key;
            f.displayName = display;
            f.distance = dist;
            f.pitch = pitch;
            f.yaw = yaw;
        }

        // =====================================================================
        //  TWIN CORE: controller, MQTT, HUD, camera
        // =====================================================================
        static void BuildTwin(EnvironmentController env)
        {
            var twin = new GameObject("DIGITAL_TWIN");
            var pc = twin.AddComponent<PlantController>();
            var mq = twin.AddComponent<MqttBridge>();
            pc.mqtt = mq;
            twin.AddComponent<PlantHUD>();

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.farClipPlane = 3000f;
            cam.nearClipPlane = 0.5f;
            cam.fieldOfView = 50f;
            cam.allowHDR = true;
            camGo.AddComponent<AudioListener>();
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.stopNaN = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            var rig = camGo.AddComponent<OrbitCameraRig>();
            rig.pivot = new Vector3(0, 10, 5);
            rig.distance = 330f;
            rig.pitch = 27f;
            rig.yaw = -28f;
            var rot = Quaternion.Euler(rig.pitch, rig.yaw, 0);
            camGo.transform.SetPositionAndRotation(rig.pivot - rot * Vector3.forward * rig.distance, rot);
        }
    }
}
