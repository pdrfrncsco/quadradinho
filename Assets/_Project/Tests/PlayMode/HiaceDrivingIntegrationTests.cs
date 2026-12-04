using System.Collections;
using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.Vehicles;
using UnityEngine;
using UnityEngine.TestTools;

namespace Quadradinho.VerticalSlice.Tests
{
    public sealed class HiaceDrivingIntegrationTests
    {
        [UnityTest]
        public IEnumerator HiacePrefab_AcceleratesConsumesFuel_AndSwitches2KDTo2TR()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(200f, 1f, 200f);

            var lightGo = new GameObject("TestLight");
            lightGo.AddComponent<Light>().type = LightType.Directional;

            GameObject prefab = null;
            VehicleSpecSO spec2Kd = null;
            VehicleSpecSO spec2Tr = null;
#if UNITY_EDITOR
            prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab");
            spec2Kd = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2KD_Diesel.asset");
            spec2Tr = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2TR_Petrol.asset");
#endif
            Assert.That(prefab, Is.Not.Null, "ToyotaHiaceH200 prefab missing");
            Assert.That(spec2Kd, Is.Not.Null, "2KD VehicleSpecSO missing");
            Assert.That(spec2Tr, Is.Not.Null, "2TR VehicleSpecSO missing");

            GameObject hiace = Object.Instantiate(prefab, new Vector3(0f, 0.15f, 0f), Quaternion.identity);
            var wheelCtrl = hiace.GetComponent<HiaceWheelController>();
            var fuelSys = hiace.GetComponent<HiaceFuelSystem>();
            var inputReader = hiace.GetComponent<HiaceInputReader>();

            Assert.That(wheelCtrl, Is.Not.Null);
            Assert.That(fuelSys, Is.Not.Null);
            Assert.That(inputReader, Is.Not.Null);

            float initialFuel = fuelSys.CurrentFuelLiters;
            Assert.That(fuelSys.ActiveSpec.fuelType, Is.EqualTo(FuelType.Diesel));
            Assert.That(fuelSys.Projected220KmCostKz, Is.EqualTo(10626m));

            // Apply touch throttle + slight steer via InputReader touch channel.
            inputReader.SetTouchThrottle(1f);
            inputReader.SetTouchSteer(0.25f);

            float elapsed = 0f;
            while (elapsed < 1.5f)
            {
                yield return new WaitForFixedUpdate();
                elapsed += Time.fixedDeltaTime;
            }

            Assert.That(wheelCtrl.SpeedKmh, Is.GreaterThan(5f), "Hiace should accelerate forward");
            Assert.That(fuelSys.DistanceTraveledKm, Is.GreaterThan(0.001));
            Assert.That(fuelSys.LitersConsumedTotal, Is.GreaterThan(0.0));
            Assert.That(fuelSys.CurrentFuelLiters, Is.LessThan(initialFuel));
            Assert.That(fuelSys.TotalFuelCostKz, Is.GreaterThan(0m));

            // Switch to 2TR Petrol spec in runtime.
            fuelSys.CycleSpec();
            yield return new WaitForFixedUpdate();
            Assert.That(fuelSys.ActiveSpec.fuelType, Is.EqualTo(FuelType.Petrol));
            Assert.That(fuelSys.Projected220KmCostKz, Is.EqualTo(9570m));

            inputReader.SetTouchThrottle(0f);
            inputReader.SetTouchSteer(0f);

            Object.Destroy(hiace);
            Object.Destroy(floor);
            Object.Destroy(lightGo);
        }

