using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Holds the active runtime session bridge between scenes (Garage <-> Via) and
    /// routes authoritative economy mutations through <see cref="IBackendEconomyGateway"/>.
    /// Strictly cleared on SubsystemRegistration for Unity 6.6 Fast Enter Play Mode compatibility.
    /// Never uses PlayerPrefs as authoritative store for currency, fleet ownership, or market share.
    /// </summary>
    public static class CompanyFleetSession
    {
        public const decimal DefaultStartingCapitalKz = 18_500_000m;
        public const string DefaultCompanyName = "Companhia Quadradinho (Luanda)";

        private static GarageOperationsService _garageService;
        private static AsyncLeagueService _leagueService;
        private static IBackendEconomyGateway _backendGateway;
        private static string _activeVehicleInstanceId;
        private static VehicleCatalogSO _catalogAsset;
        private static CrewCatalogSO _crewCatalogAsset;
        private static DailyClosureResult? _lastClosureResult;
        private static List<string> _lastDayEventsPtAo;

        private static LuandaCorridorId _selectedCorridor = LuandaCorridorId.CircuitoCentral;
        private static ClosureLevel _closureLevel = ClosureLevel.Standard;
        private static ShortRoutePolicy _shortRoutePolicy = ShortRoutePolicy.FullRoute;
        private static ActiveMarketShock _currentMarketShock = ActiveMarketShock.CalmDay(1);
        private static bool _enableOfflinePersistence = true;
        private static bool _pendingRoadClosureNotice;

        public static event Action OnSessionUpdated;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _garageService = null;
            _leagueService = null;
            _backendGateway = null;
            _activeVehicleInstanceId = null;
            _catalogAsset = null;
            _crewCatalogAsset = null;
            _lastClosureResult = null;
            _lastDayEventsPtAo = null;
            _selectedCorridor = LuandaCorridorId.CircuitoCentral;
            _closureLevel = ClosureLevel.Standard;
            _shortRoutePolicy = ShortRoutePolicy.FullRoute;
            _currentMarketShock = ActiveMarketShock.CalmDay(1);
            _enableOfflinePersistence = true;
            _pendingRoadClosureNotice = false;
            OnSessionUpdated = null;
        }

        public static bool EnableOfflinePersistence
        {
            get => _enableOfflinePersistence;
            set => _enableOfflinePersistence = value;
        }

        public static bool HasPendingRoadClosureNotice => _pendingRoadClosureNotice;

        public static GarageOperationsService Garage
        {
            get
            {
                EnsureInitialized();
                return _garageService;
            }
        }

        public static AsyncLeagueService League
        {
            get
            {
                EnsureInitialized();
                return _leagueService;
            }
        }

        public static IBackendEconomyGateway Backend
        {
            get
            {
                EnsureInitialized();
                return _backendGateway;
            }
        }

        public static string ActiveVehicleInstanceId
        {
            get
            {
                EnsureInitialized();
                return _activeVehicleInstanceId;
            }
            set
            {
                EnsureInitialized();
                _activeVehicleInstanceId = value;
                NotifyChanged();
            }
        }

        public static FleetVehicleRecord ActiveVehicle =>
            Garage.FindVehicle(ActiveVehicleInstanceId);

        public static VehicleCatalogSO Catalog => _catalogAsset;
        public static CrewCatalogSO CrewCatalog => _crewCatalogAsset;
        public static DailyClosureResult? LastClosureResult => _lastClosureResult;
        public static IReadOnlyList<string> LastDayEventsPtAo => _lastDayEventsPtAo;

        public static LuandaCorridorId SelectedCorridor
        {
            get
            {
                EnsureInitialized();
                return _selectedCorridor;
            }
        }

        public static ClosureLevel ActiveClosureLevel
        {
            get
            {
                EnsureInitialized();
                return _closureLevel;
            }
        }

        public static ShortRoutePolicy ActiveShortRoutePolicy
        {
            get
            {
                EnsureInitialized();
                return _shortRoutePolicy;
            }
        }

        public static ActiveMarketShock CurrentMarketShock
        {
            get
            {
                EnsureInitialized();
                return _currentMarketShock;
            }
        }

        public static void Initialize(VehicleCatalogSO vehicleCatalog, CrewCatalogSO crewCatalog, decimal? startingCashKz = null)
        {
            if (vehicleCatalog != null) _catalogAsset = vehicleCatalog;
            if (crewCatalog != null) _crewCatalogAsset = crewCatalog;

            if (_garageService == null)
            {
                _garageService = new GarageOperationsService(startingCashKz ?? DefaultStartingCapitalKz);
                _leagueService = new AsyncLeagueService();
                _backendGateway ??= new LocalAuthoritativeGateway();

                string restoredActiveId = null;
                LuandaCorridorId restoredCorridor = LuandaCorridorId.CircuitoCentral;
                ClosureLevel restoredClosure = ClosureLevel.Standard;
                ShortRoutePolicy restoredShortPolicy = ShortRoutePolicy.FullRoute;

                bool restored = _enableOfflinePersistence && !startingCashKz.HasValue && LocalCompanySnapshotCache.TryRestore(
                    _catalogAsset,
                    _crewCatalogAsset,
                    _garageService,
                    out restoredActiveId,
                    out restoredCorridor,
                    out restoredClosure,
                    out restoredShortPolicy);

                if (restored)
                {
                    _activeVehicleInstanceId = restoredActiveId;
                    _selectedCorridor = restoredCorridor;
                    _closureLevel = restoredClosure;
                    _shortRoutePolicy = restoredShortPolicy;
                    _currentMarketShock = MarketSimulationEngine.RollDailyMarketShock(_garageService.CurrentDayNumber);
                }
                else
                {
                    _currentMarketShock = MarketSimulationEngine.RollDailyMarketShock(_garageService.CurrentDayNumber);
                    SeedStarterFleet();
                }
            }

            NotifyChanged();
        }

        public static void RegisterBackendGateway(IBackendEconomyGateway gateway)
        {
            if (gateway != null)
            {
                _backendGateway = gateway;
                NotifyChanged();
            }
        }

        public static void SetActiveVehicle(string instanceId)
        {
            FleetVehicleRecord found = Garage.FindVehicle(instanceId);
            if (found != null)
            {
                _activeVehicleInstanceId = instanceId;
                NotifyChanged();
            }
        }

        public static void SetOperationalPlan(
            LuandaCorridorId corridor,
            ClosureLevel closureLevel,
            ShortRoutePolicy shortPolicy)
        {
            EnsureInitialized();
            _selectedCorridor = corridor;
            _closureLevel = closureLevel;
            _shortRoutePolicy = shortPolicy;
            NotifyChanged();
        }

        public static void SetCorridor(LuandaCorridorId corridor)
        {
            EnsureInitialized();
            _selectedCorridor = corridor;
            NotifyChanged();
        }

        public static void RecordLastClosure(in DailyClosureResult closure, IReadOnlyList<string> eventsPtAo = null)
        {
            _lastClosureResult = closure;
            _lastDayEventsPtAo = eventsPtAo != null ? new List<string>(eventsPtAo) : null;
            NotifyChanged();
        }

        public static void ApplyMarketShock(in ActiveMarketShock shock)
        {
            _currentMarketShock = shock;
            NotifyChanged();
        }

        /// <summary>
        /// Submits the end-of-day closure through the active authoritative backend gateway
        /// (UGS Cloud Code or deterministic Local Simulator fallback), advancing league rankings and market shocks.
        /// </summary>
        public static async Task<AuthoritativeDayClosureOutcome> SubmitOperationalDayAsync(
            DailyClosureResult roadTelemetryClosure,
            double playerDistanceKm)
        {
            EnsureInitialized();
            var submission = new DayClosureSubmission(
                ActiveVehicleInstanceId,
                _selectedCorridor,
                _closureLevel,
                _shortRoutePolicy,
                roadTelemetryClosure,
                playerDistanceKm);

            BackendGatewayResult<AuthoritativeDayClosureOutcome> resp = await Backend.SubmitDayClosureAsync(
                Garage, League, _currentMarketShock, submission);

            AuthoritativeDayClosureOutcome outcome = resp.Payload;
            _currentMarketShock = outcome.NextDayShock;
            _lastClosureResult = outcome.EffectiveClosure;
            _lastDayEventsPtAo = outcome.EventsPtAo;
            _pendingRoadClosureNotice = true;
            PersistLocalSnapshot();
            NotifyChanged();
            return outcome;
        }

        public static void PersistLocalSnapshot()
        {
            if (!_enableOfflinePersistence || _garageService == null)
            {
                return;
            }

            LocalCompanySnapshotCache.Save(
                _garageService,
                _activeVehicleInstanceId,
                _selectedCorridor,
                _closureLevel,
                _shortRoutePolicy);
        }

        public static void ConfirmRoadClosureAndPersist()
        {
            PersistLocalSnapshot();
            _pendingRoadClosureNotice = true;
            NotifyChanged();
        }

        public static bool ConsumePendingRoadClosureNotice()
        {
            bool hadPending = _pendingRoadClosureNotice;
            _pendingRoadClosureNotice = false;
            return hadPending;
        }

        public static void SyncAuthoritativeBalanceFromCloud(decimal balanceKz, int dayNumber)
        {
            EnsureInitialized();
            _garageService.ApplyAuthoritativeCloudState(balanceKz, dayNumber);
            PersistLocalSnapshot();
            NotifyChanged();
        }

        public static void NotifyChanged()
        {
            OnSessionUpdated?.Invoke();
        }

        /// <summary>
        /// Forces a clean fresh company state (used by integration tests and New Game flow).
        /// </summary>
        public static void ResetForNewCampaign(VehicleCatalogSO vehicleCatalog, CrewCatalogSO crewCatalog, decimal startingCashKz)
        {
            _catalogAsset = vehicleCatalog;
            _crewCatalogAsset = crewCatalog;
            _enableOfflinePersistence = false;
            LocalCompanySnapshotCache.Clear();
            _garageService = new GarageOperationsService(startingCashKz);
            _leagueService = new AsyncLeagueService();
            _backendGateway = new LocalAuthoritativeGateway();
            _selectedCorridor = LuandaCorridorId.CircuitoCentral;
            _closureLevel = ClosureLevel.Standard;
            _shortRoutePolicy = ShortRoutePolicy.FullRoute;
            _currentMarketShock = MarketSimulationEngine.RollDailyMarketShock(1);
            _lastClosureResult = null;
            _lastDayEventsPtAo = null;
            _pendingRoadClosureNotice = false;
            SeedStarterFleet();
            NotifyChanged();
        }

        private static void EnsureInitialized()
        {
            if (_garageService != null)
            {
                return;
            }

            _garageService = new GarageOperationsService(DefaultStartingCapitalKz);
            _leagueService = new AsyncLeagueService();
            _backendGateway = new LocalAuthoritativeGateway();
            _currentMarketShock = MarketSimulationEngine.RollDailyMarketShock(1);
            SeedStarterFleet();
        }

        private static void SeedStarterFleet()
        {
            VehicleSpecSO starterSpec = _catalogAsset != null
                ? (_catalogAsset.FindById("hiace_h200_2kd") ?? (_catalogAsset.vehicles != null && _catalogAsset.vehicles.Length > 0 ? _catalogAsset.vehicles[0] : null))
                : null;

            VehicleCatalogEntry entry = starterSpec != null
                ? starterSpec.ToCatalogEntry()
                : new VehicleCatalogEntry(
                    vehicleId: "hiace_h200_2kd",
                    displayName: "Toyota Hiace H200 (2KD-FTV Diesel)",
                    engineCode: "2KD-FTV 2.5L D-4D",
                    engineDisplacementCc: 2494,
                    tier: VehicleTier.Tier2_Standard,
                    fuelType: FuelType.Diesel,
                    purchasePriceKz: 13_500_000m,
                    passengerCapacity: 15,
                    urbanLitersPer100Km: 11.5,
                    defaultHasAC: false,
                    supportsAcUpgrade: true,
                    isMotorSeladoEligible: false);

            FleetVehicleRecord starter = _garageService.GrantStarterVehicle(entry, "LD-24-01-GX");
            _activeVehicleInstanceId = starter.InstanceId;
        }
    }
}
