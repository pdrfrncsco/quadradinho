using System.Collections;
using NUnit.Framework;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class CircuitBoundaryTriggerTests : RuntimeUITestFixture
    {
        [UnityTest]
        public IEnumerator RoadblockPrefab_TriggerNotifiesHudInsideSafeArea_AndBlocksVehicle()
        {
#if UNITY_EDITOR
            var barrierPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Project/Prefabs/LuandaRoadblockBarrier.prefab");
            var hiacePrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab");
            var panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            var hudUxml = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/HUD/HiaceHUD.uxml");
#else
            GameObject barrierPrefab = null;
            GameObject hiacePrefab = null;
            PanelSettings panelSettings = null;
            VisualTreeAsset hudUxml = null;
#endif
            Assert.That(barrierPrefab, Is.Not.Null, "LuandaRoadblockBarrier.prefab missing");
            Assert.That(hiacePrefab, Is.Not.Null, "ToyotaHiaceH200.prefab missing");
            Assert.That(hudUxml, Is.Not.Null, "HiaceHUD.uxml missing");

            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(120f, 1f, 160f);

            var cam = new GameObject("BoundaryTestCam").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;

            // Place barrier at Z = +40m facing +Z outward; trigger sits at Z = +20m
            GameObject barrier = Object.Instantiate(barrierPrefab, new Vector3(0f, 0f, 40f), Quaternion.identity);
            foreach (Component comp in barrier.GetComponentsInChildren<Component>(true))
            {
                Assert.That(comp.GetType().Name, Does.Not.Contain("NetworkObject"));
            }

            Transform blockingTf = barrier.transform.Find("BlockingCollider");
            Assert.That(blockingTf, Is.Not.Null);
            var blockingCol = blockingTf.GetComponent<BoxCollider>();
            Assert.That(blockingCol, Is.Not.Null);
            Assert.That(blockingCol.isTrigger, Is.False);

            var trigger = barrier.GetComponentInChildren<CircuitBoundaryTrigger>();
            Assert.That(trigger, Is.Not.Null);
            trigger.Configure("Viana", "Limite do Circuito Central — Corredor Leste (Viana) em desenvolvimento");

            GameObject hiace = Object.Instantiate(hiacePrefab, new Vector3(0f, 0.15f, 0f), Quaternion.identity);
            var wheelCtrl = hiace.GetComponent<HiaceWheelController>();
            var fuelSys = hiace.GetComponent<HiaceFuelSystem>();
            var inputReader = hiace.GetComponent<HiaceInputReader>();

            var hudGo = new GameObject("HiaceHUD");
            hudGo.SetActive(false);
            var panel = hudGo.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = hudUxml;
            var hud = hudGo.AddComponent<HiaceHUDController>();
            hud.BindVehicle(wheelCtrl, fuelSys, inputReader, null, null);
            hudGo.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            VisualElement banner = rootVisualElement.Q("boundaryNoticeBanner");
            Label bannerLabel = rootVisualElement.Q<Label>("boundaryNoticeLabel");
            Assert.That(banner, Is.Not.Null);
            Assert.That(bannerLabel, Is.Not.Null);
            Assert.That(banner.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

            // Move Hiace into trigger zone at Z = +20m
            hiace.transform.position = trigger.transform.position;
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();
            yield return null;
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            Assert.That(banner.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(bannerLabel.text, Does.Contain("Corredor Leste (Viana)"));
            Assert.That(banner.layout.width, Is.GreaterThan(80f));

            // Apply Safe-Area simulation and confirm banner remains inside safeAreaContainer bounds
            hud.SetSimulatedSafeArea(new Rect(80f, 30f, Screen.width - 140f, Screen.height - 30f));
            for (int f = 0; f < 2; f++) simulate.FrameUpdate();
            VisualElement safeContainer = rootVisualElement.Q("safeAreaContainer");
            Assert.That(banner.worldBound.xMin, Is.GreaterThanOrEqualTo(safeContainer.worldBound.xMin));
            Assert.That(banner.worldBound.xMax, Is.LessThanOrEqualTo(safeContainer.worldBound.xMax));

            hud.ResetState();
            simulate.FrameUpdate();
            Assert.That(banner.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

            Object.Destroy(hudGo);
            Object.Destroy(hiace);
            Object.Destroy(barrier);
            Object.Destroy(cam.gameObject);
            Object.Destroy(floor);
        }
    }
}
