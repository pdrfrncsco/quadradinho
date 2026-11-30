using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Static ScriptableObject profile for an AI driver or cobrador candidate in Luanda.
    /// Assets live under Assets/_Project/Data/Crew/.
    /// </summary>
    [CreateAssetMenu(fileName = "CrewMember_New", menuName = "Quadradinho/Crew/Crew Member")]
    public sealed class CrewMemberSO : ScriptableObject
    {
        public string memberId = "driver_mario";
        public string displayName = "Mário Tchissola";
        public CrewRole role = CrewRole.Driver;

        [TextArea(2, 3)]
        public string bioPtAo = "Motorista experiente do corredor Mutamba–Congolenses. Condução económica.";

        [Header("Atributos Económicos")]
        [Range(0f, 1f)]
        public float fuelEfficiencySkill = 0.72f;

        [Range(0f, 1f)]
        public float honestyRating = 0.95f;

        [Range(0, 100)]
        public int minVehicleQualityDemand = 55;

        [Min(0)]
        public long dailyBonusDemandKz = 0;

        [Min(0)]
        public long hiringFeeKz = 25000;

        public CrewContract ToContract()
        {
            return new CrewContract(
                memberId: memberId,
                displayName: displayName,
                role: role,
                fuelEfficiencySkill: fuelEfficiencySkill,
                honestyRating: honestyRating,
                minVehicleQualityDemand: minVehicleQualityDemand,
                dailyBonusDemandKz: dailyBonusDemandKz);
        }
    }
}
