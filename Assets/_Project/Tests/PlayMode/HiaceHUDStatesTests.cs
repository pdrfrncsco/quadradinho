using System.Collections;
using System.IO;
using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.UI;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class HiaceHUDStatesTests : RuntimeUITestFixture
    {
        private Camera _camera;
        private HiaceHUDController _hud;

        [UnityTest]
        public IEnumerator States_AndSafeAreaAndTouchInteractions_RenderAndRespondCleanly()
        {
            _camera = new GameObject("TestBackgroundCamera").AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;

            var go = new GameObject("HiaceHUD");
            go.SetActive(false);
            var panel = go.AddComponent<PanelRenderer>();
#if UNITY_EDITOR
            panel.panelSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>(
                "Assets/_Project/UI/QuadradinhoPanelSettings.asset");
            panel.visualTreeAsset = UnityEditor.AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                "Assets/_Project/UI/HUD/HiaceHUD.uxml");
#endif
            _hud = go.AddComponent<HiaceHUDController>();
            go.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            simulate.FrameUpdate();

            Assert.That(rootVisualElement, Is.Not.Null);
            Assert.That(rootVisualElement.Q<Button>("engineBadgeButton"), Is.Not.Null);
            Assert.That(rootVisualElement.Q<VisualElement>("throttleTouchBtn"), Is.Not.Null);

            // Toggle touch controls off and back on via UI click.
            var touchToggleBtn = rootVisualElement.Q<Button>("touchToggleButton");
            simulate.Click(touchToggleBtn);
            simulate.FrameUpdate();
            Assert.That(_hud.TouchControlsVisible, Is.False);

            simulate.Click(touchToggleBtn);
            simulate.FrameUpdate();
            Assert.That(_hud.TouchControlsVisible, Is.True);

            yield return Capture("diesel-default", () =>
            {
                _hud.SetShowcaseTelemetry(
                    "2KD-FTV 2.5L D-4D",
                    FuelType.Diesel,
                    64.2f,
                    70f,
                    11.4f,
                    11.5f,
                    50.40f,
                    2436m,
                    10626m,
                    58f,
                    "4",
                    0.56f,
                    12,
                    15,
                    3030f,
                    "08:15 • CIRCUITO CENTRAL",
                    roadGrade: 0.06f);
            }, "fuelCard", "minimapCard", "actionsCard", "speedCard", "gradeBadgeLabel", "steerLeftBtn", "steerRightBtn", "brakeTouchBtn", "throttleTouchBtn");

            yield return Capture("petrol-low-fuel-notch", () =>
            {
                _hud.SetSimulatedSafeArea(new Rect(110f, 36f, Screen.width - 170f, Screen.height - 36f));
                _hud.SetShowcaseTelemetry(
                    "2TR-FE 2.7L VVT-i",
                    FuelType.Petrol,
                    10.5f,
                    70f,
                    15.8f,
                    14.5f,
                    118.20f,
                    5145m,
                    9570m,
                    74f,
                    "5",
                    0.78f,
                    15,
                    15,
                    3190f,
                    "17:40 • PICO CONGOLENSES",
                    roadGrade: -0.05f);
            }, "fuelCard", "minimapCard", "actionsCard", "speedCard", "gradeBadgeLabel", "steerLeftBtn", "steerRightBtn", "brakeTouchBtn", "throttleTouchBtn");

            Object.Destroy(go);
            Object.Destroy(_camera.gameObject);
        }

        private IEnumerator Capture(string state, System.Action setState, params string[] sizedElementNames)
        {
            foreach (var (background, color) in new[]
                     {
                         ("dark", new Color(0.06f, 0.08f, 0.11f)),
                         ("light", new Color(0.92f, 0.94f, 0.96f))
                     })
            {
                _camera.backgroundColor = color;
                _hud.ResetState();
                setState();

                for (int frame = 0; frame < 5; frame++)
                {
                    simulate.FrameUpdate();
                }

                yield return new WaitForEndOfFrame();

                var log = $"[UI check] {state} ({background}):";
                foreach (string elementName in sizedElementNames)
                {
                    VisualElement element = rootVisualElement.Q(elementName);
                    Assert.That(element, Is.Not.Null, elementName);
                    Assert.That(element.layout.width > 0f && element.layout.height > 0f,
                        $"{elementName} has no layout size");
                    log += $" {elementName}={element.layout.width:0}x{element.layout.height:0}";
                }
                Debug.Log(log);

                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                int width = Mathf.Min(1024, shot.width);
                int height = Mathf.Max(1, shot.height * width / Mathf.Max(1, shot.width));
                RenderTexture target = RenderTexture.GetTemporary(
                    width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(shot, target);
                RenderTexture.active = target;
                var small = new Texture2D(width, height, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                RenderTexture.active = null;
                RenderTexture.ReleaseTemporary(target);
                Directory.CreateDirectory("Temp/UIStates");
                File.WriteAllBytes($"Temp/UIStates/{state}-{background}.png", small.EncodeToPNG());
                Object.Destroy(shot);
                Object.Destroy(small);
            }
        }
    }
}
