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
    /// Discovers all major perimeter road exits around Luanda's Circuito Central,
    /// builds/instantiates the reusable <c>LuandaRoadblockBarrier.prefab</c> right after
    /// the last accessible intersection or roundabout under <c>CircuitBorders_Temp</c>,
    /// wires <see cref="CircuitBoundaryTrigger"/> proximity notices, and extrudes
    /// collider-free visual Ghost Roads into <c>VistaTerrain_Backdrop</c>.
    /// </summary>
    internal static class LuandaCircuitBoundariesBuilder
    {
        public const string BarrierPrefabPath = "Assets/_Project/Prefabs/LuandaRoadblockBarrier.prefab";
        private const string BarrierMeshesFolder = "Assets/_Project/Prefabs/BarrierMeshes";
        private const string SignTexturePath = "Assets/_Project/Materials/Tex_Luanda_SignObrasGplEpal.png";
        private const string SignMaterialPath = "Assets/_Project/Materials/Mat_Luanda_SignGplEpal.mat";
        private const string OrangeConeMaterialPath = "Assets/_Project/Materials/Mat_Luanda_ConstructionOrange.mat";

        private const float DefaultGhostRoadLengthMeters = 210f;
        private const float MinDryLandClearanceMeters = 14f;

        internal enum FutureCorridorGroup
        {
            Viana = 0,
            Aeroporto = 1,
            Cacuaco = 2
        }

        internal readonly struct GhostRoadSegment
        {
            public readonly Vector3 Start;
            public readonly Vector3 End;
            public readonly float WidthMeters;

            public GhostRoadSegment(Vector3 start, Vector3 end, float widthMeters)
            {
                Start = start;
                End = end;
                WidthMeters = widthMeters;
            }
        }

        internal readonly struct BoundariesBuildReport
        {
            public readonly int TotalBarrierGates;
            public readonly int VianaGates;
            public readonly int AeroportoGates;
            public readonly int CacuacoGates;
            public readonly int GhostRoadCount;
            public readonly int GhostRoadDrawCalls;
            public readonly List<GhostRoadSegment> GhostSegments;
            public readonly List<(Vector2 center, float radius)> BarrierReservedZones;

            public BoundariesBuildReport(
                int totalGates,
                int vianaGates,
                int aeroportoGates,
                int cacuacoGates,
                int ghostRoadCount,
                int ghostRoadDrawCalls,
                List<GhostRoadSegment> ghostSegments,
                List<(Vector2 center, float radius)> reservedZones)
            {
                TotalBarrierGates = totalGates;
                VianaGates = vianaGates;
                AeroportoGates = aeroportoGates;
                CacuacoGates = cacuacoGates;
                GhostRoadCount = ghostRoadCount;
                GhostRoadDrawCalls = ghostRoadDrawCalls;
                GhostSegments = ghostSegments;
                BarrierReservedZones = reservedZones;
            }
        }

        private sealed class ExitTipCandidate
        {
            public LuandaGeoJsonRoadImporter.RoadFeatureData Road;
            public bool TipAtEnd;
            public Vector3 TipPos;
            public Vector3 OutwardDir;
            public Vector3 BarrierPos;
            public Vector3 BarrierForward;
            public float DistFromLastIntersection;
            public FutureCorridorGroup Corridor;
            public bool Merged;
        }

        private sealed class ExitGatePlan
        {
            public string GateName;
            public FutureCorridorGroup Corridor;
            public Vector3 CenterPos;
            public Vector3 Forward;
            public float SpanWidth;
            public float TriggerLeadMeters;
            public string HudMessage;
        }

        private readonly struct GraphNodeKey : IEquatable<GraphNodeKey>
        {
            public readonly int X;
            public readonly int Z;

            public GraphNodeKey(Vector3 pt)
            {
                X = Mathf.RoundToInt(pt.x * 2f);
                Z = Mathf.RoundToInt(pt.z * 2f);
            }

            public Vector2 ToVector2() => new Vector2(X * 0.5f, Z * 0.5f);

            public bool Equals(GraphNodeKey other) => X == other.X && Z == other.Z;
            public override bool Equals(object obj) => obj is GraphNodeKey other && Equals(other);
            public override int GetHashCode() => (X * 397) ^ Z;
        }

        private sealed class BarrierAssetsBundle
        {
            public GameObject Prefab;
            public Mesh NewJerseyConcreteMesh;
            public Mesh NewJerseyWarningMesh;
            public Mesh ConesOrangeMesh;
            public Mesh ConesWhiteMesh;
            public Material ConcreteMat;
            public Material RedWarningMat;
            public Material WhiteMat;
            public Material OrangeConeMat;
        }

        public static BoundariesBuildReport BuildCircuitBoundariesAndGhostRoads(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            Bounds roadBounds,
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx = null)
        {
            BarrierAssetsBundle assets = EnsureBarrierPrefabAndAssets(mats);
            List<ExitTipCandidate> candidates = DiscoverPerimeterExits(roads, roadBounds);
            List<ExitGatePlan> gatePlans = MergeDualCarriagewayGates(candidates);

            var bordersRoot = new GameObject("CircuitBorders_Temp");
            var vianaGroup = CreateChild(bordersRoot.transform, "Border_To_Viana", isStatic: false);
            var aeroportoGroup = CreateChild(bordersRoot.transform, "Border_To_Aeroporto", isStatic: false);
            var cacuacoGroup = CreateChild(bordersRoot.transform, "Border_To_Cacuaco", isStatic: false);

            var reservedZones = new List<(Vector2 center, float radius)>(gatePlans.Count);
            int vianaCount = 0;
            int aeroportoCount = 0;
            int cacuacoCount = 0;

            for (int i = 0; i < gatePlans.Count; i++)
            {
                ExitGatePlan gate = gatePlans[i];
                Transform groupParent = gate.Corridor switch
                {
                    FutureCorridorGroup.Viana => vianaGroup.transform,
                    FutureCorridorGroup.Aeroporto => aeroportoGroup.transform,
                    _ => cacuacoGroup.transform
                };

                InstantiateBarrierGate(gate, groupParent, assets);
                reservedZones.Add((new Vector2(gate.CenterPos.x, gate.CenterPos.z), gate.SpanWidth * 0.5f + 10f));

                switch (gate.Corridor)
                {
                    case FutureCorridorGroup.Viana: vianaCount++; break;
                    case FutureCorridorGroup.Aeroporto: aeroportoCount++; break;
                    default: cacuacoCount++; break;
                }
            }

            List<GhostRoadSegment> ghostSegments = BuildGhostRoads(candidates, mats, terrainCtx, out int ghostDrawCalls);

            return new BoundariesBuildReport(
                gatePlans.Count,
                vianaCount,
                aeroportoCount,
                cacuacoCount,
                ghostSegments.Count,
                ghostDrawCalls,
                ghostSegments,
                reservedZones);
        }

        private static List<ExitTipCandidate> DiscoverPerimeterExits(
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            Bounds roadBounds)
        {
            // Compute envelope over major arteries (TrunkPrimary/Secondary) so outlier rural tracks
            // do not push perimeter exit thresholds past Cacuaco, Ngola Kiluanje, Deolinda Rodrigues, or Samba.
            Bounds majorBounds = default;
            bool hasMajorBounds = false;
            for (int r = 0; r < roads.Count; r++)
            {
                var rd = roads[r];
                if (rd.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TertiaryUnclassified ||
                    rd.Points == null || rd.Points.Length == 0)
                {
                    continue;
                }
                for (int i = 0; i < rd.Points.Length; i++)
                {
                    if (!hasMajorBounds)
                    {
                        majorBounds = new Bounds(rd.Points[i], Vector3.zero);
                        hasMajorBounds = true;
                    }
                    else
                    {
                        majorBounds.Encapsulate(rd.Points[i]);
                    }
                }
            }
            if (!hasMajorBounds) majorBounds = roadBounds;

            // Build 2D spatial connectivity graph to locate dangling perimeter tips & last intersections.
            var neighbors = new Dictionary<GraphNodeKey, HashSet<GraphNodeKey>>(4096);
            var roadTouchesAtNode = new Dictionary<GraphNodeKey, int>(4096);

            for (int r = 0; r < roads.Count; r++)
            {
                Vector3[] pts = roads[r].Points;
                for (int i = 0; i < pts.Length; i++)
                {
                    var key = new GraphNodeKey(pts[i]);
                    if (!neighbors.TryGetValue(key, out HashSet<GraphNodeKey> set))
                    {
                        set = new HashSet<GraphNodeKey>();
                        neighbors[key] = set;
                    }

                    if (i > 0) set.Add(new GraphNodeKey(pts[i - 1]));
                    if (i < pts.Length - 1) set.Add(new GraphNodeKey(pts[i + 1]));

                    roadTouchesAtNode[key] = roadTouchesAtNode.TryGetValue(key, out int c) ? c + 1 : 1;
                }
            }

            var exits = new List<ExitTipCandidate>(32);

            for (int r = 0; r < roads.Count; r++)
            {
                LuandaGeoJsonRoadImporter.RoadFeatureData road = roads[r];
                if (road.IsRoundabout || road.IsBridge || road.IsTunnel) continue;

                bool isEligibleClass =
                    road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.TrunkPrimary ||
                    road.Hierarchy == LuandaGeoJsonRoadImporter.RoadHierarchyGroup.Secondary ||
                    IsNamedCorridorArtery(road.RoadName);

                if (!isEligibleClass) continue;

                for (int endPass = 0; endPass < 2; endPass++)
                {
                    bool tipAtEnd = endPass == 1;
                    Vector3 tip = tipAtEnd ? road.Points[road.Points.Length - 1] : road.Points[0];
                    Vector3 prev = tipAtEnd ? road.Points[road.Points.Length - 2] : road.Points[1];

                    var tipKey = new GraphNodeKey(tip);
                    if (!neighbors.TryGetValue(tipKey, out HashSet<GraphNodeKey> tipNbrs) || tipNbrs.Count != 1)
                    {
                        continue;
                    }

                    // Check if near outer perimeter of Circuito Central (relative to current roadBounds & outward direction)
                    Vector3 outward = FlattenDir(tip - prev);
                    if (outward.sqrMagnitude < 0.001f) continue;

                    if (!IsPerimeterExit(tip, outward, road, majorBounds))
                    {
                        continue;
                    }

                    // Skip tiny short _link ramps (< 35m total feature length)
                    if (road.Highway.EndsWith("_link") && ComputePolylineLength(road.Points) < 35f)
                    {
                        continue;
                    }

                    // Walk backward along graph to find last true intersection (degree >= 3) or roundabout
                    float distFromLastJunc = WalkBackToLastIntersection(
                        road, tipAtEnd, neighbors, roads, out Vector3 juncPos);

                    if (distFromLastJunc < 18f)
                    {
                        continue;
                    }

                    // Place barrier right after last intersection so Hiace has full U-turn clearance,
                    // while keeping >= 15m before the raw road end so Ghost Roads blend cleanly ahead.
                    float distFromTip = ComputeBarrierBackoffFromTip(distFromLastJunc);
                    SampleBackFromTip(road, tipAtEnd, distFromTip, out Vector3 barrierPos, out Vector3 barrierForward);

                    // Ensure barrier sits safely on dry land
                    if (LuandaCoastlineAndHorizonBuilder.SignedLandDistance(barrierPos.x, barrierPos.z) < 6f)
                    {
                        continue;
                    }

                    FutureCorridorGroup corridor = ClassifyCorridor(road.RoadName, tip, outward, majorBounds);
                    exits.Add(new ExitTipCandidate
                    {
                        Road = road,
                        TipAtEnd = tipAtEnd,
                        TipPos = tip,
                        OutwardDir = outward,
                        BarrierPos = barrierPos,
                        BarrierForward = barrierForward,
                        DistFromLastIntersection = distFromLastJunc,
                        Corridor = corridor,
                        Merged = false
                    });
                }
            }

            return exits;
        }

        private static bool IsPerimeterExit(
            Vector3 tip,
            Vector3 outwardDir,
            LuandaGeoJsonRoadImporter.RoadFeatureData road,
            Bounds majorBounds)
        {
            // Keep Ilha de Luanda beachfront terminal road free of highway roadblocks
            if (LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(tip.x, tip.z) < 2f)
            {
                return false;
            }

            if (road.Highway.EndsWith("_link"))
            {
                return false;
            }

            // Northern Sambizanga / São Pedro da Barra / Cacuaco outer fringe
            if (tip.z >= majorBounds.max.z - 120f && outwardDir.z > 0.20f) return true;
            // Eastern Cuca / Viana / Hoji Ya Henda / Deolinda Rodrigues / Ngola Kiluanje / Cacuaco outer fringe
            if (tip.x >= majorBounds.max.x - 220f && outwardDir.x > 0.20f) return true;
            // Southern Samba / Prenda / Terra Nova / Van-Dúnem / Deolinda Sul outer fringe
            if (tip.z <= majorBounds.min.z + 200f && outwardDir.z < -0.20f) return true;
            // Southwestern Samba / Corimba coastal artery exit
            if (tip.x <= majorBounds.min.x + 180f && tip.z < -250f && outwardDir.x < -0.20f) return true;

            return false;
        }

        private static bool IsNamedCorridorArtery(string roadName)
        {
            if (string.IsNullOrWhiteSpace(roadName)) return false;
            return roadName.IndexOf("Lueji Ankonda", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Comandante Gika", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Municipios Portugueses", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Major Kanhangulo", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Hoji Ya Henda", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("São Pedro da Barra", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Sao Pedro da Barra", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Deolinda Rodrigues", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Estrada de Cacuaco", StringComparison.OrdinalIgnoreCase) >= 0
                || roadName.IndexOf("Estrada da Samba", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static float WalkBackToLastIntersection(
            LuandaGeoJsonRoadImporter.RoadFeatureData startRoad,
            bool tipAtEnd,
            Dictionary<GraphNodeKey, HashSet<GraphNodeKey>> neighbors,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> allRoads,
            out Vector3 intersectionPos)
        {
            Vector3[] pts = startRoad.Points;
            Vector3 tip = tipAtEnd ? pts[pts.Length - 1] : pts[0];
            var curKey = new GraphNodeKey(tip);
            var prevKey = curKey;
            Vector2 curPt = new Vector2(tip.x, tip.z);
            float totalDist = 0f;

            for (int step = 0; step < 96; step++)
            {
                if (!neighbors.TryGetValue(curKey, out HashSet<GraphNodeKey> nbrs)) break;

                GraphNodeKey nextKey = default;
                bool foundNext = false;
                int outgoingChoices = 0;

                foreach (GraphNodeKey n in nbrs)
                {
                    if (step > 0 && n.Equals(prevKey)) continue;
                    outgoingChoices++;
                    if (!foundNext)
                    {
                        nextKey = n;
                        foundNext = true;
                    }
                }

                if (step > 0 && (nbrs.Count >= 3 || outgoingChoices >= 2))
                {
                    intersectionPos = new Vector3(curPt.x, tip.y, curPt.y);
                    return totalDist;
                }

                // Also detect nearby cross-street junction (within 18m on parallel dual-carriageway cross-links)
                if (step > 0 && totalDist >= 30f && HasNearbyCrossRoadIntersection(curPt, startRoad, allRoads))
                {
                    intersectionPos = new Vector3(curPt.x, tip.y, curPt.y);
                    return totalDist;
                }

                if (!foundNext) break;

                Vector2 nextPt = nextKey.ToVector2();
                totalDist += Vector2.Distance(curPt, nextPt);
                prevKey = curKey;
                curKey = nextKey;
                curPt = nextPt;
            }

            intersectionPos = new Vector3(curPt.x, tip.y, curPt.y);
            return totalDist > 1f ? totalDist : ComputePolylineLength(pts);
        }

        private static bool HasNearbyCrossRoadIntersection(
            Vector2 pt,
            LuandaGeoJsonRoadImporter.RoadFeatureData selfRoad,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> allRoads)
        {
            Vector2 selfDir = new Vector2(
                selfRoad.Points[selfRoad.Points.Length - 1].x - selfRoad.Points[0].x,
                selfRoad.Points[selfRoad.Points.Length - 1].z - selfRoad.Points[0].z).normalized;

            for (int r = 0; r < allRoads.Count; r++)
            {
                var other = allRoads[r];
                if (ReferenceEquals(other, selfRoad)) continue;
                if (string.Equals(other.RoadName, selfRoad.RoadName, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(selfRoad.RoadName))
                {
                    continue;
                }

                Vector3[] opt = other.Points;
                for (int i = 0; i < opt.Length - 1; i++)
                {
                    Vector2 a = new Vector2(opt[i].x, opt[i].z);
                    Vector2 b = new Vector2(opt[i + 1].x, opt[i + 1].z);
                    Vector2 ab = b - a;
                    float lenSq = ab.sqrMagnitude;
                    if (lenSq < 1f) continue;

                    float t = Mathf.Clamp01(Vector2.Dot(pt - a, ab) / lenSq);
                    Vector2 proj = a + ab * t;
                    if ((pt - proj).sqrMagnitude <= 14f * 14f)
                    {
                        float dot = Mathf.Abs(Vector2.Dot(selfDir, ab.normalized));
                        if (dot < 0.72f)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static float ComputeBarrierBackoffFromTip(float distFromLastJunc)
        {
            // Keep barrier right after last intersection (35-45m after intersection) when road stub is long,
            // or ~16-24m before tip on short stubs so the driver can comfortably turn around at the intersection.
            if (distFromLastJunc > 95f)
            {
                return Mathf.Max(22f, distFromLastJunc - 42f);
            }
            return Mathf.Clamp(distFromLastJunc * 0.35f, 15f, 28f);
        }

        private static void SampleBackFromTip(
            LuandaGeoJsonRoadImporter.RoadFeatureData road,
            bool tipAtEnd,
            float distBackFromTip,
            out Vector3 pos,
            out Vector3 outwardForward)
        {
            Vector3[] pts = road.Points;
            float walked = 0f;

            if (tipAtEnd)
            {
                for (int i = pts.Length - 1; i > 0; i--)
                {
                    float seg = Vector3.Distance(pts[i], pts[i - 1]);
                    if (walked + seg >= distBackFromTip && seg > 0.01f)
                    {
                        float t = (distBackFromTip - walked) / seg;
                        pos = Vector3.Lerp(pts[i], pts[i - 1], t);
                        outwardForward = FlattenDir(pts[i] - pts[i - 1]);
                        return;
                    }
                    walked += seg;
                }
                pos = Vector3.Lerp(pts[pts.Length - 1], pts[0], 0.35f);
                outwardForward = FlattenDir(pts[1] - pts[0]);
            }
            else
            {
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    float seg = Vector3.Distance(pts[i], pts[i + 1]);
                    if (walked + seg >= distBackFromTip && seg > 0.01f)
                    {
                        float t = (distBackFromTip - walked) / seg;
                        pos = Vector3.Lerp(pts[i], pts[i + 1], t);
                        outwardForward = FlattenDir(pts[i] - pts[i + 1]);
                        return;
                    }
                    walked += seg;
                }
                pos = Vector3.Lerp(pts[0], pts[pts.Length - 1], 0.35f);
                outwardForward = FlattenDir(pts[0] - pts[1]);
            }
        }

        private static List<ExitGatePlan> MergeDualCarriagewayGates(List<ExitTipCandidate> candidates)
        {
            var gates = new List<ExitGatePlan>(candidates.Count);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                ExitTipCandidate a = candidates[i];
                if (a.Merged) continue;

                // Look for a parallel twin carriageway within 48m at tip OR 44m at barrier position
                ExitTipCandidate twin = null;
                float bestPairDist = float.MaxValue;
                for (int j = i + 1; j < candidates.Count; j++)
                {
                    ExitTipCandidate b = candidates[j];
                    if (b.Merged || b.Corridor != a.Corridor) continue;
                    if (Vector3.Dot(a.OutwardDir, b.OutwardDir) < 0.65f) continue;

                    float tipDist = Vector3.Distance(a.TipPos, b.TipPos);
                    float barrierDist = Vector3.Distance(a.BarrierPos, b.BarrierPos);
                    if ((tipDist <= 48f || barrierDist <= 44f) && barrierDist < bestPairDist)
                    {
                        bestPairDist = barrierDist;
                        twin = b;
                    }
                }

                a.Merged = true;
                Vector3 centerPos;
                Vector3 forward;
                float spanWidth;
                float triggerLead;
                string label;

                if (twin != null)
                {
                    twin.Merged = true;
                    centerPos = 0.5f * (a.BarrierPos + twin.BarrierPos);
                    forward = (a.BarrierForward + twin.BarrierForward).normalized;
                    if (forward.sqrMagnitude < 0.001f) forward = a.BarrierForward;

                    Vector3 lateral = Vector3.Cross(Vector3.up, forward).normalized;
                    float lateralSep = Mathf.Abs(Vector3.Dot(a.BarrierPos - twin.BarrierPos, lateral));
                    spanWidth = Mathf.Max(12f, lateralSep + Mathf.Max(a.Road.WidthMeters, twin.Road.WidthMeters) + 2f);
                    float minJuncClear = Mathf.Min(a.DistFromLastIntersection, twin.DistFromLastIntersection);
                    triggerLead = Mathf.Clamp(minJuncClear * 0.40f, 14f, 22f);
                    label = !string.IsNullOrWhiteSpace(a.Road.RoadName) ? a.Road.RoadName : twin.Road.RoadName;
                }
                else
                {
                    centerPos = a.BarrierPos;
                    forward = a.BarrierForward;
                    spanWidth = Mathf.Max(10f, a.Road.WidthMeters + 2f);
                    triggerLead = Mathf.Clamp(a.DistFromLastIntersection * 0.40f, 14f, 22f);
                    label = a.Road.RoadName;
                }

                string cleanTag = SanitizeGateName(label, a.TipPos);
                string prefix = a.Corridor switch
                {
                    FutureCorridorGroup.Viana => "Gate_Viana_",
                    FutureCorridorGroup.Aeroporto => "Gate_Aeroporto_",
                    _ => "Gate_Cacuaco_"
                };

                string candidateName = prefix + cleanTag;
                if (!usedNames.Add(candidateName))
                {
                    candidateName = $"{candidateName}_{Mathf.RoundToInt(centerPos.x)}_{Mathf.RoundToInt(centerPos.z)}";
                    usedNames.Add(candidateName);
                }

                gates.Add(new ExitGatePlan
                {
                    GateName = candidateName,
                    Corridor = a.Corridor,
                    CenterPos = centerPos,
                    Forward = forward,
                    SpanWidth = spanWidth,
                    TriggerLeadMeters = triggerLead,
                    HudMessage = FormatCorridorHudMessage(a.Corridor, label)
                });
            }

            return gates;
        }

        private static FutureCorridorGroup ClassifyCorridor(
            string roadName,
            Vector3 tip,
            Vector3 outwardDir,
            Bounds roadBounds)
        {
            string lower = (roadName ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("deolinda") || lower.Contains("kiluanje") || lower.Contains("hoji ya henda") ||
                lower.Contains("cuca") || lower.Contains("kima"))
            {
                return FutureCorridorGroup.Viana;
            }
            if (lower.Contains("ho chi minh") || lower.Contains("gika") || lower.Contains("revolu") ||
                lower.Contains("heróis") || lower.Contains("herois") || lower.Contains("soba mandume") ||
                lower.Contains("samba") || lower.Contains("21 de janeiro") || lower.Contains("prenda") ||
                lower.Contains("terra nova") || lower.Contains("kifangondo"))
            {
                return FutureCorridorGroup.Aeroporto;
            }
            if (lower.Contains("lueji") || lower.Contains("ndunduma") || lower.Contains("municipios") ||
                lower.Contains("kanhangulo") || lower.Contains("cacuaco") || lower.Contains("boavista") ||
                lower.Contains("sambizanga") || lower.Contains("são pedro") || lower.Contains("sao pedro"))
            {
                return FutureCorridorGroup.Cacuaco;
            }

            if (tip.x >= roadBounds.max.x - 450f && outwardDir.x > 0.25f && tip.z < roadBounds.max.z - 400f)
            {
                return FutureCorridorGroup.Viana;
            }
            if ((tip.z <= roadBounds.min.z + 450f && outwardDir.z < 0.15f) ||
                (tip.x <= roadBounds.min.x + 350f && outwardDir.x < -0.25f && tip.z < 0f))
            {
                return FutureCorridorGroup.Aeroporto;
            }
            if (tip.z >= roadBounds.max.z - 450f || outwardDir.z > 0.35f)
            {
                return FutureCorridorGroup.Cacuaco;
            }

            Vector3 rel = tip - roadBounds.center;
            if (Mathf.Abs(outwardDir.x) > Mathf.Abs(outwardDir.z) && rel.x > 0f) return FutureCorridorGroup.Viana;
            return rel.z < 0f ? FutureCorridorGroup.Aeroporto : FutureCorridorGroup.Cacuaco;
        }

        private static string FormatCorridorHudMessage(FutureCorridorGroup corridor, string roadName)
        {
            return corridor switch
            {
                FutureCorridorGroup.Viana => "Limite do Circuito Central — Corredor Leste (Cuca/Viana) em desenvolvimento",
                FutureCorridorGroup.Aeroporto => "Limite do Circuito Central — Corredor Sul (Samba/Prenda/Aeroporto) em desenvolvimento",
                _ => "Limite do Circuito Central — Corredor Norte (Sambizanga/Cacuaco) em desenvolvimento"
            };
        }

        private static string SanitizeGateName(string rawName, Vector3 pos)
        {
            if (string.IsNullOrWhiteSpace(rawName) || rawName == "primary" || rawName == "secondary" || rawName == "trunk")
            {
                return $"Exit_{Mathf.RoundToInt(pos.x)}_{Mathf.RoundToInt(pos.z)}";
            }

            var chars = new List<char>(rawName.Length);
            bool lastUnderscore = false;
            for (int i = 0; i < rawName.Length; i++)
            {
                char ch = rawName[i];
                if (char.IsLetterOrDigit(ch))
                {
                    chars.Add(ch);
                    lastUnderscore = false;
                }
                else if (!lastUnderscore && chars.Count > 0)
                {
                    chars.Add('_');
                    lastUnderscore = true;
                }
            }

            string cleaned = new string(chars.ToArray()).Trim('_');
            if (cleaned.Length > 26) cleaned = cleaned.Substring(0, 26).TrimEnd('_');
            return string.IsNullOrEmpty(cleaned) ? $"Exit_{Mathf.RoundToInt(pos.x)}_{Mathf.RoundToInt(pos.z)}" : cleaned;
        }

        private static void InstantiateBarrierGate(ExitGatePlan gate, Transform parent, BarrierAssetsBundle assets)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(assets.Prefab, parent);
            instance.name = gate.GateName;
            instance.transform.position = gate.CenterPos;
            instance.transform.rotation = Quaternion.LookRotation(gate.Forward, Vector3.up);

            // Resize solid blocking collider & warning trigger cleanly without stretching sign/cones
            Transform blockingTf = instance.transform.Find("BlockingCollider");
            if (blockingTf != null && blockingTf.TryGetComponent(out BoxCollider blockBox))
            {
                blockBox.size = new Vector3(gate.SpanWidth + 4f, 3.2f, 1.8f);
            }

            Transform triggerTf = instance.transform.Find("BoundaryWarningTrigger");
            if (triggerTf != null)
            {
                triggerTf.localPosition = new Vector3(0f, 1.4f, -gate.TriggerLeadMeters);
                if (triggerTf.TryGetComponent(out BoxCollider trigBox))
                {
                    trigBox.isTrigger = true;
                    trigBox.size = new Vector3(gate.SpanWidth + 5f, 3.6f, 12f);
                }

                if (triggerTf.TryGetComponent(out CircuitBoundaryTrigger boundaryTrigger))
                {
                    string corridorId = gate.Corridor.ToString();
                    boundaryTrigger.Configure(corridorId, gate.HudMessage);
                }
            }

            // If dual carriageway (> 13.5m wide), add clean side wings of Jersey barriers + cones without distorting the center sign
            if (gate.SpanWidth > 13.5f)
            {
                float wingOffset = Mathf.Max(8.5f, (gate.SpanWidth - 11f) * 0.5f + 5.5f);
                for (int side = -1; side <= 1; side += 2)
                {
                    var wingGo = new GameObject(side < 0 ? "Wing_Left" : "Wing_Right");
                    wingGo.transform.SetParent(instance.transform, false);
                    wingGo.transform.localPosition = new Vector3(side * wingOffset, 0f, 0f);
                    // Non-static so GPU Resident Drawer (URP_High) instances prefab wings instead of mixing 4km static batches
                    wingGo.isStatic = false;

                    AddVisualSubMesh(wingGo.transform, "Wing_NewJersey", assets.NewJerseyConcreteMesh, assets.ConcreteMat);
                    AddVisualSubMesh(wingGo.transform, "Wing_NewJersey_Stripes", assets.NewJerseyWarningMesh, assets.RedWarningMat);
                    AddVisualSubMesh(wingGo.transform, "Wing_Cones_Orange", assets.ConesOrangeMesh, assets.OrangeConeMat);
                    AddVisualSubMesh(wingGo.transform, "Wing_Cones_White", assets.ConesWhiteMesh, assets.WhiteMat);
                }
            }
        }

        private static List<GhostRoadSegment> BuildGhostRoads(
            List<ExitTipCandidate> candidates,
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            LuandaCoastlineAndHorizonBuilder.TerrainHeightContext terrainCtx,
            out int drawCallsUsed)
        {
            var segments = new List<GhostRoadSegment>(candidates.Count);
            var root = new GameObject("Luanda_GhostRoads");
            root.isStatic = true;

            var groupRoots = new Dictionary<FutureCorridorGroup, Transform>
            {
                [FutureCorridorGroup.Cacuaco] = CreateChild(root.transform, "GhostRoads_North", isStatic: true).transform,
                [FutureCorridorGroup.Viana] = CreateChild(root.transform, "GhostRoads_East", isStatic: true).transform,
                [FutureCorridorGroup.Aeroporto] = CreateChild(root.transform, "GhostRoads_South", isStatic: true).transform
            };

            var asphaltChunks = new Dictionary<(FutureCorridorGroup corridor, bool isAsphalt), LuandaGeoJsonRoadImporter.ChunkAccumulator>();
            foreach (FutureCorridorGroup grp in Enum.GetValues(typeof(FutureCorridorGroup)))
            {
                asphaltChunks[(grp, true)] = new LuandaGeoJsonRoadImporter.ChunkAccumulator();
                asphaltChunks[(grp, false)] = new LuandaGeoJsonRoadImporter.ChunkAccumulator();
            }

            var curbChunks = new Dictionary<FutureCorridorGroup, LuandaGeoJsonRoadImporter.ChunkAccumulator>
            {
                [FutureCorridorGroup.Cacuaco] = new LuandaGeoJsonRoadImporter.ChunkAccumulator(),
                [FutureCorridorGroup.Viana] = new LuandaGeoJsonRoadImporter.ChunkAccumulator(),
                [FutureCorridorGroup.Aeroporto] = new LuandaGeoJsonRoadImporter.ChunkAccumulator()
            };

            var laneChunks = new Dictionary<FutureCorridorGroup, LuandaGeoJsonRoadImporter.ChunkAccumulator>
            {
                [FutureCorridorGroup.Cacuaco] = new LuandaGeoJsonRoadImporter.ChunkAccumulator(),
                [FutureCorridorGroup.Viana] = new LuandaGeoJsonRoadImporter.ChunkAccumulator(),
                [FutureCorridorGroup.Aeroporto] = new LuandaGeoJsonRoadImporter.ChunkAccumulator()
            };

            int chunkCounter = 0;

            for (int i = 0; i < candidates.Count; i++)
            {
                ExitTipCandidate exit = candidates[i];
                // Compute safe dry-land extension length (between 150m and 250m where land allows)
                float safeLen = MeasureSafeLandExtension(exit.TipPos, exit.OutwardDir, DefaultGhostRoadLengthMeters);
                if (safeLen < 120f)
                {
                    // Coastal waterfront end (Marginal/Porto) — do not extend asphalt over Luanda Bay!
                    continue;
                }

                Vector3 start = exit.TipPos;
                Vector3 endXZ = start + exit.OutwardDir * safeLen;
                int ghostSubdivs = Mathf.Max(6, Mathf.CeilToInt(safeLen / 8.0f));
                var ghostPts = new Vector3[ghostSubdivs + 1];
                ghostPts[0] = start;
                for (int s = 1; s <= ghostSubdivs; s++)
                {
                    float t = s / (float)ghostSubdivs;
                    Vector3 p = Vector3.Lerp(start, endXZ, t);
                    if (terrainCtx != null)
                    {
                        float surfaceY = LuandaCoastlineAndHorizonBuilder.EvaluateGroundOrVistaWorldY(terrainCtx, p.x, p.z) + 0.22f;
                        p.y = Mathf.Lerp(start.y, surfaceY, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t * 4f)));
                        p.y = Mathf.Max(p.y, surfaceY);
                    }
                    ghostPts[s] = p;
                }
                Vector3 end = ghostPts[ghostSubdivs];

                segments.Add(new GhostRoadSegment(start, end, exit.Road.WidthMeters));

                bool isAsphalt = exit.Road.SurfaceKind == RoadSurfaceKind.Asphalt;
                Material surfaceMat = isAsphalt ? mats.Asphalt : mats.Ground;

                Mesh deck = LuandaGeoJsonRoadImporter.BuildRibbonMesh(
                    ghostPts, exit.Road.WidthMeters, exit.Road.WidthMeters * 0.25f, 6f, skirtDropMeters: 0.65f);
                if (deck != null)
                {
                    LuandaGeoJsonRoadImporter.AddMeshWithChunkFlush(
                        asphaltChunks[(exit.Corridor, isAsphalt)],
                        deck,
                        groupRoots[exit.Corridor],
                        $"GhostRoad_{exit.Corridor}_{(isAsphalt ? "Asphalt" : "Dirt")}",
                        surfaceMat,
                        withCollider: false,
                        attachSurfaceTag: false,
                        ref chunkCounter);
                }

                Mesh curb = LuandaGeoJsonRoadImporter.BuildCurbMeshes(
                    ghostPts, exit.Road.WidthMeters, 0.45f, skirtDropMeters: 0.65f);
                if (curb != null)
                {
                    LuandaGeoJsonRoadImporter.AddMeshWithChunkFlush(
                        curbChunks[exit.Corridor],
                        curb,
                        groupRoots[exit.Corridor],
                        $"GhostCurb_{exit.Corridor}",
                        mats.Curb,
                        withCollider: false,
                        attachSurfaceTag: false,
                        ref chunkCounter);
                }

                Mesh dash = LuandaGeoJsonRoadImporter.BuildCenterDashLinesMesh(ghostPts, 0.22f, 3.2f, 4.3f, 0.008f);
                if (dash != null)
                {
                    LuandaGeoJsonRoadImporter.AddMeshWithChunkFlush(
                        laneChunks[exit.Corridor],
                        dash,
                        groupRoots[exit.Corridor],
                        $"GhostLane_{exit.Corridor}",
                        mats.LaneLine,
                        withCollider: false,
                        attachSurfaceTag: false,
                        ref chunkCounter);
                }
            }

            foreach (FutureCorridorGroup grp in Enum.GetValues(typeof(FutureCorridorGroup)))
            {
                LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                    asphaltChunks[(grp, true)], groupRoots[grp], $"GhostRoad_{grp}_Asphalt", mats.Asphalt,
                    withCollider: false, attachSurfaceTag: false, ref chunkCounter);
                LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                    asphaltChunks[(grp, false)], groupRoots[grp], $"GhostRoad_{grp}_Dirt", mats.Ground,
                    withCollider: false, attachSurfaceTag: false, ref chunkCounter);
                LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                    curbChunks[grp], groupRoots[grp], $"GhostCurb_{grp}", mats.Curb,
                    withCollider: false, attachSurfaceTag: false, ref chunkCounter);
                LuandaGeoJsonRoadImporter.FlushChunkAccumulator(
                    laneChunks[grp], groupRoots[grp], $"GhostLane_{grp}", mats.LaneLine,
                    withCollider: false, attachSurfaceTag: false, ref chunkCounter);
            }

            drawCallsUsed = chunkCounter;
            return segments;
        }

        private static float MeasureSafeLandExtension(Vector3 start, Vector3 outwardDir, float targetLength)
        {
            const float step = 20f;
            float validLen = 0f;
            for (float d = step; d <= targetLength; d += step)
            {
                Vector3 probe = start + outwardDir * d;
                if (LuandaCoastlineAndHorizonBuilder.SignedLandDistance(probe.x, probe.z) < MinDryLandClearanceMeters)
                {
                    return validLen;
                }
                validLen = d;
            }
            return validLen;
        }

        private static BarrierAssetsBundle EnsureBarrierPrefabAndAssets(LuandaGeoJsonRoadImporter.MaterialsBundle mats)
        {
            EnsureFolder("Assets/_Project", "Prefabs");
            EnsureFolder("Assets/_Project/Prefabs", "BarrierMeshes");

            Material signMat = EnsureObrasSignMaterial();
            Material orangeMat = EnsureOrangeConeMaterial();

            Mesh njConcrete = CreateAndSaveNewJerseyConcreteMesh();
            Mesh njStripes = CreateAndSaveNewJerseyWarningStripesMesh();
            Mesh conesOrange = CreateAndSaveConesOrangeMesh();
            Mesh conesWhite = CreateAndSaveConesWhiteMesh();
            Mesh signPosts = CreateAndSaveSignPostsMesh();
            Mesh signFace = CreateAndSaveSignFaceMesh();

            var root = new GameObject("LuandaRoadblockBarrier");

            // Barriers stay non-static so GPU Resident Drawer instances the repeated prefab gates without polluting Static Batching / GPU Occlusion Culling.
            var njGo = AddVisualSubMesh(root.transform, "NewJersey_Concrete", njConcrete, mats.Curb);
            var njWarnGo = AddVisualSubMesh(root.transform, "NewJersey_WarningStripes", njStripes, mats.LandmarkTerracotta);

            var conesOrgGo = AddVisualSubMesh(root.transform, "TrafficCones_Orange", conesOrange, orangeMat);
            var conesWhiteGo = AddVisualSubMesh(root.transform, "TrafficCones_ReflectiveBands", conesWhite, mats.BodyWhite);

            var postsGo = AddVisualSubMesh(root.transform, "RoadworkSign_Posts", signPosts, mats.PoleMetal);
            var faceGo = AddVisualSubMesh(root.transform, "RoadworkSign_Board", signFace, signMat);

            // Invisible rigid blocking collider right behind the concrete New Jersey row
            var blockingGo = new GameObject("BlockingCollider");
            blockingGo.transform.SetParent(root.transform, false);
            blockingGo.transform.localPosition = new Vector3(0f, 1.55f, 0.95f);
            var blockBox = blockingGo.AddComponent<BoxCollider>();
            blockBox.isTrigger = false;
            blockBox.size = new Vector3(14f, 3.2f, 1.8f);

            // Proximity HUD trigger zone placed ~20m before the barrier
            var triggerGo = new GameObject("BoundaryWarningTrigger");
            triggerGo.transform.SetParent(root.transform, false);
            triggerGo.transform.localPosition = new Vector3(0f, 1.4f, -20f);
            var trigBox = triggerGo.AddComponent<BoxCollider>();
            trigBox.isTrigger = true;
            trigBox.size = new Vector3(15f, 3.6f, 12f);
            var trigComp = triggerGo.AddComponent<CircuitBoundaryTrigger>();
            trigComp.Configure("Viana", "Limite do Circuito Central — Corredor Leste (Viana) em desenvolvimento");

            GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, BarrierPrefabPath);
            UnityEngine.Object.DestroyImmediate(root);

            return new BarrierAssetsBundle
            {
                Prefab = savedPrefab,
                NewJerseyConcreteMesh = njConcrete,
                NewJerseyWarningMesh = njStripes,
                ConesOrangeMesh = conesOrange,
                ConesWhiteMesh = conesWhite,
                ConcreteMat = mats.Curb,
                RedWarningMat = mats.LandmarkTerracotta,
                WhiteMat = mats.BodyWhite,
                OrangeConeMat = orangeMat
            };
        }

        private static GameObject AddVisualSubMesh(Transform parent, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.isStatic = false;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        private static Mesh CreateAndSaveNewJerseyConcreteMesh()
        {
            var pieces = new List<Mesh>(5);
            const float spacing = 2.25f;
            for (int i = -2; i <= 2; i++)
            {
                float cx = i * spacing;
                // Wide base + narrow Jersey upper spine
                pieces.Add(CreatePositionedBox(new Vector3(cx, 0.22f, 0f), new Vector3(2.05f, 0.44f, 0.66f)));
                pieces.Add(CreatePositionedBox(new Vector3(cx, 0.72f, 0f), new Vector3(2.00f, 0.60f, 0.30f)));
            }
            return SaveCombinedAssetMesh(pieces, "Barrier_NewJersey_Concrete");
        }

        private static Mesh CreateAndSaveNewJerseyWarningStripesMesh()
        {
            var pieces = new List<Mesh>(5);
            const float spacing = 2.25f;
            for (int i = -2; i <= 2; i++)
            {
                float cx = i * spacing;
                pieces.Add(CreatePositionedBox(new Vector3(cx, 0.98f, -0.15f), new Vector3(1.80f, 0.14f, 0.04f)));
            }
            return SaveCombinedAssetMesh(pieces, "Barrier_NewJersey_Stripes");
        }

        private static Mesh CreateAndSaveConesOrangeMesh()
        {
            var pieces = new List<Mesh>(12);
            float[] xs = { -5.2f, -3.1f, -1.0f, 1.0f, 3.1f, 5.2f };
            for (int i = 0; i < xs.Length; i++)
            {
                float z = (i % 2 == 0) ? -2.4f : -1.85f;
                // Base square + lower cone + top cone tip
                pieces.Add(CreatePositionedBox(new Vector3(xs[i], 0.03f, z), new Vector3(0.46f, 0.06f, 0.46f)));
                pieces.Add(CreatePositionedBox(new Vector3(xs[i], 0.24f, z), new Vector3(0.28f, 0.38f, 0.28f)));
                pieces.Add(CreatePositionedBox(new Vector3(xs[i], 0.62f, z), new Vector3(0.14f, 0.38f, 0.14f)));
            }
            return SaveCombinedAssetMesh(pieces, "Barrier_Cones_Orange");
        }

        private static Mesh CreateAndSaveConesWhiteMesh()
        {
            var pieces = new List<Mesh>(6);
            float[] xs = { -5.2f, -3.1f, -1.0f, 1.0f, 3.1f, 5.2f };
            for (int i = 0; i < xs.Length; i++)
            {
                float z = (i % 2 == 0) ? -2.4f : -1.85f;
                pieces.Add(CreatePositionedBox(new Vector3(xs[i], 0.46f, z), new Vector3(0.22f, 0.14f, 0.22f)));
            }
            return SaveCombinedAssetMesh(pieces, "Barrier_Cones_White");
        }

        private static Mesh CreateAndSaveSignPostsMesh()
        {
            var pieces = new List<Mesh>(3)
            {
                CreatePositionedBox(new Vector3(-1.35f, 1.50f, 0.16f), new Vector3(0.12f, 3.0f, 0.12f)),
                CreatePositionedBox(new Vector3(1.35f, 1.50f, 0.16f), new Vector3(0.12f, 3.0f, 0.12f)),
                CreatePositionedBox(new Vector3(0f, 2.22f, 0.13f), new Vector3(3.45f, 1.72f, 0.06f))
            };
            return SaveCombinedAssetMesh(pieces, "Barrier_Sign_Posts");
        }

        private static Mesh CreateAndSaveSignFaceMesh()
        {
            // Front quad facing -Z (toward approaching player vehicle)
            const float hw = 1.66f;
            const float hh = 0.80f;
            const float cy = 2.22f;
            const float z = 0.095f;

            var verts = new Vector3[]
            {
                new Vector3(-hw, cy - hh, z),
                new Vector3(hw, cy - hh, z),
                new Vector3(hw, cy + hh, z),
                new Vector3(-hw, cy + hh, z)
            };
            var norms = new Vector3[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            var uvs = new Vector2[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            var tris = new[] { 0, 3, 2, 0, 2, 1 };

            var mesh = new Mesh { name = "Barrier_Sign_Face", vertices = verts, normals = norms, uv = uvs, triangles = tris };
            mesh.RecalculateBounds();
            string path = $"{BarrierMeshesFolder}/Barrier_Sign_Face.asset";
            if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != null) AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        private static Mesh SaveCombinedAssetMesh(List<Mesh> pieces, string assetName)
        {
            var combine = new CombineInstance[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                combine[i] = new CombineInstance { mesh = pieces[i], transform = Matrix4x4.identity };
            }

            var mesh = new Mesh { indexFormat = IndexFormat.UInt16, name = assetName };
            mesh.CombineMeshes(combine, mergeSubMeshes: true, useMatrices: false);
            mesh.RecalculateBounds();

            for (int i = 0; i < pieces.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(pieces[i]);
            }

            string path = $"{BarrierMeshesFolder}/{assetName}.asset";
            if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != null) AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        private static Mesh CreatePositionedBox(Vector3 center, Vector3 size)
        {
            return LuandaGeoJsonRoadImporter.CreateTranslatedBoxMesh(center, size);
        }

        private static Material EnsureOrangeConeMaterial()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(OrangeConeMaterialPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, OrangeConeMaterialPath);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(0.98f, 0.45f, 0.08f, 1f));
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.35f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material EnsureObrasSignMaterial()
        {
            Texture2D tex = EnsureObrasSignTexture();
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(SignMaterialPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, SignMaterialPath);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.25f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Texture2D EnsureObrasSignTexture()
        {
            const int width = 512;
            const int height = 256;
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
            var pixels = new Color32[width * height];

            var amberBg = new Color32(245, 166, 35, 255);
            var darkText = new Color32(18, 22, 28, 255);
            var redBanner = new Color32(185, 28, 28, 255);
            var whiteText = new Color32(250, 250, 252, 255);

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool isBorder = x < 10 || x >= width - 10 || y < 10 || y >= height - 10;
                    bool isHazardStripe = y < 28 || y >= height - 28;
                    if (isBorder)
                    {
                        pixels[y * width + x] = darkText;
                    }
                    else if (isHazardStripe)
                    {
                        bool blackBand = ((x + y) / 24) % 2 == 0;
                        pixels[y * width + x] = blackBand ? darkText : amberBg;
                    }
                    else if (y >= 46 && y <= 116 && x >= 26 && x < width - 26)
                    {
                        pixels[y * width + x] = redBanner;
                    }
                    else
                    {
                        pixels[y * width + x] = amberBg;
                    }
                }
            }

            DrawPixelTextCentered(pixels, width, height, "OBRAS GPL / EPAL", centerY: 168, scale: 4, darkText);
            DrawPixelTextCentered(pixels, width, height, "VIA INTERDITADA", centerY: 81, scale: 4, whiteText);

            tex.SetPixels32(pixels);
            tex.Apply();

            string fullPngPath = Path.Combine(
                Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty,
                SignTexturePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPngPath) ?? string.Empty);
            File.WriteAllBytes(fullPngPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(SignTexturePath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(SignTexturePath) is TextureImporter importer)
            {
                importer.sRGBTexture = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(SignTexturePath);
        }

        private static void DrawPixelTextCentered(
            Color32[] pixels, int texW, int texH, string text, int centerY, int scale, Color32 color)
        {
            const int glyphW = 5;
            const int glyphH = 7;
            const int spacing = 1;
            int totalUnitsW = text.Length * (glyphW + spacing) - spacing;
            int startX = (texW - totalUnitsW * scale) / 2;
            int startY = centerY - (glyphH * scale) / 2;

            for (int c = 0; c < text.Length; c++)
            {
                byte[] rows = GetGlyph5x7(text[c]);
                int gx = startX + c * (glyphW + spacing) * scale;
                for (int r = 0; r < glyphH; r++)
                {
                    byte mask = rows[glyphH - 1 - r];
                    for (int col = 0; col < glyphW; col++)
                    {
                        if ((mask & (1 << (glyphW - 1 - col))) == 0) continue;
                        FillRect(pixels, texW, texH, gx + col * scale, startY + r * scale, scale + 1, scale + 1, color);
                    }
                }
            }
        }

        private static void FillRect(Color32[] pixels, int texW, int texH, int x0, int y0, int w, int h, Color32 c)
        {
            for (int dy = 0; dy < h; dy++)
            {
                int py = y0 + dy;
                if (py < 0 || py >= texH) continue;
                for (int dx = 0; dx < w; dx++)
                {
                    int px = x0 + dx;
                    if (px < 0 || px >= texW) continue;
                    pixels[py * texW + px] = c;
                }
            }
        }

        private static byte[] GetGlyph5x7(char ch)
        {
            return char.ToUpperInvariant(ch) switch
            {
                'A' => new byte[] { 0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001 },
                'B' => new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110 },
                'D' => new byte[] { 0b11110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b11110 },
                'E' => new byte[] { 0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111 },
                'G' => new byte[] { 0b01110, 0b10001, 0b10000, 0b10111, 0b10001, 0b10001, 0b01110 },
                'I' => new byte[] { 0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b11111 },
                'L' => new byte[] { 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b11111 },
                'N' => new byte[] { 0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001 },
                'O' => new byte[] { 0b01110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110 },
                'P' => new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000 },
                'R' => new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001 },
                'S' => new byte[] { 0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110 },
                'T' => new byte[] { 0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100 },
                'V' => new byte[] { 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01010, 0b00100 },
                '/' => new byte[] { 0b00001, 0b00010, 0b00010, 0b00100, 0b01000, 0b01000, 0b10000 },
                _ => new byte[] { 0, 0, 0, 0, 0, 0, 0 }
            };
        }

        private static float ComputePolylineLength(Vector3[] pts)
        {
            float len = 0f;
            for (int i = 1; i < pts.Length; i++)
            {
                len += Vector3.Distance(pts[i - 1], pts[i]);
            }
            return len;
        }

        private static Vector3 FlattenDir(Vector3 v)
        {
            v.y = 0f;
            float mag = v.magnitude;
            return mag > 0.0001f ? v / mag : Vector3.zero;
        }

        private static GameObject CreateChild(Transform parent, string name, bool isStatic)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.isStatic = isStatic;
            return go;
        }

        private static void EnsureFolder(string parent, string child)
        {
            string combined = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(combined))
            {
                AssetDatabase.CreateFolder(parent, child);
            }
        }
    }
}
