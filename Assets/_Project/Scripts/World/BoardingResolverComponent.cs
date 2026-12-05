using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Coordinates all bus stops along the active corridor (any of the 6 Luanda corridors),
    /// applies finite PvP corridor demand + IRDP fuel/market shocks + atmosphere,
    /// and routes end-of-day closure through <see cref="CompanyFleetSession.SubmitOperationalDayAsync"/>.
    /// </summary>
    public sealed class BoardingResolverComponent : MonoBehaviour
    {
        [SerializeField]
        private CorridorCatalogSO corridorCatalog;

        [SerializeField]
        private VehicleCatalogSO vehicleCatalog;

        [SerializeField]
        private string corridorName = "01_Circuito_Central";

        [SerializeField]
        private LuandaGameClock gameClock;

        [SerializeField]
        private Light directionalSunLight;

        [SerializeField]
        private AIConductorBehavior playerConductor;

        [SerializeField]
        private HiaceFuelSystem playerFuelSystem;

        [SerializeField]
        private VehicleQualityComponent playerQuality;

        [SerializeField]
        private StopZoneController[] stops = Array.Empty<StopZoneController>();

        public string CorridorName => corridorName;
        public string ActiveCorridorDisplayName { get; private set; } = "01 • Circuito Central";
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
            if (directionalSunLight == null)
            {
                directionalSunLight = FindAnyObjectByType<Light>();
            }
            if (playerFuelSystem != null)
            {
                if (playerQuality == null) playerQuality = playerFuelSystem.GetComponent<VehicleQualityComponent>();
                if (playerConductor == null) playerConductor = playerFuelSystem.GetComponent<AIConductorBehavior>();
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
            if (CompanyFleetSession.Catalog == null && vehicleCatalog != null)
            {
                CompanyFleetSession.Initialize(vehicleCatalog, CompanyFleetSession.CrewCatalog);
            }
            ApplyActiveCorridorConfiguration();
            SyncPlayerVehicleFromCompanySession();
        }

        public void BindRuntimeReferences(
            LuandaGameClock clock,
            AIConductorBehavior conductor,
            HiaceFuelSystem fuelSystem,
            VehicleQualityComponent quality,
            StopZoneController[] corridorStops,
            CorridorCatalogSO catalog = null,
            Light sunLight = null)
        {
            SubscribeStops(false);
            gameClock = clock;
            playerConductor = conductor;
            playerFuelSystem = fuelSystem;
            playerQuality = quality;
            stops = corridorStops ?? Array.Empty<StopZoneController>();
            if (catalog != null) corridorCatalog = catalog;
            if (sunLight != null) directionalSunLight = sunLight;
            SubscribeStops(true);
            ApplyActiveCorridorConfiguration();
            SyncPlayerVehicleFromCompanySession();
        }

        public void ApplyActiveCorridorConfiguration()
        {
            LuandaCorridorId corridorId = CompanyFleetSession.SelectedCorridor;
            CorridorDefinition def = MarketSimulationEngine.GetCorridor(corridorId);
            ActiveMarketShock shock = CompanyFleetSession.CurrentMarketShock;
            corridorName = def.Key;
            ActiveCorridorDisplayName = def.DisplayName;

            RouteCorridorSO corridorSo = corridorCatalog != null ? corridorCatalog.FindById(corridorId) : null;

            // Compute PvP finite corridor demand (Mechanic 6)
            Dictionary<LuandaCorridorId, int> dist = CompanyFleetSession.League.GetCorridorDistribution(
                corridorId, CompanyFleetSession.Garage.Fleet.Count);
            int competingFleets = dist.TryGetValue(corridorId, out int c) ? c : 12;

            double finiteDemandMult = MarketSimulationEngine.ComputeCorridorOccupancyMultiplier(
                def,
                CompanyFleetSession.ActiveVehicle,
                competingFleets,
                in shock);

            if (gameClock != null)
            {
                float startHour = corridorSo != null ? corridorSo.startHour : def.DefaultStartHour;
                gameClock.SetHour(startHour);
            }

            if (directionalSunLight != null && corridorSo != null)
            {
                directionalSunLight.color = corridorSo.sunColor;
                directionalSunLight.intensity = corridorSo.sunIntensity;
                directionalSunLight.transform.rotation = Quaternion.Euler(corridorSo.sunElevationDeg, -32f, 0f);
            }

            if (stops != null)
            {
                for (int i = 0; i < stops.Length; i++)
                {
                    StopZoneController stop = stops[i];
                    if (stop == null) continue;

                    string customStopName = corridorSo != null && corridorSo.stopNames != null && i < corridorSo.stopNames.Length
                        ? corridorSo.stopNames[i]
                        : (stop.StopSpec != null ? stop.StopSpec.displayName : $"Paragem {i + 1}");

                    decimal fare = corridorSo != null && corridorSo.baseFareKz > 0
                        ? corridorSo.baseFareKz
                        : def.RecommendedFareKz;

                    stop.SetCorridorOverrides(customStopName, fare);
                    stop.Spawner?.SetExternalDemandMultiplier((float)finiteDemandMult);
                }
            }

            if (playerFuelSystem != null && playerFuelSystem.ActiveSpec != null)
            {
                decimal shockedPrice = MarketSimulationEngine.GetEffectiveFuelPriceKz(
                    playerFuelSystem.ActiveSpec.fuelType, in shock);
                playerFuelSystem.SetDynamicFuelPriceOverride(shockedPrice);
            }

            LastStatusBannerPtAo = $"{def.DisplayName} ({competingFleets} companhias) • {shock.RadioHeadlinePtAo}";
            OnStatusBannerUpdated?.Invoke(LastStatusBannerPtAo);
        }

        public void SyncPlayerVehicleFromCompanySession()
        {
            FleetVehicleRecord active = CompanyFleetSession.ActiveVehicle;
            if (active == null)
            {
                return;
            }

            if (playerFuelSystem != null)
            {
                VehicleCatalogSO effectiveCatalog = CompanyFleetSession.Catalog != null
                    ? CompanyFleetSession.Catalog
                    : vehicleCatalog;

                VehicleSpecSO spec = effectiveCatalog != null
                    ? effectiveCatalog.FindById(active.Catalog.VehicleId)
                    : null;

                if (spec == null && playerFuelSystem.AvailableSpecs != null)
                {
                    VehicleSpecSO[] available = playerFuelSystem.AvailableSpecs;
                    for (int i = 0; i < available.Length; i++)
                    {
                        if (available[i] != null && string.Equals(
                                available[i].vehicleId, active.Catalog.VehicleId, StringComparison.OrdinalIgnoreCase))
                        {
                            spec = available[i];
                            break;
                        }
                    }
                }

                if (spec != null && playerFuelSystem.ActiveSpec != spec)
                {
                    playerFuelSystem.ApplySpec(spec, preserveFuelRatio: false);
                }

                ActiveMarketShock shock = CompanyFleetSession.CurrentMarketShock;
                decimal shockedPrice = MarketSimulationEngine.GetEffectiveFuelPriceKz(active.Catalog.FuelType, in shock);
                playerFuelSystem.SetDynamicFuelPriceOverride(shockedPrice);
            }

            if (playerQuality != null)
            {
                playerQuality.SyncFromFleetRecord(active);
            }

            if (playerConductor != null)
            {
                playerConductor.AssignCrew(
                    active.AssignedDriver,
                    active.AssignedConductor,
                    MarketSimulationEngine.GetPatraoTargetForLevel(CompanyFleetSession.ActiveClosureLevel));
            }
        }

        /// <summary>
        /// Submits End-of-Day closure asynchronously via <see cref="CompanyFleetSession.SubmitOperationalDayAsync"/>.
        /// Resolves immediately in-frame when running against LocalAuthoritativeGateway.
        /// </summary>
        public async Task<AuthoritativeDayClosureOutcome> CompleteOperationalDayAsync()
        {
            DailyClosureResult roadClosure = BuildRoadClosureSnapshot();
            double playerKm = playerFuelSystem != null ? playerFuelSystem.DistanceTraveledKm : 0.0;

            AuthoritativeDayClosureOutcome outcome =
                await CompanyFleetSession.SubmitOperationalDayAsync(roadClosure, playerKm);
            FinalizeDayPostSubmit(outcome);
            return outcome;
        }

        /// <summary>
        /// Synchronous helper returning immediately when local fallback completes synchronously.
        /// </summary>
        public DailyClosureResult CompleteOperationalDay()
        {
            Task<AuthoritativeDayClosureOutcome> task = CompleteOperationalDayAsync();
            return task.IsCompletedSuccessfully
                ? task.Result.EffectiveClosure
                : BuildRoadClosureSnapshot();
        }

        private DailyClosureResult BuildRoadClosureSnapshot()
        {
            return playerConductor != null
                ? playerConductor.BuildDailyClosureResult()
                : DailyClosureService.ComputeReferenceDayClosure(
                    FuelType.Diesel,
                    LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                    default,
                    default);
        }

        private void FinalizeDayPostSubmit(AuthoritativeDayClosureOutcome outcome)
        {
            playerConductor?.ResetDailyLog();
            playerFuelSystem?.ResetTripCounters();
            ApplyActiveCorridorConfiguration();
            OnDayClosed?.Invoke(outcome.EffectiveClosure, outcome.EventsPtAo);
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
