using System.Collections;
using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class GarageToRealMapTransitionTests : RuntimeUITestFixture
    {
        [UnityTearDown]
        public IEnumerator CleanupLoadedScenes()
        {
            ReleasePanel();
            Scene cleanup = SceneManager.CreateScene("TransitionTestCleanup_" + System.Guid.NewGuid().ToString("N"));
            SceneManager.SetActiveScene(cleanup);

            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                Scene s = SceneManager.GetSceneAt(i);
                if (s != cleanup && s.isLoaded)
                {
                    AsyncOperation unload = SceneManager.UnloadSceneAsync(s);
                    if (unload != null)
                    {
                        while (!unload.isDone) yield return null;
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator GarageDriveButton_WithEventSystemAndSafeArea_TransitionsSelected2TRVehicleToRealMapAndBack()
        {
#if UNITY_EDITOR
            var vehicleCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleCatalogSO>(
                "Assets/_Project/Data/Vehicles/VehicleCatalog.asset");
            var crewCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<CrewCatalogSO>(
                "Assets/_Project/Data/Crew/CrewCatalog.asset");
#else
            VehicleCatalogSO vehicleCatalog = null;
            CrewCatalogSO crewCatalog = null;
#endif
            CompanyFleetSession.ResetForNewCampaign(vehicleCatalog, crewCatalog, 18_500_000m);

            AsyncOperation loadGarage = SceneManager.LoadSceneAsync("01_Garage_Management", LoadSceneMode.Single);
            Assert.That(loadGarage, Is.Not.Null, "01_Garage_Management deve estar activa no Build Profile.");
            while (!loadGarage.isDone) yield return null;
            yield return null;

            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo("01_Garage_Management"));
            Assert.That(EventSystem.current, Is.Not.Null, "EventSystem em falta na Garagem para toque Android.");
            Assert.That(EventSystem.current.GetComponent<InputSystemUIInputModule>(), Is.Not.Null,
                "InputSystemUIInputModule em falta na Garagem.");

            var garageController = Object.FindAnyObjectByType<GarageManagementController>();
            Assert.That(garageController, Is.Not.Null);
            Assert.That(garageController.DriveSceneName, Is.EqualTo("03_Luanda_RealMap"));

            var garagePanel = garageController.GetComponent<PanelRenderer>();
            Assert.That(garagePanel, Is.Not.Null);
            Assert.That(garagePanel.panelSettings, Is.Not.Null);

            garageController.SetSimulatedSafeArea(new Rect(80f, 30f, Screen.width - 140f, Screen.height - 50f));
            SetPanelRenderer(garagePanel);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            VisualElement safeArea = rootVisualElement.Q<VisualElement>("safeAreaContainer");
            Button driveBtn = rootVisualElement.Q<Button>("driveCorridorBtn");
            Assert.That(safeArea, Is.Not.Null);
            Assert.That(driveBtn, Is.Not.Null);
            Assert.That(driveBtn.enabledSelf, Is.True);
            Assert.That(driveBtn.worldBound.xMin, Is.GreaterThanOrEqualTo(safeArea.worldBound.xMin - 0.5f));
            Assert.That(driveBtn.worldBound.xMax, Is.LessThanOrEqualTo(safeArea.worldBound.xMax + 0.5f));
            Assert.That(driveBtn.worldBound.yMin, Is.GreaterThanOrEqualTo(safeArea.worldBound.yMin - 0.5f));

            // Comprar e seleccionar Hiace 2TR-FE Gasolina pela UI real para confirmar passagem de viatura entre cenas
            simulate.Click(rootVisualElement.Q<Button>("tabMarketBtn"));
            simulate.FrameUpdate();

            Button buy2TrBtn = null;
            foreach (VisualElement card in rootVisualElement.Query<VisualElement>(className: "panel-card").ToList())
            {
                Label title = card.Q<Label>(className: "card-title");
                if (title != null && title.text.Contains("2TR-FE"))
                {
                    buy2TrBtn = card.Q<Button>(className: "action-btn");
                    break;
                }
            }
            Assert.That(buy2TrBtn, Is.Not.Null, "Botão de compra da Hiace 2TR-FE Gasolina não encontrado no Mercado.");
            simulate.Click(buy2TrBtn);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();

            Assert.That(CompanyFleetSession.Garage.Fleet.Count, Is.EqualTo(2));
            driveBtn = rootVisualElement.Q<Button>("driveCorridorBtn");
            simulate.Click(driveBtn);
            Assert.That(driveBtn.enabledSelf, Is.False, "Botão deve desactivar-se durante LoadSceneAsync para evitar duplo toque.");
            ReleasePanel();

            float timeout = 30f;
            float elapsed = 0f;
            while (SceneManager.GetActiveScene().name != "03_Luanda_RealMap" && elapsed < timeout)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo("03_Luanda_RealMap"));
            yield return null;
            yield return null;

            var resolver = Object.FindAnyObjectByType<BoardingResolverComponent>();
            Assert.That(resolver, Is.Not.Null);
            var fuelSystem = Object.FindAnyObjectByType<HiaceFuelSystem>();
            Assert.That(fuelSystem, Is.Not.Null);
            Assert.That(fuelSystem.ActiveSpec, Is.Not.Null);
            Assert.That(fuelSystem.ActiveSpec.vehicleId, Is.EqualTo("hiace_h200_2tr"));
            Assert.That(fuelSystem.ActiveSpec.fuelType, Is.EqualTo(FuelType.Petrol));

            var hud = Object.FindAnyObjectByType<HiaceHUDController>();
            Assert.That(hud, Is.Not.Null);
            Assert.That(hud.GarageSceneName, Is.EqualTo("01_Garage_Management"));

            var hudPanel = hud.GetComponent<PanelRenderer>();
            SetPanelRenderer(hudPanel);
            for (int i = 0; i < 2; i++) simulate.FrameUpdate();

            Button backToGarageBtn = rootVisualElement.Q<Button>("garageButton");
            Assert.That(backToGarageBtn, Is.Not.Null);
            simulate.Click(backToGarageBtn);
            Assert.That(backToGarageBtn.enabledSelf, Is.False);
            ReleasePanel();

            elapsed = 0f;
            while (SceneManager.GetActiveScene().name != "01_Garage_Management" && elapsed < timeout)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo("01_Garage_Management"));
            CompanyFleetSession.ResetForNewCampaign(vehicleCatalog, crewCatalog, CompanyFleetSession.DefaultStartingCapitalKz);
        }
    }
}
