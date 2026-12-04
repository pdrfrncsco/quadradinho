using Quadradinho.Core;
using UnityEngine;

namespace Quadradinho.World
{
    /// <summary>
    /// Normalized road surface class parsed from OpenStreetMap/GeoJSON <c>properties.surface</c>.
    /// </summary>
    public enum RoadSurfaceKind
    {
        Asphalt = 0,
        Ground = 1,
        Dirt = 2,
        Unpaved = 3
    }

    /// <summary>
    /// Lightweight surface metadata attached to road meshes/colliders so vehicle suspension and
    /// wear models can differentiate paved avenues from Luanda dirt/unpaved streets.
    /// </summary>
    public sealed class RoadSurfaceTag : MonoBehaviour, IRoadSurfaceInfo
    {
        public const float DegradedRollingResistanceMultiplier = 1.12f;
        [SerializeField]
        private RoadSurfaceKind surfaceKind = RoadSurfaceKind.Asphalt;

        [SerializeField]
        private string rawSurface = "asphalt";

        [SerializeField]
        private string highwayType = "tertiary";

        [SerializeField]
        private int averageLanes = 2;

        [SerializeField]
        private int combinedSegmentCount = 1;

        [SerializeField, Min(0.5f)]
        private float suspensionWearMultiplier = 1.0f;

        public RoadSurfaceKind SurfaceKind => surfaceKind;
        public string RawSurface => rawSurface;
        public string HighwayType => highwayType;
        public int AverageLanes => averageLanes;
        public int CombinedSegmentCount => combinedSegmentCount;
        public float SuspensionWearMultiplier => suspensionWearMultiplier;
        public bool IsUnpavedOrDirt => surfaceKind != RoadSurfaceKind.Asphalt;
        public bool IsDegradedOrUnpaved => IsUnpavedOrDirt;
        public float RollingResistanceMultiplier => IsUnpavedOrDirt ? DegradedRollingResistanceMultiplier : 1.0f;

        public void Configure(
            RoadSurfaceKind kind,
            string rawSurfaceTag,
            string highway,
            int lanes,
            int segmentCount)
        {
            surfaceKind = kind;
            rawSurface = string.IsNullOrWhiteSpace(rawSurfaceTag) ? "asphalt" : rawSurfaceTag.Trim();
            highwayType = string.IsNullOrWhiteSpace(highway) ? "unclassified" : highway.Trim();
            averageLanes = Mathf.Max(1, lanes);
            combinedSegmentCount = Mathf.Max(1, segmentCount);
            suspensionWearMultiplier = kind switch
            {
                RoadSurfaceKind.Dirt => 1.55f,
                RoadSurfaceKind.Ground => 1.45f,
                RoadSurfaceKind.Unpaved => 1.38f,
                _ => 1.0f
            };
        }

        public static RoadSurfaceKind ParseSurfaceKind(string surfaceValue)
        {
            if (string.IsNullOrWhiteSpace(surfaceValue))
            {
                return RoadSurfaceKind.Asphalt;
            }

            switch (surfaceValue.Trim().ToLowerInvariant())
            {
                case "ground":
                    return RoadSurfaceKind.Ground;
                case "dirt":
                case "earth":
                case "mud":
                case "sand":
                    return RoadSurfaceKind.Dirt;
                case "unpaved":
                case "gravel":
                case "compacted":
                case "fine_gravel":
                    return RoadSurfaceKind.Unpaved;
                default:
                    return RoadSurfaceKind.Asphalt;
            }
        }
    }
}
