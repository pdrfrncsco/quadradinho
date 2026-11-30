using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Runtime vehicle component exposing <see cref="VehicleQualityIndex"/> and
    /// <see cref="VehicleAtStop"/> snapshots for player and rival vehicles in a corridor scene.
    /// </summary>
    public sealed class VehicleQualityComponent : MonoBehaviour
    {
        [Header("Identidade na Via")]
        [SerializeField]
        private string vehicleInstanceId = "player_hiace_01";

        [SerializeField]
        private string companyId = "player_company";

        [SerializeField]
        private string companyDisplayName = "Sua Frota";

        [Header("Estado de Qualidade (0–100)")]
        [SerializeField, Range(0, 100)]
        private int mechanicalHealth = 72;

        [SerializeField, Range(0, 100)]
        private int acCondition = 0;

        [SerializeField, Range(0, 100)]
        private int cleanliness = 68;

        [SerializeField, Range(0, 100)]
        private int paintAndCompliance = 70;

        [SerializeField, Range(0, 100)]
        private int reputation = 65;

        [SerializeField]
        private bool hasLotadorBoost;

        [SerializeField]
        private decimal currentFareKz = LuandaEconomyConstants.FarePerPassengerKz;

        private HiaceFuelSystem _fuelSystem;

        public string VehicleInstanceId => vehicleInstanceId;
        public string CompanyId => companyId;
        public string CompanyDisplayName => companyDisplayName;
        public bool HasLotadorBoost
        {
            get => hasLotadorBoost;
            set => hasLotadorBoost = value;
        }

        public int QualityIndex => VehicleQualityIndex.ComputeIndex(GetQualityComponents());
        public string QualityLabel => VehicleQualityIndex.GetQualityLabel(QualityIndex);

        private void Awake()
        {
            _fuelSystem = GetComponent<HiaceFuelSystem>();
        }

        public void SyncFromFleetRecord(FleetVehicleRecord record)
        {
            if (record == null)
            {
                return;
            }

            if (_fuelSystem == null)
            {
                _fuelSystem = GetComponent<HiaceFuelSystem>();
            }

            vehicleInstanceId = record.InstanceId;
            mechanicalHealth = record.MechanicalHealth;
            acCondition = record.HasAcInstalled ? record.AcCondition : 0;
            cleanliness = record.Cleanliness;
            paintAndCompliance = record.PaintAndCompliance;
            reputation = record.Reputation;
            hasLotadorBoost = record.HasLotadorActive;

            if (_fuelSystem != null)
            {
                _fuelSystem.SetAcRetrofit(record.HasAcInstalled, turnOn: record.IsFunctionalAC);
                if (record.AssignedDriver.IsAssigned)
                {
                    _fuelSystem.SetCrewEfficiencyMultiplier((float)record.AssignedDriver.GetConsumptionMultiplier());
                }
            }
        }

        public void ConfigureAsRival(
            string rivalId,
            string rivalCompanyId,
            string rivalCompanyName,
            int mech,
            int ac,
            int clean,
            int paint,
            int rep,
            bool lotadorBoost = false)
        {
            vehicleInstanceId = rivalId;
            companyId = rivalCompanyId;
            companyDisplayName = rivalCompanyName;
            mechanicalHealth = Mathf.Clamp(mech, 0, 100);
            acCondition = Mathf.Clamp(ac, 0, 100);
            cleanliness = Mathf.Clamp(clean, 0, 100);
            paintAndCompliance = Mathf.Clamp(paint, 0, 100);
            reputation = Mathf.Clamp(rep, 0, 100);
            hasLotadorBoost = lotadorBoost;
        }

        public QualityComponents GetQualityComponents()
        {
            bool specSupportsAc = _fuelSystem != null && _fuelSystem.ActiveSpec != null && _fuelSystem.ActiveSpec.hasFunctionalAC;
            int effectiveAc = (specSupportsAc || acCondition > 0) ? acCondition : 0;
            return new QualityComponents(mechanicalHealth, effectiveAc, cleanliness, paintAndCompliance, reputation);
        }

        /// <summary>
        /// Builds a pure-C# <see cref="VehicleAtStop"/> snapshot for <see cref="PassengerBoardingResolver"/>.
        /// </summary>
        public VehicleAtStop ToVehicleAtStop()
        {
            if (_fuelSystem == null)
            {
                _fuelSystem = GetComponent<HiaceFuelSystem>();
            }

            int capacity = _fuelSystem != null && _fuelSystem.ActiveSpec != null
                ? _fuelSystem.ActiveSpec.passengerCapacity
                : 15;
            int currentPax = _fuelSystem != null ? _fuelSystem.PassengerCount : 0;
            int openSeats = Mathf.Max(0, capacity - currentPax);
            VehicleTier tier = _fuelSystem != null && _fuelSystem.ActiveSpec != null
                ? _fuelSystem.ActiveSpec.tier
                : VehicleTier.Tier2_Standard;

            bool acFunctional = (_fuelSystem != null && _fuelSystem.IsAcRunning) || acCondition >= 50;

            return new VehicleAtStop(
                vehicleId: vehicleInstanceId,
                companyId: companyId,
                qualityIndex: QualityIndex,
                hasFunctionalAC: acFunctional,
                availableSeats: openSeats,
                fareKz: currentFareKz,
                tier: tier,
                totalSeats: capacity,
                hasLotadorBoost: hasLotadorBoost);
        }
    }
}
