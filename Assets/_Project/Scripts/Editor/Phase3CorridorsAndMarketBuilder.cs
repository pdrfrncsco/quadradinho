using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Splines;
using Unity.Mathematics;
using Quadradinho.Economy;
using Quadradinho.Networking;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Builds all Phase 3 ScriptableObject corridor definitions, attaches UGS Bootstrap + Radio Luanda,
    /// wires CorridorCatalogSO into Garage and Vertical Slice scenes, and generates the SplineContainer loop.
    /// </summary>
    public static class Phase3CorridorsAndMarketBuilder
    {
        private const string CorridorsFolder = "Assets/_Project/Data/Corridors";
        private const string CorridorCatalogPath = CorridorsFolder + "/CorridorCatalog.asset";
        private const string GarageScenePath = "Assets/_Project/Scenes/01_Garage_Management.unity";
        private const string VerticalSliceScenePath = "Assets/_Project/Scenes/02_Luanda_VerticalSlice.unity";

        private struct CorridorVisualPreset
        {
            public LuandaCorridorId Id;
            public string FileName;
            public string[] Stops;
            public float Elevation;
            public Color SunColor;
            public float SunIntensity;
            public Color RoadTint;
        }

        [MenuItem("Quadradinho/Build Phase 3 Corridors, Market & UGS Scene")]
        public static void BuildPhase3All()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[Quadradinho] Saia do Play Mode antes de executar 'Build Phase 3 Corridors, Market & UGS Scene'.");
                return;
            }

            EnsureFolder("Assets/_Project/Data", "Corridors");
            EnsureFolder("Assets/_Project", "CloudCode");

            BuildCorridorCatalogAssets();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

            UpgradeGarageSceneForPhase3();
            UpgradeVerticalSliceSceneForPhase3();

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(GarageScenePath, true),
                new EditorBuildSettingsScene(VerticalSliceScenePath, true)
            };

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            Debug.Log("[Quadradinho] Phase 3 — 6 Corredores, UGS Bootstrap, Radio Luanda e Spline criados e ligados.");
        }

        private static void BuildCorridorCatalogAssets()
        {
            var presets = new Dictionary<LuandaCorridorId, CorridorVisualPreset>
            {
                [LuandaCorridorId.CircuitoCentral] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.CircuitoCentral,
                    FileName = "Corridor_01_CircuitoCentral",
                    Stops = new[] { "Terminal da Mutamba", "Paragem São Paulo", "Terminal dos Congolenses", "Largo do Kinaxixe" },
                    Elevation = 48f,
                    SunColor = new Color(1f, 0.95f, 0.86f),
                    SunIntensity = 1.35f,
                    RoadTint = new Color(0.17f, 0.19f, 0.22f)
                },
                [LuandaCorridorId.CorredorLesteViana] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.CorredorLesteViana,
                    FileName = "Corridor_02_CorredorLesteViana",
                    Stops = new[] { "Terminal dos Congolenses", "Oficinas da Estalagem", "Viana Vila", "Centralidade do Zango" },
                    Elevation = 54f,
                    SunColor = new Color(1f, 0.91f, 0.78f),
                    SunIntensity = 1.42f,
                    RoadTint = new Color(0.24f, 0.20f, 0.16f)
                },
                [LuandaCorridorId.CorredorSulClassico] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.CorredorSulClassico,
                    FileName = "Corridor_03_CorredorSulClassico",
                    Stops = new[] { "Aeroporto / Gamek", "Golfe 2 / Camama", "Morro Bento", "Terminal de Benfica" },
                    Elevation = 58f,
                    SunColor = new Color(1f, 0.93f, 0.84f),
                    SunIntensity = 1.40f,
                    RoadTint = new Color(0.18f, 0.19f, 0.21f)
                },
                [LuandaCorridorId.EixoSulNovo] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.EixoSulNovo,
                    FileName = "Corridor_04_EixoSulNovo",
                    Stops = new[] { "Centralidade do Kilamba", "Talatona Shopping", "Nova Vida", "Rotunda da Gamek" },
                    Elevation = 62f,
                    SunColor = new Color(0.98f, 0.96f, 0.92f),
                    SunIntensity = 1.45f,
                    RoadTint = new Color(0.15f, 0.17f, 0.20f)
                },
                [LuandaCorridorId.CorredorNorte] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.CorredorNorte,
                    FileName = "Corridor_05_CorredorNorte",
                    Stops = new[] { "Terminal de Cacuaco", "Pescadores / Boavista", "Porto de Luanda", "Largo 1.º de Maio / São Paulo" },
                    Elevation = 36f,
                    SunColor = new Color(1f, 0.88f, 0.72f),
                    SunIntensity = 1.24f,
                    RoadTint = new Color(0.21f, 0.19f, 0.17f)
                },
                [LuandaCorridorId.TurnoPos18h] = new CorridorVisualPreset
                {
                    Id = LuandaCorridorId.TurnoPos18h,
                    FileName = "Corridor_06_TurnoPos18h",
                    Stops = new[] { "Congolenses Pós-18h", "Mutamba Nocturna", "Benfica / Viana Express", "Periferia Nocturna" },
                    Elevation = 12f,
                    SunColor = new Color(0.56f, 0.67f, 0.92f),
                    SunIntensity = 0.58f,
                    RoadTint = new Color(0.10f, 0.12f, 0.18f)
                }
            };

            CorridorDefinition[] defs = MarketSimulationEngine.GetAllCorridors();
            var assets = new List<RouteCorridorSO>(defs.Length);

            for (int i = 0; i < defs.Length; i++)
            {
                CorridorDefinition def = defs[i];
                CorridorVisualPreset preset = presets[def.Id];
                string assetPath = $"{CorridorsFolder}/{preset.FileName}.asset";

                RouteCorridorSO so = LoadOrCreateAsset<RouteCorridorSO>(assetPath);
                so.corridorId = def.Id;
                so.corridorKey = def.Key;
                so.displayName = def.DisplayName;
                so.stopsSummaryPtAo = def.StopsSummaryPtAo;
                so.tacticalNotesPtAo = def.RiskAndTacticsPtAo;
                so.stopNames = preset.Stops;
                so.startHour = def.DefaultStartHour;
                so.sunElevationDeg = preset.Elevation;
                so.sunColor = preset.SunColor;
                so.sunIntensity = preset.SunIntensity;
                so.roadTint = preset.RoadTint;
                so.lengthKm = def.LengthKm;
                so.baseDemandMultiplier = (float)def.BaseDemandMultiplier;
                so.roadWearFactor = (float)def.RoadWearFactor;
                so.requiresAcStrictly = def.RequiresAcStrictly;
                so.supportsShortRouting = def.SupportsShortRouting;
                so.baseFareKz = (long)def.RecommendedFareKz;

                EditorUtility.SetDirty(so);
                assets.Add(so);
            }

            CorridorCatalogSO catalog = LoadOrCreateAsset<CorridorCatalogSO>(CorridorCatalogPath);
            catalog.corridors = assets.ToArray();
            EditorUtility.SetDirty(catalog);
        }

        private static void UpgradeGarageSceneForPhase3()
        {
            Scene scene = EditorSceneManager.OpenScene(GarageScenePath, OpenSceneMode.Single);

            CorridorCatalogSO corridorCatalog = AssetDatabase.LoadAssetAtPath<CorridorCatalogSO>(CorridorCatalogPath);
            VehicleCatalogSO vehicleCatalog = AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>("Assets/_Project/Data/Vehicles/VehicleCatalog.asset");
            CrewCatalogSO crewCatalog = AssetDatabase.LoadAssetAtPath<CrewCatalogSO>("Assets/_Project/Data/Crew/CrewCatalog.asset");

            GarageManagementController controller = Object.FindAnyObjectByType<GarageManagementController>();
            if (controller != null)
            {
                var ctrlSo = new SerializedObject(controller);
                if (vehicleCatalog != null) ctrlSo.FindProperty("vehicleCatalog").objectReferenceValue = vehicleCatalog;
                if (crewCatalog != null) ctrlSo.FindProperty("crewCatalog").objectReferenceValue = crewCatalog;
                if (corridorCatalog != null) ctrlSo.FindProperty("corridorCatalog").objectReferenceValue = corridorCatalog;
                ctrlSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(controller);
            }

            EnsureUgsBootstrapInOpenScene();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, GarageScenePath);
        }

        private static void UpgradeVerticalSliceSceneForPhase3()
        {
            Scene scene = EditorSceneManager.OpenScene(VerticalSliceScenePath, OpenSceneMode.Single);

            CorridorCatalogSO corridorCatalog = AssetDatabase.LoadAssetAtPath<CorridorCatalogSO>(CorridorCatalogPath);

            BoardingResolverComponent resolver = Object.FindAnyObjectByType<BoardingResolverComponent>();
            Light mainSun = FindDirectionalSunLight();

            if (resolver != null)
            {
                var rSo = new SerializedObject(resolver);
                if (corridorCatalog != null) rSo.FindProperty("corridorCatalog").objectReferenceValue = corridorCatalog;
                if (mainSun != null) rSo.FindProperty("directionalSunLight").objectReferenceValue = mainSun;
                rSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(resolver);

                if (resolver.GetComponent<RadioLuandaService>() == null)
                {
                    resolver.gameObject.AddComponent<RadioLuandaService>();
                }
            }

            EnsureUgsBootstrapInOpenScene();
            BuildOrUpdateCorridorSpline();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, VerticalSliceScenePath);
        }

        private static void EnsureUgsBootstrapInOpenScene()
        {
            if (Object.FindAnyObjectByType<UgsBootstrapBehaviour>() != null)
            {
                return;
            }

            GameObject host = GameObject.Find("UgsServicesHost");
            if (host == null)
            {
                host = new GameObject("UgsServicesHost");
            }
            host.AddComponent<UgsBootstrapBehaviour>();
            EditorUtility.SetDirty(host);
        }

        private static Light FindDirectionalSunLight()
        {
            Light[] lights = Object.FindObjectsByType<Light>();
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null && lights[i].type == LightType.Directional)
                {
                    return lights[i];
                }
            }
            return lights.Length > 0 ? lights[0] : null;
        }

        private static void BuildOrUpdateCorridorSpline()
        {
            GameObject wpRoot = GameObject.Find("CircuitoCentral_Waypoints");
            if (wpRoot == null || wpRoot.transform.childCount == 0)
            {
                return;
            }

            GameObject splineGo = GameObject.Find("Corridor_RouteSpline");
            if (splineGo == null)
            {
                splineGo = new GameObject("Corridor_RouteSpline");
            }

            SplineContainer container = splineGo.GetComponent<SplineContainer>();
            if (container == null)
            {
                container = splineGo.AddComponent<SplineContainer>();
            }

            var spline = new Spline();
            for (int i = 0; i < wpRoot.transform.childCount; i++)
            {
                Vector3 pos = wpRoot.transform.GetChild(i).position;
                spline.Add(new BezierKnot(new float3(pos.x, pos.y, pos.z)), TangentMode.AutoSmooth);
            }
            spline.Closed = true;

            container.Splines = new[] { spline };
            EditorUtility.SetDirty(container);
        }

        private static void EnsureFolder(string parent, string child)
        {
            string combined = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(combined))
            {
                AssetDatabase.CreateFolder(parent, child);
            }
        }

        private static T LoadOrCreateAsset<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }
            return asset;
        }
    }
}
