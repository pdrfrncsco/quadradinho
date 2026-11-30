using System.Collections;
using System.IO;
using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class Phase2IntegrationAndUITests : RuntimeUITestFixture
    {
        [UnityTest]
        public IEnumerator GarageUI_MarketPurchaseCrewTabsAndSafeArea_WorkCleanly()
        {
#if UNITY_EDITOR
            var vehicleCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(
                "Assets/_Project/Data/Vehicles/VehicleCatalog.asset");
            var crewCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CrewCatalogSO>(
                "Assets/_Project/Data/Crew/CrewCatalog.asset");
            var panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            var garageUxml = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/Garage/GarageManagement.uxml");
#else
            VehicleCatalogSO vehicleCatalog = null;
            CrewCatalogSO crewCatalog = null;
            PanelSettings panelSettings = null;
            VisualTreeAsset garageUxml = null;
#endif
            Assert.That(vehicleCatalog, Is.Not.Null, "VehicleCatalog.asset missing — run Phase 2 builder");
            Assert.That(crewCatalog, Is.Not.Null, "CrewCatalog.asset missing — run Phase 2 builder");
            Assert.That(garageUxml, Is.Not.Null, "GarageManagement.uxml missing");

            CompanyFleetSession.ResetForNewCampaign(vehicleCatalog, crewCatalog, 18_500_000m);

            var cam = new GameObject("GarageTestCamera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.05f, 0.08f, 0.12f);

            var go = new GameObject("GarageUIHost");
            go.SetActive(false);
            var panel = go.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = garageUxml;
            var controller = go.AddComponent<GarageManagementController>();
            controller.ConfigureCatalogs(vehicleCatalog, crewCatalog);
            go.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            simulate.FrameUpdate();

            Assert.That(rootVisualElement.Q<Button>("driveCorridorBtn"), Is.Not.Null);
            Assert.That(rootVisualElement.Q<Label>("balanceLabel").text, Does.Contain("18"));

            // Switch to Market tab and purchase Nissan Urvan (7,500,000 Kz)
            simulate.Click(rootVisualElement.Q<Button>("tabMarketBtn"));
            simulate.FrameUpdate();
            Assert.That(controller.ActiveTab, Is.EqualTo(GarageManagementController.GarageTab.Market));

            Button buyUrvanBtn = rootVisualElement.Q<Button>(className: "action-btn");
            Assert.That(buyUrvanBtn, Is.Not.Null);
            simulate.Click(buyUrvanBtn);
            simulate.FrameUpdate();

            Assert.That(CompanyFleetSession.Garage.Fleet.Count, Is.EqualTo(2));
            Assert.That(CompanyFleetSession.Garage.CompanyBalanceKz, Is.EqualTo(11_000_000m));

            // Visit Workshop, Crew, and Compliance tabs + Notch Safe-Area
            simulate.Click(rootVisualElement.Q<Button>("tabWorkshopBtn"));
            simulate.FrameUpdate();
            simulate.Click(rootVisualElement.Q<Button>("tabCrewBtn"));
            simulate.FrameUpdate();
            simulate.Click(rootVisualElement.Q<Button>("tabComplianceBtn"));
            simulate.FrameUpdate();
            controller.SetSimulatedSafeArea(new Rect(90f, 32f, Screen.width - 140f, Screen.height - 32f));
            simulate.Click(rootVisualElement.Q<Button>("tabFleetBtn"));

            for (int f = 0; f < 4; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            VisualElement detailPane = rootVisualElement.Q("detailPane");
            Assert.That(detailPane.layout.width > 100f && detailPane.layout.height > 100f, Is.True);

            Directory.CreateDirectory("Temp/UIStates");
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes("Temp/UIStates/garage-phase2.png", shot.EncodeToPNG());
            Object.Destroy(shot);

            Object.Destroy(go);
            Object.Destroy(cam.gameObject);
        }

        [UnityTest]
        public IEnumerator HiaceHUD_CloseDayButton_OpensClosureModalWithBreakdown()
        {
#if UNITY_EDITOR
            var panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            var hudUxml = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/HUD/HiaceHUD.uxml");
            var spec2Kd = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2KD_Diesel.asset");
#else
            PanelSettings panelSettings = null;
            VisualTreeAsset hudUxml = null;
            VehicleSpecSO spec2Kd = null;
#endif
            var cam = new GameObject("TestHudCam").AddComponent<Camera>();
            var vehicleGo = new GameObject("TestVehicle");
            var fuel = vehicleGo.AddComponent<HiaceFuelSystem>();
            fuel.ConfigureSpecs(spec2Kd, new[] { spec2Kd });
            fuel.SetPassengerCount(0);
            var qual = vehicleGo.AddComponent<VehicleQualityComponent>();
            var cond = vehicleGo.AddComponent<AIConductorBehavior>();

            cond.BoardPassengers(12, 300m, false);
            cond.DisembarkPassengers(12, countsAsCompletedTrip: true);
            cond.BoardPassengers(15, 300m, false);
            cond.DisembarkPassengers(15, countsAsCompletedTrip: true);

            var uiGo = new GameObject("HiaceHUD");
            uiGo.SetActive(false);
            var panel = uiGo.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = hudUxml;
            var hud = uiGo.AddComponent<HiaceHUDController>();
            hud.BindVehicle(null, fuel, null, null, null, cond, qual, null);
            uiGo.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            simulate.FrameUpdate();

            var modal = rootVisualElement.Q<VisualElement>("closureModal");
            Assert.That(modal.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

            simulate.Click(rootVisualElement.Q<Button>("closeDayButton"));
            simulate.FrameUpdate();

            Assert.That(modal.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            string modalBody = rootVisualElement.Q<Label>("closureModalBody").text;
            Assert.That(modalBody, Does.Contain("27 passageiros"));
            Assert.That(modalBody, Does.Match(@"8[.,\s\u00A0]?100"));

            Object.Destroy(uiGo);
            Object.Destroy(vehicleGo);
            Object.Destroy(cam.gameObject);
        }

        [UnityTest]
        public IEnumerator StopZone_CompetingVehicles_BoardsHighQualityAcVehicleFirst()
        {
#if UNITY_EDITOR
            var stopSpec = UnityEditor.AssetDatabase.LoadAssetAtPath<BusStopSO>(
                "Assets/_Project/Data/World/BusStop_Congolenses.asset");
            var specUrvan = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_NissanUrvan_Entry.asset");
            var specH1 = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_HyundaiH1_Comfort.asset");
#else
            BusStopSO stopSpec = null;
            VehicleSpecSO specUrvan = null;
            VehicleSpecSO specH1 = null;
#endif
            Assert.That(stopSpec, Is.Not.Null);
            Assert.That(specUrvan, Is.Not.Null);
            Assert.That(specH1, Is.Not.Null);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);

            var stopGo = new GameObject("CongolensesStop");
            stopGo.transform.position = Vector3.zero;
            var box = stopGo.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(16f, 4f, 20f);
            var spawner = stopGo.AddComponent<PassengerSpawner>();
            spawner.Configure(stopSpec, null, stopGo.transform, 101);
            var zone = stopGo.AddComponent<StopZoneController>();
            zone.Configure(stopSpec, spawner);

            GameObject lowTaxi = CreateDummyStopVehicle("LowUrvan", new Vector3(-2f, 0.5f, 0f), specUrvan, 30, 0, 25, 30, 30);
            GameObject highTaxi = CreateDummyStopVehicle("HighH1", new Vector3(2f, 0.5f, 0f), specH1, 95, 95, 95, 95, 95);

            // Advance physics + trigger dwell cleanly
            float elapsed = 0f;
            while (elapsed < 0.9f)
            {
                yield return new WaitForFixedUpdate();
                elapsed += Time.fixedDeltaTime;
            }

            var highCond = highTaxi.GetComponent<AIConductorBehavior>();
            var lowCond = lowTaxi.GetComponent<AIConductorBehavior>();
            Assert.That(highCond.DailyPassengersCarried, Is.GreaterThan(lowCond.DailyPassengersCarried));
            Assert.That(highCond.DailyGrossCollectedKz, Is.GreaterThan(0m));

            Object.Destroy(highTaxi);
            Object.Destroy(lowTaxi);
            Object.Destroy(stopGo);
            Object.Destroy(floor);
        }

        private static GameObject CreateDummyStopVehicle(
            string name, Vector3 pos, VehicleSpecSO spec,
            int mech, int ac, int clean, int paint, int rep)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1.8f, 1.5f, 4.5f);

            var fuel = go.AddComponent<HiaceFuelSystem>();
            fuel.ConfigureSpecs(spec, new[] { spec });
            fuel.SetPassengerCount(0);
            if (spec.hasFunctionalAC) fuel.ToggleAc();

            var qual = go.AddComponent<VehicleQualityComponent>();
            qual.ConfigureAsRival(name, name + "_comp", name, mech, ac, clean, paint, rep);

            go.AddComponent<AIConductorBehavior>();
            return go;
        }
    }
}
