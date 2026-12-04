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
        public float curbWeightKg = 2130f;
        [Min(40f)]
        public float averagePassengerWeightKg = 75f;
        [Tooltip("Deslocamento total do Centro de Massa entre 0 passageiros e lotação máxima.")]
        public Vector3 fullLoadCenterOfMassShift = new Vector3(0f, 0.08f, -0.18f);

        [HideInInspector, Min(1000f)]
        public float emptyCurbMassKg = 1985f;
        [HideInInspector, Min(40f)]
        public float passengerUnitMassKg = 75f;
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
        public float peakTorqueNm = 300f;
        [HideInInspector, Min(80f)]
        public float peakEngineTorqueNm = 300f;
        public AnimationCurve normalizedTorqueCurve = new AnimationCurve(
            new Keyframe(0.00f, 0.72f),
            new Keyframe(0.18f, 0.96f),
            new Keyframe(0.38f, 1.00f),
            new Keyframe(0.72f, 0.82f),
            new Keyframe(1.00f, 0.52f));
        public AnimationCurve torqueBySpeedRatio = new AnimationCurve(
            new Keyframe(0.00f, 1.00f),
            new Keyframe(0.20f, 1.02f),
            new Keyframe(0.37f, 0.96f),
            new Keyframe(0.65f, 0.78f),
            new Keyframe(0.90f, 0.56f),
            new Keyframe(1.00f, 0.42f));
        [Range(0f, 1.5f)]
        public float hillAssistFactor = 0.85f;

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

        public float ResolveCurbWeightKg()
        {
            if (Mathf.Approximately(curbWeightKg, 2130f) && !Mathf.Approximately(emptyCurbMassKg, 1985f))
            {
                return Mathf.Max(1000f, emptyCurbMassKg + 145f);
            }

            return curbWeightKg > 0f ? curbWeightKg : Mathf.Max(1000f, emptyCurbMassKg + 145f);
        }

        public float ResolvePassengerWeightKg()
        {
            if (Mathf.Approximately(averagePassengerWeightKg, 75f) && !Mathf.Approximately(passengerUnitMassKg, 75f))
            {
                return Mathf.Max(40f, passengerUnitMassKg);
            }

            return averagePassengerWeightKg > 0f ? averagePassengerWeightKg : Mathf.Max(40f, passengerUnitMassKg);
        }

        public float ResolvePeakTorqueNm()
        {
            if (Mathf.Approximately(peakTorqueNm, 300f) && !Mathf.Approximately(peakEngineTorqueNm, 300f))
            {
                return Mathf.Max(80f, peakEngineTorqueNm);
            }

            return peakTorqueNm > 0f ? peakTorqueNm : Mathf.Max(80f, peakEngineTorqueNm);
        }

        public float EvaluateEngineTorqueNm(float rpm, float forwardSpeedRatio01 = 0f)
        {
            float normalizedRpm = Mathf.InverseLerp(idleRpm, redlineRpm, rpm);
            float rpmFactor = normalizedTorqueCurve != null && normalizedTorqueCurve.length > 0
                ? Mathf.Max(0.2f, normalizedTorqueCurve.Evaluate(normalizedRpm))
                : 0.85f;
            float speedFactor = torqueBySpeedRatio != null && torqueBySpeedRatio.length > 0
                ? Mathf.Max(0.30f, torqueBySpeedRatio.Evaluate(Mathf.Clamp01(forwardSpeedRatio01)))
                : 1.0f;
            return ResolvePeakTorqueNm() * rpmFactor * speedFactor;
        }

        public float ComputeTotalMassKg(int passengerCount)
        {
            int clampedPassengers = Mathf.Clamp(passengerCount, 0, passengerCapacity);
            return ResolveCurbWeightKg() + (clampedPassengers * ResolvePassengerWeightKg());
        }

        public float ComputeMassRatio(int passengerCount)
        {
            float curbKg = Mathf.Max(1000f, ResolveCurbWeightKg());
            return ComputeTotalMassKg(passengerCount) / curbKg;
        }

        public Vector3 ComputeCenterOfMassOffset(int passengerCount)
        {
            float fillRatio = passengerCapacity > 0
                ? Mathf.Clamp01((float)Mathf.Clamp(passengerCount, 0, passengerCapacity) / passengerCapacity)
                : 0f;
            return centerOfMassOffset + (fullLoadCenterOfMassShift * fillRatio);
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
