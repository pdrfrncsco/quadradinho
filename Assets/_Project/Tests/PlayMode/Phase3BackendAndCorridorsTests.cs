using System.Collections;
using System.IO;
using NUnit.Framework;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.Networking;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class Phase3BackendAndCorridorsTests : RuntimeUITestFixture
    {
        [UnityTest]
        public IEnumerator GaragePhase3Tabs_CorridorSelectionAndLeagueSync_WorkAndCaptureScreenshots()
        {
#if UNITY_EDITOR
            var vehicleCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(
                "Assets/_Project/Data/Vehicles/VehicleCatalog.asset");
            var crewCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CrewCatalogSO>(
                "Assets/_Project/Data/Crew/CrewCatalog.asset");
            var corridorCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CorridorCatalogSO>(
                "Assets/_Project/Data/Corridors/CorridorCatalog.asset");
            var panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            var garageUxml = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/Garage/GarageManagement.uxml");
#else
            VehicleCatalogSO vehicleCatalog = null;
            CrewCatalogSO crewCatalog = null;
            CorridorCatalogSO corridorCatalog = null;
            PanelSettings panelSettings = null;
            VisualTreeAsset garageUxml = null;
#endif
            Assert.That(vehicleCatalog, Is.Not.Null, "VehicleCatalog.asset missing");
            Assert.That(crewCatalog, Is.Not.Null, "CrewCatalog.asset missing");
            Assert.That(corridorCatalog, Is.Not.Null, "CorridorCatalog.asset missing — run Phase3 builder");
            Assert.That(corridorCatalog.corridors.Length, Is.EqualTo(6));
            Assert.That(garageUxml, Is.Not.Null);

            CompanyFleetSession.ResetForNewCampaign(vehicleCatalog, crewCatalog, 18_500_000m);
            CompanyFleetSession.RegisterBackendGateway(new UgsCloudEconomyGateway());

            var cam = new GameObject("Phase3GarageCam").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.05f, 0.08f, 0.12f);

            var go = new GameObject("GaragePhase3Host");
            go.SetActive(false);
            var panel = go.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = garageUxml;
            var controller = go.AddComponent<GarageManagementController>();
            controller.ConfigureCatalogs(vehicleCatalog, crewCatalog, corridorCatalog);
            go.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            simulate.FrameUpdate();

            // 1. Switch to Corridors & Market tab
            simulate.Click(rootVisualElement.Q<Button>("tabCorridorsBtn"));
            simulate.FrameUpdate();
            Assert.That(controller.ActiveTab, Is.EqualTo(GarageManagementController.GarageTab.Corridors));

            // Verify all 6 corridor buttons exist
            CorridorDefinition[] defs = MarketSimulationEngine.GetAllCorridors();
            for (int i = 0; i < defs.Length; i++)
            {
                Assert.That(rootVisualElement.Q<Button>($"corridorBtn_{defs[i].Key}"), Is.Not.Null,
                    $"Missing button for corridor {defs[i].Key}");
            }

            // Select Aggressive closure, Short-Route policy, and Turno Pós-18h corridor (scrolling into viewport first)
            simulate.Click(rootVisualElement.Q<Button>("closureBtn_Aggressive"));
            simulate.FrameUpdate();
            simulate.Click(rootVisualElement.Q<Button>("shortPolicyBtn_Short"));
            simulate.FrameUpdate();

            Button pos18Btn = rootVisualElement.Q<Button>("corridorBtn_06_Turno_Pos18h");
            Assert.That(pos18Btn, Is.Not.Null);
            rootVisualElement.Q<ScrollView>("tabContentScroll").ScrollTo(pos18Btn);
            for (int f = 0; f < 2; f++) simulate.FrameUpdate();
            simulate.Click(pos18Btn);
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            Assert.That(CompanyFleetSession.ActiveClosureLevel, Is.EqualTo(ClosureLevel.Aggressive));
            Assert.That(CompanyFleetSession.ActiveShortRoutePolicy, Is.EqualTo(ShortRoutePolicy.ToleratedShortening));
            Assert.That(CompanyFleetSession.SelectedCorridor, Is.EqualTo(LuandaCorridorId.TurnoPos18h));
            Assert.That(rootVisualElement.Q<Button>("driveCorridorBtn").text, Does.Contain("Pós-18h00"));

            Directory.CreateDirectory("Temp/UIStates");
            Texture2D corridorsShot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes("Temp/UIStates/garage-corridors-phase3.png", corridorsShot.EncodeToPNG());
            Object.Destroy(corridorsShot);

            // 2. Switch to Luanda League tab & click Sync
            simulate.Click(rootVisualElement.Q<Button>("tabLeagueBtn"));
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            Assert.That(controller.ActiveTab, Is.EqualTo(GarageManagementController.GarageTab.League));

            Button syncBtn = rootVisualElement.Q<Button>("syncUgsBtn");
            Assert.That(syncBtn, Is.Not.Null);
            simulate.Click(syncBtn);
            yield return new WaitForSeconds(0.15f);
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            Assert.That(CompanyFleetSession.League.TotalCompanies, Is.GreaterThanOrEqualTo(60));
            Texture2D leagueShot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes("Temp/UIStates/garage-league-phase3.png", leagueShot.EncodeToPNG());
            Object.Destroy(leagueShot);

            Object.Destroy(go);
            Object.Destroy(cam.gameObject);
        }

        [UnityTest]
        public IEnumerator BoardingResolver_CorridorSwitchAndIrdpFuelShock_AdaptsWorldClockStopsFuelAndClosesDay()
        {
#if UNITY_EDITOR
            var vehicleCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(
                "Assets/_Project/Data/Vehicles/VehicleCatalog.asset");
            var crewCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CrewCatalogSO>(
                "Assets/_Project/Data/Crew/CrewCatalog.asset");
            var corridorCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CorridorCatalogSO>(
                "Assets/_Project/Data/Corridors/CorridorCatalog.asset");
            var stopSpec = UnityEditor.AssetDatabase.LoadAssetAtPath<BusStopSO>(
                "Assets/_Project/Data/World/BusStop_Mutamba.asset");
            var spec2Kd = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2KD_Diesel.asset");
            var panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            var hudUxml = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/HUD/HiaceHUD.uxml");
#else
            VehicleCatalogSO vehicleCatalog = null;
            CrewCatalogSO crewCatalog = null;
            CorridorCatalogSO corridorCatalog = null;
            BusStopSO stopSpec = null;
            VehicleSpecSO spec2Kd = null;
            PanelSettings panelSettings = null;
            VisualTreeAsset hudUxml = null;
#endif
            Assert.That(corridorCatalog, Is.Not.Null);
            Assert.That(spec2Kd, Is.Not.Null);

            // Roll forward deterministically until finding a genuine IRDP Diesel shock (465 Kz/L)
            ActiveMarketShock dieselShock = ActiveMarketShock.CalmDay(1);
            for (int d = 2; d <= 60; d++)
            {
                ActiveMarketShock candidate = MarketSimulationEngine.RollDailyMarketShock(d);
                if (candidate.EventType == MarketEventType.IrdpFuelShockDieselUp)
                {
                    dieselShock = candidate;
                    break;
                }
            }
            Assert.That(dieselShock.DieselPriceKz, Is.EqualTo(465m));

            CompanyFleetSession.ResetForNewCampaign(vehicleCatalog, crewCatalog, 18_500_000m);
            CompanyFleetSession.ApplyMarketShock(in dieselShock);
            CompanyFleetSession.SetOperationalPlan(
                LuandaCorridorId.TurnoPos18h,
                ClosureLevel.Aggressive,
                ShortRoutePolicy.FullRoute);

            var cam = new GameObject("RoadCam").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.06f, 0.08f, 0.14f);

            var sunGo = new GameObject("SunLight");
            var sunLight = sunGo.AddComponent<Light>();
            sunLight.type = LightType.Directional;

            var clockGo = new GameObject("Clock");
            var clock = clockGo.AddComponent<LuandaGameClock>();

            var stopGo = new GameObject("CorridorStop0");
            var spawner = stopGo.AddComponent<PassengerSpawner>();
            spawner.Configure(stopSpec, clock, stopGo.transform, 17);
            var stopZone = stopGo.AddComponent<StopZoneController>();
            stopZone.Configure(stopSpec, spawner);

            var vehGo = new GameObject("PlayerHiace");
            var fuel = vehGo.AddComponent<HiaceFuelSystem>();
            fuel.ConfigureSpecs(spec2Kd, new[] { spec2Kd });
            fuel.SetPassengerCount(0);
            var qual = vehGo.AddComponent<VehicleQualityComponent>();
            var cond = vehGo.AddComponent<AIConductorBehavior>();

            var worldGo = new GameObject("BoardingResolver");
            var resolver = worldGo.AddComponent<BoardingResolverComponent>();
            resolver.BindRuntimeReferences(clock, cond, fuel, qual, new[] { stopZone }, corridorCatalog, sunLight);

            var hudGo = new GameObject("HiaceHUD");
            hudGo.SetActive(false);
            var panel = hudGo.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = hudUxml;
            var hud = hudGo.AddComponent<HiaceHUDController>();
            hud.BindVehicle(null, fuel, null, null, clock, cond, qual, resolver);
            hudGo.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            Assert.That(fuel.EffectiveFuelPricePerLiterKz, Is.EqualTo(465m));
            Assert.That(clock.FormatClock(), Does.StartWith("18:"));
            Assert.That(stopZone.ActiveStopDisplayName, Is.EqualTo("Congolenses Pós-18h"));
            Assert.That(rootVisualElement.Q<Label>("fuelPriceLabel").text, Does.Contain("465"));
            Assert.That(rootVisualElement.Q<Label>("clockLabel").text, Does.Contain("PÓS-18H00"));
            Assert.That(rootVisualElement.Q<Label>("corridorTickerLabel").text, Does.Contain("IRDP"));

            // Simulate trip revenue and close the day through Backend gateway
            cond.BoardPassengers(10, 350m, false);
            cond.DisembarkPassengers(10, countsAsCompletedTrip: true);

            simulate.Click(rootVisualElement.Q<Button>("closeDayButton"));
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            VisualElement modal = rootVisualElement.Q("closureModal");
            Assert.That(modal.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(CompanyFleetSession.Garage.CurrentDayNumber, Is.EqualTo(2));
            Assert.That(rootVisualElement.Q<Label>("closureModalBody").text, Does.Contain("10 passageiros"));

            Directory.CreateDirectory("Temp/UIStates");
            Texture2D hudShot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes("Temp/UIStates/hud-pos18h-phase3.png", hudShot.EncodeToPNG());
            Object.Destroy(hudShot);

            Object.Destroy(hudGo);
            Object.Destroy(worldGo);
            Object.Destroy(vehGo);
            Object.Destroy(stopGo);
            Object.Destroy(clockGo);
            Object.Destroy(sunGo);
            Object.Destroy(cam.gameObject);
        }
    }
}
