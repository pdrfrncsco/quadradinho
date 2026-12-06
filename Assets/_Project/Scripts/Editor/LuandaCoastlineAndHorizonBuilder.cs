using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Generates Luanda's realistic coastal geography, smoothed Unity Terrain (513x513 with LOD)
    /// driven by offline DEM elevation, western/northwestern Baía de Luanda water,
    /// low-poly Ilha de Luanda horizon, 3 km VistaTerrain_Backdrop, per-quadrant distant
    /// urban silhouettes, and URP High/Low_Legacy compatible atmospheric fog.
    /// </summary>
    internal static class LuandaCoastlineAndHorizonBuilder
    {
        public const int TerrainHeightmapResolution = 513;
        public const float TerrainBaseY = -8.0f;
        public const float TerrainTotalHeight = 120.0f;

        private const float GroundY = LuandaGeoJsonRoadImporter.GroundElevationY;
        private const float BayWaterY = LuandaGeoJsonRoadImporter.BayWaterElevationY;
        private const float VistaExtensionMeters = 3000f;
        private const float WaterOverlapUnderShoreMeters = 1.15f;
        private const float UvTileMeters = 24f;

        private const string BackdropUrbanMatPath = "Assets/_Project/Materials/Mat_Luanda_BackdropUrban.mat";
        private const string SkyboxMatPath = "Assets/_Project/Materials/Mat_Luanda_Skybox.mat";
        private const string TerrainMatPath = "Assets/_Project/Materials/Mat_Luanda_Terrain.mat";
        private const string IlhaHorizonMatPath = "Assets/_Project/Materials/Mat_Luanda_IlhaHorizon.mat";
        private const string IlhaHorizonTexPath = "Assets/_Project/Data/Maps/Tex_Luanda_IlhaHorizon.png";
        private const string TerrainLayerAssetPath = "Assets/_Project/Data/Maps/Luanda_TerrainLayer.terrainlayer";
        private const string TerrainGroundTexturePath = "Assets/_Project/Data/Maps/Tex_Luanda_TerrainGround.png";

        // Smooth mainland shoreline control points (walking South Samba -> Praia do Bispo -> Fortaleza ->
        // Marginal Av. 4 de Fevereiro -> Porto -> Boavista -> Sonils -> Sambizanga -> Cacuaco).
        // Continental land lies strictly to the RIGHT of the oriented curve; Bay / Atlantic Ocean lies to the LEFT.
        private static readonly Vector2[] CoastlineControlPoints =
        {
            new Vector2(-2100f, -6000f),
            new Vector2(-1500f, -3500f),
            new Vector2(-1345f, -1900f), // Samba South / Vala 1 coast
            new Vector2(-1335f, -1500f),
            new Vector2(-1445f, -1050f), // Samba West waterfront
            new Vector2(-1440f, -750f),
            new Vector2(-1240f, -480f),
            new Vector2(-1015f, -320f),  // Praia do Bispo / Massano de Amorim west
            new Vector2(-1005f, -160f),
            new Vector2(-970f, 0f),      // Chicala South / Enseada do Bispo
            new Vector2(-655f, 275f),
            new Vector2(-608f, 388f),    // Rotunda Agostinho Neto / Fortaleza West
            new Vector2(-495f, 412f),    // Fortaleza de São Miguel headland
            new Vector2(-415f, 405f),
            new Vector2(-372f, 275f),    // Av. 4 de Fevereiro (Marginal West)
            new Vector2(-205f, 212f),    // Marginal Central
            new Vector2(-60f, 236f),
            new Vector2(95f, 298f),
            new Vector2(185f, 378f),     // Marginal East / Porto approach
            new Vector2(295f, 565f),     // Diogo Cão waterfront
            new Vector2(490f, 540f),     // Zona Portuária
            new Vector2(735f, 575f),     // Boavista corner
            new Vector2(1080f, 655f),    // Rua da Boavista coast
            new Vector2(1570f, 865f),    // Porto / Sonils wharf
            new Vector2(1940f, 975f),    // Sonils north jetty
            new Vector2(2050f, 1300f),   // Sambizanga / São Pedro bayfront
            new Vector2(2005f, 1600f),
            new Vector2(2230f, 1850f),
            new Vector2(2390f, 2250f),   // Northern Sambizanga playable coast
            new Vector2(2650f, 3500f),   // Cacuaco coastline
            new Vector2(3000f, 6000f)
        };

        private readonly struct IlhaCapsuleSegment
        {
            public readonly Vector2 A;
            public readonly Vector2 B;
            public readonly float CapsuleRadius;

            public IlhaCapsuleSegment(Vector2 a, Vector2 b, float capsuleRadius)
            {
                A = a;
                B = b;
                CapsuleRadius = capsuleRadius;
            }
        }

        internal readonly struct HorizonBuildSummary
        {
            public readonly Bounds PlayableLandBounds;
            public readonly int BackdropNorthBuildingCount;
            public readonly int BackdropEastBuildingCount;
            public readonly int BackdropSouthBuildingCount;
            public readonly int BackdropDrawCallsAdded;

            public HorizonBuildSummary(
                Bounds playableLandBounds,
                int northCount,
                int eastCount,
                int southCount,
                int drawCallsAdded)
            {
                PlayableLandBounds = playableLandBounds;
                BackdropNorthBuildingCount = northCount;
                BackdropEastBuildingCount = eastCount;
                BackdropSouthBuildingCount = southCount;
                BackdropDrawCallsAdded = drawCallsAdded;
            }
        }

        internal sealed class TerrainHeightContext
        {
            public readonly Bounds LandBounds;
            public readonly Terrain TerrainComponent;
            public readonly TerrainData Data;
            public readonly int Resolution;
            public readonly float[,] WorldHeights;

            public TerrainHeightContext(Bounds landBounds, Terrain terrainComponent, TerrainData data, float[,] worldHeights)
            {
                LandBounds = landBounds;
                TerrainComponent = terrainComponent;
                Data = data;
                Resolution = data.heightmapResolution;
                WorldHeights = worldHeights;
            }

            public float SampleWorldY(float worldX, float worldZ)
            {
                float u = Mathf.Clamp01((worldX - LandBounds.min.x) / Mathf.Max(0.01f, LandBounds.size.x));
                float v = Mathf.Clamp01((worldZ - LandBounds.min.z) / Mathf.Max(0.01f, LandBounds.size.z));

                float fx = u * (Resolution - 1);
                float fz = v * (Resolution - 1);

                int x0 = Mathf.FloorToInt(fx);
                int z0 = Mathf.FloorToInt(fz);
                int x1 = Mathf.Min(Resolution - 1, x0 + 1);
                int z1 = Mathf.Min(Resolution - 1, z0 + 1);

                float tx = fx - x0;
                float tz = fz - z0;

                float h00 = WorldHeights[z0, x0];
                float h10 = WorldHeights[z0, x1];
                float h01 = WorldHeights[z1, x0];
                float h11 = WorldHeights[z1, x1];

                float hx0 = Mathf.Lerp(h00, h10, tx);
                float hx1 = Mathf.Lerp(h01, h11, tx);
                return Mathf.Lerp(hx0, hx1, tz);
            }

            public void CommitHeightsToTerrain()
            {
                int res = Resolution;
                var normalized = new float[res, res];
                for (int gz = 0; gz < res; gz++)
                {
                    for (int gx = 0; gx < res; gx++)
                    {
                        normalized[gz, gx] = Mathf.Clamp01((WorldHeights[gz, gx] - TerrainBaseY) / TerrainTotalHeight);
                    }
                }

                Data.SetHeights(0, 0, normalized);
                if (TerrainComponent != null && TerrainComponent.TryGetComponent(out TerrainCollider col))
                {
                    col.terrainData = Data;
                }
            }
        }

        private sealed class CoastalCurveSampler
        {
            public readonly Vector2[] Points;

            public CoastalCurveSampler()
            {
                Points = SampleCatmullRom(CoastlineControlPoints, subdivisionsPerSegment: 8);
            }

            public float SignedLandDistance(float px, float pz)
            {
                float bestDistSq = float.MaxValue;
                float bestSign = 1f;
                int count = Points.Length;

                for (int i = 0; i < count - 1; i++)
                {
                    Vector2 a = Points[i];
                    Vector2 b = Points[i + 1];
                    Vector2 ab = b - a;
                    float lenSq = ab.sqrMagnitude;
                    if (lenSq < 1e-6f) continue;

                    float t = Mathf.Clamp01(((px - a.x) * ab.x + (pz - a.y) * ab.y) / lenSq);
                    Vector2 closest = a + ab * t;
                    float vx = px - closest.x;
                    float vz = pz - closest.y;
                    float dSq = vx * vx + vz * vz;

                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        if (t > 0.0001f && t < 0.9999f)
                        {
                            bestSign = (vx * ab.y - vz * ab.x) >= 0f ? 1f : -1f;
                        }
                        else
                        {
                            Vector2 n = new Vector2(ab.y, -ab.x).normalized;
                            if (t <= 0.0001f && i > 0)
                            {
                                Vector2 prev = Points[i] - Points[i - 1];
                                if (prev.sqrMagnitude > 1e-6f)
                                {
                                    n = (n + new Vector2(prev.y, -prev.x).normalized).normalized;
                                }
                            }
                            else if (t >= 0.9999f && i + 2 < count)
                            {
                                Vector2 next = Points[i + 2] - Points[i + 1];
                                if (next.sqrMagnitude > 1e-6f)
                                {
                                    n = (n + new Vector2(next.y, -next.x).normalized).normalized;
                                }
                            }
                            bestSign = (vx * n.x + vz * n.y) >= 0f ? 1f : -1f;
                        }
                    }
                }

                return bestSign * Mathf.Sqrt(bestDistSq);
            }
        }

        private const float IlhaCorridorCellSize = 80f;
        private const float IlhaSearchMarginMeters = 80f;

        private static CoastalCurveSampler _cachedCurve;
        private static CoastalCurveSampler Curve => _cachedCurve ?? (_cachedCurve = new CoastalCurveSampler());

        private static readonly List<IlhaCapsuleSegment> _ilhaSegments = new List<IlhaCapsuleSegment>(256);
        private static readonly Dictionary<long, List<int>> _ilhaGrid = new Dictionary<long, List<int>>(256);
        private static Bounds _ilhaSearchBounds;
        private static bool _hasIlhaSegments;

        public static void SetRoadLandMask(List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads)
        {
            // MVP Núcleo Ouro: do NOT extend Terrain landmass out into the Baía de Luanda for Ilha de Luanda roads.
            // Ilha de Luanda is rendered across the bay as a lightweight low-poly horizon silhouette (no Collider).
            _ilhaSegments.Clear();
            _ilhaGrid.Clear();
            _ilhaSearchBounds = default;
            _hasIlhaSegments = false;
        }

        public static float MainlandSignedLandDistance(float x, float z)
        {
            return Curve.SignedLandDistance(x, z);
        }

        public static float SignedLandDistance(float x, float z)
        {
            float mainlandDist = Curve.SignedLandDistance(x, z);
            if (!_hasIlhaSegments)
            {
                return mainlandDist;
            }

            float ilhaLandDist = EvaluateIlhaLandDistance(x, z);
            return Mathf.Max(mainlandDist, ilhaLandDist);
        }

        private static float EvaluateIlhaLandDistance(float x, float z)
        {
            if (!_hasIlhaSegments ||
                x < _ilhaSearchBounds.min.x || x > _ilhaSearchBounds.max.x ||
                z < _ilhaSearchBounds.min.z || z > _ilhaSearchBounds.max.z)
            {
                return -IlhaSearchMarginMeters;
            }

            int cx = Mathf.FloorToInt(x / IlhaCorridorCellSize);
            int cz = Mathf.FloorToInt(z / IlhaCorridorCellSize);

            float bestSigned = -IlhaSearchMarginMeters;
            var p = new Vector2(x, z);

            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!_ilhaGrid.TryGetValue(PackCellKey(cx + dx, cz + dz), out List<int> indices))
                    {
                        continue;
                    }

                    for (int i = 0; i < indices.Count; i++)
                    {
                        IlhaCapsuleSegment seg = _ilhaSegments[indices[i]];
                        float d = DistancePointToSegment2D(p, seg.A, seg.B);
                        float signed = seg.CapsuleRadius - d;
                        if (signed > bestSigned)
                        {
                            bestSigned = signed;
                        }
                    }
                }
            }

            return bestSigned;
        }

        private static long PackCellKey(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }

        private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f)
            {
                return Vector2.Distance(p, a);
            }

            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + ab * t);
        }

        public static Bounds ComputePlayableLandBounds(Bounds roadBounds)
        {
            float minX = Mathf.Min(roadBounds.min.x - 220f, -780f);
            float maxX = roadBounds.max.x + 220f;
            float minZ = roadBounds.min.z - 220f;
            float maxZ = roadBounds.max.z + 220f;

            Vector3 center = new Vector3((minX + maxX) * 0.5f, GroundY, (minZ + maxZ) * 0.5f);
            Vector3 size = new Vector3(maxX - minX, 1f, maxZ - minZ);
            return new Bounds(center, size);
        }

        public static void ConfigureAtmosphericFogAndSkybox()
        {
            Color horizonMistColor = new Color(0.79f, 0.82f, 0.86f, 1f);

            Shader skyShader = Shader.Find("Skybox/Procedural");
            if (skyShader != null)
            {
                var skyMat = AssetDatabase.LoadAssetAtPath<Material>(SkyboxMatPath);
                if (skyMat == null)
                {
                    skyMat = new Material(skyShader);
                    AssetDatabase.CreateAsset(skyMat, SkyboxMatPath);
                }
                if (skyMat.HasProperty("_SunSize")) skyMat.SetFloat("_SunSize", 0.04f);
                if (skyMat.HasProperty("_SunSizeConvergence")) skyMat.SetFloat("_SunSizeConvergence", 5f);
                if (skyMat.HasProperty("_AtmosphereThickness")) skyMat.SetFloat("_AtmosphereThickness", 0.55f);
                if (skyMat.HasProperty("_SkyTint")) skyMat.SetColor("_SkyTint", new Color(0.50f, 0.52f, 0.55f, 1f));
                if (skyMat.HasProperty("_GroundColor")) skyMat.SetColor("_GroundColor", horizonMistColor);
                if (skyMat.HasProperty("_Exposure")) skyMat.SetFloat("_Exposure", 1.15f);
                EditorUtility.SetDirty(skyMat);
                RenderSettings.skybox = skyMat;
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = horizonMistColor;
            RenderSettings.fogStartDistance = 260f;
            RenderSettings.fogEndDistance = 1750f;
        }

        /// <summary>
        /// Creates the smoothed 513x513 Unity Terrain (<c>Luanda_Terrain</c>) from the offline DEM grid
        /// with coastal submerged transition west of Av. 4 de Fevereiro, 3-pass smoothing, and LOD pixelError.
        /// </summary>
        public static TerrainHeightContext CreateSmoothedTerrain(
            Bounds roadBounds,
            LuandaElevationFetcher.ElevationGridData elevationGrid,
            double originLon,
            double originLat,
            float worldScale,
            float verticalScale,
            LuandaGeoJsonRoadImporter.MapReliefMode reliefMode = LuandaGeoJsonRoadImporter.MapReliefMode.FlatBase)
        {
            Bounds landBounds = ComputePlayableLandBounds(roadBounds);
            int res = TerrainHeightmapResolution;

            var terrainData = new TerrainData
            {
                name = "Luanda_TerrainData",
                heightmapResolution = res,
                alphamapResolution = 64,
                baseMapResolution = 64,
                size = new Vector3(landBounds.size.x, TerrainTotalHeight, landBounds.size.z)
            };

            // Save TerrainData as an asset BEFORE assigning TerrainLayers so Unity initializes its alphamap textures without warnings.
            AssetDatabase.CreateAsset(terrainData, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/Luanda_TerrainData.asset");

            TerrainLayer layer = EnsureTerrainLayer();
            terrainData.terrainLayers = new[] { layer };
            int alphaRes = terrainData.alphamapResolution;
            var alphas = new float[alphaRes, alphaRes, 1];
            for (int az = 0; az < alphaRes; az++)
            {
                for (int ax = 0; ax < alphaRes; ax++)
                {
                    alphas[az, ax, 0] = 1f;
                }
            }
            terrainData.SetAlphamaps(0, 0, alphas);
            terrainData.RefreshPrototypes();
            terrainData.SetBaseMapDirty();

            var worldHeights = new float[res, res];
            float minX = landBounds.min.x;
            float minZ = landBounds.min.z;
            float stepX = landBounds.size.x / (res - 1);
            float stepZ = landBounds.size.z / (res - 1);

            if (reliefMode == LuandaGeoJsonRoadImporter.MapReliefMode.FlatBase)
            {
                for (int gz = 0; gz < res; gz++)
                {
                    float wz = minZ + gz * stepZ;
                    for (int gx = 0; gx < res; gx++)
                    {
                        float wx = minX + gx * stepX;
                        worldHeights[gz, gx] = ApplyFlatBaseCoastalTransition(wx, wz);
                    }
                }
            }
            else
            {
                for (int gz = 0; gz < res; gz++)
                {
                    float wz = minZ + gz * stepZ;
                    for (int gx = 0; gx < res; gx++)
                    {
                        float wx = minX + gx * stepX;
                        float demMeters = elevationGrid != null
                            ? elevationGrid.SampleMetersAtWorldXZ(wx, wz, originLon, originLat, worldScale)
                            : 0f;
                        float yDem = demMeters * verticalScale;
                        worldHeights[gz, gx] = ApplyCoastalTransition(wx, wz, yDem);
                    }
                }

                // 3-pass smoothing to remove satellite DEM stair-stepping followed by directional slope clamp
                SmoothHeightmapThreePasses(worldHeights, res);
                bool isSmoothRelief = reliefMode == LuandaGeoJsonRoadImporter.MapReliefMode.SmoothRelief;
                float slopeLimit = isSmoothRelief ? 0.05f : 0.07f;
                int slopeClampPasses = isSmoothRelief ? 40 : 30;
                ClampTerrainSlopes(worldHeights, res, minX, minZ, stepX, stepZ, maxSlope: slopeLimit, passes: slopeClampPasses);
                EnforceCoastalSubmersion(worldHeights, res, minX, minZ, stepX, stepZ);
            }

            GameObject terrainGo = Terrain.CreateTerrainGameObject(terrainData);
            terrainGo.name = "Luanda_Terrain";
            terrainGo.transform.position = new Vector3(minX, TerrainBaseY, minZ);
            terrainGo.isStatic = true;

            var terrain = terrainGo.GetComponent<Terrain>();
            terrain.materialTemplate = EnsureTerrainMaterial();
            terrain.drawTreesAndFoliage = false;
            terrain.heightmapPixelError = 1.5f;
            terrain.basemapDistance = 1200f;
            terrain.shadowCastingMode = ShadowCastingMode.On;

            var surfaceTag = terrainGo.AddComponent<RoadSurfaceTag>();
            surfaceTag.Configure(RoadSurfaceKind.Ground, "ground", "terrain", 1, 1);

            var ctx = new TerrainHeightContext(landBounds, terrain, terrainData, worldHeights);
            ctx.CommitHeightsToTerrain();
            return ctx;
        }

        /// <summary>
        /// Flattens/carves terrain cells just beneath road beds (<c>roadY - 0.25f</c>) across the full
        /// width + 1.2m shoulder margin with 3.5m linear outward feathering, followed by a strict
        /// bilinear quad safety pass ensuring zero road nodes ever fall below Terrain.SampleHeight.
        /// </summary>
        public static void CarveTerrainUnderRoads(
            TerrainHeightContext terrainCtx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads)
        {
            if (terrainCtx == null || roads == null || roads.Count == 0)
            {
                return;
            }

            int res = terrainCtx.Resolution;
            float minX = terrainCtx.LandBounds.min.x;
            float minZ = terrainCtx.LandBounds.min.z;
            float stepX = terrainCtx.LandBounds.size.x / (res - 1);
            float stepZ = terrainCtx.LandBounds.size.z / (res - 1);

            var weightSum = new float[res, res];
            var targetSum = new float[res, res];
            var maxWeight = new float[res, res];
            var hasLowestCut = new bool[res, res];
            var lowestCutY = new float[res, res];

            const float carveClearance = 0.25f;
            const float marginMeters = 1.2f;
            const float featherMeters = 3.5f;

            for (int r = 0; r < roads.Count; r++)
            {
                LuandaGeoJsonRoadImporter.RoadFeatureData road = roads[r];
                if (road.IsBridge || road.Layer > 0)
                {
                    continue;
                }

                bool isTunnel = road.IsTunnel || road.Layer < 0;
                bool hasOffsets = road.StructureOffsets != null && road.StructureOffsets.Length == road.Points.Length;
                float halfW = road.WidthMeters * 0.5f;
                float groundInnerRadius = halfW + marginMeters;
                float groundOuterRadius = groundInnerRadius + featherMeters;
                float tunnelInnerRadius = halfW + 0.5f;
                float tunnelOuterRadius = tunnelInnerRadius + 2.5f;
                float outerRadius = Mathf.Max(groundOuterRadius, tunnelOuterRadius);

                Vector3[] pts = road.Points;
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];

                    float segMinX = Mathf.Min(a.x, b.x) - outerRadius;
                    float segMaxX = Mathf.Max(a.x, b.x) + outerRadius;
                    float segMinZ = Mathf.Min(a.z, b.z) - outerRadius;
                    float segMaxZ = Mathf.Max(a.z, b.z) + outerRadius;

                    int gx0 = Mathf.Clamp(Mathf.FloorToInt((segMinX - minX) / stepX), 0, res - 1);
                    int gx1 = Mathf.Clamp(Mathf.CeilToInt((segMaxX - minX) / stepX), 0, res - 1);
                    int gz0 = Mathf.Clamp(Mathf.FloorToInt((segMinZ - minZ) / stepZ), 0, res - 1);
                    int gz1 = Mathf.Clamp(Mathf.CeilToInt((segMaxZ - minZ) / stepZ), 0, res - 1);

                    Vector2 a2 = new Vector2(a.x, a.z);
                    Vector2 b2 = new Vector2(b.x, b.z);
                    Vector2 ab2 = b2 - a2;
                    float abLenSq = ab2.sqrMagnitude;

                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        float wz = minZ + gz * stepZ;
                        for (int gx = gx0; gx <= gx1; gx++)
                        {
                            float wx = minX + gx * stepX;

                            if (SignedLandDistance(wx, wz) <= -1.2f)
                            {
                                continue;
                            }

                            float t = abLenSq > 1e-4f
                                ? Mathf.Clamp01(Vector2.Dot(new Vector2(wx, wz) - a2, ab2) / abLenSq)
                                : 0f;
                            Vector3 closest = Vector3.Lerp(a, b, t);
                            float closestStructOffset = hasOffsets
                                ? Mathf.Lerp(road.StructureOffsets[i], road.StructureOffsets[i + 1], t)
                                : 0f;

                            if (!isTunnel && closestStructOffset >= 1.8f)
                            {
                                continue;
                            }

                            bool segmentIsSunken = isTunnel || closestStructOffset < -0.35f;
                            float segInnerRadius = segmentIsSunken ? tunnelInnerRadius : groundInnerRadius;
                            float segOuterRadius = segmentIsSunken ? tunnelOuterRadius : groundOuterRadius;
                            float segFeather = Mathf.Max(0.01f, segOuterRadius - segInnerRadius);

                            float dist = Vector2.Distance(new Vector2(wx, wz), new Vector2(closest.x, closest.z));
                            if (dist >= segOuterRadius)
                            {
                                continue;
                            }

                            // Linear outward feathering across 6m beyond the 2.5m flat shoulder
                            float w = dist <= segInnerRadius
                                ? 1f
                                : Mathf.Clamp01(1f - (dist - segInnerRadius) / segFeather);

                            if (!isTunnel && closestStructOffset > 0f)
                            {
                                w *= Mathf.Clamp01(1f - closestStructOffset / 1.8f);
                            }

                            if (w <= 0.0001f)
                            {
                                continue;
                            }

                            float desiredTerrainY = closest.y - carveClearance;

                            if (segmentIsSunken)
                            {
                                float rawGroundY = terrainCtx.WorldHeights[gz, gx];
                                float blendedCut = Mathf.Lerp(rawGroundY, desiredTerrainY, w);
                                if (!hasLowestCut[gz, gx] || blendedCut < lowestCutY[gz, gx])
                                {
                                    lowestCutY[gz, gx] = blendedCut;
                                    hasLowestCut[gz, gx] = true;
                                }
                            }
                            else
                            {
                                float invDistWeight = w / (dist * dist + 0.06f);
                                weightSum[gz, gx] += invDistWeight;
                                targetSum[gz, gx] += desiredTerrainY * invDistWeight;
                                if (w > maxWeight[gz, gx])
                                {
                                    maxWeight[gz, gx] = w;
                                }
                            }
                        }
                    }
                }
            }

            for (int gz = 0; gz < res; gz++)
            {
                float wz = minZ + gz * stepZ;
                for (int gx = 0; gx < res; gx++)
                {
                    float wx = minX + gx * stepX;
                    if (SignedLandDistance(wx, wz) <= -1.2f)
                    {
                        continue;
                    }

                    float nextY = terrainCtx.WorldHeights[gz, gx];
                    if (weightSum[gz, gx] > 0.0001f)
                    {
                        float carvedTarget = targetSum[gz, gx] / weightSum[gz, gx];
                        nextY = Mathf.Lerp(nextY, carvedTarget, Mathf.Clamp01(maxWeight[gz, gx]));
                    }

                    if (hasLowestCut[gz, gx])
                    {
                        nextY = Mathf.Min(nextY, lowestCutY[gz, gx]);
                    }

                    terrainCtx.WorldHeights[gz, gx] = nextY;
                }
            }

            // Safety pass: guarantee every ground road's enclosing terrain quad stays <= roadY - 0.16f
            // so zero triangles ever poke through asphalt anywhere on slopes or curves.
            for (int r = 0; r < roads.Count; r++)
            {
                LuandaGeoJsonRoadImporter.RoadFeatureData road = roads[r];
                if (road.IsBridge || road.Layer > 0) continue;
                bool isTunnel = road.IsTunnel || road.Layer < 0;
                bool hasOffsets = road.StructureOffsets != null && road.StructureOffsets.Length == road.Points.Length;
                Vector3[] pts = road.Points;
                float edgeHalfW = road.WidthMeters * 0.5f + 1.0f;
                for (int i = 0; i + 1 < pts.Length; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    float offA = hasOffsets ? road.StructureOffsets[i] : 0f;
                    float offB = hasOffsets ? road.StructureOffsets[i + 1] : 0f;

                    float segLen2D = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                    int steps = Mathf.Max(1, Mathf.CeilToInt(segLen2D / 3.0f));
                    Vector3 flatDir = segLen2D > 0.001f
                        ? new Vector3(b.x - a.x, 0f, b.z - a.z).normalized
                        : Vector3.forward;
                    Vector3 right = new Vector3(flatDir.z, 0f, -flatDir.x);

                    for (int s = 0; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        Vector3 center = Vector3.Lerp(a, b, t);
                        float off = Mathf.Lerp(offA, offB, t);
                        ClampQuadUnderPoint(center, off);
                        ClampQuadUnderPoint(center - right * edgeHalfW, off);
                        ClampQuadUnderPoint(center + right * edgeHalfW, off);
                    }
                }

                void ClampQuadUnderPoint(Vector3 pt, float off)
                {
                    if (!isTunnel && off > 0.25f) return;

                    float fx = (pt.x - minX) / stepX;
                    float fz = (pt.z - minZ) / stepZ;
                    int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, res - 2);
                    int z0 = Mathf.Clamp(Mathf.FloorToInt(fz), 0, res - 2);
                    float maxAllowedY = pt.y - 0.16f;

                    for (int dz = 0; dz <= 1; dz++)
                    {
                        for (int dx = 0; dx <= 1; dx++)
                        {
                            int gx = x0 + dx;
                            int gz = z0 + dz;
                            float wx = minX + gx * stepX;
                            float wz = minZ + gz * stepZ;
                            if (SignedLandDistance(wx, wz) <= -1.2f) continue;
                            if (terrainCtx.WorldHeights[gz, gx] > maxAllowedY)
                            {
                                terrainCtx.WorldHeights[gz, gx] = maxAllowedY;
                            }
                        }
                    }
                }
            }

            terrainCtx.CommitHeightsToTerrain();
        }

        public static void BuildBayWaterAndSeawall(
            TerrainHeightContext terrainCtx,
            Material bayMat,
            Material curbMat,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads = null)
        {
            Bounds landBounds = terrainCtx.LandBounds;
            float minZ = landBounds.min.z;
            float maxZ = landBounds.max.z;

            // 1. Marginal / Harbour Seawall following terrain coastline height, opened at Chicala / road crossings
            BuildCoastlineSeawall(minZ - 25f, maxZ + 25f, curbMat, terrainCtx, roads);

            // 2. Luanda_BayWater: covers Baía de Luanda (Marginal <-> Ilha) AND Atlantic Ocean west of Ilha & Samba
            float waterMinX = Mathf.Min(landBounds.min.x - VistaExtensionMeters, -4500f);
            float waterMaxX = landBounds.max.x + 150f;
            float vistaMinZ = minZ - VistaExtensionMeters;
            float vistaMaxZ = maxZ + VistaExtensionMeters;
            float[] waterXTicks = BuildUniformTicks(waterMinX, waterMaxX, 112);
            float[] waterZTicks = BuildUniformTicks(vistaMinZ, vistaMaxZ, 112);

            Mesh waterMesh = BuildClippedTerrainMesh(
                "Luanda_BayWater_Mesh",
                waterXTicks,
                waterZTicks,
                waterMinX,
                vistaMinZ,
                evalSignedField: (x, z) => WaterOverlapUnderShoreMeters - SignedLandDistance(x, z),
                evalElevationY: (x, z) => 0f,
                skipCellPredicate: null,
                uvTileMeters: 60f);

            AssetDatabase.CreateAsset(waterMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/Luanda_BayWater_Mesh.asset");

            var waterGo = new GameObject("Luanda_BayWater");
            waterGo.transform.position = new Vector3(0f, BayWaterY, 0f);
            waterGo.isStatic = true;
            waterGo.AddComponent<MeshFilter>().sharedMesh = waterMesh;
            var waterMr = waterGo.AddComponent<MeshRenderer>();
            waterMr.sharedMaterial = bayMat;
            waterMr.shadowCastingMode = ShadowCastingMode.Off;
        }

        public static HorizonBuildSummary BuildIlhaAndHorizonBackdrop(
            TerrainHeightContext terrainCtx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> playableRoads,
            IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads,
            Material groundMat,
            Material buildingWarmMat,
            Material foliageGreenMat)
        {
            Bounds playableLandBounds = terrainCtx.LandBounds;

            // 1. Lightweight low-poly Ilha_de_Luanda horizon silhouette across Baía de Luanda (0 colliders, 1 draw call)
            BuildLowPolyIlhaDeLuandaSilhouette();

            // 2. VistaTerrain_Backdrop (3 km extension North, East, South seamlessly stitched to Terrain edges; 1 draw call, 0 colliders)
            BuildVistaTerrainBackdrop(terrainCtx, groundMat);

            // 3. Distant Urban Backdrop Silhouettes per Quadrant (North, East, South — 1 combined mesh each = 3 draw calls total)
            Material backdropUrbanMat = EnsureBackdropUrbanMaterial();
            var roadClearanceSegments = CollectClearanceSegments(playableRoads, ghostRoads);

            var backdropRoot = new GameObject("Luanda_Backdrop");
            backdropRoot.isStatic = true;

            int northCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_North",
                terrainCtx,
                quadrant: 0,
                roadClearanceSegments,
                backdropUrbanMat);

            int eastCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_East",
                terrainCtx,
                quadrant: 1,
                roadClearanceSegments,
                backdropUrbanMat);

            int southCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_South",
                terrainCtx,
                quadrant: 2,
                roadClearanceSegments,
                backdropUrbanMat);

            return new HorizonBuildSummary(playableLandBounds, northCount, eastCount, southCount, 4);
        }

        private static void BuildLowPolyIlhaDeLuandaSilhouette()
        {
            Material ilhaMat = EnsureIlhaHorizonMaterial();
            var ilhaRoot = new GameObject("Ilha_de_Luanda");
            ilhaRoot.isStatic = true;

            // Curved sand spit across the Baía de Luanda (from Ponte da Ilha / Chicala headland NNE toward open Atlantic)
            Vector2[] spitControl =
            {
                new Vector2(-535f, 455f),
                new Vector2(-525f, 540f),
                new Vector2(-470f, 675f),
                new Vector2(-410f, 895f),
                new Vector2(-325f, 1220f),
                new Vector2(-215f, 1620f),
                new Vector2(-95f, 2020f)
            };
            Vector2[] spine = SampleCatmullRom(spitControl, subdivisionsPerSegment: 4);

            var pieces = new List<Mesh>(160);
            float crestY = BayWaterY + 1.15f;
            float baseY = BayWaterY - 0.85f;
            float stripHalfW = 34f;

            // 1. Continuous sand strip with sloped beach skirts (quadrant 0 = sand)
            var sandVerts = new List<Vector3>(spine.Length * 4);
            var sandNorms = new List<Vector3>(spine.Length * 4);
            var sandUvs = new List<Vector2>(spine.Length * 4);
            var sandTris = new List<int>((spine.Length - 1) * 18);

            for (int i = 0; i < spine.Length; i++)
            {
                Vector2 fwd = (i < spine.Length - 1 ? spine[i + 1] - spine[i] : spine[i] - spine[i - 1]).normalized;
                Vector2 right = new Vector2(fwd.y, -fwd.x);
                float taper = (i == 0 || i == spine.Length - 1) ? 0.55f : 1.0f;
                float hw = stripHalfW * taper;
                float innerHw = hw * 0.65f;

                Vector2 pLOuter = spine[i] - right * hw;
                Vector2 pLInner = spine[i] - right * innerHw;
                Vector2 pRInner = spine[i] + right * innerHw;
                Vector2 pROuter = spine[i] + right * hw;

                sandVerts.Add(new Vector3(pLOuter.x, baseY, pLOuter.y));
                sandVerts.Add(new Vector3(pLInner.x, crestY, pLInner.y));
                sandVerts.Add(new Vector3(pRInner.x, crestY, pRInner.y));
                sandVerts.Add(new Vector3(pROuter.x, baseY, pROuter.y));

                sandNorms.Add(new Vector3(-right.x, 0.45f, -right.y).normalized);
                sandNorms.Add(Vector3.up);
                sandNorms.Add(Vector3.up);
                sandNorms.Add(new Vector3(right.x, 0.45f, right.y).normalized);

                for (int k = 0; k < 4; k++)
                {
                    sandUvs.Add(new Vector2(0.25f, 0.25f));
                }

                if (i < spine.Length - 1)
                {
                    int r0 = i * 4;
                    int r1 = (i + 1) * 4;
                    for (int s = 0; s < 3; s++)
                    {
                        sandTris.Add(r0 + s);
                        sandTris.Add(r1 + s);
                        sandTris.Add(r0 + s + 1);
                        sandTris.Add(r0 + s + 1);
                        sandTris.Add(r1 + s);
                        sandTris.Add(r1 + s + 1);
                    }
                }
            }

            var sandMesh = new Mesh { name = "Ilha_SandStrip" };
            sandMesh.SetVertices(sandVerts);
            sandMesh.SetNormals(sandNorms);
            sandMesh.SetUVs(0, sandUvs);
            sandMesh.SetTriangles(sandTris, 0);
            pieces.Add(sandMesh);

            // 2. Low-poly villas/resorts (quadrant 3: top-right) + coastal palm trees (quadrant 1/2)
            for (int i = 1; i < spine.Length - 1; i++)
            {
                Vector2 fwd = (spine[i + 1] - spine[i - 1]).normalized;
                Vector2 right = new Vector2(fwd.y, -fwd.x);
                Quaternion rot = Quaternion.LookRotation(new Vector3(fwd.x, 0f, fwd.y), Vector3.up);

                int hash = Mathf.Abs(i * 73856093 ^ 1961);
                if (i % 2 == 0)
                {
                    float lateral = ((hash % 3) - 1) * 8.5f;
                    float w = 8f + (hash % 5);
                    float d = 10f + ((hash / 5) % 6);
                    float h = 3.8f + ((hash / 11) % 4) * 1.1f;
                    Vector2 bp = spine[i] + right * lateral;
                    pieces.Add(CreateAtlasBoxMesh(
                        new Vector3(bp.x, crestY + h * 0.5f - 0.35f, bp.y),
                        rot,
                        new Vector3(w, h + 0.7f, d),
                        uvCenter: new Vector2(0.75f, 0.75f)));
                }

                // Palm pair flanking the sand ridge
                for (int side = -1; side <= 1; side += 2)
                {
                    if ((i + (side > 0 ? 1 : 0)) % 2 != 0) continue;
                    float palmLateral = side * (13f + (hash % 6));
                    Vector2 pp = spine[i] + right * palmLateral;
                    float trunkH = 6.2f + (hash % 3) * 0.9f;
                    pieces.Add(CreateAtlasBoxMesh(
                        new Vector3(pp.x, crestY + trunkH * 0.5f - 0.25f, pp.y),
                        rot,
                        new Vector3(0.45f, trunkH, 0.45f),
                        uvCenter: new Vector2(0.75f, 0.25f)));

                    Vector3 crownCenter = new Vector3(pp.x, crestY + trunkH - 0.15f, pp.y);
                    for (int f = 0; f < 2; f++)
                    {
                        pieces.Add(CreateAtlasBoxMesh(
                            crownCenter,
                            rot * Quaternion.Euler(12f, f * 90f, 0f),
                            new Vector3(0.95f, 0.30f, 4.2f),
                            uvCenter: new Vector2(0.25f, 0.75f)));
                    }
                    pieces.Add(CreateAtlasBoxMesh(
                        crownCenter + Vector3.up * 0.35f,
                        rot,
                        new Vector3(1.8f, 0.65f, 1.8f),
                        uvCenter: new Vector2(0.25f, 0.75f)));
                }
            }

            CreateCombinedStaticVisualChild(
                ilhaRoot.transform,
                "Ilha_de_Luanda_Silhouette",
                pieces,
                ilhaMat,
                "Ilha_de_Luanda_Silhouette_Mesh",
                castShadows: false,
                receiveShadows: false);
        }

        private static Mesh CreateAtlasBoxMesh(Vector3 center, Quaternion rotation, Vector3 size, Vector2 uvCenter)
        {
            Mesh mesh = CreateRotatedBoxMesh(center, rotation, size);
            Vector2[] uvs = mesh.uv;
            for (int i = 0; i < uvs.Length; i++)
            {
                uvs[i] = uvCenter;
            }
            mesh.uv = uvs;
            return mesh;
        }

        private static Material EnsureIlhaHorizonMaterial()
        {
            Texture2D atlas = EnsureIlhaHorizonTexture();
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(IlhaHorizonMatPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, IlhaHorizonMatPath);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", atlas);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", atlas);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.14f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Texture2D EnsureIlhaHorizonTexture()
        {
            const int size = 32;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false);
            var pixels = new Color32[size * size];

            Color32 sand = new Color32(217, 195, 152, 255);       // bottom-left (u<0.5, v<0.5)
            Color32 trunk = new Color32(105, 77, 56, 255);        // bottom-right (u>=0.5, v<0.5)
            Color32 palmGreen = new Color32(47, 122, 62, 255);    // top-left (u<0.5, v>=0.5)
            Color32 villaWarm = new Color32(236, 226, 208, 255);  // top-right (u>=0.5, v>=0.5)

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool right = x >= size / 2;
                    bool top = y >= size / 2;
                    pixels[y * size + x] = !top
                        ? (!right ? sand : trunk)
                        : (!right ? palmGreen : villaWarm);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply();

            string fullPngPath = Path.Combine(
                Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty,
                IlhaHorizonTexPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPngPath) ?? string.Empty);
            File.WriteAllBytes(fullPngPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(IlhaHorizonTexPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(IlhaHorizonTexPath) is TextureImporter importer)
            {
                importer.sRGBTexture = true;
                importer.filterMode = FilterMode.Point;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(IlhaHorizonTexPath);
        }

        private static float ApplyFlatBaseCoastalTransition(float wx, float wz)
        {
            float d = SignedLandDistance(wx, wz);
            if (d >= 0.8f)
            {
                return GroundY;
            }

            float seaFloorY = BayWaterY - 0.35f;
            if (d <= -3.0f)
            {
                return seaFloorY;
            }

            float t = Mathf.SmoothStep(0f, 1f, (d + 3.0f) / 3.8f);
            return Mathf.Lerp(seaFloorY, GroundY, t);
        }

        private static float ApplyCoastalTransition(float wx, float wz, float yDem)
        {
            float d = SignedLandDistance(wx, wz);
            if (d <= -6f)
            {
                return -1.35f;
            }

            float minDryY = BayWaterY + 0.90f;
            if (d < 8f)
            {
                float t = Mathf.SmoothStep(0f, 1f, (d + 6f) / 14f);
                float shoreTarget = Mathf.Max(minDryY, yDem);
                return Mathf.Lerp(-1.35f, shoreTarget, t);
            }

            return Mathf.Max(minDryY, yDem);
        }

        private static void SmoothHeightmapThreePasses(float[,] heights, int res)
        {
            var temp = new float[res, res];
            for (int pass = 0; pass < 3; pass++)
            {
                for (int gz = 0; gz < res; gz++)
                {
                    for (int gx = 0; gx < res; gx++)
                    {
                        float sum = 0f;
                        float wSum = 0f;
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            int nz = Mathf.Clamp(gz + dz, 0, res - 1);
                            float wz = (dz == 0) ? 2f : 1f;
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = Mathf.Clamp(gx + dx, 0, res - 1);
                                float wx = (dx == 0) ? 2f : 1f;
                                float w = wz * wx;
                                sum += heights[nz, nx] * w;
                                wSum += w;
                            }
                        }
                        temp[gz, gx] = sum / wSum;
                    }
                }

                for (int gz = 0; gz < res; gz++)
                {
                    for (int gx = 0; gx < res; gx++)
                    {
                        heights[gz, gx] = temp[gz, gx];
                    }
                }
            }
        }

        private static void ClampTerrainSlopes(
            float[,] heights,
            int res,
            float minX,
            float minZ,
            float stepX,
            float stepZ,
            float maxSlope,
            int passes)
        {
            var isLand = new bool[res, res];
            for (int gz = 0; gz < res; gz++)
            {
                float wz = minZ + gz * stepZ;
                for (int gx = 0; gx < res; gx++)
                {
                    float wx = minX + gx * stepX;
                    isLand[gz, gx] = SignedLandDistance(wx, wz) >= 0.8f;
                }
            }

            float maxDyX = maxSlope * stepX;
            float maxDyZ = maxSlope * stepZ;
            float maxDyDiag = maxSlope * Mathf.Sqrt(stepX * stepX + stepZ * stepZ);

            void RelaxPair(int z0, int x0, int z1, int x1, float maxDy)
            {
                if (!isLand[z0, x0] || !isLand[z1, x1])
                {
                    return;
                }

                float h0 = heights[z0, x0];
                float h1 = heights[z1, x1];
                float diff = h1 - h0;
                float excess = Mathf.Abs(diff) - maxDy;
                if (excess > 0f)
                {
                    float half = excess * 0.5f;
                    float sign = diff >= 0f ? 1f : -1f;
                    heights[z0, x0] = h0 + sign * half;
                    heights[z1, x1] = h1 - sign * half;
                }
            }

            for (int pass = 0; pass < passes; pass++)
            {
                bool reverse = (pass % 2) == 1;
                for (int iz = 0; iz < res; iz++)
                {
                    int gz = reverse ? (res - 1 - iz) : iz;
                    for (int ix = 0; ix < res; ix++)
                    {
                        int gx = reverse ? (res - 1 - ix) : ix;
                        if (gx + 1 < res) RelaxPair(gz, gx, gz, gx + 1, maxDyX);
                        if (gz + 1 < res) RelaxPair(gz, gx, gz + 1, gx, maxDyZ);
                        if (gx + 1 < res && gz + 1 < res) RelaxPair(gz, gx, gz + 1, gx + 1, maxDyDiag);
                        if (gx - 1 >= 0 && gz + 1 < res) RelaxPair(gz, gx, gz + 1, gx - 1, maxDyDiag);
                    }
                }
            }
        }

        private static void EnforceCoastalSubmersion(float[,] heights, int res, float minX, float minZ, float stepX, float stepZ)
        {
            for (int gz = 0; gz < res; gz++)
            {
                float wz = minZ + gz * stepZ;
                for (int gx = 0; gx < res; gx++)
                {
                    float wx = minX + gx * stepX;
                    float d = SignedLandDistance(wx, wz);
                    if (d <= -1.8f)
                    {
                        heights[gz, gx] = Mathf.Min(heights[gz, gx], BayWaterY - 0.35f);
                    }
                    else if (d >= 0.8f)
                    {
                        // Keep all dry land (Marginal, Samba, Sambizanga, and entire Ilha de Luanda + Chicala access) strictly >= BayWaterY + 0.85f
                        heights[gz, gx] = Mathf.Max(heights[gz, gx], BayWaterY + 0.85f);
                    }
                }
            }
        }

        private static void BuildCoastlineSeawall(
            float minZ,
            float maxZ,
            Material curbMat,
            TerrainHeightContext terrainCtx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads)
        {
            Vector2[] curvePts = Curve.Points;
            var rawPts = new List<Vector2>(curvePts.Length);
            for (int i = 0; i < curvePts.Length; i++)
            {
                if (curvePts[i].y >= minZ && curvePts[i].y <= maxZ)
                {
                    rawPts.Add(curvePts[i]);
                }
            }

            if (rawPts.Count < 2) return;

            // Subdivide coastline polyline into max 8.0m steps so suppressing road-crossing segments
            // opens surgical gateways at Chicala / Ponte da Ilha without oversized seawall gaps.
            var wallPts = new List<Vector2>(rawPts.Count * 2);
            wallPts.Add(rawPts[0]);
            for (int i = 0; i < rawPts.Count - 1; i++)
            {
                Vector2 p0 = rawPts[i];
                Vector2 p1 = rawPts[i + 1];
                float d = Vector2.Distance(p0, p1);
                int steps = Mathf.Max(1, Mathf.CeilToInt(d / 8.0f));
                for (int s = 1; s <= steps; s++)
                {
                    wallPts.Add(Vector2.Lerp(p0, p1, s / (float)steps));
                }
            }

            var roadAabbs = BuildRoadAabbs(roads);
            const float halfWallW = 1.25f;

            int segCount = wallPts.Count - 1;
            var verts = new List<Vector3>(segCount * 16);
            var normals = new List<Vector3>(segCount * 16);
            var uvs = new List<Vector2>(segCount * 16);
            var tris = new List<int>(segCount * 24);

            for (int i = 0; i < wallPts.Count - 1; i++)
            {
                Vector2 a = wallPts[i];
                Vector2 b = wallPts[i + 1];
                Vector2 dir = b - a;
                float len = dir.magnitude;
                if (len < 0.25f) continue;

                // Suppress seawall segments intersecting or within (halfWidth + 4.0m) of any road (e.g. Chicala / Ponte da Ilha)
                if (IsSeawallSegmentNearAnyRoad(a, b, roads, roadAabbs, extraClearanceMeters: 4.0f))
                {
                    continue;
                }

                dir /= len;
                Vector2 n = new Vector2(dir.y, -dir.x);

                float landYA = terrainCtx.SampleWorldY(a.x + n.x * 4f, a.y + n.y * 4f);
                float landYB = terrainCtx.SampleWorldY(b.x + n.x * 4f, b.y + n.y * 4f);

                float topYA = Mathf.Max(BayWaterY + 0.52f, landYA + 0.16f);
                float topYB = Mathf.Max(BayWaterY + 0.52f, landYB + 0.16f);
                float botYA = BayWaterY - 0.65f;
                float botYB = BayWaterY - 0.65f;

                Vector3 aSeaBot = new Vector3(a.x - n.x * halfWallW, botYA, a.y - n.y * halfWallW);
                Vector3 aSeaTop = new Vector3(a.x - n.x * halfWallW, topYA, a.y - n.y * halfWallW);
                Vector3 aLandTop = new Vector3(a.x + n.x * halfWallW, topYA, a.y + n.y * halfWallW);
                Vector3 aLandBot = new Vector3(a.x + n.x * halfWallW, botYA, a.y + n.y * halfWallW);

                Vector3 bSeaBot = new Vector3(b.x - n.x * halfWallW, botYB, b.y - n.y * halfWallW);
                Vector3 bSeaTop = new Vector3(b.x - n.x * halfWallW, topYB, b.y - n.y * halfWallW);
                Vector3 bLandTop = new Vector3(b.x + n.x * halfWallW, topYB, b.y + n.y * halfWallW);
                Vector3 bLandBot = new Vector3(b.x + n.x * halfWallW, botYB, b.y + n.y * halfWallW);

                Vector3 seaNorm = new Vector3(-n.x, 0f, -n.y);
                Vector3 landNorm = new Vector3(n.x, 0f, n.y);

                AddQuad(verts, normals, uvs, tris, aSeaTop, bSeaTop, bLandTop, aLandTop, Vector3.up, len);
                AddQuad(verts, normals, uvs, tris, aSeaBot, bSeaBot, bSeaTop, aSeaTop, seaNorm, len);
                AddQuad(verts, normals, uvs, tris, bLandBot, aLandBot, aLandTop, bLandTop, landNorm, len);
            }

            if (verts.Count == 0)
            {
                return;
            }

            var mesh = new Mesh
            {
                name = "Luanda_Coastline_Seawall_Mesh",
                indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/Luanda_Coastline_Seawall_Mesh.asset");

            var go = new GameObject("Luanda_Coastline_Seawall");
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = curbMat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        private static Rect[] BuildRoadAabbs(List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads)
        {
            if (roads == null || roads.Count == 0) return Array.Empty<Rect>();
            var rects = new Rect[roads.Count];
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                if (pts == null || pts.Length == 0) continue;
                float minX = pts[0].x, maxX = pts[0].x, minZ = pts[0].z, maxZ = pts[0].z;
                for (int i = 1; i < pts.Length; i++)
                {
                    if (pts[i].x < minX) minX = pts[i].x;
                    if (pts[i].x > maxX) maxX = pts[i].x;
                    if (pts[i].z < minZ) minZ = pts[i].z;
                    if (pts[i].z > maxZ) maxZ = pts[i].z;
                }
                float pad = roads[r].WidthMeters * 0.5f + 6f;
                rects[r] = Rect.MinMaxRect(minX - pad, minZ - pad, maxX + pad, maxZ + pad);
            }
            return rects;
        }

        private static bool IsSeawallSegmentNearAnyRoad(
            Vector2 a,
            Vector2 b,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            Rect[] roadAabbs,
            float extraClearanceMeters)
        {
            if (roads == null || roads.Count == 0) return false;
            float segMinX = Mathf.Min(a.x, b.x);
            float segMaxX = Mathf.Max(a.x, b.x);
            float segMinZ = Mathf.Min(a.y, b.y);
            float segMaxZ = Mathf.Max(a.y, b.y);

            for (int r = 0; r < roads.Count; r++)
            {
                Rect box = roadAabbs[r];
                if (segMaxX < box.xMin || segMinX > box.xMax || segMaxZ < box.yMin || segMinZ > box.yMax)
                {
                    continue;
                }

                var road = roads[r];
                float threshold = road.WidthMeters * 0.5f + extraClearanceMeters;
                float thresholdSq = threshold * threshold;
                Vector3[] pts = road.Points;

                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector2 p0 = new Vector2(pts[i].x, pts[i].z);
                    Vector2 p1 = new Vector2(pts[i + 1].x, pts[i + 1].z);
                    if (SegmentToSegmentDistanceSq2D(a, b, p0, p1) <= thresholdSq)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static float SegmentToSegmentDistanceSq2D(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1)
        {
            if (SegmentsIntersect2D(a0, a1, b0, b1))
            {
                return 0f;
            }

            float d0 = DistancePointToSegment2D(a0, b0, b1);
            float d1 = DistancePointToSegment2D(a1, b0, b1);
            float d2 = DistancePointToSegment2D(b0, a0, a1);
            float d3 = DistancePointToSegment2D(b1, a0, a1);
            float minD = Mathf.Min(Mathf.Min(d0, d1), Mathf.Min(d2, d3));
            return minD * minD;
        }

        private static bool SegmentsIntersect2D(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1)
        {
            float o1 = Cross2D(a1 - a0, b0 - a0);
            float o2 = Cross2D(a1 - a0, b1 - a0);
            float o3 = Cross2D(b1 - b0, a0 - b0);
            float o4 = Cross2D(b1 - b0, a1 - b0);
            return (o1 * o2 < 0f) && (o3 * o4 < 0f);
        }

        private static float Cross2D(Vector2 u, Vector2 v)
        {
            return (u.x * v.y) - (u.y * v.x);
        }

        internal static float EvaluateVistaWorldY(TerrainHeightContext terrainCtx, float x, float z)
        {
            Bounds b = terrainCtx.LandBounds;
            float clampedX = Mathf.Clamp(x, b.min.x, b.max.x);
            float clampedZ = Mathf.Clamp(z, b.min.z, b.max.z);
            float edgeY = terrainCtx.SampleWorldY(clampedX, clampedZ);

            float landDist = SignedLandDistance(x, z);
            if (landDist <= -4f)
            {
                return BayWaterY - 0.55f;
            }

            float dx = Mathf.Max(0f, Mathf.Max(b.min.x - x, x - b.max.x));
            float dz = Mathf.Max(0f, Mathf.Max(b.min.z - z, z - b.max.z));
            float borderDist = Mathf.Sqrt(dx * dx + dz * dz);

            // Slight inward overlap skirt tucks under Terrain perimeter triangles cleanly to guarantee zero seams
            if (borderDist <= 0.01f)
            {
                return edgeY - 0.65f;
            }

            float hill = 0f;
            if (borderDist > 550f)
            {
                float hillFactor = Mathf.Clamp01((borderDist - 550f) / 1400f);
                hill = hillFactor * (3.5f + 2.8f * Mathf.Sin(x * 0.0018f) * Mathf.Cos(z * 0.0018f));
            }

            float targetY = edgeY + hill;
            if (landDist < 12f)
            {
                float t = Mathf.SmoothStep(0f, 1f, (landDist + 4f) / 16f);
                targetY = Mathf.Lerp(BayWaterY - 0.55f, targetY, t);
            }

            return targetY;
        }

        internal static float EvaluateGroundOrVistaWorldY(TerrainHeightContext terrainCtx, float x, float z)
        {
            Bounds b = terrainCtx.LandBounds;
            float dx = Mathf.Max(0f, Mathf.Max(b.min.x - x, x - b.max.x));
            float dz = Mathf.Max(0f, Mathf.Max(b.min.z - z, z - b.max.z));
            if (dx <= 0.01f && dz <= 0.01f)
            {
                return terrainCtx.SampleWorldY(x, z);
            }

            return EvaluateVistaWorldY(terrainCtx, x, z);
        }

        private static void BuildVistaTerrainBackdrop(TerrainHeightContext terrainCtx, Material groundMat)
        {
            Bounds playableLandBounds = terrainCtx.LandBounds;
            float pMinX = playableLandBounds.min.x;
            float pMaxX = playableLandBounds.max.x;
            float pMinZ = playableLandBounds.min.z;
            float pMaxZ = playableLandBounds.max.z;

            float vMinX = Mathf.Min(pMinX - 1200f, -2800f);
            float vMaxX = pMaxX + VistaExtensionMeters;
            float vMinZ = pMinZ - VistaExtensionMeters;
            float vMaxZ = pMaxZ + VistaExtensionMeters;

            const float insetSkirt = 18f;
            float iMinX = pMinX + insetSkirt;
            float iMaxX = pMaxX - insetSkirt;
            float iMinZ = pMinZ + insetSkirt;
            float iMaxZ = pMaxZ - insetSkirt;

            var xTicksList = new List<float>();
            AddProgressiveTicksReverse(xTicksList, vMinX, pMinX, new[] { -1200f, -700f, -350f, -150f });
            AddUniformInteriorTicks(xTicksList, pMinX, iMinX, 1);
            AddUniformInteriorTicks(xTicksList, iMinX, iMaxX, 24);
            AddUniformInteriorTicks(xTicksList, iMaxX, pMaxX, 1);
            AddProgressiveTicks(xTicksList, pMaxX, vMaxX, new[] { 150f, 350f, 700f, 1300f, 2100f, 3000f });

            var zTicksList = new List<float>();
            AddProgressiveTicksReverse(zTicksList, vMinZ, pMinZ, new[] { -3000f, -2100f, -1300f, -700f, -350f, -150f });
            AddUniformInteriorTicks(zTicksList, pMinZ, iMinZ, 1);
            AddUniformInteriorTicks(zTicksList, iMinZ, iMaxZ, 24);
            AddUniformInteriorTicks(zTicksList, iMaxZ, pMaxZ, 1);
            AddProgressiveTicks(zTicksList, pMaxZ, vMaxZ, new[] { 150f, 350f, 700f, 1300f, 2100f, 3000f });

            float[] xTicks = xTicksList.ToArray();
            float[] zTicks = zTicksList.ToArray();

            Mesh vistaMesh = BuildClippedTerrainMesh(
                "VistaTerrain_Backdrop_Mesh",
                xTicks,
                zTicks,
                pMinX,
                pMinZ,
                evalSignedField: (x, z) => SignedLandDistance(x, z),
                evalElevationY: (x, z) => EvaluateVistaWorldY(terrainCtx, x, z),
                skipCellPredicate: (cx, cz) =>
                    cx > iMinX + 0.01f && cx < iMaxX - 0.01f &&
                    cz > iMinZ + 0.01f && cz < iMaxZ - 0.01f);

            vistaMesh.RecalculateNormals();
            AssetDatabase.CreateAsset(vistaMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/VistaTerrain_Backdrop_Mesh.asset");

            var vistaGo = new GameObject("VistaTerrain_Backdrop");
            vistaGo.transform.position = Vector3.zero;
            vistaGo.isStatic = true;
            vistaGo.AddComponent<MeshFilter>().sharedMesh = vistaMesh;
            var mr = vistaGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = groundMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
        }

        private readonly struct ClearanceSegment2D
        {
            public readonly Vector2 A;
            public readonly Vector2 B;
            public readonly float ClearanceRadius;

            public ClearanceSegment2D(Vector2 a, Vector2 b, float clearanceRadius)
            {
                A = a;
                B = b;
                ClearanceRadius = clearanceRadius;
            }
        }

        private static List<ClearanceSegment2D> CollectClearanceSegments(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> playableRoads,
            IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads)
        {
            var segs = new List<ClearanceSegment2D>(4096);
            if (playableRoads != null)
            {
                for (int r = 0; r < playableRoads.Count; r++)
                {
                    var road = playableRoads[r];
                    float rad = road.WidthMeters * 0.5f + 24f;
                    for (int i = 0; i < road.Points.Length - 1; i++)
                    {
                        segs.Add(new ClearanceSegment2D(
                            new Vector2(road.Points[i].x, road.Points[i].z),
                            new Vector2(road.Points[i + 1].x, road.Points[i + 1].z),
                            rad));
                    }
                }
            }

            if (ghostRoads != null)
            {
                for (int g = 0; g < ghostRoads.Count; g++)
                {
                    var gr = ghostRoads[g];
                    segs.Add(new ClearanceSegment2D(
                        new Vector2(gr.Start.x, gr.Start.z),
                        new Vector2(gr.End.x, gr.End.z),
                        gr.WidthMeters * 0.5f + 22f));
                }
            }

            return segs;
        }

        private static int BuildQuadrantUrbanMesh(
            Transform parent,
            string objectName,
            TerrainHeightContext terrainCtx,
            int quadrant,
            List<ClearanceSegment2D> clearanceSegments,
            Material material)
        {
            Bounds playableBounds = terrainCtx.LandBounds;
            float pMinX = playableBounds.min.x;
            float pMaxX = playableBounds.max.x;
            float pMinZ = playableBounds.min.z;
            float pMaxZ = playableBounds.max.z;

            float minX, maxX, minZ, maxZ;
            if (quadrant == 0)
            {
                // North backdrop strictly north of playable Sambizanga / Cacuaco fringe
                minX = pMinX + 250f;
                maxX = pMaxX + 1800f;
                minZ = pMaxZ + 60f;
                maxZ = pMaxZ + 2200f;
            }
            else if (quadrant == 1)
            {
                // East backdrop strictly east of playable Cuca / Viana / Cazenga fringe
                minX = pMaxX + 60f;
                maxX = pMaxX + 2200f;
                minZ = pMinZ;
                maxZ = pMaxZ + 60f;
            }
            else
            {
                // South backdrop strictly south of playable Samba / Prenda / Terra Nova fringe
                minX = pMinX - 400f;
                maxX = pMaxX + 1800f;
                minZ = pMinZ - 2200f;
                maxZ = pMinZ - 60f;
            }

            const float cellStep = 78f;
            var meshes = new List<Mesh>(384);
            int buildingCount = 0;

            int cols = Mathf.FloorToInt((maxX - minX) / cellStep);
            int rows = Mathf.FloorToInt((maxZ - minZ) / cellStep);

            for (int gz = 0; gz < rows; gz++)
            {
                for (int gx = 0; gx < cols; gx++)
                {
                    int hash = Mathf.Abs((gx + quadrant * 997) * 73856093 ^ (gz + quadrant * 499) * 19349663);
                    float cx = minX + (gx + 0.5f) * cellStep + ((hash % 31) - 15) * 1.3f;
                    float cz = minZ + (gz + 0.5f) * cellStep + (((hash / 11) % 31) - 15) * 1.3f;

                    if (cx >= pMinX - 40f && cx <= pMaxX + 40f && cz >= pMinZ - 40f && cz <= pMaxZ + 40f) continue;

                    float distOutside = EstimateDistanceOutsideCore(cx, cz, playableBounds);
                    int spawnChancePct = distOutside < 800f ? 52 : (distOutside < 1600f ? 32 : 18);
                    if ((hash % 100) >= spawnChancePct) continue;

                    if (SignedLandDistance(cx, cz) < 55f) continue;
                    if (!IsClearOfSegments(cx, cz, clearanceSegments, extraPadding: 14f)) continue;

                    float widthX = 16f + (hash % 24);
                    float widthZ = 16f + ((hash / 7) % 24);
                    bool isClusterTower = (hash % 9) == 0 && distOutside < 1600f;
                    float height = isClusterTower ? 24f + (hash % 20) : 7f + (hash % 14);

                    float baseY = EvaluateVistaWorldY(terrainCtx, cx, cz);
                    float foundationDepth = 3.0f;
                    float totalH = height + foundationDepth;
                    Vector3 center = new Vector3(cx, baseY + (height - foundationDepth) * 0.5f, cz);
                    meshes.Add(CreateRotatedBoxMesh(center, Quaternion.identity, new Vector3(widthX, totalH, widthZ)));
                    buildingCount++;

                    if (meshes.Count >= 480) break;
                }
                if (meshes.Count >= 480) break;
            }

            CreateCombinedStaticVisualChild(
                parent,
                objectName,
                meshes,
                material,
                $"{objectName}_Mesh",
                castShadows: false,
                receiveShadows: false);

            return buildingCount;
        }

        private static float EstimateDistanceOutsideCore(float x, float z, Bounds b)
        {
            float dx = Mathf.Max(0f, Mathf.Max(b.min.x - x, x - b.max.x));
            float dz = Mathf.Max(0f, Mathf.Max(b.min.z - z, z - b.max.z));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static bool IsClearOfSegments(float x, float z, List<ClearanceSegment2D> segs, float extraPadding)
        {
            var p = new Vector2(x, z);
            for (int i = 0; i < segs.Count; i++)
            {
                ClearanceSegment2D s = segs[i];
                float minDist = s.ClearanceRadius + extraPadding;
                if (x < Mathf.Min(s.A.x, s.B.x) - minDist || x > Mathf.Max(s.A.x, s.B.x) + minDist ||
                    z < Mathf.Min(s.A.y, s.B.y) - minDist || z > Mathf.Max(s.A.y, s.B.y) + minDist)
                {
                    continue;
                }

                Vector2 ab = s.B - s.A;
                float lenSq = ab.sqrMagnitude;
                float distSq;
                if (lenSq < 1e-4f)
                {
                    distSq = (p - s.A).sqrMagnitude;
                }
                else
                {
                    float t = Mathf.Clamp01(Vector2.Dot(p - s.A, ab) / lenSq);
                    Vector2 proj = s.A + ab * t;
                    distSq = (p - proj).sqrMagnitude;
                }

                if (distSq < minDist * minDist)
                {
                    return false;
                }
            }
            return true;
        }

        private static void CreateCombinedStaticVisualChild(
            Transform parent,
            string childName,
            List<Mesh> sourceMeshes,
            Material mat,
            string meshAssetName,
            bool castShadows,
            bool receiveShadows)
        {
            if (sourceMeshes == null || sourceMeshes.Count == 0)
            {
                return;
            }

            var combine = new CombineInstance[sourceMeshes.Count];
            for (int i = 0; i < sourceMeshes.Count; i++)
            {
                combine[i] = new CombineInstance
                {
                    mesh = sourceMeshes[i],
                    transform = Matrix4x4.identity
                };
            }

            var combined = new Mesh
            {
                indexFormat = IndexFormat.UInt16,
                name = meshAssetName
            };
            combined.CombineMeshes(combine, mergeSubMeshes: true, useMatrices: false);
            combined.RecalculateBounds();

            for (int i = 0; i < sourceMeshes.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(sourceMeshes[i]);
            }
            sourceMeshes.Clear();

            AssetDatabase.CreateAsset(combined, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/{meshAssetName}.asset");

            var go = new GameObject(childName);
            go.transform.SetParent(parent, false);
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = combined;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = receiveShadows;
        }

        private static Material EnsureBackdropUrbanMaterial()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(BackdropUrbanMatPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, BackdropUrbanMatPath);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(0.62f, 0.59f, 0.55f, 1f));
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.12f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material EnsureTerrainMaterial()
        {
            Shader terrainLit = Shader.Find("Universal Render Pipeline/Terrain/Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(TerrainMatPath);
            if (mat == null)
            {
                mat = new Material(terrainLit);
                AssetDatabase.CreateAsset(mat, TerrainMatPath);
            }
            else if (mat.shader != terrainLit && terrainLit != null)
            {
                mat.shader = terrainLit;
            }
            mat.EnableKeyword("_TERRAIN_INSTANCED_PERPIXEL_NORMAL");
            if (mat.HasProperty("_EnableInstancedPerPixelNormal")) mat.SetFloat("_EnableInstancedPerPixelNormal", 1f);
            if (mat.HasProperty("_Splat0")) mat.SetTexture("_Splat0", null);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", null);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(0.459f, 0.435f, 0.396f, 1f)); // #756F65
            if (mat.HasProperty("_Smoothness0")) mat.SetFloat("_Smoothness0", 0.08f);
            if (mat.HasProperty("_Metallic0")) mat.SetFloat("_Metallic0", 0f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static TerrainLayer EnsureTerrainLayer()
        {
            Texture2D tex = EnsureTerrainGroundTexture();
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(TerrainLayerAssetPath);
            if (layer == null)
            {
                layer = new TerrainLayer();
                AssetDatabase.CreateAsset(layer, TerrainLayerAssetPath);
            }
            layer.diffuseTexture = tex;
            layer.tileSize = new Vector2(UvTileMeters, UvTileMeters);
            layer.tileOffset = Vector2.zero;
            layer.metallic = 0f;
            layer.smoothness = 0.08f;
            layer.diffuseRemapMin = Vector4.zero;
            layer.diffuseRemapMax = Vector4.one;

            var layerSo = new SerializedObject(layer);
            SerializedProperty smoothnessSrc = layerSo.FindProperty("m_SmoothnessSource");
            if (smoothnessSrc != null)
            {
                smoothnessSrc.intValue = 2; // Constant smoothness (avoids diffuse alpha 1.0 specular snow glare)
            }
            SerializedProperty smoothnessProp = layerSo.FindProperty("m_Smoothness");
            if (smoothnessProp != null)
            {
                smoothnessProp.floatValue = 0.08f;
            }
            layerSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(layer);
            AssetDatabase.SaveAssets();
            return layer;
        }

        private static Texture2D EnsureTerrainGroundTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true);
            var pixels = new Color32[size * size];

            // Urban soil tone (#756F65 / #6E6A63) with matte alpha (20/255 ~ 0.08 smoothness)
            var rng = new System.Random(1975);
            for (int i = 0; i < pixels.Length; i++)
            {
                int delta = rng.Next(-5, 6);
                byte r = (byte)Mathf.Clamp(114 + delta, 0, 255);
                byte g = (byte)Mathf.Clamp(109 + delta, 0, 255);
                byte b = (byte)Mathf.Clamp(100 + delta, 0, 255);
                pixels[i] = new Color32(r, g, b, 20);
            }

            tex.SetPixels32(pixels);
            tex.Apply();

            string fullPngPath = Path.Combine(
                Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty,
                TerrainGroundTexturePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPngPath) ?? string.Empty);
            File.WriteAllBytes(fullPngPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(TerrainGroundTexturePath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(TerrainGroundTexturePath) is TextureImporter importer)
            {
                importer.sRGBTexture = true;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.filterMode = FilterMode.Bilinear;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(TerrainGroundTexturePath);
        }

        private static Mesh BuildClippedTerrainMesh(
            string meshName,
            float[] xTicks,
            float[] zTicks,
            float uvOriginX,
            float uvOriginZ,
            Func<float, float, float> evalSignedField,
            Func<float, float, float> evalElevationY,
            Func<float, float, bool> skipCellPredicate,
            float uvTileMeters = UvTileMeters)
        {
            int nx = xTicks.Length;
            int nz = zTicks.Length;
            int gridVertCount = nx * nz;

            var verts = new List<Vector3>(gridVertCount + 512);
            var norms = new List<Vector3>(gridVertCount + 512);
            var uvs = new List<Vector2>(gridVertCount + 512);
            var signed = new float[gridVertCount];
            var tris = new List<int>(nx * nz * 6);

            for (int gz = 0; gz < nz; gz++)
            {
                float pz = zTicks[gz];
                for (int gx = 0; gx < nx; gx++)
                {
                    float px = xTicks[gx];
                    int idx = gz * nx + gx;
                    float py = evalElevationY != null ? evalElevationY(px, pz) : 0f;
                    verts.Add(new Vector3(px, py, pz));
                    norms.Add(Vector3.up);
                    uvs.Add(new Vector2((px - uvOriginX) / uvTileMeters, (pz - uvOriginZ) / uvTileMeters));
                    signed[idx] = evalSignedField(px, pz);
                }
            }

            for (int gz = 0; gz < nz - 1; gz++)
            {
                float cz = 0.5f * (zTicks[gz] + zTicks[gz + 1]);
                for (int gx = 0; gx < nx - 1; gx++)
                {
                    float cx = 0.5f * (xTicks[gx] + xTicks[gx + 1]);
                    if (skipCellPredicate != null && skipCellPredicate(cx, cz))
                    {
                        continue;
                    }

                    int bl = gz * nx + gx;
                    int br = bl + 1;
                    int tl = bl + nx;
                    int tr = tl + 1;

                    ClipAndEmitTriangle(bl, tl, br, verts, norms, uvs, signed, tris);
                    ClipAndEmitTriangle(br, tl, tr, verts, norms, uvs, signed, tris);
                }
            }

            var mesh = new Mesh
            {
                name = meshName,
                indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void ClipAndEmitTriangle(
            int i0, int i1, int i2,
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            float[] signed,
            List<int> tris)
        {
            float s0 = signed[i0];
            float s1 = signed[i1];
            float s2 = signed[i2];

            bool in0 = s0 >= 0f;
            bool in1 = s1 >= 0f;
            bool in2 = s2 >= 0f;

            int inCount = (in0 ? 1 : 0) + (in1 ? 1 : 0) + (in2 ? 1 : 0);
            if (inCount == 0) return;
            if (inCount == 3)
            {
                tris.Add(i0);
                tris.Add(i1);
                tris.Add(i2);
                return;
            }

            int a, b, c;
            float sa, sb, sc;
            if (inCount == 1)
            {
                if (in0) { a = i0; b = i1; c = i2; sa = s0; sb = s1; sc = s2; }
                else if (in1) { a = i1; b = i2; c = i0; sa = s1; sb = s2; sc = s0; }
                else { a = i2; b = i0; c = i1; sa = s2; sb = s0; sc = s1; }

                int iab = AddInterpolatedVertex(a, b, sa, sb, verts, norms, uvs);
                int iac = AddInterpolatedVertex(a, c, sa, sc, verts, norms, uvs);
                tris.Add(a);
                tris.Add(iab);
                tris.Add(iac);
            }
            else
            {
                if (!in2) { a = i0; b = i1; c = i2; sa = s0; sb = s1; sc = s2; }
                else if (!in0) { a = i1; b = i2; c = i0; sa = s1; sb = s2; sc = s0; }
                else { a = i2; b = i0; c = i1; sa = s2; sb = s0; sc = s1; }

                int ibc = AddInterpolatedVertex(b, c, sb, sc, verts, norms, uvs);
                int iac = AddInterpolatedVertex(a, c, sa, sc, verts, norms, uvs);
                tris.Add(a);
                tris.Add(b);
                tris.Add(ibc);

                tris.Add(a);
                tris.Add(ibc);
                tris.Add(iac);
            }
        }

        private static int AddInterpolatedVertex(
            int idxA, int idxB, float sa, float sb,
            List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs)
        {
            float denom = sa - sb;
            float t = Mathf.Abs(denom) > 1e-5f ? Mathf.Clamp01(sa / denom) : 0.5f;
            int newIdx = verts.Count;
            verts.Add(Vector3.Lerp(verts[idxA], verts[idxB], t));
            norms.Add(Vector3.up);
            uvs.Add(Vector2.Lerp(uvs[idxA], uvs[idxB], t));
            return newIdx;
        }

        private static float[] BuildUniformTicks(float min, float max, int segments)
        {
            var ticks = new float[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                ticks[i] = Mathf.Lerp(min, max, i / (float)segments);
            }
            return ticks;
        }

        private static void AddProgressiveTicks(List<float> list, float origin, float limit, float[] offsets)
        {
            if (list.Count == 0 || !Mathf.Approximately(list[list.Count - 1], origin))
            {
                list.Add(origin);
            }

            for (int i = 0; i < offsets.Length; i++)
            {
                float v = offsets[i] < 0f ? offsets[i] : origin + offsets[i];
                if (v > origin + 1f && v < limit - 1f)
                {
                    if (list.Count == 0 || v > list[list.Count - 1] + 0.5f)
                    {
                        list.Add(v);
                    }
                }
            }

            if (list.Count == 0 || list[list.Count - 1] < limit - 0.5f)
            {
                list.Add(limit);
            }
        }

        private static void AddProgressiveTicksReverse(List<float> list, float minLimit, float innerOrigin, float[] negOffsets)
        {
            list.Add(minLimit);
            for (int i = 0; i < negOffsets.Length; i++)
            {
                float v = innerOrigin + negOffsets[i];
                if (v > minLimit + 1f && v < innerOrigin - 1f)
                {
                    if (v > list[list.Count - 1] + 0.5f)
                    {
                        list.Add(v);
                    }
                }
            }
            if (list[list.Count - 1] < innerOrigin - 0.5f)
            {
                list.Add(innerOrigin);
            }
        }

        private static void AddUniformInteriorTicks(List<float> list, float start, float end, int segments)
        {
            for (int i = 1; i <= segments; i++)
            {
                float v = Mathf.Lerp(start, end, i / (float)segments);
                if (list.Count == 0 || v > list[list.Count - 1] + 0.5f)
                {
                    list.Add(v);
                }
            }
        }

        private static void AddQuad(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<int> tris,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector3 normal, float segLen)
        {
            int idx = verts.Count;
            verts.Add(p0);
            verts.Add(p1);
            verts.Add(p2);
            verts.Add(p3);

            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);

            float v = segLen / 4f;
            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(0f, v));
            uvs.Add(new Vector2(1f, v));
            uvs.Add(new Vector2(1f, 0f));

            tris.Add(idx);
            tris.Add(idx + 1);
            tris.Add(idx + 2);
            tris.Add(idx);
            tris.Add(idx + 2);
            tris.Add(idx + 3);
        }

        private static Mesh CreateRotatedBoxMesh(Vector3 center, Quaternion rotation, Vector3 size)
        {
            Mesh mesh = LuandaGeoJsonRoadImporter.CreateTranslatedBoxMesh(Vector3.zero, size);
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = center + rotation * verts[i];
                norms[i] = rotation * norms[i];
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Vector2[] SampleCatmullRom(Vector2[] controlPoints, int subdivisionsPerSegment)
        {
            var result = new List<Vector2>((controlPoints.Length - 1) * subdivisionsPerSegment + 1);
            int n = controlPoints.Length;
            for (int i = 0; i < n - 1; i++)
            {
                Vector2 p0 = controlPoints[Mathf.Max(0, i - 1)];
                Vector2 p1 = controlPoints[i];
                Vector2 p2 = controlPoints[i + 1];
                Vector2 p3 = controlPoints[Mathf.Min(n - 1, i + 2)];

                for (int s = 0; s < subdivisionsPerSegment; s++)
                {
                    float t = s / (float)subdivisionsPerSegment;
                    float t2 = t * t;
                    float t3 = t2 * t;
                    float x = 0.5f * ((2f * p1.x) + (-p0.x + p2.x) * t + (2f * p0.x - 5f * p1.x + 4f * p2.x - p3.x) * t2 + (-p0.x + 3f * p1.x - 3f * p2.x + p3.x) * t3);
                    float y = 0.5f * ((2f * p1.y) + (-p0.y + p2.y) * t + (2f * p0.y - 5f * p1.y + 4f * p2.y - p3.y) * t2 + (-p0.y + 3f * p1.y - 3f * p2.y + p3.y) * t3);
                    result.Add(new Vector2(x, y));
                }
            }
            result.Add(controlPoints[n - 1]);
            return result.ToArray();
        }
    }
}
