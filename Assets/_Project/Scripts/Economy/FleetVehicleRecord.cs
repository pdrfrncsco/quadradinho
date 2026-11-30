using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Immutable catalog specification DTO mirroring VehicleSpecSO in pure C# for Cloud Code portability.
    /// </summary>
    public readonly struct VehicleCatalogEntry
    {
        public readonly string VehicleId;
        public readonly string DisplayName;
        public readonly string EngineCode;
        public readonly int EngineDisplacementCc;
        public readonly VehicleTier Tier;
        public readonly FuelType FuelType;
        public readonly decimal PurchasePriceKz;
        public readonly int PassengerCapacity;
        public readonly double UrbanLitersPer100Km;
        public readonly bool DefaultHasAC;
        public readonly bool SupportsAcUpgrade;
        public readonly bool IsMotorSeladoEligible;
        public readonly float WearRateMultiplier;

        public VehicleCatalogEntry(
            string vehicleId,
            string displayName,
            string engineCode,
            int engineDisplacementCc,
            VehicleTier tier,
            FuelType fuelType,
            decimal purchasePriceKz,
            int passengerCapacity,
            double urbanLitersPer100Km,
            bool defaultHasAC,
            bool supportsAcUpgrade,
            bool isMotorSeladoEligible,
            float wearRateMultiplier = 1f)
        {
            VehicleId = vehicleId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            EngineCode = engineCode ?? string.Empty;
            EngineDisplacementCc = engineDisplacementCc > 0 ? engineDisplacementCc : 2494;
            Tier = tier;
            FuelType = fuelType;
            PurchasePriceKz = purchasePriceKz < 0m ? 0m : purchasePriceKz;
            PassengerCapacity = passengerCapacity > 0 ? passengerCapacity : 15;
            UrbanLitersPer100Km = urbanLitersPer100Km > 0.0 ? urbanLitersPer100Km : 11.5;
            DefaultHasAC = defaultHasAC;
            SupportsAcUpgrade = supportsAcUpgrade;
            IsMotorSeladoEligible = isMotorSeladoEligible;
            WearRateMultiplier = wearRateMultiplier > 0f ? wearRateMultiplier : 1f;
        }
    }

    /// <summary>
    /// Mutable runtime record representing one owned collective taxi in the player's fleet.
    /// Lives inside Quadradinho.Economy (pure C#) so all mutations execute uniformly offline or in Cloud Code.
    /// </summary>
    public sealed class FleetVehicleRecord
    {
        public string InstanceId { get; }
        public VehicleCatalogEntry Catalog { get; }
        public string PlateNumber { get; }

        public int MechanicalHealth { get; set; }
        public int AcCondition { get; set; }
        public int Cleanliness { get; set; }
        public int PaintAndCompliance { get; set; }
        public int Reputation { get; set; }

        public bool HasAcInstalled { get; set; }
        public bool HasMotorSelado { get; set; }
        public double RemainingImmobilisationHours { get; set; }
        public double OdometerKm { get; set; }
        public int CumulativeTrips { get; set; }
        public int ConsecutiveLowQualityDays { get; set; }
        public bool HasLotadorActive { get; set; }

        public bool PotLicensed { get; set; }
        public bool IvmPaid { get; set; }
        public bool SorcaInsured { get; set; }
        public bool InspectionValid { get; set; }

        public CrewContract AssignedDriver { get; set; }
        public CrewContract AssignedConductor { get; set; }

        public FleetVehicleRecord(
            string instanceId,
            VehicleCatalogEntry catalog,
            string plateNumber,
            int initialMechanicalHealth,
            int initialCleanliness,
            int initialPaintAndCompliance,
            int initialReputation)
        {
            InstanceId = instanceId ?? Guid.NewGuid().ToString("N");
            Catalog = catalog;
            PlateNumber = string.IsNullOrEmpty(plateNumber) ? "LD-00-01-GX" : plateNumber;

            MechanicalHealth = Clamp0100(initialMechanicalHealth);
            HasAcInstalled = catalog.DefaultHasAC;
            AcCondition = catalog.DefaultHasAC ? 90 : 0;
            Cleanliness = Clamp0100(initialCleanliness);
            PaintAndCompliance = Clamp0100(initialPaintAndCompliance);
            Reputation = Clamp0100(initialReputation);
            HasMotorSelado = catalog.IsMotorSeladoEligible;
        }

        public bool IsInWorkshop => RemainingImmobilisationHours > 0.01;
        public bool IsFunctionalAC => HasAcInstalled && AcCondition >= 50;

        public QualityComponents GetQualityComponents()
        {
            int complianceBonus = PotLicensed ? Math.Max(PaintAndCompliance, 75) : PaintAndCompliance;
            return new QualityComponents(
                MechanicalHealth,
                HasAcInstalled ? AcCondition : 0,
                Cleanliness,
                complianceBonus,
                Reputation);
        }

        public int ComputeQualityIndex()
        {
            QualityComponents comp = GetQualityComponents();
            return VehicleQualityIndex.ComputeIndex(in comp);
        }

        public ComplianceSnapshot BuildComplianceSnapshot()
        {
            decimal sorcaCost = ComplianceLedger.GetSorcaCostKz(Catalog.EngineDisplacementCc);
            decimal ivmCost = ComplianceLedger.GetIvmCostKz(Catalog.EngineDisplacementCc);

            return new ComplianceSnapshot(
                new ComplianceStatus(
                    ComplianceItemType.POT_License, PotLicensed,
                    ComplianceLedger.PotTotalLicenseKz, ComplianceLedger.PotFineNoLicenseKz, 0),
                new ComplianceStatus(
                    ComplianceItemType.IVM_Tax, IvmPaid,
                    ivmCost, Math.Round(ivmCost * ComplianceLedger.IvmLatePenaltyPercent / 100m, 0), 0),
                new ComplianceStatus(
                    ComplianceItemType.SORCA_Insurance, SorcaInsured,
                    sorcaCost, sorcaCost, 0),
                new ComplianceStatus(
                    ComplianceItemType.TechnicalInspection, InspectionValid,
                    ComplianceLedger.InspectionDefaultKz, ComplianceLedger.InspectionFineMinKz, 0));
        }

        /// <summary>
        /// Computes current resale value in Kz based on depreciation, quality, and "motor selado" status.
        /// Informal repairs break "motor selado" and reduce resale value.
        /// </summary>
        public decimal ComputeResaleValueKz()
        {
            int quality = ComputeQualityIndex();
            // Base resale is 55%..85% depending on quality
            double qualityFactor = 0.50 + (quality / 100.0) * 0.35;
            double motorSeladoBonus = HasMotorSelado ? 1.12 : 0.92;
            // Slight mileage depreciation up to 25%
            double mileagePenalty = Math.Max(0.75, 1.0 - (OdometerKm / 400_000.0) * 0.25);

            decimal value = Catalog.PurchasePriceKz * (decimal)(qualityFactor * motorSeladoBonus * mileagePenalty);
            return Math.Round(value, 0);
        }

        /// <summary>
        /// Applies daily road wear scaled by vehicle tier and road severity multiplier.
        /// </summary>
        public void ApplyDailyWear(double kmDriven, double roadWearFactor = 1.0)
        {
            OdometerKm += Math.Max(0.0, kmDriven);
            double scaledWear = (kmDriven / 220.0) * Catalog.WearRateMultiplier * Math.Max(0.5, roadWearFactor);

            int mechDrop = (int)Math.Ceiling(2.5 * scaledWear);
            int cleanDrop = (int)Math.Ceiling(6.0 * scaledWear);
            int acDrop = HasAcInstalled ? (int)Math.Ceiling(1.5 * scaledWear) : 0;

            MechanicalHealth = Clamp0100(MechanicalHealth - mechDrop);
            Cleanliness = Clamp0100(Cleanliness - cleanDrop);
            if (HasAcInstalled)
            {
                AcCondition = Clamp0100(AcCondition - acDrop);
            }
        }

        private static int Clamp0100(int v)
        {
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }
    }
}
