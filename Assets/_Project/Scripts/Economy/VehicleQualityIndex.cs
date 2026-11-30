using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Computes the Vehicle Quality Index (0–100) from individual component scores.
    /// Used by <see cref="PassengerBoardingResolver"/> to determine boarding priority.
    ///
    /// Component weights (total = 100):
    ///   Mechanical Health:    30 pts
    ///   AC Condition:         20 pts
    ///   Cleanliness:          15 pts
    ///   Paint / Compliance:   15 pts
    ///   Reputation:           20 pts
    ///
    /// A high-quality vehicle (~80+) loads ~22 trips/day; a degraded one (~30) only ~14.
    /// Pure C# for Cloud Code portability.
    /// </summary>
    public static class VehicleQualityIndex
    {
        // Weight of each component in the final 0–100 index.
        public const int MechanicalWeight = 30;
        public const int AcWeight = 20;
        public const int CleanlinessWeight = 15;
        public const int PaintComplianceWeight = 15;
        public const int ReputationWeight = 20;

        // Trip count range based on quality.
        public const int MinTripsPerDay = 14;
        public const int MaxTripsPerDay = 22;

        /// <summary>
        /// Computes the weighted quality index (0–100) from component scores.
        /// </summary>
        public static int ComputeIndex(in QualityComponents components)
        {
            double raw =
                (components.MechanicalHealth / 100.0) * MechanicalWeight +
                (components.AcCondition / 100.0) * AcWeight +
                (components.Cleanliness / 100.0) * CleanlinessWeight +
                (components.PaintAndCompliance / 100.0) * PaintComplianceWeight +
                (components.Reputation / 100.0) * ReputationWeight;

            int index = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
            if (index < 0) return 0;
            if (index > 100) return 100;
            return index;
        }

        /// <summary>
        /// Estimates daily trip count based on quality index.
        /// Linear interpolation: index 0 → 14 trips, index 100 → 22 trips.
        /// </summary>
        public static int EstimateDailyTrips(int qualityIndex)
        {
            int clamped = qualityIndex < 0 ? 0 : qualityIndex > 100 ? 100 : qualityIndex;
            double ratio = clamped / 100.0;
            int trips = (int)Math.Round(MinTripsPerDay + ratio * (MaxTripsPerDay - MinTripsPerDay), MidpointRounding.AwayFromZero);
            return trips;
        }

        /// <summary>
        /// Returns a qualitative tier label in pt-AO for UI display.
        /// </summary>
        public static string GetQualityLabel(int qualityIndex)
        {
            if (qualityIndex >= 85) return "Excelente";
            if (qualityIndex >= 65) return "Bom";
            if (qualityIndex >= 45) return "Razoável";
            if (qualityIndex >= 25) return "Degradado";
            return "Precário";
        }

        /// <summary>
        /// Returns the average passenger fill per trip based on quality.
        /// High quality → near capacity (13.5/15); low quality → partial (8–10/15).
        /// </summary>
        public static double EstimateAveragePassengersPerTrip(int qualityIndex, int vehicleCapacity)
        {
            int clamped = qualityIndex < 0 ? 0 : qualityIndex > 100 ? 100 : qualityIndex;
            double cap = vehicleCapacity > 0 ? vehicleCapacity : 15.0;

            // Quality 0 → ~53% fill, Quality 100 → ~90% fill
            double fillRatio = 0.53 + (clamped / 100.0) * 0.37;
            return Math.Round(cap * fillRatio, 1);
        }
    }
}
