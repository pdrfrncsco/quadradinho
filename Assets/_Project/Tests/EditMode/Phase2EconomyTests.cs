using System.Collections.Generic;
using NUnit.Framework;
using Quadradinho.Economy;

namespace Quadradinho.Economy.Tests
{
    public sealed class Phase2EconomyTests
    {
        [Test]
        public void DailyClosureService_Reproduces220KmDieselBenchmark()
        {
            CrewContract driver = CrewContract.CreateNominal(CrewRole.Driver, "d_nom", "Motorista Padrão");
            CrewContract conductor = CrewContract.CreateNominal(CrewRole.Conductor, "c_nom", "Cobrador Padrão");

            DailyClosureResult res = DailyClosureService.ComputeReferenceDayClosure(
                FuelType.Diesel,
                LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                driver,
                conductor);

            Assert.That(res.TotalTrips, Is.EqualTo(18));
            Assert.That(res.TotalPassengersCarried, Is.EqualTo(243));
            Assert.That(res.GrossRevenueKz, Is.EqualTo(72900m));
            Assert.That(res.PatraoClosureKz, Is.EqualTo(50000m));
            Assert.That(res.FuelCostKz, Is.EqualTo(10626m));
            Assert.That(res.LotadorCostKz, Is.EqualTo(3000m));
            Assert.That(res.CrewRemainderKz, Is.EqualTo(9274m));
            Assert.That(res.DriverShareKz, Is.EqualTo(6028.10m));
            Assert.That(res.ConductorShareKz, Is.EqualTo(3245.90m));
        }

        [Test]
        public void DailyClosureService_PetrolSaves1056KzOverDiesel()
        {
            CrewContract driver = CrewContract.CreateNominal(CrewRole.Driver);
            CrewContract conductor = CrewContract.CreateNominal(CrewRole.Conductor);

            DailyClosureResult diesel = DailyClosureService.ComputeReferenceDayClosure(
                FuelType.Diesel, LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km, driver, conductor);
            DailyClosureResult petrol = DailyClosureService.ComputeReferenceDayClosure(
                FuelType.Petrol, LuandaEconomyConstants.Hiace2TrPetrolUrbanLitersPer100Km, driver, conductor);

            Assert.That(petrol.FuelCostKz, Is.EqualTo(9570m));
            Assert.That(diesel.FuelCostKz - petrol.FuelCostKz, Is.EqualTo(1056m));
            Assert.That(petrol.CrewRemainderKz - diesel.CrewRemainderKz, Is.EqualTo(1056m));
        }

        [Test]
        public void DailyClosureService_DriverSkillAndDishonesty_ApplyAccurately()
        {
            // Skilled (0.90x consumption) + Dishonest conductor (honesty 0.0 -> 5% skim)
            var skilledDriver = new CrewContract("d1", "Domingos", CrewRole.Driver, 1.0, 1.0, 75, 0m);
            var trickyConductor = new CrewContract("c1", "Zeca", CrewRole.Conductor, 0.5, 0.0, 20, 0m);

            DailyClosureResult res = DailyClosureService.ComputeReferenceDayClosure(
                FuelType.Diesel, 11.5, skilledDriver, trickyConductor);

            // Fuel should drop by 10%: 10,626 * 0.90 = 9,563.40 Kz
            Assert.That(res.FuelCostKz, Is.EqualTo(9563.40m).Within(0.05m));
            // 5% of 72,900 = 3,645 Kz skimmed
            Assert.That(res.SkimmedRevenueKz, Is.EqualTo(3645m));
        }

        [Test]
        public void VehicleQualityIndex_WeightsAndTrips_MatchSpecs()
        {
            var top = new QualityComponents(100, 100, 100, 100, 100);
            var mid = new QualityComponents(70, 0, 60, 70, 60);
            var poor = new QualityComponents(30, 0, 20, 20, 20);

            int topIdx = VehicleQualityIndex.ComputeIndex(in top);
            int midIdx = VehicleQualityIndex.ComputeIndex(in mid);
            int poorIdx = VehicleQualityIndex.ComputeIndex(in poor);

            Assert.That(topIdx, Is.EqualTo(100));
            Assert.That(midIdx, Is.EqualTo(53)); // 21 + 0 + 9 + 10.5 + 12 = 52.5 -> 53
            Assert.That(poorIdx, Is.EqualTo(19)); // 9 + 0 + 3 + 3 + 4 = 19

            Assert.That(VehicleQualityIndex.EstimateDailyTrips(topIdx), Is.EqualTo(22));
            Assert.That(VehicleQualityIndex.EstimateDailyTrips(0), Is.EqualTo(14));
            Assert.That(VehicleQualityIndex.EstimateDailyTrips(topIdx),
                Is.GreaterThan(VehicleQualityIndex.EstimateDailyTrips(poorIdx)));
        }

        [Test]
        public void PassengerBoardingResolver_ThreeRivalsAtCongolenses_PrioritisesQualityAndAc()
        {
            var urvanPoor = new VehicleAtStop("urvan", "rival1", 32, false, 15, 300m, VehicleTier.Tier1_Entry);
            var hiaceMid = new VehicleAtStop("hiace", "player", 68, false, 15, 300m, VehicleTier.Tier2_Standard);
            var h1Exec = new VehicleAtStop("h1_ac", "rival2", 90, true, 12, 300m, VehicleTier.Tier3_Comfort, 12);

            BoardingAssignment[] res = PassengerBoardingResolver.Resolve(
                new[] { urvanPoor, hiaceMid, h1Exec },
                waitingPassengers: 18);

            // H1 (quality 90 + AC) should fill all 12 seats first; remaining 6 go to Hiace (quality 68); poor Urvan gets 0
            Assert.That(res[2].PassengersAssigned, Is.EqualTo(12));
            Assert.That(res[1].PassengersAssigned, Is.EqualTo(6));
            Assert.That(res[0].PassengersAssigned, Is.EqualTo(0));
        }

