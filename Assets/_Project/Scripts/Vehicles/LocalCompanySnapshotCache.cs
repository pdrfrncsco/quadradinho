using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Local offline persistence cache (PlayerPrefs JSON) used strictly as a fallback when
    /// UGS Cloud Code / Cloud Save Protected is unreachable or offline during Phase 1 mobile play.
    /// UGS Cloud Code remains authoritative whenever online.
    /// </summary>
    public static class LocalCompanySnapshotCache
    {
        public const string PlayerPrefsKey = "quadradinho_company_cache_v1";

        [Serializable]
        private sealed class CachedCompanySnapshot
        {
            public int version = 1;
            public string companyBalanceKz = "18500000";
            public int currentDayNumber = 1;
            public string activeVehicleInstanceId = string.Empty;
            public int selectedCorridor = (int)LuandaCorridorId.CircuitoCentral;
            public int closureLevel = (int)ClosureLevel.Standard;
            public int shortRoutePolicy = (int)ShortRoutePolicy.FullRoute;
            public List<CachedVehicleRecord> fleet = new List<CachedVehicleRecord>();
        }

        [Serializable]
        private sealed class CachedVehicleRecord
        {
            public string instanceId = string.Empty;
            public string vehicleId = string.Empty;
            public string plateNumber = "LD-24-01-GX";
            public int mechanicalHealth = 72;
            public int acCondition;
            public int cleanliness = 68;
            public int paintAndCompliance = 70;
            public int reputation = 65;
            public bool hasAcInstalled;
            public bool hasMotorSelado;
            public double odometerKm;
            public int cumulativeTrips;
            public bool hasLotadorActive;
            public bool potLicensed;
            public bool ivmPaid;
            public bool sorcaInsured;
            public bool inspectionValid;
            public string driverMemberId = string.Empty;
            public string conductorMemberId = string.Empty;
        }

        public static bool HasSavedSnapshot()
        {
            return PlayerPrefs.HasKey(PlayerPrefsKey) && !string.IsNullOrWhiteSpace(PlayerPrefs.GetString(PlayerPrefsKey));
        }

        public static void Save(
            GarageOperationsService garage,
            string activeVehicleInstanceId,
            LuandaCorridorId corridor,
            ClosureLevel closureLevel,
            ShortRoutePolicy shortPolicy)
        {
            if (garage == null)
            {
                return;
            }

            var snapshot = new CachedCompanySnapshot
            {
                companyBalanceKz = garage.CompanyBalanceKz.ToString(CultureInfo.InvariantCulture),
                currentDayNumber = garage.CurrentDayNumber,
                activeVehicleInstanceId = activeVehicleInstanceId ?? string.Empty,
                selectedCorridor = (int)corridor,
                closureLevel = (int)closureLevel,
                shortRoutePolicy = (int)shortPolicy,
                fleet = new List<CachedVehicleRecord>(garage.Fleet.Count)
            };

            for (int i = 0; i < garage.Fleet.Count; i++)
            {
                FleetVehicleRecord v = garage.Fleet[i];
                if (v == null) continue;

                snapshot.fleet.Add(new CachedVehicleRecord
                {
                    instanceId = v.InstanceId,
                    vehicleId = v.Catalog.VehicleId,
                    plateNumber = v.PlateNumber,
                    mechanicalHealth = v.MechanicalHealth,
                    acCondition = v.AcCondition,
                    cleanliness = v.Cleanliness,
                    paintAndCompliance = v.PaintAndCompliance,
                    reputation = v.Reputation,
                    hasAcInstalled = v.HasAcInstalled,
                    hasMotorSelado = v.HasMotorSelado,
                    odometerKm = v.OdometerKm,
                    cumulativeTrips = v.CumulativeTrips,
                    hasLotadorActive = v.HasLotadorActive,
                    potLicensed = v.PotLicensed,
                    ivmPaid = v.IvmPaid,
                    sorcaInsured = v.SorcaInsured,
                    inspectionValid = v.InspectionValid,
                    driverMemberId = v.AssignedDriver.IsAssigned ? v.AssignedDriver.MemberId : string.Empty,
                    conductorMemberId = v.AssignedConductor.IsAssigned ? v.AssignedConductor.MemberId : string.Empty
                });
            }

            string json = JsonUtility.ToJson(snapshot);
            PlayerPrefs.SetString(PlayerPrefsKey, json);
            PlayerPrefs.Save();
        }

        public static bool TryRestore(
            VehicleCatalogSO vehicleCatalog,
            CrewCatalogSO crewCatalog,
            GarageOperationsService targetGarage,
            out string activeVehicleInstanceId,
            out LuandaCorridorId corridor,
            out ClosureLevel closureLevel,
            out ShortRoutePolicy shortPolicy)
        {
            activeVehicleInstanceId = null;
            corridor = LuandaCorridorId.CircuitoCentral;
            closureLevel = ClosureLevel.Standard;
            shortPolicy = ShortRoutePolicy.FullRoute;

            if (targetGarage == null || !HasSavedSnapshot())
            {
                return false;
            }

            CachedCompanySnapshot snapshot;
            try
            {
                snapshot = JsonUtility.FromJson<CachedCompanySnapshot>(PlayerPrefs.GetString(PlayerPrefsKey));
            }
            catch
            {
                return false;
            }

            if (snapshot == null || snapshot.fleet == null || snapshot.fleet.Count == 0)
            {
                return false;
            }

            if (!decimal.TryParse(
                    snapshot.companyBalanceKz,
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out decimal parsedBalance))
            {
                return false;
            }

            var restoredFleet = new List<FleetVehicleRecord>(snapshot.fleet.Count);
            for (int i = 0; i < snapshot.fleet.Count; i++)
            {
                CachedVehicleRecord item = snapshot.fleet[i];
                if (item == null || string.IsNullOrEmpty(item.vehicleId)) continue;

                VehicleSpecSO spec = vehicleCatalog != null ? vehicleCatalog.FindById(item.vehicleId) : null;
                VehicleCatalogEntry entry = spec != null ? spec.ToCatalogEntry() : BuildFallbackEntry(item.vehicleId);

                var record = new FleetVehicleRecord(
                    item.instanceId,
                    entry,
                    item.plateNumber,
                    item.mechanicalHealth,
                    item.cleanliness,
                    item.paintAndCompliance,
                    item.reputation)
                {
                    HasAcInstalled = item.hasAcInstalled,
                    AcCondition = item.acCondition,
                    HasMotorSelado = item.hasMotorSelado,
                    OdometerKm = item.odometerKm,
                    CumulativeTrips = item.cumulativeTrips,
                    HasLotadorActive = item.hasLotadorActive,
                    PotLicensed = item.potLicensed,
                    IvmPaid = item.ivmPaid,
                    SorcaInsured = item.sorcaInsured,
                    InspectionValid = item.inspectionValid,
                    AssignedDriver = ResolveCrewContract(crewCatalog, item.driverMemberId),
                    AssignedConductor = ResolveCrewContract(crewCatalog, item.conductorMemberId)
                };
                restoredFleet.Add(record);
            }

            if (restoredFleet.Count == 0)
            {
                return false;
            }

            targetGarage.RestoreSnapshot(parsedBalance, snapshot.currentDayNumber, restoredFleet);

            activeVehicleInstanceId = snapshot.activeVehicleInstanceId;
            if (string.IsNullOrEmpty(activeVehicleInstanceId) || targetGarage.FindVehicle(activeVehicleInstanceId) == null)
            {
                activeVehicleInstanceId = restoredFleet[0].InstanceId;
            }

            if (Enum.IsDefined(typeof(LuandaCorridorId), snapshot.selectedCorridor))
            {
                corridor = (LuandaCorridorId)snapshot.selectedCorridor;
            }
            if (Enum.IsDefined(typeof(ClosureLevel), snapshot.closureLevel))
            {
                closureLevel = (ClosureLevel)snapshot.closureLevel;
            }
            if (Enum.IsDefined(typeof(ShortRoutePolicy), snapshot.shortRoutePolicy))
            {
                shortPolicy = (ShortRoutePolicy)snapshot.shortRoutePolicy;
            }

            return true;
        }

        public static void Clear()
        {
            if (PlayerPrefs.HasKey(PlayerPrefsKey))
            {
                PlayerPrefs.DeleteKey(PlayerPrefsKey);
                PlayerPrefs.Save();
            }
        }

        private static CrewContract ResolveCrewContract(CrewCatalogSO crewCatalog, string memberId)
        {
            if (crewCatalog == null || string.IsNullOrEmpty(memberId) || crewCatalog.candidates == null)
            {
                return default;
            }

            for (int i = 0; i < crewCatalog.candidates.Length; i++)
            {
                CrewMemberSO candidate = crewCatalog.candidates[i];
                if (candidate != null && string.Equals(candidate.memberId, memberId, StringComparison.Ordinal))
                {
                    return candidate.ToContract();
                }
            }

            return default;
        }

        private static VehicleCatalogEntry BuildFallbackEntry(string vehicleId)
        {
            if (string.Equals(vehicleId, "hiace_h200_2tr", StringComparison.OrdinalIgnoreCase))
            {
                return new VehicleCatalogEntry(
                    "hiace_h200_2tr",
                    "Toyota Hiace H200 (2TR-FE Gasolina)",
                    "2TR-FE 2.7L VVT-i",
                    2694,
                    VehicleTier.Tier2_Standard,
                    FuelType.Petrol,
                    13_500_000m,
                    15,
                    LuandaEconomyConstants.Hiace2TrPetrolUrbanLitersPer100Km,
                    defaultHasAC: false,
                    supportsAcUpgrade: true,
                    isMotorSeladoEligible: false,
                    wearRateMultiplier: 0.95f);
            }

            return new VehicleCatalogEntry(
                "hiace_h200_2kd",
                "Toyota Hiace H200 (2KD-FTV Diesel)",
                "2KD-FTV 2.5L D-4D",
                2494,
                VehicleTier.Tier2_Standard,
                FuelType.Diesel,
                13_500_000m,
                15,
                LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                defaultHasAC: false,
                supportsAcUpgrade: true,
                isMotorSeladoEligible: false);
        }
    }
}
