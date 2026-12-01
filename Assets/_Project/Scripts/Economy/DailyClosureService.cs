using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Complete breakdown of a single operational day for one collective taxi.
    /// All monetary values in Kwanzas (Kz). Pure C# for Cloud Code parity.
    /// </summary>
    public readonly struct DailyClosureResult
    {
        // --- Revenue ---
        public readonly int TotalTrips;
        public readonly int TotalPassengersCarried;
        public readonly decimal GrossRevenueKz;

        // --- Deductions ---
        public readonly decimal PatraoClosureKz;
        public readonly decimal FuelCostKz;
        public readonly double FuelLitersConsumed;
        public readonly decimal LotadorCostKz;
        public readonly decimal FinesKz;
        public readonly decimal CrewBonusKz;

        /// <summary>Revenue lost to crew dishonesty (skimmed fares).</summary>
        public readonly decimal SkimmedRevenueKz;

        // --- Crew Split ---
        public readonly decimal CrewRemainderKz;
        public readonly decimal DriverShareKz;
        public readonly decimal ConductorShareKz;

        // --- Summary ---
        public readonly decimal NetProfitKz;
        public readonly bool IsPositiveDay;

        public DailyClosureResult(
            int totalTrips,
            int totalPassengersCarried,
            decimal grossRevenueKz,
            decimal patraoClosureKz,
            decimal fuelCostKz,
            double fuelLitersConsumed,
            decimal lotadorCostKz,
            decimal finesKz,
            decimal crewBonusKz,
            decimal skimmedRevenueKz,
            decimal crewRemainderKz,
            decimal driverShareKz,
            decimal conductorShareKz)
        {
            TotalTrips = totalTrips;
            TotalPassengersCarried = totalPassengersCarried;
            GrossRevenueKz = grossRevenueKz;
            PatraoClosureKz = patraoClosureKz;
            FuelCostKz = fuelCostKz;
            FuelLitersConsumed = fuelLitersConsumed;
            LotadorCostKz = lotadorCostKz;
            FinesKz = finesKz;
            CrewBonusKz = crewBonusKz;
            SkimmedRevenueKz = skimmedRevenueKz;
            CrewRemainderKz = crewRemainderKz;
            DriverShareKz = driverShareKz;
            ConductorShareKz = conductorShareKz;

            NetProfitKz = crewRemainderKz;
            IsPositiveDay = crewRemainderKz > 0m;
        }
    }

    /// <summary>
    /// Input parameters for a daily closure calculation.
    /// </summary>
    public readonly struct DailyClosureInput
    {
        public readonly int TripCount;
        public readonly double AveragePassengersPerTrip;
        public readonly FuelType FuelType;
        public readonly double BaseUrbanLitersPer100Km;
        public readonly double DistanceDrivenKm;
        public readonly decimal PatraoClosureKz;
        public readonly decimal LotadorCostKz;
        public readonly decimal FinesKz;
        public readonly CrewContract Driver;
        public readonly CrewContract Conductor;
        public readonly double? ActualFuelLitersOverride;
        public readonly decimal? FuelPricePerLiterOverrideKz;

        public DailyClosureInput(
            int tripCount,
            double averagePassengersPerTrip,
            FuelType fuelType,
            double baseUrbanLitersPer100Km,
            double distanceDrivenKm,
            decimal patraoClosureKz,
            decimal lotadorCostKz,
            decimal finesKz,
            CrewContract driver,
            CrewContract conductor,
            double? actualFuelLitersOverride = null,
            decimal? fuelPricePerLiterOverrideKz = null)
        {
            TripCount = Math.Max(0, tripCount);
            AveragePassengersPerTrip = Math.Max(0.0, averagePassengersPerTrip);
            FuelType = fuelType;
            BaseUrbanLitersPer100Km = Math.Max(0.0, baseUrbanLitersPer100Km);
            DistanceDrivenKm = Math.Max(0.0, distanceDrivenKm);
            PatraoClosureKz = patraoClosureKz < 0m ? 0m : patraoClosureKz;
            LotadorCostKz = lotadorCostKz < 0m ? 0m : lotadorCostKz;
            FinesKz = finesKz < 0m ? 0m : finesKz;
            Driver = driver;
            Conductor = conductor;
            ActualFuelLitersOverride = actualFuelLitersOverride.HasValue ? Math.Max(0.0, actualFuelLitersOverride.Value) : (double?)null;
            FuelPricePerLiterOverrideKz = fuelPricePerLiterOverrideKz.HasValue && fuelPricePerLiterOverrideKz.Value > 0m
                ? fuelPricePerLiterOverrideKz.Value
                : (decimal?)null;
        }
    }

    /// <summary>
    /// Calculates the end-of-day financial closure for a collective taxi in Luanda.
    /// Reproduces the reference daily account from 01-luanda-economy-rules.md:
    ///   18 trips × 13.5 pax × 300 Kz = 72,900 Kz gross
    ///   − 50,000 Kz patrão − fuel − 3,000 Kz lotadores → crew remainder (65/35 split).
    /// Pure C# — zero Unity dependencies — ready for UGS Cloud Code.
    /// </summary>
    public static class DailyClosureService
    {
        /// <summary>Default crew revenue split: 65% driver, 35% conductor.</summary>
        public const decimal DriverSplitRatio = 0.65m;
        public const decimal ConductorSplitRatio = 0.35m;

        /// <summary>
        /// Computes a full daily closure from raw operational data.
        /// </summary>
        public static DailyClosureResult ComputeClosure(in DailyClosureInput input)
        {
            // --- Gross Revenue ---
            int totalPassengers = (int)Math.Round(
                input.TripCount * input.AveragePassengersPerTrip,
                MidpointRounding.AwayFromZero);
            decimal grossRevenue = totalPassengers * LuandaEconomyConstants.FarePerPassengerKz;

            // --- Crew dishonesty (skimmed fares before closure) ---
            double driverSkim = input.Driver.GetSkimFraction();
            double conductorSkim = input.Conductor.GetSkimFraction();
            double totalSkimFraction = Math.Min(0.10, driverSkim + conductorSkim);
            decimal skimmedRevenue = grossRevenue * (decimal)totalSkimFraction;
            decimal effectiveGross = grossRevenue - skimmedRevenue;

            // --- Fuel Cost ---
            // Apply driver efficiency multiplier to base consumption
            double driverEfficiencyMultiplier = input.Driver.IsAssigned && input.Driver.Role == CrewRole.Driver
                ? input.Driver.GetConsumptionMultiplier()
                : input.Conductor.IsAssigned && input.Conductor.Role == CrewRole.Driver
                    ? input.Conductor.GetConsumptionMultiplier()
                    : 1.0;

            double fuelLiters = input.ActualFuelLitersOverride.HasValue
                ? input.ActualFuelLitersOverride.Value
                : FuelConsumptionCalculator.ComputeNominalLitersForDistance(
                    input.BaseUrbanLitersPer100Km * driverEfficiencyMultiplier, input.DistanceDrivenKm);
            decimal effectiveFuelPriceKz = input.FuelPricePerLiterOverrideKz ?? LuandaEconomyConstants.GetFuelPricePerLiterKz(input.FuelType);
            decimal fuelCost = (decimal)fuelLiters * effectiveFuelPriceKz;

            // --- Crew bonus demands ---
            decimal crewBonus = input.Driver.DailyBonusDemandKz + input.Conductor.DailyBonusDemandKz;

            // --- Deductions ---
            decimal totalDeductions = input.PatraoClosureKz
                + fuelCost
                + input.LotadorCostKz
                + input.FinesKz
                + crewBonus;

            decimal crewRemainder = effectiveGross - totalDeductions;

            // --- Split (65% driver / 35% conductor) ---
            decimal driverShare;
            decimal conductorShare;

            if (crewRemainder > 0m)
            {
                driverShare = Math.Round(crewRemainder * DriverSplitRatio, 2);
                conductorShare = crewRemainder - driverShare; // Avoid rounding drift
            }
            else
            {
                // Negative day: debt is shared proportionally
                driverShare = Math.Round(crewRemainder * DriverSplitRatio, 2);
                conductorShare = crewRemainder - driverShare;
            }

            return new DailyClosureResult(
                totalTrips: input.TripCount,
                totalPassengersCarried: totalPassengers,
                grossRevenueKz: grossRevenue,
                patraoClosureKz: input.PatraoClosureKz,
                fuelCostKz: fuelCost,
                fuelLitersConsumed: fuelLiters,
                lotadorCostKz: input.LotadorCostKz,
                finesKz: input.FinesKz,
                crewBonusKz: crewBonus,
                skimmedRevenueKz: skimmedRevenue,
                crewRemainderKz: crewRemainder,
                driverShareKz: driverShare,
                conductorShareKz: conductorShare);
        }

        /// <summary>
        /// Convenience method using the reference daily benchmarks from 01-luanda-economy-rules.md:
        /// 18 trips, 13.5 avg passengers, 220 km, 50,000 Kz patrão, 3,000 Kz lotadores.
        /// </summary>
        public static DailyClosureResult ComputeReferenceDayClosure(
            FuelType fuelType,
            double baseUrbanLitersPer100Km,
            CrewContract driver,
            CrewContract conductor)
        {
            var input = new DailyClosureInput(
                tripCount: 18,
                averagePassengersPerTrip: 13.5,
                fuelType: fuelType,
                baseUrbanLitersPer100Km: baseUrbanLitersPer100Km,
                distanceDrivenKm: LuandaEconomyConstants.ReferenceDailyDistanceKm,
                patraoClosureKz: LuandaEconomyConstants.DefaultPatraoDailyClosureKz,
                lotadorCostKz: LuandaEconomyConstants.DefaultLotadorDailyCostKz,
                finesKz: 0m,
                driver: driver,
                conductor: conductor);

            return ComputeClosure(in input);
        }
    }
}
