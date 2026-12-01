using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using Unity.Cinemachine;
using Unity.Cinemachine.TargetTracking;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Splines;
using UnityEngine.UIElements;
using Quadradinho.Core;
using Quadradinho.Networking;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Imports Luanda GeoJSON road geometry (<c>Assets/_Project/Data/Maps/luanda_circuito_central.geojson</c>),
    /// generates batched URP-compatible 3D road meshes via <c>Unity.Splines</c>, attaches <see cref="RoadSurfaceTag"/>
    /// metadata, snaps all 4 <see cref="BusStopSO"/> terminals, spawns <c>ToyotaHiaceH200</c> near Mutamba,
    /// and saves a dedicated playable scene at <c>Assets/_Project/Scenes/03_Luanda_RealMap.unity</c>.
    /// </summary>
    public sealed class LuandaGeoJsonRoadImporter : EditorWindow
    {
        public const string DefaultGeoJsonPath = "Assets/_Project/Data/Maps/luanda_circuito_central.geojson";
        public const string RealMapScenePath = "Assets/_Project/Scenes/03_Luanda_RealMap.unity";
        public const string GeneratedMeshesFolder = "Assets/_Project/Data/Maps/GeneratedMeshes";

        private const string HiacePrefabPath = "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab";
        private const string PanelSettingsPath = "Assets/_Project/UI/QuadradinhoPanelSettings.asset";
        private const string HudUxmlPath = "Assets/_Project/UI/HUD/HiaceHUD.uxml";
        private const string CorridorCatalogPath = "Assets/_Project/Data/Corridors/CorridorCatalog.asset";
        private const string WorldDataFolder = "Assets/_Project/Data/World";

        private const double DefaultOriginLat = -8.8147;
        private const double DefaultOriginLon = 13.2343;
        private const double MetersPerDegreeLat = 111320.0;
        private const int MaxVerticesPerCombinedChunk = 48000;
        private const float GroundElevationY = -0.08f;

        private string _geoJsonPath = DefaultGeoJsonPath;
        private float _worldScale = 0.40f;
        private double _originLat = DefaultOriginLat;
        private double _originLon = DefaultOriginLon;
        private RealMapBuildReport _lastReport;

        public enum RoadHierarchyGroup
        {
            TrunkPrimary = 0,
            Secondary = 1,
            TertiaryUnclassified = 2
        }

        public readonly struct RealMapBuildReport
        {
            public readonly int RoadsImported;
            public readonly int TrunkPrimaryCount;
            public readonly int SecondaryCount;
            public readonly int TertiaryUnclassifiedCount;
            public readonly int UnpavedOrDirtCount;
            public readonly int CombinedMeshChunkCount;
            public readonly int BlockoutBuildingCount;
            public readonly Vector3 HiaceSpawnPosition;
            public readonly Quaternion HiaceSpawnRotation;
            public readonly string SpawnRoadName;

            public RealMapBuildReport(
                int roadsImported,
                int trunkPrimaryCount,
                int secondaryCount,
                int tertiaryUnclassifiedCount,
                int unpavedOrDirtCount,
                int combinedMeshChunkCount,
                int blockoutBuildingCount,
                Vector3 hiaceSpawnPosition,
                Quaternion hiaceSpawnRotation,
                string spawnRoadName)
            {
                RoadsImported = roadsImported;
                TrunkPrimaryCount = trunkPrimaryCount;
                SecondaryCount = secondaryCount;
                TertiaryUnclassifiedCount = tertiaryUnclassifiedCount;
                UnpavedOrDirtCount = unpavedOrDirtCount;
                CombinedMeshChunkCount = combinedMeshChunkCount;
                BlockoutBuildingCount = blockoutBuildingCount;
                HiaceSpawnPosition = hiaceSpawnPosition;
                HiaceSpawnRotation = hiaceSpawnRotation;
                SpawnRoadName = spawnRoadName ?? string.Empty;
            }
        }

        private sealed class RoadFeatureData
        {
            public string RoadName;
            public string Highway;
            public int Lanes;
            public float WidthMeters;
            public RoadHierarchyGroup Hierarchy;
            public RoadSurfaceKind SurfaceKind;
            public string RawSurface;
            public bool IsRoundabout;
            public bool IsBridge;
            public bool IsTunnel;
            public int Layer;
            public Vector3[] Points;
            public float BaseY;
        }

        private readonly struct StopGeoAnchor
        {
            public readonly string ObjectName;
            public readonly string AssetFileName;
            public readonly string BayName;
            public readonly double Lat;
            public readonly double Lon;
            public readonly int Seed;

            public StopGeoAnchor(string objectName, string assetFileName, string bayName, double lat, double lon, int seed)
            {
                ObjectName = objectName;
                AssetFileName = assetFileName;
                BayName = bayName;
                Lat = lat;
                Lon = lon;
                Seed = seed;
            }
        }

        private struct SnapResult
        {
            public bool Found;
            public Vector3 Point;
            public Vector3 TangentForward;
            public float RoadHalfWidth;
            public float SurfaceY;
            public string RoadName;
            public float DistanceSq;
        }

        private sealed class MaterialsBundle
        {
            public Material Asphalt;
            public Material Curb;
            public Material LaneLine;
            public Material Ground;
            public Material CandongueiroBlue;
            public Material BodyWhite;
            public Material BuildingWarm;
            public Material BuildingConcrete;
        }

        private sealed class ChunkAccumulator
        {
            public readonly List<Mesh> PendingMeshes = new List<Mesh>();
            public int PendingVertexCount;
            public RoadSurfaceKind SurfaceKind = RoadSurfaceKind.Asphalt;
            public string RawSurface = "asphalt";
            public string RepresentativeHighway = "tertiary";
            public int LanesSum;
            public int SegmentCount;
        }

        private static readonly StopGeoAnchor[] LuandaCentralStops =
        {
            new StopGeoAnchor("StopZone_Mutamba", "BusStop_Mutamba.asset", "Terminal_Mutamba_Bay", -8.8147, 13.2343, 101),
            new StopGeoAnchor("StopZone_SaoPaulo", "BusStop_SaoPaulo.asset", "Terminal_SaoPaulo_Bay", -8.8110, 13.2522, 202),
            new StopGeoAnchor("StopZone_Congolenses", "BusStop_Congolenses.asset", "Terminal_Congolenses_Bay", -8.8315, 13.2676, 303),
            new StopGeoAnchor("StopZone_Kinaxixe", "BusStop_Kinaxixe.asset", "Terminal_Kinaxixe_Bay", -8.8185, 13.2412, 404)
        };

        [MenuItem("Quadradinho/Luanda Real Map Importer")]
        public static void ShowWindow()
        {
            var win = GetWindow<LuandaGeoJsonRoadImporter>("Luanda Real Map Importer");
            win.minSize = new Vector2(430f, 340f);
            win.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Luanda — Importador GeoJSON (Circuito Central)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Gera a cena separada Assets/_Project/Scenes/03_Luanda_RealMap.unity sem alterar 02_Luanda_VerticalSlice.unity.",
                MessageType.Info);

            EditorGUILayout.Space(6f);
            _geoJsonPath = EditorGUILayout.TextField("GeoJSON", _geoJsonPath);
            _worldScale = EditorGUILayout.Slider("World Scale (ETS 2)", _worldScale, 0.15f, 1.00f);
            _originLat = EditorGUILayout.DoubleField("Origem Mutamba Lat", _originLat);
            _originLon = EditorGUILayout.DoubleField("Origem Mutamba Lon", _originLon);

            EditorGUILayout.Space(10f);
            GUI.enabled = !EditorApplication.isPlayingOrWillChangePlaymode;

            if (GUILayout.Button("Gerar / Reconstruir Mapa Real (03_Luanda_RealMap)", GUILayout.Height(34f)))
            {
                _lastReport = BuildRealMapScene(_geoJsonPath, _worldScale, _originLat, _originLon, generateBlockout: true, updateBuildSettings: true);
            }

            if (GUILayout.Button("Gerar Blockout de Prédios e Marcos", GUILayout.Height(28f)))
            {
                GenerateBlockoutOnly(_geoJsonPath, _worldScale, _originLat, _originLon);
            }

            if (GUILayout.Button("Limpar Rede Viária", GUILayout.Height(26f)))
            {
                ClearRoadNetworkInActiveOrTargetScene();
            }

            GUI.enabled = true;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Saia do Play Mode para executar operações de construção de cena.", MessageType.Warning);
            }

            if (_lastReport.RoadsImported > 0)
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(
                    $"Estradas importadas: {_lastReport.RoadsImported} (Trunk/Primary={_lastReport.TrunkPrimaryCount}, Secondary={_lastReport.SecondaryCount}, Tertiary/Unclassified={_lastReport.TertiaryUnclassifiedCount}, Terra/Ground={_lastReport.UnpavedOrDirtCount})\n" +
                    $"Chunks de malha combinados: {_lastReport.CombinedMeshChunkCount}\n" +
                    $"Edifícios blockout: {_lastReport.BlockoutBuildingCount}\n" +
                    $"Spawn Hiace: '{_lastReport.SpawnRoadName}' em {_lastReport.HiaceSpawnPosition}",
                    MessageType.None);
            }
        }

        public static RealMapBuildReport BuildRealMapScene(
            string geoJsonAssetPath = DefaultGeoJsonPath,
            float worldScale = 0.40f,
            double originLat = DefaultOriginLat,
            double originLon = DefaultOriginLon,
            bool generateBlockout = true,
            bool updateBuildSettings = true)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[Quadradinho] Saia do Play Mode antes de gerar 03_Luanda_RealMap.");
                return default;
            }

            string fullPath = ResolveProjectPath(geoJsonAssetPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"GeoJSON não encontrado em: {fullPath}");
            }

            MaterialsBundle mats = LoadMaterials();
            List<RoadFeatureData> roads = ParseGeoJsonRoads(fullPath, worldScale, originLat, originLon);
            if (roads.Count == 0)
            {
                throw new InvalidDataException("Nenhuma Feature LineString com properties.highway foi encontrada no GeoJSON.");
            }

            ResetGeneratedMeshesFolder();

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Light dirLight = SetupLuandaLighting();
            var clockGo = new GameObject("LuandaGameClock");
            var gameClock = clockGo.AddComponent<LuandaGameClock>();

            Bounds mapBounds = ComputeRoadsBounds(roads);
            CreateGroundPlane(mapBounds, mats.Ground);

            int meshChunks = 0;
            BuildRoadNetwork(roads, mats, out int trunkPrimary, out int secondary, out int tertiary, out int unpavedCount, ref meshChunks);

            // Find spawn avenue near Mutamba (0, 0, 0) & snap 4 real BusStopSO coordinates
            SnapResult hiaceSnap = FindHiaceSpawnNearMutamba(roads);
            var stopSnaps = new SnapResult[LuandaCentralStops.Length];
            for (int i = 0; i < LuandaCentralStops.Length; i++)
            {
                Vector3 projected = ProjectLonLat(LuandaCentralStops[i].Lon, LuandaCentralStops[i].Lat, originLon, originLat, worldScale);
                stopSnaps[i] = SnapToNearestRoad(projected, roads, preferPrimaryOrSecondary: false);
            }

            int buildingCount = 0;
            if (generateBlockout)
            {
                buildingCount = BuildUrbanBlockoutInternal(roads, mapBounds, hiaceSnap.Point, stopSnaps, mats, ref meshChunks);
            }

            GameObject hiaceGo = SpawnHiaceAndCameras(hiaceSnap, out HiaceWheelController wheelCtrl,
                out HiaceFuelSystem fuelSys, out HiaceInputReader inputReader, out HiaceCameraController camCtrl,
                out VehicleQualityComponent playerQual, out AIConductorBehavior playerCond);

            StopZoneController[] stopZones = BuildPlayableStops(stopSnaps, gameClock);
            WireBoardingResolverAndUgs(gameClock, dirLight, playerCond, playerFuelSystem: fuelSys, playerQual, stopZones);
            WireHud(wheelCtrl, fuelSys, inputReader, camCtrl, gameClock, playerCond, playerQual,
                UnityEngine.Object.FindAnyObjectByType<BoardingResolverComponent>());

            EnsureFolder("Assets/_Project", "Scenes");
            EditorSceneManager.SaveScene(scene, RealMapScenePath);

            if (updateBuildSettings)
            {
                EnsureSceneInBuildSettings(RealMapScenePath);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

            Quaternion spawnRot = hiaceGo != null ? hiaceGo.transform.rotation : Quaternion.identity;
            Vector3 spawnPos = hiaceGo != null ? hiaceGo.transform.position : Vector3.zero;
            var report = new RealMapBuildReport(
                roads.Count, trunkPrimary, secondary, tertiary, unpavedCount,
                meshChunks, buildingCount, spawnPos, spawnRot, hiaceSnap.RoadName);

            Debug.Log($"[Quadradinho] 03_Luanda_RealMap gerado: {roads.Count} estradas, {meshChunks} chunks combinados, {buildingCount} edifícios blockout. Spawn Hiace em '{hiaceSnap.RoadName}' ({spawnPos}).");
            return report;
        }

        public static void GenerateBlockoutOnly(
            string geoJsonAssetPath = DefaultGeoJsonPath,
            float worldScale = 0.40f,
            double originLat = DefaultOriginLat,
            double originLon = DefaultOriginLon)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[Quadradinho] Saia do Play Mode antes de gerar o blockout urbano.");
                return;
            }

            Scene active = SceneManager.GetActiveScene();
            if (active.path != RealMapScenePath && File.Exists(ResolveProjectPath(RealMapScenePath)))
            {
                active = EditorSceneManager.OpenScene(RealMapScenePath, OpenSceneMode.Single);
            }

            string fullPath = ResolveProjectPath(geoJsonAssetPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"GeoJSON não encontrado em: {fullPath}");
            }

            MaterialsBundle mats = LoadMaterials();
            List<RoadFeatureData> roads = ParseGeoJsonRoads(fullPath, worldScale, originLat, originLon);
            Bounds mapBounds = ComputeRoadsBounds(roads);

            SnapResult hiaceSnap = FindHiaceSpawnNearMutamba(roads);
            var stopSnaps = new SnapResult[LuandaCentralStops.Length];
            for (int i = 0; i < LuandaCentralStops.Length; i++)
            {
                Vector3 projected = ProjectLonLat(LuandaCentralStops[i].Lon, LuandaCentralStops[i].Lat, originLon, originLat, worldScale);
                stopSnaps[i] = SnapToNearestRoad(projected, roads, preferPrimaryOrSecondary: false);
            }

            DestroyExistingGameObject("Luanda_UrbanBlockout");
            EnsureFolder("Assets/_Project/Data/Maps", "GeneratedMeshes");
            int meshChunks = 0;
            int buildingCount = BuildUrbanBlockoutInternal(roads, mapBounds, hiaceSnap.Point, stopSnaps, mats, ref meshChunks);

            EditorSceneManager.MarkSceneDirty(active);
            EditorSceneManager.SaveScene(active, RealMapScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Quadradinho] Blockout urbano regenerado: {buildingCount} edifícios + 4 marcos ({meshChunks} chunks combinados).");
        }

        public static void ClearRoadNetworkInActiveOrTargetScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[Quadradinho] Saia do Play Mode antes de limpar a rede viária.");
                return;
            }

            Scene active = SceneManager.GetActiveScene();
            if (active.path != RealMapScenePath && File.Exists(ResolveProjectPath(RealMapScenePath)))
            {
                active = EditorSceneManager.OpenScene(RealMapScenePath, OpenSceneMode.Single);
            }

            DestroyExistingGameObject("Luanda_RoadNetwork");
            DestroyExistingGameObject("Luanda_UrbanBlockout");
            DestroyExistingGameObject("Luanda_Ground");

            if (AssetDatabase.IsValidFolder(GeneratedMeshesFolder))
            {
                AssetDatabase.DeleteAsset(GeneratedMeshesFolder);
            }

            EditorSceneManager.MarkSceneDirty(active);
            if (active.path == RealMapScenePath)
            {
                EditorSceneManager.SaveScene(active, RealMapScenePath);
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[Quadradinho] Rede viária, blockout e malhas geradas removidos com sucesso.");
        }

        private static List<RoadFeatureData> ParseGeoJsonRoads(string fullPath, float worldScale, double originLat, double originLon)
        {
            string rawJson = File.ReadAllText(fullPath, Encoding.UTF8);
            JObject root = JObject.Parse(rawJson);
            var features = root["features"] as JArray;
            var result = new List<RoadFeatureData>(features != null ? features.Count : 0);
            if (features == null) return result;

            foreach (JToken featureToken in features)
            {
                if (!(featureToken is JObject featureObj)) continue;
                var geometry = featureObj["geometry"] as JObject;
                var properties = featureObj["properties"] as JObject;
                if (geometry == null || properties == null) continue;

                string geomType = geometry["type"]?.Value<string>();
                if (!string.Equals(geomType, "LineString", StringComparison.Ordinal)) continue;

                string highway = properties["highway"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(highway)) continue;

                var coords = geometry["coordinates"] as JArray;
                if (coords == null || coords.Count < 2) continue;

                string hwLower = highway.Trim().ToLowerInvariant();
                bool isRoundabout = string.Equals(properties["junction"]?.Value<string>(), "roundabout", StringComparison.OrdinalIgnoreCase);
                bool isBridge = string.Equals(properties["bridge"]?.Value<string>(), "yes", StringComparison.OrdinalIgnoreCase);
                bool isTunnel = string.Equals(properties["tunnel"]?.Value<string>(), "yes", StringComparison.OrdinalIgnoreCase);
                int layer = ParseFirstInt(properties["layer"], 0);
                int lanes = ParseFirstInt(properties["lanes"], 0);
                RoadHierarchyGroup hierarchy = ClassifyHierarchy(hwLower);
                float widthMeters = ResolveRoadWidth(hwLower, lanes);

                string rawSurface = properties["surface"]?.Value<string>() ?? "asphalt";
                RoadSurfaceKind surfaceKind = RoadSurfaceTag.ParseSurfaceKind(rawSurface);

                float baseY = ResolveBaseElevation(hierarchy, isRoundabout, isTunnel, layer);

                var projectedPts = new List<Vector3>(coords.Count);
                for (int i = 0; i < coords.Count; i++)
                {
                    if (!(coords[i] is JArray pt) || pt.Count < 2) continue;
                    double lon = pt[0].Value<double>();
                    double lat = pt[1].Value<double>();
                    Vector3 worldPt = ProjectLonLat(lon, lat, originLon, originLat, worldScale);
                    worldPt.y = baseY;

                    if (projectedPts.Count == 0 || Vector3.Distance(projectedPts[projectedPts.Count - 1], worldPt) >= 0.15f)
                    {
                        projectedPts.Add(worldPt);
                    }
                }

                if (projectedPts.Count < 2) continue;

                if (isBridge || layer > 0)
                {
                    projectedPts = SubdivideBridgeElevation(projectedPts, baseY);
                }

                result.Add(new RoadFeatureData
                {
                    RoadName = properties["name"]?.Value<string>() ?? hwLower,
                    Highway = hwLower,
                    Lanes = lanes > 0 ? lanes : EstimateFallbackLanes(hwLower),
                    WidthMeters = widthMeters,
                    Hierarchy = hierarchy,
                    SurfaceKind = surfaceKind,
                    RawSurface = rawSurface,
                    IsRoundabout = isRoundabout,
                    IsBridge = isBridge,
                    IsTunnel = isTunnel,
                    Layer = layer,
                    Points = projectedPts.ToArray(),
                    BaseY = baseY
                });
            }

            return result;
        }

        private static Vector3 ProjectLonLat(double lon, double lat, double originLon, double originLat, float worldScale)
        {
            double cosLat0 = Math.Cos(originLat * Math.PI / 180.0);
            float x = (float)((lon - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
            float z = (float)((lat - originLat) * MetersPerDegreeLat * worldScale);
            return new Vector3(x, 0f, z);
        }

        private static RoadHierarchyGroup ClassifyHierarchy(string highwayLower)
        {
            if (highwayLower == "trunk" || highwayLower == "trunk_link" ||
                highwayLower == "primary" || highwayLower == "primary_link")
            {
                return RoadHierarchyGroup.TrunkPrimary;
            }

            if (highwayLower == "secondary" || highwayLower == "secondary_link")
            {
                return RoadHierarchyGroup.Secondary;
            }

            return RoadHierarchyGroup.TertiaryUnclassified;
        }

        private static float ResolveRoadWidth(string highwayLower, int explicitLanes)
        {
            if (explicitLanes > 0)
            {
                return explicitLanes * 3.5f;
            }

            if (highwayLower == "trunk" || highwayLower == "primary")
            {
                return 12f;
            }

            if (highwayLower == "secondary")
            {
                return 9f;
            }

            return 7f;
        }

        private static int EstimateFallbackLanes(string highwayLower)
        {
            if (highwayLower == "trunk" || highwayLower == "primary") return 3;
            if (highwayLower == "secondary") return 2;
            return 2;
        }

        private static float ResolveBaseElevation(RoadHierarchyGroup hierarchy, bool isRoundabout, bool isTunnel, int layer)
        {
            if (isTunnel || layer < 0)
            {
                // Always stay strictly above Luanda_Ground (Y = -0.08f) so continuous terrain collider never blocks driving.
                return -0.015f;
            }

            if (isRoundabout || hierarchy == RoadHierarchyGroup.TrunkPrimary)
            {
                return 0.02f;
            }

            return hierarchy == RoadHierarchyGroup.Secondary ? 0.01f : 0.00f;
        }

        private static List<Vector3> SubdivideBridgeElevation(List<Vector3> points, float baseY)
        {
            float totalLen = 0f;
            for (int i = 1; i < points.Count; i++)
            {
                totalLen += Vector3.Distance(points[i - 1], points[i]);
            }

            float peakOffset = Mathf.Clamp(totalLen * 0.14f, 0.35f, 3.4f);
            const int targetSteps = 6;
            var resampled = new List<Vector3>(targetSteps + 1);

            for (int step = 0; step <= targetSteps; step++)
            {
                float t = step / (float)targetSteps;
                Vector3 sample = SamplePolylineAtNormalizedDistance(points, totalLen, t);
                sample.y = baseY + peakOffset * Mathf.Sin(Mathf.PI * t);
                resampled.Add(sample);
            }

            return resampled;
        }

        private static Vector3 SamplePolylineAtNormalizedDistance(List<Vector3> points, float totalLen, float t)
        {
            if (totalLen <= 0.001f || points.Count == 1) return points[0];
            float targetDist = Mathf.Clamp01(t) * totalLen;
            float walked = 0f;

            for (int i = 1; i < points.Count; i++)
            {
                float seg = Vector3.Distance(points[i - 1], points[i]);
                if (walked + seg >= targetDist)
                {
                    float localT = seg > 0.0001f ? (targetDist - walked) / seg : 0f;
                    return Vector3.Lerp(points[i - 1], points[i], localT);
                }
                walked += seg;
            }

            return points[points.Count - 1];
        }

        private static void BuildRoadNetwork(
            List<RoadFeatureData> roads,
            MaterialsBundle mats,
            out int trunkPrimaryCount,
            out int secondaryCount,
            out int tertiaryCount,
            out int unpavedOrDirtCount,
            ref int meshChunkCount)
        {
            trunkPrimaryCount = 0;
            secondaryCount = 0;
            tertiaryCount = 0;
            unpavedOrDirtCount = 0;

            var root = new GameObject("Luanda_RoadNetwork");
            root.isStatic = true;

            var groupRoots = new Dictionary<RoadHierarchyGroup, Transform>
            {
                [RoadHierarchyGroup.TrunkPrimary] = CreateChild(root.transform, "Trunk_Primary", isStatic: true).transform,
                [RoadHierarchyGroup.Secondary] = CreateChild(root.transform, "Secondary", isStatic: true).transform,
                [RoadHierarchyGroup.TertiaryUnclassified] = CreateChild(root.transform, "Tertiary_Unclassified", isStatic: true).transform
            };

            var splineContainers = new Dictionary<RoadHierarchyGroup, (SplineContainer container, List<Spline> splines)>
            {
                [RoadHierarchyGroup.TrunkPrimary] = (CreateSplineContainer(groupRoots[RoadHierarchyGroup.TrunkPrimary], "Splines_Trunk_Primary"), new List<Spline>()),
                [RoadHierarchyGroup.Secondary] = (CreateSplineContainer(groupRoots[RoadHierarchyGroup.Secondary], "Splines_Secondary"), new List<Spline>()),
                [RoadHierarchyGroup.TertiaryUnclassified] = (CreateSplineContainer(groupRoots[RoadHierarchyGroup.TertiaryUnclassified], "Splines_Tertiary_Unclassified"), new List<Spline>())
            };

            var surfaceChunks = new Dictionary<(RoadHierarchyGroup hierarchy, RoadSurfaceKind surface), ChunkAccumulator>();
            var curbChunks = new Dictionary<RoadHierarchyGroup, ChunkAccumulator>();
            var laneLineChunks = new Dictionary<RoadHierarchyGroup, ChunkAccumulator>();

            foreach (RoadHierarchyGroup grp in Enum.GetValues(typeof(RoadHierarchyGroup)))
            {
                curbChunks[grp] = new ChunkAccumulator();
                laneLineChunks[grp] = new ChunkAccumulator();
            }

            foreach (RoadFeatureData road in roads)
            {
                switch (road.Hierarchy)
                {
                    case RoadHierarchyGroup.TrunkPrimary:
                        trunkPrimaryCount++;
                        break;
                    case RoadHierarchyGroup.Secondary:
                        secondaryCount++;
                        break;
                    default:
                        tertiaryCount++;
                        break;
                }

                if (road.SurfaceKind != RoadSurfaceKind.Asphalt)
                {
                    unpavedOrDirtCount++;
                }

                // 1. Add spline to Unity.Splines container for this hierarchy
                var spline = new Spline();
                for (int p = 0; p < road.Points.Length; p++)
                {
                    Vector3 pt = road.Points[p];
                    spline.Add(new BezierKnot(new float3(pt.x, pt.y, pt.z)), TangentMode.Linear);
                }
                spline.Closed = false;
                splineContainers[road.Hierarchy].splines.Add(spline);

                // 2. Build clean procedural road deck mesh
                Mesh deckMesh = BuildRibbonMesh(road.Points, road.WidthMeters, road.WidthMeters * 0.25f, 6f);
                if (deckMesh != null && deckMesh.vertexCount > 0)
                {
                    var key = (road.Hierarchy, road.SurfaceKind);
                    if (!surfaceChunks.TryGetValue(key, out ChunkAccumulator acc))
                    {
                        acc = new ChunkAccumulator
                        {
                            SurfaceKind = road.SurfaceKind,
                            RawSurface = road.RawSurface,
                            RepresentativeHighway = road.Highway
                        };
                        surfaceChunks[key] = acc;
                    }

                    acc.LanesSum += road.Lanes;
                    acc.SegmentCount++;
                    AddMeshWithChunkFlush(
                        acc, deckMesh,
                        groupRoots[road.Hierarchy],
                        $"RoadMesh_{road.Hierarchy}_{road.SurfaceKind}",
                        road.SurfaceKind == RoadSurfaceKind.Asphalt ? mats.Asphalt : mats.Ground,
                        withCollider: true,
                        attachSurfaceTag: true,
                        ref meshChunkCount);
                }

                // 3. Build curbs / shoulders
                Mesh curbMesh = BuildCurbMeshes(road.Points, road.WidthMeters, curbWidth: 0.55f, curbHeight: 0.06f);
                if (curbMesh != null && curbMesh.vertexCount > 0)
                {
                    AddMeshWithChunkFlush(
                        curbChunks[road.Hierarchy], curbMesh,
                        groupRoots[road.Hierarchy],
                        $"CurbMesh_{road.Hierarchy}",
                        mats.Curb,
                        withCollider: false,
                        attachSurfaceTag: false,
                        ref meshChunkCount);
                }

                // 4. Center dashed lane markings on trunk / primary / secondary
                bool drawsCenterLine = road.Highway == "trunk" || road.Highway == "primary" || road.Highway == "secondary";
                if (drawsCenterLine)
                {
                    Mesh dashMesh = BuildCenterDashLinesMesh(road.Points, dashWidth: 0.22f, dashLength: 3.2f, gapLength: 4.3f, verticalOffset: 0.014f);
                    if (dashMesh != null && dashMesh.vertexCount > 0)
                    {
                        AddMeshWithChunkFlush(
                            laneLineChunks[road.Hierarchy], dashMesh,
                            groupRoots[road.Hierarchy],
                            $"LaneLineMesh_{road.Hierarchy}",
                            mats.LaneLine,
                            withCollider: false,
                            attachSurfaceTag: false,
                            ref meshChunkCount);
                    }
                }
            }

            foreach (KeyValuePair<RoadHierarchyGroup, (SplineContainer container, List<Spline> splines)> kvp in splineContainers)
            {
                kvp.Value.container.Splines = kvp.Value.splines.ToArray();
                EditorUtility.SetDirty(kvp.Value.container);
            }

            foreach (KeyValuePair<(RoadHierarchyGroup hierarchy, RoadSurfaceKind surface), ChunkAccumulator> kvp in surfaceChunks)
            {
                FlushChunkAccumulator(
                    kvp.Value,
                    groupRoots[kvp.Key.hierarchy],
                    $"RoadMesh_{kvp.Key.hierarchy}_{kvp.Key.surface}",
                    kvp.Key.surface == RoadSurfaceKind.Asphalt ? mats.Asphalt : mats.Ground,
                    withCollider: true,
                    attachSurfaceTag: true,
                    ref meshChunkCount);
            }

            foreach (RoadHierarchyGroup grp in Enum.GetValues(typeof(RoadHierarchyGroup)))
            {
                FlushChunkAccumulator(
                    curbChunks[grp], groupRoots[grp], $"CurbMesh_{grp}",
                    mats.Curb, withCollider: false, attachSurfaceTag: false, ref meshChunkCount);
                FlushChunkAccumulator(
                    laneLineChunks[grp], groupRoots[grp], $"LaneLineMesh_{grp}",
                    mats.LaneLine, withCollider: false, attachSurfaceTag: false, ref meshChunkCount);
            }
        }

        private static void AddMeshWithChunkFlush(
            ChunkAccumulator acc,
            Mesh pieceMesh,
            Transform parent,
            string chunkPrefix,
            Material material,
            bool withCollider,
            bool attachSurfaceTag,
            ref int chunkCounter)
        {
            if (acc.PendingVertexCount + pieceMesh.vertexCount > MaxVerticesPerCombinedChunk && acc.PendingMeshes.Count > 0)
            {
                FlushChunkAccumulator(acc, parent, chunkPrefix, material, withCollider, attachSurfaceTag, ref chunkCounter);
            }

            acc.PendingMeshes.Add(pieceMesh);
            acc.PendingVertexCount += pieceMesh.vertexCount;
        }

        private static void FlushChunkAccumulator(
            ChunkAccumulator acc,
            Transform parent,
            string chunkPrefix,
            Material material,
            bool withCollider,
            bool attachSurfaceTag,
            ref int chunkCounter)
        {
            if (acc.PendingMeshes.Count == 0) return;

            var combine = new CombineInstance[acc.PendingMeshes.Count];
            for (int i = 0; i < acc.PendingMeshes.Count; i++)
            {
                combine[i] = new CombineInstance
                {
                    mesh = acc.PendingMeshes[i],
                    transform = Matrix4x4.identity
                };
            }

            var combinedMesh = new Mesh
            {
                indexFormat = IndexFormat.UInt16,
                name = $"{chunkPrefix}_{chunkCounter:00}"
            };
            combinedMesh.CombineMeshes(combine, mergeSubMeshes: true, useMatrices: false);
            combinedMesh.RecalculateBounds();

            for (int i = 0; i < acc.PendingMeshes.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(acc.PendingMeshes[i]);
            }
            acc.PendingMeshes.Clear();
            acc.PendingVertexCount = 0;

            string meshAssetPath = $"{GeneratedMeshesFolder}/{combinedMesh.name}.asset";
            AssetDatabase.CreateAsset(combinedMesh, meshAssetPath);

            var chunkGo = CreateChild(parent, combinedMesh.name, isStatic: true);
            var mf = chunkGo.AddComponent<MeshFilter>();
            mf.sharedMesh = combinedMesh;

            var mr = chunkGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;

            if (withCollider)
            {
                var mc = chunkGo.AddComponent<MeshCollider>();
                mc.sharedMesh = combinedMesh;
            }

            if (attachSurfaceTag)
            {
                var tag = chunkGo.AddComponent<RoadSurfaceTag>();
                int avgLanes = acc.SegmentCount > 0 ? Mathf.Max(1, Mathf.RoundToInt(acc.LanesSum / (float)acc.SegmentCount)) : 2;
                tag.Configure(acc.SurfaceKind, acc.RawSurface, acc.RepresentativeHighway, avgLanes, acc.SegmentCount);
            }

            chunkCounter++;
        }

        private static Mesh BuildRibbonMesh(Vector3[] points, float width, float uScale, float vMetersPerTile)
        {
            if (points == null || points.Length < 2) return null;

            int count = points.Length;
            var verts = new Vector3[count * 2];
            var normals = new Vector3[count * 2];
            var uvs = new Vector2[count * 2];
            var tris = new int[(count - 1) * 6];
            float halfW = width * 0.5f;
            float dist = 0f;

            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    dist += Vector3.Distance(points[i - 1], points[i]);
                }

                Vector3 right = ComputeMiterRight(points, i, halfW);
                verts[i * 2] = points[i] - right;
                verts[i * 2 + 1] = points[i] + right;
                normals[i * 2] = Vector3.up;
                normals[i * 2 + 1] = Vector3.up;

                float v = dist / Mathf.Max(0.5f, vMetersPerTile);
                uvs[i * 2] = new Vector2(0f, v);
                uvs[i * 2 + 1] = new Vector2(Mathf.Max(1f, uScale), v);

                if (i < count - 1)
                {
                    int vIdx = i * 2;
                    int tIdx = i * 6;
                    tris[tIdx] = vIdx;
                    tris[tIdx + 1] = vIdx + 2;
                    tris[tIdx + 2] = vIdx + 1;

                    tris[tIdx + 3] = vIdx + 1;
                    tris[tIdx + 4] = vIdx + 2;
                    tris[tIdx + 5] = vIdx + 3;
                }
            }

            var mesh = new Mesh();
            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = tris;
            return mesh;
        }

        private static Mesh BuildCurbMeshes(Vector3[] points, float roadWidth, float curbWidth, float curbHeight)
        {
            if (points == null || points.Length < 2) return null;

            int count = points.Length;
            float halfRoad = roadWidth * 0.5f;
            float outerOffset = halfRoad + curbWidth;

            var verts = new List<Vector3>(count * 4);
            var normals = new List<Vector3>(count * 4);
            var uvs = new List<Vector2>(count * 4);
            var tris = new List<int>((count - 1) * 12);

            for (int side = -1; side <= 1; side += 2)
            {
                int baseVertexOffset = verts.Count;
                float dist = 0f;

                for (int i = 0; i < count; i++)
                {
                    if (i > 0) dist += Vector3.Distance(points[i - 1], points[i]);

                    Vector3 unitMiter = ComputeMiterRight(points, i, 1f);
                    Vector3 inner = points[i] + unitMiter * (side * halfRoad) + new Vector3(0f, curbHeight, 0f);
                    Vector3 outer = points[i] + unitMiter * (side * outerOffset) + new Vector3(0f, curbHeight, 0f);

                    if (side > 0)
                    {
                        verts.Add(inner);
                        verts.Add(outer);
                    }
                    else
                    {
                        verts.Add(outer);
                        verts.Add(inner);
                    }

                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);
                    float v = dist / 4f;
                    uvs.Add(new Vector2(0f, v));
                    uvs.Add(new Vector2(1f, v));

                    if (i < count - 1)
                    {
                        int vIdx = baseVertexOffset + i * 2;
                        tris.Add(vIdx);
                        tris.Add(vIdx + 2);
                        tris.Add(vIdx + 1);
                        tris.Add(vIdx + 1);
                        tris.Add(vIdx + 2);
                        tris.Add(vIdx + 3);
                    }
                }
            }

            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            return mesh;
        }

        private static Mesh BuildCenterDashLinesMesh(
            Vector3[] points,
            float dashWidth,
            float dashLength,
            float gapLength,
            float verticalOffset)
        {
            if (points == null || points.Length < 2) return null;

            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            float halfW = dashWidth * 0.5f;
            float cycle = dashLength + gapLength;

            for (int i = 0; i < points.Length - 1; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[i + 1];
                Vector3 delta = b - a;
                float segLen = delta.magnitude;
                if (segLen < dashLength * 0.6f) continue;

                Vector3 dir = delta / segLen;
                Vector3 flatDir = new Vector3(dir.x, 0f, dir.z);
                if (flatDir.sqrMagnitude < 0.0001f) continue;
                flatDir.Normalize();
                Vector3 right = new Vector3(flatDir.z, 0f, -flatDir.x) * halfW;

                float cursor = 0.5f;
                while (cursor + dashLength <= segLen)
                {
                    Vector3 p0 = a + dir * cursor + new Vector3(0f, verticalOffset, 0f);
                    Vector3 p1 = a + dir * (cursor + dashLength) + new Vector3(0f, verticalOffset, 0f);

                    int idx = verts.Count;
                    verts.Add(p0 - right);
                    verts.Add(p0 + right);
                    verts.Add(p1 - right);
                    verts.Add(p1 + right);

                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);
                    normals.Add(Vector3.up);

                    uvs.Add(new Vector2(0f, 0f));
                    uvs.Add(new Vector2(1f, 0f));
                    uvs.Add(new Vector2(0f, 1f));
                    uvs.Add(new Vector2(1f, 1f));

                    tris.Add(idx);
                    tris.Add(idx + 2);
                    tris.Add(idx + 1);
                    tris.Add(idx + 1);
                    tris.Add(idx + 2);
                    tris.Add(idx + 3);

                    cursor += cycle;
                }
            }

            if (verts.Count == 0) return null;

            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            return mesh;
        }

        private static Vector3 ComputeMiterRight(Vector3[] points, int index, float halfWidth)
        {
            Vector3 fwdPrev = index > 0 ? FlattenDir(points[index] - points[index - 1]) : Vector3.zero;
            Vector3 fwdNext = index < points.Length - 1 ? FlattenDir(points[index + 1] - points[index]) : Vector3.zero;

            Vector3 dir;
            if (fwdPrev.sqrMagnitude > 0.0001f && fwdNext.sqrMagnitude > 0.0001f)
            {
                Vector3 nPrev = new Vector3(fwdPrev.z, 0f, -fwdPrev.x);
                Vector3 nNext = new Vector3(fwdNext.z, 0f, -fwdNext.x);
                Vector3 avg = (nPrev + nNext);
                if (avg.sqrMagnitude < 0.0001f)
                {
                    return nNext * halfWidth;
                }

                avg.Normalize();
                float dot = Mathf.Max(0.55f, Vector3.Dot(avg, nNext));
                float scale = Mathf.Min(1.75f, 1f / dot);
                return avg * (halfWidth * scale);
            }

            dir = fwdNext.sqrMagnitude > 0.0001f ? fwdNext : fwdPrev;
            if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
            return new Vector3(dir.z, 0f, -dir.x) * halfWidth;
        }

        private static Vector3 FlattenDir(Vector3 v)
        {
            v.y = 0f;
            float mag = v.magnitude;
            return mag > 0.0001f ? v / mag : Vector3.zero;
        }

        private static Bounds ComputeRoadsBounds(List<RoadFeatureData> roads)
        {
            bool initialized = false;
            Bounds bounds = default;
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (!initialized)
                    {
                        bounds = new Bounds(pts[i], Vector3.zero);
                        initialized = true;
                    }
                    else
                    {
                        bounds.Encapsulate(pts[i]);
                    }
                }
            }
            return initialized ? bounds : new Bounds(Vector3.zero, new Vector3(1000f, 10f, 1000f));
        }

        private static void CreateGroundPlane(Bounds mapBounds, Material groundMat)
        {
            float sizeX = mapBounds.size.x + 520f;
            float sizeZ = mapBounds.size.z + 520f;
            Vector3 center = new Vector3(mapBounds.center.x, GroundElevationY, mapBounds.center.z);

            float hx = sizeX * 0.5f;
            float hz = sizeZ * 0.5f;
            const int cells = 16;
            int vertCount = (cells + 1) * (cells + 1);
            var verts = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var tris = new int[cells * cells * 6];
            float uTiles = sizeX / 24f;
            float vTiles = sizeZ / 24f;

            for (int gz = 0; gz <= cells; gz++)
            {
                float tz = gz / (float)cells;
                float pz = Mathf.Lerp(-hz, hz, tz);
                for (int gx = 0; gx <= cells; gx++)
                {
                    float tx = gx / (float)cells;
                    int vIdx = gz * (cells + 1) + gx;
                    verts[vIdx] = new Vector3(Mathf.Lerp(-hx, hx, tx), 0f, pz);
                    normals[vIdx] = Vector3.up;
                    uvs[vIdx] = new Vector2(tx * uTiles, tz * vTiles);
                }
            }

            int triIdx = 0;
            for (int gz = 0; gz < cells; gz++)
            {
                for (int gx = 0; gx < cells; gx++)
                {
                    int bl = gz * (cells + 1) + gx;
                    int br = bl + 1;
                    int tl = bl + (cells + 1);
                    int tr = tl + 1;
                    tris[triIdx++] = bl;
                    tris[triIdx++] = tl;
                    tris[triIdx++] = br;
                    tris[triIdx++] = br;
                    tris[triIdx++] = tl;
                    tris[triIdx++] = tr;
                }
            }

            var mesh = new Mesh { name = "Luanda_Ground_Mesh", indexFormat = IndexFormat.UInt16 };
            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();

            AssetDatabase.CreateAsset(mesh, $"{GeneratedMeshesFolder}/Luanda_Ground_Mesh.asset");

            var go = new GameObject("Luanda_Ground");
            go.transform.position = center;
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = groundMat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;

            var tag = go.AddComponent<RoadSurfaceTag>();
            tag.Configure(RoadSurfaceKind.Ground, "ground", "terrain", 1, 1);
        }

        private static SnapResult FindHiaceSpawnNearMutamba(List<RoadFeatureData> roads)
        {
            // Prefer Trunk/Primary/Secondary avenues closest to Mutamba origin (0,0,0) with usable span
            SnapResult bestMajor = SnapToNearestRoad(Vector3.zero, roads, preferPrimaryOrSecondary: true);
            if (bestMajor.Found)
            {
                return bestMajor;
            }

            return SnapToNearestRoad(Vector3.zero, roads, preferPrimaryOrSecondary: false);
        }

        private static SnapResult SnapToNearestRoad(Vector3 target, List<RoadFeatureData> roads, bool preferPrimaryOrSecondary)
        {
            var best = new SnapResult { Found = false, DistanceSq = float.MaxValue };

            for (int r = 0; r < roads.Count; r++)
            {
                RoadFeatureData road = roads[r];
                if (preferPrimaryOrSecondary && road.Hierarchy == RoadHierarchyGroup.TertiaryUnclassified)
                {
                    continue;
                }

                Vector3[] pts = road.Points;
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    Vector3 seg = b - a;
                    Vector2 seg2D = new Vector2(seg.x, seg.z);
                    float segLenSq = seg2D.sqrMagnitude;
                    if (segLenSq < 1.0f) continue;

                    Vector2 toTarget = new Vector2(target.x - a.x, target.z - a.z);
                    float t = Mathf.Clamp01(Vector2.Dot(toTarget, seg2D) / segLenSq);
                    Vector3 closest = Vector3.Lerp(a, b, t);

                    float dx = closest.x - target.x;
                    float dz = closest.z - target.z;
                    float dSq = dx * dx + dz * dz;

                    // Slight preference against single-lane tight links when finding main avenue spawn near Mutamba
                    float weight = preferPrimaryOrSecondary && road.Highway.EndsWith("_link") ? dSq * 2.25f : dSq;
                    if (weight < best.DistanceSq)
                    {
                        Vector3 fwd = FlattenDir(seg);
                        if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;

                        best = new SnapResult
                        {
                            Found = true,
                            Point = closest,
                            TangentForward = fwd,
                            RoadHalfWidth = road.WidthMeters * 0.5f,
                            SurfaceY = closest.y,
                            RoadName = road.RoadName,
                            DistanceSq = weight
                        };
                    }
                }
            }

            return best;
        }

        private static int BuildUrbanBlockoutInternal(
            List<RoadFeatureData> roads,
            Bounds mapBounds,
            Vector3 hiaceSpawnPoint,
            SnapResult[] stopSnaps,
            MaterialsBundle mats,
            ref int meshChunkCount)
        {
            var blockoutRoot = new GameObject("Luanda_UrbanBlockout");
            blockoutRoot.isStatic = true;

            // 1. Place Terminal Shelters beside the 4 real stops
            for (int i = 0; i < stopSnaps.Length; i++)
            {
                SnapResult snap = stopSnaps[i];
                if (!snap.Found) continue;

                Vector3 right = Vector3.Cross(Vector3.up, snap.TangentForward).normalized;
                Vector3 bayPos = snap.Point + right * (snap.RoadHalfWidth + 2.6f);
                bayPos.y = snap.SurfaceY;

                var bayGo = CreateChild(blockoutRoot.transform, LuandaCentralStops[i].BayName, isStatic: true);
                bayGo.transform.position = bayPos;
                bayGo.transform.rotation = Quaternion.LookRotation(snap.TangentForward, Vector3.up);

                CreateStaticBox(bayGo.transform, "PillarFront", new Vector3(0f, 1.8f, 3.8f), new Vector3(0.35f, 3.6f, 0.35f), mats.CandongueiroBlue, true);
                CreateStaticBox(bayGo.transform, "PillarBack", new Vector3(0f, 1.8f, -3.8f), new Vector3(0.35f, 3.6f, 0.35f), mats.CandongueiroBlue, true);
                CreateStaticBox(bayGo.transform, "ShelterRoof", new Vector3(0.4f, 3.65f, 0f), new Vector3(3.0f, 0.25f, 8.4f), mats.BodyWhite, true);
            }

            // 2. Spatial occupancy grid so no building ever intrudes on any street or bus stop
            const float cellSize = 15f;
            float minX = mapBounds.min.x - 30f;
            float minZ = mapBounds.min.z - 30f;
            int cols = Mathf.Clamp(Mathf.CeilToInt((mapBounds.size.x + 60f) / cellSize), 1, 512);
            int rows = Mathf.Clamp(Mathf.CeilToInt((mapBounds.size.z + 60f) / cellSize), 1, 512);

            bool[] roadBlocked = new bool[cols * rows];
            bool[] urbanCorridorNear = new bool[cols * rows];

            for (int r = 0; r < roads.Count; r++)
            {
                RoadFeatureData road = roads[r];
                float clearRadius = road.WidthMeters * 0.5f + 7.5f;
                float corridorOuterRadius = road.Hierarchy == RoadHierarchyGroup.TrunkPrimary ? 48f : 32f;

                Vector3[] pts = road.Points;
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / (cellSize * 0.5f)));

                    for (int s = 0; s <= steps; s++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, s / (float)steps);
                        MarkGridDisc(roadBlocked, cols, rows, minX, minZ, cellSize, p.x, p.z, clearRadius);
                        MarkGridDisc(urbanCorridorNear, cols, rows, minX, minZ, cellSize, p.x, p.z, corridorOuterRadius);
                    }
                }
            }

            MarkGridDisc(roadBlocked, cols, rows, minX, minZ, cellSize, hiaceSpawnPoint.x, hiaceSpawnPoint.z, 18f);
            for (int i = 0; i < stopSnaps.Length; i++)
            {
                if (stopSnaps[i].Found)
                {
                    MarkGridDisc(roadBlocked, cols, rows, minX, minZ, cellSize, stopSnaps[i].Point.x, stopSnaps[i].Point.z, 20f);
                }
            }

            var warmChunk = new ChunkAccumulator();
            var concreteChunk = new ChunkAccumulator();
            int placedCount = 0;

            for (int gx = 1; gx < cols - 1; gx++)
            {
                for (int gz = 1; gz < rows - 1; gz++)
                {
                    int idx = gz * cols + gx;
                    if (roadBlocked[idx] || !urbanCorridorNear[idx]) continue;

                    int hash = Mathf.Abs(gx * 73856093 ^ gz * 19349663);
                    if (hash % 100 >= 42) continue; // ~42% urban fill ratio around arteries for clean mobile budget

                    float cx = minX + (gx + 0.5f) * cellSize;
                    float cz = minZ + (gz + 0.5f) * cellSize;
                    float distFromMutamba = Mathf.Sqrt(cx * cx + cz * cz);

                    bool isDowntownTower = distFromMutamba < 260f && (hash % 5 == 0);
                    float widthX = 7.5f + (hash % 5);
                    float widthZ = 7.5f + ((hash / 7) % 5);
                    float height = isDowntownTower
                        ? 18f + (hash % 18)
                        : 5.5f + (hash % 10);

                    Mesh box = CreateTranslatedBoxMesh(new Vector3(cx, GroundElevationY + height * 0.5f, cz), new Vector3(widthX, height, widthZ));
                    bool useWarm = (hash % 2) == 0;
                    ChunkAccumulator targetAcc = useWarm ? warmChunk : concreteChunk;
                    Material mat = useWarm ? mats.BuildingWarm : mats.BuildingConcrete;

                    AddMeshWithChunkFlush(
                        targetAcc, box, blockoutRoot.transform,
                        useWarm ? "Blockout_Warm" : "Blockout_Concrete",
                        mat, withCollider: true, attachSurfaceTag: false, ref meshChunkCount);

                    placedCount++;
                }
            }

            FlushChunkAccumulator(warmChunk, blockoutRoot.transform, "Blockout_Warm", mats.BuildingWarm, true, false, ref meshChunkCount);
            FlushChunkAccumulator(concreteChunk, blockoutRoot.transform, "Blockout_Concrete", mats.BuildingConcrete, true, false, ref meshChunkCount);
            return placedCount;
        }

        private static void MarkGridDisc(
            bool[] grid,
            int cols,
            int rows,
            float minX,
            float minZ,
            float cellSize,
            float worldX,
            float worldZ,
            float radius)
        {
            int cMin = Mathf.Max(0, Mathf.FloorToInt((worldX - radius - minX) / cellSize));
            int cMax = Mathf.Min(cols - 1, Mathf.FloorToInt((worldX + radius - minX) / cellSize));
            int rMin = Mathf.Max(0, Mathf.FloorToInt((worldZ - radius - minZ) / cellSize));
            int rMax = Mathf.Min(rows - 1, Mathf.FloorToInt((worldZ + radius - minZ) / cellSize));
            float rSq = radius * radius;

            for (int gz = rMin; gz <= rMax; gz++)
            {
                float cz = minZ + (gz + 0.5f) * cellSize;
                float dz = cz - worldZ;
                for (int gx = cMin; gx <= cMax; gx++)
                {
                    float cx = minX + (gx + 0.5f) * cellSize;
                    float dx = cx - worldX;
                    if (dx * dx + dz * dz <= rSq)
                    {
                        grid[gz * cols + gx] = true;
                    }
                }
            }
        }

        private static Mesh CreateTranslatedBoxMesh(Vector3 center, Vector3 size)
        {
            Vector3 hx = new Vector3(size.x * 0.5f, 0f, 0f);
            Vector3 hy = new Vector3(0f, size.y * 0.5f, 0f);
            Vector3 hz = new Vector3(0f, 0f, size.z * 0.5f);

            // 6 faces * 4 vertices = 24 vertices (outward CW Unity front-face normals)
            var verts = new Vector3[]
            {
                // +Y (top)
                center - hx + hy - hz, center - hx + hy + hz, center + hx + hy + hz, center + hx + hy - hz,
                // -Y (bottom)
                center - hx - hy + hz, center - hx - hy - hz, center + hx - hy - hz, center + hx - hy + hz,
                // +Z (front)
                center - hx - hy + hz, center + hx - hy + hz, center + hx + hy + hz, center - hx + hy + hz,
                // -Z (back)
                center + hx - hy - hz, center - hx - hy - hz, center - hx + hy - hz, center + hx + hy - hz,
                // +X (right)
                center + hx - hy + hz, center + hx - hy - hz, center + hx + hy - hz, center + hx + hy + hz,
                // -X (left)
                center - hx - hy - hz, center - hx - hy + hz, center - hx + hy + hz, center - hx + hy - hz
            };

            var normals = new Vector3[]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up,
                Vector3.down, Vector3.down, Vector3.down, Vector3.down,
                Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward,
                Vector3.back, Vector3.back, Vector3.back, Vector3.back,
                Vector3.right, Vector3.right, Vector3.right, Vector3.right,
                Vector3.left, Vector3.left, Vector3.left, Vector3.left
            };

            var uvs = new Vector2[24];
            for (int f = 0; f < 6; f++)
            {
                int i = f * 4;
                uvs[i] = new Vector2(0f, 0f);
                uvs[i + 1] = new Vector2(1f, 0f);
                uvs[i + 2] = new Vector2(1f, 1f);
                uvs[i + 3] = new Vector2(0f, 1f);
            }

            var tris = new int[36];
            for (int f = 0; f < 6; f++)
            {
                int v = f * 4;
                int t = f * 6;
                tris[t] = v;
                tris[t + 1] = v + 1;
                tris[t + 2] = v + 2;
                tris[t + 3] = v;
                tris[t + 4] = v + 2;
                tris[t + 5] = v + 3;
            }

            return new Mesh
            {
                vertices = verts,
                normals = normals,
                uv = uvs,
                triangles = tris
            };
        }

        private static GameObject SpawnHiaceAndCameras(
            SnapResult spawnSnap,
            out HiaceWheelController wheelCtrl,
            out HiaceFuelSystem fuelSys,
            out HiaceInputReader inputReader,
            out HiaceCameraController camCtrl,
            out VehicleQualityComponent playerQual,
            out AIConductorBehavior playerCond)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HiacePrefabPath);
            if (prefab == null)
            {
                throw new FileNotFoundException($"Prefab ToyotaHiaceH200 não encontrado em {HiacePrefabPath}");
            }

            Vector3 forward = spawnSnap.Found && spawnSnap.TangentForward.sqrMagnitude > 0.001f
                ? spawnSnap.TangentForward
                : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            Vector3 spawnPos = (spawnSnap.Found ? spawnSnap.Point : Vector3.zero)
                + right * Mathf.Min(2.4f, Mathf.Max(1.2f, spawnSnap.RoadHalfWidth * 0.42f));
            spawnPos.y = (spawnSnap.Found ? spawnSnap.SurfaceY : 0.02f) + 0.14f;
            Quaternion spawnRot = Quaternion.LookRotation(forward, Vector3.up);

            var hiace = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            hiace.name = "ToyotaHiaceH200";
            hiace.transform.position = spawnPos;
            hiace.transform.rotation = spawnRot;

            wheelCtrl = hiace.GetComponent<HiaceWheelController>();
            fuelSys = hiace.GetComponent<HiaceFuelSystem>();
            inputReader = hiace.GetComponent<HiaceInputReader>();
            camCtrl = hiace.GetComponent<HiaceCameraController>();
            playerQual = hiace.GetComponent<VehicleQualityComponent>();
            playerCond = hiace.GetComponent<AIConductorBehavior>();

            if (fuelSys != null)
            {
                var pfSo = new SerializedObject(fuelSys);
                pfSo.FindProperty("passengerCount").intValue = 0;
                pfSo.ApplyModifiedPropertiesWithoutUndo();
            }

            Transform lookTarget = hiace.transform.Find("LookAtTarget");
            Transform cabinAnchor = hiace.transform.Find("CabinCameraAnchor");

            // Main Camera + CinemachineBrain (aligned with VerticalSliceSceneBuilder)
            var mainCamGo = new GameObject("Main Camera");
            mainCamGo.tag = "MainCamera";
            var cam = mainCamGo.AddComponent<Camera>();
            cam.fieldOfView = 62f;
            cam.nearClipPlane = 0.15f;
            cam.farClipPlane = 900f;
            var urpCamData = mainCamGo.AddComponent<UniversalAdditionalCameraData>();
            urpCamData.renderPostProcessing = true;
            mainCamGo.AddComponent<CinemachineBrain>();
            mainCamGo.AddComponent<AudioListener>();
            mainCamGo.transform.position = spawnPos - forward * 6.8f + Vector3.up * 2.9f;
            mainCamGo.transform.LookAt(spawnPos + Vector3.up * 1.15f);

            // CM Exterior Chase
            var cmExtGo = new GameObject("CM_Hiace_Exterior");
            var cmExt = cmExtGo.AddComponent<CinemachineCamera>();
            cmExt.Target = new CameraTarget
            {
                TrackingTarget = hiace.transform,
                LookAtTarget = lookTarget != null ? lookTarget : hiace.transform,
                CustomLookAtTarget = true
            };
            cmExt.Lens.FieldOfView = 62f;
            var follow = cmExtGo.AddComponent<CinemachineFollow>();
            follow.FollowOffset = new Vector3(0f, 2.75f, -6.8f);
            follow.TrackerSettings.BindingMode = Unity.Cinemachine.TargetTracking.BindingMode.LockToTargetWithWorldUp;
            follow.TrackerSettings.PositionDamping = new Vector3(0.35f, 0.45f, 0.35f);
            follow.TrackerSettings.RotationDamping = new Vector3(0.45f, 0.45f, 0.45f);
            var composer = cmExtGo.AddComponent<CinemachineRotationComposer>();
            composer.TargetOffset = new Vector3(0f, 0.35f, 0f);
            composer.Damping = new Vector2(0.15f, 0.15f);

            // CM Interior Cabin
            var cmCabinGo = new GameObject("CM_Hiace_Cabin");
            var cmCabin = cmCabinGo.AddComponent<CinemachineCamera>();
            Transform cabinTrack = cabinAnchor != null ? cabinAnchor : hiace.transform;
            cmCabin.Target = new CameraTarget
            {
                TrackingTarget = cabinTrack,
                LookAtTarget = cabinTrack,
                CustomLookAtTarget = false
            };
            cmCabin.Lens.FieldOfView = 68f;
            cmCabin.Lens.NearClipPlane = 0.1f;
            cmCabinGo.AddComponent<CinemachineHardLockToTarget>();
            cmCabinGo.AddComponent<CinemachineRotateWithFollowTarget>();

            if (camCtrl != null)
            {
                camCtrl.Configure(inputReader, cmExt, cmCabin);
                var camSo = new SerializedObject(camCtrl);
                camSo.FindProperty("inputReader").objectReferenceValue = inputReader;
                camSo.FindProperty("exteriorCamera").objectReferenceValue = cmExt;
                camSo.FindProperty("interiorCamera").objectReferenceValue = cmCabin;
                camSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(camCtrl);
            }

            return hiace;
        }

        private static StopZoneController[] BuildPlayableStops(SnapResult[] stopSnaps, LuandaGameClock clock)
        {
            var worldRoot = new GameObject("Phase2_WorldSystem");
            var zones = new StopZoneController[LuandaCentralStops.Length];

            for (int i = 0; i < LuandaCentralStops.Length; i++)
            {
                StopGeoAnchor def = LuandaCentralStops[i];
                SnapResult snap = stopSnaps[i];
                BusStopSO spec = AssetDatabase.LoadAssetAtPath<BusStopSO>($"{WorldDataFolder}/{def.AssetFileName}");
                if (spec == null)
                {
                    Debug.LogWarning($"[Quadradinho] BusStopSO ausente em {WorldDataFolder}/{def.AssetFileName}");
                }

                Vector3 roadPos = snap.Found ? snap.Point : Vector3.zero;
                Vector3 fwd = snap.Found && snap.TangentForward.sqrMagnitude > 0.001f ? snap.TangentForward : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                float halfW = snap.Found ? snap.RoadHalfWidth : 4.5f;

                var stopGo = new GameObject(def.ObjectName);
                stopGo.transform.SetParent(worldRoot.transform, false);
                stopGo.transform.position = new Vector3(roadPos.x, snap.SurfaceY + 1.2f, roadPos.z);
                stopGo.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);

                var box = stopGo.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = new Vector3(Mathf.Max(11f, halfW * 2f + 2f), 3.4f, 16f);

                var queueOriginGo = new GameObject("QueueOrigin");
                queueOriginGo.transform.SetParent(stopGo.transform, false);
                Vector3 queueWorld = roadPos + right * (halfW + 1.8f);
                queueWorld.y = snap.SurfaceY + 0.04f;
                queueOriginGo.transform.position = queueWorld;

                var spawner = stopGo.AddComponent<PassengerSpawner>();
                var spawnerSo = new SerializedObject(spawner);
                spawnerSo.FindProperty("stopSpec").objectReferenceValue = spec;
                spawnerSo.FindProperty("gameClock").objectReferenceValue = clock;
                spawnerSo.FindProperty("queueOrigin").objectReferenceValue = queueOriginGo.transform;
                spawnerSo.FindProperty("seedOffset").intValue = def.Seed;
                spawnerSo.ApplyModifiedPropertiesWithoutUndo();

                var zone = stopGo.AddComponent<StopZoneController>();
                var zoneSo = new SerializedObject(zone);
                zoneSo.FindProperty("stopSpec").objectReferenceValue = spec;
                zoneSo.FindProperty("spawner").objectReferenceValue = spawner;
                zoneSo.ApplyModifiedPropertiesWithoutUndo();

                zones[i] = zone;
            }

            return zones;
        }

        private static void WireBoardingResolverAndUgs(
            LuandaGameClock clock,
            Light dirLight,
            AIConductorBehavior playerCond,
            HiaceFuelSystem playerFuelSystem,
            VehicleQualityComponent playerQual,
            StopZoneController[] stopZones)
        {
            GameObject worldRoot = GameObject.Find("Phase2_WorldSystem") ?? new GameObject("Phase2_WorldSystem");
            CorridorCatalogSO corridorCatalog = AssetDatabase.LoadAssetAtPath<CorridorCatalogSO>(CorridorCatalogPath);

            var resolver = worldRoot.AddComponent<BoardingResolverComponent>();
            var rSo = new SerializedObject(resolver);
            if (corridorCatalog != null) rSo.FindProperty("corridorCatalog").objectReferenceValue = corridorCatalog;
            if (clock != null) rSo.FindProperty("gameClock").objectReferenceValue = clock;
            if (dirLight != null) rSo.FindProperty("directionalSunLight").objectReferenceValue = dirLight;
            if (playerCond != null) rSo.FindProperty("playerConductor").objectReferenceValue = playerCond;
            if (playerFuelSystem != null) rSo.FindProperty("playerFuelSystem").objectReferenceValue = playerFuelSystem;
            if (playerQual != null) rSo.FindProperty("playerQuality").objectReferenceValue = playerQual;

            SerializedProperty stopsProp = rSo.FindProperty("stops");
            stopsProp.arraySize = stopZones.Length;
            for (int i = 0; i < stopZones.Length; i++)
            {
                stopsProp.GetArrayElementAtIndex(i).objectReferenceValue = stopZones[i];
            }
            rSo.ApplyModifiedPropertiesWithoutUndo();

            worldRoot.AddComponent<RadioLuandaService>();

            var ugsGo = new GameObject("UgsServicesHost");
            var ugs = ugsGo.AddComponent<UgsBootstrapBehaviour>();
            var ugsSo = new SerializedObject(ugs);
            ugsSo.FindProperty("cloudCodeModuleDeployed").boolValue = true;
            ugsSo.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireHud(
            HiaceWheelController wheelCtrl,
            HiaceFuelSystem fuelSys,
            HiaceInputReader inputReader,
            HiaceCameraController camCtrl,
            LuandaGameClock gameClock,
            AIConductorBehavior playerCond,
            VehicleQualityComponent playerQual,
            BoardingResolverComponent resolver)
        {
            PanelSettings panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            VisualTreeAsset hudUxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(HudUxmlPath);

            var hudGo = new GameObject("HiaceHUD");
            var panelRenderer = hudGo.AddComponent<PanelRenderer>();
            var prSo = new SerializedObject(panelRenderer);
            prSo.FindProperty("m_PanelSettings").objectReferenceValue = panelSettings;
            prSo.FindProperty("sourceAsset").objectReferenceValue = hudUxml;
            prSo.ApplyModifiedPropertiesWithoutUndo();

            var hudController = hudGo.AddComponent<HiaceHUDController>();
            var hudSo = new SerializedObject(hudController);
            hudSo.FindProperty("vehicleController").objectReferenceValue = wheelCtrl;
            hudSo.FindProperty("fuelSystem").objectReferenceValue = fuelSys;
            hudSo.FindProperty("inputReader").objectReferenceValue = inputReader;
            hudSo.FindProperty("cameraController").objectReferenceValue = camCtrl;
            hudSo.FindProperty("gameClock").objectReferenceValue = gameClock;
            hudSo.FindProperty("conductorBehavior").objectReferenceValue = playerCond;
            hudSo.FindProperty("vehicleQuality").objectReferenceValue = playerQual;
            hudSo.FindProperty("boardingResolver").objectReferenceValue = resolver;
            hudSo.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Light SetupLuandaLighting()
        {
            var lightGo = new GameObject("Luanda Sun");
            var dirLight = lightGo.AddComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.color = new Color(1f, 0.95f, 0.86f);
            dirLight.intensity = 1.35f;
            dirLight.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(48f, -32f, 0f);

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.58f, 0.72f, 0.88f);
            RenderSettings.ambientEquatorColor = new Color(0.68f, 0.62f, 0.54f);
            RenderSettings.ambientGroundColor = new Color(0.32f, 0.27f, 0.22f);
            return dirLight;
        }

        private static MaterialsBundle LoadMaterials()
        {
            return new MaterialsBundle
            {
                Asphalt = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_Asphalt.mat"),
                Curb = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_Curb.mat"),
                LaneLine = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_LaneLine.mat"),
                Ground = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_Ground.mat"),
                CandongueiroBlue = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Hiace_CandongueiroBlue.mat"),
                BodyWhite = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Hiace_BodyWhite.mat"),
                BuildingWarm = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BuildingWarm.mat", new Color(0.76f, 0.63f, 0.49f), 0f, 0.25f),
                BuildingConcrete = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BuildingConcrete.mat", new Color(0.56f, 0.59f, 0.63f), 0.05f, 0.35f)
            };
        }

        private static Material LoadRequiredMaterial(string assetPath)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                throw new FileNotFoundException($"Material obrigatório não encontrado em {assetPath}");
            }
            return mat;
        }

        private static Material EnsureUrpMaterial(string path, Color baseColor, float metallic, float smoothness)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static SplineContainer CreateSplineContainer(Transform parent, string name)
        {
            var go = CreateChild(parent, name, isStatic: true);
            return go.AddComponent<SplineContainer>();
        }

        private static GameObject CreateChild(Transform parent, string name, bool isStatic)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.isStatic = isStatic;
            return go;
        }

        private static void CreateStaticBox(
            Transform parent,
            string name,
            Vector3 localPos,
            Vector3 localScale,
            Material mat,
            bool withCollider)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            if (!withCollider)
            {
                UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
            }
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            go.isStatic = true;
            go.GetComponent<Renderer>().sharedMaterial = mat;
        }

        private static void EnsureSceneInBuildSettings(string scenePath)
        {
            EditorBuildSettingsScene[] existing = EditorBuildSettings.scenes;
            var updated = new List<EditorBuildSettingsScene>(existing.Length + 1);
            bool alreadyPresent = false;

            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i] == null) continue;
                if (string.Equals(existing[i].path, scenePath, StringComparison.OrdinalIgnoreCase))
                {
                    updated.Add(new EditorBuildSettingsScene(scenePath, true));
                    alreadyPresent = true;
                }
                else
                {
                    updated.Add(existing[i]);
                }
            }

            if (!alreadyPresent)
            {
                updated.Add(new EditorBuildSettingsScene(scenePath, true));
            }

            EditorBuildSettings.scenes = updated.ToArray();
        }

        private static void ResetGeneratedMeshesFolder()
        {
            EnsureFolder("Assets/_Project/Data", "Maps");
            if (AssetDatabase.IsValidFolder(GeneratedMeshesFolder))
            {
                AssetDatabase.DeleteAsset(GeneratedMeshesFolder);
            }
            AssetDatabase.CreateFolder("Assets/_Project/Data/Maps", "GeneratedMeshes");
        }

        private static void EnsureFolder(string parent, string child)
        {
            string combined = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(combined))
            {
                AssetDatabase.CreateFolder(parent, child);
            }
        }

        private static void DestroyExistingGameObject(string name)
        {
            GameObject found = GameObject.Find(name);
            if (found != null)
            {
                UnityEngine.Object.DestroyImmediate(found);
            }
        }

        private static int ParseFirstInt(JToken token, int fallback)
        {
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.Integer) return token.Value<int>();

            string raw = token.ToString();
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string trimmed = raw.Trim();
            int sep = trimmed.IndexOfAny(new[] { ';', ',', '|', ' ' });
            if (sep > 0) trimmed = trimmed.Substring(0, sep);
            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)
                ? val
                : fallback;
        }

        private static string ResolveProjectPath(string assetPath)
        {
            if (Path.IsPathRooted(assetPath)) return assetPath;
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
