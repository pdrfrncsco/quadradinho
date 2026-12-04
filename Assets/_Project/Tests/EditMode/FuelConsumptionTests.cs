using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.Vehicles;
using UnityEngine;

namespace Quadradinho.Economy.Tests
{
    public sealed class FuelConsumptionTests
    {
        [Test]
        public void LuandaFuelPrices_Match2026IRDP()
        {
            Assert.That(LuandaEconomyConstants.PetrolPricePerLiterKz, Is.EqualTo(300m));
            Assert.That(LuandaEconomyConstants.DieselPricePerLiterKz, Is.EqualTo(420m));
            Assert.That(LuandaEconomyConstants.FarePerPassengerKz, Is.EqualTo(300m));
        }

        [Test]
        public void Daily220KmBenchmark_MatchesDieselVsPetrolParadox()
        {
            double dieselLiters = FuelConsumptionCalculator.ComputeNominalLitersForDistance(
                LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                LuandaEconomyConstants.ReferenceDailyDistanceKm);
            double petrolLiters = FuelConsumptionCalculator.ComputeNominalLitersForDistance(
                LuandaEconomyConstants.Hiace2TrPetrolUrbanLitersPer100Km,
                LuandaEconomyConstants.ReferenceDailyDistanceKm);

            decimal dieselCostKz = FuelConsumptionCalculator.ComputeNominalFuelCostKz(
                FuelType.Diesel,
                LuandaEconomyConstants.Hiace2KdDieselUrbanLitersPer100Km,
                LuandaEconomyConstants.ReferenceDailyDistanceKm);
            decimal petrolCostKz = FuelConsumptionCalculator.ComputeNominalFuelCostKz(
                FuelType.Petrol,
                LuandaEconomyConstants.Hiace2TrPetrolUrbanLitersPer100Km,
                LuandaEconomyConstants.ReferenceDailyDistanceKm);

            Assert.That(dieselLiters, Is.EqualTo(25.3).Within(0.01));
            Assert.That(petrolLiters, Is.EqualTo(31.9).Within(0.01));
            Assert.That(dieselCostKz, Is.EqualTo(10626m));
            Assert.That(petrolCostKz, Is.EqualTo(9570m));
            Assert.That(dieselCostKz - petrolCostKz, Is.EqualTo(1056m));
        }

        [Test]
        public void StepConsumption_UrbanLoadAndIdle_ConsumesRealisticFuel()
        {
            // Simulate 1 hour at 40 km/h urban cruise with nominal throttle (0.45) and half load (0.5).
            FuelStepResult dieselStep = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                11.5,
                0.85,
                0.65,
                40.0,
                0.45,
                0.45,
                0.50,
                isAcRunning: false,
                deltaTimeSeconds: 3600.0);

            FuelStepResult petrolStep = FuelConsumptionCalculator.StepConsumption(
                FuelType.Petrol,
                14.5,
                1.20,
                0.65,
                40.0,
                0.45,
                0.45,
                0.50,
                isAcRunning: false,
                deltaTimeSeconds: 3600.0);

            Assert.That(dieselStep.DistanceDeltaKm, Is.EqualTo(40.0).Within(0.01));
            Assert.That(dieselStep.LitersConsumed, Is.GreaterThan(4.5).And.LessThan(6.0));
            Assert.That(petrolStep.LitersConsumed, Is.GreaterThan(dieselStep.LitersConsumed));
            Assert.That(dieselStep.CostDeltaKz, Is.GreaterThan(petrolStep.CostDeltaKz - 400m));
        }

        [Test]
        public void VehicleSpecSO_ComputesPassengerMassProperly()
        {
            var spec = ScriptableObject.CreateInstance<VehicleSpecSO>();
            spec.emptyCurbMassKg = 1980f;
            spec.passengerCapacity = 15;
            spec.passengerUnitMassKg = 72f;

            float emptyMass = spec.ComputeTotalMassKg(0);
            float fullMass = spec.ComputeTotalMassKg(15);

            Assert.That(fullMass - emptyMass, Is.EqualTo(15f * 72f).Within(0.1f));
            Object.DestroyImmediate(spec);
        }

        [Test]
        public void StepConsumption_LowSpeedUnder5Kmh_AvoidsDivisionSpikeAndReportsIdleRate()
        {
            FuelStepResult crawl = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                11.5,
                0.85,
                0.65,
                speedKmh: 0.4,
                throttleInput01: 0.0,
                engineRpmNormalized01: 0.15,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 0.02);

            Assert.That(crawl.InstantLitersPer100Km, Is.EqualTo(0.0));
            Assert.That(crawl.InstantLitersPerHour, Is.InRange(0.8, 1.2));

            FuelStepResult heavyAccel = FuelConsumptionCalculator.StepConsumption(
                FuelType.Petrol,
                14.5,
                1.20,
                0.70,
                speedKmh: 6.0,
                throttleInput01: 1.0,
                engineRpmNormalized01: 1.0,
                passengerFillRatio01: 1.0,
                isAcRunning: true,
                deltaTimeSeconds: 0.02);

