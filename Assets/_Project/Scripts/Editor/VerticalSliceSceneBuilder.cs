using System.IO;
using Unity.Cinemachine;
using Unity.Cinemachine.TargetTracking;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Builds and wires all Phase 1 Vertical Slice assets: SVG importers, PanelSettings,
    /// VehicleSpecSO assets (2KD Diesel & 2TR Gasolina), URP materials, Hiace H200 prefab,
    /// and the 02_Luanda_VerticalSlice test scene.
    /// </summary>
    public static class VerticalSliceSceneBuilder
    {
        private const string ScenePath = "Assets/_Project/Scenes/02_Luanda_VerticalSlice.unity";
        private const string PrefabPath = "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab";
        private const string PanelSettingsPath = "Assets/_Project/UI/QuadradinhoPanelSettings.asset";
        private const string ThemePath = "Assets/_Project/UI/QuadradinhoTheme.tss";
        private const string HudUxmlPath = "Assets/_Project/UI/HUD/HiaceHUD.uxml";
        private const string InputActionsPath = "Assets/_Project/Input/QuadradinhoControls.inputactions";
        private const string Spec2KdPath = "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2KD_Diesel.asset";
        private const string Spec2TrPath = "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2TR_Petrol.asset";

        [MenuItem("Quadradinho/Build Phase 1 Vertical Slice")]
        public static void BuildAll()
        {
            ConfigureSvgImporters();
            PanelSettings panelSettings = EnsurePanelSettings();
            var spec2Kd = CreateOrUpdate2KdSpec();
            var spec2Tr = CreateOrUpdate2TrSpec();

            MaterialsSet mats = CreateMaterials();
            GameObject prefab = BuildHiacePrefab(spec2Kd, spec2Tr, mats);
            BuildVerticalSliceScene(prefab, panelSettings, mats);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            Debug.Log("[Quadradinho] Phase 1 Vertical Slice built cleanly.");
        }

        private static void ConfigureSvgImporters()
        {
            string iconsFolder = "Assets/_Project/UI/Icons";
            if (!AssetDatabase.IsValidFolder(iconsFolder))
            {
                return;
            }

            string[] files = Directory.GetFiles(iconsFolder, "*.svg", SearchOption.TopDirectoryOnly);
            foreach (string file in files)
            {
                string assetPath = file.Replace("\\", "/");
                AssetImporter importer = AssetImporter.GetAtPath(assetPath);
                if (importer == null)
                {
                    continue;
                }

                var so = new SerializedObject(importer);
                SerializedProperty viewportProp = so.FindProperty("m_ViewportOptions");
                if (viewportProp != null && viewportProp.intValue != 1)
                {
                    viewportProp.intValue = 1; // PreserveViewport
                    so.ApplyModifiedPropertiesWithoutUndo();
                    importer.SaveAndReimport();
                }
            }
        }

        private static PanelSettings EnsurePanelSettings()
        {
            AssetDatabase.ImportAsset(ThemePath, ImportAssetOptions.ForceUpdate);
            var theme = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(ThemePath);

            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            if (panelSettings == null)
            {
                panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panelSettings, PanelSettingsPath);
            }

            panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panelSettings.referenceResolution = new Vector2Int(1920, 1080);
            panelSettings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panelSettings.match = 0.5f;
            panelSettings.themeStyleSheet = theme;
            EditorUtility.SetDirty(panelSettings);
            return panelSettings;
        }

        public static void SyncH200VehicleSpecAssets()
        {
            CreateOrUpdate2KdSpec();
            CreateOrUpdate2TrSpec();
            AssetDatabase.SaveAssets();
        }

        private static VehicleSpecSO CreateOrUpdate2KdSpec()
        {
            VehicleSpecSO spec = LoadOrCreateAsset<VehicleSpecSO>(Spec2KdPath);
            spec.vehicleId = "hiace_h200_2kd";
            spec.displayName = "Toyota Hiace H200 (2KD-FTV Diesel)";
            spec.engineCode = "2KD-FTV 2.5L D-4D";
            spec.tier = VehicleTier.Tier2_Standard;
            spec.purchasePriceKz = 13500000;
            spec.passengerCapacity = 15;
            spec.hasFunctionalAC = false;

            spec.fuelType = FuelType.Diesel;
            spec.urbanConsumptionLitersPer100Km = 11.5f;
            spec.idleConsumptionLitersPerHour = 0.85f;
            spec.acExtraConsumptionLitersPerHour = 0.65f;
            spec.tankCapacityLiters = 70f;

            spec.curbWeightKg = 2130f;
            spec.averagePassengerWeightKg = 75f;
            spec.fullLoadCenterOfMassShift = new Vector3(0f, 0.08f, -0.18f);
            spec.emptyCurbMassKg = 1985f;
            spec.passengerUnitMassKg = 75f;
            spec.centerOfMassOffset = new Vector3(0f, -0.48f, 0.12f);
            spec.antiRollStiffness = 18500f;
            spec.aerodynamicDrag = 0.018f;
            spec.wheelRadiusMeters = 0.345f;

            spec.idleRpm = 750f;
            spec.maxPowerRpm = 3400f;
            spec.redlineRpm = 4400f;
            spec.peakTorqueNm = 300f;
            spec.peakEngineTorqueNm = 300f;
            spec.normalizedTorqueCurve = new AnimationCurve(
                new Keyframe(0.00f, 0.72f),
                new Keyframe(0.18f, 0.96f),
                new Keyframe(0.38f, 1.00f),
                new Keyframe(0.72f, 0.82f),
                new Keyframe(1.00f, 0.52f));
            spec.torqueBySpeedRatio = new AnimationCurve(
                new Keyframe(0.00f, 1.00f),
                new Keyframe(0.20f, 1.02f),
                new Keyframe(0.37f, 0.96f),
                new Keyframe(0.65f, 0.78f),
                new Keyframe(0.90f, 0.56f),
                new Keyframe(1.00f, 0.42f));
            spec.hillAssistFactor = 0.85f;
            spec.forwardGearRatios = new[] { 4.31f, 2.33f, 1.44f, 1.00f, 0.83f };
            spec.reverseGearRatio = 4.22f;
            spec.finalDriveRatio = 4.10f;
            spec.drivetrainEfficiency = 0.86f;
            spec.maxForwardSpeedKmh = 122f;
            spec.maxReverseSpeedKmh = 28f;

            spec.maxSteerAngleDeg = 35f;
            spec.highSpeedSteerAngleDeg = 11f;
            spec.highSpeedSteerThresholdKmh = 85f;
            spec.steerResponseSpeed = 9f;
            spec.maxBrakeTorqueNm = 2800f;
            spec.handbrakeRearTorqueNm = 3600f;

            EditorUtility.SetDirty(spec);
            return spec;
        }

        private static VehicleSpecSO CreateOrUpdate2TrSpec()
        {
            VehicleSpecSO spec = LoadOrCreateAsset<VehicleSpecSO>(Spec2TrPath);
            spec.vehicleId = "hiace_h200_2tr";
            spec.displayName = "Toyota Hiace H200 (2TR-FE Gasolina)";
            spec.engineCode = "2TR-FE 2.7L VVT-i";
            spec.tier = VehicleTier.Tier2_Standard;
            spec.purchasePriceKz = 13500000;
            spec.passengerCapacity = 15;
            spec.hasFunctionalAC = false;

            spec.fuelType = FuelType.Petrol;
            spec.urbanConsumptionLitersPer100Km = 14.5f;
            spec.idleConsumptionLitersPerHour = 1.20f;
            spec.acExtraConsumptionLitersPerHour = 0.70f;
            spec.tankCapacityLiters = 70f;

            spec.curbWeightKg = 2065f;
            spec.averagePassengerWeightKg = 75f;
            spec.fullLoadCenterOfMassShift = new Vector3(0f, 0.08f, -0.18f);
            spec.emptyCurbMassKg = 1920f;
            spec.passengerUnitMassKg = 75f;
            spec.centerOfMassOffset = new Vector3(0f, -0.48f, 0.12f);
            spec.antiRollStiffness = 18500f;
            spec.aerodynamicDrag = 0.018f;
            spec.wheelRadiusMeters = 0.345f;

            spec.idleRpm = 750f;
            spec.maxPowerRpm = 4800f;
            spec.redlineRpm = 5600f;
            spec.peakTorqueNm = 246f;
            spec.peakEngineTorqueNm = 246f;
            spec.normalizedTorqueCurve = new AnimationCurve(
                new Keyframe(0.00f, 0.48f),
                new Keyframe(0.30f, 0.74f),
                new Keyframe(0.62f, 1.00f),
                new Keyframe(0.86f, 0.95f),
                new Keyframe(1.00f, 0.78f));
            spec.torqueBySpeedRatio = new AnimationCurve(
                new Keyframe(0.00f, 0.78f),
                new Keyframe(0.15f, 0.85f),
                new Keyframe(0.35f, 0.94f),
                new Keyframe(0.60f, 1.00f),
                new Keyframe(0.85f, 0.95f),
                new Keyframe(1.00f, 0.82f));
            spec.hillAssistFactor = 0.62f;
            spec.forwardGearRatios = new[] { 4.31f, 2.33f, 1.44f, 1.00f, 0.83f };
            spec.reverseGearRatio = 4.22f;
            spec.finalDriveRatio = 4.30f;
            spec.drivetrainEfficiency = 0.87f;
            spec.maxForwardSpeedKmh = 132f;
            spec.maxReverseSpeedKmh = 30f;

            spec.maxSteerAngleDeg = 35f;
            spec.highSpeedSteerAngleDeg = 12f;
            spec.highSpeedSteerThresholdKmh = 85f;
            spec.steerResponseSpeed = 9.5f;
            spec.maxBrakeTorqueNm = 2800f;
            spec.handbrakeRearTorqueNm = 3600f;

            EditorUtility.SetDirty(spec);
            return spec;
        }

        private struct MaterialsSet
        {
            public Material BodyWhite;
            public Material CandongueiroBlue;
            public Material DarkTrim;
            public Material Glass;
            public Material Headlight;
            public Material Taillight;
            public Material Asphalt;
            public Material LaneLine;
            public Material Curb;
            public Material Ground;
        }

        private static MaterialsSet CreateMaterials()
        {
            return new MaterialsSet
            {
                BodyWhite = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_BodyWhite.mat", new Color(0.95f, 0.96f, 0.98f), 0.1f, 0.65f),
                CandongueiroBlue = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_CandongueiroBlue.mat", new Color(0.055f, 0.42f, 0.66f), 0.15f, 0.6f),
                DarkTrim = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_DarkTrim.mat", new Color(0.11f, 0.13f, 0.16f), 0.05f, 0.35f),
                Glass = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_Glass.mat", new Color(0.13f, 0.21f, 0.29f), 0.2f, 0.88f),
                Headlight = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_Headlight.mat", new Color(1.0f, 0.95f, 0.80f), 0f, 0.9f, emission: new Color(1.4f, 1.3f, 1.0f)),
                Taillight = CreateUrpMaterial("Assets/_Project/Materials/Mat_Hiace_Taillight.mat", new Color(0.75f, 0.09f, 0.09f), 0f, 0.7f, emission: new Color(0.9f, 0.1f, 0.1f)),
                Asphalt = CreateUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Asphalt.mat", new Color(0.17f, 0.19f, 0.22f), 0f, 0.22f),
                LaneLine = CreateUrpMaterial("Assets/_Project/Materials/Mat_Luanda_LaneLine.mat", new Color(0.90f, 0.92f, 0.93f), 0f, 0.25f),
                Curb = CreateUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Curb.mat", new Color(0.722f, 0.722f, 0.722f), 0f, 0.25f),
                Ground = CreateUrpMaterial("Assets/_Project/Materials/Mat_Luanda_Ground.mat", new Color(0.431f, 0.416f, 0.388f), 0f, 0.16f)
            };
        }

        private static Material CreateUrpMaterial(
            string path,
            Color baseColor,
            float metallic,
            float smoothness,
            Color? emission = null)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != urpLit)
            {
                mat.shader = urpLit;
            }

            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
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

        private static GameObject BuildHiacePrefab(VehicleSpecSO spec2Kd, VehicleSpecSO spec2Tr, MaterialsSet mats)
        {
            var root = new GameObject("ToyotaHiaceH200");

            var rb = root.AddComponent<Rigidbody>();
            rb.mass = spec2Kd.ComputeTotalMassKg(8);
            rb.linearDamping = 0.04f;
            rb.angularDamping = 0.35f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

            var inputReader = root.AddComponent<HiaceInputReader>();
            var actionsAsset = AssetDatabase.LoadAssetAtPath<InputActionAsset>(InputActionsPath);
            var readerSo = new SerializedObject(inputReader);
            readerSo.FindProperty("inputActions").objectReferenceValue = actionsAsset;
            readerSo.ApplyModifiedPropertiesWithoutUndo();

            var fuelSystem = root.AddComponent<HiaceFuelSystem>();
            var fuelSo = new SerializedObject(fuelSystem);
            fuelSo.FindProperty("activeSpec").objectReferenceValue = spec2Kd;
            var specsArrayProp = fuelSo.FindProperty("availableSpecs");
            specsArrayProp.arraySize = 2;
            specsArrayProp.GetArrayElementAtIndex(0).objectReferenceValue = spec2Kd;
            specsArrayProp.GetArrayElementAtIndex(1).objectReferenceValue = spec2Tr;
            fuelSo.FindProperty("passengerCount").intValue = 8;
            fuelSo.ApplyModifiedPropertiesWithoutUndo();

            var wheelController = root.AddComponent<HiaceWheelController>();
            root.AddComponent<HiaceCameraController>();
            root.AddComponent<VehicleQualityComponent>();
            root.AddComponent<AIConductorBehavior>();
            var aiDriver = root.AddComponent<AIDriverController>();
            var aiSo = new SerializedObject(aiDriver);
            aiSo.FindProperty("aiEnabled").boolValue = false;
            aiSo.ApplyModifiedPropertiesWithoutUndo();
            root.AddComponent<HiaceAudioController>();

            // Colliders
            var collidersRoot = CreateChild(root.transform, "BodyColliders");
            var lowerColliderGo = CreateChild(collidersRoot.transform, "LowerHullCollider", new Vector3(0f, 0.72f, 0f));
            var lowerBox = lowerColliderGo.AddComponent<BoxCollider>();
            lowerBox.size = new Vector3(1.82f, 0.70f, 4.72f);

            var upperColliderGo = CreateChild(collidersRoot.transform, "UpperCabinCollider", new Vector3(0f, 1.48f, -0.18f));
            var upperBox = upperColliderGo.AddComponent<BoxCollider>();
            upperBox.size = new Vector3(1.76f, 0.88f, 4.24f);

            // Visuals (Candongueiro Azul & Branco)
            var visualsRoot = CreateChild(root.transform, "Visuals");
            CreatePrimitivePart(visualsRoot.transform, "LowerBodyBlue", PrimitiveType.Cube,
                new Vector3(0f, 0.72f, 0f), new Vector3(1.86f, 0.66f, 4.78f), Vector3.zero, mats.CandongueiroBlue);
            CreatePrimitivePart(visualsRoot.transform, "UpperCabinWhite", PrimitiveType.Cube,
                new Vector3(0f, 1.46f, -0.22f), new Vector3(1.82f, 0.86f, 4.28f), Vector3.zero, mats.BodyWhite);
            CreatePrimitivePart(visualsRoot.transform, "HighRoofCapWhite", PrimitiveType.Cube,
                new Vector3(0f, 1.97f, -0.28f), new Vector3(1.70f, 0.18f, 4.02f), Vector3.zero, mats.BodyWhite);
            CreatePrimitivePart(visualsRoot.transform, "FrontWindshield", PrimitiveType.Cube,
                new Vector3(0f, 1.44f, 1.98f), new Vector3(1.66f, 0.68f, 0.12f), new Vector3(-16f, 0f, 0f), mats.Glass);
            CreatePrimitivePart(visualsRoot.transform, "SideWindowsLeft", PrimitiveType.Cube,
                new Vector3(-0.92f, 1.47f, -0.26f), new Vector3(0.03f, 0.56f, 3.62f), Vector3.zero, mats.Glass);
            CreatePrimitivePart(visualsRoot.transform, "SideWindowsRight", PrimitiveType.Cube,
                new Vector3(0.92f, 1.47f, -0.26f), new Vector3(0.03f, 0.56f, 3.62f), Vector3.zero, mats.Glass);
            CreatePrimitivePart(visualsRoot.transform, "RearWindow", PrimitiveType.Cube,
                new Vector3(0f, 1.48f, -2.37f), new Vector3(1.48f, 0.54f, 0.04f), Vector3.zero, mats.Glass);
            CreatePrimitivePart(visualsRoot.transform, "FrontBumper", PrimitiveType.Cube,
                new Vector3(0f, 0.44f, 2.38f), new Vector3(1.88f, 0.28f, 0.20f), Vector3.zero, mats.DarkTrim);
            CreatePrimitivePart(visualsRoot.transform, "RearBumper", PrimitiveType.Cube,
                new Vector3(0f, 0.44f, -2.38f), new Vector3(1.88f, 0.24f, 0.16f), Vector3.zero, mats.DarkTrim);
            CreatePrimitivePart(visualsRoot.transform, "FrontGrille", PrimitiveType.Cube,
                new Vector3(0f, 0.80f, 2.39f), new Vector3(1.06f, 0.24f, 0.05f), Vector3.zero, mats.DarkTrim);
            CreatePrimitivePart(visualsRoot.transform, "HeadlightLeft", PrimitiveType.Cube,
                new Vector3(-0.70f, 0.82f, 2.39f), new Vector3(0.32f, 0.18f, 0.06f), Vector3.zero, mats.Headlight);
            CreatePrimitivePart(visualsRoot.transform, "HeadlightRight", PrimitiveType.Cube,
                new Vector3(0.70f, 0.82f, 2.39f), new Vector3(0.32f, 0.18f, 0.06f), Vector3.zero, mats.Headlight);
            CreatePrimitivePart(visualsRoot.transform, "TaillightLeft", PrimitiveType.Cube,
                new Vector3(-0.80f, 0.84f, -2.39f), new Vector3(0.22f, 0.34f, 0.06f), Vector3.zero, mats.Taillight);
            CreatePrimitivePart(visualsRoot.transform, "TaillightRight", PrimitiveType.Cube,
                new Vector3(0.80f, 0.84f, -2.39f), new Vector3(0.22f, 0.34f, 0.06f), Vector3.zero, mats.Taillight);
            CreatePrimitivePart(visualsRoot.transform, "TaxiRouteSign", PrimitiveType.Cube,
                new Vector3(0f, 2.13f, 1.25f), new Vector3(0.96f, 0.16f, 0.22f), Vector3.zero, mats.CandongueiroBlue);

            // Camera anchors
            CreateChild(root.transform, "CabinCameraAnchor", new Vector3(-0.42f, 1.50f, 1.28f));
            CreateChild(root.transform, "LookAtTarget", new Vector3(0f, 1.15f, 0.70f));

            // Wheels
            var wheelCollidersRoot = CreateChild(root.transform, "WheelColliders");
            var wheelMeshesRoot = CreateChild(root.transform, "WheelMeshes");

            WheelCollider flCol = CreateWheelCollider(wheelCollidersRoot.transform, "FL_Wheel", new Vector3(-0.82f, 0.42f, 1.42f), spec2Kd.wheelRadiusMeters);
            WheelCollider frCol = CreateWheelCollider(wheelCollidersRoot.transform, "FR_Wheel", new Vector3(0.82f, 0.42f, 1.42f), spec2Kd.wheelRadiusMeters);
            WheelCollider rlCol = CreateWheelCollider(wheelCollidersRoot.transform, "RL_Wheel", new Vector3(-0.82f, 0.42f, -1.36f), spec2Kd.wheelRadiusMeters);
            WheelCollider rrCol = CreateWheelCollider(wheelCollidersRoot.transform, "RR_Wheel", new Vector3(0.82f, 0.42f, -1.36f), spec2Kd.wheelRadiusMeters);

            Transform flMesh = CreateWheelVisual(wheelMeshesRoot.transform, "FL_Mesh", new Vector3(-0.82f, 0.35f, 1.42f), mats.DarkTrim, mats.BodyWhite);
            Transform frMesh = CreateWheelVisual(wheelMeshesRoot.transform, "FR_Mesh", new Vector3(0.82f, 0.35f, 1.42f), mats.DarkTrim, mats.BodyWhite);
            Transform rlMesh = CreateWheelVisual(wheelMeshesRoot.transform, "RL_Mesh", new Vector3(-0.82f, 0.35f, -1.36f), mats.DarkTrim, mats.BodyWhite);
            Transform rrMesh = CreateWheelVisual(wheelMeshesRoot.transform, "RR_Mesh", new Vector3(0.82f, 0.35f, -1.36f), mats.DarkTrim, mats.BodyWhite);

            wheelController.AssignWheels(flCol, frCol, rlCol, rrCol, flMesh, frMesh, rlMesh, rrMesh);
            var wcSo = new SerializedObject(wheelController);
            wcSo.FindProperty("inputReader").objectReferenceValue = inputReader;
            wcSo.FindProperty("fuelSystem").objectReferenceValue = fuelSystem;
            wcSo.ApplyModifiedPropertiesWithoutUndo();

            GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Object.DestroyImmediate(root);
            return savedPrefab;
        }

        private static WheelCollider CreateWheelCollider(Transform parent, string name, Vector3 localPos, float radius)
        {
            var go = CreateChild(parent, name, localPos);
            var wc = go.AddComponent<WheelCollider>();
            wc.mass = 28f;
            wc.radius = radius;
            wc.wheelDampingRate = 0.25f;
            wc.suspensionDistance = 0.20f;
            wc.forceAppPointDistance = 0.05f;
            wc.center = Vector3.zero;
            wc.suspensionSpring = new JointSpring
            {
                spring = 36000f,
                damper = 4600f,
                targetPosition = 0.45f
            };
            wc.forwardFriction = new WheelFrictionCurve
            {
                extremumSlip = 0.35f,
                extremumValue = 1.15f,
                asymptoteSlip = 0.80f,
                asymptoteValue = 0.85f,
                stiffness = 1.25f
            };
            wc.sidewaysFriction = new WheelFrictionCurve
            {
                extremumSlip = 0.22f,
                extremumValue = 1.10f,
                asymptoteSlip = 0.55f,
                asymptoteValue = 0.80f,
                stiffness = 1.35f
            };
            return wc;
        }

        private static Transform CreateWheelVisual(Transform parent, string name, Vector3 localPos, Material tireMat, Material rimMat)
        {
            var pivot = CreateChild(parent, name, localPos);
            var tire = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            tire.name = "Tire";
            Object.DestroyImmediate(tire.GetComponent<Collider>());
            tire.transform.SetParent(pivot.transform, false);
            tire.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            tire.transform.localScale = new Vector3(0.69f, 0.11f, 0.69f);
            var tireRenderer = tire.GetComponent<Renderer>();
            tireRenderer.sharedMaterial = tireMat;
            tireRenderer.allowOcclusionWhenDynamic = false;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rim.name = "Rim";
            Object.DestroyImmediate(rim.GetComponent<Collider>());
            rim.transform.SetParent(pivot.transform, false);
            rim.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            rim.transform.localScale = new Vector3(0.42f, 0.115f, 0.42f);
            var rimRenderer = rim.GetComponent<Renderer>();
            rimRenderer.sharedMaterial = rimMat;
            rimRenderer.allowOcclusionWhenDynamic = false;

            return pivot.transform;
        }

        private static void BuildVerticalSliceScene(GameObject hiacePrefab, PanelSettings panelSettings, MaterialsSet mats)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Lighting
            var lightGo = new GameObject("Luanda Sun");
            var dirLight = lightGo.AddComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.color = new Color(1f, 0.95f, 0.86f);
            dirLight.intensity = 1.35f;
            dirLight.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(48f, -32f, 0f);

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.58f, 0.72f, 0.88f);
            RenderSettings.ambientEquatorColor = new Color(0.68f, 0.62f, 0.54f);
            RenderSettings.ambientGroundColor = new Color(0.32f, 0.27f, 0.22f);

            // Circuito Central Test Track
            BuildLuandaTestTrack(mats);

            // Clock
            var clockGo = new GameObject("LuandaGameClock");
            var gameClock = clockGo.AddComponent<LuandaGameClock>();

            // Hiace H200 Instance
            var hiace = (GameObject)PrefabUtility.InstantiatePrefab(hiacePrefab);
            hiace.transform.position = new Vector3(0f, 0.10f, -65f);
            hiace.transform.rotation = Quaternion.identity;

            var wheelCtrl = hiace.GetComponent<HiaceWheelController>();
            var fuelSys = hiace.GetComponent<HiaceFuelSystem>();
            var inputReader = hiace.GetComponent<HiaceInputReader>();
            var camCtrl = hiace.GetComponent<HiaceCameraController>();
            Transform lookTarget = hiace.transform.Find("LookAtTarget");
            Transform cabinAnchor = hiace.transform.Find("CabinCameraAnchor");

            // Main Camera + CinemachineBrain
            var mainCamGo = new GameObject("Main Camera");
            mainCamGo.tag = "MainCamera";
            var cam = mainCamGo.AddComponent<Camera>();
            cam.fieldOfView = 62f;
            cam.nearClipPlane = 0.15f;
            cam.farClipPlane = 600f;
            var urpCamData = mainCamGo.AddComponent<UniversalAdditionalCameraData>();
            urpCamData.renderPostProcessing = true;
            mainCamGo.AddComponent<CinemachineBrain>();
            mainCamGo.AddComponent<AudioListener>();
            mainCamGo.transform.position = new Vector3(0f, 3.0f, -72f);

            // CM Exterior Chase
            var cmExtGo = new GameObject("CM_Hiace_Exterior");
            var cmExt = cmExtGo.AddComponent<CinemachineCamera>();
            cmExt.Target = new CameraTarget { TrackingTarget = hiace.transform, LookAtTarget = lookTarget, CustomLookAtTarget = true };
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
            cmCabin.Target = new CameraTarget { TrackingTarget = cabinAnchor, LookAtTarget = cabinAnchor, CustomLookAtTarget = false };
            cmCabin.Lens.FieldOfView = 68f;
            cmCabin.Lens.NearClipPlane = 0.1f;
            cmCabinGo.AddComponent<CinemachineHardLockToTarget>();
            cmCabinGo.AddComponent<CinemachineRotateWithFollowTarget>();

            camCtrl.Configure(inputReader, cmExt, cmCabin);

            // UI Toolkit HUD with PanelRenderer (m_PanelSettings & sourceAsset via SerializedObject)
            var hudGo = new GameObject("HiaceHUD");
            var panelRenderer = hudGo.AddComponent<PanelRenderer>();
            var hudUxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(HudUxmlPath);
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
            hudSo.FindProperty("audioController").objectReferenceValue = hiace.GetComponent<HiaceAudioController>();
            hudSo.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        private static void BuildLuandaTestTrack(MaterialsSet mats)
        {
            var envRoot = new GameObject("CircuitoCentral_Track");

            CreateStaticBox(envRoot.transform, "TerrainBase", new Vector3(0f, -0.5f, 0f), new Vector3(360f, 1f, 360f), mats.Ground, withCollider: true);
            CreateStaticBox(envRoot.transform, "MainAvenue_Asphalt", new Vector3(0f, 0.01f, 0f), new Vector3(16f, 0.04f, 220f), mats.Asphalt, withCollider: true);
            CreateStaticBox(envRoot.transform, "CrossRoad_North_Asphalt", new Vector3(35f, 0.01f, 102f), new Vector3(86f, 0.04f, 16f), mats.Asphalt, withCollider: true);
            CreateStaticBox(envRoot.transform, "CrossRoad_South_Asphalt", new Vector3(35f, 0.01f, -102f), new Vector3(86f, 0.04f, 16f), mats.Asphalt, withCollider: true);
            CreateStaticBox(envRoot.transform, "EastReturn_Asphalt", new Vector3(70f, 0.01f, 0f), new Vector3(16f, 0.04f, 220f), mats.Asphalt, withCollider: true);

            // Lane dashes along Mutamba <-> Congolenses main avenue
            for (int z = -96; z <= 96; z += 12)
            {
                CreateStaticBox(envRoot.transform, $"LaneDash_{z}", new Vector3(0f, 0.035f, z), new Vector3(0.28f, 0.01f, 5f), mats.LaneLine, withCollider: false);
            }

            // Road curbs & terminal markers
            CreateStaticBox(envRoot.transform, "WestCurb", new Vector3(-8.4f, 0.14f, 0f), new Vector3(0.8f, 0.28f, 220f), mats.Curb, withCollider: true);
            CreateStaticBox(envRoot.transform, "EastOuterCurb", new Vector3(78.4f, 0.14f, 0f), new Vector3(0.8f, 0.28f, 220f), mats.Curb, withCollider: true);

            // Terminal Mutamba (Start) & Terminal Congolenses (North) visual gantries
            CreateTerminalMarker(envRoot.transform, "Terminal_Mutamba_Bay", new Vector3(-6.5f, 0f, -65f), mats.CandongueiroBlue, mats.BodyWhite);
            CreateTerminalMarker(envRoot.transform, "Terminal_Congolenses_Bay", new Vector3(-6.5f, 0f, 75f), mats.CandongueiroBlue, mats.BodyWhite);
        }

        private static void CreateTerminalMarker(Transform parent, string name, Vector3 pos, Material blueMat, Material whiteMat)
        {
            var bay = CreateChild(parent, name, pos);
            CreateStaticBox(bay.transform, "PillarFront", new Vector3(0f, 1.8f, 4f), new Vector3(0.35f, 3.6f, 0.35f), blueMat, true);
            CreateStaticBox(bay.transform, "PillarBack", new Vector3(0f, 1.8f, -4f), new Vector3(0.35f, 3.6f, 0.35f), blueMat, true);
            CreateStaticBox(bay.transform, "ShelterRoof", new Vector3(1.2f, 3.65f, 0f), new Vector3(3.2f, 0.25f, 8.8f), whiteMat, true);
        }

        private static GameObject CreateChild(Transform parent, string name, Vector3 localPos = default)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            return go;
        }

        private static void CreatePrimitivePart(
            Transform parent,
            string name,
            PrimitiveType type,
            Vector3 localPos,
            Vector3 localScale,
            Vector3 localEuler,
            Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(localEuler);
            go.transform.localScale = localScale;
            var meshRenderer = go.GetComponent<Renderer>();
            meshRenderer.sharedMaterial = mat;
            meshRenderer.allowOcclusionWhenDynamic = false;
        }

        private static void CreateStaticBox(
            Transform parent,
            string name,
            Vector3 localPos,
            Vector3 size,
            Material mat,
            bool withCollider)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            if (!withCollider)
            {
                Object.DestroyImmediate(go.GetComponent<Collider>());
            }
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = size;
            go.isStatic = true;
            var meshRenderer = go.GetComponent<Renderer>();
            meshRenderer.sharedMaterial = mat;
            meshRenderer.allowOcclusionWhenDynamic = false;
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
