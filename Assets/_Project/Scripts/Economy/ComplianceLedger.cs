using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Status of a single compliance item for a vehicle.
    /// </summary>
    public readonly struct ComplianceStatus
    {
        public readonly ComplianceItemType ItemType;

        /// <summary>Whether this item is currently paid/valid.</summary>
        public readonly bool IsValid;

        /// <summary>Cost paid (or due) in Kwanzas.</summary>
        public readonly decimal CostKz;

        /// <summary>Fine incurred if operating without this item.</summary>
        public readonly decimal FineIfMissingKz;

        /// <summary>Expiry day number (game days). 0 = no expiry tracking.</summary>
        public readonly int ExpiryDay;

        public ComplianceStatus(
            ComplianceItemType itemType,
            bool isValid,
            decimal costKz,
            decimal fineIfMissingKz,
            int expiryDay)
        {
            ItemType = itemType;
            IsValid = isValid;
            CostKz = costKz < 0m ? 0m : costKz;
            FineIfMissingKz = fineIfMissingKz < 0m ? 0m : fineIfMissingKz;
            ExpiryDay = expiryDay < 0 ? 0 : expiryDay;
        }
    }

    /// <summary>
    /// Complete compliance snapshot for a vehicle.
    /// </summary>
    public readonly struct ComplianceSnapshot
    {
        public readonly ComplianceStatus PotLicense;
        public readonly ComplianceStatus IvmTax;
        public readonly ComplianceStatus SorcaInsurance;
        public readonly ComplianceStatus TechnicalInspection;

        /// <summary>Total annual compliance cost if all items are paid.</summary>
        public readonly decimal TotalAnnualCostKz;

        /// <summary>Total fines exposure if operating fully informal.</summary>
        public readonly decimal TotalFineExposureKz;

        /// <summary>True if all 4 items are valid.</summary>
        public readonly bool IsFullyCompliant;

        public ComplianceSnapshot(
            ComplianceStatus potLicense,
            ComplianceStatus ivmTax,
            ComplianceStatus sorcaInsurance,
            ComplianceStatus technicalInspection)
        {
            PotLicense = potLicense;
            IvmTax = ivmTax;
            SorcaInsurance = sorcaInsurance;
            TechnicalInspection = technicalInspection;

            TotalAnnualCostKz = potLicense.CostKz + ivmTax.CostKz
                + sorcaInsurance.CostKz + technicalInspection.CostKz;
            TotalFineExposureKz = potLicense.FineIfMissingKz + ivmTax.FineIfMissingKz
                + sorcaInsurance.FineIfMissingKz + technicalInspection.FineIfMissingKz;
            IsFullyCompliant = potLicense.IsValid && ivmTax.IsValid
                && sorcaInsurance.IsValid && technicalInspection.IsValid;
        }
    }

    /// <summary>
    /// Computes compliance costs and fine exposure for collective taxis in Luanda.
    /// All values sourced from 01-luanda-economy-rules.md (ANTT, AGT, ARSEG 2026).
    ///
    /// Reference costs (Hiace H200, 2.5L/2.7L = >2,401cc bracket):
    ///   POT License:     52,800 (activity) + 35,200 (vehicle) = 88,000 Kz
    ///   IVM Tax:         9,200 Kz/year
    ///   SORCA Insurance: 108,900 Kz (1,501–2,500cc) or 119,451 Kz (>2,500cc)
    ///   Inspection:      20,000 Kz (game default)
    ///
    /// Pure C# for Cloud Code portability.
    /// </summary>
    public static class ComplianceLedger
    {
        // --- POT / GPL Licensing (ANTT) ---
        public const decimal PotActivityLicenseKz = 52_800m;
        public const decimal PotVehicleLicenseKz = 35_200m;
        public const decimal PotTotalLicenseKz = PotActivityLicenseKz + PotVehicleLicenseKz;
        public const decimal PotFineNoLicenseKz = 79_500m;

        // --- IVM (AGT annual, engine displacement brackets) ---
        public const decimal Ivm_1801_2400cc_Kz = 6_750m;
        public const decimal Ivm_Above2400cc_Kz = 9_200m;
        public const decimal IvmLatePenaltyPercent = 25m; // 25% fine for late payment

        // --- SORCA Insurance (ARSEG taxi collective proposal) ---
        public const decimal Sorca_Upto1500cc_Kz = 95_000m;
        public const decimal Sorca_1501_2500cc_Kz = 108_900m;
        public const decimal Sorca_Above2500cc_Kz = 119_451m;

        // --- Technical Inspection ---
        public const decimal InspectionDefaultKz = 20_000m;
        public const decimal InspectionFineMinKz = 25_000m;
        public const decimal InspectionFineMaxKz = 125_000m;

        // --- Road Fines (UCF base ~88 Kz) ---
        public const decimal RoadFineMinKz = 2_640m;    // 30 UCF
        public const decimal RoadFineMaxKz = 105_600m;   // 1,200 UCF
        public const decimal RoadFineSevereMaxKz = 528_000m; // 6,000 UCF

        /// <summary>
        /// Returns the SORCA insurance cost based on engine displacement.
        /// </summary>
        public static decimal GetSorcaCostKz(double engineDisplacementCc)
        {
            if (engineDisplacementCc <= 1500.0) return Sorca_Upto1500cc_Kz;
            if (engineDisplacementCc <= 2500.0) return Sorca_1501_2500cc_Kz;
            return Sorca_Above2500cc_Kz;
        }

        /// <summary>
        /// Returns the IVM annual tax based on engine displacement.
        /// </summary>
        public static decimal GetIvmCostKz(double engineDisplacementCc)
        {
            if (engineDisplacementCc <= 2400.0) return Ivm_1801_2400cc_Kz;
            return Ivm_Above2400cc_Kz;
        }

        /// <summary>
        /// Builds the initial compliance status for a newly purchased vehicle.
        /// All items start as invalid (unpaid). The player must choose what to formalise.
        /// </summary>
        /// <param name="engineDisplacementCc">Engine displacement in cc (e.g. 2494 for 2KD-FTV).</param>
        public static ComplianceSnapshot CreateDefaultSnapshot(double engineDisplacementCc)
        {
            decimal sorcaCost = GetSorcaCostKz(engineDisplacementCc);
            decimal ivmCost = GetIvmCostKz(engineDisplacementCc);

            return new ComplianceSnapshot(
                potLicense: new ComplianceStatus(
                    ComplianceItemType.POT_License, false, PotTotalLicenseKz, PotFineNoLicenseKz, 0),
                ivmTax: new ComplianceStatus(
                    ComplianceItemType.IVM_Tax, false, ivmCost,
                    Math.Round(ivmCost * IvmLatePenaltyPercent / 100m, 0), 0),
                sorcaInsurance: new ComplianceStatus(
                    ComplianceItemType.SORCA_Insurance, false, sorcaCost,
                    sorcaCost, 0), // Fine = full premium if caught uninsured
                technicalInspection: new ComplianceStatus(
                    ComplianceItemType.TechnicalInspection, false, InspectionDefaultKz,
                    InspectionFineMinKz, 0));
        }

        /// <summary>
        /// Computes the total annual compliance cost for a Hiace H200 (2.5L = 2,494cc).
        /// Reference: 88,000 + 9,200 + 108,900 + 20,000 = 226,100 Kz/year.
        /// </summary>
        public static decimal ComputeHiaceAnnualComplianceCostKz()
        {
            return PotTotalLicenseKz + Ivm_Above2400cc_Kz + Sorca_1501_2500cc_Kz + InspectionDefaultKz;
        }

        /// <summary>
        /// Estimates the daily amortised compliance cost (÷ 288 working days = 24 days × 12 months).
        /// Useful for daily closure projections.
        /// </summary>
        public static decimal ComputeDailyAmortisedComplianceCostKz(double engineDisplacementCc)
        {
            decimal annual = PotTotalLicenseKz + GetIvmCostKz(engineDisplacementCc)
                + GetSorcaCostKz(engineDisplacementCc) + InspectionDefaultKz;
            return Math.Round(annual / 288m, 0);
        }
    }
}
