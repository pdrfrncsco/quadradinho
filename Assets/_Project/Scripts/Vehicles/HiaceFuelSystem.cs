using System;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Connects Toyota Hiace H200 driving telemetry to real urban fuel consumption
    /// and Luanda 2026 fuel costs defined in VehicleSpecSO and Quadradinho.Economy.
    /// </summary>
    public sealed class HiaceFuelSystem : MonoBehaviour
    {
        [SerializeField]
        private VehicleSpecSO activeSpec;

        [SerializeField]
        private VehicleSpecSO[] availableSpecs = Array.Empty<VehicleSpecSO>();

        [SerializeField, Range(0, 15)]
        private int passengerCount = 8;

        [SerializeField]
        private bool isAcRunning;

        [SerializeField, Range(0.05f, 1f)]
        private float initialTankFillRatio = 1f;

        private int _activeSpecIndex;
        private float _crewEfficiencyMultiplier = 1f;
        private bool _hasAcRetrofit;
        private decimal? _dynamicFuelPriceOverrideKz;

        public VehicleSpecSO ActiveSpec => activeSpec;
        public VehicleSpecSO[] AvailableSpecs => availableSpecs;
        public float CrewEfficiencyMultiplier => _crewEfficiencyMultiplier;
        public bool HasFunctionalAcInstalled => (activeSpec != null && activeSpec.hasFunctionalAC) || _hasAcRetrofit;
        public decimal EffectiveFuelPricePerLiterKz => _dynamicFuelPriceOverrideKz ?? (activeSpec != null ? activeSpec.GetFuelPricePerLiterKz() : LuandaEconomyConstants.DieselPricePerLiterKz);
        public int PassengerCount => activeSpec != null ? Mathf.Clamp(passengerCount, 0, activeSpec.passengerCapacity) : 0;
        public bool IsAcRunning => isAcRunning && HasFunctionalAcInstalled;
        public float CurrentFuelLiters { get; private set; }
        public float TankCapacityLiters => activeSpec != null ? activeSpec.tankCapacityLiters : 70f;
        public float FuelRatio01 => TankCapacityLiters > 0f ? Mathf.Clamp01(CurrentFuelLiters / TankCapacityLiters) : 0f;
        public bool IsOutOfFuel => CurrentFuelLiters <= 0.0001f;

        public double DistanceTraveledKm { get; private set; }
        public double LitersConsumedTotal { get; private set; }
        public double InstantLitersPer100Km { get; private set; }
        public double InstantLitersPerHour { get; private set; }
        public double CurrentSpeedKmh { get; private set; }
        public float CurrentRoadGrade { get; private set; }
        public float CurrentSurfaceRollingMultiplier { get; private set; } = 1f;
        public bool IsDegradedSurfaceActive => CurrentSurfaceRollingMultiplier > 1.01f;
        public bool IsDownhillFuelCutoffActive { get; private set; }
        public float CurrentMassKg => activeSpec != null ? activeSpec.ComputeTotalMassKg(PassengerCount) : 2130f;
        public float CurrentMassRatio => activeSpec != null ? activeSpec.ComputeMassRatio(PassengerCount) : 1f;
        public double EffectiveIdleLitersPerHour => activeSpec != null
            ? activeSpec.idleConsumptionLitersPerHour + (IsAcRunning ? activeSpec.acExtraConsumptionLitersPerHour : 0f)
            : 0.85;
        public double AverageLitersPer100Km =>
            DistanceTraveledKm > 0.01 ? (LitersConsumedTotal / DistanceTraveledKm) * 100.0 : 0.0;
        public decimal TotalFuelCostKz { get; private set; }
        public decimal Projected220KmCostKz => activeSpec != null
            ? (decimal)FuelConsumptionCalculator.ComputeNominalLitersForDistance(
                activeSpec.urbanConsumptionLitersPer100Km,
                LuandaEconomyConstants.ReferenceDailyDistanceKm) * EffectiveFuelPricePerLiterKz
            : 0m;

        public event Action<VehicleSpecSO> OnSpecChanged;
        public event Action OnTelemetryUpdated;
        public event Action<float, decimal> OnRefueled;

        private void Awake()
        {
            if (activeSpec == null && availableSpecs != null && availableSpecs.Length > 0)
            {
                activeSpec = availableSpecs[0];
            }

            if (activeSpec != null && availableSpecs != null)
            {
                for (int i = 0; i < availableSpecs.Length; i++)
                {
                    if (availableSpecs[i] == activeSpec)
                    {
                        _activeSpecIndex = i;
                        break;
                    }
                }
            }

            CurrentFuelLiters = TankCapacityLiters * Mathf.Clamp01(initialTankFillRatio);
        }

        public void ConfigureSpecs(VehicleSpecSO initialSpec, VehicleSpecSO[] specs)
        {
            availableSpecs = specs ?? Array.Empty<VehicleSpecSO>();
            ApplySpec(initialSpec != null ? initialSpec : (availableSpecs.Length > 0 ? availableSpecs[0] : null), preserveFuelRatio: false);
        }

        public void ApplySpec(VehicleSpecSO newSpec, bool preserveFuelRatio = true)
        {
            if (newSpec == null)
            {
                return;
            }

            float ratio = preserveFuelRatio && TankCapacityLiters > 0f
                ? Mathf.Clamp01(CurrentFuelLiters / TankCapacityLiters)
                : Mathf.Clamp01(initialTankFillRatio);

            activeSpec = newSpec;
            if (availableSpecs != null)
            {
                for (int i = 0; i < availableSpecs.Length; i++)
                {
                    if (availableSpecs[i] == newSpec)
                    {
                        _activeSpecIndex = i;
                        break;
                    }
                }
            }

            CurrentFuelLiters = activeSpec.tankCapacityLiters * ratio;
            if (!HasFunctionalAcInstalled)
            {
                isAcRunning = false;
            }

            OnSpecChanged?.Invoke(activeSpec);
            OnTelemetryUpdated?.Invoke();
        }

        public void CycleSpec()
        {
            if (availableSpecs == null || availableSpecs.Length <= 1)
            {
                return;
            }

            _activeSpecIndex = (_activeSpecIndex + 1) % availableSpecs.Length;
            ApplySpec(availableSpecs[_activeSpecIndex], preserveFuelRatio: true);
        }

        public void SetPassengerCount(int count)
        {
            int cap = activeSpec != null ? activeSpec.passengerCapacity : 15;
            passengerCount = Mathf.Clamp(count, 0, cap);
            OnTelemetryUpdated?.Invoke();
        }

        public void CyclePassengerPreset()
        {
            int next = passengerCount < 5 ? 5 : (passengerCount < 10 ? 10 : (passengerCount < 15 ? 15 : 0));
            SetPassengerCount(next);
        }

        public void SetAcRetrofit(bool installed, bool turnOn = false)
        {
            _hasAcRetrofit = installed;
            if (!HasFunctionalAcInstalled)
            {
                isAcRunning = false;
            }
            else if (turnOn)
            {
                isAcRunning = true;
            }
            OnTelemetryUpdated?.Invoke();
        }

        public void ToggleAc()
        {
            if (HasFunctionalAcInstalled)
            {
                isAcRunning = !isAcRunning;
                OnTelemetryUpdated?.Invoke();
            }
        }

        public void RefuelFull()
        {
            float addedLiters = Mathf.Max(0f, TankCapacityLiters - CurrentFuelLiters);
            CurrentFuelLiters = TankCapacityLiters;
            if (addedLiters > 0.05f)
            {
                decimal costKz = (decimal)addedLiters * EffectiveFuelPricePerLiterKz;
                OnRefueled?.Invoke(addedLiters, costKz);
            }
            OnTelemetryUpdated?.Invoke();
        }

        public void ResetTripCounters()
        {
            DistanceTraveledKm = 0.0;
            LitersConsumedTotal = 0.0;
            InstantLitersPer100Km = 0.0;
            InstantLitersPerHour = 0.0;
            CurrentSpeedKmh = 0.0;
            CurrentRoadGrade = 0f;
            CurrentSurfaceRollingMultiplier = 1f;
            IsDownhillFuelCutoffActive = false;
            TotalFuelCostKz = 0m;
            OnTelemetryUpdated?.Invoke();
        }

        public void SetDynamicFuelPriceOverride(decimal? kzPerLiter)
        {
            _dynamicFuelPriceOverrideKz = kzPerLiter.HasValue && kzPerLiter.Value > 0m ? kzPerLiter : (decimal?)null;
            OnTelemetryUpdated?.Invoke();
        }

        public void SetCrewEfficiencyMultiplier(float multiplier)
        {
            _crewEfficiencyMultiplier = Mathf.Clamp(multiplier, 0.85f, 1.25f);
        }

        public void ConsumeStep(float speedKmh, float throttle01, float engineRpmNormalized01, float deltaTimeSeconds)
        {
            ConsumeStep(
                speedKmh,
                throttle01,
                engineRpmNormalized01,
                deltaTimeSeconds,
                roadGrade: 0f,
                massRatio: CurrentMassRatio,
                surfaceRollingResistanceMultiplier: 1f);
        }

        public void ConsumeStep(
            float speedKmh,
            float throttle01,
            float engineRpmNormalized01,
            float deltaTimeSeconds,
            float roadGrade,
            float massRatio = 1f,
            float surfaceRollingResistanceMultiplier = 1f)
        {
            if (activeSpec == null || deltaTimeSeconds <= 0f)
            {
                return;
            }

            CurrentSpeedKmh = Math.Max(0f, speedKmh);
            CurrentRoadGrade = Mathf.Clamp(roadGrade, -0.25f, 0.25f);
            CurrentSurfaceRollingMultiplier = Mathf.Clamp(surfaceRollingResistanceMultiplier, 0.85f, 1.60f);
            IsDownhillFuelCutoffActive = !IsOutOfFuel && FuelConsumptionCalculator.IsDownhillFuelCutoff(
                CurrentRoadGrade,
                throttle01,
                CurrentSpeedKmh);

            if (IsOutOfFuel)
            {
                InstantLitersPer100Km = 0.0;
                InstantLitersPerHour = 0.0;
                return;
            }

            float paxRatio = activeSpec.passengerCapacity > 0
                ? (float)PassengerCount / activeSpec.passengerCapacity
                : 0f;

            FuelStepResult step = FuelConsumptionCalculator.StepConsumption(
                activeSpec.fuelType,
                activeSpec.urbanConsumptionLitersPer100Km * _crewEfficiencyMultiplier,
                activeSpec.idleConsumptionLitersPerHour,
                activeSpec.acExtraConsumptionLitersPerHour,
                speedKmh,
                throttle01,
                engineRpmNormalized01,
                paxRatio,
                IsAcRunning,
                deltaTimeSeconds,
                CurrentRoadGrade,
                massRatio,
                CurrentSurfaceRollingMultiplier);

            double burned = Math.Min(CurrentFuelLiters, step.LitersConsumed);
            CurrentFuelLiters = Mathf.Max(0f, CurrentFuelLiters - (float)burned);
            DistanceTraveledKm += step.DistanceDeltaKm;
            LitersConsumedTotal += burned;
            InstantLitersPer100Km = step.InstantLitersPer100Km;
            InstantLitersPerHour = step.InstantLitersPerHour;
            TotalFuelCostKz += (decimal)burned * EffectiveFuelPricePerLiterKz;

            OnTelemetryUpdated?.Invoke();
        }
    }
}
