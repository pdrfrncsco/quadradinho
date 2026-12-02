using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Generates Luanda's realistic coastal geography, smooth shoreline terrain,
    /// western/northwestern Baía de Luanda water, low-poly Ilha de Luanda horizon,
    /// 3 km VistaTerrain_Backdrop, per-quadrant distant urban silhouettes,
    /// and URP High/Low_Legacy compatible atmospheric fog.
    /// </summary>
    internal static class LuandaCoastlineAndHorizonBuilder
    {
        private const float GroundY = LuandaGeoJsonRoadImporter.GroundElevationY;
        private const float BayWaterY = LuandaGeoJsonRoadImporter.BayWaterElevationY;
        private const float VistaExtensionMeters = 3000f;
        private const float WaterOverlapUnderShoreMeters = 6f;
        private const float UvTileMeters = 24f;

        private const string BackdropUrbanMatPath = "Assets/_Project/Materials/Mat_Luanda_BackdropUrban.mat";
        private const string SkyboxMatPath = "Assets/_Project/Materials/Mat_Luanda_Skybox.mat";

        // Smooth shoreline control points (walking South-West -> West -> Fortaleza -> Marginal EN100 -> Porto -> Boavista -> Cacuaco coast).
        // Land lies strictly to the RIGHT of the oriented curve; Bay / Atlantic Ocean lies to the LEFT.
        private static readonly Vector2[] CoastlineControlPoints =
        {
            new Vector2(-1680f, -4300f),
            new Vector2(-1200f, -2500f),
            new Vector2(-900f, -1250f),
            new Vector2(-740f, -790f),
            new Vector2(-612f, -645f),   // Praia do Bispo / west of Rua dos Heróis
            new Vector2(-505f, -455f),   // West of Dack Doy
            new Vector2(-465f, -210f),   // Cidade Alta cliff
            new Vector2(-462f, -105f),
            new Vector2(-485f, 45f),     // West of Coqueiros
            new Vector2(-525f, 150f),    // West of Francisco do Soveral
            new Vector2(-492f, 278f),
            new Vector2(-460f, 368f),    // Fortaleza de São Miguel headland
            new Vector2(-412f, 344f),
            new Vector2(-355f, 255f),    // Av. 4 de Fevereiro (Marginal West)
            new Vector2(-205f, 208f),    // Marginal Central
            new Vector2(-60f, 232f),
            new Vector2(95f, 292f),
            new Vector2(185f, 368f),     // Marginal East / Porto approach
            new Vector2(315f, 422f),
            new Vector2(445f, 476f),     // Zona Portuária
            new Vector2(665f, 538f),
            new Vector2(920f, 572f),     // Boavista corner
            new Vector2(1005f, 745f),
            new Vector2(1055f, 1020f),   // Northern playable coast exit
            new Vector2(1180f, 1800f),   // Cacuaco coastline
            new Vector2(1400f, 3200f),
            new Vector2(1600f, 4300f)
        };

        private static readonly Vector2[] IlhaSpinePoints =
        {
            new Vector2(-695f, 420f),    // Chicala / Ponte da Ilha south spit
            new Vector2(-620f, 620f),
            new Vector2(-440f, 890f),
            new Vector2(-190f, 1210f),   // Ilha de Luanda central strip
            new Vector2(110f, 1600f),
            new Vector2(380f, 1950f)     // Ponta da Ilha north tip
        };

        private static readonly float[] IlhaHalfWidths =
        {
            36f, 38f, 34f, 30f, 24f, 14f
        };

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
                            // Right-hand (landward) normal of ab is (ab.y, -ab.x).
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

        private static CoastalCurveSampler _cachedCurve;
        private static CoastalCurveSampler Curve => _cachedCurve ?? (_cachedCurve = new CoastalCurveSampler());

        public static float SignedLandDistance(float x, float z)
        {
            return Curve.SignedLandDistance(x, z);
        }

        public static Bounds ComputePlayableLandBounds(Bounds roadBounds)
        {
            float minX = Mathf.Min(roadBounds.min.x - 200f, -780f);
            float maxX = roadBounds.max.x + 220f;
            float minZ = roadBounds.min.z - 220f;
            float maxZ = roadBounds.max.z + 220f;

            Vector3 center = new Vector3((minX + maxX) * 0.5f, GroundY, (minZ + maxZ) * 0.5f);
            Vector3 size = new Vector3(maxX - minX, 1f, maxZ - minZ);
            return new Bounds(center, size);
        }

        public static void ConfigureAtmosphericFogAndSkybox()
        {
            // Neutral warm coastal horizon haze aligned across Skybox/Procedural and URP Linear Fog
            // so neither URP_High nor URP_Low_Legacy exhibits a green Rayleigh band or hard horizon seam.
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

        public static Bounds BuildTerrainAndBayWater(Bounds roadBounds, Material groundMat, Material bayMat, Material curbMat)
        {
            Bounds landBounds = ComputePlayableLandBounds(roadBounds);
            float minX = landBounds.min.x;
            float maxX = landBounds.max.x;
            float minZ = landBounds.min.z;
            float maxZ = landBounds.max.z;

            // 1. Luanda_Terrain: continuous clipped coastal mesh across the entire playable bounding box (NO staircases!)
            const int cellsX = 88;
            const int cellsZ = 76;
            float[] xTicks = BuildUniformTicks(minX, maxX, cellsX);
            float[] zTicks = BuildUniformTicks(minZ, maxZ, cellsZ);

            Mesh terrainMesh = BuildClippedTerrainMesh(
                "Luanda_Terrain_Mesh",
                xTicks,
                zTicks,
                minX,
                minZ,
                evalSignedField: (x, z) => SignedLandDistance(x, z),
                evalElevationY: (x, z) => 0f,
                skipCellPredicate: null);

            AssetDatabase.CreateAsset(terrainMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/Luanda_Terrain_Mesh.asset");

            var terrainGo = new GameObject("Luanda_Terrain");
            terrainGo.transform.position = new Vector3(0f, GroundY, 0f);
            terrainGo.isStatic = true;
            terrainGo.AddComponent<MeshFilter>().sharedMesh = terrainMesh;
            terrainGo.AddComponent<MeshRenderer>().sharedMaterial = groundMat;
            terrainGo.AddComponent<MeshCollider>().sharedMesh = terrainMesh;

            var surfaceTag = terrainGo.AddComponent<RoadSurfaceTag>();
            surfaceTag.Configure(RoadSurfaceKind.Ground, "ground", "terrain", 1, 1);

            // 2. Smooth Marginal / Harbour Seawall along the coastline curve
            BuildCoastlineSeawall(minZ - 25f, maxZ + 25f, curbMat);

            // 3. Luanda_BayWater: strictly West / Northwest of Av. 4 de Fevereiro (Marginal) and harbour!
            float vistaMinZ = minZ - VistaExtensionMeters;
            float vistaMaxZ = maxZ + VistaExtensionMeters;
            float[] waterXTicks = BuildUniformTicks(-3200f, 1650f, 72);
            float[] waterZTicks = BuildUniformTicks(vistaMinZ, vistaMaxZ, 72);

            Mesh waterMesh = BuildClippedTerrainMesh(
                "Luanda_BayWater_Mesh",
                waterXTicks,
                waterZTicks,
                -3200f,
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

            return landBounds;
        }

        public static HorizonBuildSummary BuildIlhaAndHorizonBackdrop(
            Bounds playableLandBounds,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> playableRoads,
            IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads,
            Material groundMat,
            Material buildingWarmMat,
            Material foliageGreenMat)
        {
            // 1. Ilha de Luanda low-poly maritime horizon (2 draw calls, 0 colliders)
            BuildIlhaDeLuanda(buildingWarmMat, foliageGreenMat);

            // 2. VistaTerrain_Backdrop (3 km extension North, East, South; 1 draw call, 0 colliders)
            BuildVistaTerrainBackdrop(playableLandBounds, groundMat);

            // 3. Distant Urban Backdrop Silhouettes per Quadrant (North, East, South — 1 combined mesh each = 3 draw calls total)
            Material backdropUrbanMat = EnsureBackdropUrbanMaterial();
            var roadClearanceSegments = CollectClearanceSegments(playableRoads, ghostRoads);

            var backdropRoot = new GameObject("Luanda_Backdrop");
            backdropRoot.isStatic = true;

            int northCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_North",
                playableLandBounds,
                quadrant: 0,
                roadClearanceSegments,
                backdropUrbanMat);

            int eastCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_East",
                playableLandBounds,
                quadrant: 1,
                roadClearanceSegments,
                backdropUrbanMat);

            int southCount = BuildQuadrantUrbanMesh(
                backdropRoot.transform,
                "Backdrop_South",
                playableLandBounds,
                quadrant: 2,
                roadClearanceSegments,
                backdropUrbanMat);

            // 2 draw calls for Ilha + 1 draw call for VistaTerrain + 3 draw calls for North/East/South quadrants = 6 total
            return new HorizonBuildSummary(playableLandBounds, northCount, eastCount, southCount, 3);
        }

        private static void BuildCoastlineSeawall(float minZ, float maxZ, Material curbMat)
        {
            Vector2[] curvePts = Curve.Points;
            var wallPts = new List<Vector2>(curvePts.Length);
            for (int i = 0; i < curvePts.Length; i++)
            {
                if (curvePts[i].y >= minZ && curvePts[i].y <= maxZ)
                {
                    wallPts.Add(curvePts[i]);
                }
            }

            if (wallPts.Count < 2) return;

            const float halfWallW = 1.25f;
            const float bottomY = -0.40f;
            const float topY = 0.32f;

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

                dir /= len;
                // Landward (right-hand) normal
                Vector2 n = new Vector2(dir.y, -dir.x);

                Vector3 aSeaBot = new Vector3(a.x - n.x * halfWallW, bottomY, a.y - n.y * halfWallW);
                Vector3 aSeaTop = new Vector3(a.x - n.x * halfWallW, topY, a.y - n.y * halfWallW);
                Vector3 aLandTop = new Vector3(a.x + n.x * halfWallW, topY, a.y + n.y * halfWallW);
                Vector3 aLandBot = new Vector3(a.x + n.x * halfWallW, bottomY, a.y + n.y * halfWallW);

                Vector3 bSeaBot = new Vector3(b.x - n.x * halfWallW, bottomY, b.y - n.y * halfWallW);
                Vector3 bSeaTop = new Vector3(b.x - n.x * halfWallW, topY, b.y - n.y * halfWallW);
                Vector3 bLandTop = new Vector3(b.x + n.x * halfWallW, topY, b.y + n.y * halfWallW);
                Vector3 bLandBot = new Vector3(b.x + n.x * halfWallW, bottomY, b.y + n.y * halfWallW);

                Vector3 seaNorm = new Vector3(-n.x, 0f, -n.y);
                Vector3 landNorm = new Vector3(n.x, 0f, n.y);

                // Top face
                AddQuad(verts, normals, uvs, tris, aSeaTop, bSeaTop, bLandTop, aLandTop, Vector3.up, len);
                // Sea-facing vertical wall
                AddQuad(verts, normals, uvs, tris, aSeaBot, bSeaBot, bSeaTop, aSeaTop, seaNorm, len);
                // Land-facing vertical wall
                AddQuad(verts, normals, uvs, tris, bLandBot, aLandBot, aLandTop, bLandTop, landNorm, len);
            }

            var mesh = new Mesh { name = "Luanda_Coastline_Seawall_Mesh", indexFormat = IndexFormat.UInt16 };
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

        private static void BuildIlhaDeLuanda(Material landAndBuildingMat, Material palmFoliageMat)
        {
            var ilhaRoot = new GameObject("Ilha_de_Luanda");
            ilhaRoot.isStatic = true;

            var landMeshes = new List<Mesh>(64);
            var palmMeshes = new List<Mesh>(64);

            Vector2[] spine = SampleCatmullRom(IlhaSpinePoints, subdivisionsPerSegment: 6);
            int total = spine.Length;

            // 1. Extrude continuous low-poly sand spit plateau
            var verts = new List<Vector3>(total * 4);
            var norms = new List<Vector3>(total * 4);
            var uvs = new List<Vector2>(total * 4);
            var tris = new List<int>(total * 12);

            for (int i = 0; i < total - 1; i++)
            {
                float t0 = i / (float)(total - 1);
                float t1 = (i + 1) / (float)(total - 1);
                float hw0 = SamplePiecewiseLinear(IlhaHalfWidths, t0);
                float hw1 = SamplePiecewiseLinear(IlhaHalfWidths, t1);

                Vector2 dir0 = (spine[Mathf.Min(total - 1, i + 1)] - spine[Mathf.Max(0, i - 1)]).normalized;
                Vector2 dir1 = (spine[Mathf.Min(total - 1, i + 2)] - spine[i]).normalized;
                Vector2 n0 = new Vector2(dir0.y, -dir0.x);
                Vector2 n1 = new Vector2(dir1.y, -dir1.x);

                float edgeY = BayWaterY - 0.12f;
                float crestY = 1.15f;

                Vector3 aL = new Vector3(spine[i].x - n0.x * hw0, edgeY, spine[i].y - n0.y * hw0);
                Vector3 aC = new Vector3(spine[i].x, crestY, spine[i].y);
                Vector3 aR = new Vector3(spine[i].x + n0.x * hw0, edgeY, spine[i].y + n0.y * hw0);

                Vector3 bL = new Vector3(spine[i + 1].x - n1.x * hw1, edgeY, spine[i + 1].y - n1.y * hw1);
                Vector3 bC = new Vector3(spine[i + 1].x, crestY, spine[i + 1].y);
                Vector3 bR = new Vector3(spine[i + 1].x + n1.x * hw1, edgeY, spine[i + 1].y + n1.y * hw1);

                float segLen = Vector2.Distance(spine[i], spine[i + 1]);
                AddQuad(verts, norms, uvs, tris, aL, bL, bC, aC, Vector3.up, segLen);
                AddQuad(verts, norms, uvs, tris, aC, bC, bR, aR, Vector3.up, segLen);
            }

            var spitMesh = new Mesh();
            spitMesh.SetVertices(verts);
            spitMesh.SetNormals(norms);
            spitMesh.SetUVs(0, uvs);
            spitMesh.SetTriangles(tris, 0);
            spitMesh.RecalculateNormals();
            landMeshes.Add(spitMesh);

            // 2. Low-poly resort/church silhouettes & palm canopy clusters along the Ilha spine
            for (int i = 1; i < total - 1; i++)
            {
                Vector2 pt = spine[i];
                Vector2 dir = (spine[i + 1] - spine[i - 1]).normalized;
                Quaternion rot = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.y), Vector3.up);
                Vector2 n = new Vector2(dir.y, -dir.x);

                int hash = Mathf.Abs(i * 48611 ^ 193939);
                if (i % 2 == 0)
                {
                    float offset = ((hash % 17) - 8) * 1.1f;
                    float w = 10f + (hash % 8);
                    float d = 12f + ((hash / 7) % 10);
                    float h = i >= total - 4 ? 16f : (4.5f + (hash % 8)); // Lighthouse near Ponta da Ilha
                    Vector3 center = new Vector3(pt.x + n.x * offset, 0.7f + h * 0.5f, pt.y + n.y * offset);
                    landMeshes.Add(CreateRotatedBoxMesh(center, rot, new Vector3(w, h, d)));
                }

                float palmSide = (i % 2 == 0) ? 1f : -1f;
                Vector3 palmPos = new Vector3(pt.x + n.x * (palmSide * 13f), 0.7f, pt.y + n.y * (palmSide * 13f));
                palmMeshes.Add(CreateRotatedBoxMesh(palmPos + Vector3.up * 4.2f, rot * Quaternion.Euler(0f, i * 25f, 0f), new Vector3(4.5f, 3.2f, 4.5f)));
            }

            CreateCombinedStaticVisualChild(
                ilhaRoot.transform, "Ilha_Land_And_Skyline", landMeshes, landAndBuildingMat,
                "Ilha_Land_And_Skyline_Mesh", castShadows: false, receiveShadows: false);

            CreateCombinedStaticVisualChild(
                ilhaRoot.transform, "Ilha_Palms", palmMeshes, palmFoliageMat,
                "Ilha_Palms_Mesh", castShadows: false, receiveShadows: false);
        }

        private static void BuildVistaTerrainBackdrop(Bounds playableLandBounds, Material groundMat)
        {
            float pMinX = playableLandBounds.min.x;
            float pMaxX = playableLandBounds.max.x;
            float pMinZ = playableLandBounds.min.z;
            float pMaxZ = playableLandBounds.max.z;

            float vMinX = -1700f;
            float vMaxX = pMaxX + VistaExtensionMeters;
            float vMinZ = pMinZ - VistaExtensionMeters;
            float vMaxZ = pMaxZ + VistaExtensionMeters;

            // Explicit boundary ticks ensure 0.000m seam/gap against Luanda_Terrain without coplanar overlap!
            var xTicksList = new List<float>();
            AddProgressiveTicks(xTicksList, vMinX, pMinX, new[] { -1500f, -1200f, -950f });
            AddUniformInteriorTicks(xTicksList, pMinX, pMaxX, 10);
            AddProgressiveTicks(xTicksList, pMaxX, vMaxX, new[] { 150f, 350f, 700f, 1300f, 2100f, 3000f });

            var zTicksList = new List<float>();
            AddProgressiveTicksReverse(zTicksList, vMinZ, pMinZ, new[] { -3000f, -2100f, -1300f, -700f, -350f, -150f });
            AddUniformInteriorTicks(zTicksList, pMinZ, pMaxZ, 10);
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
                evalElevationY: (x, z) =>
                {
                    float dx = Mathf.Max(0f, Mathf.Max(pMinX - x, x - pMaxX));
                    float dz = Mathf.Max(0f, Mathf.Max(pMinZ - z, z - pMaxZ));
                    float borderDist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (borderDist <= 750f) return 0f;
                    float hillFactor = Mathf.Clamp01((borderDist - 750f) / 1400f);
                    return hillFactor * (3.5f + 2.5f * Mathf.Sin(x * 0.0018f) * Mathf.Cos(z * 0.0018f));
                },
                skipCellPredicate: (cx, cz) =>
                    cx > pMinX + 0.01f && cx < pMaxX - 0.01f &&
                    cz > pMinZ + 0.01f && cz < pMaxZ - 0.01f);

            AssetDatabase.CreateAsset(vistaMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/VistaTerrain_Backdrop_Mesh.asset");

            var vistaGo = new GameObject("VistaTerrain_Backdrop");
            vistaGo.transform.position = new Vector3(0f, GroundY, 0f);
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
            Bounds playableBounds,
            int quadrant, // 0 = North, 1 = East, 2 = South
            List<ClearanceSegment2D> clearanceSegments,
            Material material)
        {
            float pMaxX = playableBounds.max.x;
            float pMinZ = playableBounds.min.z;
            float pMaxZ = playableBounds.max.z;

            float minX, maxX, minZ, maxZ;
            if (quadrant == 0)
            {
                // North: Cacuaco / Boavista
                minX = 560f;
                maxX = pMaxX + 1800f;
                minZ = 540f;
                maxZ = pMaxZ + 2200f;
            }
            else if (quadrant == 1)
            {
                // East: Viana / Av. Deolinda Rodrigues / Cazenga
                minX = 1630f;
                maxX = pMaxX + 2200f;
                minZ = -820f;
                maxZ = 540f;
            }
            else
            {
                // South: Aeroporto / Benfica / Kilamba
                minX = -1100f;
                maxX = pMaxX + 1800f;
                minZ = pMinZ - 2200f;
                maxZ = -820f;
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
                    // Denser closer to playable circuit, sparser out at 2+ km
                    float cx = minX + (gx + 0.5f) * cellStep + ((hash % 31) - 15) * 1.3f;
                    float cz = minZ + (gz + 0.5f) * cellStep + (((hash / 11) % 31) - 15) * 1.3f;

                    float distOutside = EstimateDistanceOutsideCore(cx, cz, playableBounds);
                    int spawnChancePct = distOutside < 800f ? 52 : (distOutside < 1600f ? 32 : 18);
                    if ((hash % 100) >= spawnChancePct) continue;

                    // Keep strictly on dry land away from coastal bay
                    if (SignedLandDistance(cx, cz) < 55f) continue;

                    // Never overlap playable roads or Ghost Road extensions
                    if (!IsClearOfSegments(cx, cz, clearanceSegments, extraPadding: 14f)) continue;

                    float widthX = 16f + (hash % 24);
                    float widthZ = 16f + ((hash / 7) % 24);
                    bool isClusterTower = (hash % 9) == 0 && distOutside < 1600f;
                    float height = isClusterTower ? 24f + (hash % 20) : 7f + (hash % 14);

                    // Match VistaTerrain elevation if beyond flat rim
                    float baseY = GroundY;
                    if (distOutside > 750f)
                    {
                        float hillFactor = Mathf.Clamp01((distOutside - 750f) / 1400f);
                        baseY += hillFactor * (3.5f + 2.5f * Mathf.Sin(cx * 0.0018f) * Mathf.Cos(cz * 0.0018f));
                    }

                    Vector3 center = new Vector3(cx, baseY + height * 0.5f - 0.5f, cz);
                    meshes.Add(CreateRotatedBoxMesh(center, Quaternion.identity, new Vector3(widthX, height + 1f, widthZ)));
                    buildingCount++;

                    if (meshes.Count >= 480) break; // keep well under UInt16 vertex limit (480 * 24 = 11,520 verts)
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

            // Reorder cyclically preserving winding:
            // 1 inside -> A is inside, B & C outside
            // 2 inside -> A & B are inside, C outside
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

        private static float SamplePiecewiseLinear(float[] values, float t)
        {
            if (values == null || values.Length == 0) return 20f;
            if (values.Length == 1) return values[0];
            float scaled = Mathf.Clamp01(t) * (values.Length - 1);
            int i0 = Mathf.FloorToInt(scaled);
            int i1 = Mathf.Min(values.Length - 1, i0 + 1);
            return Mathf.Lerp(values[i0], values[i1], scaled - i0);
        }
    }
}
