using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Snapshot result of a single fuel consumption simulation step or daily projection.
    /// Pure C# struct with zero Unity dependencies for direct Cloud Code parity.
    /// </summary>
    public readonly struct FuelStepResult
    {
        public readonly double DistanceDeltaKm;
        public readonly double LitersConsumed;
        public readonly double InstantLitersPer100Km;
        public readonly decimal CostDeltaKz;
        public readonly double InstantLitersPerHour;

        public FuelStepResult(
            double distanceDeltaKm,
            double litersConsumed,
            double instantLitersPer100Km,
            decimal costDeltaKz,
            double instantLitersPerHour = 0.0)
        {
            DistanceDeltaKm = distanceDeltaKm;
            LitersConsumed = litersConsumed;
            InstantLitersPer100Km = instantLitersPer100Km;
            CostDeltaKz = costDeltaKz;
            InstantLitersPerHour = instantLitersPerHour;
        }
    }

    /// <summary>
    /// Pure C# calculator modelling real urban fuel burn in Luanda traffic.
    /// At nominal urban driving load (0.45 load, 0% AC penalty, average passenger load),
    /// matches the catalog urban benchmarks: 11.5 L/100km (2KD-FTV Diesel) and 14.5 L/100km (2TR-FE Petrol).
    /// </summary>
    public static class FuelConsumptionCalculator
    {
        public const double NominalUrbanLoad = 0.45;
        public const double NominalPassengerRatio = 0.5;
        public const double MinSpeedForLitersPer100Km = 5.0;
        public const double MaxInstantLitersPer100Km = 35.0;

        public static FuelStepResult StepConsumption(
            FuelType fuelType,
            double baseUrbanLitersPer100Km,
            double idleLitersPerHour,
            double acExtraLitersPerHour,
            double speedKmh,
            double throttleInput01,
            double engineRpmNormalized01,
            double passengerFillRatio01,
            bool isAcRunning,
            double deltaTimeSeconds)
        {
            if (deltaTimeSeconds <= 0.0)
            {
                return new FuelStepResult(0.0, 0.0, 0.0, 0m);
            }

            double clampedSpeed = Math.Max(0.0, speedKmh);
            double clampedThrottle = Clamp01(throttleInput01);
            double clampedRpm = Clamp01(engineRpmNormalized01);
            double clampedPassengers = Clamp01(passengerFillRatio01);

            double deltaHours = deltaTimeSeconds / 3600.0;
            double distanceDeltaKm = clampedSpeed * deltaHours;

            // Idle consumption occurs whenever the engine is running, plus optional AC compressor load.
            double idleLiters = Math.Max(0.0, idleLitersPerHour) * deltaHours;
            double acLiters = isAcRunning ? Math.Max(0.0, acExtraLitersPerHour) * deltaHours : 0.0;

            double distanceLiters = 0.0;
            if (distanceDeltaKm > 1e-7)
            {
                // Blend throttle and RPM so coasting cuts fuel injectors (near idle) while
                // full throttle at high RPM / heavy load burns above the nominal urban average.
                double loadSignal = (clampedThrottle * 0.65) + (clampedRpm * 0.35);
                // Calibrated so loadSignal ~= 0.45 and 50% passenger load gives multiplier == 1.0x.
                double loadMultiplier = clampedThrottle <= 0.02
                    ? 0.12
                    : 0.72 + ((loadSignal / NominalUrbanLoad) * 0.24) + ((clampedPassengers - NominalPassengerRatio) * 0.12);

                loadMultiplier = Math.Max(0.10, Math.Min(1.85, loadMultiplier));
                distanceLiters = (distanceDeltaKm / 100.0) * Math.Max(0.0, baseUrbanLitersPer100Km) * loadMultiplier;
            }

            double totalLiters = idleLiters + acLiters + distanceLiters;
            double instantLitersPerHour = totalLiters / deltaHours;
            double instantL100Km = (clampedSpeed >= MinSpeedForLitersPer100Km && distanceDeltaKm > 1e-6)
                ? Math.Max(0.0, Math.Min(MaxInstantLitersPer100Km, (totalLiters / distanceDeltaKm) * 100.0))
                : 0.0;

            decimal pricePerLiter = LuandaEconomyConstants.GetFuelPricePerLiterKz(fuelType);
            decimal costDeltaKz = (decimal)totalLiters * pricePerLiter;

            return new FuelStepResult(distanceDeltaKm, totalLiters, instantL100Km, costDeltaKz, instantLitersPerHour);
        }

        public static double ComputeNominalLitersForDistance(double baseUrbanLitersPer100Km, double distanceKm)
        {
            if (distanceKm <= 0.0 || baseUrbanLitersPer100Km <= 0.0)
            {
                return 0.0;
            }
            return (distanceKm / 100.0) * baseUrbanLitersPer100Km;
        }

        public static decimal ComputeNominalFuelCostKz(
            FuelType fuelType,
            double baseUrbanLitersPer100Km,
            double distanceKm)
        {
            double liters = ComputeNominalLitersForDistance(baseUrbanLitersPer100Km, distanceKm);
            return (decimal)liters * LuandaEconomyConstants.GetFuelPricePerLiterKz(fuelType);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }
    }
}
