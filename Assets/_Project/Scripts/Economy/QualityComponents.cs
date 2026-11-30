namespace Quadradinho.Economy
{
    /// <summary>
    /// Input data for <see cref="VehicleQualityIndex"/> calculation.
    /// Each component is an integer percentage of its maximum weight.
    /// Pure C# struct for Cloud Code portability.
    /// </summary>
    public readonly struct QualityComponents
    {
        /// <summary>
        /// Mechanical health 0–100 (engine, suspension, brakes, tyres).
        /// Weight in final index: 30 points.
        /// </summary>
        public readonly int MechanicalHealth;

        /// <summary>
        /// Air conditioning status 0–100 (0 = broken/absent, 100 = fully functional + cold).
        /// Weight in final index: 20 points.
        /// </summary>
        public readonly int AcCondition;

        /// <summary>
        /// Exterior and interior cleanliness 0–100.
        /// Weight in final index: 15 points.
        /// </summary>
        public readonly int Cleanliness;

        /// <summary>
        /// Paint quality and POT/GPL compliance status 0–100.
        /// (100 = freshly painted candongueiro blue+white, full POT licence).
        /// Weight in final index: 15 points.
        /// </summary>
        public readonly int PaintAndCompliance;

        /// <summary>
        /// Reputation score 0–100 (no short routes, on-time, no incidents).
        /// Weight in final index: 20 points.
        /// </summary>
        public readonly int Reputation;

        public QualityComponents(
            int mechanicalHealth,
            int acCondition,
            int cleanliness,
            int paintAndCompliance,
            int reputation)
        {
            MechanicalHealth = Clamp0100(mechanicalHealth);
            AcCondition = Clamp0100(acCondition);
            Cleanliness = Clamp0100(cleanliness);
            PaintAndCompliance = Clamp0100(paintAndCompliance);
            Reputation = Clamp0100(reputation);
        }

        private static int Clamp0100(int v)
        {
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }
    }
}
