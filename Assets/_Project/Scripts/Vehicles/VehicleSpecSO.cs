using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Authoritative technical and Luanda operational specification for a collective taxi vehicle.
    /// Assets live under Assets/_Project/Data/Vehicles/.
    /// </summary>
    [CreateAssetMenu(fileName = "VehicleSpec_New", menuName = "Quadradinho/Vehicles/Vehicle Spec")]
    public sealed class VehicleSpecSO : ScriptableObject
    {
        [Header("Identidade & Mercado (AngoCarro 2025-2026)")]
        public string vehicleId = "hiace_h200_2kd";
        public string displayName = "Toyota Hiace H200 (2KD Diesel)";
        public string engineCode = "2KD-FTV 2.5L D-4D";
        [Min(800)]
        public int engineDisplacementCc = 2494;
        public VehicleTier tier = VehicleTier.Tier2_Standard;
        public long purchasePriceKz = 13500000;
        [Range(10, 20)]
        public int passengerCapacity = 15;
        public bool hasFunctionalAC = false;
        public bool supportsAcUpgrade = true;
        public bool isMotorSeladoEligible = false;
        [Tooltip("True for modern common-rail engines sensitive to contaminated fuel / EGR wear.")]
        public bool isCommonRailSensitive = false;
        [Range(0.5f, 2.0f)]
        [Tooltip("Wear rate multiplier on rough Luanda roads (Tier 1 higher, Tier 4 lower).")]
        public float wearRateMultiplier = 1.0f;

        [Header("Combustível & Consumo Urbano Real")]
        public FuelType fuelType = FuelType.Diesel;
        [Min(1f)]
        public float urbanConsumptionLitersPer100Km = 11.5f;
        [Min(0.1f)]
        public float idleConsumptionLitersPerHour = 0.85f;
        [Min(0f)]
        public float acExtraConsumptionLitersPerHour = 0.65f;
        [Min(20f)]
        public float tankCapacityLiters = 70f;

        [Header("Massa & Geometria H200")]
        [Min(1000f)]
        public float emptyCurbMassKg = 1980f;
        [Min(40f)]
        public float passengerUnitMassKg = 72f;
        public Vector3 centerOfMassOffset = new Vector3(0f, -0.48f, 0.12f);
        [Min(0f)]
        public float antiRollStiffness = 18500f;
        [Range(0f, 1f)]
        public float aerodynamicDrag = 0.018f;
        [Min(0f)]
        public float wheelRadiusMeters = 0.345f;

        [Header("Motor & Transmissão (Traseira RWD)")]
        [Min(500f)]
        public float idleRpm = 750f;
        [Min(2000f)]
        public float maxPowerRpm = 3400f;
        [Min(3000f)]
        public float redlineRpm = 4400f;
        [Min(80f)]
        public float peakEngineTorqueNm = 280f;
        public AnimationCurve normalizedTorqueCurve = new AnimationCurve(
            new Keyframe(0.00f, 0.52f),
            new Keyframe(0.22f, 0.88f),
            new Keyframe(0.45f, 1.00f),
            new Keyframe(0.75f, 0.84f),
            new Keyframe(1.00f, 0.58f));

        public float[] forwardGearRatios = { 4.31f, 2.33f, 1.44f, 1.00f, 0.83f };
        public float reverseGearRatio = 4.22f;
        public float finalDriveRatio = 4.10f;
        [Range(0.5f, 1f)]
        public float drivetrainEfficiency = 0.86f;
        [Min(40f)]
        public float maxForwardSpeedKmh = 125f;
        [Min(10f)]
        public float maxReverseSpeedKmh = 30f;

        [Header("Direcção & Travagem")]
        [Range(15f, 45f)]
        public float maxSteerAngleDeg = 35f;
        [Range(5f, 25f)]
        public float highSpeedSteerAngleDeg = 11f;
        [Min(20f)]
        public float highSpeedSteerThresholdKmh = 85f;
        [Min(1f)]
        public float steerResponseSpeed = 9f;
        [Min(500f)]
        public float maxBrakeTorqueNm = 2800f;
        [Min(500f)]
        public float handbrakeRearTorqueNm = 3600f;

        public float EvaluateEngineTorqueNm(float rpm)
        {
            float normalizedRpm = Mathf.InverseLerp(idleRpm, redlineRpm, rpm);
            float factor = normalizedTorqueCurve != null && normalizedTorqueCurve.length > 0
                ? Mathf.Max(0.2f, normalizedTorqueCurve.Evaluate(normalizedRpm))
                : 0.85f;
            return peakEngineTorqueNm * factor;
        }

        public float ComputeTotalMassKg(int passengerCount)
        {
            int clampedPassengers = Mathf.Clamp(passengerCount, 0, passengerCapacity);
            // Includes driver + cobrador (~145 kg) plus seated passengers.
            return emptyCurbMassKg + 145f + (clampedPassengers * passengerUnitMassKg);
        }

        public decimal GetFuelPricePerLiterKz()
        {
            return LuandaEconomyConstants.GetFuelPricePerLiterKz(fuelType);
        }

        /// <summary>
        /// Projects this ScriptableObject into a pure-C# <see cref="VehicleCatalogEntry"/> DTO
        /// for use in Quadradinho.Economy and UGS Cloud Code sync.
        /// </summary>
        public VehicleCatalogEntry ToCatalogEntry()
        {
            return new VehicleCatalogEntry(
                vehicleId: vehicleId,
                displayName: displayName,
                engineCode: engineCode,
                engineDisplacementCc: engineDisplacementCc,
                tier: tier,
                fuelType: fuelType,
                purchasePriceKz: purchasePriceKz,
                passengerCapacity: passengerCapacity,
                urbanLitersPer100Km: urbanConsumptionLitersPer100Km,
                defaultHasAC: hasFunctionalAC,
                supportsAcUpgrade: supportsAcUpgrade,
                isMotorSeladoEligible: isMotorSeladoEligible,
                wearRateMultiplier: wearRateMultiplier);
        }
    }
}
