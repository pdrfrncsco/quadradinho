using System;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Holds the active runtime session bridge between scenes (Garage <-> Via), wrapping
    /// the pure-C# <see cref="GarageOperationsService"/>.
    /// Strictly cleared on SubsystemRegistration for Unity 6.6 Fast Enter Play Mode compatibility.
    /// Never uses PlayerPrefs as authoritative store for currency or fleet ownership.
    /// </summary>
    public static class CompanyFleetSession
    {
        public const decimal DefaultStartingCapitalKz = 18_500_000m;

        private static GarageOperationsService _garageService;
        private static string _activeVehicleInstanceId;
        private static VehicleCatalogSO _catalogAsset;
        private static CrewCatalogSO _crewCatalogAsset;
        private static DailyClosureResult? _lastClosureResult;

        public static event Action OnSessionUpdated;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _garageService = null;
            _activeVehicleInstanceId = null;
            _catalogAsset = null;
            _crewCatalogAsset = null;
            _lastClosureResult = null;
            OnSessionUpdated = null;
        }

        public static GarageOperationsService Garage
        {
            get
            {
                EnsureInitialized();
                return _garageService;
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

        public static void Initialize(VehicleCatalogSO vehicleCatalog, CrewCatalogSO crewCatalog, decimal? startingCashKz = null)
        {
            _catalogAsset = vehicleCatalog;
            _crewCatalogAsset = crewCatalog;

            if (_garageService == null)
            {
                _garageService = new GarageOperationsService(startingCashKz ?? DefaultStartingCapitalKz);
                SeedStarterFleet();
            }

            NotifyChanged();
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

        public static void RecordLastClosure(in DailyClosureResult closure)
        {
            _lastClosureResult = closure;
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
            _garageService = new GarageOperationsService(startingCashKz);
            _lastClosureResult = null;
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
