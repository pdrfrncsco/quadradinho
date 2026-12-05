using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Builds all Phase 2 assets and scenes:
    ///   - Tier 1/2/3/4 VehicleSpecSO catalog (AngoCarro 2025-2026)
    ///   - CrewMemberSO catalog (Drivers & Conductors)
    ///   - BusStopSO catalog for 01_Circuito_Central
    ///   - 01_Garage_Management.unity scene (UI Toolkit Garage)
    ///   - Phase 2 upgrade of 02_Luanda_VerticalSlice.unity (4 stops, passenger spawners, 2 local AI rivals)
    /// </summary>
    public static class Phase2SceneAndCatalogBuilder
    {
        private const string VehiclesFolder = "Assets/_Project/Data/Vehicles";
        private const string CrewFolder = "Assets/_Project/Data/Crew";
        private const string WorldDataFolder = "Assets/_Project/Data/World";

        private const string SpecTier1UrvanPath = VehiclesFolder + "/VehicleSpec_NissanUrvan_Entry.asset";
        private const string Spec2KdPath = VehiclesFolder + "/VehicleSpec_Hiace_H200_2KD_Diesel.asset";
        private const string Spec2TrPath = VehiclesFolder + "/VehicleSpec_Hiace_H200_2TR_Petrol.asset";
        private const string SpecTier3H1Path = VehiclesFolder + "/VehicleSpec_HyundaiH1_Comfort.asset";
        private const string SpecTier4TopPath = VehiclesFolder + "/VehicleSpec_Hiace2024_TopFleet.asset";
        private const string VehicleCatalogPath = VehiclesFolder + "/VehicleCatalog.asset";
        private const string CrewCatalogPath = CrewFolder + "/CrewCatalog.asset";

        private const string GarageScenePath = "Assets/_Project/Scenes/01_Garage_Management.unity";
        private const string VerticalSliceScenePath = "Assets/_Project/Scenes/02_Luanda_VerticalSlice.unity";
        private const string HiacePrefabPath = "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab";
        private const string PanelSettingsPath = "Assets/_Project/UI/QuadradinhoPanelSettings.asset";
        private const string GarageUxmlPath = "Assets/_Project/UI/Garage/GarageManagement.uxml";

        [MenuItem("Quadradinho/Build Phase 2 Garage & Routes")]
        public static void BuildPhase2All()
        {
            EnsureDirectories();

            BuildVehicleCatalog();
            BuildCrewCatalog();
            BuildBusStopCatalog();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

            UpgradeHiacePrefabWithPhase2Components();
            BuildGarageScene();
            UpgradeVerticalSliceSceneWithStopsAndRivals();

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(GarageScenePath, true),
                new EditorBuildSettingsScene(VerticalSliceScenePath, true)
            };

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            Debug.Log("[Quadradinho] Phase 2 Garage, Catalogs, Stops, and AI Rivals built cleanly.");
        }

        private static void EnsureDirectories()
        {
            EnsureFolder("Assets/_Project/Data", "Crew");
            EnsureFolder("Assets/_Project/Data", "World");
            EnsureFolder("Assets/_Project/UI", "Garage");
            EnsureFolder("Assets/_Project/Scripts", "World");
        }

        private static void EnsureFolder(string parent, string child)
        {
            string combined = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(combined))
            {
                AssetDatabase.CreateFolder(parent, child);
            }
        }

        public static void SyncAllVehicleSpecsOnly()
        {
            VerticalSliceSceneBuilder.SyncH200VehicleSpecAssets();
            BuildVehicleCatalog();
            AssetDatabase.SaveAssets();
        }

        private static VehicleCatalogSO BuildVehicleCatalog()
        {
            VerticalSliceSceneBuilder.SyncH200VehicleSpecAssets();
            // Ensure Tier 2 specs have Phase 2 displacement & wear fields populated
            VehicleSpecSO spec2Kd = AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(Spec2KdPath);
            if (spec2Kd != null)
            {
                spec2Kd.engineDisplacementCc = 2494;
                spec2Kd.supportsAcUpgrade = true;
                spec2Kd.isMotorSeladoEligible = false;
                spec2Kd.wearRateMultiplier = 1.0f;
                EditorUtility.SetDirty(spec2Kd);
            }

            VehicleSpecSO spec2Tr = AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(Spec2TrPath);
            if (spec2Tr != null)
            {
                spec2Tr.engineDisplacementCc = 2694;
                spec2Tr.supportsAcUpgrade = true;
                spec2Tr.isMotorSeladoEligible = false;
                spec2Tr.wearRateMultiplier = 0.95f;
                EditorUtility.SetDirty(spec2Tr);
            }

            // Tier 1: Nissan Urvan Entry ("Batalha")
            VehicleSpecSO specUrvan = LoadOrCreateAsset<VehicleSpecSO>(SpecTier1UrvanPath);
            CopyPhysicsBaseline(spec2Kd, specUrvan);
            specUrvan.vehicleId = "nissan_urvan_entry";
            specUrvan.displayName = "Nissan Urvan E25 (Entrada Batalha)";
            specUrvan.engineCode = "ZD30DD 3.0L Diesel";
            specUrvan.engineDisplacementCc = 2953;
            specUrvan.tier = VehicleTier.Tier1_Entry;
            specUrvan.purchasePriceKz = 7500000;
            specUrvan.passengerCapacity = 15;
            specUrvan.hasFunctionalAC = false;
            specUrvan.supportsAcUpgrade = true;
            specUrvan.isMotorSeladoEligible = false;
            specUrvan.isCommonRailSensitive = false;
            specUrvan.wearRateMultiplier = 1.40f;
            specUrvan.fuelType = FuelType.Diesel;
            specUrvan.urbanConsumptionLitersPer100Km = 13.2f;
            specUrvan.idleConsumptionLitersPerHour = 1.05f;
            specUrvan.tankCapacityLiters = 65f;
            specUrvan.curbWeightKg = 2035f;
            specUrvan.averagePassengerWeightKg = 75f;
            specUrvan.emptyCurbMassKg = 1890f;
            specUrvan.passengerUnitMassKg = 75f;
            specUrvan.peakTorqueNm = 235f;
            specUrvan.peakEngineTorqueNm = 235f;
            specUrvan.torqueBySpeedRatio = new AnimationCurve(
                new Keyframe(0.00f, 0.90f),
                new Keyframe(0.28f, 0.95f),
                new Keyframe(0.65f, 0.75f),
                new Keyframe(1.00f, 0.44f));
            specUrvan.hillAssistFactor = 0.55f;
            specUrvan.maxForwardSpeedKmh = 112f;
            EditorUtility.SetDirty(specUrvan);

            // Tier 3: Hyundai H-1 Comfort ("Executivo")
            VehicleSpecSO specH1 = LoadOrCreateAsset<VehicleSpecSO>(SpecTier3H1Path);
            CopyPhysicsBaseline(spec2Kd, specH1);
            specH1.vehicleId = "hyundai_h1_comfort";
            specH1.displayName = "Hyundai H-1 Starex (Executivo)";
            specH1.engineCode = "2.5L CRDi Turbo Diesel";
            specH1.engineDisplacementCc = 2497;
            specH1.tier = VehicleTier.Tier3_Comfort;
            specH1.purchasePriceKz = 18500000;
            specH1.passengerCapacity = 12;
            specH1.hasFunctionalAC = true;
            specH1.supportsAcUpgrade = true;
            specH1.isMotorSeladoEligible = true;
            specH1.isCommonRailSensitive = false;
            specH1.wearRateMultiplier = 0.85f;
            specH1.fuelType = FuelType.Diesel;
            specH1.urbanConsumptionLitersPer100Km = 10.8f;
            specH1.idleConsumptionLitersPerHour = 0.80f;
            specH1.tankCapacityLiters = 75f;
            specH1.curbWeightKg = 2265f;
            specH1.averagePassengerWeightKg = 75f;
            specH1.emptyCurbMassKg = 2120f;
            specH1.passengerUnitMassKg = 75f;
            specH1.peakTorqueNm = 343f;
            specH1.peakEngineTorqueNm = 343f;
            specH1.torqueBySpeedRatio = new AnimationCurve(
                new Keyframe(0.00f, 0.96f),
                new Keyframe(0.28f, 1.00f),
                new Keyframe(0.65f, 0.88f),
                new Keyframe(1.00f, 0.62f));
            specH1.hillAssistFactor = 0.88f;
            specH1.maxForwardSpeedKmh = 134f;
            EditorUtility.SetDirty(specH1);

            // Tier 4: Toyota Hiace 0 Km 2024-2026 ("Frota Nova")
            VehicleSpecSO specTop = LoadOrCreateAsset<VehicleSpecSO>(SpecTier4TopPath);
            CopyPhysicsBaseline(spec2Kd, specTop);
            specTop.vehicleId = "hiace_2024_top";
            specTop.displayName = "Toyota Hiace 0 Km (Frota Nova 2025)";
            specTop.engineCode = "1GD-FTV 2.8L Common-Rail";
            specTop.engineDisplacementCc = 2755;
            specTop.tier = VehicleTier.Tier4_Top;
            specTop.purchasePriceKz = 41950000;
            specTop.passengerCapacity = 16;
            specTop.hasFunctionalAC = true;
            specTop.supportsAcUpgrade = true;
            specTop.isMotorSeladoEligible = true;
            specTop.isCommonRailSensitive = true;
            specTop.wearRateMultiplier = 0.68f;
            specTop.fuelType = FuelType.Diesel;
            specTop.urbanConsumptionLitersPer100Km = 10.2f;
            specTop.idleConsumptionLitersPerHour = 0.72f;
            specTop.tankCapacityLiters = 70f;
            specTop.curbWeightKg = 2335f;
            specTop.averagePassengerWeightKg = 75f;
            specTop.emptyCurbMassKg = 2190f;
            specTop.passengerUnitMassKg = 75f;
            specTop.peakTorqueNm = 420f;
            specTop.peakEngineTorqueNm = 420f;
            specTop.torqueBySpeedRatio = new AnimationCurve(
                new Keyframe(0.00f, 0.98f),
                new Keyframe(0.25f, 1.02f),
                new Keyframe(0.55f, 0.94f),
                new Keyframe(0.85f, 0.76f),
                new Keyframe(1.00f, 0.58f));
            specTop.hillAssistFactor = 0.95f;
            specTop.maxForwardSpeedKmh = 138f;
            EditorUtility.SetDirty(specTop);

            VehicleCatalogSO catalog = LoadOrCreateAsset<VehicleCatalogSO>(VehicleCatalogPath);
            catalog.vehicles = new[] { specUrvan, spec2Kd, spec2Tr, specH1, specTop };
            EditorUtility.SetDirty(catalog);
            return catalog;
        }

        private static CrewCatalogSO BuildCrewCatalog()
        {
            var members = new CrewMemberSO[]
            {
                CreateCrewMember("Crew_Driver_Juca", "driver_juca", "Juca Kambinda", CrewRole.Driver,
                    0.35f, 0.86f, 25, 0, 12000,
                    "Motorista jovem de Viana. Barato e aceita viaturas antigas, mas consome mais combustível."),
                CreateCrewMember("Crew_Driver_Mario", "driver_mario", "Mário Tchissola", CrewRole.Driver,
                    0.72f, 0.96f, 55, 0, 25000,
                    "Experiente na rota Mutamba–Congolenses. Equilibra pontualidade e poupança de gasóleo."),
                CreateCrewMember("Crew_Driver_Domingos", "driver_domingos", "Domingos Kiala", CrewRole.Driver,
                    0.95f, 1.00f, 75, 1000, 45000,
                    "Veterano de elite (15 anos sem acidentes). Reduz consumo em 9% mas exige viatura com Qualidade >= 75."),
                CreateCrewMember("Crew_Conductor_Zeca", "conductor_zeca", "Zeca Tchipa", CrewRole.Conductor,
                    0.50f, 0.78f, 20, 0, 8000,
                    "Rápido a encher a carrinha nos Congolenses, mas atenção redobrada ao fecho diário."),
                CreateCrewMember("Crew_Conductor_Helder", "conductor_helder", "Hélder Bastos", CrewRole.Conductor,
                    0.60f, 0.95f, 45, 0, 18000,
                    "Cobrador disciplinado, excelente controlo de trocos de 300 Kz."),
                CreateCrewMember("Crew_Conductor_Paulo", "conductor_paulo", "Paulo Nzinga", CrewRole.Conductor,
                    0.80f, 1.00f, 70, 500, 32000,
                    "Atendimento corporativo para contratos executivos e carrinhas com AC.")
            };

            CrewCatalogSO catalog = LoadOrCreateAsset<CrewCatalogSO>(CrewCatalogPath);
            catalog.candidates = members;
            EditorUtility.SetDirty(catalog);
            return catalog;
        }

        private static CrewMemberSO CreateCrewMember(
            string fileName,
            string id,
            string displayName,
            CrewRole role,
            float fuelSkill,
            float honesty,
            int minQuality,
            long dailyBonusKz,
            long hiringFeeKz,
            string bio)
        {
            var asset = LoadOrCreateAsset<CrewMemberSO>($"{CrewFolder}/{fileName}.asset");
            asset.memberId = id;
            asset.displayName = displayName;
            asset.role = role;
            asset.fuelEfficiencySkill = fuelSkill;
            asset.honestyRating = honesty;
            asset.minVehicleQualityDemand = minQuality;
            asset.dailyBonusDemandKz = dailyBonusKz;
            asset.hiringFeeKz = hiringFeeKz;
            asset.bioPtAo = bio;
            EditorUtility.SetDirty(asset);
            return asset;
        }

        private static Dictionary<string, BusStopSO> BuildBusStopCatalog()
        {
            var dict = new Dictionary<string, BusStopSO>
            {
                ["mutamba"] = CreateBusStop("BusStop_Mutamba", "stop_mutamba", "Terminal da Mutamba",
                    true, 14, 24, 12f, 1.60f, 1.00f, 0.40f, 0.40f, 0.20f),
                ["saopaulo"] = CreateBusStop("BusStop_SaoPaulo", "stop_saopaulo", "Paragem São Paulo",
                    false, 10, 20, 14f, 1.50f, 0.45f, 0.35f, 0.35f, 0.30f),
                ["congolenses"] = CreateBusStop("BusStop_Congolenses", "stop_congolenses", "Terminal dos Congolenses",
                    true, 18, 28, 10f, 1.80f, 1.00f, 0.45f, 0.35f, 0.20f),
                ["kinaxixe"] = CreateBusStop("BusStop_Kinaxixe", "stop_kinaxixe", "Largo do Kinaxixe",
                    false, 11, 20, 14f, 1.55f, 0.55f, 0.45f, 0.30f, 0.25f)
            };
            return dict;
        }

        private static BusStopSO CreateBusStop(
            string fileName,
            string stopId,
            string displayName,
            bool isMajorTerminal,
            int baseWait,
            int maxQueue,
            float replenishSec,
            float peakMult,
            float alightFraction,
            float heatShare,
            float rushShare,
            float budgetShare)
        {
            var stop = LoadOrCreateAsset<BusStopSO>($"{WorldDataFolder}/{fileName}.asset");
            stop.stopId = stopId;
            stop.displayName = displayName;
            stop.isMajorTerminal = isMajorTerminal;
            stop.baseWaitingPassengers = baseWait;
            stop.maxQueueSize = maxQueue;
            stop.replenishIntervalSeconds = replenishSec;
            stop.peakHourDemandMultiplier = peakMult;
            stop.typicalAlightFraction = alightFraction;
            stop.heatSensitiveShare = heatShare;
            stop.rushShare = rushShare;
            stop.budgetShare = budgetShare;
            EditorUtility.SetDirty(stop);
            return stop;
        }

        private static void UpgradeHiacePrefabWithPhase2Components()
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(HiacePrefabPath);
            if (contents == null)
            {
                Debug.LogWarning("[Quadradinho] Hiace prefab not found at " + HiacePrefabPath);
                return;
            }

            if (contents.GetComponent<VehicleQualityComponent>() == null)
            {
                contents.AddComponent<VehicleQualityComponent>();
            }
            if (contents.GetComponent<AIConductorBehavior>() == null)
            {
                contents.AddComponent<AIConductorBehavior>();
            }
            if (contents.GetComponent<AIDriverController>() == null)
            {
                var ai = contents.AddComponent<AIDriverController>();
                ai.SetAiEnabled(false);
            }

            PrefabUtility.SaveAsPrefabAsset(contents, HiacePrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);
        }

        private static void BuildGarageScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            VehicleCatalogSO vehicleCatalog = AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(VehicleCatalogPath);
            CrewCatalogSO crewCatalog = AssetDatabase.LoadAssetAtPath<CrewCatalogSO>(CrewCatalogPath);

            // Soft Luanda studio lighting + floor pad
            var lightGo = new GameObject("Garage Key Light");
            var dirLight = lightGo.AddComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.color = new Color(1f, 0.96f, 0.90f);
            dirLight.intensity = 1.25f;
            lightGo.transform.rotation = Quaternion.Euler(42f, -35f, 0f);

            var floorMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Materials/Mat_Luanda_Asphalt.mat");
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "GarageFloor";
            floor.transform.position = new Vector3(0f, -0.25f, 0f);
            floor.transform.localScale = new Vector3(36f, 0.5f, 36f);
            if (floorMat != null) floor.GetComponent<Renderer>().sharedMaterial = floorMat;

            var hiacePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(HiacePrefabPath);
            if (hiacePrefab != null)
            {
                var showcase = (GameObject)PrefabUtility.InstantiatePrefab(hiacePrefab);
                showcase.name = "ShowcaseHiace";
                showcase.transform.position = new Vector3(-2.4f, 0.05f, 2f);
                showcase.transform.rotation = Quaternion.Euler(0f, 145f, 0f);
                var rb = showcase.GetComponent<Rigidbody>();
                if (rb != null) rb.isKinematic = true;
                var showcaseAudio = showcase.GetComponent<HiaceAudioController>();
                if (showcaseAudio != null) showcaseAudio.enabled = false;
            }

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.043f, 0.067f, 0.102f);
            camGo.AddComponent<UniversalAdditionalCameraData>();
            camGo.AddComponent<AudioListener>();
            camGo.transform.position = new Vector3(2.8f, 2.2f, -4.6f);
            camGo.transform.LookAt(new Vector3(-1.4f, 1.0f, 1.6f));

            // Garage UI PanelRenderer + Controller
            var uiGo = new GameObject("GarageManagementUI");
            var panelRenderer = uiGo.AddComponent<PanelRenderer>();
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            var garageUxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(GarageUxmlPath);

            var prSo = new SerializedObject(panelRenderer);
            prSo.FindProperty("m_PanelSettings").objectReferenceValue = panelSettings;
            prSo.FindProperty("sourceAsset").objectReferenceValue = garageUxml;
            prSo.ApplyModifiedPropertiesWithoutUndo();

            var controller = uiGo.AddComponent<GarageManagementController>();
            var ctrlSo = new SerializedObject(controller);
            ctrlSo.FindProperty("vehicleCatalog").objectReferenceValue = vehicleCatalog;
            ctrlSo.FindProperty("crewCatalog").objectReferenceValue = crewCatalog;
            SerializedProperty driveSceneProp = ctrlSo.FindProperty("driveSceneName");
            if (driveSceneProp != null) driveSceneProp.stringValue = "03_Luanda_RealMap";
            ctrlSo.ApplyModifiedPropertiesWithoutUndo();

            var eventSystemGo = new GameObject("EventSystem");
            eventSystemGo.AddComponent<UnityEngine.EventSystems.EventSystem>();
            var inputModule = eventSystemGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
            inputModule.AssignDefaultActions();

            EditorSceneManager.SaveScene(scene, GarageScenePath);
        }

        private static void UpgradeVerticalSliceSceneWithStopsAndRivals()
        {
            Scene scene = EditorSceneManager.OpenScene(VerticalSliceScenePath, OpenSceneMode.Single);
            VehicleCatalogSO vehicleCatalog = AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(VehicleCatalogPath);
            var stopsCatalog = new Dictionary<string, BusStopSO>
            {
                ["mutamba"] = AssetDatabase.LoadAssetAtPath<BusStopSO>($"{WorldDataFolder}/BusStop_Mutamba.asset"),
                ["saopaulo"] = AssetDatabase.LoadAssetAtPath<BusStopSO>($"{WorldDataFolder}/BusStop_SaoPaulo.asset"),
                ["congolenses"] = AssetDatabase.LoadAssetAtPath<BusStopSO>($"{WorldDataFolder}/BusStop_Congolenses.asset"),
                ["kinaxixe"] = AssetDatabase.LoadAssetAtPath<BusStopSO>($"{WorldDataFolder}/BusStop_Kinaxixe.asset")
            };

            // Clean old Phase 2 roots if regenerating idempotently
            DestroyIfExists("Phase2_WorldSystem");
            DestroyIfExists("CircuitoCentral_Waypoints");
            DestroyIfExists("LocalAIRivals");
            DestroyIfExists("Terminal_SaoPaulo_Bay");
            DestroyIfExists("Terminal_Kinaxixe_Bay");

            var trackRoot = GameObject.Find("CircuitoCentral_Track");
            var clock = Object.FindAnyObjectByType<LuandaGameClock>();
            var hud = Object.FindAnyObjectByType<HiaceHUDController>();
            var hiacePlayer = GameObject.Find("ToyotaHiaceH200");

            Material blueMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Materials/Mat_Hiace_CandongueiroBlue.mat");
            Material whiteMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Materials/Mat_Hiace_BodyWhite.mat");
            Material urvanMat = EnsureUrpTintMaterial("Assets/_Project/Materials/Mat_Rival_UrvanSand.mat", new Color(0.68f, 0.58f, 0.36f), 0.05f, 0.28f);
            Material h1Mat = EnsureUrpTintMaterial("Assets/_Project/Materials/Mat_Rival_HyundaiSilver.mat", new Color(0.55f, 0.60f, 0.66f), 0.35f, 0.78f);

            // Ensure extra two stops on Circuito Central exist visually
            if (trackRoot != null)
            {
                CreateStopShelterIfMissing(trackRoot.transform, "Terminal_SaoPaulo_Bay", new Vector3(-6.5f, 0f, 5f), 0f, blueMat, whiteMat);
                CreateStopShelterIfMissing(trackRoot.transform, "Terminal_Kinaxixe_Bay", new Vector3(76.5f, 0f, 0f), 180f, blueMat, whiteMat);
            }

            // Build ordered loop waypoints (8 points around Circuito Central rectangle)
            var wpRoot = new GameObject("CircuitoCentral_Waypoints");
            Vector3[] loopCoords =
            {
                new Vector3(2.2f, 0.1f, -65f),  // Mutamba bay lane
                new Vector3(2.2f, 0.1f, 5f),    // São Paulo bay lane
                new Vector3(2.2f, 0.1f, 75f),   // Congolenses bay lane
                new Vector3(12f, 0.1f, 102f),   // NE turn
                new Vector3(68f, 0.1f, 96f),    // EastReturn North
                new Vector3(68f, 0.1f, 0f),     // Kinaxixe bay lane
                new Vector3(68f, 0.1f, -96f),   // EastReturn South
                new Vector3(12f, 0.1f, -102f)   // SW turn
            };
            var wpTransforms = new Transform[loopCoords.Length];
            for (int i = 0; i < loopCoords.Length; i++)
            {
                var wp = new GameObject($"WP_{i:00}");
                wp.transform.SetParent(wpRoot.transform, false);
                wp.transform.position = loopCoords[i];
                wpTransforms[i] = wp.transform;
            }

            // Build World StopZones + Spawners + BoardingResolverComponent
            var worldRoot = new GameObject("Phase2_WorldSystem");
            var resolver = worldRoot.AddComponent<BoardingResolverComponent>();

            var stopZones = new List<StopZoneController>
            {
                CreateStopZone(worldRoot.transform, "StopZone_Mutamba", stopsCatalog["mutamba"],
                    new Vector3(0.5f, 1.2f, -65f), new Vector3(-6.0f, 0f, -65f), clock, 101),
                CreateStopZone(worldRoot.transform, "StopZone_SaoPaulo", stopsCatalog["saopaulo"],
                    new Vector3(0.5f, 1.2f, 5f), new Vector3(-6.0f, 0f, 5f), clock, 202),
                CreateStopZone(worldRoot.transform, "StopZone_Congolenses", stopsCatalog["congolenses"],
                    new Vector3(0.5f, 1.2f, 75f), new Vector3(-6.0f, 0f, 75f), clock, 303),
                CreateStopZone(worldRoot.transform, "StopZone_Kinaxixe", stopsCatalog["kinaxixe"],
                    new Vector3(69.5f, 1.2f, 0f), new Vector3(76.0f, 0f, 0f), clock, 404)
            };

            // Position Player Hiace in Mutamba left curb bay (-3.0f) leaving right lane clear for rivals
            if (hiacePlayer != null)
            {
                hiacePlayer.transform.position = new Vector3(-3.0f, 0.10f, -65f);
                hiacePlayer.transform.rotation = Quaternion.identity;
            }

            // Spawn 2 local deterministic AI Rival candongueiros (NO NetworkObjects)
            var rivalsRoot = new GameObject("LocalAIRivals");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HiacePrefabPath);
            if (prefab != null)
            {
                SpawnRivalVehicle(rivalsRoot.transform, prefab, "Rival_Urvan_Batalha",
                    new Vector3(2.4f, 0.12f, 25f), Quaternion.identity,
                    vehicleCatalog.FindById("nissan_urvan_entry"), wpTransforms,
                    "rival_cooperativa_luanda", "Cooperativa Viana", 38, 0, 32, 40, 35, urvanMat);

                SpawnRivalVehicle(rivalsRoot.transform, prefab, "Rival_H1_Executivo",
                    new Vector3(68f, 0.12f, 45f), Quaternion.Euler(0f, 180f, 0f),
                    vehicleCatalog.FindById("hyundai_h1_comfort"), wpTransforms,
                    "rival_expresso_sul", "Expresso Talatona", 92, 95, 92, 90, 88, h1Mat);
            }

            // Wire Player & HUD to Phase 2 systems
            VehicleQualityComponent playerQual = hiacePlayer != null ? hiacePlayer.GetComponent<VehicleQualityComponent>() : null;
            AIConductorBehavior playerCond = hiacePlayer != null ? hiacePlayer.GetComponent<AIConductorBehavior>() : null;
            HiaceFuelSystem playerFuel = hiacePlayer != null ? hiacePlayer.GetComponent<HiaceFuelSystem>() : null;
            if (playerFuel != null)
            {
                var pfSo = new SerializedObject(playerFuel);
                pfSo.FindProperty("passengerCount").intValue = 0;
                pfSo.ApplyModifiedPropertiesWithoutUndo();
            }
            HiaceWheelController playerWheel = hiacePlayer != null ? hiacePlayer.GetComponent<HiaceWheelController>() : null;
            HiaceInputReader playerInput = hiacePlayer != null ? hiacePlayer.GetComponent<HiaceInputReader>() : null;
            HiaceCameraController playerCam = hiacePlayer != null ? hiacePlayer.GetComponent<HiaceCameraController>() : null;

            var resolverSo = new SerializedObject(resolver);
            resolverSo.FindProperty("gameClock").objectReferenceValue = clock;
            resolverSo.FindProperty("playerConductor").objectReferenceValue = playerCond;
            resolverSo.FindProperty("playerFuelSystem").objectReferenceValue = playerFuel;
            resolverSo.FindProperty("playerQuality").objectReferenceValue = playerQual;
            var stopsProp = resolverSo.FindProperty("stops");
            stopsProp.arraySize = stopZones.Count;
            for (int i = 0; i < stopZones.Count; i++)
            {
                stopsProp.GetArrayElementAtIndex(i).objectReferenceValue = stopZones[i];
            }
            resolverSo.ApplyModifiedPropertiesWithoutUndo();

            if (hud != null)
            {
                var hudSo = new SerializedObject(hud);
                hudSo.FindProperty("vehicleController").objectReferenceValue = playerWheel;
                hudSo.FindProperty("fuelSystem").objectReferenceValue = playerFuel;
                hudSo.FindProperty("inputReader").objectReferenceValue = playerInput;
                hudSo.FindProperty("cameraController").objectReferenceValue = playerCam;
                hudSo.FindProperty("gameClock").objectReferenceValue = clock;
                hudSo.FindProperty("conductorBehavior").objectReferenceValue = playerCond;
                hudSo.FindProperty("vehicleQuality").objectReferenceValue = playerQual;
                hudSo.FindProperty("boardingResolver").objectReferenceValue = resolver;
                hudSo.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.SaveScene(scene, VerticalSliceScenePath);
        }

        private static StopZoneController CreateStopZone(
            Transform parent,
            string name,
            BusStopSO spec,
            Vector3 triggerPos,
            Vector3 queueOriginPos,
            LuandaGameClock clock,
            int seed)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = triggerPos;

            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(11f, 3.2f, 16f);

            var queueOriginGo = new GameObject("QueueOrigin");
            queueOriginGo.transform.SetParent(go.transform, false);
            queueOriginGo.transform.position = queueOriginPos;

            var spawner = go.AddComponent<PassengerSpawner>();
            var spawnerSo = new SerializedObject(spawner);
            spawnerSo.FindProperty("stopSpec").objectReferenceValue = spec;
            spawnerSo.FindProperty("gameClock").objectReferenceValue = clock;
            spawnerSo.FindProperty("queueOrigin").objectReferenceValue = queueOriginGo.transform;
            spawnerSo.FindProperty("seedOffset").intValue = seed;
            spawnerSo.ApplyModifiedPropertiesWithoutUndo();

            var zone = go.AddComponent<StopZoneController>();
            var zoneSo = new SerializedObject(zone);
            zoneSo.FindProperty("stopSpec").objectReferenceValue = spec;
            zoneSo.FindProperty("spawner").objectReferenceValue = spawner;
            zoneSo.ApplyModifiedPropertiesWithoutUndo();
            return zone;
        }

        private static void SpawnRivalVehicle(
            Transform parent,
            GameObject prefab,
            string rivalName,
            Vector3 startPos,
            Quaternion startRot,
            VehicleSpecSO spec,
            Transform[] waypoints,
            string companyId,
            string companyDisplayName,
            int mech,
            int ac,
            int clean,
            int paint,
            int rep,
            Material bodyOverrideMat = null)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            go.name = rivalName;
            go.transform.SetParent(parent, true);
            go.transform.position = startPos;
            go.transform.rotation = startRot;

            if (bodyOverrideMat != null)
            {
                Transform lowerBody = go.transform.Find("Visuals/LowerBodyBlue");
                if (lowerBody != null)
                {
                    var rend = lowerBody.GetComponent<Renderer>();
                    if (rend != null) rend.sharedMaterial = bodyOverrideMat;
                }
            }

            // Turn off AI player-camera switching on rivals and set AI control
            var camCtrl = go.GetComponent<HiaceCameraController>();
            if (camCtrl != null) camCtrl.enabled = false;

            var fuel = go.GetComponent<HiaceFuelSystem>();
            if (fuel != null && spec != null)
            {
                var fuelSo = new SerializedObject(fuel);
                fuelSo.FindProperty("activeSpec").objectReferenceValue = spec;
                fuelSo.FindProperty("passengerCount").intValue = 3;
                fuelSo.FindProperty("isAcRunning").boolValue = spec.hasFunctionalAC;
                fuelSo.ApplyModifiedPropertiesWithoutUndo();
            }

            var qual = go.GetComponent<VehicleQualityComponent>();
            if (qual != null)
            {
                var qualSo = new SerializedObject(qual);
                qualSo.FindProperty("vehicleInstanceId").stringValue = rivalName.ToLowerInvariant();
                qualSo.FindProperty("companyId").stringValue = companyId;
                qualSo.FindProperty("companyDisplayName").stringValue = companyDisplayName;
                qualSo.FindProperty("mechanicalHealth").intValue = Mathf.Clamp(mech, 0, 100);
                qualSo.FindProperty("acCondition").intValue = Mathf.Clamp(ac, 0, 100);
                qualSo.FindProperty("cleanliness").intValue = Mathf.Clamp(clean, 0, 100);
                qualSo.FindProperty("paintAndCompliance").intValue = Mathf.Clamp(paint, 0, 100);
                qualSo.FindProperty("reputation").intValue = Mathf.Clamp(rep, 0, 100);
                qualSo.ApplyModifiedPropertiesWithoutUndo();
            }

            var aiDriver = go.GetComponent<AIDriverController>();
            if (aiDriver != null)
            {
                var aiSo = new SerializedObject(aiDriver);
                aiSo.FindProperty("aiEnabled").boolValue = true;
                var wpProp = aiSo.FindProperty("waypoints");
                wpProp.arraySize = waypoints.Length;
                for (int i = 0; i < waypoints.Length; i++)
                {
                    wpProp.GetArrayElementAtIndex(i).objectReferenceValue = waypoints[i];
                }
                aiSo.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static void CreateStopShelterIfMissing(Transform parent, string name, Vector3 pos, float yawDeg, Material blueMat, Material whiteMat)
        {
            if (parent.Find(name) != null) return;
            var bay = new GameObject(name);
            bay.transform.SetParent(parent, false);
            bay.transform.localPosition = pos;
            bay.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);

            CreateBoxPart(bay.transform, "PillarFront", new Vector3(0f, 1.8f, 4f), new Vector3(0.35f, 3.6f, 0.35f), blueMat);
            CreateBoxPart(bay.transform, "PillarBack", new Vector3(0f, 1.8f, -4f), new Vector3(0.35f, 3.6f, 0.35f), blueMat);
            CreateBoxPart(bay.transform, "ShelterRoof", new Vector3(1.2f, 3.65f, 0f), new Vector3(3.2f, 0.25f, 8.8f), whiteMat);
        }

        private static Material EnsureUrpTintMaterial(string path, Color color, float metallic, float smoothness)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void CreateBoxPart(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.isStatic = true;
            if (mat != null) go.GetComponent<Renderer>().sharedMaterial = mat;
        }

        private static void CopyPhysicsBaseline(VehicleSpecSO source, VehicleSpecSO target)
        {
            if (source == null || target == null) return;
            target.curbWeightKg = source.curbWeightKg;
            target.averagePassengerWeightKg = source.averagePassengerWeightKg;
            target.fullLoadCenterOfMassShift = source.fullLoadCenterOfMassShift;
            target.passengerUnitMassKg = source.passengerUnitMassKg;
            target.centerOfMassOffset = source.centerOfMassOffset;
            target.antiRollStiffness = source.antiRollStiffness;
            target.aerodynamicDrag = source.aerodynamicDrag;
            target.wheelRadiusMeters = source.wheelRadiusMeters;
            target.idleRpm = source.idleRpm;
            target.maxPowerRpm = source.maxPowerRpm;
            target.redlineRpm = source.redlineRpm;
            target.peakTorqueNm = source.peakTorqueNm;
            target.peakEngineTorqueNm = source.peakEngineTorqueNm;
            target.normalizedTorqueCurve = new AnimationCurve(source.normalizedTorqueCurve.keys);
            target.torqueBySpeedRatio = new AnimationCurve(source.torqueBySpeedRatio.keys);
            target.hillAssistFactor = source.hillAssistFactor;
            target.forwardGearRatios = (float[])source.forwardGearRatios.Clone();
            target.reverseGearRatio = source.reverseGearRatio;
            target.finalDriveRatio = source.finalDriveRatio;
            target.drivetrainEfficiency = source.drivetrainEfficiency;
            target.maxReverseSpeedKmh = source.maxReverseSpeedKmh;
            target.maxSteerAngleDeg = source.maxSteerAngleDeg;
            target.highSpeedSteerAngleDeg = source.highSpeedSteerAngleDeg;
            target.highSpeedSteerThresholdKmh = source.highSpeedSteerThresholdKmh;
            target.steerResponseSpeed = source.steerResponseSpeed;
            target.maxBrakeTorqueNm = source.maxBrakeTorqueNm;
            target.handbrakeRearTorqueNm = source.handbrakeRearTorqueNm;
        }

        private static void DestroyIfExists(string objectName)
        {
            var existing = GameObject.Find(objectName);
            if (existing != null)
            {
                Object.DestroyImmediate(existing);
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