        [Test]
        public void PassengerBoardingResolver_ZeroFractionProfile_DoesNotLeakRemainder()
        {
            var cheapNoAc = new VehicleAtStop("cheap", "c1", 40, false, 10, 300m, VehicleTier.Tier1_Entry);
            var priceyAc = new VehicleAtStop("ac", "c2", 90, true, 10, 300m, VehicleTier.Tier3_Comfort);

            // 1 passenger, 50% HeatSensitive, 50% Rush, 0% Budget
            BoardingAssignment[] res = PassengerBoardingResolver.Resolve(
                new[] { cheapNoAc, priceyAc },
                waitingPassengers: 1,
                heatSensitiveFraction: 0.5,
                rushFraction: 0.5,
                budgetFraction: 0.0);

            Assert.That(res[0].PassengersAssigned + res[1].PassengersAssigned, Is.EqualTo(1));
            Assert.That(res[1].PassengersAssigned, Is.EqualTo(1));
        }

        [Test]
        public void MaintenanceCalculator_And_ComplianceLedger_Match2026Rules()
        {
            MaintenanceQuote inf = MaintenanceCalculator.GetQuote(MaintenanceCategory.Engine, WorkshopType.Informal, VehicleTier.Tier2_Standard);
            MaintenanceQuote off = MaintenanceCalculator.GetQuote(MaintenanceCategory.Engine, WorkshopType.Official, VehicleTier.Tier2_Standard);

            Assert.That(inf.CostKz, Is.LessThan(off.CostKz));
            Assert.That(inf.ImmobilisationHours, Is.LessThan(off.ImmobilisationHours));
            Assert.That(inf.PreservesMotorSelado, Is.False);
            Assert.That(off.PreservesMotorSelado, Is.True);
            Assert.That(inf.InspectionFailRisk, Is.GreaterThan(off.InspectionFailRisk));

            Assert.That(ComplianceLedger.PotTotalLicenseKz, Is.EqualTo(88000m));
            Assert.That(ComplianceLedger.GetIvmCostKz(2494), Is.EqualTo(9200m));
            Assert.That(ComplianceLedger.GetSorcaCostKz(2494), Is.EqualTo(108900m));
            Assert.That(ComplianceLedger.GetSorcaCostKz(2694), Is.EqualTo(119451m));
            Assert.That(ComplianceLedger.ComputeHiaceAnnualComplianceCostKz(), Is.EqualTo(226100m));
        }

        [Test]
        public void GarageOperationsService_PurchaseAcUpgradeInformalRepairAndCrewRetention()
        {
            var garage = new GarageOperationsService(startingBalanceKz: 20_000_000m);
            var tier3Spec = new VehicleCatalogEntry(
                "hyundai_h1", "Hyundai H-1", "2.5 CRDi", 2497,
                VehicleTier.Tier3_Comfort, FuelType.Diesel, 18_500_000m, 12, 10.8,
                defaultHasAC: true, supportsAcUpgrade: true, isMotorSeladoEligible: true);

            GarageOperationResult buyRes = garage.PurchaseVehicle(tier3Spec, out FleetVehicleRecord h1);
            Assert.That(buyRes.Success, Is.True);
            Assert.That(garage.CompanyBalanceKz, Is.EqualTo(1_500_000m));
            Assert.That(h1.HasMotorSelado, Is.True);

            // Informal repair breaks "motor selado"
            GarageOperationResult repRes = garage.RepairVehicle(h1.InstanceId, MaintenanceCategory.Engine, WorkshopType.Informal);
            Assert.That(repRes.Success, Is.True);
            Assert.That(h1.HasMotorSelado, Is.False);

            // Degrade quality below demanding driver's minimum and ensure driver departs after 2 days
            var pickyDriver = new CrewContract("d_top", "Domingos", CrewRole.Driver, 0.95, 1.0, 75, 0m);
            h1.MechanicalHealth = 95;
            h1.Cleanliness = 95;
            h1.PaintAndCompliance = 95;
            h1.Reputation = 95;
            GarageOperationResult assignRes = garage.AssignCrew(h1.InstanceId, pickyDriver);
            Assert.That(assignRes.Success, Is.True);

            h1.MechanicalHealth = 20;
            h1.Cleanliness = 20;
            h1.AcCondition = 10;
            h1.RemainingImmobilisationHours = 0;

            var empty = default(DailyClosureResult);
            List<string> day1Events = garage.FinalizeOperationalDay(null, in empty, 0);
            Assert.That(h1.AssignedDriver.IsAssigned, Is.True); // Day 1 warning

            h1.MechanicalHealth = 20;
            h1.Cleanliness = 20;
            List<string> day2Events = garage.FinalizeOperationalDay(null, in empty, 0);
            Assert.That(h1.AssignedDriver.IsAssigned, Is.False); // Left after 2 consecutive days
            Assert.That(string.Join(" ", day2Events), Does.Contain("abandonou"));
        }
    }
}
