using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Repair quote from a workshop. Returned by <see cref="MaintenanceCalculator"/>.
    /// </summary>
    public readonly struct MaintenanceQuote
    {
        /// <summary>Category of repair.</summary>
        public readonly MaintenanceCategory Category;

        /// <summary>Workshop type performing the repair.</summary>
        public readonly WorkshopType Workshop;

        /// <summary>Total cost in Kwanzas.</summary>
        public readonly decimal CostKz;

        /// <summary>Time the vehicle is immobilised, in compressed game hours.</summary>
        public readonly double ImmobilisationHours;

        /// <summary>
        /// Durability multiplier of the repair (1.0 = full original durability).
        /// Informal repairs degrade faster (0.5–0.7); official repairs hold (0.9–1.0).
        /// </summary>
        public readonly double DurabilityFactor;

        /// <summary>
        /// Whether the repair preserves "motor selado" status.
        /// Only official workshops maintain this, which affects resale and quality index.
        /// </summary>
        public readonly bool PreservesMotorSelado;

        /// <summary>
        /// Risk (0.0–1.0) of failing the next technical inspection due to this repair quality.
        /// Informal: 0.15–0.30; Official: 0.0–0.05.
        /// </summary>
        public readonly double InspectionFailRisk;

        public MaintenanceQuote(
            MaintenanceCategory category,
            WorkshopType workshop,
            decimal costKz,
            double immobilisationHours,
            double durabilityFactor,
            bool preservesMotorSelado,
            double inspectionFailRisk)
        {
            Category = category;
            Workshop = workshop;
            CostKz = costKz < 0m ? 0m : costKz;
            ImmobilisationHours = Math.Max(0.0, immobilisationHours);
            DurabilityFactor = durabilityFactor < 0.0 ? 0.0 : durabilityFactor > 1.0 ? 1.0 : durabilityFactor;
            PreservesMotorSelado = preservesMotorSelado;
            InspectionFailRisk = inspectionFailRisk < 0.0 ? 0.0 : inspectionFailRisk > 1.0 ? 1.0 : inspectionFailRisk;
        }
    }

    /// <summary>
    /// Calculates repair costs and consequences for two workshop types in Luanda:
    ///   - Informal (Estalagem / Viana KM 22): cheap, fast, low durability, inspection risk
    ///   - Official (CFAO / Toyota / MForce / Caetano): expensive, slow, original parts, "motor selado"
    ///
    /// Base costs are calibrated empirically for Phase 2 (exact 2026 parts pricing not public).
    /// Pure C# for Cloud Code portability.
    /// </summary>
    public static class MaintenanceCalculator
    {
        // --- Base repair costs (Kz) by category (official workshop reference) ---
        // These are game-balanced estimates; will be calibrated in Phase 2 testing.
        private static readonly decimal[] OfficialBaseCostKz =
        {
            /* Engine */        185_000m,
            /* Suspension */     65_000m,
            /* Brakes */         45_000m,
            /* AC */             95_000m,
            /* Body */           55_000m,
            /* Electrical */     40_000m,
            /* Tyres */          72_000m   // 4 tyres
        };

        // --- Base immobilisation hours by category (official workshop, compressed game hours) ---
        private static readonly double[] OfficialBaseHours =
        {
            /* Engine */        8.0,
            /* Suspension */    4.0,
            /* Brakes */        3.0,
            /* AC */            5.0,
            /* Body */          6.0,
            /* Electrical */    3.5,
            /* Tyres */         2.0
        };

        /// <summary>
        /// Informal cost multiplier vs. official (cheaper).
        /// </summary>
        public const decimal InformalCostMultiplier = 0.45m;

        /// <summary>
        /// Informal time multiplier vs. official (faster).
        /// </summary>
        public const double InformalTimeMultiplier = 0.40;

        /// <summary>
        /// Informal durability factor (repairs degrade faster).
        /// </summary>
        public const double InformalDurabilityFactor = 0.55;

        /// <summary>
        /// Official durability factor (original parts hold up well).
        /// </summary>
        public const double OfficialDurabilityFactor = 0.95;

        /// <summary>
        /// Inspection fail risk for informal repairs.
        /// </summary>
        public const double InformalInspectionFailRisk = 0.22;

        /// <summary>
        /// Inspection fail risk for official repairs.
        /// </summary>
        public const double OfficialInspectionFailRisk = 0.03;

        /// <summary>
        /// Gets a repair quote for a given category and workshop type.
        /// </summary>
        /// <param name="category">Type of repair needed.</param>
        /// <param name="workshop">Informal (Estalagem) or Official (CFAO/Toyota).</param>
        /// <param name="vehicleTier">Vehicle tier — higher tiers cost more for parts.</param>
        public static MaintenanceQuote GetQuote(
            MaintenanceCategory category,
            WorkshopType workshop,
            VehicleTier vehicleTier)
        {
            int idx = (int)category;
            if (idx < 0 || idx >= OfficialBaseCostKz.Length)
            {
                return new MaintenanceQuote(category, workshop, 0m, 0.0, 0.0, false, 0.0);
            }

            // Tier multiplier: Tier 1 = 0.70, Tier 2 = 1.0, Tier 3 = 1.25, Tier 4 = 1.60
            decimal tierCostMultiplier = vehicleTier switch
            {
                VehicleTier.Tier1_Entry => 0.70m,
                VehicleTier.Tier2_Standard => 1.00m,
                VehicleTier.Tier3_Comfort => 1.25m,
                VehicleTier.Tier4_Top => 1.60m,
                _ => 1.00m
            };

            decimal baseCost = OfficialBaseCostKz[idx] * tierCostMultiplier;
            double baseHours = OfficialBaseHours[idx];

            if (workshop == WorkshopType.Informal)
            {
                return new MaintenanceQuote(
                    category: category,
                    workshop: workshop,
                    costKz: Math.Round(baseCost * InformalCostMultiplier, 0),
                    immobilisationHours: baseHours * InformalTimeMultiplier,
                    durabilityFactor: InformalDurabilityFactor,
                    preservesMotorSelado: false,
                    inspectionFailRisk: InformalInspectionFailRisk);
            }

            return new MaintenanceQuote(
                category: category,
                workshop: workshop,
                costKz: Math.Round(baseCost, 0),
                immobilisationHours: baseHours,
                durabilityFactor: OfficialDurabilityFactor,
                preservesMotorSelado: true,
                inspectionFailRisk: OfficialInspectionFailRisk);
        }

        /// <summary>
        /// Returns the total cost of repairing all categories at a given workshop.
        /// Useful for "full service" estimate.
        /// </summary>
        public static decimal GetFullServiceCostKz(WorkshopType workshop, VehicleTier vehicleTier)
        {
            decimal total = 0m;
            int categoryCount = OfficialBaseCostKz.Length;
            for (int i = 0; i < categoryCount; i++)
            {
                var quote = GetQuote((MaintenanceCategory)i, workshop, vehicleTier);
                total += quote.CostKz;
            }
            return total;
        }
    }
}
