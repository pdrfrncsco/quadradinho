using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Handles Step A vertical geometry & topological sanitization for Luanda's road network:
    /// 1. Supports optional toggling of grade-separated structures (<c>enableGradeSeparatedStructures</c>, default false).
    /// 2. Sanitizes fragmented OSM micro-segments (< 25m) or ramps lacking >= 35m collinear clearance without junctions (< 35 deg).
    /// 3. Directly fuses structure portal endpoints (within <= 0.65m) onto ground access vertices to prevent portal steps,
    ///    unifies shared junctions keyed by <c>(round(X*2), round(Z*2), layer)</c>, and runs 80 grade-clamp passes (<= 8%).
    /// </summary>
    internal static class LuandaRoadReliefSolverAndStructures
    {
        public const float DefaultMaxRoadGrade = 0.075f;

        private const float MinStructureChainLengthMeters = 25.0f;
        private const float MinViaductClearanceMeters = 6.0f;
        private const float MinCollinearFreeRampMeters = 35.0f;
        private const float MinTunnelBothSidesRampMeters = 40.0f;
        private const float MaxCollinearRampAngleDeg = 35.0f;
        private const float PortalMergeDistanceMeters = 0.65f;
        private const float SpatialMergeDistanceMeters = 0.75f;
        private const float TJunctionSnapDistanceMeters = 2.5f;
        private const float MinJunctionPadRadiusMeters = 8.5f;
        private const float TunnelDepthMeters = 4.2f;

        private const float NormalSegmentMaxLengthMeters = 6.0f;
        private const float StructureSegmentMaxLengthMeters = 4.5f;

        private const float ViaductDeckThicknessMeters = 0.72f;
        private const float GuardrailHeightMeters = 0.86f;
        private const float GuardrailWidthMeters = 0.34f;
        private const float PillarSpacingMeters = 20.0f;
        private const float TunnelWallWidthMeters = 0.42f;
        private const float TunnelRoofThicknessMeters = 0.45f;

        private readonly struct GraphEdge
        {
            public readonly int ToVertex;
            public readonly float Length2D;
            public readonly bool IsBridge;
            public readonly bool IsTunnel;
            public readonly bool IsRigid;

            public GraphEdge(int toVertex, float length2D, bool isBridge, bool isTunnel, bool isRigid = false)
            {
                ToVertex = toVertex;
                Length2D = length2D;
                IsBridge = isBridge;
                IsTunnel = isTunnel;
                IsRigid = isRigid;
            }
        }

        internal readonly struct SpatialNodeKey2D : IEquatable<SpatialNodeKey2D>
        {
            public readonly int X;
            public readonly int Z;

            public SpatialNodeKey2D(Vector3 p)
            {
                X = Mathf.RoundToInt(p.x * 2f);
                Z = Mathf.RoundToInt(p.z * 2f);
            }

            public bool Equals(SpatialNodeKey2D other) => X == other.X && Z == other.Z;
            public override bool Equals(object obj) => obj is SpatialNodeKey2D other && Equals(other);
            public override int GetHashCode() => (X * 397) ^ Z;
        }

        internal readonly struct GraphNodeKey : IEquatable<GraphNodeKey>
        {
            public readonly int X;
            public readonly int Z;
            public readonly int Layer;

            public GraphNodeKey(Vector3 p, int layer)
            {
                X = Mathf.RoundToInt(p.x * 2f);
                Z = Mathf.RoundToInt(p.z * 2f);
                Layer = layer;
            }

            public bool Equals(GraphNodeKey other) => X == other.X && Z == other.Z && Layer == other.Layer;
            public override bool Equals(object obj) => obj is GraphNodeKey other && Equals(other);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = (X * 397) ^ Z;
                    return (h * 397) ^ Layer;
                }
            }
        }

        public readonly struct SanitizationSummary
        {
            public readonly int RawBridgeWays;
            public readonly int RawTunnelWays;
            public readonly int QualifiedStrictWays;
            public readonly int RealViaductsKept;
            public readonly int RealTunnelsKept;
            public readonly int MicroBridgesLeveled;
            public readonly int MicroTunnelsLeveled;
            public readonly int UnsafeApproachLeveled;
            public readonly int FlattenedJunctionPadCount;
            public readonly int JunctionPadVerticesCount;
            public readonly int MergedVerticesCount;
            public readonly int RigidTJunctionLinksCount;
            public readonly float MaxRoadPreCarveDeviationMeters;

            public int TotalLeveledToSurface => MicroBridgesLeveled + MicroTunnelsLeveled + UnsafeApproachLeveled;

            public SanitizationSummary(
                int rawBridgeWays,
                int rawTunnelWays,
                int qualifiedStrictWays,
                int realViaductsKept,
                int realTunnelsKept,
                int microBridgesLeveled,
                int microTunnelsLeveled,
                int unsafeApproachLeveled,
                int flattenedJunctionPadCount = 0,
                int junctionPadVerticesCount = 0,
                int mergedVerticesCount = 0,
                int rigidTJunctionLinksCount = 0,
                float maxRoadPreCarveDeviationMeters = 0f)
            {
                RawBridgeWays = rawBridgeWays;
                RawTunnelWays = rawTunnelWays;
                QualifiedStrictWays = qualifiedStrictWays;
                RealViaductsKept = realViaductsKept;
                RealTunnelsKept = realTunnelsKept;
                MicroBridgesLeveled = microBridgesLeveled;
                MicroTunnelsLeveled = microTunnelsLeveled;
                UnsafeApproachLeveled = unsafeApproachLeveled;
                FlattenedJunctionPadCount = flattenedJunctionPadCount;
                JunctionPadVerticesCount = junctionPadVerticesCount;
                MergedVerticesCount = mergedVerticesCount;
                RigidTJunctionLinksCount = rigidTJunctionLinksCount;
                MaxRoadPreCarveDeviationMeters = maxRoadPreCarveDeviationMeters;
            }

            public SanitizationSummary WithReliefMetrics(
                int flattenedJunctionPadCount,
                int junctionPadVerticesCount,
                int mergedVerticesCount,
                int rigidTJunctionLinksCount,
                float maxRoadPreCarveDeviationMeters)
            {
                return new SanitizationSummary(
                    RawBridgeWays,
                    RawTunnelWays,
                    QualifiedStrictWays,
                    RealViaductsKept,
                    RealTunnelsKept,
                    MicroBridgesLeveled,
                    MicroTunnelsLeveled,
                    UnsafeApproachLeveled,
                    flattenedJunctionPadCount,
                    junctionPadVerticesCount,
                    mergedVerticesCount,
                    rigidTJunctionLinksCount,
                    maxRoadPreCarveDeviationMeters);
            }
        }

        public readonly struct StructuresBuildReport
        {
            public readonly int ViaductCount;
            public readonly int TunnelCount;
            public readonly int PillarCount;
            public readonly int DrawCallsAdded;

            public StructuresBuildReport(int viaductCount, int tunnelCount, int pillarCount, int drawCallsAdded)
            {
                ViaductCount = viaductCount;
                TunnelCount = tunnelCount;
                PillarCount = pillarCount;
                DrawCallsAdded = drawCallsAdded;
            }
        }

        public static SanitizationSummary SolveRoadElevations(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            float maxRoadGrade,
            LuandaGeoJsonRoadImporter.MapReliefMode reliefMode = LuandaGeoJsonRoadImporter.MapReliefMode.FlatBase)
        {
            if (roads == null || roads.Count == 0 || terrainCtx == null)
            {
                return default;
            }

            if (reliefMode == LuandaGeoJsonRoadImporter.MapReliefMode.FlatBase)
            {
                // Degrau 1 (FlatBase): subdivide uniformly at 6.0m, level all bridges/tunnels to layer=0,
                // and enforce exact Y = 0.00f across all road nodes, ground samples, and structure offsets.
                for (int r = 0; r < roads.Count; r++)
                {
                    roads[r].Points = SubdividePolyline(roads[r].Points, NormalSegmentMaxLengthMeters);
                }

                SanitizationSummary flatSummary = SanitizeStructures(roads, enableGradeSeparatedStructures: false);

                for (int r = 0; r < roads.Count; r++)
                {
                    var road = roads[r];
                    Vector3[] pts = road.Points;
                    int count = pts.Length;
                    road.SurfaceGroundYs = new float[count];
                    road.StructureOffsets = new float[count];
                    road.BaseY = 0f;
                    for (int i = 0; i < count; i++)
                    {
                        pts[i].y = 0f;
                    }
                }

                return flatSummary;
            }

            if (reliefMode == LuandaGeoJsonRoadImporter.MapReliefMode.SmoothRelief)
            {
                return SolveSmoothRelief(roads, terrainCtx, Mathf.Clamp(maxRoadGrade, 0.03f, 0.25f));
            }

            bool enableGradeSeparatedStructures = reliefMode == LuandaGeoJsonRoadImporter.MapReliefMode.ReliefWithStructures;
            float clampedGrade = Mathf.Clamp(maxRoadGrade, 0.03f, 0.25f);

            // 1. Subdivide polylines (6.0m normal streets, 4.5m special structures)
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                bool isSpecial = road.IsBridge || road.IsTunnel || road.Layer != 0;
                float maxStep = isSpecial ? StructureSegmentMaxLengthMeters : NormalSegmentMaxLengthMeters;
                road.Points = SubdividePolyline(road.Points, maxStep);
            }

            // 2. Sanitize micro-segments (< 25m) & approaches without 35m collinear clearance,
            //    or flatten all bridges/tunnels when enableGradeSeparatedStructures is false.
            SanitizationSummary summary = SanitizeStructures(roads, enableGradeSeparatedStructures);

            // 3. Build unified graph keyed by (round(X*2), round(Z*2), layer) AND directly merge
            //    structure portal endpoints (within <= 0.65m) onto layer==0 ground vertices.
            var sharedKeyToVertex = new Dictionary<GraphNodeKey, int>(4096);
            var vertPosXZ = new List<Vector2>(16384);
            var vertAdj = new List<List<GraphEdge>>(16384);
            var groundVertexIds = new List<int>(16384);
            var roadVertexIndices = new int[roads.Count][];

            int GetOrAddVertex(Vector3 pt, int layer, bool recordAsGround)
            {
                var key = new GraphNodeKey(pt, layer);
                if (sharedKeyToVertex.TryGetValue(key, out int existing))
                {
                    return existing;
                }
                int idx = vertPosXZ.Count;
                sharedKeyToVertex[key] = idx;
                vertPosXZ.Add(new Vector2(pt.x, pt.z));
                vertAdj.Add(new List<GraphEdge>(4));
                if (recordAsGround)
                {
                    groundVertexIds.Add(idx);
                }
                return idx;
            }

            // 3A. Register all layer==0 ground roads first
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int layer = ResolveEffectiveLayer(road);
                if (layer != 0) continue;

                int count = road.Points.Length;
                var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    indices[i] = GetOrAddVertex(road.Points[i], 0, recordAsGround: true);
                }
                roadVertexIndices[r] = indices;
            }

            // 3B. Collect kept structure portal keys (degree 1 endpoints inside bridge/tunnel chains)
            HashSet<SpatialNodeKey2D> keptBridgePortals = CollectChainPortalNodes(roads, forBridges: true);
            HashSet<SpatialNodeKey2D> keptTunnelPortals = CollectChainPortalNodes(roads, forBridges: false);

            // 3C. Register structure roads (layer != 0), directly fusing portal endpoints onto nearest ground vertex (<= 0.65m)
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int layer = ResolveEffectiveLayer(road);
                if (layer == 0) continue;

                bool isBr = road.IsBridge || road.Layer > 0;
                HashSet<SpatialNodeKey2D> portals = isBr ? keptBridgePortals : keptTunnelPortals;

                int count = road.Points.Length;
                var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    bool isEndpoint = (i == 0 || i == count - 1) && portals.Contains(new SpatialNodeKey2D(road.Points[i]));
                    if (isEndpoint && TryFindNearestGroundVertex(road.Points[i], vertPosXZ, groundVertexIds, PortalMergeDistanceMeters, out int mergedGroundIdx))
                    {
                        indices[i] = mergedGroundIdx;
                    }
                    else
                    {
                        indices[i] = GetOrAddVertex(road.Points[i], layer, recordAsGround: false);
                    }
                }
                roadVertexIndices[r] = indices;
            }

            // 3D. Build adjacency & unique edge list after all vertex IDs are resolved (including merged portals)
            var edgesU = new List<int>(16384);
            var edgesV = new List<int>(16384);
            var edgesLen = new List<float>(16384);
            var pairToEdgeIdx = new Dictionary<(int a, int b), int>(16384);

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                bool isBr = road.IsBridge || road.Layer > 0;
                bool isTn = road.IsTunnel || road.Layer < 0;
                int[] indices = roadVertexIndices[r];

                for (int i = 0; i < indices.Length - 1; i++)
                {
                    int u = indices[i];
                    int v = indices[i + 1];
                    if (u == v) continue;

                    float dCell = Vector2.Distance(vertPosXZ[u], vertPosXZ[v]);
                    float dReal = Vector2.Distance(
                        new Vector2(road.Points[i].x, road.Points[i].z),
                        new Vector2(road.Points[i + 1].x, road.Points[i + 1].z));
                    float d = Mathf.Min(dCell, dReal);
                    if (d < 0.01f) continue;

                    vertAdj[u].Add(new GraphEdge(v, d, isBr, isTn));
                    vertAdj[v].Add(new GraphEdge(u, d, isBr, isTn));

                    var pairKey = u < v ? (u, v) : (v, u);
                    if (pairToEdgeIdx.TryGetValue(pairKey, out int existingEdgeIdx))
                    {
                        if (d < edgesLen[existingEdgeIdx])
                        {
                            edgesLen[existingEdgeIdx] = d;
                        }
                    }
                    else
                    {
                        pairToEdgeIdx[pairKey] = edgesLen.Count;
                        edgesU.Add(u);
                        edgesV.Add(v);
                        edgesLen.Add(d);
                    }
                }
            }

            int vCount = vertPosXZ.Count;
            var rawGroundY = new float[vCount];
            var solvedGroundY = new float[vCount];
            for (int v = 0; v < vCount; v++)
            {
                float gy = terrainCtx.SampleWorldY(vertPosXZ[v].x, vertPosXZ[v].y);
                rawGroundY[v] = gy;
                solvedGroundY[v] = gy;
            }

            // 4. Relief smoothing (passes 0..15 with raw ground anchor) followed by
            //    pure 80-pass grade-clamp relaxation (ZERO pull-back after pass 15!) for strict <= maxRoadGrade convergence.
            var nextY = new float[vCount];
            const int smoothingPasses = 16;
            for (int pass = 0; pass < smoothingPasses; pass++)
            {
                for (int v = 0; v < vCount; v++)
                {
                    List<GraphEdge> neighbors = vertAdj[v];
                    if (neighbors.Count == 0)
                    {
                        nextY[v] = solvedGroundY[v];
                        continue;
                    }

                    float weightedSum = 0f;
                    float weightSum = 0f;
                    for (int k = 0; k < neighbors.Count; k++)
                    {
                        float w = 1f / Mathf.Max(1.0f, neighbors[k].Length2D);
                        weightedSum += solvedGroundY[neighbors[k].ToVertex] * w;
                        weightSum += w;
                    }

                    float neighborAvg = weightedSum / weightSum;
                    float target = Mathf.Lerp(neighborAvg, rawGroundY[v], 0.25f);
                    nextY[v] = Mathf.Lerp(solvedGroundY[v], target, 0.45f);
                }

                for (int v = 0; v < vCount; v++)
                {
                    solvedGroundY[v] = nextY[v];
                }
            }

            const int minGradeClampPasses = 80;
            const int maxGradeClampPasses = 400;
            int eCount = edgesU.Count;
            for (int pass = 0; pass < maxGradeClampPasses; pass++)
            {
                bool reverse = (pass % 2) == 1;
                float maxPassExcess = 0f;
                for (int idx = 0; idx < eCount; idx++)
                {
                    int e = reverse ? (eCount - 1 - idx) : idx;
                    int u = edgesU[e];
                    int v = edgesV[e];
                    float maxDy = clampedGrade * edgesLen[e];
                    float dy = solvedGroundY[v] - solvedGroundY[u];
                    float excessTotal = Mathf.Abs(dy) - maxDy;

                    if (excessTotal > 0f)
                    {
                        if (excessTotal > maxPassExcess)
                        {
                            maxPassExcess = excessTotal;
                        }

                        float halfExcess = excessTotal * 0.5f;
                        float sign = dy >= 0f ? 1f : -1f;
                        solvedGroundY[u] += sign * halfExcess;
                        solvedGroundY[v] -= sign * halfExcess;
                    }
                }

                if (pass + 1 >= minGradeClampPasses && maxPassExcess <= 0.0002f)
                {
                    break;
                }
            }

            // 5. Compute eased collinear offsets ONLY if enableGradeSeparatedStructures is true and chains survived
            var bridgeOffsetAtVertex = new float[vCount];
            var tunnelOffsetAtVertex = new float[vCount];
            if (enableGradeSeparatedStructures && (summary.RealViaductsKept > 0 || summary.RealTunnelsKept > 0))
            {
                ComputeValidatedStructureOffsets(
                    roads, roadVertexIndices, vertPosXZ, vertAdj, vCount, solvedGroundY, clampedGrade,
                    out bridgeOffsetAtVertex, out tunnelOffsetAtVertex);
            }

            // 6. Write consensual shared vertex height (0 physical step at junctions & merged portals!)
            var consensualYByKey = new Dictionary<GraphNodeKey, (float sumY, int count)>(vCount);
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int layer = ResolveEffectiveLayer(road);
                int[] indices = roadVertexIndices[r];
                int count = road.Points.Length;
                bool isBr = road.IsBridge || road.Layer > 0;
                bool isTn = road.IsTunnel || road.Layer < 0;

                road.SurfaceGroundYs = new float[count];
                road.StructureOffsets = new float[count];

                for (int i = 0; i < count; i++)
                {
                    int v = indices[i];
                    float ground = solvedGroundY[v];
                    road.SurfaceGroundYs[i] = ground;

                    float bOff = bridgeOffsetAtVertex[v];
                    float tOff = tunnelOffsetAtVertex[v];
                    float structOffset = isBr ? bOff : (isTn ? tOff : (bOff + tOff));
                    road.StructureOffsets[i] = structOffset;

                    float exactY = ground + structOffset;
                    road.Points[i].y = exactY;

                    var key = new GraphNodeKey(road.Points[i], layer);
                    if (consensualYByKey.TryGetValue(key, out var entry))
                    {
                        consensualYByKey[key] = (entry.sumY + exactY, entry.count + 1);
                    }
                    else
                    {
                        consensualYByKey[key] = (exactY, 1);
                    }
                }
            }

            // Second consensual junction sweep enforcing exact Y equality across same-(round(X*2), round(Z*2), layer) nodes
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int layer = ResolveEffectiveLayer(road);
                for (int i = 0; i < road.Points.Length; i++)
                {
                    var key = new GraphNodeKey(road.Points[i], layer);
                    if (consensualYByKey.TryGetValue(key, out var entry) && entry.count > 1)
                    {
                        road.Points[i].y = entry.sumY / entry.count;
                    }
                }
            }

            return summary;
        }

        private static SanitizationSummary SolveSmoothRelief(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            float clampedGrade)
        {
            // 1. Subdivide all roads uniformly at 6.0m and level all bridge/tunnel/layer tags to layer = 0
            for (int r = 0; r < roads.Count; r++)
            {
                roads[r].Points = SubdividePolyline(roads[r].Points, NormalSegmentMaxLengthMeters);
            }

            SanitizationSummary summary = SanitizeStructures(roads, enableGradeSeparatedStructures: false);

            // 2. Real 3x3 spatial merge (<= 0.75m) avoiding cell-boundary rounding misses
            var cellBuckets = new Dictionary<(int cx, int cz), List<int>>(4096);
            var vertPosXZ = new List<Vector2>(16384);
            var vertAdj = new List<List<GraphEdge>>(16384);
            var vertMaxHalfWidth = new List<float>(16384);
            var roadVertexIndices = new int[roads.Count][];
            int mergedVerticesCount = 0;
            float mergeSq = SpatialMergeDistanceMeters * SpatialMergeDistanceMeters;

            int GetOrAddSpatialVertex(Vector3 pt, float halfW)
            {
                var p2 = new Vector2(pt.x, pt.z);
                int cx = Mathf.FloorToInt(pt.x);
                int cz = Mathf.FloorToInt(pt.z);
                int bestIdx = -1;
                float bestSq = mergeSq;

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (!cellBuckets.TryGetValue((cx + dx, cz + dz), out List<int> list))
                        {
                            continue;
                        }
                        for (int k = 0; k < list.Count; k++)
                        {
                            int cand = list[k];
                            float dSq = (vertPosXZ[cand] - p2).sqrMagnitude;
                            if (dSq <= bestSq)
                            {
                                bestSq = dSq;
                                bestIdx = cand;
                            }
                        }
                    }
                }

                if (bestIdx >= 0)
                {
                    if (halfW > vertMaxHalfWidth[bestIdx])
                    {
                        vertMaxHalfWidth[bestIdx] = halfW;
                    }
                    mergedVerticesCount++;
                    return bestIdx;
                }

                int idx = vertPosXZ.Count;
                vertPosXZ.Add(p2);
                vertAdj.Add(new List<GraphEdge>(4));
                vertMaxHalfWidth.Add(halfW);
                var cellKey = (cx, cz);
                if (!cellBuckets.TryGetValue(cellKey, out List<int> bucket))
                {
                    bucket = new List<int>(4);
                    cellBuckets[cellKey] = bucket;
                }
                bucket.Add(idx);
                return idx;
            }

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                float halfW = road.WidthMeters * 0.5f;
                int count = road.Points.Length;
                var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    indices[i] = GetOrAddSpatialVertex(road.Points[i], halfW);
                }
                roadVertexIndices[r] = indices;
            }

            // 3. Build deduplicated undirected edges so vertAdj[v].Count is exact topological degree
            var edgesU = new List<int>(16384);
            var edgesV = new List<int>(16384);
            var edgesLen = new List<float>(16384);
            var edgesRigid = new List<bool>(16384);
            var pairToEdgeIdx = new Dictionary<(int a, int b), int>(16384);

            void AddUndirectedEdge(int u, int v, float d, bool isRigid)
            {
                if (u == v) return;
                var pairKey = u < v ? (u, v) : (v, u);
                if (pairToEdgeIdx.TryGetValue(pairKey, out int existingIdx))
                {
                    if (d < edgesLen[existingIdx]) edgesLen[existingIdx] = d;
                    if (isRigid && !edgesRigid[existingIdx])
                    {
                        edgesRigid[existingIdx] = true;
                        MarkEdgeRigidInAdjacency(vertAdj, u, v);
                        MarkEdgeRigidInAdjacency(vertAdj, v, u);
                    }
                    return;
                }

                pairToEdgeIdx[pairKey] = edgesLen.Count;
                edgesU.Add(u);
                edgesV.Add(v);
                edgesLen.Add(d);
                edgesRigid.Add(isRigid);
                vertAdj[u].Add(new GraphEdge(v, d, isBridge: false, isTunnel: false, isRigid: isRigid));
                vertAdj[v].Add(new GraphEdge(u, d, isBridge: false, isTunnel: false, isRigid: isRigid));
            }

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int[] indices = roadVertexIndices[r];
                for (int i = 0; i < indices.Length - 1; i++)
                {
                    int u = indices[i];
                    int v = indices[i + 1];
                    if (u == v) continue;

                    float dVert = Vector2.Distance(vertPosXZ[u], vertPosXZ[v]);
                    float dReal = Vector2.Distance(
                        new Vector2(road.Points[i].x, road.Points[i].z),
                        new Vector2(road.Points[i + 1].x, road.Points[i + 1].z));
                    float d = Mathf.Min(dVert, dReal);
                    if (d < 0.01f) continue;
                    AddUndirectedEdge(u, v, d, isRigid: false);
                }
            }

            // 4. T-junction snapping: connect free endpoints (deg == 1) within <= 2.5m of another road segment
            var roadBoundsXZ = new (float minX, float maxX, float minZ, float maxZ)[roads.Count];
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                float minX = float.MaxValue, maxX = float.MinValue;
                float minZ = float.MaxValue, maxZ = float.MinValue;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (pts[i].x < minX) minX = pts[i].x;
                    if (pts[i].x > maxX) maxX = pts[i].x;
                    if (pts[i].z < minZ) minZ = pts[i].z;
                    if (pts[i].z > maxZ) maxZ = pts[i].z;
                }
                roadBoundsXZ[r] = (minX, maxX, minZ, maxZ);
            }

            int rigidTJunctionLinks = 0;
            float snapMaxSq = TJunctionSnapDistanceMeters * TJunctionSnapDistanceMeters;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int[] indices = roadVertexIndices[r];
                if (indices.Length < 2) continue;
                float selfHalfW = road.WidthMeters * 0.5f;

                for (int endPass = 0; endPass < 2; endPass++)
                {
                    int endIdx = endPass == 0 ? 0 : indices.Length - 1;
                    int u = indices[endIdx];
                    if (vertAdj[u].Count != 1) continue;

                    Vector2 p2 = vertPosXZ[u];
                    float bestSegDistSq = snapMaxSq;
                    int bestTargetVertex = -1;
                    float bestTargetHalfW = 0f;

                    for (int otherIdx = 0; otherIdx < roads.Count; otherIdx++)
                    {
                        if (otherIdx == r) continue;
                        var b = roadBoundsXZ[otherIdx];
                        if (p2.x < b.minX - TJunctionSnapDistanceMeters || p2.x > b.maxX + TJunctionSnapDistanceMeters ||
                            p2.y < b.minZ - TJunctionSnapDistanceMeters || p2.y > b.maxZ + TJunctionSnapDistanceMeters)
                        {
                            continue;
                        }

                        var other = roads[otherIdx];
                        int[] oIndices = roadVertexIndices[otherIdx];
                        for (int j = 0; j < oIndices.Length - 1; j++)
                        {
                            int ov0 = oIndices[j];
                            int ov1 = oIndices[j + 1];
                            if (ov0 == u || ov1 == u) continue;

                            Vector2 closest = ClosestPointOnSegment2D(p2, vertPosXZ[ov0], vertPosXZ[ov1]);
                            float segDistSq = (p2 - closest).sqrMagnitude;
                            if (segDistSq <= bestSegDistSq)
                            {
                                bestSegDistSq = segDistSq;
                                float d0Sq = (p2 - vertPosXZ[ov0]).sqrMagnitude;
                                float d1Sq = (p2 - vertPosXZ[ov1]).sqrMagnitude;
                                bestTargetVertex = d0Sq <= d1Sq ? ov0 : ov1;
                                bestTargetHalfW = other.WidthMeters * 0.5f;
                            }
                        }
                    }

                    if (bestTargetVertex >= 0 && bestTargetVertex != u)
                    {
                        var pairKey = u < bestTargetVertex ? (u, bestTargetVertex) : (bestTargetVertex, u);
                        if (!pairToEdgeIdx.ContainsKey(pairKey))
                        {
                            float linkLen = Vector2.Distance(p2, vertPosXZ[bestTargetVertex]);
                            AddUndirectedEdge(u, bestTargetVertex, linkLen, isRigid: true);
                            vertMaxHalfWidth[bestTargetVertex] = Mathf.Max(vertMaxHalfWidth[bestTargetVertex], selfHalfW);
                            vertMaxHalfWidth[u] = Mathf.Max(vertMaxHalfWidth[u], bestTargetHalfW);
                            rigidTJunctionLinks++;
                        }
                    }
                }
            }

            // 5. Sample pre-carve Terrain heights & run 12 smoothing passes + 80 pure grade-clamp passes
            int vCount = vertPosXZ.Count;
            var rawGroundY = new float[vCount];
            var solvedGroundY = new float[vCount];
            for (int v = 0; v < vCount; v++)
            {
                float gy = terrainCtx.SampleWorldY(vertPosXZ[v].x, vertPosXZ[v].y);
                rawGroundY[v] = gy;
                solvedGroundY[v] = gy;
            }

            var nextY = new float[vCount];
            const int smoothingPasses = 12;
            for (int pass = 0; pass < smoothingPasses; pass++)
            {
                for (int v = 0; v < vCount; v++)
                {
                    List<GraphEdge> neighbors = vertAdj[v];
                    if (neighbors.Count == 0)
                    {
                        nextY[v] = solvedGroundY[v];
                        continue;
                    }

                    float weightedSum = 0f;
                    float weightSum = 0f;
                    for (int k = 0; k < neighbors.Count; k++)
                    {
                        GraphEdge edge = neighbors[k];
                        float w = edge.IsRigid ? 4.0f : (1f / Mathf.Max(1.0f, edge.Length2D));
                        weightedSum += solvedGroundY[edge.ToVertex] * w;
                        weightSum += w;
                    }

                    float neighborAvg = weightedSum / weightSum;
                    float target = Mathf.Lerp(neighborAvg, rawGroundY[v], 0.25f);
                    nextY[v] = Mathf.Lerp(solvedGroundY[v], target, 0.45f);
                }

                for (int v = 0; v < vCount; v++)
                {
                    solvedGroundY[v] = nextY[v];
                }
            }

            RunGradeClampPasses(
                solvedGroundY, edgesU, edgesV, edgesLen, edgesRigid, clampedGrade,
                minPasses: 80, maxPasses: 240, isLocked: null);

            // 6. Flat Junction Pads: identify nodes with degree >= 3, solve pad-aware plateaus so every
            //    pad is flat and every remaining corridor span between pads obeys <= clampedGrade, then lock
            //    pad vertices and run 30 final grade-clamp passes on free segments.
            var junctionNodes = new List<int>(512);
            for (int v = 0; v < vCount; v++)
            {
                if (vertAdj[v].Count >= 3)
                {
                    junctionNodes.Add(v);
                }
            }

            var isJunctionPad = new bool[vCount];
            var nearestJunctionOwner = new int[vCount];
            var nearestJunctionDist = new float[vCount];
            for (int v = 0; v < vCount; v++)
            {
                nearestJunctionOwner[v] = -1;
                nearestJunctionDist[v] = float.MaxValue;
            }

            var bfsQueue = new Queue<(int node, float graphDist)>(32);
            var visitedBestDist = new Dictionary<int, float>(32);

            for (int jIdx = 0; jIdx < junctionNodes.Count; jIdx++)
            {
                int jVert = junctionNodes[jIdx];
                float padRadius = Mathf.Max(MinJunctionPadRadiusMeters, vertMaxHalfWidth[jVert] + 2.5f);
                float maxGraphDist = padRadius * 1.45f;
                Vector2 jPos = vertPosXZ[jVert];

                bfsQueue.Clear();
                visitedBestDist.Clear();
                bfsQueue.Enqueue((jVert, 0f));
                visitedBestDist[jVert] = 0f;

                while (bfsQueue.Count > 0)
                {
                    var (cur, curGraphDist) = bfsQueue.Dequeue();
                    float euclid = Vector2.Distance(vertPosXZ[cur], jPos);
                    if (euclid <= padRadius)
                    {
                        isJunctionPad[cur] = true;
                        if (euclid < nearestJunctionDist[cur])
                        {
                            nearestJunctionDist[cur] = euclid;
                            nearestJunctionOwner[cur] = jVert;
                        }
                    }

                    List<GraphEdge> adj = vertAdj[cur];
                    for (int k = 0; k < adj.Count; k++)
                    {
                        GraphEdge edge = adj[k];
                        float nextGraphDist = curGraphDist + (edge.IsRigid ? 0f : edge.Length2D);
                        if (nextGraphDist > maxGraphDist) continue;
                        if (Vector2.Distance(vertPosXZ[edge.ToVertex], jPos) > padRadius) continue;

                        if (!visitedBestDist.TryGetValue(edge.ToVertex, out float prevDist) || nextGraphDist < prevDist)
                        {
                            visitedBestDist[edge.ToVertex] = nextGraphDist;
                            bfsQueue.Enqueue((edge.ToVertex, nextGraphDist));
                        }
                    }
                }
            }

            // Collapse each Flat Junction Pad into a single rigid super-node so multi-vertex pads slide as
            // true flat plateaus and every inter-pad corridor span converges strictly to <= clampedGrade.
            var superIdOfVertex = new int[vCount];
            var junctionToSuperId = new Dictionary<int, int>(junctionNodes.Count);
            var superYList = new List<float>(vCount);
            for (int jIdx = 0; jIdx < junctionNodes.Count; jIdx++)
            {
                int jVert = junctionNodes[jIdx];
                if (!junctionToSuperId.ContainsKey(jVert))
                {
                    junctionToSuperId[jVert] = superYList.Count;
                    superYList.Add(solvedGroundY[jVert]);
                }
            }

            for (int v = 0; v < vCount; v++)
            {
                int owner = nearestJunctionOwner[v];
                if (owner >= 0 && junctionToSuperId.TryGetValue(owner, out int padSuperId))
                {
                    superIdOfVertex[v] = padSuperId;
                }
                else
                {
                    superIdOfVertex[v] = superYList.Count;
                    superYList.Add(solvedGroundY[v]);
                }
            }

            var superEdgesU = new List<int>(edgesU.Count);
            var superEdgesV = new List<int>(edgesV.Count);
            var superEdgesLen = new List<float>(edgesLen.Count);
            var superEdgesRigid = new List<bool>(edgesRigid.Count);
            var superPairToIdx = new Dictionary<(int a, int b), int>(edgesU.Count);

            for (int e = 0; e < edgesU.Count; e++)
            {
                int su = superIdOfVertex[edgesU[e]];
                int sv = superIdOfVertex[edgesV[e]];
                if (su == sv) continue;

                var pairKey = su < sv ? (su, sv) : (sv, su);
                if (superPairToIdx.TryGetValue(pairKey, out int existingIdx))
                {
                    if (edgesLen[e] < superEdgesLen[existingIdx]) superEdgesLen[existingIdx] = edgesLen[e];
                    if (edgesRigid[e]) superEdgesRigid[existingIdx] = true;
                }
                else
                {
                    superPairToIdx[pairKey] = superEdgesLen.Count;
                    superEdgesU.Add(su);
                    superEdgesV.Add(sv);
                    superEdgesLen.Add(edgesLen[e]);
                    superEdgesRigid.Add(edgesRigid[e]);
                }
            }

            float[] superY = superYList.ToArray();
            RunGradeClampPasses(
                superY, superEdgesU, superEdgesV, superEdgesLen, superEdgesRigid, clampedGrade * 0.92f,
                minPasses: 100, maxPasses: 400, isLocked: null);

            for (int v = 0; v < vCount; v++)
            {
                solvedGroundY[v] = superY[superIdOfVertex[v]];
            }

            // Compute final consensual pad heights (exact Y_junction on isolated pads; smooth tent-tapered
            // inverse-distance average when a vertex lies within <= padRadius of multiple close junctions)
            var padWeightSum = new float[vCount];
            var padTargetSum = new float[vCount];
            for (int jIdx = 0; jIdx < junctionNodes.Count; jIdx++)
            {
                int jVert = junctionNodes[jIdx];
                float yJunction = superY[junctionToSuperId[jVert]];
                float padRadius = Mathf.Max(MinJunctionPadRadiusMeters, vertMaxHalfWidth[jVert] + 2.5f);
                float maxGraphDist = padRadius * 1.45f;
                Vector2 jPos = vertPosXZ[jVert];

                bfsQueue.Clear();
                visitedBestDist.Clear();
                bfsQueue.Enqueue((jVert, 0f));
                visitedBestDist[jVert] = 0f;

                while (bfsQueue.Count > 0)
                {
                    var (cur, curGraphDist) = bfsQueue.Dequeue();
                    float euclid = Vector2.Distance(vertPosXZ[cur], jPos);
                    if (euclid <= padRadius && isJunctionPad[cur])
                    {
                        float w = Mathf.Max(0.01f, 1f - euclid / (padRadius + 0.05f)) / Mathf.Max(0.5f, euclid);
                        padWeightSum[cur] += w;
                        padTargetSum[cur] += yJunction * w;
                    }

                    List<GraphEdge> adj = vertAdj[cur];
                    for (int k = 0; k < adj.Count; k++)
                    {
                        GraphEdge edge = adj[k];
                        float nextGraphDist = curGraphDist + (edge.IsRigid ? 0f : edge.Length2D);
                        if (nextGraphDist > maxGraphDist) continue;
                        if (Vector2.Distance(vertPosXZ[edge.ToVertex], jPos) > padRadius) continue;

                        if (!visitedBestDist.TryGetValue(edge.ToVertex, out float prevDist) || nextGraphDist < prevDist)
                        {
                            visitedBestDist[edge.ToVertex] = nextGraphDist;
                            bfsQueue.Enqueue((edge.ToVertex, nextGraphDist));
                        }
                    }
                }
            }

            int padVerticesCount = 0;
            for (int v = 0; v < vCount; v++)
            {
                if (isJunctionPad[v] && padWeightSum[v] > 0f)
                {
                    solvedGroundY[v] = padTargetSum[v] / padWeightSum[v];
                    padVerticesCount++;
                }
            }

            // 30 final passes of grade clamp keeping Flat Junction Pad vertices locked
            RunGradeClampPasses(
                solvedGroundY, edgesU, edgesV, edgesLen, edgesRigid, clampedGrade,
                minPasses: 30, maxPasses: 30, isLocked: isJunctionPad);

            // 7. Write exact consensual heights back to all road polylines and measure max pre-carve deviation
            float maxPreCarveDev = 0f;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                int[] indices = roadVertexIndices[r];
                int count = road.Points.Length;
                road.SurfaceGroundYs = new float[count];
                road.StructureOffsets = new float[count];
                road.BaseY = 0f;

                for (int i = 0; i < count; i++)
                {
                    int v = indices[i];
                    float y = solvedGroundY[v];
                    road.Points[i].y = y;
                    road.SurfaceGroundYs[i] = y;
                    road.StructureOffsets[i] = 0f;

                    float dev = Mathf.Abs(y - rawGroundY[v]);
                    if (dev > maxPreCarveDev)
                    {
                        maxPreCarveDev = dev;
                    }
                }
            }

            return summary.WithReliefMetrics(
                junctionNodes.Count,
                padVerticesCount,
                mergedVerticesCount,
                rigidTJunctionLinks,
                maxPreCarveDev);
        }

        private static void MarkEdgeRigidInAdjacency(List<List<GraphEdge>> vertAdj, int from, int to)
        {
            List<GraphEdge> list = vertAdj[from];
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].ToVertex == to)
                {
                    list[i] = new GraphEdge(to, list[i].Length2D, list[i].IsBridge, list[i].IsTunnel, isRigid: true);
                    break;
                }
            }
        }

        private static void RunGradeClampPasses(
            float[] heights,
            List<int> edgesU,
            List<int> edgesV,
            List<float> edgesLen,
            List<bool> edgesRigid,
            float clampedGrade,
            int minPasses,
            int maxPasses,
            bool[] isLocked)
        {
            int eCount = edgesU.Count;
            for (int pass = 0; pass < maxPasses; pass++)
            {
                bool reverse = (pass % 2) == 1;
                float maxPassExcess = 0f;

                for (int idx = 0; idx < eCount; idx++)
                {
                    int e = reverse ? (eCount - 1 - idx) : idx;
                    int u = edgesU[e];
                    int v = edgesV[e];
                    bool lockU = isLocked != null && isLocked[u];
                    bool lockV = isLocked != null && isLocked[v];
                    if (lockU && lockV) continue;

                    bool isRigid = edgesRigid != null && edgesRigid[e];
                    float maxDy = isRigid ? 0f : clampedGrade * edgesLen[e];
                    float dy = heights[v] - heights[u];
                    float excessTotal = Mathf.Abs(dy) - maxDy;

                    if (excessTotal > 0f)
                    {
                        if (excessTotal > maxPassExcess)
                        {
                            maxPassExcess = excessTotal;
                        }

                        float sign = dy >= 0f ? 1f : -1f;
                        if (lockU)
                        {
                            heights[v] -= sign * excessTotal;
                        }
                        else if (lockV)
                        {
                            heights[u] += sign * excessTotal;
                        }
                        else
                        {
                            float halfExcess = excessTotal * 0.5f;
                            heights[u] += sign * halfExcess;
                            heights[v] -= sign * halfExcess;
                        }
                    }
                }

                if (pass + 1 >= minPasses && maxPassExcess <= 0.0002f)
                {
                    break;
                }
            }
        }

        private static bool TryFindNearestGroundVertex(
            Vector3 pt,
            List<Vector2> vertPosXZ,
            List<int> groundVertexIds,
            float maxDist,
            out int bestGroundIdx)
        {
            Vector2 p2 = new Vector2(pt.x, pt.z);
            float bestSq = maxDist * maxDist;
            bestGroundIdx = -1;

            for (int i = 0; i < groundVertexIds.Count; i++)
            {
                int gv = groundVertexIds[i];
                float dSq = (vertPosXZ[gv] - p2).sqrMagnitude;
                if (dSq <= bestSq)
                {
                    bestSq = dSq;
                    bestGroundIdx = gv;
                }
            }

            return bestGroundIdx >= 0;
        }

        private static HashSet<SpatialNodeKey2D> CollectChainPortalNodes(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            bool forBridges)
        {
            var deg = new Dictionary<SpatialNodeKey2D, int>(32);
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                bool matches = forBridges ? (road.IsBridge || road.Layer > 0) : (road.IsTunnel || road.Layer < 0);
                if (!matches || road.Points == null || road.Points.Length < 2) continue;

                var k0 = new SpatialNodeKey2D(road.Points[0]);
                var k1 = new SpatialNodeKey2D(road.Points[road.Points.Length - 1]);
                deg[k0] = deg.TryGetValue(k0, out int c0) ? (c0 + 1) : 1;
                deg[k1] = deg.TryGetValue(k1, out int c1) ? (c1 + 1) : 1;
            }

            var portals = new HashSet<SpatialNodeKey2D>();
            foreach (var kv in deg)
            {
                if (kv.Value == 1)
                {
                    portals.Add(kv.Key);
                }
            }
            return portals;
        }

        internal static int ResolveEffectiveLayer(LuandaGeoJsonRoadImporter.RoadFeatureData road)
        {
            if (road.IsBridge || road.Layer > 0) return Mathf.Max(1, road.Layer);
            if (road.IsTunnel || road.Layer < 0) return Mathf.Min(-1, road.Layer);
            return 0;
        }

        private static SanitizationSummary SanitizeStructures(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            bool enableGradeSeparatedStructures)
        {
            int rawBridges = 0;
            int rawTunnels = 0;
            for (int r = 0; r < roads.Count; r++)
            {
                if (roads[r].IsBridge || roads[r].Layer > 0) rawBridges++;
                else if (roads[r].IsTunnel || roads[r].Layer < 0) rawTunnels++;
            }

            // Build ground road junction/collinearity graph BEFORE flattening, so we can report
            // exact strict-criteria counts whether toggle is false or true.
            BuildCollinearApproachGraph(roads, out var approachAdj, out var approachKeys, out var approachDeg);

            int strictQualifiedCount = CountStrictlyQualifiedStructureWays(roads, approachAdj, approachKeys, approachDeg);

            int microBridgesLeveled = 0;
            int microTunnelsLeveled = 0;
            int unsafeApproachLeveled = 0;

            if (!enableGradeSeparatedStructures)
            {
                for (int r = 0; r < roads.Count; r++)
                {
                    var road = roads[r];
                    if (road.IsBridge || road.Layer > 0)
                    {
                        road.IsBridge = false;
                        road.Layer = 0;
                        road.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                        microBridgesLeveled++;
                    }
                    else if (road.IsTunnel || road.Layer < 0)
                    {
                        road.IsTunnel = false;
                        road.Layer = 0;
                        road.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                        microTunnelsLeveled++;
                    }
                }

                return new SanitizationSummary(
                    rawBridges, rawTunnels, strictQualifiedCount,
                    realViaductsKept: 0, realTunnelsKept: 0,
                    microBridgesLeveled, microTunnelsLeveled, unsafeApproachLeveled: 0);
            }

            // Strict filtering when grade-separated structures ARE enabled:
            // A. Chain total length >= 25m
            SanitizeStructureChainsByLength(roads, forBridges: true, out int keptBridges, out microBridgesLeveled);
            SanitizeStructureChainsByLength(roads, forBridges: false, out int keptTunnels, out microTunnelsLeveled);

            // B. Both ends of any kept bridge or tunnel chain must have >= 35m (40m for tunnels) free collinear (<35 deg)
            //    continuation without encountering a degree >= 3 junction; otherwise flatten cleanly to surface.
            if (keptBridges > 0)
            {
                var visitedBr = new bool[roads.Count];
                for (int r = 0; r < roads.Count; r++)
                {
                    if (visitedBr[r]) continue;
                    var seed = roads[r];
                    if (!seed.IsBridge && seed.Layer <= 0) continue;

                    List<int> chain = CollectConnectedStructureChain(roads, r, forBridges: true, visitedBr);
                    if (!VerifyChainCollinearApproachesOnBothSides(roads, chain, forBridges: true, MinCollinearFreeRampMeters, approachAdj, approachKeys, approachDeg))
                    {
                        for (int k = 0; k < chain.Count; k++)
                        {
                            var br = roads[chain[k]];
                            br.IsBridge = false;
                            br.Layer = 0;
                            br.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                            unsafeApproachLeveled++;
                        }
                        keptBridges -= chain.Count;
                    }
                }
            }

            if (keptTunnels > 0)
            {
                var visitedTn = new bool[roads.Count];
                for (int r = 0; r < roads.Count; r++)
                {
                    if (visitedTn[r]) continue;
                    var seed = roads[r];
                    if (!seed.IsTunnel && seed.Layer >= 0) continue;

                    List<int> chain = CollectConnectedStructureChain(roads, r, forBridges: false, visitedTn);
                    if (!VerifyChainCollinearApproachesOnBothSides(roads, chain, forBridges: false, MinTunnelBothSidesRampMeters, approachAdj, approachKeys, approachDeg))
                    {
                        for (int k = 0; k < chain.Count; k++)
                        {
                            var tn = roads[chain[k]];
                            tn.IsTunnel = false;
                            tn.Layer = 0;
                            tn.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                            unsafeApproachLeveled++;
                        }
                        keptTunnels -= chain.Count;
                    }
                }
            }

            int finalViaducts = 0;
            int finalTunnels = 0;
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (road.IsBridge || road.Layer > 0)
                {
                    road.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.ElevatedViaduct;
                    finalViaducts++;
                }
                else
                {
                    road.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                }

                if (road.IsTunnel || road.Layer < 0)
                {
                    finalTunnels++;
                }
            }

            return new SanitizationSummary(
                rawBridges, rawTunnels, strictQualifiedCount,
                finalViaducts, finalTunnels,
                microBridgesLeveled, microTunnelsLeveled, unsafeApproachLeveled);
        }

        private static int CountStrictlyQualifiedStructureWays(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<List<(int next, Vector2 dir, float len)>> approachAdj,
            Dictionary<SpatialNodeKey2D, int> approachKeys,
            Dictionary<SpatialNodeKey2D, int> approachDeg)
        {
            int qualified = 0;
            for (int b = 0; b < 2; b++)
            {
                bool forBridges = (b == 0);
                var visited = new bool[roads.Count];
                for (int r = 0; r < roads.Count; r++)
                {
                    if (visited[r]) continue;
                    var seed = roads[r];
                    bool matches = forBridges ? (seed.IsBridge || seed.Layer > 0) : (seed.IsTunnel || seed.Layer < 0);
                    if (!matches) continue;

                    List<int> chain = CollectConnectedStructureChain(roads, r, forBridges, visited);
                    float len = 0f;
                    for (int k = 0; k < chain.Count; k++) len += ComputePolylineLength2D(roads[chain[k]].Points);

                    if (len >= MinStructureChainLengthMeters &&
                        VerifyChainCollinearApproachesOnBothSides(roads, chain, forBridges, MinCollinearFreeRampMeters, approachAdj, approachKeys, approachDeg))
                    {
                        qualified += chain.Count;
                    }
                }
            }
            return qualified;
        }

        private static void SanitizeStructureChainsByLength(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            bool forBridges,
            out int keptCount,
            out int leveledCount)
        {
            keptCount = 0;
            leveledCount = 0;
            var visited = new bool[roads.Count];

            for (int r = 0; r < roads.Count; r++)
            {
                if (visited[r]) continue;
                var seed = roads[r];
                bool matches = forBridges ? (seed.IsBridge || seed.Layer > 0) : (seed.IsTunnel || seed.Layer < 0);
                if (!matches) continue;

                List<int> chain = CollectConnectedStructureChain(roads, r, forBridges, visited);
                float totalLen = 0f;
                for (int k = 0; k < chain.Count; k++)
                {
                    totalLen += ComputePolylineLength2D(roads[chain[k]].Points);
                }

                if (totalLen < MinStructureChainLengthMeters)
                {
                    for (int k = 0; k < chain.Count; k++)
                    {
                        var item = roads[chain[k]];
                        if (forBridges) item.IsBridge = false;
                        else item.IsTunnel = false;
                        item.Layer = 0;
                        item.BridgeKind = LuandaGeoJsonRoadImporter.BridgeCrossingKind.None;
                        leveledCount++;
                    }
                }
                else
                {
                    keptCount += chain.Count;
                }
            }
        }

        private static List<int> CollectConnectedStructureChain(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int seedIdx,
            bool forBridges,
            bool[] visited)
        {
            var chain = new List<int>();
            var keyToRoads = new Dictionary<SpatialNodeKey2D, List<int>>(64);

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                bool matches = forBridges ? (road.IsBridge || road.Layer > 0) : (road.IsTunnel || road.Layer < 0);
                if (!matches || road.Points == null || road.Points.Length < 2) continue;

                AddKeyRoad(new SpatialNodeKey2D(road.Points[0]), r);
                AddKeyRoad(new SpatialNodeKey2D(road.Points[road.Points.Length - 1]), r);
            }

            void AddKeyRoad(SpatialNodeKey2D key, int rIdx)
            {
                if (!keyToRoads.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    keyToRoads[key] = list;
                }
                list.Add(rIdx);
            }

            var queue = new Queue<int>();
            queue.Enqueue(seedIdx);
            visited[seedIdx] = true;

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                chain.Add(cur);
                Vector3[] pts = roads[cur].Points;
                if (pts == null || pts.Length < 2) continue;

                EnqueueNeighbors(new SpatialNodeKey2D(pts[0]));
                EnqueueNeighbors(new SpatialNodeKey2D(pts[pts.Length - 1]));
            }

            void EnqueueNeighbors(SpatialNodeKey2D key)
            {
                if (!keyToRoads.TryGetValue(key, out var neighbors)) return;
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int nxt = neighbors[i];
                    if (!visited[nxt])
                    {
                        visited[nxt] = true;
                        queue.Enqueue(nxt);
                    }
                }
            }

            return chain;
        }

        private static void BuildCollinearApproachGraph(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            out List<List<(int next, Vector2 dir, float len)>> adj,
            out Dictionary<SpatialNodeKey2D, int> keyToIdx,
            out Dictionary<SpatialNodeKey2D, int> nodeDegrees)
        {
            var localAdj = new List<List<(int next, Vector2 dir, float len)>>(4096);
            var localKeys = new Dictionary<SpatialNodeKey2D, int>(4096);
            var localDeg = new Dictionary<SpatialNodeKey2D, int>(4096);
            adj = localAdj;
            keyToIdx = localKeys;
            nodeDegrees = localDeg;

            int GetNode(Vector3 pt)
            {
                var k = new SpatialNodeKey2D(pt);
                if (localKeys.TryGetValue(k, out int existing)) return existing;
                int id = localAdj.Count;
                localKeys[k] = id;
                localAdj.Add(new List<(int, Vector2, float)>(4));
                return id;
            }

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                Vector3[] pts = road.Points;
                if (pts == null || pts.Length < 2) continue;

                for (int i = 0; i < pts.Length; i++)
                {
                    var dk = new SpatialNodeKey2D(pts[i]);
                    int contrib = (i == 0 || i == pts.Length - 1) ? 1 : 2;
                    localDeg[dk] = localDeg.TryGetValue(dk, out int cur) ? (cur + contrib) : contrib;
                }

                if (road.IsBridge || road.Layer > 0 || road.IsTunnel || road.Layer < 0) continue;

                for (int i = 0; i < pts.Length - 1; i++)
                {
                    int u = GetNode(pts[i]);
                    int v = GetNode(pts[i + 1]);
                    if (u == v) continue;
                    Vector2 d2 = new Vector2(pts[i + 1].x - pts[i].x, pts[i + 1].z - pts[i].z);
                    float len = d2.magnitude;
                    if (len < 0.01f) continue;
                    Vector2 dir = d2 / len;
                    localAdj[u].Add((v, dir, len));
                    localAdj[v].Add((u, -dir, len));
                }
            }
        }

        private static bool VerifyChainCollinearApproachesOnBothSides(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<int> chain,
            bool forBridges,
            float requiredClearMeters,
            List<List<(int next, Vector2 dir, float len)>> approachAdj,
            Dictionary<SpatialNodeKey2D, int> keyToIdx,
            Dictionary<SpatialNodeKey2D, int> approachDeg)
        {
            var portalInfos = new Dictionary<SpatialNodeKey2D, (int count, Vector2 outDir)>(8);
            for (int k = 0; k < chain.Count; k++)
            {
                Vector3[] pts = roads[chain[k]].Points;
                if (pts == null || pts.Length < 2) continue;

                Vector2 dStart = new Vector2(pts[0].x - pts[1].x, pts[0].z - pts[1].z).normalized;
                Vector2 dEnd = new Vector2(pts[pts.Length - 1].x - pts[pts.Length - 2].x, pts[pts.Length - 1].z - pts[pts.Length - 2].z).normalized;
                RecordPortal(new SpatialNodeKey2D(pts[0]), dStart);
                RecordPortal(new SpatialNodeKey2D(pts[pts.Length - 1]), dEnd);
            }

            void RecordPortal(SpatialNodeKey2D key, Vector2 outDir)
            {
                if (portalInfos.TryGetValue(key, out var cur))
                {
                    portalInfos[key] = (cur.count + 1, cur.outDir);
                }
                else
                {
                    portalInfos[key] = (1, outDir);
                }
            }

            var keyByIdx = new SpatialNodeKey2D[approachAdj.Count];
            foreach (var kv in keyToIdx)
            {
                keyByIdx[kv.Value] = kv.Key;
            }

            int verifiedPortals = 0;
            foreach (var kv in portalInfos)
            {
                if (kv.Value.count != 1) continue;
                if (!keyToIdx.TryGetValue(kv.Key, out int curIdx)) return false;

                Vector2 curDir = kv.Value.outDir;
                float accum = 0f;
                var visited = new HashSet<int> { curIdx };

                while (accum < requiredClearMeters)
                {
                    if (accum > 0.01f && approachDeg.TryGetValue(keyByIdx[curIdx], out int deg) && deg >= 3)
                    {
                        return false;
                    }

                    bool foundCollinear = false;
                    var edges = approachAdj[curIdx];
                    for (int i = 0; i < edges.Count; i++)
                    {
                        var edge = edges[i];
                        if (visited.Contains(edge.next)) continue;
                        if (Vector2.Angle(curDir, edge.dir) < MaxCollinearRampAngleDeg)
                        {
                            visited.Add(edge.next);
                            accum += edge.len;
                            curDir = edge.dir;
                            curIdx = edge.next;
                            foundCollinear = true;
                            break;
                        }
                    }

                    if (!foundCollinear)
                    {
                        return false;
                    }
                }

                verifiedPortals++;
            }

            return verifiedPortals >= 2;
        }

        private static float ComputePolylineLength2D(Vector3[] pts)
        {
            if (pts == null || pts.Length < 2) return 0f;
            float sum = 0f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                sum += Vector2.Distance(new Vector2(pts[i].x, pts[i].z), new Vector2(pts[i + 1].x, pts[i + 1].z));
            }
            return sum;
        }

        private static void ComputeValidatedStructureOffsets(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int[][] roadVertexIndices,
            List<Vector2> vertPosXZ,
            List<List<GraphEdge>> vertAdj,
            int vCount,
            float[] solvedGroundY,
            float clampedGrade,
            out float[] bridgeOffsets,
            out float[] tunnelOffsets)
        {
            bridgeOffsets = new float[vCount];
            tunnelOffsets = new float[vCount];

            // Precompute exact intersection underY interpolation for kept viaducts (>= 25m & >= 35m collinear approaches)
            var bridgeRequiredLift = new Dictionary<int, float>();
            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                if (!road.IsBridge && road.Layer <= 0) continue;

                float reqLift = MinViaductClearanceMeters * Mathf.Max(1, road.Layer);
                int[] brIdx = roadVertexIndices[r];

                for (int o = 0; o < roads.Count; o++)
                {
                    if (o == r) continue;
                    var other = roads[o];
                    if (other.IsBridge || other.Layer > 0) continue;

                    int[] oIdx = roadVertexIndices[o];
                    for (int i = 0; i < road.Points.Length - 1; i++)
                    {
                        Vector2 a0 = new Vector2(road.Points[i].x, road.Points[i].z);
                        Vector2 a1 = new Vector2(road.Points[i + 1].x, road.Points[i + 1].z);

                        for (int j = 0; j < other.Points.Length - 1; j++)
                        {
                            Vector2 b0 = new Vector2(other.Points[j].x, other.Points[j].z);
                            Vector2 b1 = new Vector2(other.Points[j + 1].x, other.Points[j + 1].z);

                            if ((a0 - b0).sqrMagnitude < 0.04f || (a0 - b1).sqrMagnitude < 0.04f ||
                                (a1 - b0).sqrMagnitude < 0.04f || (a1 - b1).sqrMagnitude < 0.04f)
                            {
                                continue;
                            }

                            if (TrySegmentsCross2DWithParams(a0, a1, b0, b1, out float tBridge, out float uUnder))
                            {
                                float underY = Mathf.Lerp(solvedGroundY[oIdx[j]], solvedGroundY[oIdx[j + 1]], uUnder);
                                float bridgeBaseY = Mathf.Lerp(solvedGroundY[brIdx[i]], solvedGroundY[brIdx[i + 1]], tBridge);
                                float clearanceDiff = (underY + MinViaductClearanceMeters * Mathf.Max(1, road.Layer)) - bridgeBaseY;
                                if (clearanceDiff > reqLift)
                                {
                                    reqLift = clearanceDiff;
                                }
                            }
                        }
                    }
                }

                bridgeRequiredLift[r] = reqLift;
            }

            if (bridgeRequiredLift.Count > 0)
            {
                var seedDist = new float[vCount];
                var targetOffset = new float[vCount];
                var rampLen = new float[vCount];
                var dirAtVertex = new Vector2[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    seedDist[i] = float.MaxValue;
                    rampLen[i] = MinCollinearFreeRampMeters;
                }

                var queue = new List<int>(64);
                foreach (var kv in bridgeRequiredLift)
                {
                    int r = kv.Key;
                    float targetLift = kv.Value;
                    float reqRampLen = Mathf.Max(MinCollinearFreeRampMeters, targetLift / Mathf.Max(0.05f, clampedGrade));
                    int[] indices = roadVertexIndices[r];

                    for (int i = 0; i < indices.Length; i++)
                    {
                        int v = indices[i];
                        seedDist[v] = 0f;
                        targetOffset[v] = Mathf.Max(targetOffset[v], targetLift);
                        rampLen[v] = Mathf.Max(rampLen[v], reqRampLen);
                        if (i == 0 && indices.Length >= 2)
                        {
                            dirAtVertex[v] = (vertPosXZ[indices[0]] - vertPosXZ[indices[1]]).normalized;
                        }
                        else if (i == indices.Length - 1 && indices.Length >= 2)
                        {
                            dirAtVertex[v] = (vertPosXZ[indices[indices.Length - 1]] - vertPosXZ[indices[indices.Length - 2]]).normalized;
                        }
                        queue.Add(v);
                    }
                }

                PropagateCollinearRampField(vertPosXZ, vertAdj, vCount, queue, seedDist, targetOffset, rampLen, dirAtVertex, skipTunnels: true);
                for (int v = 0; v < vCount; v++)
                {
                    if (seedDist[v] <= rampLen[v])
                    {
                        bridgeOffsets[v] = targetOffset[v] * EvaluateEasedRamp(seedDist[v], rampLen[v]);
                    }
                }
            }

            bool hasAnyKeptTunnel = false;
            for (int r = 0; r < roads.Count; r++)
            {
                if (roads[r].IsTunnel || roads[r].Layer < 0) { hasAnyKeptTunnel = true; break; }
            }

            if (hasAnyKeptTunnel)
            {
                var seedDist = new float[vCount];
                var targetDepth = new float[vCount];
                var rampLen = new float[vCount];
                var dirAtVertex = new Vector2[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    seedDist[i] = float.MaxValue;
                    rampLen[i] = MinTunnelBothSidesRampMeters;
                }

                var queue = new List<int>(64);
                float reqRamp = Mathf.Max(MinTunnelBothSidesRampMeters, TunnelDepthMeters / Mathf.Max(0.05f, clampedGrade));
                for (int r = 0; r < roads.Count; r++)
                {
                    var road = roads[r];
                    if (!road.IsTunnel && road.Layer >= 0) continue;
                    int[] indices = roadVertexIndices[r];
                    float depth = TunnelDepthMeters * Mathf.Max(1, Mathf.Abs(road.Layer));

                    for (int i = 0; i < indices.Length; i++)
                    {
                        int v = indices[i];
                        seedDist[v] = 0f;
                        targetDepth[v] = Mathf.Max(targetDepth[v], depth);
                        rampLen[v] = Mathf.Max(rampLen[v], reqRamp);
                        if (i == 0 && indices.Length >= 2)
                        {
                            dirAtVertex[v] = (vertPosXZ[indices[0]] - vertPosXZ[indices[1]]).normalized;
                        }
                        else if (i == indices.Length - 1 && indices.Length >= 2)
                        {
                            dirAtVertex[v] = (vertPosXZ[indices[indices.Length - 1]] - vertPosXZ[indices[indices.Length - 2]]).normalized;
                        }
                        queue.Add(v);
                    }
                }

                PropagateCollinearRampField(vertPosXZ, vertAdj, vCount, queue, seedDist, targetDepth, rampLen, dirAtVertex, skipTunnels: false);
                for (int v = 0; v < vCount; v++)
                {
                    if (seedDist[v] <= rampLen[v])
                    {
                        tunnelOffsets[v] = -targetDepth[v] * EvaluateEasedRamp(seedDist[v], rampLen[v]);
                    }
                }
            }
        }

        private static void PropagateCollinearRampField(
            List<Vector2> vertPosXZ,
            List<List<GraphEdge>> vertAdj,
            int vCount,
            List<int> queue,
            float[] seedDist,
            float[] targetMag,
            float[] rampLen,
            Vector2[] dirAtVertex,
            bool skipTunnels)
        {
            var visited = new bool[vCount];
            while (queue.Count > 0)
            {
                int bestIdx = -1;
                float bestVal = -1f;
                for (int i = 0; i < queue.Count; i++)
                {
                    int cand = queue[i];
                    if (visited[cand]) continue;
                    float candMag = targetMag[cand] * EvaluateEasedRamp(seedDist[cand], rampLen[cand]);
                    if (candMag > bestVal)
                    {
                        bestVal = candMag;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0) break;
                int u = queue[bestIdx];
                queue.RemoveAt(bestIdx);
                if (visited[u]) continue;
                visited[u] = true;

                float curMaxDist = rampLen[u];
                if (seedDist[u] >= curMaxDist) continue;

                // Stop immediately at any junction with degree >= 3 outside structure interior (no bleed onto cross streets)
                List<GraphEdge> edges = vertAdj[u];
                if (seedDist[u] > 0.01f && edges.Count >= 3) continue;

                Vector2 curDir = dirAtVertex[u];
                if (curDir.sqrMagnitude < 1e-4f) continue;

                for (int k = 0; k < edges.Count; k++)
                {
                    GraphEdge e = edges[k];
                    if (skipTunnels && e.IsTunnel) continue;
                    if (!skipTunnels && e.IsBridge) continue;

                    Vector2 edgeDir = (vertPosXZ[e.ToVertex] - vertPosXZ[u]).normalized;
                    if (Vector2.Angle(curDir, edgeDir) >= MaxCollinearRampAngleDeg) continue;

                    float nd = seedDist[u] + e.Length2D;
                    if (nd > curMaxDist) continue;

                    // Halt before stepping into a degree >= 3 junction closer than 35m
                    if (nd < MinCollinearFreeRampMeters && vertAdj[e.ToVertex].Count >= 3) continue;

                    float propMag = targetMag[u] * EvaluateEasedRamp(nd, curMaxDist);
                    float existingMag = targetMag[e.ToVertex] * EvaluateEasedRamp(seedDist[e.ToVertex], rampLen[e.ToVertex]);
                    if (propMag > existingMag)
                    {
                        seedDist[e.ToVertex] = nd;
                        targetMag[e.ToVertex] = targetMag[u];
                        rampLen[e.ToVertex] = curMaxDist;
                        dirAtVertex[e.ToVertex] = edgeDir;
                        queue.Add(e.ToVertex);
                    }
                }
            }
        }

        private static bool TrySegmentsCross2DWithParams(
            Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1,
            out float tOnA, out float uOnB)
        {
            tOnA = 0f;
            uOnB = 0f;
            Vector2 r = a1 - a0;
            Vector2 s = b1 - b0;
            float denom = r.x * s.y - r.y * s.x;
            if (Mathf.Abs(denom) < 1e-5f) return false;

            Vector2 qp = b0 - a0;
            float t = (qp.x * s.y - qp.y * s.x) / denom;
            float u = (qp.x * r.y - qp.y * r.x) / denom;
            if (t >= 0.02f && t <= 0.98f && u >= 0.02f && u <= 0.98f)
            {
                tOnA = t;
                uOnB = u;
                return true;
            }
            return false;
        }

        private static bool PolylinesActuallyCross2D(Vector3[] aPts, Vector3[] bPts)
        {
            for (int i = 0; i < aPts.Length - 1; i++)
            {
                Vector2 a0 = new Vector2(aPts[i].x, aPts[i].z);
                Vector2 a1 = new Vector2(aPts[i + 1].x, aPts[i + 1].z);

                for (int j = 0; j < bPts.Length - 1; j++)
                {
                    Vector2 b0 = new Vector2(bPts[j].x, bPts[j].z);
                    Vector2 b1 = new Vector2(bPts[j + 1].x, bPts[j + 1].z);

                    if ((a0 - b0).sqrMagnitude < 0.04f || (a0 - b1).sqrMagnitude < 0.04f ||
                        (a1 - b0).sqrMagnitude < 0.04f || (a1 - b1).sqrMagnitude < 0.04f)
                    {
                        continue;
                    }

                    if (TrySegmentsCross2DWithParams(a0, a1, b0, b1, out _, out _))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Generates seamless mitered extruded concrete bridge decks, outer-only guardrails,
        /// piers (~20m), continuous tunnel retaining walls, and overhead slabs ONLY when
        /// <paramref name="reliefMode"/> is <see cref="LuandaGeoJsonRoadImporter.MapReliefMode.ReliefWithStructures"/>
        /// and structures passed >= 25m + 35m collinear validation.
        /// </summary>
        public static StructuresBuildReport BuildBridgesAndTunnels(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            LuandaGeoJsonRoadImporter.MapReliefMode reliefMode = LuandaGeoJsonRoadImporter.MapReliefMode.FlatBase)
        {
            if (reliefMode != LuandaGeoJsonRoadImporter.MapReliefMode.ReliefWithStructures)
            {
                return default;
            }

            var root = new GameObject("Luanda_BridgesAndTunnels");
            root.isStatic = false;

            var concreteWithColAcc = new LuandaGeoJsonRoadImporter.ChunkAccumulator();
            int chunkCounter = 0;
            int viaductCount = 0;
            int tunnelCount = 0;
            int pillarCount = 0;

            var unitMitersByRoad = new Vector3[roads.Count][];
            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                if (pts == null || pts.Length < 2) continue;
                var miters = new Vector3[pts.Length];
                for (int i = 0; i < pts.Length; i++)
                {
                    miters[i] = LuandaGeoJsonRoadImporter.ComputeMiterRight(pts, i, 1f);
                }
                unitMitersByRoad[r] = miters;
            }

            for (int r = 0; r < roads.Count; r++)
            {
                var road = roads[r];
                Vector3[] pts = road.Points;
                float[] offsets = road.StructureOffsets;
                float[] surfGround = road.SurfaceGroundYs;
                Vector3[] unitMiters = unitMitersByRoad[r];
                if (pts == null || pts.Length < 2 || offsets == null || surfGround == null || unitMiters == null)
                {
                    continue;
                }

                bool isBridge = road.IsBridge || road.Layer > 0;
                bool isTunnel = road.IsTunnel || road.Layer < 0;
                if (isBridge) viaductCount++;
                if (isTunnel) tunnelCount++;

                float halfW = road.WidthMeters * 0.5f;
                int count = pts.Length;

                EmitContinuousDeckSpans(
                    concreteWithColAcc, root.transform, road, unitMiters, isBridge, ViaductDeckThicknessMeters,
                    mats.BuildingConcrete, ref chunkCounter);

                EmitContinuousParapets(
                    concreteWithColAcc, root.transform, roads, r, unitMiters, ViaductDeckThicknessMeters,
                    mats.Curb, ref chunkCounter);

                float accumPillarDist = PillarSpacingMeters * 0.5f;
                bool placedBridgeMidPillar = false;

                for (int i = 0; i < count - 1; i++)
                {
                    float avgOffset = 0.5f * (offsets[i] + offsets[i + 1]);
                    if (avgOffset < 1.50f) continue;

                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    Vector2 flatDelta = new Vector2(b.x - a.x, b.z - a.z);
                    float segLen2D = flatDelta.magnitude;
                    if (segLen2D < 0.25f) continue;

                    Vector3 flatFwd = new Vector3(flatDelta.x / segLen2D, 0f, flatDelta.y / segLen2D);
                    Vector3 right = new Vector3(flatFwd.z, 0f, -flatFwd.x);

                    float cursor = 0f;
                    if (isBridge && !placedBridgeMidPillar && i == (count - 1) / 2)
                    {
                        placedBridgeMidPillar = true;
                        Vector3 mid = Vector3.Lerp(a, b, 0.5f);
                        pillarCount += EmitSafeBridgePiers(
                            concreteWithColAcc, root.transform, mid, right, halfW,
                            avgOffset, ViaductDeckThicknessMeters, terrainCtx, roads, r, mats.Curb, ref chunkCounter);
                    }

                    while (cursor + (PillarSpacingMeters - accumPillarDist) <= segLen2D)
                    {
                        cursor += PillarSpacingMeters - accumPillarDist;
                        accumPillarDist = 0f;
                        float t = cursor / segLen2D;
                        Vector3 station = Vector3.Lerp(a, b, t);
                        pillarCount += EmitSafeBridgePiers(
                            concreteWithColAcc, root.transform, station, right, halfW,
                            Mathf.Lerp(offsets[i], offsets[i + 1], t),
                            ViaductDeckThicknessMeters, terrainCtx, roads, r, mats.Curb, ref chunkCounter);
                    }
                    accumPillarDist += segLen2D - cursor;
                }

                if (isTunnel)
                {
                    EmitContinuousTunnelWalls(
                        concreteWithColAcc, root.transform, roads, r, unitMiters, isTunnel,
                        mats.Curb, ref chunkCounter);

                    if (!HasOverheadBridgeDeckCoveringSegment(road, roads, r))
                    {
                        EmitContinuousTunnelRoofSlab(
                            concreteWithColAcc, root.transform, road, unitMiters, mats.BuildingConcrete, ref chunkCounter);
                    }
                }
            }

            int drawCallsBefore = chunkCounter;
            FlushNonStaticChunk(concreteWithColAcc, root.transform, "Structures_Concrete_Col", mats.Curb, true, ref chunkCounter);
            return new StructuresBuildReport(viaductCount, tunnelCount, pillarCount, chunkCounter - drawCallsBefore);
        }

        private static void EmitContinuousDeckSpans(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            LuandaGeoJsonRoadImporter.RoadFeatureData road,
            Vector3[] unitMiters,
            bool isBridge,
            float deckThickness,
            Material mat,
            ref int chunkCounter)
        {
            Vector3[] pts = road.Points;
            float[] offsets = road.StructureOffsets;
            int count = pts.Length;

            var emitSeg = new bool[count - 1];
            bool anySeg = false;
            for (int i = 0; i < count - 1; i++)
            {
                float avgOff = 0.5f * (offsets[i] + offsets[i + 1]);
                emitSeg[i] = isBridge || avgOff >= 0.24f;
                if (emitSeg[i]) anySeg = true;
            }

            if (!anySeg) return;

            int segIdx = 0;
            while (segIdx < count - 1)
            {
                if (!emitSeg[segIdx])
                {
                    segIdx++;
                    continue;
                }

                int s = segIdx;
                while (segIdx < count - 1 && emitSeg[segIdx]) segIdx++;
                int e = segIdx;

                int n = (e - s) + 1;
                var topPts = new Vector3[n];
                var spanMiters = new Vector3[n];
                var widths = new float[n];
                var heights = new float[n];

                for (int k = 0; k < n; k++)
                {
                    int src = s + k;
                    float rampT = Mathf.Clamp01((offsets[src] - 0.15f) / 0.75f);
                    topPts[k] = pts[src] - Vector3.up * 0.035f;
                    spanMiters[k] = unitMiters[src];
                    widths[k] = road.WidthMeters + Mathf.Lerp(0.10f, 0.56f, rampT);
                    heights[k] = Mathf.Lerp(0.18f, deckThickness, rampT);
                }

                Mesh beam = BuildContinuousSweptBeam(topPts, spanMiters, widths, heights);
                AddNonStaticChunk(acc, beam, parent, "Viaduct_Structure_Col", mat, true, ref chunkCounter);
            }
        }

        private static void EmitContinuousParapets(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfIdx,
            Vector3[] unitMiters,
            float deckThickness,
            Material mat,
            ref int chunkCounter)
        {
            var road = roads[selfIdx];
            Vector3[] pts = road.Points;
            float[] offsets = road.StructureOffsets;
            int count = pts.Length;
            float halfW = road.WidthMeters * 0.5f;
            float lateralCenterOffset = halfW + 0.22f;

            for (int side = -1; side <= 1; side += 2)
            {
                var emitNode = new bool[count];
                for (int i = 0; i < count; i++)
                {
                    if (offsets[i] < 0.48f) continue;

                    Vector3 lateralAnchor = pts[i] + unitMiters[i] * (side * (halfW + 0.26f));
                    if (IsProbeInsideSameLevelRoad(lateralAnchor, pts[i].y, roads, selfIdx, lateralMargin: 0.65f, maxVertDiff: 2.2f))
                    {
                        continue;
                    }

                    emitNode[i] = true;
                }

                int idx = 0;
                while (idx < count)
                {
                    if (!emitNode[idx])
                    {
                        idx++;
                        continue;
                    }

                    int s = idx;
                    while (idx < count && emitNode[idx]) idx++;
                    int e = idx - 1;
                    if (e - s < 1) continue;

                    int n = (e - s) + 1;
                    var topPts = new Vector3[n];
                    var spanMiters = new Vector3[n];
                    var widths = new float[n];
                    var heights = new float[n];

                    for (int k = 0; k < n; k++)
                    {
                        int src = s + k;
                        bool taperStart = k == 0 && n >= 3 && offsets[s] < 2.2f;
                        bool taperEnd = k == n - 1 && n >= 3 && offsets[e] < 2.2f;
                        float topRise = (taperStart || taperEnd) ? 0.24f : GuardrailHeightMeters;
                        float rampT = Mathf.Clamp01((offsets[src] - 0.15f) / 0.75f);
                        float underThick = Mathf.Lerp(0.18f, deckThickness, rampT);

                        topPts[k] = pts[src] + unitMiters[src] * (side * lateralCenterOffset) + Vector3.up * topRise;
                        spanMiters[k] = unitMiters[src];
                        widths[k] = GuardrailWidthMeters;
                        heights[k] = topRise + underThick - 0.035f;
                    }

                    Mesh beam = BuildContinuousSweptBeam(topPts, spanMiters, widths, heights);
                    AddNonStaticChunk(acc, beam, parent, "Viaduct_Structure_Col", mat, true, ref chunkCounter);
                }
            }
        }

        private static void EmitContinuousTunnelWalls(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfIdx,
            Vector3[] unitMiters,
            bool isTunnel,
            Material mat,
            ref int chunkCounter)
        {
            var road = roads[selfIdx];
            Vector3[] pts = road.Points;
            float[] offsets = road.StructureOffsets;
            float[] surfGround = road.SurfaceGroundYs;
            int count = pts.Length;
            float halfW = road.WidthMeters * 0.5f;
            float wallCenterOffset = halfW + 0.30f;

            for (int side = -1; side <= 1; side += 2)
            {
                var emitNode = new bool[count];
                var nodeTopY = new float[count];

                for (int i = 0; i < count; i++)
                {
                    if (!isTunnel && offsets[i] > -0.35f) continue;

                    Vector3 wallCenter = pts[i] + unitMiters[i] * (side * wallCenterOffset);
                    if (IsProbeInsideSameLevelRoad(wallCenter, pts[i].y, roads, selfIdx, lateralMargin: 0.45f, maxVertDiff: 1.5f))
                    {
                        continue;
                    }

                    float topY = surfGround[i] + 0.16f;
                    if (TryFindMinimumOverheadRoadY(wallCenter, pts[i].y + 1.6f, roads, selfIdx, 0.70f, out float minOverheadY))
                    {
                        topY = Mathf.Min(topY, minOverheadY - 0.12f);
                    }

                    float botY = pts[i].y - 0.35f;
                    if (topY - botY < 0.70f) continue;

                    emitNode[i] = true;
                    nodeTopY[i] = topY;
                }

                int idx = 0;
                while (idx < count)
                {
                    if (!emitNode[idx])
                    {
                        idx++;
                        continue;
                    }

                    int s = idx;
                    while (idx < count && emitNode[idx]) idx++;
                    int e = idx - 1;
                    if (e - s < 1) continue;

                    int n = (e - s) + 1;
                    var topPts = new Vector3[n];
                    var spanMiters = new Vector3[n];
                    var widths = new float[n];
                    var heights = new float[n];

                    for (int k = 0; k < n; k++)
                    {
                        int src = s + k;
                        float botY = pts[src].y - 0.35f;
                        bool taperEnd = (k == 0 || k == n - 1) && n >= 3 && offsets[src] > -1.2f;
                        float yTop = taperEnd ? Mathf.Max(pts[src].y + 0.05f, nodeTopY[src] - 0.14f) : nodeTopY[src];
                        Vector3 wallCenter = pts[src] + unitMiters[src] * (side * wallCenterOffset);
                        topPts[k] = new Vector3(wallCenter.x, yTop, wallCenter.z);
                        spanMiters[k] = unitMiters[src];
                        widths[k] = TunnelWallWidthMeters;
                        heights[k] = Mathf.Max(0.42f, yTop - botY);
                    }

                    Mesh wallBeam = BuildContinuousSweptBeam(topPts, spanMiters, widths, heights);
                    AddNonStaticChunk(acc, wallBeam, parent, "Tunnel_Structure_Col", mat, true, ref chunkCounter);
                }
            }
        }

        private static void EmitContinuousTunnelRoofSlab(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            LuandaGeoJsonRoadImporter.RoadFeatureData road,
            Vector3[] unitMiters,
            Material mat,
            ref int chunkCounter)
        {
            Vector3[] pts = road.Points;
            float[] surfGround = road.SurfaceGroundYs;
            int count = pts.Length;
            if (count < 2) return;

            var topPts = new Vector3[count];
            var widths = new float[count];
            var heights = new float[count];

            for (int i = 0; i < count; i++)
            {
                topPts[i] = new Vector3(pts[i].x, surfGround[i] - 0.055f, pts[i].z);
                widths[i] = road.WidthMeters + 0.65f;
                heights[i] = TunnelRoofThicknessMeters;
            }

            Mesh roof = BuildContinuousSweptBeam(topPts, unitMiters, widths, heights);
            AddNonStaticChunk(acc, roof, parent, "Tunnel_Roof_Col", mat, true, ref chunkCounter);
        }

        private static bool HasOverheadBridgeDeckCoveringSegment(
            LuandaGeoJsonRoadImporter.RoadFeatureData tunnelRoad,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> allRoads,
            int selfIdx)
        {
            for (int o = 0; o < allRoads.Count; o++)
            {
                if (o == selfIdx) continue;
                var other = allRoads[o];
                if (!other.IsBridge && other.Layer <= 0) continue;
                if (PolylinesActuallyCross2D(tunnelRoad.Points, other.Points))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsProbeInsideSameLevelRoad(
            Vector3 probe,
            float refY,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfRoadIdx,
            float lateralMargin,
            float maxVertDiff)
        {
            Vector2 p2 = new Vector2(probe.x, probe.z);
            for (int r = 0; r < roads.Count; r++)
            {
                if (r == selfRoadIdx) continue;
                var other = roads[r];
                float threshold = other.WidthMeters * 0.5f + lateralMargin;
                float thresholdSq = threshold * threshold;
                Vector3[] oPts = other.Points;

                for (int i = 0; i < oPts.Length - 1; i++)
                {
                    Vector2 a2 = new Vector2(oPts[i].x, oPts[i].z);
                    Vector2 b2 = new Vector2(oPts[i + 1].x, oPts[i + 1].z);
                    Vector2 ab2 = b2 - a2;
                    float lenSq = ab2.sqrMagnitude;
                    float t = lenSq > 1e-4f ? Mathf.Clamp01(Vector2.Dot(p2 - a2, ab2) / lenSq) : 0f;
                    Vector3 closest3 = Vector3.Lerp(oPts[i], oPts[i + 1], t);

                    if (Mathf.Abs(closest3.y - refY) > maxVertDiff) continue;
                    Vector2 delta = p2 - new Vector2(closest3.x, closest3.z);
                    if (delta.sqrMagnitude < thresholdSq)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryFindMinimumOverheadRoadY(
            Vector3 probe,
            float minOverheadY,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfRoadIdx,
            float lateralMargin,
            out float lowestY)
        {
            lowestY = float.MaxValue;
            Vector2 p2 = new Vector2(probe.x, probe.z);

            for (int r = 0; r < roads.Count; r++)
            {
                if (r == selfRoadIdx) continue;
                var other = roads[r];
                float threshold = other.WidthMeters * 0.5f + lateralMargin;
                float thresholdSq = threshold * threshold;
                Vector3[] oPts = other.Points;

                for (int i = 0; i < oPts.Length - 1; i++)
                {
                    Vector2 a2 = new Vector2(oPts[i].x, oPts[i].z);
                    Vector2 b2 = new Vector2(oPts[i + 1].x, oPts[i + 1].z);
                    Vector2 ab2 = b2 - a2;
                    float lenSq = ab2.sqrMagnitude;
                    float t = lenSq > 1e-4f ? Mathf.Clamp01(Vector2.Dot(p2 - a2, ab2) / lenSq) : 0f;
                    Vector3 closest = Vector3.Lerp(oPts[i], oPts[i + 1], t);
                    if (closest.y < minOverheadY) continue;

                    Vector2 delta = p2 - new Vector2(closest.x, closest.z);
                    if (delta.sqrMagnitude < thresholdSq && closest.y < lowestY)
                    {
                        lowestY = closest.y;
                    }
                }
            }

            return lowestY < float.MaxValue;
        }

        private static Mesh BuildContinuousSweptBeam(
            Vector3[] topCenterStations,
            Vector3[] unitMiterRights,
            float[] widths,
            float[] heightsDown)
        {
            int n = topCenterStations.Length;
            var tl = new Vector3[n];
            var tr = new Vector3[n];
            var bl = new Vector3[n];
            var br = new Vector3[n];

            for (int i = 0; i < n; i++)
            {
                float hw = widths[i] * 0.5f;
                Vector3 rVec = unitMiterRights[i] * hw;
                Vector3 down = Vector3.down * heightsDown[i];
                tl[i] = topCenterStations[i] - rVec;
                tr[i] = topCenterStations[i] + rVec;
                bl[i] = tl[i] + down;
                br[i] = tr[i] + down;
            }

            var verts = new List<Vector3>((n - 1) * 16 + 8);
            var norms = new List<Vector3>((n - 1) * 16 + 8);
            var uvs = new List<Vector2>((n - 1) * 16 + 8);
            var tris = new List<int>((n - 1) * 24 + 12);

            void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal, float u0, float u1)
            {
                int vIdx = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
                norms.Add(normal); norms.Add(normal); norms.Add(normal); norms.Add(normal);
                uvs.Add(new Vector2(0f, u0));
                uvs.Add(new Vector2(0f, u1));
                uvs.Add(new Vector2(1f, u1));
                uvs.Add(new Vector2(1f, u0));
                tris.Add(vIdx); tris.Add(vIdx + 1); tris.Add(vIdx + 2);
                tris.Add(vIdx); tris.Add(vIdx + 2); tris.Add(vIdx + 3);
            }

            float dist = 0f;
            for (int i = 0; i < n - 1; i++)
            {
                float segLen = Vector3.Distance(topCenterStations[i], topCenterStations[i + 1]);
                float u0 = dist / 4f;
                dist += segLen;
                float u1 = dist / 4f;

                Vector3 fwd = (topCenterStations[i + 1] - topCenterStations[i]);
                if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
                else fwd.Normalize();

                Vector3 avgRight = (unitMiterRights[i] + unitMiterRights[i + 1]);
                if (avgRight.sqrMagnitude < 1e-6f) avgRight = Vector3.right;
                else avgRight.Normalize();

                Vector3 topNorm = Vector3.Cross(fwd, avgRight).normalized;
                if (topNorm.y < 0f) topNorm = -topNorm;

                AddQuad(tl[i], tl[i + 1], tr[i + 1], tr[i], topNorm, u0, u1);
                AddQuad(bl[i], br[i], br[i + 1], bl[i + 1], -topNorm, u0, u1);
                AddQuad(bl[i], bl[i + 1], tl[i + 1], tl[i], -avgRight, u0, u1);
                AddQuad(tr[i], tr[i + 1], br[i + 1], br[i], avgRight, u0, u1);
            }

            Vector3 startFwd = (topCenterStations[1] - topCenterStations[0]).normalized;
            if (startFwd.sqrMagnitude < 1e-4f) startFwd = Vector3.forward;
            AddQuad(bl[0], tl[0], tr[0], br[0], -startFwd, 0f, 1f);

            Vector3 endFwd = (topCenterStations[n - 1] - topCenterStations[n - 2]).normalized;
            if (endFwd.sqrMagnitude < 1e-4f) endFwd = Vector3.forward;
            AddQuad(br[n - 1], tr[n - 1], tl[n - 1], bl[n - 1], endFwd, 0f, 1f);

            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int EmitSafeBridgePiers(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            Vector3 deckCenter,
            Vector3 right,
            float halfW,
            float offsetAboveTerrain,
            float deckThickness,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfRoadIdx,
            Material mat,
            ref int chunkCounter)
        {
            if (offsetAboveTerrain < 1.35f) return 0;

            float soffitY = deckCenter.y - deckThickness - 0.03f;
            float baseOffset = halfW * 0.62f;
            bool leftOk = TryFindSafeLateralPierOffset(deckCenter, -right, baseOffset, roads, selfRoadIdx, out float leftLat);
            bool rightOk = TryFindSafeLateralPierOffset(deckCenter, right, baseOffset, roads, selfRoadIdx, out float rightLat);

            int placed = 0;
            Vector3 leftPos = deckCenter - right * leftLat;
            Vector3 rightPos = deckCenter + right * rightLat;

            if (leftOk)
            {
                EmitSingleColumn(acc, parent, leftPos, soffitY, terrainCtx, mat, ref chunkCounter, ref placed);
            }
            if (rightOk)
            {
                EmitSingleColumn(acc, parent, rightPos, soffitY, terrainCtx, mat, ref chunkCounter, ref placed);
            }

            if (leftOk && rightOk && Mathf.Max(leftLat, rightLat) > halfW + 0.35f)
            {
                Vector3 capA = new Vector3(leftPos.x, soffitY, leftPos.z);
                Vector3 capB = new Vector3(rightPos.x, soffitY, rightPos.z);
                Vector3 dir = (capB - capA).normalized;
                Vector3 ortho = Vector3.Cross(Vector3.up, dir).normalized;
                Mesh cap = BuildContinuousSweptBeam(
                    new[] { capA - dir * 0.50f, capB + dir * 0.50f },
                    new[] { ortho, ortho },
                    new[] { 0.88f, 0.88f },
                    new[] { 0.54f, 0.54f });
                AddNonStaticChunk(acc, cap, parent, "Viaduct_Structure_Col", mat, true, ref chunkCounter);
            }

            return placed;
        }

        private static bool TryFindSafeLateralPierOffset(
            Vector3 center,
            Vector3 lateralDir,
            float initialDist,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfRoadIdx,
            out float safeDist)
        {
            for (float d = initialDist; d <= initialDist + 14.0f; d += 1.5f)
            {
                Vector3 probe = center + lateralDir * d;
                if (!OverlapsAnyRoadOrTunnel(probe, roads, selfRoadIdx))
                {
                    safeDist = d;
                    return true;
                }
            }
            safeDist = initialDist;
            return false;
        }

        private static bool OverlapsAnyRoadOrTunnel(
            Vector3 probe,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            int selfRoadIdx)
        {
            var p2 = new Vector2(probe.x, probe.z);
            for (int r = 0; r < roads.Count; r++)
            {
                if (r == selfRoadIdx) continue;
                var other = roads[r];
                bool otherIsTunnel = other.IsTunnel || other.Layer < 0;
                float extra = otherIsTunnel ? 1.85f : 1.25f;
                float clearance = other.WidthMeters * 0.5f + extra;

                Vector3[] pts = other.Points;
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector2 closest = ClosestPointOnSegment2D(p2, new Vector2(pts[i].x, pts[i].z), new Vector2(pts[i + 1].x, pts[i + 1].z));
                    if (Vector2.Distance(p2, closest) < clearance)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void EmitSingleColumn(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            Vector3 worldTopXZ,
            float soffitY,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            Material mat,
            ref int chunkCounter,
            ref int placed)
        {
            float groundY = terrainCtx.SampleWorldY(worldTopXZ.x, worldTopXZ.z) - 1.4f;
            float height = soffitY - groundY;
            if (height < 0.8f) return;

            Vector3 colCenter = new Vector3(worldTopXZ.x, groundY + height * 0.5f, worldTopXZ.z);
            Mesh box = LuandaGeoJsonRoadImporter.CreateTranslatedBoxMesh(colCenter, new Vector3(0.86f, height, 0.86f));
            AddNonStaticChunk(acc, box, parent, "Viaduct_Structure_Col", mat, true, ref chunkCounter);
            placed++;
        }

        private static float EvaluateEasedRamp(float distance, float totalLength)
        {
            if (distance <= 0f || totalLength <= 0.01f) return 1f;
            float t = Mathf.Clamp01(distance / totalLength);
            if (t >= 1f) return 0f;

            const float f = 0.22f;
            float denom = 1f - f;
            if (t < f)
            {
                return 1f - (t * t) / (2f * f * denom);
            }
            if (t > 1f - f)
            {
                float rem = 1f - t;
                return (rem * rem) / (2f * f * denom);
            }
            return 1f - (t - f * 0.5f) / denom;
        }

        private static Vector2 ClosestPointOnSegment2D(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq <= 1e-4f) return a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return a + ab * t;
        }

        private static Vector3[] SubdividePolyline(Vector3[] src, float maxStepMeters)
        {
            if (src == null || src.Length < 2) return src;

            var list = new List<Vector3>(src.Length * 2);
            list.Add(src[0]);

            for (int i = 1; i < src.Length; i++)
            {
                Vector3 a = src[i - 1];
                Vector3 b = src[i];
                float len2D = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                int steps = Mathf.Max(1, Mathf.CeilToInt(len2D / Mathf.Max(1.0f, maxStepMeters)));
                for (int s = 1; s <= steps; s++)
                {
                    list.Add(Vector3.Lerp(a, b, s / (float)steps));
                }
            }

            return list.ToArray();
        }

        private static void AddNonStaticChunk(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Mesh piece,
            Transform parent,
            string prefix,
            Material mat,
            bool withCollider,
            ref int chunkCounter)
        {
            if (piece == null) return;
            if (acc.PendingVertexCount + piece.vertexCount > 45000 && acc.PendingMeshes.Count > 0)
            {
                FlushNonStaticChunk(acc, parent, prefix, mat, withCollider, ref chunkCounter);
            }
            acc.PendingMeshes.Add(piece);
            acc.PendingVertexCount += piece.vertexCount;
        }

        private static void FlushNonStaticChunk(
            LuandaGeoJsonRoadImporter.ChunkAccumulator acc,
            Transform parent,
            string prefix,
            Material mat,
            bool withCollider,
            ref int chunkCounter)
        {
            if (acc.PendingMeshes.Count == 0) return;

            var combine = new CombineInstance[acc.PendingMeshes.Count];
            for (int i = 0; i < acc.PendingMeshes.Count; i++)
            {
                combine[i] = new CombineInstance { mesh = acc.PendingMeshes[i], transform = Matrix4x4.identity };
            }

            var combined = new Mesh
            {
                indexFormat = IndexFormat.UInt16,
                name = $"{prefix}_{chunkCounter:00}"
            };
            combined.CombineMeshes(combine, mergeSubMeshes: true, useMatrices: false);
            combined.RecalculateBounds();

            for (int i = 0; i < acc.PendingMeshes.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(acc.PendingMeshes[i]);
            }
            acc.PendingMeshes.Clear();
            acc.PendingVertexCount = 0;

            AssetDatabase.CreateAsset(combined, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/{combined.name}.asset");

            var go = new GameObject(combined.name);
            go.transform.SetParent(parent, false);
            go.isStatic = false;
            go.AddComponent<MeshFilter>().sharedMesh = combined;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (withCollider)
            {
                go.AddComponent<MeshCollider>().sharedMesh = combined;
            }
            chunkCounter++;
        }
    }
}
