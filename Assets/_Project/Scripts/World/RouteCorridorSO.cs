using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.World
{
    /// <summary>
    /// Static ScriptableObject defining one of the 6 Luanda corridors for runtime adaptation,
    /// passenger profiles, road wear, lighting atmosphere, and dynamic stops.
    /// Assets live under Assets/_Project/Data/Corridors/.
    /// </summary>
    [CreateAssetMenu(fileName = "Corridor_New", menuName = "Quadradinho/World/Route Corridor")]
    public sealed class RouteCorridorSO : ScriptableObject
    {
        public LuandaCorridorId corridorId = LuandaCorridorId.CircuitoCentral;
        public string corridorKey = "01_Circuito_Central";
        public string displayName = "01 • Circuito Central";

        [TextArea(2, 3)]
        public string stopsSummaryPtAo = "Mutamba ↔ São Paulo ↔ Congolenses ↔ Kinaxixe";

        [TextArea(2, 3)]
        public string tacticalNotesPtAo = "Procura alta e regular; fiscalização frequente; rota inicial segura.";

        [Header("4 Paragens Principais do Corredor")]
        public string[] stopNames =
        {
            "Terminal da Mutamba",
            "Paragem São Paulo",
            "Terminal dos Congolenses",
            "Largo do Kinaxixe"
        };

        [Header("Atmosfera & Horário Operacional")]
        [Range(5f, 20f)]
        public float startHour = 6.5f;
        [Range(5f, 75f)]
        public float sunElevationDeg = 48f;
        public Color sunColor = new Color(1f, 0.95f, 0.86f);
        [Range(0.2f, 2f)]
        public float sunIntensity = 1.35f;
        public Color roadTint = new Color(0.17f, 0.19f, 0.22f);

        [Header("Parâmetros Económicos")]
        public double lengthKm = 8.5;
        public float baseDemandMultiplier = 1.05f;
        public float roadWearFactor = 0.85f;
        public bool requiresAcStrictly = false;
        public bool supportsShortRouting = false;
        public long baseFareKz = 300;
    }
}
