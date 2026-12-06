using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class Phase1CycleAndAudioTests : RuntimeUITestFixture
    {
        private int _savedMutePref = -1;

        [SetUp]
        public void Phase1SetUp()
        {
            _savedMutePref = PlayerPrefs.HasKey(HiaceAudioController.MutePlayerPrefsKey)
                ? PlayerPrefs.GetInt(HiaceAudioController.MutePlayerPrefsKey, 0)
                : -1;
            LocalCompanySnapshotCache.Clear();
            CompanyFleetSession.ResetForNewCampaign(null, null, CompanyFleetSession.DefaultStartingCapitalKz);
        }

        [TearDown]
        public void Phase1TearDown()
        {
            ReleasePanel();
            LocalCompanySnapshotCache.Clear();
            CompanyFleetSession.ResetForNewCampaign(null, null, CompanyFleetSession.DefaultStartingCapitalKz);
            if (_savedMutePref >= 0)
            {
                PlayerPrefs.SetInt(HiaceAudioController.MutePlayerPrefsKey, _savedMutePref);
            }
            else
            {
                PlayerPrefs.DeleteKey(HiaceAudioController.MutePlayerPrefsKey);
            }
            PlayerPrefs.Save();
        }

        [UnityTest]
        public IEnumerator RealMapScene_HasAudioControllerAndDisabledDynamicOcclusion()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync("03_Luanda_RealMap", LoadSceneMode.Single);
            yield return load;
            yield return null;
            yield return null;

            Assert.AreEqual(60, Application.targetFrameRate);

            GameObject hiace = GameObject.Find("ToyotaHiaceH200");
            Assert.IsNotNull(hiace, "ToyotaHiaceH200 deve existir em 03_Luanda_RealMap.");

            MeshRenderer[] renderers = hiace.GetComponentsInChildren<MeshRenderer>(true);
            Assert.GreaterOrEqual(renderers.Length, 15);
            for (int i = 0; i < renderers.Length; i++)
            {
                Assert.IsFalse(
                    renderers[i].allowOcclusionWhenDynamic,
                    $"Renderer '{renderers[i].name}' tem de ter allowOcclusionWhenDynamic = false para evitar desaparecer em Vulkan.");
            }

            var audio = hiace.GetComponent<HiaceAudioController>();
            Assert.IsNotNull(audio, "HiaceAudioController deve estar ligado no prefab ToyotaHiaceH200.");
            Assert.IsTrue(audio.IsInitialized, "HiaceAudioController deve inicializar clipes procedurais no Awake.");
            Assert.IsNotNull(audio.EngineClip);
            Assert.IsNotNull(audio.HornClip);
            Assert.IsNotNull(audio.DoorSlideClip);
            Assert.IsNotNull(audio.FareChimeClip);

            float idlePitch = audio.CurrentEnginePitch;
            var inputReader = hiace.GetComponent<HiaceInputReader>();
            Assert.IsNotNull(inputReader);

            inputReader.SetTouchThrottle(1f);
            for (int i = 0; i < 6; i++)
            {
                yield return new WaitForFixedUpdate();
                yield return null;
            }
            Assert.GreaterOrEqual(audio.CurrentEnginePitch, idlePitch);
            inputReader.SetTouchThrottle(0f);

            inputReader.SetTouchHorn(true);
            yield return null;
            Assert.IsTrue(audio.IsHornActive);
            inputReader.SetTouchHorn(false);
            yield return null;

            bool initialMute = audio.IsMuted;
            Assert.AreEqual(!initialMute, audio.ToggleMute());
            Assert.AreEqual(initialMute, audio.ToggleMute());
        }

        [UnityTest]
        public IEnumerator RealMapHUD_TouchButtonsHaveComfortableSizeAndSafeArea()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync("03_Luanda_RealMap", LoadSceneMode.Single);
            yield return load;
            yield return null;
            yield return null;

            var hud = Object.FindAnyObjectByType<HiaceHUDController>();
            Assert.IsNotNull(hud);
            PanelRenderer hudPanel = hud.GetComponent<PanelRenderer>();
            Assert.IsNotNull(hudPanel);

            SetPanelRenderer(hudPanel);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            hud.SetTouchControlsVisible(true);
            hud.SetSimulatedSafeArea(new Rect(80f, 36f, Mathf.Max(300f, Screen.width - 160f), Mathf.Max(240f, Screen.height - 72f)));
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            string[] requiredTouchTargets =
            {
                "steerLeftBtn",
                "steerRightBtn",
                "throttleTouchBtn",
                "brakeTouchBtn",
                "handbrakeTouchBtn",
                "hornTouchBtn",
                "doorTouchBtn",
                "cameraButton"
            };

            VisualElement safeArea = rootVisualElement.Q<VisualElement>("safeAreaContainer");
            Assert.IsNotNull(safeArea);

            for (int i = 0; i < requiredTouchTargets.Length; i++)
            {
                VisualElement btn = rootVisualElement.Q<VisualElement>(requiredTouchTargets[i]);
                Assert.IsNotNull(btn, $"Botão touch '{requiredTouchTargets[i]}' não encontrado no HUD.");
                Assert.GreaterOrEqual(btn.resolvedStyle.width, 64f, $"{requiredTouchTargets[i]} largura >= 64px");
                Assert.GreaterOrEqual(btn.resolvedStyle.height, 64f, $"{requiredTouchTargets[i]} altura >= 64px");
                Assert.GreaterOrEqual(btn.worldBound.xMin, safeArea.worldBound.xMin - 1f);
                Assert.LessOrEqual(btn.worldBound.xMax, safeArea.worldBound.xMax + 1f);
                Assert.GreaterOrEqual(btn.worldBound.yMin, safeArea.worldBound.yMin - 1f);
                Assert.LessOrEqual(btn.worldBound.yMax, safeArea.worldBound.yMax + 1f);
            }

            Button fpsBtn = rootVisualElement.Q<Button>("fpsToggleButton");
            Assert.IsNotNull(fpsBtn);
            Assert.IsFalse(hud.IsFpsIndicatorVisible);
            simulate.Click(fpsBtn);
            simulate.FrameUpdate();
            Assert.IsTrue(hud.IsFpsIndicatorVisible);

            Button doorBtn = rootVisualElement.Q<Button>("doorTouchBtn");
            var conductor = Object.FindAnyObjectByType<AIConductorBehavior>();
            Assert.IsNotNull(conductor);
            bool wasOpen = conductor.IsDoorOpen;
            simulate.Click(doorBtn);
            simulate.FrameUpdate();
            Assert.AreEqual(!wasOpen, conductor.IsDoorOpen);

            hud.SetSimulatedSafeArea(null);
            ReleasePanel();
        }

        [UnityTest]
        public IEnumerator FullDayCycle_GarageToRealMapClosurePersistsAndReturnsWithUpdatedBalance()
        {
            CompanyFleetSession.EnableOfflinePersistence = true;

            AsyncOperation garageLoad = SceneManager.LoadSceneAsync("01_Garage_Management", LoadSceneMode.Single);
            yield return garageLoad;
            yield return null;
            yield return null;

            GarageManagementController garageCtrl = Object.FindAnyObjectByType<GarageManagementController>();
            Assert.IsNotNull(garageCtrl);
            PanelRenderer garagePanel = garageCtrl.GetComponent<PanelRenderer>();
            SetPanelRenderer(garagePanel);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            decimal initialBalance = CompanyFleetSession.Garage.CompanyBalanceKz;

            Button driveBtn = rootVisualElement.Q<Button>("driveCorridorBtn");
            Assert.IsNotNull(driveBtn);
            simulate.Click(driveBtn);
            ReleasePanel();

            yield return WaitUntilSceneActive("03_Luanda_RealMap", 15f);
            yield return null;
            yield return null;

            GameObject hiace = GameObject.Find("ToyotaHiaceH200");
            Assert.IsNotNull(hiace);
            var fuelSystem = hiace.GetComponent<HiaceFuelSystem>();
            var conductor = hiace.GetComponent<AIConductorBehavior>();
            var hud = Object.FindAnyObjectByType<HiaceHUDController>();
            Assert.IsNotNull(fuelSystem);
            Assert.IsNotNull(conductor);
            Assert.IsNotNull(hud);

            Assert.AreEqual("hiace_h200_2kd", fuelSystem.ActiveSpec.vehicleId);

            bool refueledEventFired = false;
            decimal refuelCost = 0m;
            fuelSystem.OnRefueled += (liters, cost) =>
            {
                if (liters > 0f && cost > 0m)
                {
                    refueledEventFired = true;
                    refuelCost = cost;
                }
            };
            fuelSystem.ConsumeStep(45f, 1f, 0.65f, 120f, 0f);
            fuelSystem.RefuelFull();
            Assert.IsTrue(refueledEventFired);
            Assert.Greater(refuelCost, 0m);

            conductor.OpenSlidingDoor("Mutamba");
            int boarded = conductor.BoardPassengers(6, 300m, false);
            Assert.AreEqual(6, boarded);
            Assert.AreEqual(1800m, conductor.DailyGrossCollectedKz);
            conductor.CloseSlidingDoor();

            PanelRenderer hudPanel = hud.GetComponent<PanelRenderer>();
            SetPanelRenderer(hudPanel);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            Button closeDayBtn = rootVisualElement.Q<Button>("closeDayButton");
            Assert.IsNotNull(closeDayBtn);
            simulate.Click(closeDayBtn);
            simulate.FrameUpdate();

            VisualElement closureModal = rootVisualElement.Q<VisualElement>("closureModal");
            float deadline = Time.realtimeSinceStartup + 12f;
            while (closureModal != null &&
                   closureModal.resolvedStyle.display != DisplayStyle.Flex &&
                   Time.realtimeSinceStartup < deadline)
            {
                simulate.FrameUpdate();
                yield return null;
            }

            Assert.AreEqual(DisplayStyle.Flex, closureModal.resolvedStyle.display);
            Label closureBody = rootVisualElement.Q<Label>("closureModalBody");
            Assert.That(closureBody.text, Does.Contain("50").And.Contain("Fecho do Patrão"));

            Button confirmGoGarageBtn = rootVisualElement.Q<Button>("closureGoGarageBtn");
            Assert.IsNotNull(confirmGoGarageBtn);
            for (int i = 0; i < 4 && (confirmGoGarageBtn.worldBound.width <= 1f || confirmGoGarageBtn.worldBound.height <= 1f); i++)
            {
                simulate.FrameUpdate();
                yield return null;
            }
            simulate.FrameUpdate();
            simulate.Click(confirmGoGarageBtn);
            simulate.FrameUpdate();
            ReleasePanel();

            yield return WaitUntilSceneActive("01_Garage_Management", 15f);
            yield return null;
            yield return null;

            Assert.IsTrue(LocalCompanySnapshotCache.HasSavedSnapshot());
            Assert.AreEqual(2, CompanyFleetSession.Garage.CurrentDayNumber);
            Assert.AreNotEqual(initialBalance, CompanyFleetSession.Garage.CompanyBalanceKz);

            GarageManagementController returnedGarage = Object.FindAnyObjectByType<GarageManagementController>();
            Assert.IsNotNull(returnedGarage);
            PanelRenderer returnedPanel = returnedGarage.GetComponent<PanelRenderer>();
            SetPanelRenderer(returnedPanel);
            for (int i = 0; i < 3; i++) simulate.FrameUpdate();
            yield return null;

            Label balanceLbl = rootVisualElement.Q<Label>("balanceLabel");
            Assert.IsNotNull(balanceLbl);
            Assert.AreEqual($"{CompanyFleetSession.Garage.CompanyBalanceKz:N0} Kz", balanceLbl.text);
            ReleasePanel();
        }

        private static IEnumerator WaitUntilSceneActive(string sceneName, float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (SceneManager.GetActiveScene().name != sceneName && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.AreEqual(sceneName, SceneManager.GetActiveScene().name, $"Esperava cena '{sceneName}'.");
        }
    }
}
