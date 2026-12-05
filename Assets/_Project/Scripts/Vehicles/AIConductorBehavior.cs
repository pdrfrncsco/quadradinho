using System;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// AI & crew conductor controller managing sliding door state, fare collection (300 Kz/pax),
    /// trip counting, lotador tips, and end-of-day <see cref="DailyClosureService"/> summaries.
    /// </summary>
    [RequireComponent(typeof(HiaceFuelSystem))]
    public sealed class AIConductorBehavior : MonoBehaviour
    {
        [SerializeField]
        private HiaceFuelSystem fuelSystem;

        [SerializeField]
        private VehicleQualityComponent qualityComponent;

        private CrewContract _driverContract;
        private CrewContract _conductorContract;

        public bool IsDoorOpen { get; private set; }
        public string ActiveStopName { get; private set; } = string.Empty;
        public int DailyTripsCompleted { get; private set; }
        public int DailyPassengersCarried { get; private set; }
        public decimal DailyGrossCollectedKz { get; private set; }
        public decimal DailyLotadorCostKz { get; private set; }
        public decimal DailyFinesKz { get; private set; }
        public decimal DailyPatraoTargetKz { get; private set; } = LuandaEconomyConstants.DefaultPatraoDailyClosureKz;

        public CrewContract DriverContract => _driverContract;
        public CrewContract ConductorContract => _conductorContract;

        public event Action OnCrewTelemetryUpdated;
        public event Action<string> OnCrewAnnouncementPtAo;
        public event Action<bool> OnSlidingDoorStateChanged;
        public event Action<int, decimal> OnFareCollected;
        public event Action<int> OnPassengersDisembarked;

        private void Awake()
        {
            if (fuelSystem == null) fuelSystem = GetComponent<HiaceFuelSystem>();
            if (qualityComponent == null) qualityComponent = GetComponent<VehicleQualityComponent>();
        }

        public void AssignCrew(CrewContract driver, CrewContract conductor, decimal patraoTargetKz = 50_000m)
        {
            _driverContract = driver;
            _conductorContract = conductor;
            DailyPatraoTargetKz = patraoTargetKz > 0m ? patraoTargetKz : LuandaEconomyConstants.DefaultPatraoDailyClosureKz;

            if (fuelSystem != null)
            {
                float efficiencyMult = driver.IsAssigned ? (float)driver.GetConsumptionMultiplier() : 1f;
                fuelSystem.SetCrewEfficiencyMultiplier(efficiencyMult);
            }

            OnCrewTelemetryUpdated?.Invoke();
        }

        public void OpenSlidingDoor(string stopName)
        {
            bool changed = !IsDoorOpen;
            IsDoorOpen = true;
            ActiveStopName = stopName ?? string.Empty;
            if (changed)
            {
                OnSlidingDoorStateChanged?.Invoke(true);
            }
            OnCrewTelemetryUpdated?.Invoke();
        }

        public void CloseSlidingDoor()
        {
            bool changed = IsDoorOpen;
            IsDoorOpen = false;
            ActiveStopName = string.Empty;
            if (changed)
            {
                OnSlidingDoorStateChanged?.Invoke(false);
            }
            OnCrewTelemetryUpdated?.Invoke();
        }

        public bool ToggleSlidingDoor(string stopName = "")
        {
            if (IsDoorOpen)
            {
                CloseSlidingDoor();
                return false;
            }

            OpenSlidingDoor(stopName);
            return true;
        }

        public int BoardPassengers(int requestedCount, decimal farePerPassengerKz, bool lotadorAssisted)
        {
            if (fuelSystem == null || fuelSystem.ActiveSpec == null || requestedCount <= 0)
            {
                return 0;
            }

            int capacity = fuelSystem.ActiveSpec.passengerCapacity;
            int openSeats = Mathf.Max(0, capacity - fuelSystem.PassengerCount);
            int boarded = Mathf.Min(requestedCount, openSeats);
            if (boarded <= 0)
            {
                return 0;
            }

            fuelSystem.SetPassengerCount(fuelSystem.PassengerCount + boarded);
            DailyPassengersCarried += boarded;
            decimal collected = boarded * (farePerPassengerKz > 0m ? farePerPassengerKz : LuandaEconomyConstants.FarePerPassengerKz);
            DailyGrossCollectedKz += collected;

            if (lotadorAssisted && DailyLotadorCostKz < LuandaEconomyConstants.DefaultLotadorDailyCostKz)
            {
                // Incremental tip per lotador-assisted boarding up to the ~3,000 Kz/day benchmark
                DailyLotadorCostKz = Math.Min(
                    LuandaEconomyConstants.DefaultLotadorDailyCostKz,
                    DailyLotadorCostKz + 500m);
            }

            string callout = boarded == 1
                ? $"Cobrador: +1 passageiro ({collected:N0} Kz)."
                : $"Cobrador: +{boarded} passageiros ({collected:N0} Kz).";
            OnFareCollected?.Invoke(boarded, collected);
            OnCrewAnnouncementPtAo?.Invoke(callout);
            OnCrewTelemetryUpdated?.Invoke();
            return boarded;
        }

        public int DisembarkPassengers(int dropCount, bool countsAsCompletedTrip = true)
        {
            if (fuelSystem == null)
            {
                return 0;
            }

            int current = fuelSystem.PassengerCount;
            if (current <= 0)
            {
                return 0;
            }

            int disembarked = dropCount < 0 ? current : Mathf.Min(current, dropCount);
            if (disembarked <= 0)
            {
                return 0;
            }

            fuelSystem.SetPassengerCount(current - disembarked);
            if (countsAsCompletedTrip)
            {
                DailyTripsCompleted++;
            }

            OnPassengersDisembarked?.Invoke(disembarked);
            OnCrewAnnouncementPtAo?.Invoke($"Cobrador: desceram {disembarked} passageiros.");
            OnCrewTelemetryUpdated?.Invoke();
            return disembarked;
        }

        public void RecordFine(decimal amountKz, string reasonPtAo)
        {
            if (amountKz <= 0m) return;
            DailyFinesKz += amountKz;
            OnCrewAnnouncementPtAo?.Invoke($"Multa registada: {amountKz:N0} Kz ({reasonPtAo}).");
            OnCrewTelemetryUpdated?.Invoke();
        }

        public void ResetDailyLog()
        {
            DailyTripsCompleted = 0;
            DailyPassengersCarried = 0;
            DailyGrossCollectedKz = 0m;
            DailyLotadorCostKz = 0m;
            DailyFinesKz = 0m;
            OnCrewTelemetryUpdated?.Invoke();
        }

        /// <summary>
        /// Computes the end-of-day financial closure using the authoritative <see cref="DailyClosureService"/>.
        /// Uses actual trips + passengers carried on the road today.
        /// </summary>
        public DailyClosureResult BuildDailyClosureResult()
        {
            VehicleSpecSO spec = fuelSystem != null ? fuelSystem.ActiveSpec : null;
            FuelType fuelType = spec != null ? spec.fuelType : FuelType.Diesel;
            double baseL100 = spec != null ? spec.urbanConsumptionLitersPer100Km : LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km;
            double distKm = fuelSystem != null ? fuelSystem.DistanceTraveledKm : 0.0;
            double? actualLiters = fuelSystem != null && fuelSystem.LitersConsumedTotal > 0.0
                ? fuelSystem.LitersConsumedTotal
                : (double?)null;

            int effectiveTrips = Math.Max(1, DailyTripsCompleted);
            double avgPax = DailyPassengersCarried > 0
                ? (double)DailyPassengersCarried / effectiveTrips
                : 0.0;

            var input = new DailyClosureInput(
                tripCount: effectiveTrips,
                averagePassengersPerTrip: avgPax,
                fuelType: fuelType,
                baseUrbanLitersPer100Km: baseL100,
                distanceDrivenKm: distKm,
                patraoClosureKz: DailyPatraoTargetKz,
                lotadorCostKz: DailyLotadorCostKz,
                finesKz: DailyFinesKz,
                driver: _driverContract,
                conductor: _conductorContract,
                actualFuelLitersOverride: actualLiters,
                fuelPricePerLiterOverrideKz: fuelSystem != null ? fuelSystem.EffectiveFuelPricePerLiterKz : (decimal?)null);

            return DailyClosureService.ComputeClosure(in input);
        }
    }
}
