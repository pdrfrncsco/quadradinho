namespace Quadradinho.Economy
{
    /// <summary>
    /// Pure data contract representing a crew member (motorista or cobrador).
    /// Portable to UGS Cloud Code. Attributes affect daily performance and retention.
    /// </summary>
    public readonly struct CrewContract
    {
        /// <summary>Crew member identifier (unique per save).</summary>
        public readonly string MemberId;

        /// <summary>Display name in pt-AO (e.g. "Mário Tchissola").</summary>
        public readonly string DisplayName;

        /// <summary>Driver or Conductor.</summary>
        public readonly CrewRole Role;

        /// <summary>
        /// Fuel efficiency skill 0.0–1.0.
        /// 0.0 = wastes fuel (up to +20% consumption), 1.0 = optimal driving (up to -10%).
        /// </summary>
        public readonly double FuelEfficiencySkill;

        /// <summary>
        /// Honesty in daily closure 0.0–1.0.
        /// Low honesty = risk of skimming fares (up to 5% of gross missing on closure).
        /// </summary>
        public readonly double HonestyRating;

        /// <summary>
        /// Minimum vehicle quality index (0–100) this crew member demands to stay.
        /// If the assigned vehicle drops below this, they leave after 1–3 days.
        /// Top-tier drivers demand 60+; entry-level accept 20+.
        /// </summary>
        public readonly int MinVehicleQualityDemand;

        /// <summary>
        /// Daily wage expectation in Kz above the standard 65/35 split.
        /// 0 = accepts the default split; >0 = demands a bonus (reduces crew remainder).
        /// </summary>
        public readonly decimal DailyBonusDemandKz;

        public CrewContract(
            string memberId,
            string displayName,
            CrewRole role,
            double fuelEfficiencySkill,
            double honestyRating,
            int minVehicleQualityDemand,
            decimal dailyBonusDemandKz)
        {
            MemberId = memberId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            Role = role;
            FuelEfficiencySkill = Clamp01(fuelEfficiencySkill);
            HonestyRating = Clamp01(honestyRating);
            MinVehicleQualityDemand = minVehicleQualityDemand < 0 ? 0
                : minVehicleQualityDemand > 100 ? 100
                : minVehicleQualityDemand;
            DailyBonusDemandKz = dailyBonusDemandKz < 0m ? 0m : dailyBonusDemandKz;
        }

        /// <summary>True when this contract represents an active assigned crew member.</summary>
        public bool IsAssigned => !string.IsNullOrEmpty(MemberId);

        /// <summary>
        /// Creates a nominal crew contract with baseline 1.0x fuel consumption and 100% honesty.
        /// </summary>
        public static CrewContract CreateNominal(CrewRole role, string memberId = "nominal_crew", string displayName = "Tripulação Padrão")
        {
            return new CrewContract(
                memberId: memberId,
                displayName: displayName,
                role: role,
                fuelEfficiencySkill: 0.5,
                honestyRating: 1.0,
                minVehicleQualityDemand: 30,
                dailyBonusDemandKz: 0m);
        }

        /// <summary>
        /// Returns the consumption multiplier applied by this crew member's driving skill.
        /// Piecewise linear: 0.0 -> 1.20x, 0.5 -> 1.00x (nominal), 1.0 -> 0.90x.
        /// </summary>
        public double GetConsumptionMultiplier()
        {
            if (!IsAssigned)
            {
                return 1.0;
            }

            if (FuelEfficiencySkill <= 0.5)
            {
                return 1.20 - (FuelEfficiencySkill / 0.5) * 0.20;
            }

            return 1.00 - ((FuelEfficiencySkill - 0.5) / 0.5) * 0.10;
        }

        /// <summary>
        /// Returns true when the vehicle quality meets or exceeds the crew member's minimum requirement.
        /// </summary>
        public bool IsSatisfiedWithVehicle(int vehicleQualityIndex)
        {
            return !IsAssigned || vehicleQualityIndex >= MinVehicleQualityDemand;
        }

        /// <summary>
        /// Returns the fraction of gross revenue that may be skimmed due to dishonesty.
        /// Range: 0.0 (perfectly honest) to 0.05 (5% skimmed).
        /// </summary>
        public double GetSkimFraction()
        {
            if (!IsAssigned)
            {
                return 0.0;
            }

            return (1.0 - HonestyRating) * 0.05;
        }

        private static double Clamp01(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }
    }
}
