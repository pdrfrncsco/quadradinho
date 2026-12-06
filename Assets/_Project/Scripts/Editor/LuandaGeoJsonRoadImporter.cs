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
        private const string VehicleCatalogPath = "Assets/_Project/Data/Vehicles/VehicleCatalog.asset";
        private const string WorldDataFolder = "Assets/_Project/Data/World";

        private const double DefaultOriginLat = -8.8147;
        private const double DefaultOriginLon = 13.2343;
        private const double MetersPerDegreeLat = 111320.0;
        private const int MaxVerticesPerCombinedChunk = 48000;
        internal const float GroundElevationY = -0.10f;
        internal const float BayWaterElevationY = -0.25f;
        private const float CurbElevationY = -0.02f;
        private const float CurbWidthMeters = 0.45f;
        private const float SmoothReliefDefaultVerticalScale = 0.20f;

        private string _geoJsonPath = DefaultGeoJsonPath;
        private float _worldScale = 0.40f;
        private float _verticalScale = SmoothReliefDefaultVerticalScale;
        private float _maxRoadGrade = LuandaRoadReliefSolverAndStructures.DefaultMaxRoadGrade;
        private MapReliefMode _reliefMode = MapReliefMode.SmoothRelief;
        private bool _generateCurbs = false;
        private double _originLat = DefaultOriginLat;
        private double _originLon = DefaultOriginLon;
        private LuandaElevationFetcher.ElevationGridData _lastElevationGrid;
        private RealMapBuildReport _lastReport;

        public enum MapReliefMode
        {
            FlatBase = 0,              // Degrau 1: plano base limpo (default anterior)
            SmoothRelief = 1,          // Degrau 2: terreno pré-suavizado (<= 5%) + draping directo
            ReliefWithStructures = 2   // Degrau 3: relevo + viadutos estritamente validados
        }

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
            public readonly int BarrierGateCount;
            public readonly int GhostRoadCount;
            public readonly int BackdropDrawCallsAdded;
            public readonly float MinElevationMeters;
            public readonly float MaxElevationMeters;
            public readonly string ElevationSource;
            public readonly int ViaductCount;
            public readonly int TunnelCount;
            public readonly int PillarCount;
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
                string spawnRoadName,
                int barrierGateCount = 0,
                int ghostRoadCount = 0,
                int backdropDrawCallsAdded = 0,
                float minElevationMeters = 0f,
                float maxElevationMeters = 0f,
                string elevationSource = "",
                int viaductCount = 0,
                int tunnelCount = 0,
                int pillarCount = 0)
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
                BarrierGateCount = barrierGateCount;
                GhostRoadCount = ghostRoadCount;
                BackdropDrawCallsAdded = backdropDrawCallsAdded;
                MinElevationMeters = minElevationMeters;
                MaxElevationMeters = maxElevationMeters;
                ElevationSource = elevationSource ?? string.Empty;
                ViaductCount = viaductCount;
                TunnelCount = tunnelCount;
                PillarCount = pillarCount;
            }
        }

        internal enum BridgeCrossingKind : byte
        {
            None = 0,
            ElevatedViaduct = 1,
            OverTunnelDeck = 2,
            CulvertBridge = 3
        }

        internal sealed class RoadFeatureData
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
            public float[] SurfaceGroundYs;
            public float[] StructureOffsets;
            public BridgeCrossingKind BridgeKind;
            public float BaseY;
        }

        internal readonly struct StopGeoAnchor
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

        internal struct SnapResult
        {
            public bool Found;
            public Vector3 Point;
            public Vector3 TangentForward;
            public float RoadHalfWidth;
            public float SurfaceY;
            public string RoadName;
            public float DistanceSq;
        }

        internal sealed class MaterialsBundle
        {
            public Material Asphalt;
            public Material Curb;
            public Material LaneLine;
            public Material Ground;
            public Material BayWater;
            public Material Sidewalk;
            public Material PoleMetal;
            public Material LampGlow;
            public Material TreeTrunk;
            public Material FoliageGreen;
            public Material FoliageGold;
            public Material LandmarkTerracotta;
            public Material GlassBlue;
            public Material GlassTower;
            public Material CandongueiroBlue;
            public Material BodyWhite;
            public Material RivalSilver;
            public Material RivalSand;
            public Material DarkTrim;
            public Material BeaconWaiting;
            public Material BeaconActive;
            public Material BuildingWarm;
            public Material BuildingConcrete;
        }

        internal sealed class ChunkAccumulator
        {
            public readonly List<Mesh> PendingMeshes = new List<Mesh>();
            public readonly List<Mesh> PendingColliderMeshes = new List<Mesh>();
            public int PendingVertexCount;
            public RoadSurfaceKind SurfaceKind = RoadSurfaceKind.Asphalt;
            public string RawSurface = "asphalt";
            public string RepresentativeHighway = "tertiary";
            public int LanesSum;
            public int SegmentCount;
        }

        internal static readonly StopGeoAnchor[] LuandaCentralStops =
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
            EditorGUILayout.LabelField("Luanda — Importador GeoJSON (Circuito Central + Relevo)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Gera a cena separada Assets/_Project/Scenes/03_Luanda_RealMap.unity sem alterar 02_Luanda_VerticalSlice.unity.\n" +
                "• FlatBase (Degrau 1): rede viária 100% lisa a Y=0.00m sobre terreno plano Y=-0.10m + Baía.\n" +
                "• SmoothRelief (Degrau 2): terreno pré-suavizado (<= 5%) sem carve + assentamento directo (+0.18m).\n" +
                "• ReliefWithStructures (Degrau 3): relevo + viadutos e túneis estritamente validados.",
                MessageType.Info);

            EditorGUILayout.Space(6f);
            _geoJsonPath = EditorGUILayout.TextField("GeoJSON", _geoJsonPath);

            EditorGUI.BeginChangeCheck();
            _worldScale = EditorGUILayout.Slider("World Scale (ETS 2)", _worldScale, 0.15f, 1.00f);
            bool worldScaleChanged = EditorGUI.EndChangeCheck();

            EditorGUI.BeginChangeCheck();
            _reliefMode = (MapReliefMode)EditorGUILayout.EnumPopup("Modo de Relevo", _reliefMode);
            bool reliefModeChanged = EditorGUI.EndChangeCheck();

            if (worldScaleChanged || reliefModeChanged)
            {
                _verticalScale = _reliefMode == MapReliefMode.SmoothRelief
                    ? Mathf.Clamp(_worldScale * 0.50f, 0.08f, 1.00f)
                    : Mathf.Clamp(_worldScale * 0.65f, 0.08f, 1.00f);
            }

            using (new EditorGUI.DisabledScope(_reliefMode == MapReliefMode.FlatBase))
            {
                _verticalScale = EditorGUILayout.Slider("Vertical Scale (Relevo)", _verticalScale, 0.08f, 1.00f);
                _maxRoadGrade = EditorGUILayout.Slider("Max Road Grade", _maxRoadGrade, 0.05f, 0.25f);
            }
            _generateCurbs = EditorGUILayout.Toggle("Gerar Bermas (Curbs)", _generateCurbs);
            _originLat = EditorGUILayout.DoubleField("Origem Mutamba Lat", _originLat);
            _originLon = EditorGUILayout.DoubleField("Origem Mutamba Lon", _originLon);

            EditorGUILayout.Space(10f);
            GUI.enabled = !EditorApplication.isPlayingOrWillChangePlaymode;

            if (GUILayout.Button("1. Obter Elevação Real (DEM)", GUILayout.Height(30f)))
            {
                _lastElevationGrid = LuandaElevationFetcher.FetchAndSaveElevationGrid();
            }

            if (GUILayout.Button("2. Reconstruir Mapa 03_Luanda_RealMap", GUILayout.Height(34f)))
            {
                _lastReport = BuildRealMapScene(
                    _geoJsonPath,
                    _worldScale,
                    _originLat,
                    _originLon,
                    generateBlockout: true,
                    updateBuildSettings: true,
                    verticalScale: _verticalScale,
                    maxRoadGrade: _maxRoadGrade,
                    reliefMode: _reliefMode,
                    generateCurbs: _generateCurbs);
            }

            EditorGUILayout.Space(4f);
            if (GUILayout.Button("Regenerar Apenas Cenário Modular Urbano e Marcos", GUILayout.Height(26f)))
            {
                GenerateBlockoutOnly(_geoJsonPath, _worldScale, _originLat, _originLon);
            }

            if (GUILayout.Button("Limpar Rede Viária", GUILayout.Height(24f)))
            {
                ClearRoadNetworkInActiveOrTargetScene();
            }

            GUI.enabled = true;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Saia do Play Mode para executar operações de construção de cena.", MessageType.Warning);
            }

            if (_lastElevationGrid != null)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.HelpBox(
                    $"Grelha DEM ({_lastElevationGrid.GridWidth}x{_lastElevationGrid.GridHeight}) [{_lastElevationGrid.Source}]\n" +
                    $"Amplitude altimétrica: {_lastElevationGrid.MinElevationMeters:F2} m .. {_lastElevationGrid.MaxElevationMeters:F2} m",
                    MessageType.None);
            }

            if (_lastReport.RoadsImported > 0)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.HelpBox(
                    $"Estradas: {_lastReport.RoadsImported} (Trunk/Primary={_lastReport.TrunkPrimaryCount}, Secondary={_lastReport.SecondaryCount}, Tertiary={_lastReport.TertiaryUnclassifiedCount}, Terra={_lastReport.UnpavedOrDirtCount})\n" +
                    $"Relevo [{_lastReport.ElevationSource}]: {_lastReport.MinElevationMeters:F1}m .. {_lastReport.MaxElevationMeters:F1}m\n" +
                    $"Viadutos: {_lastReport.ViaductCount} • Túneis: {_lastReport.TunnelCount} • Pilares: {_lastReport.PillarCount}\n" +
                    $"Chunks: {_lastReport.CombinedMeshChunkCount} • Blockout: {_lastReport.BlockoutBuildingCount} • Barreiras: {_lastReport.BarrierGateCount} • Ghost: {_lastReport.GhostRoadCount}\n" +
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
            bool updateBuildSettings = true,
            float verticalScale = -1f,
            float maxRoadGrade = LuandaRoadReliefSolverAndStructures.DefaultMaxRoadGrade,
            MapReliefMode reliefMode = MapReliefMode.SmoothRelief,
            bool generateCurbs = false)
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

            float defaultVerticalScale = reliefMode == MapReliefMode.SmoothRelief
                ? (worldScale * 0.50f)
                : (worldScale * 0.65f);
            float effectiveVerticalScale = verticalScale > 0f ? verticalScale : defaultVerticalScale;

            MaterialsBundle mats = LoadMaterials();
            List<RoadFeatureData> roads = ParseGeoJsonRoads(fullPath, worldScale, originLon: originLon, originLat: originLat);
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

            // 1. Initialize unified mainland + Ilha de Luanda road-corridor landmass BEFORE terrain/water/scenery
            LuandaCoastlineAndHorizonBuilder.SetRoadLandMask(roads);

            // 2. Load offline elevation grid (skipped for FlatBase land heights) & create 513x513 Unity Terrain
            LuandaElevationFetcher.ElevationGridData elevationGrid = reliefMode == MapReliefMode.FlatBase
                ? null
                : LuandaElevationFetcher.LoadOfflineOrFallback();
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx =
                LuandaCoastlineAndHorizonBuilder.CreateSmoothedTerrain(
                    mapBounds, elevationGrid, originLon, originLat, worldScale, effectiveVerticalScale, reliefMode);

            // 3. Sanitize & solve road elevations according to MapReliefMode
            //    (FlatBase => strict Y=0.00f; SmoothRelief => terrain-driven draping at groundY+0.18m)
            LuandaRoadReliefSolverAndStructures.SanitizationSummary sanitization =
                LuandaRoadReliefSolverAndStructures.SolveRoadElevations(
                    roads, terrainCtx, maxRoadGrade, reliefMode);

            // 4. Carve/flatten Terrain under roads ONLY when ReliefWithStructures is active (SmoothRelief drapes directly on Terrain)
            if (reliefMode == MapReliefMode.ReliefWithStructures)
            {
                LuandaCoastlineAndHorizonBuilder.CarveTerrainUnderRoads(terrainCtx, roads);
            }

            // 5. Build coastal seawall (with openings at Chicala / road crossings) & Baía/Oceano water tracking unified landmass
            LuandaCoastlineAndHorizonBuilder.BuildBayWaterAndSeawall(terrainCtx, mats.BayWater, mats.Curb, roads);

            // 5. Generate 3D road deck/curb/lane meshes & viaduct/tunnel concrete structures (skipped in FlatBase/SmoothRelief)
            int meshChunks = 0;
            Terrain smoothTerrain = terrainCtx != null ? terrainCtx.TerrainComponent : null;
            float smoothTerrainBaseY = smoothTerrain != null ? smoothTerrain.transform.position.y : 0f;
            Func<float, float, float> smoothDrapedEdgeSampler = reliefMode == MapReliefMode.SmoothRelief && smoothTerrain != null
                ? (wx, wz) => smoothTerrain.SampleHeight(new Vector3(wx, 0f, wz)) + smoothTerrainBaseY + 0.18f
                : (Func<float, float, float>)null;
            BuildRoadNetwork(roads, mapBounds, mats, reliefMode, generateCurbs, smoothDrapedEdgeSampler,
                sampleTerrainWorldY: (wx, wz) => terrainCtx.SampleWorldY(wx, wz),
                out int trunkPrimary, out int secondary, out int tertiary, out int unpavedCount,
                out SplineContainer[] trafficSplines, out int gantriesPlaced, ref meshChunks);
            LuandaRoadReliefSolverAndStructures.StructuresBuildReport structReport =
                LuandaRoadReliefSolverAndStructures.BuildBridgesAndTunnels(
                    roads, terrainCtx, mats, reliefMode);

            // 6. Build diegetic construction roadblocks (CircuitBorders_Temp) & sloped Ghost Roads
            LuandaCircuitBoundariesBuilder.BoundariesBuildReport boundariesReport =
                LuandaCircuitBoundariesBuilder.BuildCircuitBoundariesAndGhostRoads(roads, mapBounds, mats, terrainCtx);

            // 7. Build Ilha de Luanda, continuous 3 km VistaTerrain_Backdrop & N/E/S silhouettes
            LuandaCoastlineAndHorizonBuilder.HorizonBuildSummary horizonSummary =
                LuandaCoastlineAndHorizonBuilder.BuildIlhaAndHorizonBackdrop(
                    terrainCtx,
                    roads,
                    boundariesReport.GhostSegments,
                    mats.Ground,
                    mats.BuildingWarm,
                    mats.FoliageGreen);

            // 8. Locate Mutamba avenue spawn & snap all 4 real BusStopSO coordinates onto solved 3D roads
            SnapResult hiaceSnap = FindHiaceSpawnNearMutamba(roads);
            var stopSnaps = new SnapResult[LuandaCentralStops.Length];
            for (int i = 0; i < LuandaCentralStops.Length; i++)
            {
                Vector3 projected = ProjectLonLat(LuandaCentralStops[i].Lon, LuandaCentralStops[i].Lat, originLon, originLat, worldScale);
                stopSnaps[i] = SnapToNearestRoad(projected, roads, preferPrimaryOrSecondary: false);
            }

            // 9. Build urban blockout with -3.0m foundations and slope-aligned stops
            int buildingCount = 0;
            if (generateBlockout)
            {
                buildingCount = BuildUrbanBlockoutInternal(
                    roads,
                    mapBounds,
                    hiaceSnap.Point,
                    stopSnaps,
                    mats,
                    ref meshChunks,
                    boundariesReport.BarrierReservedZones,
                    boundariesReport.GhostSegments,
                    sampleTerrainWorldY: (wx, wz) => terrainCtx.SampleWorldY(wx, wz),
                    originLat: originLat,
                    originLon: originLon,
                    worldScale: worldScale);
            }

            GameObject hiaceGo = SpawnHiaceAndCameras(hiaceSnap, out HiaceWheelController wheelCtrl,
                out HiaceFuelSystem fuelSys, out HiaceInputReader inputReader, out HiaceCameraController camCtrl,
                out VehicleQualityComponent playerQual, out AIConductorBehavior playerCond,
                out HiaceAudioController audioCtrl);

            StopZoneController[] stopZones = BuildPlayableStops(stopSnaps, gameClock, mats);
            WireBoardingResolverAndUgs(gameClock, dirLight, playerCond, playerFuelSystem: fuelSys, playerQual, stopZones);
            LuandaAmbientTrafficSystem trafficSystem = SetupAmbientTraffic(gameClock, hiaceGo, trafficSplines, mats);
            WireHud(wheelCtrl, fuelSys, inputReader, camCtrl, gameClock, playerCond, playerQual,
                UnityEngine.Object.FindAnyObjectByType<BoardingResolverComponent>(), trafficSystem, audioCtrl);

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
            float minElev = reliefMode == MapReliefMode.FlatBase ? GroundElevationY : elevationGrid.MinElevationMeters;
            float maxElev = reliefMode == MapReliefMode.FlatBase ? GroundElevationY : elevationGrid.MaxElevationMeters;
            string elevSource = reliefMode == MapReliefMode.FlatBase ? "FlatBase (Y=-0.10m)" : elevationGrid.Source;
            var report = new RealMapBuildReport(
                roads.Count, trunkPrimary, secondary, tertiary, unpavedCount,
                meshChunks, buildingCount, spawnPos, spawnRot, hiaceSnap.RoadName,
                boundariesReport.TotalBarrierGates,
                boundariesReport.GhostRoadCount,
                horizonSummary.BackdropDrawCallsAdded,
                minElev,
                maxElev,
                elevSource,
                structReport.ViaductCount,
                structReport.TunnelCount,
                structReport.PillarCount);

            bool urpGpuOcclusionDisabled = IsUrpHighGpuOcclusionDisabled();
            Debug.Log(
                $"[Quadradinho] 03_Luanda_RealMap gerado ({reliefMode}): {roads.Count} estradas, {meshChunks} chunks, " +
                $"relevo [{elevSource}] {minElev:F2}m..{maxElev:F2}m (VerticalScale={effectiveVerticalScale:F2}, MaxGrade={maxRoadGrade:P0}), " +
                $"{structReport.ViaductCount} viadutos / {structReport.TunnelCount} túneis / {structReport.PillarCount} pilares, " +
                $"separadores=0, pórticos={gantriesPlaced}, GPU Occlusion Culling = {(urpGpuOcclusionDisabled ? "false" : "true")} no URP_High, " +
                $"{buildingCount} edifícios/marcos, {boundariesReport.TotalBarrierGates} barreiras, {boundariesReport.GhostRoadCount} Ghost Roads, " +
                $"+{horizonSummary.BackdropDrawCallsAdded} draw calls backdrop. Spawn Hiace em '{hiaceSnap.RoadName}' ({spawnPos}).");

            ValidateAndLogRoadTerrainMetrics(terrainCtx, roads, sanitization, reliefMode);
            return report;
        }

        private static void ValidateAndLogRoadTerrainMetrics(
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            List<RoadFeatureData> roads,
            LuandaRoadReliefSolverAndStructures.SanitizationSummary sanitization,
            MapReliefMode reliefMode)
        {
            if (terrainCtx == null || terrainCtx.TerrainComponent == null) return;
            bool enableGradeSeparatedStructures = reliefMode == MapReliefMode.ReliefWithStructures;

            int res = terrainCtx.Resolution;
            float minX = terrainCtx.LandBounds.min.x;
            float minZ = terrainCtx.LandBounds.min.z;
            float stepX = terrainCtx.LandBounds.size.x / (res - 1);
            float stepZ = terrainCtx.LandBounds.size.z / (res - 1);

            float terrainMinY = float.MaxValue;
            float terrainMaxY = float.MinValue;
            float landMinY = float.MaxValue;
            float landMaxY = float.MinValue;

            for (int gz = 0; gz < res; gz++)
            {
                float wz = minZ + gz * stepZ;
                for (int gx = 0; gx < res; gx++)
                {
                    float wx = minX + gx * stepX;
                    float h = terrainCtx.WorldHeights[gz, gx];
                    if (h < terrainMinY) terrainMinY = h;
                    if (h > terrainMaxY) terrainMaxY = h;
                    if (LuandaCoastlineAndHorizonBuilder.SignedLandDistance(wx, wz) >= 0.8f)
                    {
                        if (h < landMinY) landMinY = h;
                        if (h > landMaxY) landMaxY = h;
                    }
                }
            }

            Terrain ter = terrainCtx.TerrainComponent;
            float terBaseY = ter.transform.position.y;
            int totalProbesChecked = 0;
            int nodesBelowTerrain = 0;
            int ilhaProbesChecked = 0;
            int ilhaProbesBelowTerrain = 0;
            int probesBelowBayWater = 0;
            float minIlhaTerrainMarginOverWater = float.MaxValue;
            float worstMargin = float.MaxValue;
            string worstMarginRoadName = string.Empty;
            float maxActualGrade = 0f;
            string maxGradeRoadName = string.Empty;

            void CheckProbe(Vector3 probe, string roadName)
            {
                float sampledY = ter.SampleHeight(probe) + terBaseY;
                float margin = probe.y - sampledY;
                if (margin < worstMargin)
                {
                    worstMargin = margin;
                    worstMarginRoadName = roadName;
                }
                if (probe.y < sampledY) nodesBelowTerrain++;
                if (probe.y < BayWaterElevationY) probesBelowBayWater++;

                if (LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(probe.x, probe.z) < 12f)
                {
                    ilhaProbesChecked++;
                    if (probe.y < sampledY) ilhaProbesBelowTerrain++;
                    float waterClearance = sampledY - BayWaterElevationY;
                    if (waterClearance < minIlhaTerrainMarginOverWater)
                    {
                        minIlhaTerrainMarginOverWater = waterClearance;
                    }
                }
                totalProbesChecked++;
            }

            for (int r = 0; r < roads.Count; r++)
            {
                RoadFeatureData road = roads[r];
                Vector3[] pts = road.Points;
                if (pts == null || pts.Length < 2) continue;

                bool hasOffsets = road.StructureOffsets != null && road.StructureOffsets.Length == pts.Length;
                float halfW = road.WidthMeters * 0.5f;

                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    float len2D = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                    if (len2D > 0.001f)
                    {
                        float segGrade = Mathf.Abs(b.y - a.y) / len2D;
                        if (segGrade > maxActualGrade)
                        {
                            maxActualGrade = segGrade;
                            maxGradeRoadName = road.RoadName;
                        }
                    }

                    float offA = hasOffsets ? road.StructureOffsets[i] : 0f;
                    float offB = hasOffsets ? road.StructureOffsets[i + 1] : 0f;
                    int steps = Mathf.Max(1, Mathf.CeilToInt(len2D / 3.0f));
                    Vector3 flatDir = len2D > 0.001f
                        ? new Vector3(b.x - a.x, 0f, b.z - a.z).normalized
                        : Vector3.forward;
                    Vector3 right = new Vector3(flatDir.z, 0f, -flatDir.x);

                    bool useDrapedEdges = reliefMode == MapReliefMode.SmoothRelief;
                    float leftYA = a.y;
                    float leftYB = b.y;
                    float rightYA = a.y;
                    float rightYB = b.y;
                    if (useDrapedEdges)
                    {
                        Vector3 leftA = a - right * halfW;
                        Vector3 leftB = b - right * halfW;
                        Vector3 rightA = a + right * halfW;
                        Vector3 rightB = b + right * halfW;
                        leftYA = ter.SampleHeight(leftA) + terBaseY + 0.18f;
                        leftYB = ter.SampleHeight(leftB) + terBaseY + 0.18f;
                        rightYA = ter.SampleHeight(rightA) + terBaseY + 0.18f;
                        rightYB = ter.SampleHeight(rightB) + terBaseY + 0.18f;
                    }

                    for (int s = 0; s <= steps; s++)
                    {
                        if (i > 0 && s == 0) continue;
                        float t = (float)s / steps;
                        Vector3 center = Vector3.Lerp(a, b, t);
                        float off = Mathf.Lerp(offA, offB, t);
                        if (enableGradeSeparatedStructures && off > 0.25f) continue;

                        Vector3 leftProbe = center - right * halfW;
                        Vector3 rightProbe = center + right * halfW;
                        if (useDrapedEdges)
                        {
                            leftProbe.y = Mathf.Lerp(leftYA, leftYB, t);
                            rightProbe.y = Mathf.Lerp(rightYA, rightYB, t);
                        }

                        CheckProbe(center, road.RoadName);
                        CheckProbe(leftProbe, road.RoadName);
                        CheckProbe(rightProbe, road.RoadName);
                    }
                }
            }

            string ilhaClearanceStr = ilhaProbesChecked > 0
                ? $"{minIlhaTerrainMarginOverWater:F2}m acima de BayWaterY (sondas Ilha/Chicala={ilhaProbesBelowTerrain}/{ilhaProbesChecked})"
                : "N/A";
            string summary =
                $"[Quadradinho] Validação Geométrica 03_Luanda_RealMap ({reliefMode}): " +
                $"TerrainY=[{terrainMinY:F2}m..{terrainMaxY:F2}m] (terra [{landMinY:F2}m..{landMaxY:F2}m]), " +
                $"FlatJunctionPads={sanitization.FlattenedJunctionPadCount} (vértices={sanitization.JunctionPadVerticesCount}, fundidos={sanitization.MergedVerticesCount}, linksT={sanitization.RigidTJunctionLinksCount}), " +
                $"Desvio máx |Y_road - Y_terrain_precarve|={sanitization.MaxRoadPreCarveDeviationMeters:F3}m, " +
                $"GeoJSON estritos={sanitization.QualifiedStrictWays}/{sanitization.RawBridgeWays + sanitization.RawTunnelWays} " +
                $"(bridges={sanitization.RawBridgeWays}, tunnels={sanitization.RawTunnelWays}), " +
                $"Mantidos: viadutos={sanitization.RealViaductsKept} / túneis={sanitization.RealTunnelsKept}, " +
                $"Nivelados={sanitization.TotalLeveledToSurface} (pontes={sanitization.MicroBridgesLeveled}, túneis={sanitization.MicroTunnelsLeveled}, rampas={sanitization.UnsafeApproachLeveled}), " +
                $"Declive máx={maxActualGrade * 100f:F2}% ('{maxGradeRoadName}'), " +
                $"Sondas @3m abaixo do terreno={nodesBelowTerrain}/{totalProbesChecked} (margem mínima={worstMargin:F3}m em '{worstMarginRoadName}'), " +
                $"Estradas submersas (<BayWaterY)={probesBelowBayWater}/{totalProbesChecked}, " +
                $"Ilha+Chicala cota seca min={ilhaClearanceStr}.";

            bool isSmoothRelief = reliefMode == MapReliefMode.SmoothRelief;
            bool gradeExceeded = isSmoothRelief ? (maxActualGrade > 0.055f) : (!enableGradeSeparatedStructures && maxActualGrade > 0.080f);
            bool marginLow = isSmoothRelief && worstMargin < 0.10f;

            if (nodesBelowTerrain > 0 || probesBelowBayWater > 0)
            {
                Debug.LogError(summary);
            }
            else if (gradeExceeded || marginLow)
            {
                Debug.LogWarning(summary);
            }
            else
            {
                Debug.Log(summary);
            }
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
            List<RoadFeatureData> roads = ParseGeoJsonRoads(fullPath, worldScale, originLon: originLon, originLat: originLat);
            LuandaCoastlineAndHorizonBuilder.SetRoadLandMask(roads);
            Bounds mapBounds = ComputeRoadsBounds(roads);

            Terrain activeTerrain = Terrain.activeTerrain;
            Func<float, float, float> terrainSampler = activeTerrain != null
                ? (wx, wz) => activeTerrain.SampleHeight(new Vector3(wx, 0f, wz)) + activeTerrain.transform.position.y
                : (Func<float, float, float>)((wx, wz) => GroundElevationY);

            // Re-drape parsed roads onto the active Terrain heights so stopSnaps and road clearance match active scene geometry
            for (int r = 0; r < roads.Count; r++)
            {
                for (int i = 0; i < roads[r].Points.Length; i++)
                {
                    Vector3 p = roads[r].Points[i];
                    p.y = terrainSampler(p.x, p.z);
                    roads[r].Points[i] = p;
                }
            }

            SnapResult hiaceSnap = FindHiaceSpawnNearMutamba(roads);
            var stopSnaps = new SnapResult[LuandaCentralStops.Length];
            for (int i = 0; i < LuandaCentralStops.Length; i++)
            {
                Vector3 projected = ProjectLonLat(LuandaCentralStops[i].Lon, LuandaCentralStops[i].Lat, originLon, originLat, worldScale);
                stopSnaps[i] = SnapToNearestRoad(projected, roads, preferPrimaryOrSecondary: false);
            }

            DestroyExistingGameObject("Luanda_UrbanBlockout");
            EnsureFolder("Assets/_Project/Data/Maps", "GeneratedMeshes");
            var extraReserved = CollectBarrierReservedAreasFromScene();
            int meshChunks = 0;
            int buildingCount = BuildUrbanBlockoutInternal(
                roads, mapBounds, hiaceSnap.Point, stopSnaps, mats, ref meshChunks, extraReserved,
                sampleTerrainWorldY: terrainSampler,
                originLat: originLat,
                originLon: originLon,
                worldScale: worldScale);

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
            DestroyExistingGameObject("Luanda_BridgesAndTunnels");
            DestroyExistingGameObject("Luanda_UrbanBlockout");
            DestroyExistingGameObject("Luanda_AmbientTraffic_System");
            DestroyExistingGameObject("Luanda_Ground");
            DestroyExistingGameObject("Luanda_Bay_Water");
            DestroyExistingGameObject("Luanda_Terrain");
            DestroyExistingGameObject("Luanda_Coastline_Seawall");
            DestroyExistingGameObject("Luanda_BayWater");
            DestroyExistingGameObject("Ilha_de_Luanda");
            DestroyExistingGameObject("VistaTerrain_Backdrop");
            DestroyExistingGameObject("Luanda_Backdrop");
            DestroyExistingGameObject("CircuitBorders_Temp");
            DestroyExistingGameObject("Luanda_GhostRoads");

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

                string rawName = properties["name"]?.Value<string>();
                if (IsNonPlayableIlhaRoad(rawName, coords))
                {
                    continue;
                }

                string hwLower = highway.Trim().ToLowerInvariant();
                bool isRoundabout = string.Equals(properties["junction"]?.Value<string>(), "roundabout", StringComparison.OrdinalIgnoreCase);
                bool isBridge = string.Equals(properties["bridge"]?.Value<string>(), "yes", StringComparison.OrdinalIgnoreCase);
                bool isTunnel = string.Equals(properties["tunnel"]?.Value<string>(), "yes", StringComparison.OrdinalIgnoreCase);
                string onewayRaw = properties["oneway"]?.Value<string>();
                bool isOneway = string.Equals(onewayRaw, "yes", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(onewayRaw, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(onewayRaw, "-1", StringComparison.OrdinalIgnoreCase);
                int layer = ParseFirstInt(properties["layer"], 0);
                int lanes = ParseFirstInt(properties["lanes"], 0);
                int resolvedLanes = lanes > 0 ? lanes : EstimateFallbackLanes(hwLower, isOneway);
                RoadHierarchyGroup hierarchy = ClassifyHierarchy(hwLower);
                float widthMeters = ResolveRoadWidth(hwLower, resolvedLanes);

                string rawSurface = properties["surface"]?.Value<string>() ?? "asphalt";
                RoadSurfaceKind surfaceKind = ResolveRoadSurfaceKind(hwLower, rawSurface);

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

                result.Add(new RoadFeatureData
                {
                    RoadName = properties["name"]?.Value<string>() ?? hwLower,
                    Highway = hwLower,
                    Lanes = resolvedLanes,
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

        private static bool IsNonPlayableIlhaRoad(string roadName, JArray coords)
        {
            if (!string.IsNullOrEmpty(roadName) &&
                roadName.IndexOf("Murtala Mohamed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (coords == null) return false;
            for (int i = 0; i < coords.Count; i++)
            {
                if (!(coords[i] is JArray pt) || pt.Count < 2) continue;
                double lon = pt[0].Value<double>();
                double lat = pt[1].Value<double>();
                if (lat > -8.8056 && lon < 13.2275)
                {
                    return true;
                }
            }

            return false;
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

        private static float ResolveRoadWidth(string highwayLower, int resolvedLanes)
        {
            int lanes = Mathf.Max(1, resolvedLanes);
            float width = lanes * 4.0f;

            if (lanes == 1)
            {
                width = Mathf.Max(width, 6.5f);
            }
            else if (lanes == 2)
            {
                float minTwoLane = (highwayLower == "secondary" || highwayLower == "secondary_link") ? 9.5f : 8.5f;
                width = Mathf.Max(width, minTwoLane);
            }

            if (highwayLower == "trunk" || highwayLower == "primary")
            {
                width = Mathf.Max(width, 12.5f);
            }

            return width;
        }

        private static RoadSurfaceKind ResolveRoadSurfaceKind(string highwayLower, string rawSurface)
        {
            if (!string.Equals(highwayLower, "unclassified", StringComparison.Ordinal))
            {
                return RoadSurfaceKind.Asphalt;
            }

            RoadSurfaceKind parsed = RoadSurfaceTag.ParseSurfaceKind(rawSurface);
            return (parsed == RoadSurfaceKind.Dirt || parsed == RoadSurfaceKind.Unpaved)
                ? parsed
                : RoadSurfaceKind.Asphalt;
        }

        private static int EstimateFallbackLanes(string highwayLower, bool isOneway)
        {
            if (highwayLower == "trunk" || highwayLower == "primary") return 3;
            if (highwayLower == "secondary") return 2;
            if (highwayLower.EndsWith("_link", StringComparison.Ordinal))
            {
                return isOneway ? 1 : 2;
            }
            return isOneway ? 1 : 2;
        }

        private static float ResolveBaseElevation(RoadHierarchyGroup hierarchy, bool isRoundabout, bool isTunnel, int layer)
        {
            return 0f;
        }

        internal static float ResolveHierarchySurfaceOffset(
            RoadHierarchyGroup hierarchy,
            bool isRoundabout,
            MapReliefMode reliefMode = MapReliefMode.SmoothRelief)
        {
            bool useSmoothReliefOffsets = reliefMode != MapReliefMode.FlatBase;
            if (isRoundabout || hierarchy == RoadHierarchyGroup.TrunkPrimary)
            {
                return useSmoothReliefOffsets ? 0.030f : 0.024f;
            }

            if (hierarchy == RoadHierarchyGroup.Secondary)
            {
                return useSmoothReliefOffsets ? 0.015f : 0.012f;
            }

            return 0f;
        }

        internal static Quaternion ComputeSlopeAlignedRotation(Vector3 tangentForward)
        {
            Vector3 fwd = tangentForward.sqrMagnitude > 0.0001f ? tangentForward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 up = right.sqrMagnitude > 0.0001f
                ? Vector3.Cross(fwd, right.normalized).normalized
                : Vector3.up;
            return Quaternion.LookRotation(fwd, up);
        }

        private static void BuildRoadNetwork(
            List<RoadFeatureData> roads,
            Bounds mapBounds,
            MaterialsBundle mats,
            MapReliefMode reliefMode,
            bool generateCurbs,
            Func<float, float, float> sampleDrapedEdgeWorldY,
            Func<float, float, float> sampleTerrainWorldY,
            out int trunkPrimaryCount,
            out int secondaryCount,
            out int tertiaryCount,
            out int unpavedOrDirtCount,
            out SplineContainer[] trafficSplineContainers,
            out int gantriesPlaced,
            ref int meshChunkCount)
        {
            bool enableGradeSeparatedStructures = reliefMode == MapReliefMode.ReliefWithStructures;
            bool emitCurbs = reliefMode == MapReliefMode.SmoothRelief
                ? generateCurbs
                : (generateCurbs || reliefMode == MapReliefMode.FlatBase);
            float baseGroundSkirtDrop = reliefMode == MapReliefMode.FlatBase
                ? 0.25f
                : (reliefMode == MapReliefMode.SmoothRelief ? 0.45f : 1.10f);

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
            var curbChunks = emitCurbs ? new Dictionary<RoadHierarchyGroup, ChunkAccumulator>() : null;
            var laneLineChunks = new Dictionary<RoadHierarchyGroup, ChunkAccumulator>();
            Transform apronRoot = CreateChild(root.transform, "Junction_Aprons", isStatic: true).transform;
            var apronAsphaltAcc = new ChunkAccumulator
            {
                SurfaceKind = RoadSurfaceKind.Asphalt,
                RawSurface = "asphalt",
                RepresentativeHighway = "junction"
            };
            var apronGroundAcc = new ChunkAccumulator
            {
                SurfaceKind = RoadSurfaceKind.Ground,
                RawSurface = "ground",
                RepresentativeHighway = "junction"
            };

            Dictionary<LuandaRoadReliefSolverAndStructures.GraphNodeKey, int> junctionDegreeMap = emitCurbs
                ? BuildRoadJunctionDegrees(roads, enableGradeSeparatedStructures)
                : null;
            (float minX, float maxX, float minZ, float maxZ)[] roadBoundsXZ = emitCurbs
                ? BuildRoadBoundsXZ(roads)
                : null;

            List<JunctionPadZone> junctionZones = BuildJunctionApronsAndCollectZones(
                roads, enableGradeSeparatedStructures, baseGroundSkirtDrop, sampleDrapedEdgeWorldY,
                apronRoot, mats, apronAsphaltAcc, apronGroundAcc, ref meshChunkCount);
            Dictionary<(int bx, int bz), List<JunctionPadZone>> junctionZoneBuckets = BuildJunctionZoneBuckets(junctionZones);

            var placedZebraCenters = new List<Vector2>(256);

            foreach (RoadHierarchyGroup grp in Enum.GetValues(typeof(RoadHierarchyGroup)))
            {
                if (emitCurbs)
                {
                    curbChunks[grp] = new ChunkAccumulator();
                }
                laneLineChunks[grp] = new ChunkAccumulator();
            }

            for (int rIdx = 0; rIdx < roads.Count; rIdx++)
            {
                RoadFeatureData road = roads[rIdx];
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

                // 1. Add spline to Unity.Splines container for this hierarchy (exact physical draped Y)
                var spline = new Spline();
                for (int p = 0; p < road.Points.Length; p++)
                {
                    Vector3 pt = road.Points[p];
                    spline.Add(new BezierKnot(new float3(pt.x, pt.y, pt.z)), TangentMode.Linear);
                }
                spline.Closed = false;
                splineContainers[road.Hierarchy].splines.Add(spline);

                // 2. Build visual deck (+0.030f/+0.015f/0.000f hierarchy offset + asphalt side skirt on ground)
                //    AND collider deck at exact physical Y (groundY + 0.18f in SmoothRelief)
                int activeLayer = ResolveActiveRoadLayer(road, enableGradeSeparatedStructures);
                float deckSkirtDrop = activeLayer > 0 ? 0f : baseGroundSkirtDrop;
                float visualOffset = ResolveHierarchySurfaceOffset(road.Hierarchy, road.IsRoundabout, reliefMode);
                Mesh visualDeckMesh = BuildRibbonMesh(
                    road.Points, road.WidthMeters, road.WidthMeters * 0.25f, 6f,
                    skirtDropMeters: deckSkirtDrop, visualYOffset: visualOffset, sampleDrapedEdgeWorldY: sampleDrapedEdgeWorldY);
                Mesh colliderDeckMesh = BuildRibbonMesh(
                    road.Points, road.WidthMeters, road.WidthMeters * 0.25f, 6f,
                    skirtDropMeters: 0f, visualYOffset: 0f, sampleDrapedEdgeWorldY: sampleDrapedEdgeWorldY);

                if (visualDeckMesh != null && visualDeckMesh.vertexCount > 0)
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
                        acc, visualDeckMesh,
                        groupRoots[road.Hierarchy],
                        $"RoadMesh_{road.Hierarchy}_{road.SurfaceKind}",
                        road.SurfaceKind == RoadSurfaceKind.Asphalt ? mats.Asphalt : mats.Ground,
                        withCollider: true,
                        attachSurfaceTag: true,
                        ref meshChunkCount,
                        colliderPieceMesh: colliderDeckMesh);
                }
                else if (colliderDeckMesh != null)
                {
                    UnityEngine.Object.DestroyImmediate(colliderDeckMesh);
                }

                // 3. Decorative concrete curbs (disabled by default in SmoothRelief to eliminate crossing streaks)
                if (emitCurbs)
                {
                    Mesh curbMesh = BuildCurbMeshes(
                        road.Points, road.WidthMeters, curbWidth: CurbWidthMeters,
                        road.StructureOffsets, roads, rIdx, junctionDegreeMap, visualOffset, activeLayer,
                        skirtDropMeters: baseGroundSkirtDrop, roadBoundsXZ: roadBoundsXZ);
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
                }

                // 4. Center dashed lane markings for >= 2 lanes & >= 8.0m width (0 physical medians/cubes on road axis)
                bool drawsCenterLine = road.SurfaceKind == RoadSurfaceKind.Asphalt
                    && road.Lanes >= 2
                    && road.WidthMeters >= 8.0f;
                if (drawsCenterLine)
                {
                    Mesh dashMesh = BuildCenterDashLinesMesh(
                        road.Points, dashWidth: 0.22f, dashLength: 3.2f, gapLength: 4.3f,
                        verticalOffset: visualOffset + 0.008f,
                        junctionBuckets: junctionZoneBuckets,
                        roadLayer: activeLayer);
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

                // 6. Zebra crossings (+0.010m, no collider) approaching TrunkPrimary & Secondary intersections
                if (road.SurfaceKind == RoadSurfaceKind.Asphalt &&
                    (road.Hierarchy == RoadHierarchyGroup.TrunkPrimary || road.Hierarchy == RoadHierarchyGroup.Secondary) &&
                    !road.IsRoundabout && !road.IsBridge && !road.IsTunnel && activeLayer == 0)
                {
                    Mesh zebraMesh = BuildZebraCrossingsMesh(
                        road.Points, road.WidthMeters,
                        verticalOffset: visualOffset + 0.010f,
                        junctionZones, junctionZoneBuckets, placedZebraCenters);
                    if (zebraMesh != null && zebraMesh.vertexCount > 0)
                    {
                        AddMeshWithChunkFlush(
                            laneLineChunks[road.Hierarchy], zebraMesh,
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

            FlushChunkAccumulator(
                apronAsphaltAcc, apronRoot, "RoadMesh_JunctionAprons_Asphalt",
                mats.Asphalt, withCollider: true, attachSurfaceTag: true, ref meshChunkCount);
            FlushChunkAccumulator(
                apronGroundAcc, apronRoot, "RoadMesh_JunctionAprons_Ground",
                mats.Ground, withCollider: true, attachSurfaceTag: true, ref meshChunkCount);

            gantriesPlaced = BuildRoadSignageGantries(roads, mapBounds, root.transform, mats, sampleTerrainWorldY, ref meshChunkCount);

            foreach (RoadHierarchyGroup grp in Enum.GetValues(typeof(RoadHierarchyGroup)))
            {
                if (emitCurbs)
                {
                    FlushChunkAccumulator(
                        curbChunks[grp], groupRoots[grp], $"CurbMesh_{grp}",
                        mats.Curb, withCollider: false, attachSurfaceTag: false, ref meshChunkCount);
                }
                FlushChunkAccumulator(
                    laneLineChunks[grp], groupRoots[grp], $"LaneLineMesh_{grp}",
                    mats.LaneLine, withCollider: false, attachSurfaceTag: false, ref meshChunkCount);
            }

            trafficSplineContainers = new[]
            {
                splineContainers[RoadHierarchyGroup.TrunkPrimary].container,
                splineContainers[RoadHierarchyGroup.Secondary].container
            };
        }

        private static int ResolveActiveRoadLayer(RoadFeatureData road, bool enableGradeSeparatedStructures)
        {
            if (!enableGradeSeparatedStructures)
            {
                return 0;
            }

            if (road.StructureOffsets != null)
            {
                for (int i = 0; i < road.StructureOffsets.Length; i++)
                {
                    if (Mathf.Abs(road.StructureOffsets[i]) > 0.10f)
                    {
                        return LuandaRoadReliefSolverAndStructures.ResolveEffectiveLayer(road);
                    }
                }
            }

            return 0;
        }

        private static Dictionary<LuandaRoadReliefSolverAndStructures.GraphNodeKey, int> BuildRoadJunctionDegrees(
            IReadOnlyList<RoadFeatureData> roads,
            bool enableGradeSeparatedStructures)
        {
            var deg = new Dictionary<LuandaRoadReliefSolverAndStructures.GraphNodeKey, int>(4096);
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                if (pts == null || pts.Length < 2) continue;
                int layer = ResolveActiveRoadLayer(roads[r], enableGradeSeparatedStructures);
                for (int i = 0; i < pts.Length; i++)
                {
                    var key = new LuandaRoadReliefSolverAndStructures.GraphNodeKey(pts[i], layer);
                    int contrib = (i == 0 || i == pts.Length - 1) ? 1 : 2;
                    deg[key] = deg.TryGetValue(key, out int cur) ? (cur + contrib) : contrib;
                }
            }
            return deg;
        }

        internal static void AddMeshWithChunkFlush(
            ChunkAccumulator acc,
            Mesh pieceMesh,
            Transform parent,
            string chunkPrefix,
            Material material,
            bool withCollider,
            bool attachSurfaceTag,
            ref int chunkCounter,
            Mesh colliderPieceMesh = null)
        {
            if (acc.PendingVertexCount + pieceMesh.vertexCount > MaxVerticesPerCombinedChunk && acc.PendingMeshes.Count > 0)
            {
                FlushChunkAccumulator(acc, parent, chunkPrefix, material, withCollider, attachSurfaceTag, ref chunkCounter);
            }

            acc.PendingMeshes.Add(pieceMesh);
            if (colliderPieceMesh != null)
            {
                acc.PendingColliderMeshes.Add(colliderPieceMesh);
            }
            acc.PendingVertexCount += pieceMesh.vertexCount;
        }

        internal static void FlushChunkAccumulator(
            ChunkAccumulator acc,
            Transform parent,
            string chunkPrefix,
            Material material,
            bool withCollider,
            bool attachSurfaceTag,
            ref int chunkCounter)
        {
            if (acc.PendingMeshes.Count == 0) return;

            bool hasSeparateColliderMeshes = withCollider && acc.PendingColliderMeshes.Count == acc.PendingMeshes.Count;
            Mesh combinedVisual = CombineAndSaveMesh(acc.PendingMeshes, $"{chunkPrefix}_{chunkCounter:00}");
            Mesh combinedCollider = combinedVisual;
            if (hasSeparateColliderMeshes)
            {
                combinedCollider = CombineAndSaveMesh(acc.PendingColliderMeshes, $"{chunkPrefix}_{chunkCounter:00}_Col");
            }
            else if (acc.PendingColliderMeshes.Count > 0)
            {
                for (int i = 0; i < acc.PendingColliderMeshes.Count; i++)
                {
                    UnityEngine.Object.DestroyImmediate(acc.PendingColliderMeshes[i]);
                }
                acc.PendingColliderMeshes.Clear();
            }

            acc.PendingVertexCount = 0;

            var chunkGo = CreateChild(parent, combinedVisual.name, isStatic: true);
            var mf = chunkGo.AddComponent<MeshFilter>();
            mf.sharedMesh = combinedVisual;

            var mr = chunkGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;

            if (withCollider)
            {
                var mc = chunkGo.AddComponent<MeshCollider>();
                mc.sharedMesh = combinedCollider;
            }

            if (attachSurfaceTag)
            {
                var tag = chunkGo.AddComponent<RoadSurfaceTag>();
                int avgLanes = acc.SegmentCount > 0 ? Mathf.Max(1, Mathf.RoundToInt(acc.LanesSum / (float)acc.SegmentCount)) : 2;
                tag.Configure(acc.SurfaceKind, acc.RawSurface, acc.RepresentativeHighway, avgLanes, acc.SegmentCount);
            }

            chunkCounter++;
        }

        private static Mesh CombineAndSaveMesh(List<Mesh> pieces, string assetName)
        {
            var combine = new CombineInstance[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                combine[i] = new CombineInstance
                {
                    mesh = pieces[i],
                    transform = Matrix4x4.identity
                };
            }

            var combinedMesh = new Mesh
            {
                indexFormat = IndexFormat.UInt16,
                name = assetName
            };
            combinedMesh.CombineMeshes(combine, mergeSubMeshes: true, useMatrices: false);
            combinedMesh.RecalculateBounds();

            for (int i = 0; i < pieces.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(pieces[i]);
            }
            pieces.Clear();

            AssetDatabase.CreateAsset(combinedMesh, $"{GeneratedMeshesFolder}/{assetName}.asset");
            return combinedMesh;
        }

        internal static Mesh BuildRibbonMesh(
            Vector3[] points,
            float width,
            float uScale,
            float vMetersPerTile,
            float skirtDropMeters = 0f,
            float visualYOffset = 0f,
            Func<float, float, float> sampleDrapedEdgeWorldY = null)
        {
            if (points == null || points.Length < 2) return null;

            int count = points.Length;
            bool emitSkirts = skirtDropMeters > 0.01f;
            bool drapeEdges = sampleDrapedEdgeWorldY != null;
            int topStride = drapeEdges ? 3 : 2;
            float halfW = width * 0.5f;

            var verts = new List<Vector3>(count * (topStride + (emitSkirts ? 4 : 0)));
            var normals = new List<Vector3>(verts.Capacity);
            var uvs = new List<Vector2>(verts.Capacity);
            var tris = new List<int>((count - 1) * ((drapeEdges ? 12 : 6) + (emitSkirts ? 12 : 0)));

            var miters = new Vector3[count];
            var topLeft = new Vector3[count];
            var topCenter = drapeEdges ? new Vector3[count] : null;
            var topRight = new Vector3[count];
            var arcUvs = new float[count];

            float dist = 0f;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) dist += Vector3.Distance(points[i - 1], points[i]);
                miters[i] = ComputeMiterRight(points, i, halfW);
                Vector3 center = points[i] + new Vector3(0f, visualYOffset, 0f);
                Vector3 lPos = center - miters[i];
                Vector3 rPos = center + miters[i];
                if (drapeEdges)
                {
                    lPos.y = sampleDrapedEdgeWorldY(lPos.x, lPos.z) + visualYOffset;
                    rPos.y = sampleDrapedEdgeWorldY(rPos.x, rPos.z) + visualYOffset;
                    topCenter[i] = center;
                }
                topLeft[i] = lPos;
                topRight[i] = rPos;
                arcUvs[i] = dist / Mathf.Max(0.5f, vMetersPerTile);
            }

            // 1. Main road driving top deck
            float maxU = Mathf.Max(1f, uScale);
            for (int i = 0; i < count; i++)
            {
                Vector3 fwd3D = i < count - 1 ? (points[i + 1] - points[i]) : (points[i] - points[i - 1]);
                Vector3 acrossVec = drapeEdges ? (topRight[i] - topLeft[i]) : miters[i];
                Vector3 slopeNorm = fwd3D.sqrMagnitude > 0.0001f && acrossVec.sqrMagnitude > 0.0001f
                    ? Vector3.Cross(fwd3D.normalized, acrossVec.normalized).normalized
                    : Vector3.up;
                if (slopeNorm.y < 0f) slopeNorm = -slopeNorm;

                if (drapeEdges)
                {
                    verts.Add(topLeft[i]);
                    verts.Add(topCenter[i]);
                    verts.Add(topRight[i]);
                    normals.Add(slopeNorm);
                    normals.Add(slopeNorm);
                    normals.Add(slopeNorm);
                    uvs.Add(new Vector2(0f, arcUvs[i]));
                    uvs.Add(new Vector2(maxU * 0.5f, arcUvs[i]));
                    uvs.Add(new Vector2(maxU, arcUvs[i]));

                    if (i < count - 1)
                    {
                        int vIdx = i * 3;
                        int next = (i + 1) * 3;
                        tris.Add(vIdx); tris.Add(next); tris.Add(vIdx + 1);
                        tris.Add(vIdx + 1); tris.Add(next); tris.Add(next + 1);
                        tris.Add(vIdx + 1); tris.Add(next + 1); tris.Add(vIdx + 2);
                        tris.Add(vIdx + 2); tris.Add(next + 1); tris.Add(next + 2);
                    }
                }
                else
                {
                    verts.Add(topLeft[i]);
                    verts.Add(topRight[i]);
                    normals.Add(slopeNorm);
                    normals.Add(slopeNorm);
                    uvs.Add(new Vector2(0f, arcUvs[i]));
                    uvs.Add(new Vector2(maxU, arcUvs[i]));

                    if (i < count - 1)
                    {
                        int vIdx = i * 2;
                        tris.Add(vIdx); tris.Add(vIdx + 2); tris.Add(vIdx + 1);
                        tris.Add(vIdx + 1); tris.Add(vIdx + 2); tris.Add(vIdx + 3);
                    }
                }
            }

            // 2. Vertical outer road skirts (-0.65m in Y) to eliminate slope edge gaps and under-road shadows
            if (emitSkirts)
            {
                Vector3 downVec = new Vector3(0f, -skirtDropMeters, 0f);
                int leftStart = verts.Count;
                for (int i = 0; i < count; i++)
                {
                    Vector3 flatRight = new Vector3(miters[i].x, 0f, miters[i].z).normalized;
                    if (flatRight.sqrMagnitude < 0.0001f) flatRight = Vector3.right;
                    verts.Add(topLeft[i] + downVec);
                    verts.Add(topLeft[i]);
                    normals.Add(-flatRight);
                    normals.Add(-flatRight);
                    uvs.Add(new Vector2(0f, arcUvs[i]));
                    uvs.Add(new Vector2(0.1f, arcUvs[i]));

                    if (i < count - 1)
                    {
                        int vIdx = leftStart + i * 2;
                        tris.Add(vIdx); tris.Add(vIdx + 2); tris.Add(vIdx + 3);
                        tris.Add(vIdx); tris.Add(vIdx + 3); tris.Add(vIdx + 1);
                    }
                }

                int rightStart = verts.Count;
                for (int i = 0; i < count; i++)
                {
                    Vector3 flatRight = new Vector3(miters[i].x, 0f, miters[i].z).normalized;
                    if (flatRight.sqrMagnitude < 0.0001f) flatRight = Vector3.right;
                    verts.Add(topRight[i]);
                    verts.Add(topRight[i] + downVec);
                    normals.Add(flatRight);
                    normals.Add(flatRight);
                    uvs.Add(new Vector2(0.1f, arcUvs[i]));
                    uvs.Add(new Vector2(0f, arcUvs[i]));

                    if (i < count - 1)
                    {
                        int vIdx = rightStart + i * 2;
                        tris.Add(vIdx); tris.Add(vIdx + 2); tris.Add(vIdx + 3);
                        tris.Add(vIdx); tris.Add(vIdx + 3); tris.Add(vIdx + 1);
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

        internal static Mesh BuildCurbMeshes(
            Vector3[] points,
            float roadWidth,
            float curbWidth,
            float[] structureOffsets = null,
            IReadOnlyList<RoadFeatureData> allRoads = null,
            int selfRoadIndex = -1,
            Dictionary<LuandaRoadReliefSolverAndStructures.GraphNodeKey, int> junctionDegreeMap = null,
            float visualYOffset = 0f,
            int roadLayer = 0,
            float skirtDropMeters = 0.65f,
            IReadOnlyList<(float minX, float maxX, float minZ, float maxZ)> roadBoundsXZ = null)
        {
            if (points == null || points.Length < 2) return null;

            float junctionSetbackMeters = Mathf.Max(4.5f, roadWidth * 0.5f + 1.5f);
            ResampleForJunctionSetback(
                points, structureOffsets, junctionDegreeMap, roadLayer, junctionSetbackMeters,
                out Vector3[] curbPts, out float[] curbOffsets, out bool[] nearJunctionSeg);

            int count = curbPts.Length;
            bool hasOffsets = curbOffsets != null && curbOffsets.Length == count;
            float halfRoad = roadWidth * 0.5f;
            float outerOffset = halfRoad + curbWidth;
            float skirtOffset = outerOffset + 0.55f;
            float skirtDrop = Mathf.Max(0.05f, skirtDropMeters);

            var verts = new List<Vector3>(count * 8);
            var normals = new List<Vector3>(count * 8);
            var uvs = new List<Vector2>(count * 8);
            var tris = new List<int>((count - 1) * 24);

            var unitMiters = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                unitMiters[i] = ComputeMiterRight(curbPts, i, 1f);
            }

            for (int side = -1; side <= 1; side += 2)
            {
                var emitSeg = new bool[count - 1];
                bool anySeg = false;
                for (int i = 0; i < count - 1; i++)
                {
                    if (nearJunctionSeg[i])
                    {
                        continue;
                    }

                    if (hasOffsets && (Mathf.Abs(curbOffsets[i]) > 0.18f || Mathf.Abs(curbOffsets[i + 1]) > 0.18f))
                    {
                        continue;
                    }

                    if (allRoads != null && selfRoadIndex >= 0)
                    {
                        Vector3 edgeA = curbPts[i] + unitMiters[i] * (side * (halfRoad + curbWidth * 0.45f));
                        Vector3 edgeB = curbPts[i + 1] + unitMiters[i + 1] * (side * (halfRoad + curbWidth * 0.45f));
                        Vector3 midCurb = 0.5f * (edgeA + edgeB);
                        Vector3 outerMid = 0.5f * (
                            (curbPts[i] + unitMiters[i] * (side * outerOffset)) +
                            (curbPts[i + 1] + unitMiters[i + 1] * (side * outerOffset)));
                        if (IsPointOverlappedBySameLevelRoad(midCurb, allRoads, selfRoadIndex, roadBoundsXZ) ||
                            IsPointOverlappedBySameLevelRoad(edgeA, allRoads, selfRoadIndex, roadBoundsXZ) ||
                            IsPointOverlappedBySameLevelRoad(edgeB, allRoads, selfRoadIndex, roadBoundsXZ) ||
                            IsPointOverlappedBySameLevelRoad(outerMid, allRoads, selfRoadIndex, roadBoundsXZ))
                        {
                            continue;
                        }
                    }

                    emitSeg[i] = true;
                    anySeg = true;
                }

                if (!anySeg) continue;

                int segIdx = 0;
                while (segIdx < count - 1)
                {
                    if (!emitSeg[segIdx])
                    {
                        segIdx++;
                        continue;
                    }

                    int spanStart = segIdx;
                    while (segIdx < count - 1 && emitSeg[segIdx])
                    {
                        segIdx++;
                    }
                    int spanEnd = segIdx;

                    // 1. Horizontal berm top aligned flush with rendered road surface
                    int topOffset = verts.Count;
                    float dist = 0f;
                    for (int i = spanStart; i <= spanEnd; i++)
                    {
                        if (i > spanStart) dist += Vector3.Distance(curbPts[i - 1], curbPts[i]);
                        Vector3 unitMiter = unitMiters[i];
                        Vector3 fwd3D = i < spanEnd ? (curbPts[i + 1] - curbPts[i]) : (curbPts[i] - curbPts[i - 1]);
                        Vector3 topNorm = fwd3D.sqrMagnitude > 0.0001f && unitMiter.sqrMagnitude > 0.0001f
                            ? Vector3.Cross(fwd3D.normalized, unitMiter.normalized).normalized
                            : Vector3.up;
                        if (topNorm.y < 0f) topNorm = -topNorm;

                        float curbY = curbPts[i].y + visualYOffset - 0.012f;
                        Vector3 basePt = new Vector3(curbPts[i].x, curbY, curbPts[i].z);
                        Vector3 inner = basePt + unitMiter * (side * halfRoad);
                        Vector3 outer = basePt + unitMiter * (side * outerOffset);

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

                        normals.Add(topNorm);
                        normals.Add(topNorm);
                        float v = dist / 4f;
                        uvs.Add(new Vector2(0f, v));
                        uvs.Add(new Vector2(1f, v));

                        if (i < spanEnd)
                        {
                            int localIdx = (i - spanStart) * 2;
                            int vIdx = topOffset + localIdx;
                            tris.Add(vIdx);
                            tris.Add(vIdx + 2);
                            tris.Add(vIdx + 1);
                            tris.Add(vIdx + 1);
                            tris.Add(vIdx + 2);
                            tris.Add(vIdx + 3);
                        }
                    }

                    // 2. Deep concrete shoulder skirt (-0.65m in Y) sealing into carved terrain (roadY - 0.25f)
                    int skirtBase = verts.Count;
                    dist = 0f;
                    for (int i = spanStart; i <= spanEnd; i++)
                    {
                        if (i > spanStart) dist += Vector3.Distance(curbPts[i - 1], curbPts[i]);
                        Vector3 unitMiter = unitMiters[i];
                        float curbY = curbPts[i].y + visualYOffset - 0.012f;

                        Vector3 outerTop = new Vector3(curbPts[i].x, curbY, curbPts[i].z) + unitMiter * (side * outerOffset);
                        Vector3 skirtBot = new Vector3(curbPts[i].x, curbY - skirtDrop, curbPts[i].z) + unitMiter * (side * skirtOffset);
                        Vector3 slopeVec = skirtBot - outerTop;
                        Vector3 fwd3D = i < spanEnd ? (curbPts[i + 1] - curbPts[i]) : (curbPts[i] - curbPts[i - 1]);
                        Vector3 skirtNorm = fwd3D.sqrMagnitude > 0.0001f && slopeVec.sqrMagnitude > 0.0001f
                            ? Vector3.Cross(fwd3D.normalized, (side > 0 ? slopeVec : -slopeVec).normalized).normalized
                            : Vector3.up;
                        if (skirtNorm.y < 0f) skirtNorm = -skirtNorm;

                        if (side > 0)
                        {
                            verts.Add(outerTop);
                            verts.Add(skirtBot);
                        }
                        else
                        {
                            verts.Add(skirtBot);
                            verts.Add(outerTop);
                        }

                        normals.Add(skirtNorm);
                        normals.Add(skirtNorm);
                        float v = dist / 4f;
                        uvs.Add(new Vector2(0f, v));
                        uvs.Add(new Vector2(1f, v));

                        if (i < spanEnd)
                        {
                            int localIdx = (i - spanStart) * 2;
                            int vIdx = skirtBase + localIdx;
                            tris.Add(vIdx);
                            tris.Add(vIdx + 2);
                            tris.Add(vIdx + 1);
                            tris.Add(vIdx + 1);
                            tris.Add(vIdx + 2);
                            tris.Add(vIdx + 3);
                        }
                    }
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

        private static void ResampleForJunctionSetback(
            Vector3[] points,
            float[] structureOffsets,
            Dictionary<LuandaRoadReliefSolverAndStructures.GraphNodeKey, int> junctionDegreeMap,
            int roadLayer,
            float setbackMeters,
            out Vector3[] resampledPts,
            out float[] resampledOffsets,
            out bool[] suppressedSeg)
        {
            if (junctionDegreeMap == null || setbackMeters <= 0.05f)
            {
                resampledPts = points;
                resampledOffsets = structureOffsets;
                suppressedSeg = new bool[points.Length - 1];
                return;
            }

            int count = points.Length;
            var rawArc = new float[count];
            var junctionArcs = new List<float>();
            for (int i = 0; i < count; i++)
            {
                if (i > 0) rawArc[i] = rawArc[i - 1] + Vector3.Distance(points[i - 1], points[i]);
                if (junctionDegreeMap.TryGetValue(new LuandaRoadReliefSolverAndStructures.GraphNodeKey(points[i], roadLayer), out int deg) && deg >= 3)
                {
                    junctionArcs.Add(rawArc[i]);
                }
            }

            if (junctionArcs.Count == 0)
            {
                resampledPts = points;
                resampledOffsets = structureOffsets;
                suppressedSeg = new bool[count - 1];
                return;
            }

            bool hasOff = structureOffsets != null && structureOffsets.Length == count;
            var outPts = new List<Vector3>(count + junctionArcs.Count * 2);
            var outOffs = hasOff ? new List<float>(count + junctionArcs.Count * 2) : null;
            var outArcs = new List<float>(count + junctionArcs.Count * 2);

            for (int i = 0; i < count - 1; i++)
            {
                float a0 = rawArc[i];
                float a1 = rawArc[i + 1];
                float segLen = a1 - a0;

                outPts.Add(points[i]);
                if (hasOff) outOffs.Add(structureOffsets[i]);
                outArcs.Add(a0);

                if (segLen > 0.10f)
                {
                    var splitTs = new List<float>(2);
                    for (int j = 0; j < junctionArcs.Count; j++)
                    {
                        float ja = junctionArcs[j];
                        float targetLow = ja - setbackMeters;
                        float targetHigh = ja + setbackMeters;
                        if (targetLow > a0 + 0.05f && targetLow < a1 - 0.05f) splitTs.Add((targetLow - a0) / segLen);
                        if (targetHigh > a0 + 0.05f && targetHigh < a1 - 0.05f) splitTs.Add((targetHigh - a0) / segLen);
                    }

                    if (splitTs.Count > 0)
                    {
                        splitTs.Sort();
                        float prevT = 0f;
                        for (int s = 0; s < splitTs.Count; s++)
                        {
                            float t = splitTs[s];
                            if (t - prevT < 0.02f) continue;
                            prevT = t;
                            outPts.Add(Vector3.Lerp(points[i], points[i + 1], t));
                            if (hasOff) outOffs.Add(Mathf.Lerp(structureOffsets[i], structureOffsets[i + 1], t));
                            outArcs.Add(Mathf.Lerp(a0, a1, t));
                        }
                    }
                }
            }

            outPts.Add(points[count - 1]);
            if (hasOff) outOffs.Add(structureOffsets[count - 1]);
            outArcs.Add(rawArc[count - 1]);

            resampledPts = outPts.ToArray();
            resampledOffsets = hasOff ? outOffs.ToArray() : null;
            suppressedSeg = new bool[resampledPts.Length - 1];

            for (int i = 0; i < resampledPts.Length - 1; i++)
            {
                float midArc = 0.5f * (outArcs[i] + outArcs[i + 1]);
                for (int j = 0; j < junctionArcs.Count; j++)
                {
                    if (Mathf.Abs(midArc - junctionArcs[j]) < setbackMeters - 0.03f)
                    {
                        suppressedSeg[i] = true;
                        break;
                    }
                }
            }
        }

        private static (float minX, float maxX, float minZ, float maxZ)[] BuildRoadBoundsXZ(
            IReadOnlyList<RoadFeatureData> roads)
        {
            var bounds = new (float minX, float maxX, float minZ, float maxZ)[roads.Count];
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                if (pts == null || pts.Length == 0) continue;
                float minX = float.MaxValue, maxX = float.MinValue;
                float minZ = float.MaxValue, maxZ = float.MinValue;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (pts[i].x < minX) minX = pts[i].x;
                    if (pts[i].x > maxX) maxX = pts[i].x;
                    if (pts[i].z < minZ) minZ = pts[i].z;
                    if (pts[i].z > maxZ) maxZ = pts[i].z;
                }
                bounds[r] = (minX, maxX, minZ, maxZ);
            }
            return bounds;
        }

        internal static bool IsPointOverlappedBySameLevelRoad(
            Vector3 probe,
            IReadOnlyList<RoadFeatureData> allRoads,
            int selfRoadIndex,
            IReadOnlyList<(float minX, float maxX, float minZ, float maxZ)> roadBoundsXZ = null)
        {
            Vector2 p2 = new Vector2(probe.x, probe.z);
            for (int r = 0; r < allRoads.Count; r++)
            {
                if (r == selfRoadIndex) continue;
                RoadFeatureData other = allRoads[r];
                float otherHalf = other.WidthMeters * 0.5f;
                float pad = otherHalf + 0.05f;
                if (roadBoundsXZ != null)
                {
                    var b = roadBoundsXZ[r];
                    if (probe.x < b.minX - pad || probe.x > b.maxX + pad ||
                        probe.z < b.minZ - pad || probe.z > b.maxZ + pad)
                    {
                        continue;
                    }
                }

                Vector3[] oPts = other.Points;
                for (int i = 0; i < oPts.Length - 1; i++)
                {
                    Vector2 a2 = new Vector2(oPts[i].x, oPts[i].z);
                    Vector2 b2 = new Vector2(oPts[i + 1].x, oPts[i + 1].z);
                    Vector2 ab2 = b2 - a2;
                    float lenSq = ab2.sqrMagnitude;
                    float t = lenSq > 1e-4f ? Mathf.Clamp01(Vector2.Dot(p2 - a2, ab2) / lenSq) : 0f;
                    Vector3 closest = Vector3.Lerp(oPts[i], oPts[i + 1], t);
                    if (Mathf.Abs(closest.y - probe.y) > 0.45f) continue;

                    float distXZ = Vector2.Distance(p2, new Vector2(closest.x, closest.z));
                    if (distXZ < pad)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal readonly struct JunctionPadZone
        {
            public readonly Vector3 Center;
            public readonly float Radius;
            public readonly int Layer;

            public JunctionPadZone(Vector3 center, float radius, int layer)
            {
                Center = center;
                Radius = radius;
                Layer = layer;
            }
        }

        private struct JunctionArmInfo
        {
            public Vector2 Dir;
            public float Angle;
            public float HalfW;
            public float MaxReach;
            public bool HasAsphalt;
            public RoadHierarchyGroup Hierarchy;
        }

        private static List<JunctionPadZone> BuildJunctionApronsAndCollectZones(
            List<RoadFeatureData> roads,
            bool enableGradeSeparatedStructures,
            float baseGroundSkirtDrop,
            Func<float, float, float> sampleDrapedEdgeWorldY,
            Transform apronRoot,
            MaterialsBundle mats,
            ChunkAccumulator apronAsphaltAcc,
            ChunkAccumulator apronGroundAcc,
            ref int meshChunkCount)
        {
            var zones = new List<JunctionPadZone>(512);
            if (roads == null || roads.Count == 0) return zones;

            // 1. Cluster all road nodes spatially within <= 0.75m per layer
            const float mergeRadiusSq = 0.75f * 0.75f;
            var cellBuckets = new Dictionary<(int cx, int cz, int layer), List<int>>(4096);
            var clusterPos = new List<Vector3>(8192);
            var clusterLayer = new List<int>(8192);
            var clusterOccurrences = new List<List<(int roadIdx, int ptIdx)>>(8192);

            for (int r = 0; r < roads.Count; r++)
            {
                RoadFeatureData road = roads[r];
                Vector3[] pts = road.Points;
                if (pts == null || pts.Length < 2) continue;
                int layer = ResolveActiveRoadLayer(road, enableGradeSeparatedStructures);

                for (int i = 0; i < pts.Length; i++)
                {
                    Vector3 pt = pts[i];
                    var p2 = new Vector2(pt.x, pt.z);
                    int cx = Mathf.FloorToInt(pt.x);
                    int cz = Mathf.FloorToInt(pt.z);
                    int bestCluster = -1;
                    float bestSq = mergeRadiusSq;

                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!cellBuckets.TryGetValue((cx + dx, cz + dz, layer), out List<int> list))
                            {
                                continue;
                            }
                            for (int k = 0; k < list.Count; k++)
                            {
                                int cand = list[k];
                                Vector3 cPos = clusterPos[cand];
                                float dSq = (new Vector2(cPos.x, cPos.z) - p2).sqrMagnitude;
                                if (dSq <= bestSq)
                                {
                                    bestSq = dSq;
                                    bestCluster = cand;
                                }
                            }
                        }
                    }

                    if (bestCluster < 0)
                    {
                        bestCluster = clusterPos.Count;
                        clusterPos.Add(pt);
                        clusterLayer.Add(layer);
                        clusterOccurrences.Add(new List<(int, int)>(4));
                        var key = (cx, cz, layer);
                        if (!cellBuckets.TryGetValue(key, out List<int> bucket))
                        {
                            bucket = new List<int>(4);
                            cellBuckets[key] = bucket;
                        }
                        bucket.Add(bestCluster);
                    }

                    clusterOccurrences[bestCluster].Add((r, i));
                }
            }

            // 2. For every cluster with >= 3 distinct outgoing road arms, emit curved junction aprons & record exclusion zone
            var armScratch = new List<JunctionArmInfo>(8);
            var mergedArms = new List<JunctionArmInfo>(8);

            for (int c = 0; c < clusterPos.Count; c++)
            {
                List<(int roadIdx, int ptIdx)> occ = clusterOccurrences[c];
                if (occ.Count < 2) continue;

                Vector3 center3 = clusterPos[c];
                Vector2 center2 = new Vector2(center3.x, center3.z);
                int layer = clusterLayer[c];
                armScratch.Clear();

                for (int o = 0; o < occ.Count; o++)
                {
                    int rIdx = occ[o].roadIdx;
                    int pIdx = occ[o].ptIdx;
                    RoadFeatureData road = roads[rIdx];
                    Vector3[] pts = road.Points;
                    float halfW = road.WidthMeters * 0.5f;
                    bool hasAsphalt = road.SurfaceKind == RoadSurfaceKind.Asphalt;

                    if (pIdx < pts.Length - 1 && TryExtractArmDirection(pts, pIdx, +1, center2, out Vector2 dirFwd, out float reachFwd))
                    {
                        armScratch.Add(new JunctionArmInfo
                        {
                            Dir = dirFwd,
                            Angle = Mathf.Atan2(dirFwd.y, dirFwd.x),
                            HalfW = halfW,
                            MaxReach = reachFwd,
                            HasAsphalt = hasAsphalt,
                            Hierarchy = road.Hierarchy
                        });
                    }

                    if (pIdx > 0 && TryExtractArmDirection(pts, pIdx, -1, center2, out Vector2 dirBack, out float reachBack))
                    {
                        armScratch.Add(new JunctionArmInfo
                        {
                            Dir = dirBack,
                            Angle = Mathf.Atan2(dirBack.y, dirBack.x),
                            HalfW = halfW,
                            MaxReach = reachBack,
                            HasAsphalt = hasAsphalt,
                            Hierarchy = road.Hierarchy
                        });
                    }
                }

                if (armScratch.Count < 3) continue;

                armScratch.Sort((a, b) => a.Angle.CompareTo(b.Angle));
                mergedArms.Clear();
                for (int i = 0; i < armScratch.Count; i++)
                {
                    JunctionArmInfo cand = armScratch[i];
                    if (mergedArms.Count > 0 && Mathf.Abs(Mathf.DeltaAngle(mergedArms[mergedArms.Count - 1].Angle * Mathf.Rad2Deg, cand.Angle * Mathf.Rad2Deg)) < 14f)
                    {
                        JunctionArmInfo prev = mergedArms[mergedArms.Count - 1];
                        prev.HalfW = Mathf.Max(prev.HalfW, cand.HalfW);
                        prev.MaxReach = Mathf.Max(prev.MaxReach, cand.MaxReach);
                        prev.HasAsphalt |= cand.HasAsphalt;
                        if (cand.Hierarchy < prev.Hierarchy) prev.Hierarchy = cand.Hierarchy;
                        mergedArms[mergedArms.Count - 1] = prev;
                    }
                    else
                    {
                        mergedArms.Add(cand);
                    }
                }

                if (mergedArms.Count >= 2 &&
                    Mathf.Abs(Mathf.DeltaAngle(mergedArms[0].Angle * Mathf.Rad2Deg, mergedArms[mergedArms.Count - 1].Angle * Mathf.Rad2Deg)) < 14f)
                {
                    JunctionArmInfo first = mergedArms[0];
                    JunctionArmInfo last = mergedArms[mergedArms.Count - 1];
                    first.HalfW = Mathf.Max(first.HalfW, last.HalfW);
                    first.MaxReach = Mathf.Max(first.MaxReach, last.MaxReach);
                    first.HasAsphalt |= last.HasAsphalt;
                    mergedArms[0] = first;
                    mergedArms.RemoveAt(mergedArms.Count - 1);
                }

                if (mergedArms.Count < 3) continue;

                float maxHalfW = 0f;
                bool anyAsphalt = false;
                for (int i = 0; i < mergedArms.Count; i++)
                {
                    if (mergedArms[i].HalfW > maxHalfW) maxHalfW = mergedArms[i].HalfW;
                    anyAsphalt |= mergedArms[i].HasAsphalt;
                }

                float padRadius = Mathf.Clamp(maxHalfW + 4.8f, 6.5f, 14.5f);
                zones.Add(new JunctionPadZone(center3, padRadius, layer));

                // Skip raised viaduct junction aprons (structures handle decks cleanly above ground)
                if (layer != 0 && enableGradeSeparatedStructures) continue;

                BuildSingleJunctionApronMeshes(
                    center3, mergedArms, baseGroundSkirtDrop, sampleDrapedEdgeWorldY,
                    out Mesh visualMesh, out Mesh colliderMesh);

                if (visualMesh != null && visualMesh.vertexCount > 0)
                {
                    ChunkAccumulator targetAcc = anyAsphalt ? apronAsphaltAcc : apronGroundAcc;
                    targetAcc.SegmentCount++;
                    targetAcc.LanesSum += 2;
                    Material mat = anyAsphalt ? mats.Asphalt : mats.Ground;
                    string prefix = anyAsphalt ? "RoadMesh_JunctionAprons_Asphalt" : "RoadMesh_JunctionAprons_Ground";
                    AddMeshWithChunkFlush(
                        targetAcc, visualMesh, apronRoot, prefix, mat,
                        withCollider: true, attachSurfaceTag: true, ref meshChunkCount,
                        colliderPieceMesh: colliderMesh);
                }
                else if (colliderMesh != null)
                {
                    UnityEngine.Object.DestroyImmediate(colliderMesh);
                }
            }

            return zones;
        }

        private static bool TryExtractArmDirection(
            Vector3[] pts,
            int startIdx,
            int stepSign,
            Vector2 centerXZ,
            out Vector2 dirXZ,
            out float maxReach)
        {
            int idx = startIdx;
            float accumLen = 0f;
            Vector2 prev = centerXZ;
            Vector2 targetDirPos = centerXZ;
            bool capturedDir = false;

            while ((stepSign > 0 && idx + 1 < pts.Length) || (stepSign < 0 && idx - 1 >= 0))
            {
                idx += stepSign;
                Vector2 cur = new Vector2(pts[idx].x, pts[idx].z);
                float seg = Vector2.Distance(prev, cur);
                accumLen += seg;
                prev = cur;

                if (!capturedDir && (cur - centerXZ).sqrMagnitude >= 4.0f)
                {
                    targetDirPos = cur;
                    capturedDir = true;
                }

                if (accumLen >= 20f && capturedDir) break;
            }

            if (!capturedDir)
            {
                int fallbackIdx = stepSign > 0 ? Mathf.Min(pts.Length - 1, startIdx + 1) : Mathf.Max(0, startIdx - 1);
                targetDirPos = new Vector2(pts[fallbackIdx].x, pts[fallbackIdx].z);
            }

            Vector2 delta = targetDirPos - centerXZ;
            if (delta.sqrMagnitude < 0.16f)
            {
                dirXZ = Vector2.right;
                maxReach = 0f;
                return false;
            }

            dirXZ = delta.normalized;
            maxReach = Mathf.Max(0f, accumLen);
            return true;
        }

        private static void BuildSingleJunctionApronMeshes(
            Vector3 center3,
            List<JunctionArmInfo> arms,
            float baseGroundSkirtDrop,
            Func<float, float, float> sampleDrapedEdgeWorldY,
            out Mesh visualMesh,
            out Mesh colliderMesh)
        {
            visualMesh = null;
            colliderMesh = null;

            Vector2 c2 = new Vector2(center3.x, center3.z);
            int armCount = arms.Count;

            // Compute curved corner arc for each CCW pair (arms[m], arms[(m+1) % armCount])
            var cornerArcs = new List<Vector2>[armCount];
            var cornerStartReachOnA = new float[armCount];
            var cornerEndReachOnB = new float[armCount];

            for (int m = 0; m < armCount; m++)
            {
                JunctionArmInfo armA = arms[m];
                JunctionArmInfo armB = arms[(m + 1) % armCount];

                Vector2 leftA = new Vector2(-armA.Dir.y, armA.Dir.x);
                Vector2 rightB = new Vector2(armB.Dir.y, -armB.Dir.x);
                float deltaRad = armB.Angle - armA.Angle;
                if (deltaRad <= 0f) deltaRad += Mathf.PI * 2f;
                float deltaDeg = deltaRad * Mathf.Rad2Deg;

                var arcList = new List<Vector2>(8);
                if (deltaDeg >= 18f && deltaDeg <= 160f)
                {
                    Vector2 p0 = c2 + leftA * armA.HalfW;
                    Vector2 q0 = c2 + rightB * armB.HalfW;
                    float denom = armA.Dir.x * armB.Dir.y - armA.Dir.y * armB.Dir.x;

                    if (denom > 0.25f)
                    {
                        Vector2 qp = q0 - p0;
                        float sCorner = (qp.x * armB.Dir.y - qp.y * armB.Dir.x) / denom;
                        float tCorner = (qp.x * armA.Dir.y - qp.y * armA.Dir.x) / denom;

                        float desiredRadius = Mathf.Clamp(0.45f * Mathf.Max(armA.HalfW, armB.HalfW) + 1.5f, 3.5f, 5.0f);
                        float tanHalf = Mathf.Max(0.15f, Mathf.Tan(0.5f * deltaRad));
                        float sTangent = sCorner + desiredRadius / tanHalf;
                        float tTangent = tCorner + desiredRadius / tanHalf;

                        float maxAllowed = Mathf.Clamp(Mathf.Min(armA.MaxReach * 0.55f, armB.MaxReach * 0.55f), 2.5f, 16.0f);
                        float rEff = desiredRadius;
                        if (sTangent > maxAllowed || tTangent > maxAllowed)
                        {
                            float maxCorner = Mathf.Max(sCorner, tCorner);
                            rEff = Mathf.Clamp((maxAllowed - maxCorner) * tanHalf, 1.5f, desiredRadius);
                            sTangent = sCorner + rEff / tanHalf;
                            tTangent = tCorner + rEff / tanHalf;
                        }

                        if (sTangent >= 0.25f && tTangent >= 0.25f && rEff >= 1.5f)
                        {
                            Vector2 tangentA = p0 + armA.Dir * sTangent;
                            Vector2 tangentB = q0 + armB.Dir * tTangent;
                            Vector2 circleCenter = tangentA + leftA * rEff;

                            float angA = Mathf.Atan2(tangentA.y - circleCenter.y, tangentA.x - circleCenter.x);
                            float angB = Mathf.Atan2(tangentB.y - circleCenter.y, tangentB.x - circleCenter.x);
                            float sweep = angB - angA;
                            while (sweep > 0f) sweep -= Mathf.PI * 2f;
                            while (sweep < -Mathf.PI * 2f) sweep += Mathf.PI * 2f;

                            if (sweep <= -0.05f && sweep >= -Mathf.PI * 1.05f)
                            {
                                const int arcSubdivs = 6;
                                for (int step = 0; step <= arcSubdivs; step++)
                                {
                                    float ang = angA + sweep * (step / (float)arcSubdivs);
                                    arcList.Add(new Vector2(
                                        circleCenter.x + Mathf.Cos(ang) * rEff,
                                        circleCenter.y + Mathf.Sin(ang) * rEff));
                                }
                                cornerStartReachOnA[m] = sTangent;
                                cornerEndReachOnB[m] = tTangent;
                            }
                        }
                    }
                }

                if (arcList.Count == 0)
                {
                    float fallbackA = Mathf.Clamp(armA.MaxReach * 0.35f, 0.8f, 2.2f);
                    float fallbackB = Mathf.Clamp(armB.MaxReach * 0.35f, 0.8f, 2.2f);
                    arcList.Add(c2 + armA.Dir * fallbackA + leftA * armA.HalfW);
                    arcList.Add(c2 + armB.Dir * fallbackB + rightB * armB.HalfW);
                    cornerStartReachOnA[m] = fallbackA;
                    cornerEndReachOnB[m] = fallbackB;
                }

                cornerArcs[m] = arcList;
            }

            // Assemble ordered CCW perimeter loop around c2: (Arm m mouth -> Corner m arc -> Arm m+1 mouth ...)
            var perimeter = new List<(Vector2 xz, bool isOuterArcEdge)>(64);
            for (int m = 0; m < armCount; m++)
            {
                int prevCorner = (m - 1 + armCount) % armCount;
                float mouthReach = Mathf.Clamp(
                    0.5f * (cornerEndReachOnB[prevCorner] + cornerStartReachOnA[m]),
                    0.5f, 14f);
                Vector2 mouthPt = c2 + arms[m].Dir * mouthReach;
                perimeter.Add((mouthPt, false));

                List<Vector2> arc = cornerArcs[m];
                for (int k = 0; k < arc.Count; k++)
                {
                    bool isCurvedFilletSegment = arc.Count > 2 && k < arc.Count - 1;
                    perimeter.Add((arc[k], isCurvedFilletSegment));
                }
            }

            if (perimeter.Count < 6) return;

            float SampleY(float wx, float wz) =>
                sampleDrapedEdgeWorldY != null ? sampleDrapedEdgeWorldY(wx, wz) : center3.y;

            Mesh BuildFanApron(float visualOffset, float skirtDrop)
            {
                int pCount = perimeter.Count;
                var verts = new List<Vector3>(pCount * 3);
                var normals = new List<Vector3>(pCount * 3);
                var uvs = new List<Vector2>(pCount * 3);
                var tris = new List<int>(pCount * 9);

                float cy = SampleY(center3.x, center3.z) + visualOffset;
                verts.Add(new Vector3(center3.x, cy, center3.z));
                normals.Add(Vector3.up);
                uvs.Add(new Vector2(center3.x * 0.25f, center3.z * 0.1667f));

                for (int k = 0; k < pCount; k++)
                {
                    Vector2 p = perimeter[k].xz;
                    float py = SampleY(p.x, p.y) + visualOffset;
                    verts.Add(new Vector3(p.x, py, p.y));
                    normals.Add(Vector3.up);
                    uvs.Add(new Vector2(p.x * 0.25f, p.y * 0.1667f));
                }

                for (int k = 0; k < pCount; k++)
                {
                    int next = (k + 1) % pCount;
                    Vector2 dCur = perimeter[k].xz - c2;
                    Vector2 dNext = perimeter[next].xz - c2;
                    float ccwArea = dCur.x * dNext.y - dCur.y * dNext.x;
                    if (ccwArea > 0.005f)
                    {
                        // Unity left-handed (+Y up): (center, pNext, pCur) for CCW perimeter!
                        tris.Add(0);
                        tris.Add(1 + next);
                        tris.Add(1 + k);
                    }
                }

                if (tris.Count == 0) return null;

                if (skirtDrop > 0.01f)
                {
                    for (int k = 0; k < pCount; k++)
                    {
                        if (!perimeter[k].isOuterArcEdge) continue;
                        int next = (k + 1) % pCount;
                        Vector2 p0 = perimeter[k].xz;
                        Vector2 p1 = perimeter[next].xz;
                        float y0 = verts[1 + k].y;
                        float y1 = verts[1 + next].y;
                        Vector2 radial = ((p0 + p1) * 0.5f - c2).normalized;
                        Vector3 outNorm = radial.sqrMagnitude > 0.0001f ? new Vector3(radial.x, 0f, radial.y) : Vector3.forward;

                        int sIdx = verts.Count;
                        verts.Add(new Vector3(p0.x, y0, p0.y));
                        verts.Add(new Vector3(p1.x, y1, p1.y));
                        verts.Add(new Vector3(p0.x, y0 - skirtDrop, p0.y));
                        verts.Add(new Vector3(p1.x, y1 - skirtDrop, p1.y));

                        normals.Add(outNorm); normals.Add(outNorm); normals.Add(outNorm); normals.Add(outNorm);
                        uvs.Add(new Vector2(0f, 0.1f)); uvs.Add(new Vector2(0.1f, 0.1f));
                        uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0.1f, 0f));

                        tris.Add(sIdx);     tris.Add(sIdx + 1); tris.Add(sIdx + 2);
                        tris.Add(sIdx + 1); tris.Add(sIdx + 3); tris.Add(sIdx + 2);
                    }
                }

                var mesh = new Mesh();
                mesh.SetVertices(verts);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(tris, 0);
                return mesh;
            }

            // Render -5mm under road surfaces to eliminate Z-fighting while matching exact physical height on collider
            visualMesh = BuildFanApron(visualOffset: -0.005f, skirtDrop: baseGroundSkirtDrop);
            colliderMesh = BuildFanApron(visualOffset: 0f, skirtDrop: 0f);
        }

        private static Dictionary<(int bx, int bz), List<JunctionPadZone>> BuildJunctionZoneBuckets(
            List<JunctionPadZone> zones)
        {
            const float cellSize = 20f;
            var buckets = new Dictionary<(int bx, int bz), List<JunctionPadZone>>(zones != null ? zones.Count : 0);
            if (zones == null) return buckets;

            for (int i = 0; i < zones.Count; i++)
            {
                JunctionPadZone z = zones[i];
                int minX = Mathf.FloorToInt((z.Center.x - z.Radius) / cellSize);
                int maxX = Mathf.FloorToInt((z.Center.x + z.Radius) / cellSize);
                int minZ = Mathf.FloorToInt((z.Center.z - z.Radius) / cellSize);
                int maxZ = Mathf.FloorToInt((z.Center.z + z.Radius) / cellSize);

                for (int bz = minZ; bz <= maxZ; bz++)
                {
                    for (int bx = minX; bx <= maxX; bx++)
                    {
                        var key = (bx, bz);
                        if (!buckets.TryGetValue(key, out List<JunctionPadZone> list))
                        {
                            list = new List<JunctionPadZone>(4);
                            buckets[key] = list;
                        }
                        list.Add(z);
                    }
                }
            }
            return buckets;
        }

        private static bool IsInsideJunctionPad(
            Vector3 probe,
            int roadLayer,
            Dictionary<(int bx, int bz), List<JunctionPadZone>> junctionBuckets)
        {
            if (junctionBuckets == null || junctionBuckets.Count == 0) return false;
            const float cellSize = 20f;
            int bx = Mathf.FloorToInt(probe.x / cellSize);
            int bz = Mathf.FloorToInt(probe.z / cellSize);
            if (!junctionBuckets.TryGetValue((bx, bz), out List<JunctionPadZone> list)) return false;

            for (int i = 0; i < list.Count; i++)
            {
                JunctionPadZone zone = list[i];
                if (zone.Layer != roadLayer) continue;
                float dx = probe.x - zone.Center.x;
                float dz = probe.z - zone.Center.z;
                if (dx * dx + dz * dz <= zone.Radius * zone.Radius)
                {
                    return true;
                }
            }
            return false;
        }

        private static Mesh CreateRotatedRoadPropBox(Vector3 center, Quaternion rotation, Vector3 size)
        {
            Mesh mesh = CreateTranslatedBoxMesh(Vector3.zero, size);
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = center + rotation * verts[i];
                norms[i] = rotation * norms[i];
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool IsUrpHighGpuOcclusionDisabled()
        {
            var urpHigh = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(
                "Assets/_Project/Settings/URP_High.asset");
            if (urpHigh == null) return false;
            var so = new SerializedObject(urpHigh);
            SerializedProperty prop = so.FindProperty("m_GPUResidentDrawerEnableOcclusionCullingInCameras");
            return prop != null && prop.intValue == 0;
        }

        private static Mesh BuildZebraCrossingsMesh(
            Vector3[] points,
            float roadWidth,
            float verticalOffset,
            List<JunctionPadZone> junctionZones,
            Dictionary<(int bx, int bz), List<JunctionPadZone>> junctionBuckets,
            List<Vector2> placedZebraCenters)
        {
            if (points == null || points.Length < 2 || junctionZones == null || junctionZones.Count == 0) return null;

            float totalLen = 0f;
            for (int i = 1; i < points.Length; i++) totalLen += Vector3.Distance(points[i - 1], points[i]);
            if (totalLen < 16f) return null;

            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            float usableHalfW = Mathf.Max(1.6f, roadWidth * 0.5f - 0.8f);
            const float stripeWidth = 0.45f;
            const float stripeLength = 2.3f;
            const float stripePitch = 0.95f;

            // Sample every 4m along road to detect transition just outside junction pad (+1.8m .. +4.8m)
            for (int i = 0; i < points.Length - 1; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[i + 1];
                Vector3 flatDir = FlattenDir(b - a);
                if (flatDir.sqrMagnitude < 0.0001f) continue;

                float segLen = Vector3.Distance(a, b);
                int steps = Mathf.Max(1, Mathf.CeilToInt(segLen / 4.0f));
                for (int s = 0; s < steps; s++)
                {
                    float t = (s + 0.5f) / steps;
                    Vector3 cand = Vector3.Lerp(a, b, t);
                    if (IsInsideJunctionPad(cand, 0, junctionBuckets)) continue;

                    // Must be near a junction perimeter (within PadRadius + 1.5m .. PadRadius + 4.8m)
                    bool nearPerimeter = false;
                    const float cellSize = 20f;
                    int bx = Mathf.FloorToInt(cand.x / cellSize);
                    int bz = Mathf.FloorToInt(cand.z / cellSize);
                    for (int dz = -1; dz <= 1 && !nearPerimeter; dz++)
                    {
                        for (int dx = -1; dx <= 1 && !nearPerimeter; dx++)
                        {
                            if (!junctionBuckets.TryGetValue((bx + dx, bz + dz), out List<JunctionPadZone> list)) continue;
                            for (int k = 0; k < list.Count; k++)
                            {
                                JunctionPadZone jz = list[k];
                                float d = Vector2.Distance(new Vector2(cand.x, cand.z), new Vector2(jz.Center.x, jz.Center.z));
                                if (d >= jz.Radius + 1.5f && d <= jz.Radius + 5.0f)
                                {
                                    nearPerimeter = true;
                                    break;
                                }
                            }
                        }
                    }

                    if (!nearPerimeter) continue;

                    Vector2 cand2 = new Vector2(cand.x, cand.z);
                    bool tooClose = false;
                    for (int p = 0; p < placedZebraCenters.Count; p++)
                    {
                        if ((placedZebraCenters[p] - cand2).sqrMagnitude < 12f * 12f)
                        {
                            tooClose = true;
                            break;
                        }
                    }
                    if (tooClose) continue;

                    placedZebraCenters.Add(cand2);
                    Vector3 right = new Vector3(flatDir.z, 0f, -flatDir.x);
                    Vector3 basePt = cand + new Vector3(0f, verticalOffset, 0f);
                    Vector3 halfL = flatDir * (stripeLength * 0.5f);
                    Vector3 halfWVec = right * (stripeWidth * 0.5f);

                    for (float lat = -usableHalfW + stripeWidth * 0.5f; lat <= usableHalfW - stripeWidth * 0.5f; lat += stripePitch)
                    {
                        Vector3 sc = basePt + right * lat;
                        int idx = verts.Count;
                        verts.Add(sc - halfL - halfWVec);
                        verts.Add(sc + halfL - halfWVec);
                        verts.Add(sc + halfL + halfWVec);
                        verts.Add(sc - halfL + halfWVec);
                        normals.Add(Vector3.up); normals.Add(Vector3.up); normals.Add(Vector3.up); normals.Add(Vector3.up);
                        uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0f, 1f));
                        uvs.Add(new Vector2(1f, 1f)); uvs.Add(new Vector2(1f, 0f));
                        tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
                        tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
                    }
                }
            }

            if (verts.Count == 0) return null;
            var mesh = new Mesh { name = "ZebraCrossings" };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            return mesh;
        }

        private static int BuildRoadSignageGantries(
            List<RoadFeatureData> roads,
            Bounds mapBounds,
            Transform roadRoot,
            MaterialsBundle mats,
            Func<float, float, float> sampleTerrainWorldY,
            ref int meshChunkCount)
        {
            // 4 strategic gantry axes: Porto/Bungo, Cidade Alta, Largo 1.º de Maio / Aeroporto, Cidadela / Congolenses
            (string name, double lat, double lon)[] targets =
            {
                ("Gantry_Marginal_PortoBungo", -8.8068, 13.2412),
                ("Gantry_CidadeAlta", -8.8195, 13.2275),
                ("Gantry_1Maio_Aeroporto", -8.8310, 13.2410),
                ("Gantry_Cidadela_Congolenses", -8.8268, 13.2515)
            };

            var spatialIndex = new LuandaUrbanSceneryKitBuilder.RoadSpatialIndex(roads);
            var coast = BuildCoastalEnvelope(roads, mapBounds);

            Transform gantryParent = CreateChild(roadRoot, "Road_Signage_Gantries", isStatic: true).transform;
            var metalAcc = new ChunkAccumulator();
            var blueAcc = new ChunkAccumulator();
            var whiteAcc = new ChunkAccumulator();
            int placedCount = 0;
            float[] alongOffsets = { 0f, 14f, -14f, 28f, -28f };

            for (int i = 0; i < targets.Length; i++)
            {
                Vector3 baseProjected = ProjectLonLat(targets[i].lon, targets[i].lat, DefaultOriginLon, DefaultOriginLat, 0.40f);
                SnapResult baseSnap = SnapToNearestRoad(baseProjected, roads, preferPrimaryOrSecondary: true, excludeBridgesAndTunnels: true);
                if (!baseSnap.Found) continue;

                Vector3 baseFwd = FlattenDir(baseSnap.TangentForward);
                if (baseFwd.sqrMagnitude < 0.001f) baseFwd = Vector3.forward;

                SnapResult chosenSnap = default;
                Vector3 chosenFwd = Vector3.forward;
                Vector3 chosenRight = Vector3.right;
                Vector3 chosenLeftPost = Vector3.zero;
                Vector3 chosenRightPost = Vector3.zero;
                float chosenLeftTerrainY = 0f;
                float chosenRightTerrainY = 0f;
                float chosenSpanHalf = 0f;
                bool foundClearSection = false;

                for (int o = 0; o < alongOffsets.Length; o++)
                {
                    Vector3 probePt = baseSnap.Point + baseFwd * alongOffsets[o];
                    SnapResult snap = SnapToNearestRoad(probePt, roads, preferPrimaryOrSecondary: true, excludeBridgesAndTunnels: true);
                    if (!snap.Found) continue;

                    Vector3 fwd = FlattenDir(snap.TangentForward);
                    if (fwd.sqrMagnitude < 0.001f) fwd = baseFwd;
                    Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                    float spanHalf = snap.RoadHalfWidth + 1.8f;

                    Vector3 center = new Vector3(snap.Point.x, snap.SurfaceY, snap.Point.z);
                    Vector3 leftPostXZ = center - right * spanHalf;
                    Vector3 rightPostXZ = center + right * spanHalf;

                    // Strictly require both gantry legs to have >= 1.25m edge clearance from ALL asphalt surfaces & sit on dry land
                    float leftClear = spatialIndex.ComputeNearestEdgeClearance(leftPostXZ.x, leftPostXZ.z);
                    float rightClear = spatialIndex.ComputeNearestEdgeClearance(rightPostXZ.x, rightPostXZ.z);
                    if (leftClear < 1.25f || rightClear < 1.25f) continue;
                    if (!coast.IsFootprintOnDryGround(leftPostXZ.x, leftPostXZ.z, 0.8f) ||
                        !coast.IsFootprintOnDryGround(rightPostXZ.x, rightPostXZ.z, 0.8f))
                    {
                        continue;
                    }

                    chosenSnap = snap;
                    chosenFwd = fwd;
                    chosenRight = right;
                    chosenSpanHalf = spanHalf;
                    chosenLeftPost = leftPostXZ;
                    chosenRightPost = rightPostXZ;
                    chosenLeftTerrainY = sampleTerrainWorldY != null ? sampleTerrainWorldY(leftPostXZ.x, leftPostXZ.z) : snap.SurfaceY;
                    chosenRightTerrainY = sampleTerrainWorldY != null ? sampleTerrainWorldY(rightPostXZ.x, rightPostXZ.z) : snap.SurfaceY;
                    foundClearSection = true;
                    break;
                }

                if (!foundClearSection)
                {
                    Debug.Log($"[Quadradinho] Pórtico '{targets[i].name}' omitido por falta de folga lateral limpa em ambos os lados.");
                    continue;
                }

                Quaternion rot = Quaternion.LookRotation(chosenFwd, Vector3.up);
                const float clearHeight = 5.85f; // strictly >= 5.5m free clearance above road deck
                float beamCenterY = chosenSnap.SurfaceY + clearHeight + 0.45f;
                float postTopY = beamCenterY + 0.25f;

                float leftBotY = chosenLeftTerrainY - 2.0f;
                float leftPostH = Mathf.Max(1.0f, postTopY - leftBotY);
                float rightBotY = chosenRightTerrainY - 2.0f;
                float rightPostH = Mathf.Max(1.0f, postTopY - rightBotY);

                // Side steel posts placed strictly at halfWidth + 1.8m with terrainY - 2.0m foundations
                AddMeshWithChunkFlush(metalAcc, CreateRotatedRoadPropBox(new Vector3(chosenLeftPost.x, (leftBotY + postTopY) * 0.5f, chosenLeftPost.z), rot, new Vector3(0.38f, leftPostH, 0.38f)), gantryParent, "GantryMetal", mats.PoleMetal, false, false, ref meshChunkCount);
                AddMeshWithChunkFlush(metalAcc, CreateRotatedRoadPropBox(new Vector3(chosenRightPost.x, (rightBotY + postTopY) * 0.5f, chosenRightPost.z), rot, new Vector3(0.38f, rightPostH, 0.38f)), gantryParent, "GantryMetal", mats.PoleMetal, false, false, ref meshChunkCount);

                // Overhead steel truss beam
                Vector3 beamPos = new Vector3(chosenSnap.Point.x, beamCenterY, chosenSnap.Point.z);
                AddMeshWithChunkFlush(metalAcc, CreateRotatedRoadPropBox(beamPos, rot, new Vector3(chosenSpanHalf * 2f + 0.6f, 0.45f, 0.42f)), gantryParent, "GantryMetal", mats.PoleMetal, false, false, ref meshChunkCount);

                // Blue/white directional overhead signboards
                for (int s = -1; s <= 1; s += 2)
                {
                    Vector3 boardPos = beamPos + chosenRight * (s * (chosenSpanHalf * 0.36f)) + Vector3.up * 0.27f;
                    AddMeshWithChunkFlush(blueAcc, CreateRotatedRoadPropBox(boardPos, rot, new Vector3(3.6f, 1.35f, 0.16f)), gantryParent, "GantrySignBlue", mats.CandongueiroBlue, false, false, ref meshChunkCount);
                    AddMeshWithChunkFlush(whiteAcc, CreateRotatedRoadPropBox(boardPos + Vector3.up * 0.46f, rot, new Vector3(3.3f, 0.22f, 0.20f)), gantryParent, "GantrySignWhite", mats.BodyWhite, false, false, ref meshChunkCount);
                    AddMeshWithChunkFlush(whiteAcc, CreateRotatedRoadPropBox(boardPos - Vector3.up * 0.22f, rot, new Vector3(2.6f, 0.18f, 0.20f)), gantryParent, "GantrySignWhite", mats.BodyWhite, false, false, ref meshChunkCount);
                }
                placedCount++;
            }

            FlushChunkAccumulator(metalAcc, gantryParent, "RoadGantries_Metal", mats.PoleMetal, false, false, ref meshChunkCount);
            FlushChunkAccumulator(blueAcc, gantryParent, "RoadGantries_Blue", mats.CandongueiroBlue, false, false, ref meshChunkCount);
            FlushChunkAccumulator(whiteAcc, gantryParent, "RoadGantries_White", mats.BodyWhite, false, false, ref meshChunkCount);
            return placedCount;
        }

        internal static Mesh BuildCenterDashLinesMesh(
            Vector3[] points,
            float dashWidth,
            float dashLength,
            float gapLength,
            float verticalOffset,
            Dictionary<(int bx, int bz), List<JunctionPadZone>> junctionBuckets = null,
            int roadLayer = 0)
        {
            if (points == null || points.Length < 2) return null;

            int count = points.Length;
            var cumArc = new float[count];
            for (int i = 1; i < count; i++)
            {
                cumArc[i] = cumArc[i - 1] + Vector3.Distance(points[i - 1], points[i]);
            }

            float totalLen = cumArc[count - 1];
            if (totalLen < dashLength * 0.6f) return null;

            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            float halfW = dashWidth * 0.5f;
            float cycle = dashLength + gapLength;

            float d = 0.5f;
            int startSeg = 0;
            while (d + dashLength <= totalLen)
            {
                float d0 = d;
                float d1 = d + dashLength;
                Vector3 pStart = SamplePointAtArcDistance(points, cumArc, d0, ref startSeg);
                int tempSeg = startSeg;
                Vector3 pMid = SamplePointAtArcDistance(points, cumArc, (d0 + d1) * 0.5f, ref tempSeg);
                Vector3 pEnd = SamplePointAtArcDistance(points, cumArc, d1, ref tempSeg);

                if (!IsInsideJunctionPad(pStart, roadLayer, junctionBuckets) &&
                    !IsInsideJunctionPad(pMid, roadLayer, junctionBuckets) &&
                    !IsInsideJunctionPad(pEnd, roadLayer, junctionBuckets))
                {
                    int segIdx = startSeg;
                    while (segIdx < count - 1 && cumArc[segIdx] < d1 - 0.001f)
                    {
                        float sA = cumArc[segIdx];
                        float sB = cumArc[segIdx + 1];
                        float segLen = sB - sA;
                        if (segLen > 0.01f && sB > d0 + 0.001f)
                        {
                            float sub0 = Mathf.Max(sA, d0);
                            float sub1 = Mathf.Min(sB, d1);
                            if (sub1 - sub0 >= 0.15f)
                            {
                                float t0 = (sub0 - sA) / segLen;
                                float t1 = (sub1 - sA) / segLen;
                                Vector3 q0 = Vector3.Lerp(points[segIdx], points[segIdx + 1], t0) + new Vector3(0f, verticalOffset, 0f);
                                Vector3 q1 = Vector3.Lerp(points[segIdx], points[segIdx + 1], t1) + new Vector3(0f, verticalOffset, 0f);
                                Vector3 flatDir = FlattenDir(points[segIdx + 1] - points[segIdx]);
                                if (flatDir.sqrMagnitude > 0.0001f)
                                {
                                    Vector3 right = new Vector3(flatDir.z, 0f, -flatDir.x) * halfW;
                                    int idx = verts.Count;
                                    verts.Add(q0 - right);
                                    verts.Add(q0 + right);
                                    verts.Add(q1 - right);
                                    verts.Add(q1 + right);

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
                                }
                            }
                        }
                        if (cumArc[segIdx + 1] >= d1 - 0.001f) break;
                        segIdx++;
                    }
                }

                d += cycle;
            }

            if (verts.Count == 0) return null;

            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            return mesh;
        }

        private static Vector3 SamplePointAtArcDistance(
            Vector3[] points,
            float[] cumArc,
            float targetArc,
            ref int segHint)
        {
            int count = points.Length;
            while (segHint < count - 2 && cumArc[segHint + 1] < targetArc)
            {
                segHint++;
            }
            float s0 = cumArc[segHint];
            float s1 = cumArc[segHint + 1];
            float segLen = s1 - s0;
            float t = segLen > 0.0001f ? Mathf.Clamp01((targetArc - s0) / segLen) : 0f;
            return Vector3.Lerp(points[segHint], points[segHint + 1], t);
        }

        internal static Vector3 ComputeMiterRight(Vector3[] points, int index, float halfWidth)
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
                float scale = Mathf.Min(1.25f, 1f / dot);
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

        internal readonly struct CoastalEnvelope
        {
            public readonly float MinX;
            public readonly float MaxX;
            public readonly float MinZ;
            public readonly float MaxZ;

            public CoastalEnvelope(float minX, float maxX, float minZ, float maxZ)
            {
                MinX = minX;
                MaxX = maxX;
                MinZ = minZ;
                MaxZ = maxZ;
            }

            public bool IsPointInBayWater(float x, float z, float inwardLandMarginMeters = 0f)
            {
                return LuandaCoastlineAndHorizonBuilder.SignedLandDistance(x, z) < inwardLandMarginMeters;
            }

            public bool IsFootprintOnDryGround(float cx, float cz, float halfExtent)
            {
                if (cx - halfExtent < MinX || cx + halfExtent > MaxX ||
                    cz - halfExtent < MinZ || cz + halfExtent > MaxZ)
                {
                    return false;
                }

                return !IsPointInBayWater(cx, cz, 4f + halfExtent)
                    && !IsPointInBayWater(cx - halfExtent, cz - halfExtent, 4f)
                    && !IsPointInBayWater(cx + halfExtent, cz - halfExtent, 4f)
                    && !IsPointInBayWater(cx - halfExtent, cz + halfExtent, 4f)
                    && !IsPointInBayWater(cx + halfExtent, cz + halfExtent, 4f);
            }
        }

        internal static CoastalEnvelope BuildCoastalEnvelope(List<RoadFeatureData> roads, Bounds mapBounds)
        {
            Bounds landBounds = LuandaCoastlineAndHorizonBuilder.ComputePlayableLandBounds(mapBounds);
            return new CoastalEnvelope(
                landBounds.min.x,
                landBounds.max.x,
                landBounds.min.z,
                landBounds.max.z);
        }

        private static SnapResult FindHiaceSpawnNearMutamba(List<RoadFeatureData> roads)
        {
            // Prefer surface Trunk/Primary/Secondary avenues closest to Mutamba origin (0,0,0)
            SnapResult bestMajor = SnapToNearestRoad(Vector3.zero, roads, preferPrimaryOrSecondary: true, excludeBridgesAndTunnels: true);
            if (bestMajor.Found)
            {
                return bestMajor;
            }

            return SnapToNearestRoad(Vector3.zero, roads, preferPrimaryOrSecondary: false, excludeBridgesAndTunnels: true);
        }

        private static SnapResult SnapToNearestRoad(
            Vector3 target,
            List<RoadFeatureData> roads,
            bool preferPrimaryOrSecondary,
            bool excludeBridgesAndTunnels = false)
        {
            var best = new SnapResult { Found = false, DistanceSq = float.MaxValue };

            for (int r = 0; r < roads.Count; r++)
            {
                RoadFeatureData road = roads[r];
                if (preferPrimaryOrSecondary && road.Hierarchy == RoadHierarchyGroup.TertiaryUnclassified)
                {
                    continue;
                }
                if (excludeBridgesAndTunnels && (road.IsBridge || road.IsTunnel || road.Layer != 0))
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
                        Vector3 fwd = seg.sqrMagnitude > 0.0001f ? seg.normalized : Vector3.forward;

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
            ref int meshChunkCount,
            IReadOnlyList<(Vector2 center, float radius)> extraReservedAreas = null,
            IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads = null,
            Func<float, float, float> sampleTerrainWorldY = null,
            double originLat = DefaultOriginLat,
            double originLon = DefaultOriginLon,
            float worldScale = 0.40f)
        {
            return LuandaUrbanSceneryKitBuilder.BuildUrbanSceneryKit(
                roads, mapBounds, hiaceSpawnPoint, stopSnaps, mats, ref meshChunkCount,
                extraReservedAreas, ghostRoads, sampleTerrainWorldY, originLat, originLon, worldScale);
        }

        private static List<(Vector2 center, float radius)> CollectBarrierReservedAreasFromScene()
        {
            var reserved = new List<(Vector2 center, float radius)>();
            GameObject bordersRoot = GameObject.Find("CircuitBorders_Temp");
            if (bordersRoot == null) return reserved;

            foreach (CircuitBoundaryTrigger trig in bordersRoot.GetComponentsInChildren<CircuitBoundaryTrigger>(true))
            {
                Vector3 p = trig.transform.position;
                reserved.Add((new Vector2(p.x, p.z), 18f));
                if (trig.transform.parent != null)
                {
                    Vector3 gp = trig.transform.parent.position;
                    reserved.Add((new Vector2(gp.x, gp.z), 20f));
                }
            }
            return reserved;
        }

        internal static void MarkGridDisc(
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

        internal static Mesh CreateTranslatedBoxMesh(Vector3 center, Vector3 size)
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
            out AIConductorBehavior playerCond,
            out HiaceAudioController audioCtrl)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HiacePrefabPath);
            if (prefab == null)
            {
                throw new FileNotFoundException($"Prefab ToyotaHiaceH200 não encontrado em {HiacePrefabPath}");
            }

            Vector3 forward = spawnSnap.Found && spawnSnap.TangentForward.sqrMagnitude > 0.001f
                ? spawnSnap.TangentForward.normalized
                : Vector3.forward;
            Vector3 flatFwd = new Vector3(forward.x, 0f, forward.z);
            flatFwd = flatFwd.sqrMagnitude > 0.0001f ? flatFwd.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
            Vector3 spawnPos = (spawnSnap.Found ? spawnSnap.Point : Vector3.zero)
                + right * Mathf.Min(2.4f, Mathf.Max(1.2f, spawnSnap.RoadHalfWidth * 0.42f));
            spawnPos.y = (spawnSnap.Found ? spawnSnap.SurfaceY : 0.02f) + 0.50f;
            Quaternion spawnRot = ComputeSlopeAlignedRotation(forward);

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
            audioCtrl = hiace.GetComponent<HiaceAudioController>();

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
            cam.farClipPlane = 2400f;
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
            cmExt.Lens.FarClipPlane = 2400f;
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
            cmCabin.Lens.FarClipPlane = 2400f;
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

        private static StopZoneController[] BuildPlayableStops(
            SnapResult[] stopSnaps,
            LuandaGameClock clock,
            MaterialsBundle mats)
        {
            var worldRoot = new GameObject("Phase2_WorldSystem");
            var zones = new StopZoneController[LuandaCentralStops.Length];

            Mesh beaconMesh = CreateAndSaveStopBeaconMesh();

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
                Vector3 fwd = snap.Found && snap.TangentForward.sqrMagnitude > 0.001f ? snap.TangentForward.normalized : Vector3.forward;
                Vector3 flatFwd = new Vector3(fwd.x, 0f, fwd.z);
                flatFwd = flatFwd.sqrMagnitude > 0.0001f ? flatFwd.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
                float halfW = snap.Found ? snap.RoadHalfWidth : 4.5f;

                var stopGo = new GameObject(def.ObjectName);
                stopGo.transform.SetParent(worldRoot.transform, false);
                stopGo.transform.position = new Vector3(roadPos.x, snap.SurfaceY + 1.2f, roadPos.z);
                stopGo.transform.rotation = ComputeSlopeAlignedRotation(fwd);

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

                // Hovering lightweight beacon signaling waiting queues & active stop state
                var beaconGo = new GameObject("StopBeaconVisual");
                beaconGo.transform.SetParent(stopGo.transform, false);
                beaconGo.transform.localPosition = new Vector3(0f, 4.6f, 0f);
                var beaconMf = beaconGo.AddComponent<MeshFilter>();
                beaconMf.sharedMesh = beaconMesh;
                var beaconMr = beaconGo.AddComponent<MeshRenderer>();
                beaconMr.sharedMaterial = mats.BeaconWaiting;
                beaconMr.shadowCastingMode = ShadowCastingMode.Off;
                beaconMr.receiveShadows = false;
                var beaconMarker = beaconGo.AddComponent<StopZoneBeaconMarker>();
                var bmSo = new SerializedObject(beaconMarker);
                bmSo.FindProperty("stopZone").objectReferenceValue = zone;
                bmSo.FindProperty("diamondRenderer").objectReferenceValue = beaconMr;
                bmSo.FindProperty("waitingMaterial").objectReferenceValue = mats.BeaconWaiting;
                bmSo.FindProperty("activeStopMaterial").objectReferenceValue = mats.BeaconActive;
                bmSo.FindProperty("baseLocalY").floatValue = 4.6f;
                bmSo.ApplyModifiedPropertiesWithoutUndo();

                zones[i] = zone;
            }

            return zones;
        }

        private static Mesh CreateAndSaveStopBeaconMesh()
        {
            const float rx = 0.72f;
            const float ry = 1.25f;
            Vector3 top = new Vector3(0f, ry, 0f);
            Vector3 bottom = new Vector3(0f, -ry, 0f);
            Vector3 p0 = new Vector3(0f, 0f, rx);
            Vector3 p1 = new Vector3(rx, 0f, 0f);
            Vector3 p2 = new Vector3(0f, 0f, -rx);
            Vector3 p3 = new Vector3(-rx, 0f, 0f);

            var verts = new Vector3[]
            {
                top, p0, p1,
                top, p1, p2,
                top, p2, p3,
                top, p3, p0,
                bottom, p1, p0,
                bottom, p2, p1,
                bottom, p3, p2,
                bottom, p0, p3
            };
            var tris = new int[verts.Length];
            for (int i = 0; i < verts.Length; i++) tris[i] = i;

            var mesh = new Mesh { name = "Stop_Beacon_Mesh", vertices = verts, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, $"{GeneratedMeshesFolder}/Stop_Beacon_Mesh.asset");
            return mesh;
        }

        private static LuandaAmbientTrafficSystem SetupAmbientTraffic(
            LuandaGameClock clock,
            GameObject hiaceGo,
            SplineContainer[] trafficSplines,
            MaterialsBundle mats)
        {
            var go = new GameObject("Luanda_AmbientTraffic_System");
            var traffic = go.AddComponent<LuandaAmbientTrafficSystem>();

            var so = new SerializedObject(traffic);
            so.FindProperty("gameClock").objectReferenceValue = clock;
            so.FindProperty("playerVehicle").objectReferenceValue = hiaceGo != null ? hiaceGo.transform : null;

            SerializedProperty spProp = so.FindProperty("splineContainers");
            spProp.arraySize = trafficSplines != null ? trafficSplines.Length : 0;
            if (trafficSplines != null)
            {
                for (int i = 0; i < trafficSplines.Length; i++)
                {
                    spProp.GetArrayElementAtIndex(i).objectReferenceValue = trafficSplines[i];
                }
            }

            so.FindProperty("candongueiroWhiteMaterial").objectReferenceValue = mats.BodyWhite;
            so.FindProperty("candongueiroBlueMaterial").objectReferenceValue = mats.CandongueiroBlue;
            so.FindProperty("rivalSilverMaterial").objectReferenceValue = mats.RivalSilver;
            so.FindProperty("rivalSandMaterial").objectReferenceValue = mats.RivalSand;
            so.FindProperty("sedanTerracottaMaterial").objectReferenceValue = mats.LandmarkTerracotta;
            so.FindProperty("darkTrimMaterial").objectReferenceValue = mats.DarkTrim;
            so.ApplyModifiedPropertiesWithoutUndo();

            return traffic;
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
            VehicleCatalogSO vehicleCatalog = AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(VehicleCatalogPath);

            var resolver = worldRoot.AddComponent<BoardingResolverComponent>();
            var rSo = new SerializedObject(resolver);
            if (corridorCatalog != null) rSo.FindProperty("corridorCatalog").objectReferenceValue = corridorCatalog;
            if (vehicleCatalog != null) rSo.FindProperty("vehicleCatalog").objectReferenceValue = vehicleCatalog;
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
            BoardingResolverComponent resolver,
            LuandaAmbientTrafficSystem trafficSystem,
            HiaceAudioController audioCtrl = null)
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
            hudSo.FindProperty("ambientTraffic").objectReferenceValue = trafficSystem;
            if (audioCtrl != null) hudSo.FindProperty("audioController").objectReferenceValue = audioCtrl;
            hudSo.ApplyModifiedPropertiesWithoutUndo();

            if (UnityEngine.Object.FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>() == null)
            {
                var eventSystemGo = new GameObject("EventSystem");
                eventSystemGo.AddComponent<UnityEngine.EventSystems.EventSystem>();
                var inputModule = eventSystemGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
                inputModule.AssignDefaultActions();
            }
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
            LuandaCoastlineAndHorizonBuilder.ConfigureAtmosphericFogAndSkybox();
            return dirLight;
        }

        private const string FacadeAtlasTexturePath = "Assets/_Project/Data/Maps/Tex_Luanda_FacadeAtlas.png";

        private static MaterialsBundle LoadMaterials()
        {
            Texture2D facadeAtlas = EnsureBuildingFacadeAtlasTexture();
            return new MaterialsBundle
            {
                Asphalt = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_Asphalt.mat"),
                Curb = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Curb.mat", ParseHex("#B8B8B8"), 0f, 0.25f),
                LaneLine = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Luanda_LaneLine.mat"),
                Ground = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Ground.mat", ParseHex("#6E6A63"), 0f, 0.16f),
                BayWater = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BayWater.mat", ParseHex("#0F4C6C"), 0.02f, 0.52f),
                Sidewalk = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Sidewalk.mat", ParseHex("#A9A49A"), 0f, 0.18f),
                PoleMetal = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_PoleMetal.mat", ParseHex("#343A40"), 0.55f, 0.45f),
                LampGlow = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_LampGlow.mat", ParseHex("#FFE2A8"), 0f, 0.65f, emission: new Color(1.15f, 0.96f, 0.68f)),
                TreeTrunk = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_TreeTrunk.mat", ParseHex("#5E4431"), 0f, 0.12f),
                FoliageGreen = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_FoliageGreen.mat", ParseHex("#2F6D3B"), 0f, 0.15f),
                FoliageGold = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_FoliageGold.mat", ParseHex("#C89B2B"), 0f, 0.15f),
                LandmarkTerracotta = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_LandmarkRed.mat", ParseHex("#9E4735"), 0.04f, 0.24f),
                GlassBlue = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_GlassBlue.mat", ParseHex("#2B6A94"), 0.65f, 0.86f),
                GlassTower = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_GlassTower.mat", ParseHex("#1E5B88"), 0.72f, 0.88f),
                CandongueiroBlue = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Hiace_CandongueiroBlue.mat"),
                BodyWhite = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Hiace_BodyWhite.mat"),
                RivalSilver = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Rival_HyundaiSilver.mat"),
                RivalSand = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Rival_UrvanSand.mat"),
                DarkTrim = LoadRequiredMaterial("Assets/_Project/Materials/Mat_Hiace_DarkTrim.mat"),
                BeaconWaiting = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BeaconWaiting.mat", ParseHex("#F59E0B"), 0.1f, 0.7f, emission: new Color(1.4f, 0.9f, 0.12f)),
                BeaconActive = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BeaconActive.mat", ParseHex("#10B981"), 0.1f, 0.7f, emission: new Color(0.15f, 1.45f, 0.85f)),
                BuildingWarm = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BuildingWarm.mat", new Color(0.84f, 0.71f, 0.56f), 0f, 0.22f, baseMap: facadeAtlas),
                BuildingConcrete = EnsureUrpMaterial("Assets/_Project/Materials/Mat_Luanda_BuildingConcrete.mat", new Color(0.68f, 0.71f, 0.75f), 0.04f, 0.30f, baseMap: facadeAtlas)
            };
        }

        private static Texture2D EnsureBuildingFacadeAtlasTexture()
        {
            const int size = 512;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true);
            var pixels = new Color32[size * size];

            Color32 plasterBase = new Color32(236, 233, 228, 255);
            Color32 plasterShadow = new Color32(204, 200, 194, 255);
            Color32 stonePlinth = new Color32(158, 154, 148, 255);
            Color32 glassPane = new Color32(62, 82, 104, 255);
            Color32 glassSky = new Color32(114, 142, 170, 255);
            Color32 shopGlass = new Color32(46, 56, 68, 255);
            Color32 shopWarm = new Color32(182, 152, 118, 255);
            Color32 ledgeLight = new Color32(246, 244, 240, 255);
            Color32 balconyRail = new Color32(84, 86, 90, 255);
            Color32 roofSlab = new Color32(196, 193, 188, 255);

            var rng = new System.Random(1961);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int grain = rng.Next(-4, 5);
                    if (y >= 468)
                    {
                        pixels[y * size + x] = new Color32(
                            (byte)Mathf.Clamp(roofSlab.r + grain, 0, 255),
                            (byte)Mathf.Clamp(roofSlab.g + grain, 0, 255),
                            (byte)Mathf.Clamp(roofSlab.b + grain, 0, 255),
                            255);
                        continue;
                    }

                    byte r = (byte)Mathf.Clamp(plasterBase.r + grain, 0, 255);
                    byte g = (byte)Mathf.Clamp(plasterBase.g + grain, 0, 255);
                    byte b = (byte)Mathf.Clamp(plasterBase.b + grain, 0, 255);
                    Color32 col = new Color32(r, g, b, 255);

                    int bayX = x % 128; // 4 architectural bays across 512px
                    if (y < 118)
                    {
                        // Ground-floor commercial facade (lojas + arcades)
                        if (y < 14)
                        {
                            col = stonePlinth;
                        }
                        else if (y >= 106)
                        {
                            col = (y >= 112) ? ledgeLight : plasterShadow;
                        }
                        else if (bayX >= 14 && bayX < 114 && y >= 16 && y < 94)
                        {
                            if (y >= 82)
                            {
                                // Commercial awning / Fascia sign band
                                col = ((x / 128) % 2 == 0) ? shopWarm : plasterShadow;
                            }
                            else if (bayX >= 60 && bayX <= 67)
                            {
                                col = ledgeLight; // Center storefront door mullion
                            }
                            else
                            {
                                bool isHighlight = (bayX + y) % 34 < 8 && y > 46;
                                col = isHighlight ? glassSky : shopGlass;
                            }
                        }
                    }
                    else
                    {
                        // Upper stories (118..468 -> 4 stories of 87px, repeating smoothly upward via V tiling)
                        int floorLocalY = (y - 118) % 87;
                        if (floorLocalY < 10)
                        {
                            col = plasterShadow; // Floor slab under-shadow
                        }
                        else if (floorLocalY < 16)
                        {
                            col = ledgeLight; // Concrete balcony slab lip (varanda)
                        }
                        else if (floorLocalY < 32 && bayX >= 16 && bayX < 112)
                        {
                            // Balcony railing vertical pickets over shadowed recess
                            col = (bayX % 8 < 3 || floorLocalY >= 29) ? balconyRail : plasterShadow;
                        }
                        else if (floorLocalY >= 32 && floorLocalY < 74 && bayX >= 22 && bayX < 106)
                        {
                            // Twin recessed windows with center vertical frame
                            if (bayX >= 61 && bayX <= 66)
                            {
                                col = ledgeLight;
                            }
                            else if (floorLocalY >= 70)
                            {
                                col = plasterShadow; // Window lintel shadow
                            }
                            else
                            {
                                bool diagGlint = ((bayX - y) & 31) < 7;
                                col = diagGlint ? glassSky : glassPane;
                            }
                        }
                        else if (bayX < 4 || bayX >= 124)
                        {
                            col = plasterShadow; // Subtle vertical pilaster seam
                        }
                    }

                    pixels[y * size + x] = col;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply();

            string fullPngPath = ResolveProjectPath(FacadeAtlasTexturePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPngPath) ?? string.Empty);
            File.WriteAllBytes(fullPngPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(FacadeAtlasTexturePath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(FacadeAtlasTexturePath) is TextureImporter importer)
            {
                importer.sRGBTexture = true;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.filterMode = FilterMode.Bilinear;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(FacadeAtlasTexturePath);
        }

        private static Color ParseHex(string hex)
        {
            return ColorUtility.TryParseHtmlString(hex, out Color c) ? c : Color.gray;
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

        private static Material EnsureUrpMaterial(
            string path,
            Color baseColor,
            float metallic,
            float smoothness,
            Color? emission = null,
            Texture2D baseMap = null)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", baseMap);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", baseMap);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (emission.HasValue && mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
            }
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
            const string garagePath = "Assets/_Project/Scenes/01_Garage_Management.unity";
            EditorBuildSettingsScene[] existing = EditorBuildSettings.scenes;
            var updated = new List<EditorBuildSettingsScene>(existing.Length + 2);

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(garagePath) != null)
            {
                updated.Add(new EditorBuildSettingsScene(garagePath, true));
            }

            updated.Add(new EditorBuildSettingsScene(scenePath, true));

            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i] == null) continue;
                if (string.Equals(existing[i].path, garagePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(existing[i].path, scenePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                updated.Add(existing[i]);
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