        [UnityTest]
        public IEnumerator HiacePrefab_PassengerLoadUpdatesRigidbodyMass_And2KDOutTorques2TROnIncline()
        {
            // ~7% uphill ramp sloping upwards along +Z
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ramp.name = "UphillTestRamp";
            ramp.transform.position = new Vector3(0f, -0.5f, 0f);
            ramp.transform.rotation = Quaternion.Euler(-4.0f, 0f, 0f);
            ramp.transform.localScale = new Vector3(40f, 1f, 160f);

            var lightGo = new GameObject("UphillTestLight");
            lightGo.AddComponent<Light>().type = LightType.Directional;

            GameObject prefab = null;
            VehicleSpecSO spec2Kd = null;
            VehicleSpecSO spec2Tr = null;
#if UNITY_EDITOR
            prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Project/Prefabs/ToyotaHiaceH200.prefab");
            spec2Kd = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2KD_Diesel.asset");
            spec2Tr = UnityEditor.AssetDatabase.LoadAssetAtPath<VehicleSpecSO>(
                "Assets/_Project/Data/Vehicles/VehicleSpec_Hiace_H200_2TR_Petrol.asset");
#endif
            Assert.That(prefab, Is.Not.Null);
            Assert.That(spec2Kd, Is.Not.Null);
            Assert.That(spec2Tr, Is.Not.Null);

            GameObject hiace = Object.Instantiate(
                prefab,
                new Vector3(0f, 0.2f, -30f),
                Quaternion.Euler(-4.0f, 0f, 0f));
            var rb = hiace.GetComponent<Rigidbody>();
            var wheelCtrl = hiace.GetComponent<HiaceWheelController>();
            var fuelSys = hiace.GetComponent<HiaceFuelSystem>();
            var inputReader = hiace.GetComponent<HiaceInputReader>();

            Assert.That(rb, Is.Not.Null);
            Assert.That(wheelCtrl, Is.Not.Null);
            Assert.That(fuelSys, Is.Not.Null);
            Assert.That(inputReader, Is.Not.Null);

            // 1. Dynamic Passenger Mass (0 -> 15 pax) & CoM shift
            fuelSys.ApplySpec(spec2Kd, preserveFuelRatio: false);
            fuelSys.SetPassengerCount(0);
            yield return new WaitForFixedUpdate();
            float emptyMassKg = rb.mass;
            Vector3 emptyCom = rb.centerOfMass;
            Assert.That(emptyMassKg, Is.InRange(2120f, 2140f));

            fuelSys.SetPassengerCount(15);
            yield return new WaitForFixedUpdate();
            float fullMassKg = rb.mass;
            Vector3 fullCom = rb.centerOfMass;
            Assert.That(fullMassKg, Is.GreaterThanOrEqualTo(3200f));
            Assert.That(fullCom.y, Is.GreaterThan(emptyCom.y));
            Assert.That(fullCom.z, Is.LessThan(emptyCom.z));

            // 2. Compare initial uphill launch axle torque (2KD Diesel vs 2TR Petrol at 15 pax)
            inputReader.SetTouchBrake(1f);
            for (int i = 0; i < 8; i++)
            {
                yield return new WaitForFixedUpdate();
            }
            inputReader.SetTouchBrake(0f);
            inputReader.SetTouchThrottle(1f);

            float dieselPeakLaunchTorqueNm = 0f;
            float elapsed = 0f;
            while (elapsed < 0.35f)
            {
                yield return new WaitForFixedUpdate();
                elapsed += Time.fixedDeltaTime;
                if (wheelCtrl.LastAppliedAxleTorqueNm > dieselPeakLaunchTorqueNm)
                {
                    dieselPeakLaunchTorqueNm = wheelCtrl.LastAppliedAxleTorqueNm;
                }
            }

            Assert.That(wheelCtrl.CurrentRoadGrade, Is.GreaterThan(0.03f));

            // Reset vehicle to start of uphill ramp and test 2TR Petrol at 15 pax
            inputReader.SetTouchThrottle(0f);
            inputReader.SetTouchBrake(0f);
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = new Vector3(0f, 0.2f, -30f);
            rb.rotation = Quaternion.Euler(-4.0f, 0f, 0f);

            fuelSys.ApplySpec(spec2Tr, preserveFuelRatio: false);
            fuelSys.SetPassengerCount(15);

            inputReader.SetTouchBrake(1f);
            for (int i = 0; i < 8; i++)
            {
                yield return new WaitForFixedUpdate();
            }
            inputReader.SetTouchBrake(0f);
            inputReader.SetTouchThrottle(1f);

            float petrolPeakLaunchTorqueNm = 0f;
            elapsed = 0f;
            while (elapsed < 0.35f)
            {
                yield return new WaitForFixedUpdate();
                elapsed += Time.fixedDeltaTime;
                if (wheelCtrl.LastAppliedAxleTorqueNm > petrolPeakLaunchTorqueNm)
                {
                    petrolPeakLaunchTorqueNm = wheelCtrl.LastAppliedAxleTorqueNm;
                }
            }

            inputReader.SetTouchThrottle(0f);
            Assert.That(dieselPeakLaunchTorqueNm, Is.GreaterThan(petrolPeakLaunchTorqueNm),
                $"Expected 2KD-FTV launch axle torque ({dieselPeakLaunchTorqueNm:F0} Nm) > 2TR-FE ({petrolPeakLaunchTorqueNm:F0} Nm)");

            Object.Destroy(hiace);
            Object.Destroy(ramp);
            Object.Destroy(lightGo);
        }
    }
}
