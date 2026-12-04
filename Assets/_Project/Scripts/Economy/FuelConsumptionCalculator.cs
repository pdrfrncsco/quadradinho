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
        public const double MinSpeedForFuelCutoffKmh = 3.0;
        public const double DownhillCutoffGradeThreshold = -0.015;
        public const double DownhillCutoffThrottleThreshold = 0.05;
        public const double DownhillFuelCutoffMultiplier = 0.15;
        public const double DegradedSurfaceConsumptionMultiplier = 1.12;
        public const double MaxReliefAndSurfaceMultiplier = 2.25;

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
            return StepConsumption(
                fuelType,
                baseUrbanLitersPer100Km,
                idleLitersPerHour,
                acExtraLitersPerHour,
                speedKmh,
                throttleInput01,
                engineRpmNormalized01,
                passengerFillRatio01,
                isAcRunning,
                deltaTimeSeconds,
                roadGrade: 0.0,
                massRatio: 1.0,
                surfaceRollingResistanceMultiplier: 1.0);
        }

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
            double deltaTimeSeconds,
            double roadGrade,
            double massRatio = 1.0,
            double surfaceRollingResistanceMultiplier = 1.0)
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
            bool fuelCutoffActive = IsDownhillFuelCutoff(roadGrade, clampedThrottle, clampedSpeed);

            // Idle consumption occurs whenever the engine is running, plus optional AC compressor load.
            // On downhill injector cut-off, engine fueling drops to ~0.15x idle pilot rate.
            double idleLiters = Math.Max(0.0, idleLitersPerHour) * deltaHours;
            if (fuelCutoffActive)
            {
                idleLiters *= DownhillFuelCutoffMultiplier;
            }
            double acLiters = isAcRunning ? Math.Max(0.0, acExtraLitersPerHour) * deltaHours : 0.0;

            double distanceLiters = 0.0;
            if (distanceDeltaKm > 1e-7)
            {
                // Blend throttle and RPM so coasting cuts fuel injectors while
                // full throttle at high RPM / heavy load burns above the nominal urban average.
                double loadSignal = (clampedThrottle * 0.65) + (clampedRpm * 0.35);
                // Calibrated so loadSignal ~= 0.45 and 50% passenger load gives multiplier == 1.0x.
                double baseLoadMultiplier = clampedThrottle <= 0.02
                    ? 0.12
                    : 0.72 + ((loadSignal / NominalUrbanLoad) * 0.24) + ((clampedPassengers - NominalPassengerRatio) * 0.12);

                baseLoadMultiplier = Math.Max(0.10, Math.Min(1.85, baseLoadMultiplier));

                double reliefAndSurfaceMultiplier = fuelCutoffActive
                    ? DownhillFuelCutoffMultiplier
                    : ComputeSlopeAndLoadMultiplier(roadGrade, clampedThrottle, massRatio, surfaceRollingResistanceMultiplier);

                double effectiveMultiplier = baseLoadMultiplier * reliefAndSurfaceMultiplier;
                distanceLiters = (distanceDeltaKm / 100.0) * Math.Max(0.0, baseUrbanLitersPer100Km) * effectiveMultiplier;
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

        public static bool IsDownhillFuelCutoff(double roadGrade, double throttleInput01, double speedKmh)
        {
            return speedKmh >= MinSpeedForFuelCutoffKmh
                && roadGrade < DownhillCutoffGradeThreshold
                && Clamp01(throttleInput01) < DownhillCutoffThrottleThreshold;
        }

        /// <summary>
        /// Computes the road grade, dynamic mass ratio, and road surface rolling-resistance multiplier.
        /// Neutral flat asphalt at massRatio=1.0 returns 1.0x; a +7% to +8% uphill with 15 pax at full throttle
        /// yields +66% to +78% (incl. mass rolling effect); unpaved/dirt roads add +12%.
        /// </summary>
        public static double ComputeSlopeAndLoadMultiplier(
            double roadGrade,
            double throttleInput01,
            double massRatio,
            double surfaceRollingResistanceMultiplier = 1.0)
        {
            double clampedGrade = Math.Max(-0.12, Math.Min(0.15, roadGrade));
            double clampedThrottle = Clamp01(throttleInput01);
            double clampedMass = Math.Max(0.80, Math.Min(1.85, massRatio));
            double clampedSurface = Math.Max(0.85, Math.Min(1.60, surfaceRollingResistanceMultiplier));

            double massRollingFactor = 1.0 + ((clampedMass - 1.0) * 0.14);

            double slopeFactor;
            if (clampedGrade > 0.01)
            {
                double climbSensitivity = (4.5 + (3.2 * clampedMass)) * (0.45 + (0.55 * clampedThrottle));
                slopeFactor = 1.0 + (clampedGrade * climbSensitivity);
            }
            else if (clampedGrade < DownhillCutoffGradeThreshold)
            {
                slopeFactor = clampedThrottle < DownhillCutoffThrottleThreshold
                    ? DownhillFuelCutoffMultiplier
                    : Math.Max(0.68, 1.0 + (clampedGrade * 2.4));
            }
            else
            {
                slopeFactor = 1.0 + Math.Max(-0.04, clampedGrade * 3.0);
            }

            if (clampedGrade < DownhillCutoffGradeThreshold && clampedThrottle < DownhillCutoffThrottleThreshold)
            {
                return DownhillFuelCutoffMultiplier;
            }

            double combined = slopeFactor * massRollingFactor * clampedSurface;
            return Math.Max(DownhillFuelCutoffMultiplier, Math.Min(MaxReliefAndSurfaceMultiplier, combined));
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
