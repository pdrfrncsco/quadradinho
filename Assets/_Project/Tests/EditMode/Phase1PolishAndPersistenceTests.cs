using System;
using NUnit.Framework;
using UnityEngine;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.Economy.Tests
{
    public sealed class Phase1PolishAndPersistenceTests
    {
        private int _savedMutePref = -1;

        [SetUp]
        public void SetUp()
        {
            _savedMutePref = PlayerPrefs.HasKey(HiaceAudioController.MutePlayerPrefsKey)
                ? PlayerPrefs.GetInt(HiaceAudioController.MutePlayerPrefsKey, 0)
                : -1;
            LocalCompanySnapshotCache.Clear();
            CompanyFleetSession.ResetForNewCampaign(null, null, CompanyFleetSession.DefaultStartingCapitalKz);
        }

        [TearDown]
        public void TearDown()
        {
            LocalCompanySnapshotCache.Clear();
            CompanyFleetSession.ResetForNewCampaign(null, null, CompanyFleetSession.DefaultStartingCapitalKz);
            if (_savedMutePref >= 0)
            {
                PlayerPrefs.SetInt(HiaceAudioController.MutePlayerPrefsKey, _savedMutePref);
            }
            else
            {
                PlayerPrefs.DeleteKey(HiaceAudioController.MutePlayerPrefsKey);
            }
            PlayerPrefs.Save();
        }

        [Test]
        public void ComputeClosure_Enforces2026LuandaPricesAndPatraoClosure()
        {
            var dieselInput = new DailyClosureInput(
                tripCount: 18,
                averagePassengersPerTrip: 13.5,
                fuelType: FuelType.Diesel,
                baseUrbanLitersPer100Km: 11.5,
                distanceDrivenKm: 220.0,
                patraoClosureKz: LuandaEconomyConstants.DefaultPatraoDailyClosureKz,
                lotadorCostKz: LuandaEconomyConstants.DefaultLotadorDailyCostKz,
                finesKz: 0m,
                driver: default,
                conductor: default);

            DailyClosureResult dieselResult = DailyClosureService.ComputeClosure(in dieselInput);

            Assert.AreEqual(243, dieselResult.TotalPassengersCarried);
            Assert.AreEqual(72900m, dieselResult.GrossRevenueKz);
            Assert.AreEqual(50000m, dieselResult.PatraoClosureKz);
            Assert.AreEqual(3000m, dieselResult.LotadorCostKz);
            Assert.AreEqual(10626m, dieselResult.FuelCostKz);
            Assert.AreEqual(9274m, dieselResult.CrewRemainderKz);
            Assert.IsTrue(dieselResult.IsPositiveDay);
            Assert.AreEqual(dieselResult.CrewRemainderKz, dieselResult.DriverShareKz + dieselResult.ConductorShareKz);

            var petrolInput = new DailyClosureInput(
                tripCount: 18,
                averagePassengersPerTrip: 13.5,
                fuelType: FuelType.Petrol,
                baseUrbanLitersPer100Km: 13.5,
                distanceDrivenKm: 220.0,
                patraoClosureKz: LuandaEconomyConstants.DefaultPatraoDailyClosureKz,
                lotadorCostKz: LuandaEconomyConstants.DefaultLotadorDailyCostKz,
                finesKz: 0m,
                driver: default,
                conductor: default);

            DailyClosureResult petrolResult = DailyClosureService.ComputeClosure(in petrolInput);
            Assert.AreEqual(8910m, petrolResult.FuelCostKz);
            Assert.AreEqual(10990m, petrolResult.CrewRemainderKz);
        }

        [Test]
        public void LocalCompanySnapshotCache_SavesAndRestoresBalanceDayAndFleet()
        {
            var sourceGarage = new GarageOperationsService(18_500_000m);
            var starterEntry = new VehicleCatalogEntry(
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

            FleetVehicleRecord starter = sourceGarage.GrantStarterVehicle(starterEntry, "LD-24-01-GX");
            sourceGarage.WashAndDetailVehicle(starter.InstanceId);
            sourceGarage.ApplyAuthoritativeCloudState(18_547_250m, 4);

            LocalCompanySnapshotCache.Save(
                sourceGarage,
                starter.InstanceId,
                LuandaCorridorId.CorredorLesteViana,
                ClosureLevel.Standard,
                ShortRoutePolicy.FullRoute);

            Assert.IsTrue(LocalCompanySnapshotCache.HasSavedSnapshot());

            var restoredGarage = new GarageOperationsService(0m);
            bool ok = LocalCompanySnapshotCache.TryRestore(
                null,
                null,
                restoredGarage,
                out string restoredActiveId,
                out LuandaCorridorId restoredCorridor,
                out ClosureLevel restoredClosure,
                out ShortRoutePolicy restoredPolicy);

            Assert.IsTrue(ok);
            Assert.AreEqual(18_547_250m, restoredGarage.CompanyBalanceKz);
            Assert.AreEqual(4, restoredGarage.CurrentDayNumber);
            Assert.AreEqual(starter.InstanceId, restoredActiveId);
            Assert.AreEqual(LuandaCorridorId.CorredorLesteViana, restoredCorridor);
            Assert.AreEqual(ClosureLevel.Standard, restoredClosure);
            Assert.AreEqual(ShortRoutePolicy.FullRoute, restoredPolicy);
            Assert.AreEqual(1, restoredGarage.Fleet.Count);
            Assert.AreEqual("LD-24-01-GX", restoredGarage.Fleet[0].PlateNumber);
        }
    }
}
