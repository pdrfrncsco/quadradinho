using System;
using System.Collections.Generic;
using UnityEngine;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Modular low-poly Luanda urban scenery generator producing batched,
    /// OpenGL ES + URP Forward+ compatible static chunks (stop bays, street lamps,
    /// Marginal waterfront promenade, tropical trees/palms, Luanda landmarks, and city blockout).
    /// </summary>
    internal static class LuandaUrbanSceneryKitBuilder
    {
        private const float GroundY = LuandaGeoJsonRoadImporter.GroundElevationY;
        private const float SidewalkSurfaceY = -0.015f;
        private const float SpatialBucketSize = 30f;

        private readonly struct RoadSegmentEntry
        {
            public readonly Vector2 A;
            public readonly Vector2 B;
            public readonly float HalfWidth;
            public readonly bool IsMainAvenue;

            public RoadSegmentEntry(Vector3 a, Vector3 b, float halfWidth, bool isMainAvenue)
            {
                A = new Vector2(a.x, a.z);
                B = new Vector2(b.x, b.z);
                HalfWidth = halfWidth;
                IsMainAvenue = isMainAvenue;
            }
        }

        internal sealed class RoadSpatialIndex
        {
            private readonly Dictionary<long, List<int>> _buckets = new Dictionary<long, List<int>>();
            private readonly List<RoadSegmentEntry> _segments = new List<RoadSegmentEntry>(4096);

            public RoadSpatialIndex(
                List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
                IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads = null)
            {
                for (int r = 0; r < roads.Count; r++)
                {
                    var road = roads[r];
                    float halfW = road.WidthMeters * 0.5f;
                    bool isMainAvenue = road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TrunkPrimary;
                    Vector3[] pts = road.Points;
                    for (int i = 0; i < pts.Length - 1; i++)
                    {
                        AddSegment(pts[i], pts[i + 1], halfW, isMainAvenue);
                    }
                }

                if (ghostRoads != null)
                {
                    for (int g = 0; g < ghostRoads.Count; g++)
                    {
                        AddSegment(ghostRoads[g].Start, ghostRoads[g].End, ghostRoads[g].WidthMeters * 0.5f, isMainAvenue: false);
                    }
                }
            }

            private void AddSegment(Vector3 a, Vector3 b, float halfW, bool isMainAvenue)
            {
                int segIndex = _segments.Count;
                var seg = new RoadSegmentEntry(a, b, halfW, isMainAvenue);
                _segments.Add(seg);

                float pad = halfW + (isMainAvenue ? 5f : 2f);
                int minBx = Mathf.FloorToInt((Mathf.Min(seg.A.x, seg.B.x) - pad) / SpatialBucketSize);
                int maxBx = Mathf.FloorToInt((Mathf.Max(seg.A.x, seg.B.x) + pad) / SpatialBucketSize);
                int minBz = Mathf.FloorToInt((Mathf.Min(seg.A.y, seg.B.y) - pad) / SpatialBucketSize);
                int maxBz = Mathf.FloorToInt((Mathf.Max(seg.A.y, seg.B.y) + pad) / SpatialBucketSize);

                for (int bz = minBz; bz <= maxBz; bz++)
                {
                    for (int bx = minBx; bx <= maxBx; bx++)
                    {
                        long key = PackKey(bx, bz);
                        if (!_buckets.TryGetValue(key, out List<int> list))
                        {
                            list = new List<int>(8);
                            _buckets[key] = list;
                        }
                        list.Add(segIndex);
                    }
                }
            }

            public float ComputeNearestEdgeClearance(float x, float z, float extraMainAvenueMargin = 0f)
            {
                return EvaluatePointClearance(x, z, extraMainAvenueMargin, out _);
            }

            public float ComputePointClearanceAndPush(float x, float z, out Vector2 pushAwayXZ, float extraMainAvenueMargin = 0f)
            {
                return EvaluatePointClearance(x, z, extraMainAvenueMargin, out pushAwayXZ);
            }

            public bool TryGetNearestRoadTangent(float x, float z, out Vector2 tangentXZ)
            {
                int bx = Mathf.FloorToInt(x / SpatialBucketSize);
                int bz = Mathf.FloorToInt(z / SpatialBucketSize);
                var p = new Vector2(x, z);
                float bestDistSq = float.MaxValue;
                tangentXZ = Vector2.up;
                bool found = false;

                for (int radius = 1; radius <= 2 && !found; radius++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            if (!_buckets.TryGetValue(PackKey(bx + dx, bz + dz), out List<int> indices))
                            {
                                continue;
                            }

                            for (int k = 0; k < indices.Count; k++)
                            {
                                RoadSegmentEntry seg = _segments[indices[k]];
                                Vector2 ab = seg.B - seg.A;
                                if (ab.sqrMagnitude < 0.001f) continue;

                                Vector2 proj = ClosestPointOnSegment2D(p, seg.A, seg.B);
                                float dSq = (p - proj).sqrMagnitude;
                                if (dSq < bestDistSq)
                                {
                                    bestDistSq = dSq;
                                    tangentXZ = ab.normalized;
                                    found = true;
                                }
                            }
                        }
                    }
                }

                return found;
            }

            public bool IsPolygonClearOfRoads(Vector2[] poly, float requiredEdgeMargin)
            {
                if (poly == null || poly.Length < 3) return false;
                for (int i = 0; i < poly.Length; i++)
                {
                    Vector2 a = poly[i];
                    Vector2 b = poly[(i + 1) % poly.Length];

                    if (EvaluatePointClearance(a.x, a.y, 0f, out _) < requiredEdgeMargin)
                    {
                        return false;
                    }

                    for (int s = 1; s <= 3; s++)
                    {
                        Vector2 sample = Vector2.Lerp(a, b, s * 0.25f);
                        if (EvaluatePointClearance(sample.x, sample.y, 0f, out _) < requiredEdgeMargin)
                        {
                            return false;
                        }
                    }
                }
                return true;
            }

            public bool DoesPolygonCrossRoadCenterline(Vector2[] poly)
            {
                if (poly == null || poly.Length < 3) return false;
                for (int i = 0; i < poly.Length; i++)
                {
                    Vector2 e0 = poly[i];
                    Vector2 e1 = poly[(i + 1) % poly.Length];
                    int minBx = Mathf.FloorToInt(Mathf.Min(e0.x, e1.x) / SpatialBucketSize) - 1;
                    int maxBx = Mathf.FloorToInt(Mathf.Max(e0.x, e1.x) / SpatialBucketSize) + 1;
                    int minBz = Mathf.FloorToInt(Mathf.Min(e0.y, e1.y) / SpatialBucketSize) - 1;
                    int maxBz = Mathf.FloorToInt(Mathf.Max(e0.y, e1.y) / SpatialBucketSize) + 1;

                    for (int bz = minBz; bz <= maxBz; bz++)
                    {
                        for (int bx = minBx; bx <= maxBx; bx++)
                        {
                            if (!_buckets.TryGetValue(PackKey(bx, bz), out List<int> indices)) continue;
                            for (int k = 0; k < indices.Count; k++)
                            {
                                RoadSegmentEntry seg = _segments[indices[k]];
                                if (SegmentsIntersect2D(e0, e1, seg.A, seg.B))
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
                return false;
            }

            private static bool SegmentsIntersect2D(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1)
            {
                float c1 = ((a1.x - a0.x) * (b0.y - a0.y)) - ((a1.y - a0.y) * (b0.x - a0.x));
                float c2 = ((a1.x - a0.x) * (b1.y - a0.y)) - ((a1.y - a0.y) * (b1.x - a0.x));
                float c3 = ((b1.x - b0.x) * (a0.y - b0.y)) - ((b1.y - b0.y) * (a0.x - b0.x));
                float c4 = ((b1.x - b0.x) * (a1.y - b0.y)) - ((b1.y - b0.y) * (a1.x - b0.x));
                return (c1 * c2 < 0f) && (c3 * c4 < 0f);
            }

            public bool IsOrientedFootprintClear(
                float cx,
                float cz,
                Quaternion rotation,
                float sizeX,
                float sizeZ,
                float requiredMarginMeters,
                out float minClearance,
                out Vector2 pushAwayDirXZ,
                float extraMainAvenueMargin = 0f)
            {
                float hx = sizeX * 0.5f;
                float hz = sizeZ * 0.5f;

                Vector3 r3 = rotation * Vector3.right;
                Vector3 f3 = rotation * Vector3.forward;
                Vector2 r2 = new Vector2(r3.x, r3.z);
                if (r2.sqrMagnitude > 0.0001f) r2.Normalize();
                else r2 = Vector2.right;

                Vector2 f2 = new Vector2(f3.x, f3.z);
                if (f2.sqrMagnitude > 0.0001f) f2.Normalize();
                else f2 = Vector2.up;

                minClearance = float.MaxValue;
                Vector2 worstPush = Vector2.zero;

                for (int iz = -1; iz <= 1; iz++)
                {
                    for (int ix = -1; ix <= 1; ix++)
                    {
                        Vector2 sample = new Vector2(cx, cz) + r2 * (ix * hx) + f2 * (iz * hz);
                        float clr = EvaluatePointClearance(sample.x, sample.y, extraMainAvenueMargin, out Vector2 ptPush);
                        if (clr < minClearance)
                        {
                            minClearance = clr;
                            worstPush = ptPush;
                        }
                    }
                }

                pushAwayDirXZ = worstPush.sqrMagnitude > 0.0001f ? worstPush.normalized : Vector2.right;
                return minClearance >= requiredMarginMeters;
            }

            private float EvaluatePointClearance(
                float x,
                float z,
                float extraMainAvenueMargin,
                out Vector2 pushAwayXZ)
            {
                int bx = Mathf.FloorToInt(x / SpatialBucketSize);
                int bz = Mathf.FloorToInt(z / SpatialBucketSize);
                var p = new Vector2(x, z);
                float minClearance = float.MaxValue;
                pushAwayXZ = Vector2.zero;

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (!_buckets.TryGetValue(PackKey(bx + dx, bz + dz), out List<int> indices))
                        {
                            continue;
                        }

                        for (int k = 0; k < indices.Count; k++)
                        {
                            RoadSegmentEntry seg = _segments[indices[k]];
                            Vector2 proj = ClosestPointOnSegment2D(p, seg.A, seg.B);
                            float distToCenterline = Vector2.Distance(p, proj);
                            float margin = seg.IsMainAvenue ? extraMainAvenueMargin : 0f;
                            float clearance = distToCenterline - (seg.HalfWidth + margin);
                            if (clearance < minClearance)
                            {
                                minClearance = clearance;
                                Vector2 away = p - proj;
                                if (away.sqrMagnitude > 0.0004f)
                                {
                                    pushAwayXZ = away.normalized;
                                }
                                else
                                {
                                    Vector2 segDir = (seg.B - seg.A);
                                    if (segDir.sqrMagnitude > 0.0001f)
                                    {
                                        segDir.Normalize();
                                        pushAwayXZ = new Vector2(segDir.y, -segDir.x);
                                    }
                                }
                            }
                        }
                    }
                }

                return minClearance;
            }

            private static long PackKey(int bx, int bz)
            {
                return ((long)bx << 32) ^ (uint)bz;
            }

            private static Vector2 ClosestPointOnSegment2D(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 ab = b - a;
                float lenSq = ab.sqrMagnitude;
                if (lenSq <= 0.0001f)
                {
                    return a;
                }

                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
                return a + ab * t;
            }

            private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
            {
                return Vector2.Distance(p, ClosestPointOnSegment2D(p, a, b));
            }
        }

        internal sealed class SceneryBatchContext
        {
            public readonly Transform Root;
            public readonly LuandaGeoJsonRoadImporter.MaterialsBundle Mats;
            public readonly LuandaGeoJsonRoadImporter.CoastalEnvelope Coast;
            public readonly RoadSpatialIndex SpatialIndex;
            public readonly Func<float, float, float> SampleTerrainWorldY;
            public readonly Dictionary<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator> ChunksWithCollider =
                new Dictionary<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator>();
            public readonly Dictionary<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator> ChunksVisualOnly =
                new Dictionary<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator>();

            public int BuildingAndLandmarkCount;
            public int PropCount;
            public int MeshChunkCount;
            public readonly List<(Vector2 center, Quaternion rot, float sizeX, float sizeZ)> PlacedFootprints =
                new List<(Vector2, Quaternion, float, float)>(2048);
            public readonly List<Vector2[]> RealBuildingPolygons = new List<Vector2[]>(1024);

            public SceneryBatchContext(
                Transform root,
                LuandaGeoJsonRoadImporter.MaterialsBundle mats,
                LuandaGeoJsonRoadImporter.CoastalEnvelope coast,
                RoadSpatialIndex spatialIndex,
                Func<float, float, float> sampleTerrainWorldY)
            {
                Root = root;
                Mats = mats;
                Coast = coast;
                SpatialIndex = spatialIndex;
                SampleTerrainWorldY = sampleTerrainWorldY;
            }

            public float SampleTerrainY(float x, float z)
            {
                return SampleTerrainWorldY != null ? SampleTerrainWorldY(x, z) : GroundY;
            }

            public void AddBox(
                Vector3 center,
                Quaternion rotation,
                Vector3 size,
                Material mat,
                string prefix,
                bool withCollider,
                bool mapWallFacade = false,
                float visibleBaseWorldY = 0f)
            {
                Mesh box = CreateOrientedBoxMesh(center, rotation, size, mapWallFacade, visibleBaseWorldY);
                AddMesh(box, mat, prefix, withCollider);
            }

            public void AddMesh(Mesh mesh, Material mat, string prefix, bool withCollider)
            {
                if (mesh == null || mat == null) return;
                Dictionary<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator> map =
                    withCollider ? ChunksWithCollider : ChunksVisualOnly;

                if (!map.TryGetValue(mat, out LuandaGeoJsonRoadImporter.ChunkAccumulator acc))
                {
                    acc = new LuandaGeoJsonRoadImporter.ChunkAccumulator();
                    map[mat] = acc;
                }

                LuandaGeoJsonRoadImporter.AddMeshWithChunkFlush(
                    acc, mesh, Root, prefix, mat, withCollider, attachSurfaceTag: false, ref MeshChunkCount);
            }

            public void FlushAll()
            {
                int groupIdx = 0;
                foreach (KeyValuePair<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator> kvp in ChunksWithCollider)
                {
                    string safeName = SanitizeMatName(kvp.Key.name);
                    LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                        kvp.Value, Root, $"Urban_{safeName}_Col_{groupIdx++:00}", kvp.Key,
                        withCollider: true, attachSurfaceTag: false, ref MeshChunkCount);
                }

                groupIdx = 0;
                foreach (KeyValuePair<Material, LuandaGeoJsonRoadImporter.ChunkAccumulator> kvp in ChunksVisualOnly)
                {
                    string safeName = SanitizeMatName(kvp.Key.name);
                    LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                        kvp.Value, Root, $"Urban_{safeName}_Deco_{groupIdx++:00}", kvp.Key,
                        withCollider: false, attachSurfaceTag: false, ref MeshChunkCount);
                }
            }

            private static string SanitizeMatName(string raw)
            {
                if (string.IsNullOrEmpty(raw)) return "Mat";
                return raw.Replace("Mat_Luanda_", string.Empty).Replace("Mat_Hiace_", string.Empty);
            }
        }

        public static int BuildUrbanSceneryKit(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            Bounds mapBounds,
            Vector3 hiaceSpawnPoint,
            LuandaGeoJsonRoadImporter.SnapResult[] stopSnaps,
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            ref int meshChunkCount,
            IReadOnlyList<(Vector2 center, float radius)> extraReservedAreas = null,
            IReadOnlyList<LuandaCircuitBoundariesBuilder.GhostRoadSegment> ghostRoads = null,
            Func<float, float, float> sampleTerrainWorldY = null,
            double originLat = -8.8147,
            double originLon = 13.2343,
            float worldScale = 0.40f)
        {
            var blockoutRoot = new GameObject("Luanda_UrbanBlockout");
            blockoutRoot.isStatic = true;

            var coast = LuandaGeoJsonRoadImporter.BuildCoastalEnvelope(roads, mapBounds);
            var spatialIndex = new RoadSpatialIndex(roads, ghostRoads);
            var ctx = new SceneryBatchContext(blockoutRoot.transform, mats, coast, spatialIndex, sampleTerrainWorldY)
            {
                MeshChunkCount = meshChunkCount
            };

            var reservedAreas = new List<(Vector2 center, float radius)>(512)
            {
                (new Vector2(hiaceSpawnPoint.x, hiaceSpawnPoint.z), 20f)
            };

            if (extraReservedAreas != null)
            {
                for (int i = 0; i < extraReservedAreas.Count; i++)
                {
                    reservedAreas.Add(extraReservedAreas[i]);
                }
            }

            for (int i = 0; i < stopSnaps.Length; i++)
            {
                if (stopSnaps[i].Found)
                {
                    reservedAreas.Add((new Vector2(stopSnaps[i].Point.x, stopSnaps[i].Point.z), 22f));
                }
            }

            // 1. Detailed Candongueiro Bus Stop Bays at the 4 canonical Luanda stops
            BuildDetailedBusStops(ctx, stopSnaps);

            // 2. Real OpenStreetMap / Overpass GeoJSON buildings, flat squares/parks, concrete piers & iconic details
            var occupiedGeoFootprints = new List<LuandaBuildingsGeoJsonBuilder.OccupiedFootprintBounds>(1024);
            LuandaBuildingsGeoJsonBuilder.GeoBuildingsReport geoReport = LuandaBuildingsGeoJsonBuilder.BuildFromGeoJson(
                ctx, reservedAreas, occupiedGeoFootprints, originLat, originLon, worldScale);

            // 3. Remaining non-duplicated landmarks & terminal halls
            BuildLuandaLandmarks(ctx, roads, reservedAreas, geoReport);

            // 4. Street Lamps, Tropical Acacia Trees, and Marginal Waterfront Palm Promenade
            BuildStreetscapeFurnishingsAndMarginal(ctx, roads, reservedAreas);

            // 5. Reduced, road-tangent-aligned neighborhood infill respecting all real GeoJSON footprints (+6m)
            BuildSteppedCityBlockout(ctx, roads, mapBounds, reservedAreas, occupiedGeoFootprints);

            int sceneryRoadOverlapCount = CountFootprintOverlaps(ctx);
            ctx.FlushAll();
            meshChunkCount = ctx.MeshChunkCount;

            string scenerySummary =
                $"[Quadradinho] Kit Modular Urbano gerado: GeoJSON reais={geoReport.RealBuildingsExtruded} edifícios " +
                $"(recuados={geoReport.RecessedPolygonsCount}, praças/parques={geoReport.PlazasAndParksPlaced}, cais={geoReport.PiersExtruded}, " +
                $"marcos={geoReport.LandmarkDetailsPlaced}, descartados={geoReport.SkippedGiantOrInvalidCount}, fallbacks={geoReport.EarClipFallbacksCount}) + " +
                $"{ctx.BuildingAndLandmarkCount} edifícios/marcos totais, {ctx.PropCount} elementos urbanos, " +
                $"{sceneryRoadOverlapCount} sobreposições edifício/estrada ({ctx.MeshChunkCount} chunks).";
            if (sceneryRoadOverlapCount > 0)
            {
                Debug.LogError(scenerySummary);
            }
            else
            {
                Debug.Log(scenerySummary);
            }
            return ctx.BuildingAndLandmarkCount;
        }

        private static int CountFootprintOverlaps(SceneryBatchContext ctx)
        {
            int overlaps = 0;
            for (int i = 0; i < ctx.PlacedFootprints.Count; i++)
            {
                var fp = ctx.PlacedFootprints[i];
                if (!ctx.SpatialIndex.IsOrientedFootprintClear(
                    fp.center.x, fp.center.y, fp.rot, fp.sizeX, fp.sizeZ,
                    requiredMarginMeters: 0.05f, out _, out _))
                {
                    overlaps++;
                }
            }
            for (int i = 0; i < ctx.RealBuildingPolygons.Count; i++)
            {
                if (!ctx.SpatialIndex.IsPolygonClearOfRoads(ctx.RealBuildingPolygons[i], requiredEdgeMargin: 0.01f))
                {
                    overlaps++;
                }
            }
            return overlaps;
        }

        private static void BuildDetailedBusStops(
            SceneryBatchContext ctx,
            LuandaGeoJsonRoadImporter.SnapResult[] stopSnaps)
        {
            var anchors = LuandaGeoJsonRoadImporter.LuandaCentralStops;
            for (int i = 0; i < stopSnaps.Length && i < anchors.Length; i++)
            {
                var snap = stopSnaps[i];
                if (!snap.Found) continue;

                Vector3 fwd = snap.TangentForward.sqrMagnitude > 0.001f ? snap.TangentForward.normalized : Vector3.forward;
                Vector3 flatFwd = new Vector3(fwd.x, 0f, fwd.z);
                flatFwd = flatFwd.sqrMagnitude > 0.0001f ? flatFwd.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;
                Quaternion rot = LuandaGeoJsonRoadImporter.ComputeSlopeAlignedRotation(fwd);
                Vector3 bayUp = rot * Vector3.up;

                // Pick whichever roadside (right or left) has best off-road clearance and dry ground
                float sideSign = 1f;
                Vector3 testRight = snap.Point + right * (snap.RoadHalfWidth + 2.8f);
                Vector3 testLeft = snap.Point - right * (snap.RoadHalfWidth + 2.8f);
                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(testLeft.x, testLeft.z) >
                    ctx.SpatialIndex.ComputeNearestEdgeClearance(testRight.x, testRight.z))
                {
                    sideSign = -1f;
                }

                Vector3 outDir = right * sideSign;
                Vector3 bayCenter = snap.Point + outDir * (snap.RoadHalfWidth + 2.8f);
                if (!ctx.Coast.IsFootprintOnDryGround(bayCenter.x, bayCenter.z, 3.0f) ||
                    !ctx.SpatialIndex.IsOrientedFootprintClear(
                        bayCenter.x, bayCenter.z, rot, 3.6f, 12.2f,
                        requiredMarginMeters: 0.45f, out _, out _))
                {
                    // Try opposite side if intersection geometry crowds preferred side
                    Vector3 altOutDir = -outDir;
                    Vector3 altCenter = snap.Point + altOutDir * (snap.RoadHalfWidth + 2.8f);
                    if (ctx.Coast.IsFootprintOnDryGround(altCenter.x, altCenter.z, 3.0f) &&
                        ctx.SpatialIndex.IsOrientedFootprintClear(
                            altCenter.x, altCenter.z, rot, 3.6f, 12.2f,
                            requiredMarginMeters: 0.45f, out _, out _))
                    {
                        outDir = altOutDir;
                        bayCenter = altCenter;
                    }
                    else
                    {
                        continue;
                    }
                }

                float roadY = snap.SurfaceY;

                // A. Concrete waiting platform anchored with -4.0m foundation into sloped terrain
                ctx.AddBox(
                    new Vector3(bayCenter.x, roadY + (0.08f - 4.0f) * 0.5f, bayCenter.z),
                    rot,
                    new Vector3(3.6f, 4.08f, 12.2f),
                    ctx.Mats.Sidewalk,
                    "StopPlatform",
                    withCollider: false);

                float shelfTopY = roadY + 0.08f;
                Vector3 shelterOrigin = new Vector3(bayCenter.x, shelfTopY, bayCenter.z) + outDir * 0.35f;

                // B. Cobertura do Terminal: open metallic truss canopy + candongueiro blue/white branding
                for (int colZ = -1; colZ <= 1; colZ += 2)
                {
                    for (int colX = -1; colX <= 1; colX += 2)
                    {
                        Vector3 postBase = shelterOrigin + fwd * (colZ * 4.1f) + outDir * (colX * 1.15f);
                        ctx.AddBox(postBase + bayUp * 1.85f, rot, new Vector3(0.20f, 3.70f, 0.20f), ctx.Mats.PoleMetal, "TerminalTrussPost", true);
                    }
                }

                // Overhead steel longitudinal & cross truss beams + cantilevered roof frame
                Vector3 roofPos = shelterOrigin - outDir * 0.10f + bayUp * 3.72f;
                ctx.AddBox(roofPos - outDir * 1.15f - bayUp * 0.18f, rot, new Vector3(0.18f, 0.22f, 9.2f), ctx.Mats.PoleMetal, "TerminalTrussBeam", false);
                ctx.AddBox(roofPos + outDir * 1.15f - bayUp * 0.18f, rot, new Vector3(0.18f, 0.22f, 9.2f), ctx.Mats.PoleMetal, "TerminalTrussBeam", false);
                for (int rib = -1; rib <= 1; rib++)
                {
                    ctx.AddBox(roofPos + fwd * (rib * 4.1f) - bayUp * 0.12f, rot, new Vector3(3.2f, 0.16f, 0.18f), ctx.Mats.PoleMetal, "TerminalTrussCross", false);
                }

                // Stepped arched white open canopy deck + candongueiro blue/white fascia + glowing route band
                ctx.AddBox(roofPos + bayUp * 0.06f, rot, new Vector3(3.4f, 0.16f, 9.6f), ctx.Mats.BodyWhite, "TerminalCanopyDeck", false);
                ctx.AddBox(roofPos + bayUp * 0.24f, rot, new Vector3(2.2f, 0.14f, 8.8f), ctx.Mats.BodyWhite, "TerminalCanopyRidge", false);
                ctx.AddBox(roofPos - outDir * 1.66f + bayUp * 0.04f, rot, new Vector3(0.14f, 0.36f, 9.55f), ctx.Mats.CandongueiroBlue, "TerminalFasciaBlue", false);
                ctx.AddBox(roofPos - outDir * 1.70f - bayUp * 0.12f, rot, new Vector3(0.10f, 0.14f, 9.55f), ctx.Mats.BodyWhite, "TerminalFasciaWhite", false);
                ctx.AddBox(roofPos - outDir * 1.72f + bayUp * 0.04f, rot, new Vector3(0.06f, 0.16f, 6.8f), ctx.Mats.LampGlow, "TerminalSignGlow", false);

                // Rear perforated windbreak frame & steel waiting benches
                Vector3 backPanel = shelterOrigin + outDir * 1.15f + bayUp * 1.15f;
                ctx.AddBox(backPanel, rot, new Vector3(0.12f, 1.55f, 7.6f), ctx.Mats.GlassBlue ?? ctx.Mats.BuildingConcrete, "TerminalGlassScreen", true);

                // C. Benches & Blue/White Route Totem Sign
                Vector3 bench1 = shelterOrigin + fwd * 1.85f + outDir * 0.45f + bayUp * 0.45f;
                Vector3 bench2 = shelterOrigin - fwd * 1.85f + outDir * 0.45f + bayUp * 0.45f;
                ctx.AddBox(bench1, rot, new Vector3(0.55f, 0.12f, 2.3f), ctx.Mats.PoleMetal, "StopBench", true);
                ctx.AddBox(bench2, rot, new Vector3(0.55f, 0.12f, 2.3f), ctx.Mats.PoleMetal, "StopBench", true);

                Vector3 totemPos = new Vector3(bayCenter.x, shelfTopY, bayCenter.z) + fwd * 5.4f - outDir * 0.55f;
                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(totemPos.x, totemPos.z) > 1.0f)
                {
                    ctx.AddBox(totemPos + bayUp * 1.9f, rot, new Vector3(0.18f, 3.8f, 0.18f), ctx.Mats.PoleMetal, "StopTotemPole", true);
                    ctx.AddBox(totemPos + bayUp * 3.35f, rot, new Vector3(0.16f, 0.95f, 0.72f), ctx.Mats.CandongueiroBlue, "StopTotemSign", false);
                    ctx.AddBox(totemPos + bayUp * 2.75f, rot, new Vector3(0.14f, 0.32f, 0.68f), ctx.Mats.BodyWhite, "StopTotemBand", false);
                }

                // D. Hub terminal ticket kiosk at Mutamba & Congolenses, strictly 9-point checked (>= 2.5m from all roads!)
                bool isMajorHub = anchors[i].ObjectName.Contains("Mutamba") || anchors[i].ObjectName.Contains("Congolenses");
                if (isMajorHub)
                {
                    Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
                    Vector3 desiredKiosk = bayCenter + outDir * 5.2f - flatFwd * 2.2f;
                    if (TryResolveClearFootprintPosition(
                        ctx, new Vector2(desiredKiosk.x, desiredKiosk.z), yawRot,
                        sizeX: 4.4f, sizeZ: 6.2f, requiredMarginMeters: 2.5f, maxSearchRadius: 36f,
                        reservedAreas: null, out Vector2 resolvedKioskXZ))
                    {
                        float kioskY = ctx.SampleTerrainY(resolvedKioskXZ.x, resolvedKioskXZ.y);
                        Vector3 kPos = new Vector3(resolvedKioskXZ.x, kioskY, resolvedKioskXZ.y);
                        ctx.AddBox(kPos + Vector3.up * ((0.25f - 4.0f) * 0.5f), yawRot, new Vector3(4.2f, 4.25f, 6.0f), ctx.Mats.Sidewalk, "TerminalKioskPlinth", false);
                        ctx.AddBox(kPos + Vector3.up * ((3.2f - 4.0f) * 0.5f), yawRot, new Vector3(3.4f, 7.2f, 5.2f), ctx.Mats.BuildingWarm, "TerminalKiosk", true, mapWallFacade: true, visibleBaseWorldY: kioskY);
                        ctx.AddBox(kPos + Vector3.up * 3.55f, yawRot, new Vector3(4.4f, 0.24f, 6.2f), ctx.Mats.PoleMetal, "TerminalKioskRoof", false);
                        ctx.AddBox(kPos + Vector3.up * 3.75f, yawRot, new Vector3(4.1f, 0.16f, 5.9f), ctx.Mats.BodyWhite, "TerminalKioskCap", false);
                        ctx.AddBox(kPos + Vector3.up * 2.95f - (yawRot * Vector3.right) * 1.74f, yawRot, new Vector3(0.12f, 0.36f, 4.8f), ctx.Mats.CandongueiroBlue, "TerminalKioskStripe", false);
                    }
                }

                // Shade acacia adjacent to stop anchored on real terrain
                Vector3 treePos = bayCenter - flatFwd * 7.2f + outDir * 1.4f;
                if (ctx.SpatialIndex.IsOrientedFootprintClear(treePos.x, treePos.z, Quaternion.identity, 3.2f, 3.2f, 1.5f, out _, out _)
                    && ctx.Coast.IsFootprintOnDryGround(treePos.x, treePos.z, 2.5f))
                {
                    float treeY = ctx.SampleTerrainY(treePos.x, treePos.z);
                    AppendAcaciaTree(ctx, new Vector3(treePos.x, treeY, treePos.z), Quaternion.LookRotation(flatFwd, Vector3.up), goldenBloom: (i % 2 == 1), scale: 1.05f);
                }

                ctx.PropCount += 10;
            }
        }

        private static void BuildLuandaLandmarks(
            SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<(Vector2 center, float radius)> reservedAreas,
            LuandaBuildingsGeoJsonBuilder.GeoBuildingsReport geoReport)
        {
            // 1. Largo 1º de Maio / Independência (only spawn roundabout fallback if relation/8259302 was not built from GeoJSON)
            if (!geoReport.BuiltLargoIndependencia &&
                TryComputeNamedRoundabout(roads, "Largo 1º de Maio", out Vector3 maioCenter, out float maioRadius) &&
                maioRadius > 10f)
            {
                float plinthW = Mathf.Clamp(11.5f, 4.5f, Mathf.Max(4.5f, maioRadius * 0.72f));
                if (ctx.SpatialIndex.IsOrientedFootprintClear(maioCenter.x, maioCenter.z, Quaternion.identity, plinthW, plinthW, 2.5f, out _, out _))
                {
                    maioCenter.y = ctx.SampleTerrainY(maioCenter.x, maioCenter.z);
                    reservedAreas.Add((new Vector2(maioCenter.x, maioCenter.z), maioRadius + 3f));
                    AppendPlazaMonument(ctx, maioCenter, plinthW, obeliskHeight: 26f, withPalms: true, palmRingRadius: Mathf.Min(7.5f, plinthW * 0.38f));
                    ctx.BuildingAndLandmarkCount++;
                }
            }

            // 2. Largo Lumeji Roundabout Island (only if inner island clears new wide roundabout roads by >= 2.5m on all 9 points)
            if (TryComputeNamedRoundabout(roads, "Largo Lumeji", out Vector3 lumejiCenter, out float lumejiRadius)
                && lumejiRadius > 8.5f)
            {
                float plinthW = Mathf.Clamp(lumejiRadius * 0.55f, 3.4f, 6.2f);
                if (ctx.SpatialIndex.IsOrientedFootprintClear(lumejiCenter.x, lumejiCenter.z, Quaternion.identity, plinthW, plinthW, 2.5f, out _, out _))
                {
                    lumejiCenter.y = ctx.SampleTerrainY(lumejiCenter.x, lumejiCenter.z);
                    reservedAreas.Add((new Vector2(lumejiCenter.x, lumejiCenter.z), lumejiRadius + 2f));
                    AppendPlazaMonument(ctx, lumejiCenter, plinthW, obeliskHeight: 9.5f, withPalms: false, palmRingRadius: 0f);
                    ctx.BuildingAndLandmarkCount++;
                }
            }

            // 3. Only place legacy approximate cubes for landmarks NOT already replaced by real GeoJSON buildings
            bool hasRealGeoBuildings = geoReport.RealBuildingsExtruded > 0;
            if (!geoReport.BuiltFortalezaSaoMiguel && !hasRealGeoBuildings)
            {
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(-390f, 270f), sizeX: 28f, sizeZ: 28f, yawDeg: -22f, maxSearch: 140f, AppendFortalezaSaoMiguel);
            }
            if (!geoReport.BuiltBna && !hasRealGeoBuildings)
            {
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(-165f, 218f), sizeX: 28f, sizeZ: 18f, yawDeg: 18f, maxSearch: 140f, AppendBancoNacionalDeAngola);
            }
            if (!geoReport.BuiltSagradaFamilia && !hasRealGeoBuildings)
            {
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(229f, -214f), sizeX: 22f, sizeZ: 28f, yawDeg: 0f, maxSearch: 150f, AppendIgrejaSagradaFamilia);
            }
            if (!geoReport.BuiltAssembleiaNacional && !hasRealGeoBuildings)
            {
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(-211f, -191f), sizeX: 30f, sizeZ: 22f, yawDeg: 12f, maxSearch: 160f, AppendAssembleiaNacional);
            }
            if (!hasRealGeoBuildings)
            {
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(-110f, 160f), sizeX: 22f, sizeZ: 22f, yawDeg: 20f, maxSearch: 140f, AppendTorreVidroBaia);
                PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(306f, -161f), sizeX: 22f, sizeZ: 22f, yawDeg: 0f, maxSearch: 150f, AppendTorreVidroKinaxixe);
            }

            PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(787f, 161f), sizeX: 22f, sizeZ: 18f, yawDeg: 0f, maxSearch: 160f, AppendMercadoSaoPauloHall);
            PlaceLandmarkSafe(ctx, reservedAreas, new Vector2(1459f, -744f), sizeX: 22f, sizeZ: 18f, yawDeg: 0f, maxSearch: 160f, AppendCongolensesTerminalHall);
        }

        private static bool TryResolveClearFootprintPosition(
            SceneryBatchContext ctx,
            Vector2 anchorXZ,
            Quaternion rotation,
            float sizeX,
            float sizeZ,
            float requiredMarginMeters,
            float maxSearchRadius,
            List<(Vector2 center, float radius)> reservedAreas,
            out Vector2 resolvedXZ)
        {
            float halfExtent = 0.5f * Mathf.Sqrt(sizeX * sizeX + sizeZ * sizeZ);

            bool IsValid(float cx, float cz, out float clearance, out Vector2 pushDir)
            {
                clearance = float.MinValue;
                pushDir = Vector2.right;
                if (!ctx.Coast.IsFootprintOnDryGround(cx, cz, halfExtent + 2.5f))
                {
                    return false;
                }
                if (reservedAreas != null && IsInsideReservedArea(cx, cz, halfExtent + 2.5f, reservedAreas))
                {
                    return false;
                }
                return ctx.SpatialIndex.IsOrientedFootprintClear(
                    cx, cz, rotation, sizeX, sizeZ, requiredMarginMeters, out clearance, out pushDir);
            }

            // 1. Check exact anchor
            if (IsValid(anchorXZ.x, anchorXZ.y, out _, out Vector2 initialPush))
            {
                resolvedXZ = anchorXZ;
                return true;
            }

            // 2. Perpendicular auto-nudge away from violating road along both +pushDir and -pushDir
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                Vector2 probe = anchorXZ;
                Vector2 dir = initialPush * sign;
                for (int step = 0; step < 20; step++)
                {
                    probe += dir * 2.5f;
                    if (IsValid(probe.x, probe.y, out _, out Vector2 nextPush))
                    {
                        resolvedXZ = probe;
                        return true;
                    }
                    if (nextPush.sqrMagnitude > 0.001f)
                    {
                        dir = (dir * 0.4f + nextPush * 0.6f).normalized;
                    }
                }
            }

            // 3. Concentric nearby urban block search as deterministic fallback
            for (float r = 8f; r <= maxSearchRadius; r += 8f)
            {
                for (int step = 0; step < 20; step++)
                {
                    float ang = step * (Mathf.PI * 2f / 20f);
                    float cx = anchorXZ.x + Mathf.Cos(ang) * r;
                    float cz = anchorXZ.y + Mathf.Sin(ang) * r;
                    if (IsValid(cx, cz, out _, out _))
                    {
                        resolvedXZ = new Vector2(cx, cz);
                        return true;
                    }
                }
            }

            resolvedXZ = anchorXZ;
            return false;
        }

        private static void PlaceLandmarkSafe(
            SceneryBatchContext ctx,
            List<(Vector2 center, float radius)> reservedAreas,
            Vector2 targetXZ,
            float sizeX,
            float sizeZ,
            float yawDeg,
            float maxSearch,
            Action<SceneryBatchContext, Vector3, Quaternion> builder)
        {
            Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
            if (!TryResolveClearFootprintPosition(
                ctx, targetXZ, rot, sizeX, sizeZ, requiredMarginMeters: 2.5f,
                maxSearchRadius: maxSearch, reservedAreas: reservedAreas, out Vector2 resolvedXZ))
            {
                return;
            }

            float halfExtent = 0.5f * Mathf.Sqrt(sizeX * sizeX + sizeZ * sizeZ);
            reservedAreas.Add((resolvedXZ, halfExtent + 6f));
            ctx.PlacedFootprints.Add((resolvedXZ, rot, sizeX, sizeZ));
            Vector3 c = new Vector3(resolvedXZ.x, ctx.SampleTerrainY(resolvedXZ.x, resolvedXZ.y), resolvedXZ.y);
            builder(ctx, c, rot);
            ctx.BuildingAndLandmarkCount++;
        }

        private static bool TryComputeNamedRoundabout(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            string targetName,
            out Vector3 center,
            out float averageRadius)
        {
            var points = new List<Vector3>(32);
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (!road.IsRoundabout) continue;
                if (!string.Equals(road.RoadName, targetName, StringComparison.OrdinalIgnoreCase)) continue;
                points.AddRange(road.Points);
            }

            if (points.Count < 4)
            {
                center = Vector3.zero;
                averageRadius = 0f;
                return false;
            }

            Vector3 sum = Vector3.zero;
            for (int i = 0; i < points.Count; i++) sum += points[i];
            center = sum / points.Count;
            center.y = points[0].y;

            float totalDist = 0f;
            for (int i = 0; i < points.Count; i++)
            {
                totalDist += Vector2.Distance(new Vector2(points[i].x, points[i].z), new Vector2(center.x, center.z));
            }
            averageRadius = totalDist / points.Count;
            return true;
        }

        private static void AppendPlazaMonument(
            SceneryBatchContext ctx,
            Vector3 center,
            float basePlinth,
            float obeliskHeight,
            bool withPalms,
            float palmRingRadius)
        {
            float baseY = center.y;
            float scale = basePlinth / 11.5f;
            ctx.AddBox(new Vector3(center.x, baseY + (0.7f - 4.0f) * 0.5f, center.z), Quaternion.identity, new Vector3(basePlinth, 4.7f, basePlinth), ctx.Mats.Sidewalk, "PlazaPlinth", true);
            ctx.AddBox(new Vector3(center.x, baseY + 0.9f, center.z), Quaternion.Euler(0f, 45f, 0f), new Vector3(basePlinth * 0.78f, 0.5f, basePlinth * 0.78f), ctx.Mats.FoliageGreen, "PlazaLawn", false);

            float pedW = Mathf.Max(2.0f, 4.6f * scale);
            ctx.AddBox(new Vector3(center.x, baseY + 2.2f, center.z), Quaternion.identity, new Vector3(pedW, 2.2f, pedW), ctx.Mats.LandmarkTerracotta, "PlazaPedestal", true);
            ctx.AddBox(new Vector3(center.x, baseY + 3.2f + obeliskHeight * 0.5f, center.z), Quaternion.Euler(0f, 45f, 0f), new Vector3(pedW * 0.45f, obeliskHeight, pedW * 0.45f), ctx.Mats.BodyWhite, "PlazaObelisk", true);
            ctx.AddBox(new Vector3(center.x, baseY + 3.4f + obeliskHeight, center.z), Quaternion.Euler(0f, 45f, 0f), new Vector3(pedW * 0.28f, 1.8f, pedW * 0.28f), ctx.Mats.FoliageGold, "PlazaCrown", false);

            if (withPalms && palmRingRadius > 2f)
            {
                for (int i = 0; i < 4; i++)
                {
                    float ang = (i * 90f + 45f) * Mathf.Deg2Rad;
                    Vector3 p = new Vector3(center.x + Mathf.Cos(ang) * palmRingRadius, baseY + 0.65f, center.z + Mathf.Sin(ang) * palmRingRadius);
                    AppendPalmTree(ctx, p, Quaternion.Euler(0f, i * 47f, 0f), height: 7.2f);
                }
            }
        }

        private static void AppendFortalezaSaoMiguel(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // Fortaleza de São Miguel: muralha poligonal ocre + 4 guaritas + pátio interno + mastro (-4.0m foundation)
            ctx.AddBox(c + Vector3.up * ((0.8f - 4.0f) * 0.5f), rot, new Vector3(26f, 4.8f, 26f), ctx.Mats.Sidewalk, "FortalezaTerrace", true);
            ctx.AddBox(c + Vector3.up * ((5.6f - 4.0f) * 0.5f), rot, new Vector3(21f, 9.6f, 21f), ctx.Mats.BuildingWarm, "FortalezaWallCore", true);
            ctx.AddBox(c + Vector3.up * ((6.2f - 4.0f) * 0.5f), rot * Quaternion.Euler(0f, 36f, 0f), new Vector3(22f, 10.2f, 14f), ctx.Mats.BuildingWarm, "FortalezaStarBastion", true);
            ctx.AddBox(c + Vector3.up * 6.0f, rot, new Vector3(21.6f, 0.7f, 21.6f), ctx.Mats.BodyWhite, "FortalezaParapetRim", false);

            // Inner keep & barracks
            ctx.AddBox(c + Vector3.up * 6.8f, rot, new Vector3(11f, 3.6f, 8f), ctx.Mats.BodyWhite, "FortalezaMuseumWing", true);
            ctx.AddBox(c + Vector3.up * 8.9f, rot, new Vector3(11.6f, 0.9f, 8.6f), ctx.Mats.LandmarkTerracotta, "FortalezaWingRoof", false);

            // 4 corner sentry turrets (guaritas)
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 offset = rot * new Vector3(sx * 10.4f, 0f, sz * 10.4f);
                    ctx.AddBox(c + offset + Vector3.up * ((7.6f - 4.0f) * 0.5f), rot, new Vector3(3.4f, 11.6f, 3.4f), ctx.Mats.BodyWhite, "FortalezaGuarita", true);
                    ctx.AddBox(c + offset + Vector3.up * 8.4f, rot, new Vector3(3.8f, 1.5f, 3.8f), ctx.Mats.LandmarkTerracotta, "FortalezaGuaritaCap", false);
                }
            }

            // Flag mast & crimson banner
            Vector3 mastPos = c + rot * new Vector3(0f, 0f, -6f);
            ctx.AddBox(mastPos + Vector3.up * 13.5f, rot, new Vector3(0.28f, 12f, 0.28f), ctx.Mats.PoleMetal, "FortalezaMast", false);
            ctx.AddBox(mastPos + rot * new Vector3(1.6f, 18.2f, 0f), rot, new Vector3(3.0f, 1.6f, 0.14f), ctx.Mats.LandmarkTerracotta, "FortalezaFlag", false);
        }

        private static void AppendBancoNacionalDeAngola(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // BNA na Marginal: pódio travertino + corpo horizontal salmão/terracota + colunata branca + telhado escuro + cúpula (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.6f - 4.0f) * 0.5f), rot, new Vector3(27f, 4.6f, 17f), ctx.Mats.Sidewalk, "BnaPodium", true);
            ctx.AddBox(c + Vector3.up * ((10.5f - 4.0f) * 0.5f), rot, new Vector3(24.5f, 14.5f, 12.5f), ctx.Mats.LandmarkTerracotta, "BnaPalaceBody", true);
            ctx.AddBox(c + Vector3.up * 5.2f, rot, new Vector3(18.5f, 1.4f, 13.0f), ctx.Mats.BodyWhite, "BnaEntablature", false);

            // Classical front & back colonnade pillars
            for (int p = -3; p <= 3; p++)
            {
                Vector3 colPos = c + rot * new Vector3(p * 2.8f, 5.2f, 6.9f);
                ctx.AddBox(colPos, rot, new Vector3(0.75f, 9.2f, 0.75f), ctx.Mats.BodyWhite, "BnaColonnade", true);
            }
            // Central entrance portico & triangular pediment step
            ctx.AddBox(c + rot * new Vector3(0f, 9.9f, 7.0f), rot, new Vector3(8.8f, 1.0f, 1.8f), ctx.Mats.BodyWhite, "BnaPorticoBeam", false);
            ctx.AddBox(c + rot * new Vector3(0f, 10.9f, 7.0f), rot, new Vector3(5.6f, 1.1f, 1.6f), ctx.Mats.BodyWhite, "BnaPediment", false);

            // Dark slate hipped roof + white central cupola
            ctx.AddBox(c + Vector3.up * 11.4f, rot, new Vector3(25.4f, 1.8f, 13.4f), ctx.Mats.DarkTrim, "BnaDarkRoof", false);
            ctx.AddBox(c + Vector3.up * 12.8f, rot, new Vector3(19.0f, 1.2f, 8.6f), ctx.Mats.DarkTrim, "BnaRoofRidge", false);
            ctx.AddBox(c + Vector3.up * 14.8f, rot, new Vector3(4.8f, 3.2f, 4.8f), ctx.Mats.BodyWhite, "BnaCupola", false);
            ctx.AddBox(c + Vector3.up * 17.0f, rot, new Vector3(2.4f, 1.4f, 2.4f), ctx.Mats.DarkTrim, "BnaCupolaLantern", false);
        }

        private static void AppendIgrejaSagradaFamilia(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // Igreja da Sagrada Família: pódio amplo + nave com arco/telhado triangular branco + torre sineira (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.5f - 4.0f) * 0.5f), rot, new Vector3(21f, 4.5f, 26f), ctx.Mats.Sidewalk, "IgrejaPlinth", true);
            ctx.AddBox(c + rot * new Vector3(-2.0f, (8.0f - 4.0f) * 0.5f, 0f), rot, new Vector3(13f, 12.0f, 20f), ctx.Mats.BodyWhite, "IgrejaNave", true);

            // Iconic stepped A-frame triangular arch silhouette
            ctx.AddBox(c + rot * new Vector3(-2.0f, 9.8f, 0f), rot, new Vector3(9.5f, 3.8f, 20.6f), ctx.Mats.BodyWhite, "IgrejaArchTier1", false);
            ctx.AddBox(c + rot * new Vector3(-2.0f, 13.2f, 0f), rot, new Vector3(5.6f, 3.4f, 20.8f), ctx.Mats.LandmarkTerracotta, "IgrejaArchTier2", false);
            ctx.AddBox(c + rot * new Vector3(-2.0f, 16.0f, 0f), rot, new Vector3(2.2f, 2.4f, 21.0f), ctx.Mats.BodyWhite, "IgrejaArchCrest", false);
            ctx.AddBox(c + rot * new Vector3(-2.0f, 5.4f, 10.2f), rot, new Vector3(5.2f, 8.6f, 0.6f), ctx.Mats.GlassBlue ?? ctx.Mats.CandongueiroBlue, "IgrejaPortalGlass", false);

            // Detached tall bell tower (torre sineira) + belfry + cross
            Vector3 towerPos = c + rot * new Vector3(7.4f, 0f, 6.2f);
            ctx.AddBox(towerPos + Vector3.up * ((22.0f - 4.0f) * 0.5f), rot, new Vector3(3.8f, 26.0f, 3.8f), ctx.Mats.BodyWhite, "IgrejaBellTower", true);
            ctx.AddBox(towerPos + Vector3.up * 19.8f, rot, new Vector3(4.1f, 2.8f, 4.1f), ctx.Mats.PoleMetal, "IgrejaBelfryLouvers", false);
            ctx.AddBox(towerPos + Vector3.up * 24.4f, rot, new Vector3(0.45f, 4.6f, 0.45f), ctx.Mats.FoliageGold, "IgrejaCrossVert", false);
            ctx.AddBox(towerPos + Vector3.up * 25.4f, rot, new Vector3(2.4f, 0.45f, 0.45f), ctx.Mats.FoliageGold, "IgrejaCrossArm", false);
        }

        private static void AppendAssembleiaNacional(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // Assembleia Nacional na Cidade Alta: pódio amplo + alas neoclássicas bege + tambor e cúpula central (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.8f - 4.0f) * 0.5f), rot, new Vector3(29f, 4.8f, 21f), ctx.Mats.Sidewalk, "AssembleiaPodium", true);
            ctx.AddBox(c + Vector3.up * ((8.5f - 4.0f) * 0.5f), rot, new Vector3(25.5f, 12.5f, 15.5f), ctx.Mats.BuildingWarm, "AssembleiaBody", true, mapWallFacade: true, visibleBaseWorldY: c.y);
            ctx.AddBox(c + Vector3.up * 9.0f, rot, new Vector3(26.4f, 0.9f, 16.4f), ctx.Mats.BodyWhite, "AssembleiaCornice", false);

            // Neoclassical colonnade piers along front facade
            for (int p = -4; p <= 4; p++)
            {
                Vector3 pier = c + rot * new Vector3(p * 2.6f, 4.6f, 8.1f);
                ctx.AddBox(pier, rot, new Vector3(0.7f, 8.2f, 0.9f), ctx.Mats.BodyWhite, "AssembleiaPier", false);
            }

            // Central stepped rotunda drum & dome
            ctx.AddBox(c + Vector3.up * 11.4f, rot, new Vector3(11.5f, 4.2f, 11.5f), ctx.Mats.BodyWhite, "AssembleiaDrum", true);
            ctx.AddBox(c + Vector3.up * 11.6f, rot, new Vector3(11.8f, 1.5f, 11.8f), ctx.Mats.GlassBlue ?? ctx.Mats.PoleMetal, "AssembleiaDrumWindows", false);
            ctx.AddBox(c + Vector3.up * 14.8f, rot, new Vector3(9.4f, 2.8f, 9.4f), ctx.Mats.BodyWhite, "AssembleiaDomeLower", false);
            ctx.AddBox(c + Vector3.up * 17.0f, rot, new Vector3(6.2f, 2.0f, 6.2f), ctx.Mats.BodyWhite, "AssembleiaDomeUpper", false);
            ctx.AddBox(c + Vector3.up * 19.1f, rot, new Vector3(2.2f, 2.4f, 2.2f), ctx.Mats.FoliageGold, "AssembleiaLantern", false);
        }

        private static void AppendTorreVidroBaia(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            AppendGlassTowerPair(ctx, c, rot, primaryHeight: 34f, secondaryHeight: 24f, prefix: "BaiaTower");
        }

        private static void AppendTorreVidroKinaxixe(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            AppendGlassTowerPair(ctx, c, rot, primaryHeight: 29f, secondaryHeight: 20f, prefix: "KinaxixeTower");
        }

        private static void AppendGlassTowerPair(SceneryBatchContext ctx, Vector3 c, Quaternion rot, float primaryHeight, float secondaryHeight, string prefix)
        {
            // Torres de Vidro da Baía / Kinaxixe: pódio de betão + torres envidraçadas azuladas + frisos metálicos (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.5f - 4.0f) * 0.5f), rot, new Vector3(21f, 4.5f, 21f), ctx.Mats.Sidewalk, $"{prefix}Plaza", true);
            ctx.AddBox(c + Vector3.up * ((6.5f - 4.0f) * 0.5f), rot, new Vector3(18f, 10.5f, 18f), ctx.Mats.BuildingConcrete, $"{prefix}Podium", true, mapWallFacade: true, visibleBaseWorldY: c.y);

            Vector3 mainOffset = rot * new Vector3(-3.0f, 0f, 0f);
            Material glass = ctx.Mats.GlassBlue ?? ctx.Mats.CandongueiroBlue;
            ctx.AddBox(c + mainOffset + Vector3.up * ((primaryHeight - 4.0f) * 0.5f), rot, new Vector3(10.5f, primaryHeight + 4.0f, 10.5f), glass, $"{prefix}MainGlass", true);
            for (float h = 11f; h < primaryHeight - 2f; h += 5.5f)
            {
                ctx.AddBox(c + mainOffset + Vector3.up * h, rot, new Vector3(10.9f, 0.55f, 10.9f), ctx.Mats.PoleMetal, $"{prefix}Spandrel", false);
            }
            ctx.AddBox(c + mainOffset + Vector3.up * (primaryHeight + 1.1f), rot, new Vector3(8.2f, 2.2f, 8.2f), ctx.Mats.PoleMetal, $"{prefix}Crown", false);

            Vector3 wingOffset = rot * new Vector3(4.8f, 0f, -2.5f);
            ctx.AddBox(c + wingOffset + Vector3.up * ((secondaryHeight - 4.0f) * 0.5f), rot, new Vector3(8.4f, secondaryHeight + 4.0f, 8.4f), glass, $"{prefix}WingGlass", true);
            ctx.AddBox(c + wingOffset + Vector3.up * (secondaryHeight + 0.8f), rot, new Vector3(8.8f, 0.8f, 8.8f), ctx.Mats.PoleMetal, $"{prefix}WingCrown", false);
        }

        private static void AppendMercadoSaoPauloHall(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // Mercado de São Paulo: corpo comercial + estrutura metálica coberta azul/branca (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.5f - 4.0f) * 0.5f), rot, new Vector3(21f, 4.5f, 17f), ctx.Mats.Sidewalk, "MercadoApron", true);
            ctx.AddBox(c + Vector3.up * ((7.0f - 4.0f) * 0.5f), rot, new Vector3(18f, 11.0f, 14f), ctx.Mats.BuildingWarm, "MercadoHall", true, mapWallFacade: true, visibleBaseWorldY: c.y);
            ctx.AddBox(c + Vector3.up * 7.4f, rot, new Vector3(19.6f, 0.9f, 15.6f), ctx.Mats.CandongueiroBlue, "MercadoRoof", false);
            ctx.AddBox(c + Vector3.up * 8.6f, rot, new Vector3(13.5f, 1.4f, 7.6f), ctx.Mats.BodyWhite, "MercadoClerestory", false);
        }

        private static void AppendCongolensesTerminalHall(SceneryBatchContext ctx, Vector3 c, Quaternion rot)
        {
            // Terminal / Mercado dos Congolenses: cobertura metálica aberta + hall comercial (-4.0m)
            ctx.AddBox(c + Vector3.up * ((0.5f - 4.0f) * 0.5f), rot, new Vector3(21f, 4.5f, 17f), ctx.Mats.Sidewalk, "CongolensesApron", true);
            ctx.AddBox(c + Vector3.up * ((6.5f - 4.0f) * 0.5f), rot, new Vector3(17f, 10.5f, 13f), ctx.Mats.BuildingConcrete, "CongolensesHall", true, mapWallFacade: true, visibleBaseWorldY: c.y);
            ctx.AddBox(c + Vector3.up * 7.0f, rot, new Vector3(19.2f, 0.6f, 15.2f), ctx.Mats.PoleMetal, "CongolensesTruss", false);
            ctx.AddBox(c + Vector3.up * 7.6f, rot, new Vector3(19.6f, 0.7f, 15.6f), ctx.Mats.CandongueiroBlue, "CongolensesCanopy", false);
            ctx.AddBox(c + Vector3.up * 8.4f, rot, new Vector3(14f, 0.9f, 10f), ctx.Mats.BodyWhite, "CongolensesRidge", false);
        }

        private static void BuildStreetscapeFurnishingsAndMarginal(
            SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<(Vector2 center, float radius)> reservedAreas)
        {
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.IsBridge || road.IsTunnel || road.IsRoundabout) continue;
                if (road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TertiaryUnclassified) continue;

                bool isTrunkPrimary = road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TrunkPrimary;
                float spacing = isTrunkPrimary ? 21f : 32f;
                float offsetDist = road.WidthMeters * 0.5f + 1.25f;

                Vector3[] pts = road.Points;
                float accum = spacing * 0.65f;
                int propIdx = 0;

                for (int i = 0; i < pts.Length - 1; i++)
                {
                    if (road.StructureOffsets != null &&
                        (Mathf.Abs(road.StructureOffsets[i]) > 0.35f || Mathf.Abs(road.StructureOffsets[i + 1]) > 0.35f))
                    {
                        continue;
                    }

                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    Vector3 seg = b - a;
                    seg.y = 0f;
                    float segLen = seg.magnitude;
                    if (segLen < 1f) continue;

                    Vector3 fwd = seg / segLen;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                    float cursor = 0f;
                    while (cursor + (spacing - accum) <= segLen)
                    {
                        cursor += spacing - accum;
                        accum = 0f;
                        propIdx++;

                        Vector3 roadPt = Vector3.Lerp(a, b, cursor / segLen);
                        Quaternion lookForward = Quaternion.LookRotation(fwd, Vector3.up);
                        Quaternion slopeForward = LuandaGeoJsonRoadImporter.ComputeSlopeAlignedRotation((b - a).normalized);

                        for (int side = -1; side <= 1; side += 2)
                        {
                            if (!isTrunkPrimary && ((propIdx + (side > 0 ? 1 : 0)) % 2 != 0))
                            {
                                continue;
                            }

                            Vector3 outNormal = right * side;
                            Vector3 cand = roadPt + outNormal * offsetDist;
                            cand.y = ctx.SampleTerrainY(cand.x, cand.z);

                            if (!ctx.Coast.IsFootprintOnDryGround(cand.x, cand.z, 0.8f)) continue;
                            if (IsInsideReservedArea(cand.x, cand.z, 4.5f, reservedAreas)) continue;

                            float clearance = ctx.SpatialIndex.ComputeNearestEdgeClearance(cand.x, cand.z);
                            if (clearance < 0.90f) continue;

                            Vector3 seaProbeNear = cand + outNormal * 20f;
                            Vector3 seaProbeCoastal = cand + outNormal * 34f;
                            bool isOceanFacingSide = ctx.Coast.IsPointInBayWater(seaProbeNear.x, seaProbeNear.z, inwardLandMarginMeters: 2f)
                                || ctx.Coast.IsPointInBayWater(seaProbeCoastal.x, seaProbeCoastal.z, inwardLandMarginMeters: 0f);
                            Quaternion inwardRot = Quaternion.LookRotation(-outNormal, Vector3.up);

                            if (isOceanFacingSide && clearance >= 1.15f)
                            {
                                Vector3 promCenter = roadPt + outNormal * (road.WidthMeters * 0.5f + 2.1f);
                                Vector3 pAhead = promCenter + fwd * 6.5f;
                                Vector3 pBehind = promCenter - fwd * 6.5f;
                                Vector3 seawallCenter = promCenter + outNormal * 1.55f;
                                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(promCenter.x, promCenter.z) >= 1.25f &&
                                    ctx.SpatialIndex.ComputeNearestEdgeClearance(seawallCenter.x, seawallCenter.z) >= 1.50f &&
                                    ctx.SpatialIndex.ComputeNearestEdgeClearance(pAhead.x, pAhead.z) >= 0.95f &&
                                    ctx.SpatialIndex.ComputeNearestEdgeClearance(pBehind.x, pBehind.z) >= 0.95f)
                                {
                                    float promY = roadPt.y;
                                    ctx.AddBox(new Vector3(promCenter.x, promY - 0.72f, promCenter.z), slopeForward, new Vector3(3.4f, 1.56f, 14.5f), ctx.Mats.Sidewalk, "MarginalPromenade", false);
                                    ctx.AddBox(new Vector3(seawallCenter.x, promY - 0.55f, seawallCenter.z), slopeForward, new Vector3(0.42f, 1.95f, 14.5f), ctx.Mats.Curb, "MarginalSeawall", true);
                                    AppendPalmTree(ctx, new Vector3(promCenter.x + fwd.x * 4.5f + outNormal.x * 0.45f, promY + 0.05f, promCenter.z + fwd.z * 4.5f + outNormal.z * 0.45f), lookForward, height: 7.6f + ((propIdx + r) % 3) * 0.9f);
                                    ctx.PropCount++;
                                }
                            }

                            if (propIdx % 2 == 0)
                            {
                                AppendStreetLamp(ctx, cand, inwardRot, height: isTrunkPrimary ? 6.2f : 5.4f);
                                ctx.PropCount++;
                            }
                            else if (!isOceanFacingSide && clearance >= 1.35f)
                            {
                                Vector3 treePos = roadPt + outNormal * (offsetDist + 0.55f);
                                treePos.y = ctx.SampleTerrainY(treePos.x, treePos.z);
                                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(treePos.x, treePos.z) >= 1.4f
                                    && ctx.Coast.IsFootprintOnDryGround(treePos.x, treePos.z, 1.5f))
                                {
                                    AppendAcaciaTree(ctx, treePos, lookForward, goldenBloom: ((propIdx + r) % 5 == 0), scale: isTrunkPrimary ? 1.0f : 0.88f);
                                    ctx.PropCount++;
                                }
                            }
                        }
                    }

                    accum += segLen - cursor;
                }
            }
        }

        private static void AppendStreetLamp(SceneryBatchContext ctx, Vector3 basePos, Quaternion inwardRot, float height)
        {
            Vector3 inward = inwardRot * Vector3.forward;
            ctx.AddBox(basePos + Vector3.up * 0.25f, inwardRot, new Vector3(0.32f, 0.5f, 0.32f), ctx.Mats.Curb, "LampBase", false);
            ctx.AddBox(basePos + Vector3.up * (height * 0.5f), inwardRot, new Vector3(0.16f, height, 0.16f), ctx.Mats.PoleMetal, "LampPole", false);
            ctx.AddBox(basePos + Vector3.up * (height - 0.12f) + inward * 0.65f, inwardRot, new Vector3(0.12f, 0.12f, 1.35f), ctx.Mats.PoleMetal, "LampArm", false);
            ctx.AddBox(basePos + Vector3.up * (height - 0.22f) + inward * 1.18f, inwardRot, new Vector3(0.34f, 0.10f, 0.54f), ctx.Mats.LampGlow, "LampHead", false);
        }

        private static void AppendPalmTree(SceneryBatchContext ctx, Vector3 basePos, Quaternion yawRot, float height)
        {
            ctx.AddBox(basePos + Vector3.up * (height * 0.5f), yawRot, new Vector3(0.36f, height, 0.36f), ctx.Mats.TreeTrunk, "PalmTrunk", false);
            Vector3 crownPos = basePos + Vector3.up * height;

            for (int i = 0; i < 3; i++)
            {
                Quaternion frondRot = yawRot * Quaternion.Euler(14f, i * 60f, 0f);
                ctx.AddBox(crownPos + Vector3.up * 0.1f, frondRot, new Vector3(0.75f, 0.22f, 3.8f), ctx.Mats.FoliageGreen, "PalmFronds", false);
            }
            ctx.AddBox(crownPos + Vector3.up * 0.5f, yawRot * Quaternion.Euler(0f, 30f, 0f), new Vector3(1.5f, 0.55f, 1.5f), ctx.Mats.FoliageGreen, "PalmCrown", false);
        }

        private static void AppendAcaciaTree(SceneryBatchContext ctx, Vector3 basePos, Quaternion yawRot, bool goldenBloom, float scale)
        {
            float trunkH = 2.8f * scale;
            ctx.AddBox(basePos + Vector3.up * (trunkH * 0.5f), yawRot, new Vector3(0.38f * scale, trunkH, 0.38f * scale), ctx.Mats.TreeTrunk, "AcaciaTrunk", false);

            Material canopyMat = goldenBloom ? ctx.Mats.FoliageGold : ctx.Mats.FoliageGreen;
            ctx.AddBox(basePos + Vector3.up * (trunkH + 0.75f * scale), yawRot, new Vector3(3.6f * scale, 1.35f * scale, 3.6f * scale), canopyMat, "AcaciaCanopy", false);
            ctx.AddBox(basePos + Vector3.up * (trunkH + 1.45f * scale), yawRot * Quaternion.Euler(0f, 45f, 0f), new Vector3(2.4f * scale, 0.85f * scale, 2.4f * scale), canopyMat, "AcaciaCrownTop", false);
        }

        private static void BuildSteppedCityBlockout(
            SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            Bounds mapBounds,
            List<(Vector2 center, float radius)> reservedAreas,
            List<LuandaBuildingsGeoJsonBuilder.OccupiedFootprintBounds> occupiedGeoFootprints)
        {
            const float cellSize = 15f;
            float minX = mapBounds.min.x - 30f;
            float minZ = mapBounds.min.z - 30f;
            int cols = Mathf.Clamp(Mathf.CeilToInt((mapBounds.size.x + 60f) / cellSize), 1, 512);
            int rows = Mathf.Clamp(Mathf.CeilToInt((mapBounds.size.z + 60f) / cellSize), 1, 512);

            bool[] roadBlocked = new bool[cols * rows];
            bool[] urbanCorridorNear = new bool[cols * rows];

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                float mainAvenueMargin = road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TrunkPrimary ? 2.5f : 0f;
                float clearRadius = road.WidthMeters * 0.5f + 7.5f + mainAvenueMargin;
                float corridorOuterRadius = road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TrunkPrimary ? 48f : 32f;

                Vector3[] pts = road.Points;
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / (cellSize * 0.5f)));

                    for (int s = 0; s <= steps; s++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, s / (float)steps);
                        LuandaGeoJsonRoadImporter.MarkGridDisc(roadBlocked, cols, rows, minX, minZ, cellSize, p.x, p.z, clearRadius);
                        LuandaGeoJsonRoadImporter.MarkGridDisc(urbanCorridorNear, cols, rows, minX, minZ, cellSize, p.x, p.z, corridorOuterRadius);
                    }
                }
            }

            // Stamp every real GeoJSON building/plaza/park footprint (+6m margin) onto the occupancy grid
            if (occupiedGeoFootprints != null)
            {
                for (int f = 0; f < occupiedGeoFootprints.Count; f++)
                {
                    Rect box = occupiedGeoFootprints[f].ExpandedAabb;
                    int gx0 = Mathf.Clamp(Mathf.FloorToInt((box.xMin - minX) / cellSize), 0, cols - 1);
                    int gx1 = Mathf.Clamp(Mathf.FloorToInt((box.xMax - minX) / cellSize), 0, cols - 1);
                    int gz0 = Mathf.Clamp(Mathf.FloorToInt((box.yMin - minZ) / cellSize), 0, rows - 1);
                    int gz1 = Mathf.Clamp(Mathf.FloorToInt((box.yMax - minZ) / cellSize), 0, rows - 1);
                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        for (int gx = gx0; gx <= gx1; gx++)
                        {
                            roadBlocked[gz * cols + gx] = true;
                        }
                    }
                }
            }

            for (int gx = 1; gx < cols - 1; gx++)
            {
                for (int gz = 1; gz < rows - 1; gz++)
                {
                    int idx = gz * cols + gx;
                    if (roadBlocked[idx] || !urbanCorridorNear[idx]) continue;

                    int hash = Mathf.Abs(gx * 73856093 ^ gz * 19349663);
                    if (hash % 100 >= 42) continue;

                    float cx = minX + (gx + 0.5f) * cellSize;
                    float cz = minZ + (gz + 0.5f) * cellSize;
                    float widthX = 7.5f + (hash % 5);
                    float widthZ = 7.5f + ((hash / 7) % 5);
                    float halfExtent = 0.5f * Mathf.Sqrt(widthX * widthX + widthZ * widthZ);

                    if (!ctx.Coast.IsFootprintOnDryGround(cx, cz, halfExtent: Mathf.Max(8f, halfExtent))) continue;
                    if (IsInsideReservedArea(cx, cz, halfExtent + 2.0f, reservedAreas)) continue;
                    if (IsInsideExpandedGeoFootprints(cx, cz, halfExtent, occupiedGeoFootprints)) continue;

                    // Orient every neighborhood infill house along the nearest street tangent
                    Quaternion boxRot = ctx.SpatialIndex.TryGetNearestRoadTangent(cx, cz, out Vector2 tangentXZ)
                        ? Quaternion.LookRotation(new Vector3(tangentXZ.x, 0f, tangentXZ.y), Vector3.up)
                        : Quaternion.identity;

                    if (!ctx.SpatialIndex.IsOrientedFootprintClear(
                        cx, cz, boxRot, widthX, widthZ,
                        requiredMarginMeters: 2.5f, out _, out _, extraMainAvenueMargin: 1.0f))
                    {
                        continue;
                    }

                    // Keep generic infill strictly low-rise so real GeoJSON towers and landmarks dominate the skyline:
                    // 4-7m along Ilha de Luanda beachfront; 5-11m across outer bairros.
                    bool onIlhaDeLuanda = LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(cx, cz) < 12f;
                    float height = onIlhaDeLuanda
                        ? 4.0f + ((hash % 31) * 0.1f)
                        : 5.0f + ((hash % 61) * 0.1f);

                    bool useWarm = (hash % 2) == 0;
                    Material mat = useWarm ? ctx.Mats.BuildingWarm : ctx.Mats.BuildingConcrete;
                    string prefix = useWarm ? "Blockout_Warm" : "Blockout_Concrete";

                    // Anchor building to real terrain elevation and extend foundation -3.0m below ground on hills
                    float baseY = ctx.SampleTerrainY(cx, cz);
                    const float foundationDepth = 3.0f;
                    ctx.PlacedFootprints.Add((new Vector2(cx, cz), boxRot, widthX, widthZ));
                    ctx.AddBox(
                        new Vector3(cx, baseY + (height - foundationDepth) * 0.5f, cz),
                        boxRot,
                        new Vector3(widthX, height + foundationDepth, widthZ),
                        mat,
                        prefix,
                        withCollider: true,
                        mapWallFacade: true,
                        visibleBaseWorldY: baseY);

                    ctx.BuildingAndLandmarkCount++;
                }
            }
        }

        private static bool IsInsideExpandedGeoFootprints(
            float cx,
            float cz,
            float halfExtent,
            List<LuandaBuildingsGeoJsonBuilder.OccupiedFootprintBounds> footprints)
        {
            if (footprints == null || footprints.Count == 0) return false;
            for (int i = 0; i < footprints.Count; i++)
            {
                Rect r = footprints[i].ExpandedAabb;
                if (cx + halfExtent >= r.xMin && cx - halfExtent <= r.xMax &&
                    cz + halfExtent >= r.yMin && cz - halfExtent <= r.yMax)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsInsideReservedArea(float x, float z, float clearance, List<(Vector2 center, float radius)> reservedAreas)
        {
            for (int i = 0; i < reservedAreas.Count; i++)
            {
                float r = reservedAreas[i].radius + clearance;
                float dx = x - reservedAreas[i].center.x;
                float dz = z - reservedAreas[i].center.y;
                if (dx * dx + dz * dz <= r * r)
                {
                    return true;
                }
            }
            return false;
        }

        private static Mesh CreateOrientedBoxMesh(
            Vector3 center,
            Quaternion rotation,
            Vector3 size,
            bool mapWallFacade = false,
            float visibleBaseWorldY = 0f)
        {
            Mesh mesh = LuandaGeoJsonRoadImporter.CreateTranslatedBoxMesh(Vector3.zero, size);
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            Vector2[] uvs = mesh.uv;

            if (mapWallFacade && uvs.Length == 24)
            {
                float uTilesX = Mathf.Max(0.25f, Mathf.Round(size.x / 3.0f) * 0.25f);
                float uTilesZ = Mathf.Max(0.25f, Mathf.Round(size.z / 3.0f) * 0.25f);
                float worldBotY = center.y - size.y * 0.5f;
                float worldTopY = center.y + size.y * 0.5f;
                float vBot = Mathf.Max(0f, (worldBotY - visibleBaseWorldY) / 14.0f);
                float vTop = Mathf.Max(vBot + 0.25f, (worldTopY - visibleBaseWorldY) / 14.0f);

                // +Y and -Y faces: clean concrete flat roof slab band [0.93..0.98]
                for (int i = 0; i < 8; i++)
                {
                    float rx = i % 4 == 0 || i % 4 == 3 ? 0.1f : 0.9f;
                    float ry = i % 4 < 2 ? 0.93f : 0.98f;
                    uvs[i] = new Vector2(rx, ry);
                }

                // +Z and -Z wall faces (indices 8..15)
                for (int f = 2; f <= 3; f++)
                {
                    int b = f * 4;
                    uvs[b]     = new Vector2(0f, vBot);
                    uvs[b + 1] = new Vector2(uTilesX, vBot);
                    uvs[b + 2] = new Vector2(uTilesX, vTop);
                    uvs[b + 3] = new Vector2(0f, vTop);
                }

                // +X and -X wall faces (indices 16..23)
                for (int f = 4; f <= 5; f++)
                {
                    int b = f * 4;
                    uvs[b]     = new Vector2(0f, vBot);
                    uvs[b + 1] = new Vector2(uTilesZ, vBot);
                    uvs[b + 2] = new Vector2(uTilesZ, vTop);
                    uvs[b + 3] = new Vector2(0f, vTop);
                }

                mesh.uv = uvs;
            }

            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = center + (rotation * verts[i]);
                norms[i] = rotation * norms[i];
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