            Assert.That(heavyAccel.InstantLitersPer100Km, Is.InRange(0.0, 35.0));
        }

        [Test]
        public void StepConsumption_Uphill7PercentFullLoad_ConsumesSubstantiallyMoreThanFlatEmpty()
        {
            FuelStepResult flatEmpty = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                baseUrbanLitersPer100Km: 11.5,
                idleLitersPerHour: 0.85,
                acExtraLitersPerHour: 0.65,
                speedKmh: 40.0,
                throttleInput01: 0.65,
                engineRpmNormalized01: 0.55,
                passengerFillRatio01: 0.0,
                isAcRunning: false,
                deltaTimeSeconds: 60.0,
                roadGrade: 0.0,
                massRatio: 1.0,
                surfaceRollingResistanceMultiplier: 1.0);

            FuelStepResult uphillFull = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                baseUrbanLitersPer100Km: 11.5,
                idleLitersPerHour: 0.85,
                acExtraLitersPerHour: 0.65,
                speedKmh: 40.0,
                throttleInput01: 1.0,
                engineRpmNormalized01: 0.75,
                passengerFillRatio01: 1.0,
                isAcRunning: false,
                deltaTimeSeconds: 60.0,
                roadGrade: 0.07,
                massRatio: 3255.0 / 2130.0,
                surfaceRollingResistanceMultiplier: 1.0);

            Assert.That(uphillFull.LitersConsumed, Is.GreaterThan(flatEmpty.LitersConsumed * 1.45));
        }

        [Test]
        public void StepConsumption_DownhillOffThrottle_ActivatesFuelCutoff()
        {
            FuelStepResult flatCoasting = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                baseUrbanLitersPer100Km: 11.5,
                idleLitersPerHour: 0.85,
                acExtraLitersPerHour: 0.65,
                speedKmh: 50.0,
                throttleInput01: 0.0,
                engineRpmNormalized01: 0.25,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 60.0,
                roadGrade: 0.0,
                massRatio: 1.25,
                surfaceRollingResistanceMultiplier: 1.0);

            FuelStepResult downhillCutoff = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                baseUrbanLitersPer100Km: 11.5,
                idleLitersPerHour: 0.85,
                acExtraLitersPerHour: 0.65,
                speedKmh: 50.0,
                throttleInput01: 0.0,
                engineRpmNormalized01: 0.25,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 60.0,
                roadGrade: -0.06,
                massRatio: 1.25,
                surfaceRollingResistanceMultiplier: 1.0);

            Assert.That(downhillCutoff.LitersConsumed, Is.LessThan(flatCoasting.LitersConsumed * 0.25));
        }

        [Test]
        public void StepConsumption_PreservesLuanda2026DieselVsPetrolCostAndDegradedSurfacePenalty()
        {
            FuelStepResult dieselAsphalt = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                11.5,
                0.85,
                0.65,
                speedKmh: 45.0,
                throttleInput01: 0.50,
                engineRpmNormalized01: 0.50,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 600.0,
                roadGrade: 0.0,
                massRatio: 1.0,
                surfaceRollingResistanceMultiplier: 1.0);

            FuelStepResult dieselDirt = FuelConsumptionCalculator.StepConsumption(
                FuelType.Diesel,
                11.5,
                0.85,
                0.65,
                speedKmh: 45.0,
                throttleInput01: 0.50,
                engineRpmNormalized01: 0.50,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 600.0,
                roadGrade: 0.0,
                massRatio: 1.0,
                surfaceRollingResistanceMultiplier: FuelConsumptionCalculator.DegradedSurfaceConsumptionMultiplier);

            FuelStepResult petrolAsphalt = FuelConsumptionCalculator.StepConsumption(
                FuelType.Petrol,
                14.5,
                1.20,
                0.70,
                speedKmh: 45.0,
                throttleInput01: 0.50,
                engineRpmNormalized01: 0.50,
                passengerFillRatio01: 0.5,
                isAcRunning: false,
                deltaTimeSeconds: 600.0,
                roadGrade: 0.0,
                massRatio: 1.0,
                surfaceRollingResistanceMultiplier: 1.0);

            Assert.That(dieselDirt.LitersConsumed, Is.GreaterThan(dieselAsphalt.LitersConsumed * 1.09));
            Assert.That(petrolAsphalt.LitersConsumed, Is.GreaterThan(dieselAsphalt.LitersConsumed));
            Assert.That(dieselAsphalt.CostDeltaKz, Is.GreaterThan(petrolAsphalt.CostDeltaKz));
        }

        [Test]
        public void VehicleSpecSO_DefaultH200WeightsAndComShift_Match2130To3255KgRange()
        {
            var spec = ScriptableObject.CreateInstance<VehicleSpecSO>();
            spec.passengerCapacity = 15;

            Assert.That(spec.ComputeTotalMassKg(0), Is.EqualTo(2130f).Within(0.5f));
            Assert.That(spec.ComputeTotalMassKg(15), Is.EqualTo(3255f).Within(0.5f));

            Vector3 emptyCom = spec.ComputeCenterOfMassOffset(0);
            Vector3 fullCom = spec.ComputeCenterOfMassOffset(15);
            Assert.That(fullCom.y, Is.GreaterThan(emptyCom.y));
            Assert.That(fullCom.z, Is.LessThan(emptyCom.z));

            Object.DestroyImmediate(spec);
        }
    }
}
