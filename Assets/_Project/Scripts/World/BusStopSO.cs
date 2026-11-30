using UnityEngine;

namespace Quadradinho.World
{
    /// <summary>
    /// Static Luanda stop / terminal specification for demand generation and boarding resolution.
    /// Assets live under Assets/_Project/Data/World/.
    /// </summary>
    [CreateAssetMenu(fileName = "BusStop_New", menuName = "Quadradinho/World/Bus Stop")]
    public sealed class BusStopSO : ScriptableObject
    {
        [Header("Identificação da Paragem")]
        public string stopId = "stop_congolenses";
        public string displayName = "Terminal dos Congolenses";
        public bool isMajorTerminal = true;

        [Header("Procura de Passageiros")]
        [Range(1, 30)]
        public int baseWaitingPassengers = 14;

        [Range(1, 40)]
        public int maxQueueSize = 26;

        [Min(2f)]
        public float replenishIntervalSeconds = 12f;

        [Range(1f, 3f)]
        public float peakHourDemandMultiplier = 1.65f;

        [Range(0f, 1f)]
        [Tooltip("Fraction of aboard passengers that typically alight at this stop (1.0 at major terminals).")]
        public float typicalAlightFraction = 0.75f;

        [Header("Perfis de Preferência (0–1)")]
        [Range(0f, 1f)]
        public float heatSensitiveShare = 0.40f;

        [Range(0f, 1f)]
        public float rushShare = 0.35f;

        [Range(0f, 1f)]
        public float budgetShare = 0.25f;
    }
}
