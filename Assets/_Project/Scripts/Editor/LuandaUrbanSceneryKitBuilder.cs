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

            public RoadSegmentEntry(Vector3 a, Vector3 b, float halfWidth)
            {
                A = new Vector2(a.x, a.z);
                B = new Vector2(b.x, b.z);
                HalfWidth = halfWidth;
            }
        }

        private sealed class RoadSpatialIndex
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
                    Vector3[] pts = road.Points;
                    for (int i = 0; i < pts.Length - 1; i++)
                    {
                        AddSegment(pts[i], pts[i + 1], halfW);
                    }
                }

                if (ghostRoads != null)
                {
                    for (int g = 0; g < ghostRoads.Count; g++)
                    {
                        AddSegment(ghostRoads[g].Start, ghostRoads[g].End, ghostRoads[g].WidthMeters * 0.5f);
                    }
                }
            }

            private void AddSegment(Vector3 a, Vector3 b, float halfW)
            {
                int segIndex = _segments.Count;
                var seg = new RoadSegmentEntry(a, b, halfW);
                _segments.Add(seg);

                float pad = halfW + 2f;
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

            public float ComputeNearestEdgeClearance(float x, float z)
            {
                int bx = Mathf.FloorToInt(x / SpatialBucketSize);
                int bz = Mathf.FloorToInt(z / SpatialBucketSize);
                var p = new Vector2(x, z);
                float minClearance = float.MaxValue;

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
                            float distToCenterline = DistancePointToSegment2D(p, seg.A, seg.B);
                            float clearance = distToCenterline - seg.HalfWidth;
                            if (clearance < minClearance)
                            {
                                minClearance = clearance;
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

            private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 ab = b - a;
                float lenSq = ab.sqrMagnitude;
                if (lenSq <= 0.0001f)
                {
                    return Vector2.Distance(p, a);
                }

                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
                Vector2 proj = a + ab * t;
                return Vector2.Distance(p, proj);
            }
        }

        private sealed class SceneryBatchContext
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

            public void AddBox(Vector3 center, Quaternion rotation, Vector3 size, Material mat, string prefix, bool withCollider)
            {
                Mesh box = CreateOrientedBoxMesh(center, rotation, size);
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
            Func<float, float, float> sampleTerrainWorldY = null)
        {
            var blockoutRoot = new GameObject("Luanda_UrbanBlockout");
            blockoutRoot.isStatic = true;

            var coast = LuandaGeoJsonRoadImporter.BuildCoastalEnvelope(roads, mapBounds);
            var spatialIndex = new RoadSpatialIndex(roads, ghostRoads);
            var ctx = new SceneryBatchContext(blockoutRoot.transform, mats, coast, spatialIndex, sampleTerrainWorldY)
            {
                MeshChunkCount = meshChunkCount
            };

            var reservedAreas = new List<(Vector2 center, float radius)>(32)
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

            // 2. Iconic Luanda Landmarks (Largo 1º de Maio, Largo Lumeji, Mutamba/Baixa, Kinaxixe, São Paulo/Congolenses)
            BuildLuandaLandmarks(ctx, roads, reservedAreas);

            // 3. Street Lamps, Tropical Acacia Trees, and Marginal Waterfront Palm Promenade
            BuildStreetscapeFurnishingsAndMarginal(ctx, roads, reservedAreas);

            // 4. Stepped Urban City Blockout respecting all roads, landmarks, stops, and Luanda Bay coastline
            BuildSteppedCityBlockout(ctx, roads, mapBounds, reservedAreas);

            ctx.FlushAll();
            meshChunkCount = ctx.MeshChunkCount;

            Debug.Log($"[Quadradinho] Kit Modular Urbano gerado: {ctx.BuildingAndLandmarkCount} edifícios/marcos, {ctx.PropCount} elementos urbanos (candeeiros/árvores/paragens), {ctx.MeshChunkCount} chunks totais.");
            return ctx.BuildingAndLandmarkCount;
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
                    ctx.SpatialIndex.ComputeNearestEdgeClearance(bayCenter.x, bayCenter.z) < 0.7f)
                {
                    continue;
                }

                float roadY = snap.SurfaceY;

                // A. Concrete waiting platform & road-side curb anchored on road Y with grounded skirt
                ctx.AddBox(
                    new Vector3(bayCenter.x, roadY - 0.72f, bayCenter.z),
                    rot,
                    new Vector3(3.6f, 1.60f, 12.2f),
                    ctx.Mats.Sidewalk,
                    "StopPlatform",
                    withCollider: false);

                Vector3 roadEdgePt = snap.Point + outDir * (snap.RoadHalfWidth + 0.9f);
                ctx.AddBox(
                    new Vector3(roadEdgePt.x, roadY - 0.70f, roadEdgePt.z),
                    rot,
                    new Vector3(0.32f, 1.60f, 12.2f),
                    ctx.Mats.Curb,
                    "StopCurb",
                    withCollider: false);

                float shelfTopY = roadY + 0.08f;
                Vector3 shelterOrigin = new Vector3(bayCenter.x, shelfTopY, bayCenter.z) + outDir * 0.45f;

                // B. Blue & White Candongueiro Shelter Canopy, Pillars & Glowing Destination Strip
                Vector3 pillarFront = shelterOrigin + fwd * 3.8f + outDir * 0.55f;
                Vector3 pillarBack = shelterOrigin - fwd * 3.8f + outDir * 0.55f;
                ctx.AddBox(pillarFront + bayUp * 1.75f, rot, new Vector3(0.28f, 3.5f, 0.28f), ctx.Mats.CandongueiroBlue, "StopShelter", true);
                ctx.AddBox(pillarBack + bayUp * 1.75f, rot, new Vector3(0.28f, 3.5f, 0.28f), ctx.Mats.CandongueiroBlue, "StopShelter", true);

                Vector3 backPanel = shelterOrigin + outDir * 0.65f + bayUp * 1.55f;
                ctx.AddBox(backPanel, rot, new Vector3(0.14f, 2.3f, 7.6f), ctx.Mats.BuildingConcrete, "StopBackPanel", true);

                Vector3 roofPos = shelterOrigin - outDir * 0.15f + bayUp * 3.55f;
                ctx.AddBox(roofPos, rot, new Vector3(2.9f, 0.22f, 8.6f), ctx.Mats.BodyWhite, "StopRoof", false);
                ctx.AddBox(roofPos - outDir * 1.42f + bayUp * 0.02f, rot, new Vector3(0.14f, 0.34f, 8.55f), ctx.Mats.CandongueiroBlue, "StopFascia", false);
                ctx.AddBox(roofPos - outDir * 1.46f + bayUp * 0.02f, rot, new Vector3(0.06f, 0.16f, 6.4f), ctx.Mats.LampGlow, "StopSignGlow", false);

                // C. Benches & Blue/White Route Totem Sign
                Vector3 bench1 = shelterOrigin + fwd * 1.85f + outDir * 0.05f + bayUp * 0.45f;
                Vector3 bench2 = shelterOrigin - fwd * 1.85f + outDir * 0.05f + bayUp * 0.45f;
                ctx.AddBox(bench1, rot, new Vector3(0.55f, 0.12f, 2.3f), ctx.Mats.PoleMetal, "StopBench", true);
                ctx.AddBox(bench2, rot, new Vector3(0.55f, 0.12f, 2.3f), ctx.Mats.PoleMetal, "StopBench", true);

                Vector3 totemPos = new Vector3(bayCenter.x, shelfTopY, bayCenter.z) + fwd * 5.4f - outDir * 0.55f;
                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(totemPos.x, totemPos.z) > 1.0f)
                {
                    ctx.AddBox(totemPos + bayUp * 1.9f, rot, new Vector3(0.18f, 3.8f, 0.18f), ctx.Mats.PoleMetal, "StopTotemPole", true);
                    ctx.AddBox(totemPos + bayUp * 3.35f, rot, new Vector3(0.16f, 0.95f, 0.72f), ctx.Mats.CandongueiroBlue, "StopTotemSign", false);
                    ctx.AddBox(totemPos + bayUp * 2.75f, rot, new Vector3(0.14f, 0.32f, 0.68f), ctx.Mats.BodyWhite, "StopTotemBand", false);
                }

                // D. Hub terminal kiosk at Mutamba & Congolenses with -3m foundation into sloped terrain
                bool isMajorHub = anchors[i].ObjectName.Contains("Mutamba") || anchors[i].ObjectName.Contains("Congolenses");
                if (isMajorHub)
                {
                    Vector3 kioskPos = bayCenter + outDir * 3.8f - flatFwd * 2.2f;
                    if (ctx.SpatialIndex.ComputeNearestEdgeClearance(kioskPos.x, kioskPos.z) > 3.6f
                        && ctx.Coast.IsFootprintOnDryGround(kioskPos.x, kioskPos.z, 3.5f))
                    {
                        float kioskY = ctx.SampleTerrainY(kioskPos.x, kioskPos.z);
                        Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
                        ctx.AddBox(new Vector3(kioskPos.x, kioskY + (3.3f - 3.0f) * 0.5f, kioskPos.z), yawRot, new Vector3(3.4f, 6.3f, 5.2f), ctx.Mats.LandmarkTerracotta, "TerminalKiosk", true);
                        ctx.AddBox(new Vector3(kioskPos.x, kioskY + 3.45f, kioskPos.z), yawRot, new Vector3(4.0f, 0.25f, 5.8f), ctx.Mats.BodyWhite, "TerminalKioskRoof", false);
                        ctx.AddBox(new Vector3(kioskPos.x, kioskY + 2.70f, kioskPos.z) - outDir * 1.72f, yawRot, new Vector3(0.12f, 0.35f, 4.4f), ctx.Mats.CandongueiroBlue, "TerminalKioskStripe", false);
                    }
                }

                // Shade acacia adjacent to stop anchored on real terrain
                Vector3 treePos = bayCenter - flatFwd * 7.2f + outDir * 1.4f;
                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(treePos.x, treePos.z) > 1.8f
                    && ctx.Coast.IsFootprintOnDryGround(treePos.x, treePos.z, 2.5f))
                {
                    float treeY = ctx.SampleTerrainY(treePos.x, treePos.z);
                    AppendAcaciaTree(ctx, new Vector3(treePos.x, treeY, treePos.z), Quaternion.LookRotation(flatFwd, Vector3.up), goldenBloom: (i % 2 == 1), scale: 1.05f);
                }

                ctx.PropCount += 6;
            }
        }

        private static void BuildLuandaLandmarks(
            SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<(Vector2 center, float radius)> reservedAreas)
        {
            // 1. Largo 1º de Maio Roundabout Monument (Independence Plaza / Obelisk)
            if (TryComputeNamedRoundabout(roads, "Largo 1º de Maio", out Vector3 maioCenter, out float maioRadius)
                && maioRadius > 10f)
            {
                maioCenter.y = ctx.SampleTerrainY(maioCenter.x, maioCenter.z);
                reservedAreas.Add((new Vector2(maioCenter.x, maioCenter.z), maioRadius + 3f));
                AppendPlazaMonument(ctx, maioCenter, scale: 1.0f, obeliskHeight: 26f, withPalms: true, palmRingRadius: Mathf.Min(7.5f, maioRadius * 0.48f));
                ctx.BuildingAndLandmarkCount++;
            }

            // 2. Largo Lumeji Roundabout Island (Baixa Central)
            if (TryComputeNamedRoundabout(roads, "Largo Lumeji", out Vector3 lumejiCenter, out float lumejiRadius)
                && lumejiRadius > 5.5f)
            {
                lumejiCenter.y = ctx.SampleTerrainY(lumejiCenter.x, lumejiCenter.z);
                reservedAreas.Add((new Vector2(lumejiCenter.x, lumejiCenter.z), lumejiRadius + 2f));
                AppendPlazaMonument(ctx, lumejiCenter, scale: 0.45f, obeliskHeight: 9.5f, withPalms: false, palmRingRadius: 0f);
                ctx.BuildingAndLandmarkCount++;
            }

            // 3. Civic & Historic Landmarks on verified dry, road-free blocks near Mutamba, Kinaxixe, São Paulo & Congolenses
            TryPlaceCivicComplexNearTarget(ctx, reservedAreas, new Vector2(-42f, 38f), searchRadius: 150f, footprint: 17f, style: 0);   // Mutamba / BNA Colonial Complex
            TryPlaceCivicComplexNearTarget(ctx, reservedAreas, new Vector2(306f, -161f), searchRadius: 150f, footprint: 17f, style: 1); // Kinaxixe Civic Tower
            TryPlaceCivicComplexNearTarget(ctx, reservedAreas, new Vector2(787f, 161f), searchRadius: 160f, footprint: 18f, style: 2);  // Mercado de São Paulo Hall
            TryPlaceCivicComplexNearTarget(ctx, reservedAreas, new Vector2(1459f, -744f), searchRadius: 160f, footprint: 18f, style: 2); // Congolenses Hub Pavilion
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
            float scale,
            float obeliskHeight,
            bool withPalms,
            float palmRingRadius)
        {
            float baseY = center.y;
            float basePlinth = Mathf.Clamp(11.5f * scale, 4.5f, 12.5f);
            ctx.AddBox(new Vector3(center.x, baseY + (0.7f - 3.0f) * 0.5f, center.z), Quaternion.identity, new Vector3(basePlinth, 3.7f, basePlinth), ctx.Mats.Sidewalk, "PlazaPlinth", true);
            ctx.AddBox(new Vector3(center.x, baseY + 0.9f, center.z), Quaternion.Euler(0f, 45f, 0f), new Vector3(basePlinth * 0.78f, 0.5f, basePlinth * 0.78f), ctx.Mats.FoliageGreen, "PlazaLawn", false);

            float pedW = Mathf.Max(2.2f, 4.6f * scale);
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

        private static void TryPlaceCivicComplexNearTarget(
            SceneryBatchContext ctx,
            List<(Vector2 center, float radius)> reservedAreas,
            Vector2 targetXZ,
            float searchRadius,
            float footprint,
            int style)
        {
            float halfFootprint = footprint * 0.5f;
            float minClearance = halfFootprint * 1.45f + 1.5f;
            Vector2 bestPos = Vector2.zero;
            float bestScore = float.MaxValue;

            for (float r = 20f; r <= searchRadius; r += 12f)
            {
                for (int step = 0; step < 16; step++)
                {
                    float ang = step * (Mathf.PI * 2f / 16f);
                    float cx = targetXZ.x + Mathf.Cos(ang) * r;
                    float cz = targetXZ.y + Mathf.Sin(ang) * r;

                    if (!ctx.Coast.IsFootprintOnDryGround(cx, cz, halfFootprint + 3f)) continue;
                    if (IsInsideReservedArea(cx, cz, halfFootprint + 4f, reservedAreas)) continue;

                    float clearance = ctx.SpatialIndex.ComputeNearestEdgeClearance(cx, cz);
                    if (clearance < minClearance || clearance > 48f) continue;

                    if (r < bestScore)
                    {
                        bestScore = r;
                        bestPos = new Vector2(cx, cz);
                    }
                }
                if (bestScore < float.MaxValue) break;
            }

            if (bestScore >= float.MaxValue) return;

            reservedAreas.Add((bestPos, halfFootprint + 8f));
            Vector3 c = new Vector3(bestPos.x, ctx.SampleTerrainY(bestPos.x, bestPos.y), bestPos.y);

            if (style == 0)
            {
                // Colonial Institutional Complex (-3.0m foundation into Luanda hills)
                ctx.AddBox(c + Vector3.up * ((0.3f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint + 3f, 3.3f, footprint + 3f), ctx.Mats.Sidewalk, "CivicPlaza", false);
                ctx.AddBox(c + Vector3.up * ((13f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint, 16f, footprint * 0.72f), ctx.Mats.LandmarkTerracotta, "ColonialBody", true);
                ctx.AddBox(c + Vector3.up * 2.1f, Quaternion.identity, new Vector3(footprint + 0.8f, 4.2f, footprint * 0.78f), ctx.Mats.BodyWhite, "ColonialPortico", false);
                ctx.AddBox(c + Vector3.up * 7.8f, Quaternion.identity, new Vector3(footprint + 0.15f, 1.4f, footprint * 0.74f), ctx.Mats.PoleMetal, "ColonialWindows", false);
                ctx.AddBox(c + Vector3.up * 13.4f, Quaternion.identity, new Vector3(footprint + 1.2f, 0.9f, footprint * 0.78f), ctx.Mats.BodyWhite, "ColonialCornice", false);
                ctx.AddBox(c + Vector3.up * 17.5f, Quaternion.identity, new Vector3(5.6f, 8.2f, 5.6f), ctx.Mats.LandmarkTerracotta, "ColonialTower", true);
                ctx.AddBox(c + Vector3.up * 22.1f, Quaternion.identity, new Vector3(3.4f, 1.4f, 3.4f), ctx.Mats.BodyWhite, "ColonialCupola", false);
            }
            else if (style == 1)
            {
                // Kinaxixe Modernist Civic High-Rise (-3.0m foundation)
                ctx.AddBox(c + Vector3.up * ((0.3f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint + 2.5f, 3.3f, footprint + 2.5f), ctx.Mats.Sidewalk, "CivicPlaza", false);
                ctx.AddBox(c + Vector3.up * ((7f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint, 10f, footprint), ctx.Mats.BuildingConcrete, "ModernPodium", true);
                ctx.AddBox(c + Vector3.up * 17f, Quaternion.identity, new Vector3(footprint * 0.65f, 20f, footprint * 0.65f), ctx.Mats.BuildingWarm, "ModernShaft", true);
                ctx.AddBox(c + Vector3.up * 17f, Quaternion.identity, new Vector3(footprint * 0.68f, 1.4f, footprint * 0.68f), ctx.Mats.PoleMetal, "ModernGlassBand", false);
                ctx.AddBox(c + Vector3.up * 27.6f, Quaternion.identity, new Vector3(footprint * 0.45f, 1.6f, footprint * 0.45f), ctx.Mats.CandongueiroBlue, "ModernCrown", false);
            }
            else
            {
                // Municipal Market Hall (-3.0m foundation)
                ctx.AddBox(c + Vector3.up * ((0.3f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint + 2.5f, 3.3f, footprint + 2.5f), ctx.Mats.Sidewalk, "MarketApron", false);
                ctx.AddBox(c + Vector3.up * ((6.8f - 3.0f) * 0.5f), Quaternion.identity, new Vector3(footprint, 9.8f, footprint * 0.8f), ctx.Mats.LandmarkTerracotta, "MarketHall", true);
                ctx.AddBox(c + Vector3.up * 2.2f, Quaternion.identity, new Vector3(footprint + 0.5f, 1.0f, footprint * 0.84f), ctx.Mats.BodyWhite, "MarketFrieze", false);
                ctx.AddBox(c + Vector3.up * 7.25f, Quaternion.identity, new Vector3(footprint + 1.4f, 1.1f, footprint * 0.88f), ctx.Mats.CandongueiroBlue, "MarketRoof", false);
                ctx.AddBox(c + Vector3.up * 8.4f, Quaternion.identity, new Vector3(footprint * 0.72f, 1.2f, footprint * 0.42f), ctx.Mats.BodyWhite, "MarketClerestory", false);
            }

            ctx.BuildingAndLandmarkCount++;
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

                            Vector3 seaProbe = cand + outNormal * 20f;
                            bool isOceanFacingSide = ctx.Coast.IsPointInBayWater(seaProbe.x, seaProbe.z, inwardLandMarginMeters: 2f);
                            Quaternion inwardRot = Quaternion.LookRotation(-outNormal, Vector3.up);

                            if (isOceanFacingSide && clearance >= 1.15f)
                            {
                                Vector3 promCenter = roadPt + outNormal * (road.WidthMeters * 0.5f + 2.1f);
                                Vector3 pAhead = promCenter + fwd * 6.5f;
                                Vector3 pBehind = promCenter - fwd * 6.5f;
                                if (ctx.SpatialIndex.ComputeNearestEdgeClearance(pAhead.x, pAhead.z) >= 0.95f &&
                                    ctx.SpatialIndex.ComputeNearestEdgeClearance(pBehind.x, pBehind.z) >= 0.95f)
                                {
                                    float promY = roadPt.y;
                                    ctx.AddBox(new Vector3(promCenter.x, promY - 0.72f, promCenter.z), slopeForward, new Vector3(3.4f, 1.56f, 14.5f), ctx.Mats.Sidewalk, "MarginalPromenade", false);
                                    Vector3 seawallCenter = promCenter + outNormal * 1.55f;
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
            List<(Vector2 center, float radius)> reservedAreas)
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
                float clearRadius = road.WidthMeters * 0.5f + 7.5f;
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
                    if (!ctx.Coast.IsFootprintOnDryGround(cx, cz, halfExtent: 8f)) continue;
                    if (IsInsideReservedArea(cx, cz, 8.5f, reservedAreas)) continue;
                    if (ctx.SpatialIndex.ComputeNearestEdgeClearance(cx, cz) < 8.5f) continue;

                    float distFromMutamba = Mathf.Sqrt(cx * cx + cz * cz);
                    bool isDowntownTower = distFromMutamba < 260f && (hash % 5 == 0);
                    float widthX = 7.5f + (hash % 5);
                    float widthZ = 7.5f + ((hash / 7) % 5);
                    float height = isDowntownTower
                        ? 18f + (hash % 18)
                        : 5.5f + (hash % 10);

                    bool useWarm = (hash % 2) == 0;
                    Material mat = useWarm ? ctx.Mats.BuildingWarm : ctx.Mats.BuildingConcrete;
                    string prefix = useWarm ? "Blockout_Warm" : "Blockout_Concrete";

                    // Anchor building to real terrain elevation and extend foundation -3.0m below ground on hills
                    float baseY = ctx.SampleTerrainY(cx, cz);
                    const float foundationDepth = 3.0f;
                    ctx.AddBox(
                        new Vector3(cx, baseY + (height - foundationDepth) * 0.5f, cz),
                        Quaternion.identity,
                        new Vector3(widthX, height + foundationDepth, widthZ),
                        mat,
                        prefix,
                        true);

                    if (isDowntownTower)
                    {
                        float crownH = 2.6f + (hash % 3);
                        ctx.AddBox(
                            new Vector3(cx, baseY + height + crownH * 0.5f, cz),
                            Quaternion.identity,
                            new Vector3(widthX * 0.65f, crownH, widthZ * 0.65f),
                            ctx.Mats.BodyWhite,
                            "TowerCrown",
                            withCollider: false);
                    }

                    ctx.BuildingAndLandmarkCount++;
                }
            }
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

        private static Mesh CreateOrientedBoxMesh(Vector3 center, Quaternion rotation, Vector3 size)
        {
            Mesh mesh = LuandaGeoJsonRoadImporter.CreateTranslatedBoxMesh(Vector3.zero, size);
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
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
