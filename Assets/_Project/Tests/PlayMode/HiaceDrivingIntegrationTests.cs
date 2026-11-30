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
    }
}
