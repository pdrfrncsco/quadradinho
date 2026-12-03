using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;
using Quadradinho.Core;

namespace Quadradinho.World
{
    /// <summary>
    /// Deterministic, strictly local ambient traffic simulator following Luanda's
    /// <c>Unity.Splines</c> road containers (<c>Splines_Trunk_Primary</c>, <c>Splines_Secondary</c>).
    /// Never attaches <c>NetworkObject</c>s and adapts vehicle density by time of day via <see cref="LuandaGameClock"/>.
    /// </summary>
    public sealed class LuandaAmbientTrafficSystem : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField]
        private LuandaGameClock gameClock;

        [SerializeField]
        private Transform playerVehicle;

        [SerializeField]
        private SplineContainer[] splineContainers = Array.Empty<SplineContainer>();

        [Header("Traffic Pool & Determinism")]
        [SerializeField]
        private int deterministicSeed = 20260401;

        [SerializeField, Range(8, 48)]
        private int maxPoolVehicles = 28;

        [SerializeField, Min(15f)]
        private float peakSpeedKmh = 28f;

        [SerializeField, Min(15f)]
        private float offPeakSpeedKmh = 42f;

        [SerializeField, Min(0.5f)]
        private float rightHandLaneOffsetMeters = 2.4f;

        [SerializeField, Min(40f)]
        private float colliderCullDistanceMeters = 140f;

        [Header("Shared URP Materials")]
        [SerializeField]
        private Material candongueiroWhiteMaterial;

        [SerializeField]
        private Material candongueiroBlueMaterial;

        [SerializeField]
        private Material rivalSilverMaterial;

        [SerializeField]
        private Material rivalSandMaterial;

        [SerializeField]
        private Material sedanTerracottaMaterial;

        [SerializeField]
        private Material darkTrimMaterial;

        private sealed class SplineChain
        {
            public Vector3[] SampledPoints;
            public float[] CumulativeDistances;
            public float TotalLength;
            public float LaneOffset;
            public bool IsTrunkPrimary;
        }

        private sealed class PooledVehicle
        {
            public GameObject Root;
            public BoxCollider Collider;
            public int ChainIndex;
            public float DistanceAlongChain;
            public float SpeedFactor;
            public float CurrentSpeedMs;
            public bool IsActive;
            public Vector3 Position;
            public Vector3 Forward;
        }

        private readonly List<SplineChain> _chains = new List<SplineChain>(128);
        private readonly List<PooledVehicle> _pool = new List<PooledVehicle>(32);
        private readonly List<Vector3> _activePositionsCache = new List<Vector3>(32);
        private readonly List<Material> _runtimeFallbackMaterials = new List<Material>(6);

        private Mesh _chassisMesh;
        private Mesh _cabinMesh;
        private Mesh _wheelsMesh;
        private int _lastDesiredCount = -1;

        public int MaxPoolVehicles => maxPoolVehicles;
        public int ActiveVehicleCount { get; private set; }
        public int ChainCount => _chains.Count;
        public int DeterministicSeed => deterministicSeed;
        public bool IsRushHourDensity => gameClock != null && gameClock.IsPeakTrafficHour;
        public bool IsPost18hReducedDensity => gameClock != null && gameClock.IsPost18hShift;

        public IReadOnlyList<Vector3> GetActiveVehiclePositions()
        {
            _activePositionsCache.Clear();
            for (int i = 0; i < _pool.Count; i++)
            {
                if (_pool[i].IsActive)
                {
                    _activePositionsCache.Add(_pool[i].Position);
                }
            }
            return _activePositionsCache;
        }

        public static int ComputeTargetActiveCount(int maxPool, float currentHour, bool isPeakHour, bool isPost18h)
        {
            if (maxPool <= 0) return 0;
            if (isPeakHour) return maxPool;
            if (isPost18h || currentHour < 7.0f) return Mathf.Max(4, Mathf.RoundToInt(maxPool * 0.43f));
            return Mathf.Max(6, Mathf.RoundToInt(maxPool * 0.72f));
        }

        public void ConfigureReferences(
            LuandaGameClock clock,
            Transform player,
            SplineContainer[] containers,
            Material whiteMat,
            Material blueMat,
            Material silverMat,
            Material sandMat,
            Material terracottaMat,
            Material darkMat,
            int seed = 20260401,
            int poolSize = 28)
        {
            gameClock = clock;
            playerVehicle = player;
            splineContainers = containers ?? Array.Empty<SplineContainer>();
            candongueiroWhiteMaterial = whiteMat;
            candongueiroBlueMaterial = blueMat;
            rivalSilverMaterial = silverMat;
            rivalSandMaterial = sandMat;
            sedanTerracottaMaterial = terracottaMat;
            darkTrimMaterial = darkMat;
            deterministicSeed = seed;
            maxPoolVehicles = Mathf.Clamp(poolSize, 1, 48);
        }

        private void Awake()
        {
            if (gameClock == null)
            {
                gameClock = FindAnyObjectByType<LuandaGameClock>();
            }
            if (splineContainers == null || splineContainers.Length == 0)
            {
                splineContainers = DiscoverRoadSplineContainers();
            }
        }

        private void Start()
        {
            BuildSplineChainsFromContainers();
            if (_chains.Count == 0)
            {
                ActiveVehicleCount = 0;
                return;
            }

            BuildSharedProceduralMeshes();
            CreateVehiclePool();
            RefreshActiveDensityCount(force: true);
        }

        private void OnDestroy()
        {
            if (_chassisMesh != null) Destroy(_chassisMesh);
            if (_cabinMesh != null) Destroy(_cabinMesh);
            if (_wheelsMesh != null) Destroy(_wheelsMesh);
            for (int i = 0; i < _runtimeFallbackMaterials.Count; i++)
            {
                if (_runtimeFallbackMaterials[i] != null)
                {
                    Destroy(_runtimeFallbackMaterials[i]);
                }
            }
            _runtimeFallbackMaterials.Clear();
        }

        private void Update()
        {
            if (_pool.Count == 0 || _chains.Count == 0)
            {
                return;
            }

            RefreshActiveDensityCount(force: false);

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            float baseKmh = IsRushHourDensity ? peakSpeedKmh : offPeakSpeedKmh;
            float baseSpeedMs = baseKmh / 3.6f;
            float cullDistSq = colliderCullDistanceMeters * colliderCullDistanceMeters;
            bool hasPlayer = playerVehicle != null;
            Vector3 playerPos = hasPlayer ? playerVehicle.position : Vector3.zero;

            for (int i = 0; i < _pool.Count; i++)
            {
                PooledVehicle v = _pool[i];
                if (!v.IsActive) continue;

                SplineChain chain = _chains[v.ChainIndex];
                float targetSpeedMs = baseSpeedMs * v.SpeedFactor;

                if (ShouldYieldToFrontObstacle(i, v.Position, v.Forward, hasPlayer, playerPos))
                {
                    targetSpeedMs = 0f;
                }

                float accelRate = targetSpeedMs < v.CurrentSpeedMs ? 11f : 4.5f;
                v.CurrentSpeedMs = Mathf.MoveTowards(v.CurrentSpeedMs, targetSpeedMs, accelRate * dt);
                v.DistanceAlongChain += v.CurrentSpeedMs * dt;

                if (v.DistanceAlongChain >= chain.TotalLength)
                {
                    // Deterministically advance to the next chain, avoiding spawning right on top of the player.
                    int nextChain = (v.ChainIndex + 1 + (i % 3)) % _chains.Count;
                    if (hasPlayer)
                    {
                        for (int attempt = 0; attempt < 4; attempt++)
                        {
                            int candIdx = (nextChain + attempt) % _chains.Count;
                            if ((_chains[candIdx].SampledPoints[0] - playerPos).sqrMagnitude >= 1600f)
                            {
                                nextChain = candIdx;
                                break;
                            }
                        }
                    }
                    v.ChainIndex = nextChain;
                    v.DistanceAlongChain = 0f;
                    chain = _chains[v.ChainIndex];
                }

                EvaluateChainPoint(chain, v.DistanceAlongChain, out Vector3 worldPos, out Vector3 worldFwd);
                v.Position = worldPos;
                v.Forward = worldFwd;

                v.Root.transform.SetPositionAndRotation(worldPos, ComputeSlopeAlignedRotation(worldFwd));

                if (v.Collider != null)
                {
                    bool shouldEnableCollider = !hasPlayer || (worldPos - playerPos).sqrMagnitude <= cullDistSq;
                    if (v.Collider.enabled != shouldEnableCollider)
                    {
                        v.Collider.enabled = shouldEnableCollider;
                    }
                }
            }
        }

        private bool ShouldYieldToFrontObstacle(int selfIndex, Vector3 pos, Vector3 fwd, bool hasPlayer, Vector3 playerPos)
        {
            if (hasPlayer && IsObstacleDirectlyAhead(pos, fwd, playerPos, maxDist: 12.5f, lateralHalfWidth: 2.4f))
            {
                return true;
            }

            for (int j = 0; j < _pool.Count; j++)
            {
                if (j == selfIndex || !_pool[j].IsActive) continue;
                if (Vector3.Dot(fwd, _pool[j].Forward) < -0.25f) continue;
                if (IsObstacleDirectlyAhead(pos, fwd, _pool[j].Position, maxDist: 10.5f, lateralHalfWidth: 2.0f))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsObstacleDirectlyAhead(Vector3 selfPos, Vector3 selfFwd, Vector3 otherPos, float maxDist, float lateralHalfWidth)
        {
            Vector3 delta = otherPos - selfPos;
            delta.y = 0f;
            float forwardDist = Vector3.Dot(delta, selfFwd);
            if (forwardDist <= 1.0f || forwardDist > maxDist)
            {
                return false;
            }

            float lateralSq = delta.sqrMagnitude - (forwardDist * forwardDist);
            return lateralSq <= lateralHalfWidth * lateralHalfWidth;
        }

        private void RefreshActiveDensityCount(bool force)
        {
            float hour = gameClock != null ? gameClock.CurrentHour : 8.5f;
            int targetCount = ComputeTargetActiveCount(_pool.Count, hour, IsRushHourDensity, IsPost18hReducedDensity);
            if (!force && targetCount == _lastDesiredCount)
            {
                return;
            }

            _lastDesiredCount = targetCount;
            ActiveVehicleCount = targetCount;
            for (int i = 0; i < _pool.Count; i++)
            {
                bool active = i < targetCount;
                _pool[i].IsActive = active;
                if (_pool[i].Root.activeSelf != active)
                {
                    _pool[i].Root.SetActive(active);
                }
            }
        }

        private SplineContainer[] DiscoverRoadSplineContainers()
        {
            var all = FindObjectsByType<SplineContainer>();
            var filtered = new List<SplineContainer>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                string n = all[i].name;
                if (n.Contains("Trunk_Primary") || n.Contains("Secondary"))
                {
                    filtered.Add(all[i]);
                }
            }

            return filtered.Count > 0 ? filtered.ToArray() : all;
        }

        private readonly struct RawSegment
        {
            public readonly Vector3[] Points;
            public readonly Vector3 StartDir;
            public readonly Vector3 EndDir;
            public readonly float Length;
            public readonly bool IsTrunkPrimary;

            public RawSegment(Vector3[] pts, bool isTrunkPrimary)
            {
                Points = pts;
                IsTrunkPrimary = isTrunkPrimary;
                Vector3 d0 = pts[1] - pts[0];
                d0.y = 0f;
                StartDir = d0.sqrMagnitude > 0.001f ? d0.normalized : Vector3.forward;

                Vector3 d1 = pts[pts.Length - 1] - pts[pts.Length - 2];
                d1.y = 0f;
                EndDir = d1.sqrMagnitude > 0.001f ? d1.normalized : StartDir;

                float total = 0f;
                for (int i = 1; i < pts.Length; i++)
                {
                    total += Vector3.Distance(pts[i - 1], pts[i]);
                }
                Length = total;
            }
        }

        private void BuildSplineChainsFromContainers()
        {
            _chains.Clear();
            if (splineContainers == null || splineContainers.Length == 0)
            {
                return;
            }

            var rawSegments = new List<RawSegment>(512);
            for (int c = 0; c < splineContainers.Length; c++)
            {
                SplineContainer sc = splineContainers[c];
                if (sc == null || sc.Splines == null) continue;
                bool isTrunk = sc.name.Contains("Trunk");
                Matrix4x4 l2w = sc.transform.localToWorldMatrix;

                for (int s = 0; s < sc.Splines.Count; s++)
                {
                    Spline spline = sc.Splines[s];
                    if (spline == null || spline.Count < 2) continue;

                    var pts = new Vector3[spline.Count];
                    for (int k = 0; k < spline.Count; k++)
                    {
                        float3 p = spline[k].Position;
                        pts[k] = l2w.MultiplyPoint3x4(new Vector3(p.x, p.y, p.z));
                    }

                    var seg = new RawSegment(pts, isTrunk);
                    if (seg.Length >= 18f)
                    {
                        rawSegments.Add(seg);
                    }
                }
            }

            if (rawSegments.Count == 0)
            {
                return;
            }

            // Stitch contiguous segments into smooth chains up to ~650m so vehicles flow across avenues seamlessly
            var usedAsContinuation = new bool[rawSegments.Count];
            for (int i = 0; i < rawSegments.Count; i++)
            {
                if (usedAsContinuation[i]) continue;

                var stitchedPts = new List<Vector3>(rawSegments[i].Points);
                Vector3 tailPos = rawSegments[i].Points[rawSegments[i].Points.Length - 1];
                Vector3 tailDir = rawSegments[i].EndDir;
                bool isTrunk = rawSegments[i].IsTrunkPrimary;
                float accumLen = rawSegments[i].Length;
                usedAsContinuation[i] = true;

                for (int hop = 0; hop < 8 && accumLen < 650f; hop++)
                {
                    int nextIdx = -1;
                    float bestDistSq = 18f; // ~4.2m junction snap

                    for (int j = 0; j < rawSegments.Count; j++)
                    {
                        if (usedAsContinuation[j]) continue;
                        Vector3 head = rawSegments[j].Points[0];
                        float dSq = (head - tailPos).sqrMagnitude;
                        if (dSq <= bestDistSq && Vector3.Dot(tailDir, rawSegments[j].StartDir) > 0.45f)
                        {
                            bestDistSq = dSq;
                            nextIdx = j;
                        }
                    }

                    if (nextIdx < 0) break;

                    usedAsContinuation[nextIdx] = true;
                    Vector3[] nextPts = rawSegments[nextIdx].Points;
                    for (int k = 1; k < nextPts.Length; k++)
                    {
                        stitchedPts.Add(nextPts[k]);
                    }
                    tailPos = nextPts[nextPts.Length - 1];
                    tailDir = rawSegments[nextIdx].EndDir;
                    accumLen += rawSegments[nextIdx].Length;
                    isTrunk |= rawSegments[nextIdx].IsTrunkPrimary;
                }

                if (accumLen < 55f)
                {
                    continue;
                }

                var cumDist = new float[stitchedPts.Count];
                cumDist[0] = 0f;
                for (int k = 1; k < stitchedPts.Count; k++)
                {
                    cumDist[k] = cumDist[k - 1] + Vector3.Distance(stitchedPts[k - 1], stitchedPts[k]);
                }

                _chains.Add(new SplineChain
                {
                    SampledPoints = stitchedPts.ToArray(),
                    CumulativeDistances = cumDist,
                    TotalLength = cumDist[cumDist.Length - 1],
                    LaneOffset = isTrunk ? rightHandLaneOffsetMeters : (rightHandLaneOffsetMeters * 0.78f),
                    IsTrunkPrimary = isTrunk
                });

                // Also place major trunk chains early so priority arteries get denser flow
                if (_chains.Count >= 96)
                {
                    break;
                }
            }
        }

        private void CreateVehiclePool()
        {
            var trafficRoot = new GameObject("Luanda_AmbientTraffic");
            trafficRoot.transform.SetParent(transform, false);

            var rng = new System.Random(deterministicSeed);
            Material fallbackWhite = EnsureFallbackColorMat(candongueiroWhiteMaterial, new Color(0.92f, 0.94f, 0.96f), _runtimeFallbackMaterials);
            Material fallbackBlue = EnsureFallbackColorMat(candongueiroBlueMaterial, new Color(0.06f, 0.42f, 0.66f), _runtimeFallbackMaterials);
            Material fallbackSilver = EnsureFallbackColorMat(rivalSilverMaterial, new Color(0.68f, 0.71f, 0.75f), _runtimeFallbackMaterials);
            Material fallbackSand = EnsureFallbackColorMat(rivalSandMaterial, new Color(0.76f, 0.69f, 0.56f), _runtimeFallbackMaterials);
            Material fallbackTerra = EnsureFallbackColorMat(sedanTerracottaMaterial, new Color(0.62f, 0.28f, 0.21f), _runtimeFallbackMaterials);
            Material fallbackDark = EnsureFallbackColorMat(darkTrimMaterial, new Color(0.12f, 0.14f, 0.17f), _runtimeFallbackMaterials);

            bool hasPlayer = playerVehicle != null;
            Vector3 playerPos = hasPlayer ? playerVehicle.position : Vector3.zero;

            // Collect nearby central chains so Mutamba / Baixa always has visible traffic from t=0 while preserving determinism.
            var nearbyChains = new List<int>(16);
            if (hasPlayer)
            {
                for (int c = 0; c < _chains.Count; c++)
                {
                    Vector3 sample = _chains[c].SampledPoints[_chains[c].SampledPoints.Length / 2];
                    if ((sample - playerPos).sqrMagnitude <= 420f * 420f)
                    {
                        nearbyChains.Add(c);
                    }
                }
            }

            for (int i = 0; i < maxPoolVehicles; i++)
            {
                int chainIndex = (nearbyChains.Count > 0 && i < 10)
                    ? nearbyChains[i % nearbyChains.Count]
                    : (i % _chains.Count);
                SplineChain chain = _chains[chainIndex];

                // Deterministically spread vehicles along chains, avoiding player spawn zone
                float dist = (float)rng.NextDouble() * Mathf.Max(1f, chain.TotalLength - 10f);
                EvaluateChainPoint(chain, dist, out Vector3 initPos, out Vector3 initFwd);
                if (hasPlayer && (initPos - playerPos).sqrMagnitude < 625f)
                {
                    dist = (dist + Mathf.Min(65f, chain.TotalLength * 0.4f)) % chain.TotalLength;
                    EvaluateChainPoint(chain, dist, out initPos, out initFwd);
                }

                // Visual archetype: 50% Candongueiros (Blue & White), 25% Hyundai H1 Silver, 15% Urvan Sand, 10% Terracotta Utility
                int styleRoll = i % 10;
                Material bodyMat;
                Material roofMat;
                string label;
                if (styleRoll < 5)
                {
                    bodyMat = fallbackBlue;
                    roofMat = fallbackWhite;
                    label = $"Traffic_Candongueiro_{i:00}";
                }
                else if (styleRoll < 8)
                {
                    bodyMat = fallbackSilver;
                    roofMat = fallbackSilver;
                    label = $"Traffic_HiaceH1_{i:00}";
                }
                else if (styleRoll == 8)
                {
                    bodyMat = fallbackSand;
                    roofMat = fallbackWhite;
                    label = $"Traffic_Urvan_{i:00}";
                }
                else
                {
                    bodyMat = fallbackTerra;
                    roofMat = fallbackTerra;
                    label = $"Traffic_Utilitario_{i:00}";
                }

                var root = new GameObject(label);
                root.transform.SetParent(trafficRoot.transform, false);
                root.transform.SetPositionAndRotation(initPos, ComputeSlopeAlignedRotation(initFwd));

                var rb = root.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                rb.useGravity = false;

                var box = root.AddComponent<BoxCollider>();
                box.center = new Vector3(0f, 1.0f, 0f);
                box.size = new Vector3(1.82f, 1.75f, 4.45f);

                CreateMeshChild(root.transform, "Body", _chassisMesh, bodyMat);
                CreateMeshChild(root.transform, "Cabin", _cabinMesh, roofMat);
                CreateMeshChild(root.transform, "Wheels", _wheelsMesh, fallbackDark);

                _pool.Add(new PooledVehicle
                {
                    Root = root,
                    Collider = box,
                    ChainIndex = chainIndex,
                    DistanceAlongChain = dist,
                    SpeedFactor = 0.85f + (float)rng.NextDouble() * 0.30f,
                    CurrentSpeedMs = 6f,
                    IsActive = true,
                    Position = initPos,
                    Forward = initFwd
                });
            }
        }

        private static void EvaluateChainPoint(SplineChain chain, float distance, out Vector3 worldPos, out Vector3 forward)
        {
            float clamped = Mathf.Clamp(distance, 0f, chain.TotalLength);
            float[] cum = chain.CumulativeDistances;
            Vector3[] pts = chain.SampledPoints;

            int seg = 0;
            for (int i = 0; i < cum.Length - 2; i++)
            {
                if (cum[i + 1] >= clamped)
                {
                    seg = i;
                    break;
                }
                seg = i;
            }

            float segStart = cum[seg];
            float segEnd = cum[seg + 1];
            float t = segEnd > segStart + 0.0001f ? (clamped - segStart) / (segEnd - segStart) : 0f;

            Vector3 center = Vector3.Lerp(pts[seg], pts[seg + 1], t);
            Vector3 tangent = pts[seg + 1] - pts[seg];
            forward = tangent.sqrMagnitude > 0.0001f ? tangent.normalized : Vector3.forward;

            Vector3 flatFwd = new Vector3(forward.x, 0f, forward.z);
            Vector3 right = flatFwd.sqrMagnitude > 0.0001f
                ? Vector3.Cross(Vector3.up, flatFwd.normalized).normalized
                : Vector3.right;
            worldPos = center + right * chain.LaneOffset;
            worldPos.y = center.y + 0.01f;
        }

        private static Quaternion ComputeSlopeAlignedRotation(Vector3 forward)
        {
            Vector3 fwd = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 up = right.sqrMagnitude > 0.0001f
                ? Vector3.Cross(fwd, right.normalized).normalized
                : Vector3.up;
            return Quaternion.LookRotation(fwd, up);
        }

        private void BuildSharedProceduralMeshes()
        {
            _chassisMesh = BuildBoxMesh(new Vector3(0f, 0.72f, 0f), new Vector3(1.82f, 0.86f, 4.42f));
            _cabinMesh = BuildBoxMesh(new Vector3(0f, 1.50f, -0.18f), new Vector3(1.68f, 0.76f, 3.32f));
            _wheelsMesh = CombineWheelBoxesMesh();
        }

        private static void CreateMeshChild(Transform parent, string name, Mesh mesh, Material mat)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            child.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        private static Material EnsureFallbackColorMat(Material mat, Color color, List<Material> createdTracker)
        {
            if (mat != null) return mat;
            Shader s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(s);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            createdTracker?.Add(m);
            return m;
        }

        private static Mesh CombineWheelBoxesMesh()
        {
            Vector3[] offsets =
            {
                new Vector3(-0.88f, 0.34f, 1.32f),
                new Vector3(0.88f, 0.34f, 1.32f),
                new Vector3(-0.88f, 0.34f, -1.32f),
                new Vector3(0.88f, 0.34f, -1.32f)
            };

            var combines = new CombineInstance[offsets.Length];
            var tempMeshes = new Mesh[offsets.Length];
            for (int i = 0; i < offsets.Length; i++)
            {
                tempMeshes[i] = BuildBoxMesh(offsets[i], new Vector3(0.24f, 0.68f, 0.68f));
                combines[i] = new CombineInstance
                {
                    mesh = tempMeshes[i],
                    transform = Matrix4x4.identity
                };
            }

            var merged = new Mesh { name = "AmbientVehicle_WheelsMesh" };
            merged.CombineMeshes(combines, mergeSubMeshes: true, useMatrices: false);
            merged.RecalculateBounds();

            for (int i = 0; i < tempMeshes.Length; i++)
            {
                Destroy(tempMeshes[i]);
            }
            return merged;
        }

        private static Mesh BuildBoxMesh(Vector3 center, Vector3 size)
        {
            Vector3 hx = new Vector3(size.x * 0.5f, 0f, 0f);
            Vector3 hy = new Vector3(0f, size.y * 0.5f, 0f);
            Vector3 hz = new Vector3(0f, 0f, size.z * 0.5f);

            var verts = new Vector3[]
            {
                center - hx + hy - hz, center - hx + hy + hz, center + hx + hy + hz, center + hx + hy - hz,
                center - hx - hy + hz, center - hx - hy - hz, center + hx - hy - hz, center + hx - hy + hz,
                center - hx - hy + hz, center + hx - hy + hz, center + hx + hy + hz, center - hx + hy + hz,
                center + hx - hy - hz, center - hx - hy - hz, center - hx + hy - hz, center + hx + hy - hz,
                center + hx - hy + hz, center + hx - hy - hz, center + hx + hy - hz, center + hx + hy + hz,
                center - hx - hy - hz, center - hx - hy + hz, center - hx + hy + hz, center - hx + hy - hz
            };

            var norms = new Vector3[]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up,
                Vector3.down, Vector3.down, Vector3.down, Vector3.down,
                Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward,
                Vector3.back, Vector3.back, Vector3.back, Vector3.back,
                Vector3.right, Vector3.right, Vector3.right, Vector3.right,
                Vector3.left, Vector3.left, Vector3.left, Vector3.left
            };

            var tris = new int[36];
            for (int f = 0; f < 6; f++)
            {
                int v = f * 4;
                int t = f * 6;
                tris[t] = v;
                tris[t + 1] = v + 1;
                tris[t + 2] = v + 2;
                tris[t + 3] = v;
                tris[t + 4] = v + 2;
                tris[t + 5] = v + 3;
            }

            var mesh = new Mesh
            {
                vertices = verts,
                normals = norms,
                triangles = tris
            };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
