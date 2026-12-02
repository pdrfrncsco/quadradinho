using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.UI;
using Quadradinho.Vehicles;
using Quadradinho.World;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class Phase4TrafficAndMinimapTests : RuntimeUITestFixture
    {
        [UnityTest]
        public IEnumerator AmbientTraffic_AdaptsDensityByClock_MovesAlongSplines_AndHasZeroNetworkObjects()
        {
            var clockGo = new GameObject("TestClock");
            var clock = clockGo.AddComponent<LuandaGameClock>();
            clock.SetHour(8.5f); // Rush hour (07:30-10:00)

            var splineGo = new GameObject("Splines_Trunk_Primary");
            var container = splineGo.AddComponent<SplineContainer>();
            var s1 = new Spline();
            s1.Add(new BezierKnot(new float3(0f, 0f, 0f)), TangentMode.Linear);
            s1.Add(new BezierKnot(new float3(0f, 0f, 180f)), TangentMode.Linear);
            var s2 = new Spline();
            s2.Add(new BezierKnot(new float3(60f, 0f, 0f)), TangentMode.Linear);
            s2.Add(new BezierKnot(new float3(60f, 0f, 180f)), TangentMode.Linear);
            container.Splines = new[] { s1, s2 };

            var trafficGo = new GameObject("Luanda_AmbientTraffic_System");
            trafficGo.SetActive(false);
            var traffic = trafficGo.AddComponent<LuandaAmbientTrafficSystem>();
            traffic.ConfigureReferences(
                clock,
                player: null,
                new[] { container },
                whiteMat: null,
                blueMat: null,
                silverMat: null,
                sandMat: null,
                terracottaMat: null,
                darkMat: null,
                seed: 20260401,
                poolSize: 16);
            trafficGo.SetActive(true);

            yield return null;
            clock.SetHour(8.5f);
            yield return null;

            Assert.That(traffic.ChainCount, Is.EqualTo(2));
            Assert.That(traffic.ActiveVehicleCount, Is.EqualTo(16));
            foreach (Component comp in trafficGo.GetComponentsInChildren<Component>(true))
            {
                Assert.That(comp.GetType().Name, Does.Not.Contain("NetworkObject"));
            }

            IReadOnlyList<Vector3> before = traffic.GetActiveVehiclePositions();
            var initialSnapshot = new List<Vector3>(before);
            Assert.That(initialSnapshot.Count, Is.EqualTo(16));

            yield return new WaitForSeconds(0.35f);

            IReadOnlyList<Vector3> after = traffic.GetActiveVehiclePositions();
            bool anyMoved = false;
            for (int i = 0; i < Mathf.Min(initialSnapshot.Count, after.Count); i++)
            {
                if (Vector3.Distance(initialSnapshot[i], after[i]) > 0.25f)
                {
                    anyMoved = true;
                    break;
                }
            }
            Assert.That(anyMoved, Is.True, "Ambient traffic vehicles should advance smoothly along spline chains.");

            // Post-18h reduces rival density (matches Angola route rule in 02-fleet-and-routes-catalog.md)
            clock.SetHour(19.0f);
            yield return null;
            Assert.That(traffic.ActiveVehicleCount, Is.LessThan(16));
            Assert.That(LuandaAmbientTrafficSystem.ComputeTargetActiveCount(28, 8.5f, true, false), Is.EqualTo(28));
            Assert.That(LuandaAmbientTrafficSystem.ComputeTargetActiveCount(28, 12.0f, false, false), Is.EqualTo(20));
            Assert.That(LuandaAmbientTrafficSystem.ComputeTargetActiveCount(28, 19.0f, false, true), Is.EqualTo(12));

            Object.Destroy(trafficGo);
            Object.Destroy(splineGo);
            Object.Destroy(clockGo);
        }

        [UnityTest]
        public IEnumerator MinimapAndStopBeacon_HighlightApproachingAndActiveStopInHud()
        {
#if UNITY_EDITOR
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
            CorridorCatalogSO corridorCatalog = null;
            BusStopSO stopSpec = null;
            VehicleSpecSO spec2Kd = null;
            PanelSettings panelSettings = null;
            VisualTreeAsset hudUxml = null;
#endif
            Assert.That(stopSpec, Is.Not.Null);
            Assert.That(spec2Kd, Is.Not.Null);
            Assert.That(hudUxml, Is.Not.Null);

            var cam = new GameObject("RadarTestCam").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.06f, 0.08f, 0.12f);

            var clockGo = new GameObject("Clock");
            var clock = clockGo.AddComponent<LuandaGameClock>();

            // Create stop at Z = +110m ahead of player
            var stopGo = new GameObject("StopZone_Mutamba");
            stopGo.transform.position = new Vector3(0f, 1.2f, 110f);
            var stopBox = stopGo.AddComponent<BoxCollider>();
            stopBox.isTrigger = true;
            stopBox.size = new Vector3(12f, 4f, 16f);

            var spawner = stopGo.AddComponent<PassengerSpawner>();
            spawner.Configure(stopSpec, clock, stopGo.transform, 101);
            var stopZone = stopGo.AddComponent<StopZoneController>();
            stopZone.Configure(stopSpec, spawner);

            // Beacon marker on stop
            var beaconGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(beaconGo.GetComponent<Collider>());
            beaconGo.transform.SetParent(stopGo.transform, false);
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var waitingMat = new Material(shader);
            var activeMat = new Material(shader);
            var beacon = beaconGo.AddComponent<StopZoneBeaconMarker>();
            beacon.Configure(stopZone, beaconGo.GetComponent<MeshRenderer>(), waitingMat, activeMat, 4.6f);

            // Player vehicle proxy at origin facing +Z
            var playerGo = new GameObject("PlayerHiaceProxy");
            playerGo.transform.position = Vector3.zero;
            playerGo.transform.rotation = Quaternion.identity;
            var bodyCol = playerGo.AddComponent<BoxCollider>();
            bodyCol.size = new Vector3(1.8f, 1.8f, 4.5f);
            var rb = playerGo.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            var fuel = playerGo.AddComponent<HiaceFuelSystem>();
            fuel.ConfigureSpecs(spec2Kd, new[] { spec2Kd });
            var qual = playerGo.AddComponent<VehicleQualityComponent>();
            var cond = playerGo.AddComponent<AIConductorBehavior>();

            var resolverGo = new GameObject("Resolver");
            var resolver = resolverGo.AddComponent<BoardingResolverComponent>();
            resolver.BindRuntimeReferences(clock, cond, fuel, qual, new[] { stopZone }, corridorCatalog, null);

            var hudGo = new GameObject("HiaceHUD");
            hudGo.SetActive(false);
            var panel = hudGo.AddComponent<PanelRenderer>();
            panel.panelSettings = panelSettings;
            panel.visualTreeAsset = hudUxml;
            var hud = hudGo.AddComponent<HiaceHUDController>();
            hud.BindVehicle(null, fuel, null, null, clock, cond, qual, resolver, null);
            hudGo.SetActive(true);
            yield return null;

            SetPanelRenderer(panel);
            for (int f = 0; f < 3; f++) simulate.FrameUpdate();
            yield return new WaitForEndOfFrame();

            VisualElement minimapCard = rootVisualElement.Q("minimapCard");
            Label stopBanner = rootVisualElement.Q<Label>("minimapStopLabel");
            Label trafficLabel = rootVisualElement.Q<Label>("trafficStateLabel");
            Assert.That(minimapCard, Is.Not.Null);
            Assert.That(minimapCard.layout.width, Is.GreaterThan(100f));
            Assert.That(minimapCard.layout.height, Is.GreaterThan(100f));
            Assert.That(stopBanner, Is.Not.Null);
            Assert.That(trafficLabel, Is.Not.Null);
            Assert.That(stopBanner.text, Does.StartWith("PRÓXIMA ↑:"));
            Assert.That(stopBanner.text, Does.Contain("110 m"));
            Assert.That(stopBanner.ClassListContains("is-approaching"), Is.True);
            Assert.That(beaconGo.GetComponent<MeshRenderer>().enabled, Is.True);
            Assert.That(beaconGo.GetComponent<MeshRenderer>().sharedMaterial, Is.EqualTo(waitingMat));

            // Move player into stop zone trigger
            playerGo.transform.position = new Vector3(0f, 1.2f, 110f);
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();
            yield return null;
            for (int f = 0; f < 2; f++) simulate.FrameUpdate();

            Assert.That(stopZone.IsPlayerInside, Is.True);
            Assert.That(minimapCard.ClassListContains("is-at-stop"), Is.True);
            Assert.That(stopBanner.text, Does.StartWith("EMBARQUE:"));
            Assert.That(beaconGo.GetComponent<MeshRenderer>().sharedMaterial, Is.EqualTo(activeMat));

            Object.Destroy(waitingMat);
            Object.Destroy(activeMat);
            Object.Destroy(hudGo);
            Object.Destroy(resolverGo);
            Object.Destroy(playerGo);
            Object.Destroy(stopGo);
            Object.Destroy(clockGo);
            Object.Destroy(cam.gameObject);
        }
    }
}
