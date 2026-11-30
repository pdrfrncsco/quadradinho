using System;
using System.Collections.Generic;
using UnityEngine;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Coordinates all bus stops along the active corridor and links the player vehicle's
    /// road shift to <see cref="CompanyFleetSession"/> and End-of-Day closure flow.
    /// </summary>
    public sealed class BoardingResolverComponent : MonoBehaviour
    {
        [SerializeField]
        private string corridorName = "01_Circuito_Central";

        [SerializeField]
        private LuandaGameClock gameClock;

        [SerializeField]
        private AIConductorBehavior playerConductor;

        [SerializeField]
        private HiaceFuelSystem playerFuelSystem;

        [SerializeField]
        private VehicleQualityComponent playerQuality;

        [SerializeField]
        private StopZoneController[] stops = Array.Empty<StopZoneController>();

        public string CorridorName => corridorName;
        public string LastStatusBannerPtAo { get; private set; } = "Circuito Central activo — pare nas paragens para embarcar.";
        public IReadOnlyList<StopZoneController> Stops => stops;

        public event Action<string> OnStatusBannerUpdated;
        public event Action<DailyClosureResult, List<string>> OnDayClosed;

        private void Awake()
        {
            if (stops == null || stops.Length == 0)
            {
                stops = FindObjectsByType<StopZoneController>();
            }
        }

        private void OnEnable()
        {
            SubscribeStops(true);
        }

        private void OnDisable()
        {
            SubscribeStops(false);
        }

        private void Start()
        {
            SyncPlayerVehicleFromCompanySession();
        }

        public void BindRuntimeReferences(
            LuandaGameClock clock,
            AIConductorBehavior conductor,
            HiaceFuelSystem fuelSystem,
            VehicleQualityComponent quality,
            StopZoneController[] corridorStops)
        {
            SubscribeStops(false);
            gameClock = clock;
            playerConductor = conductor;
            playerFuelSystem = fuelSystem;
            playerQuality = quality;
            stops = corridorStops ?? Array.Empty<StopZoneController>();
            SubscribeStops(true);
            SyncPlayerVehicleFromCompanySession();
        }

        private void SubscribeStops(bool subscribe)
        {
            if (stops == null) return;
            for (int i = 0; i < stops.Length; i++)
            {
                if (stops[i] == null) continue;
                stops[i].OnPlayerBoardingResolved -= HandlePlayerBoarding;
                if (subscribe)
                {
                    stops[i].OnPlayerBoardingResolved += HandlePlayerBoarding;
                }
            }
        }

        public void SyncPlayerVehicleFromCompanySession()
        {
            FleetVehicleRecord active = CompanyFleetSession.ActiveVehicle;
            if (active == null)
            {
                return;
            }

            if (playerFuelSystem != null && CompanyFleetSession.Catalog != null)
            {
                VehicleSpecSO spec = CompanyFleetSession.Catalog.FindById(active.Catalog.VehicleId);
                if (spec != null && playerFuelSystem.ActiveSpec != spec)
                {
                    playerFuelSystem.ApplySpec(spec, preserveFuelRatio: false);
                }
            }

            if (playerQuality != null)
            {
                playerQuality.SyncFromFleetRecord(active);
            }

            if (playerConductor != null)
            {
                playerConductor.AssignCrew(active.AssignedDriver, active.AssignedConductor);
            }
        }

        /// <summary>
        /// Triggers End-of-Day closure: builds the <see cref="DailyClosureResult"/> from road telemetry,
        /// persists into <see cref="CompanyFleetSession"/>, advances AI fleet + crew retention,
        /// and broadcasts the summary to UI.
        /// </summary>
        public DailyClosureResult CompleteOperationalDay()
        {
            DailyClosureResult closure = playerConductor != null
                ? playerConductor.BuildDailyClosureResult()
                : DailyClosureService.ComputeReferenceDayClosure(
                    FuelType.Diesel,
                    LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                    default,
                    default);

            double playerKm = playerFuelSystem != null ? playerFuelSystem.DistanceTraveledKm : 0.0;
            List<string> fleetEvents = CompanyFleetSession.Garage.FinalizeOperationalDay(
                CompanyFleetSession.ActiveVehicleInstanceId,
                in closure,
                playerKm);

            CompanyFleetSession.RecordLastClosure(in closure);
            playerConductor?.ResetDailyLog();
            playerFuelSystem?.ResetTripCounters();

            OnDayClosed?.Invoke(closure, fleetEvents);
            return closure;
        }

        private void HandlePlayerBoarding(string stopName, int boardedCount, int qualityIndex)
        {
            if (boardedCount > 0)
            {
                LastStatusBannerPtAo = $"{stopName}: +{boardedCount} passageiros (Qualidade {qualityIndex})";
            }
            else
            {
                LastStatusBannerPtAo = $"{stopName}: lotação esgotada ou sem passageiros disponíveis.";
            }

            OnStatusBannerUpdated?.Invoke(LastStatusBannerPtAo);
        }
    }
}
