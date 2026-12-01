using System.Collections.Generic;
using UnityEngine;
using Quadradinho.Core;
using Quadradinho.Economy;

namespace Quadradinho.World
{
    /// <summary>
    /// Deterministic local passenger queue generator at a Luanda bus stop.
    /// Renders lightweight pooled visual proxies and never spawns NetworkObjects.
    /// </summary>
    public sealed class PassengerSpawner : MonoBehaviour
    {
        [SerializeField]
        private BusStopSO stopSpec;

        [SerializeField]
        private LuandaGameClock gameClock;

        [SerializeField]
        private Transform queueOrigin;

        [SerializeField]
        private int seedOffset = 101;

        private readonly List<GameObject> _visualPool = new List<GameObject>();
        private Material _heatMat;
        private Material _rushMat;
        private Material _budgetMat;
        private float _replenishTimer;
        private float _externalDemandMultiplier = 1f;

        public int WaitingCount { get; private set; }
        public BusStopSO StopSpec => stopSpec;
        public float ExternalDemandMultiplier => _externalDemandMultiplier;

        private void Awake()
        {
            if (queueOrigin == null)
            {
                queueOrigin = transform;
            }
            EnsureMaterials();
        }

        private void Start()
        {
            SeedInitialQueue();
        }

        private void OnDestroy()
        {
            if (_heatMat != null) Destroy(_heatMat);
            if (_rushMat != null) Destroy(_rushMat);
            if (_budgetMat != null) Destroy(_budgetMat);
        }

        public void Configure(BusStopSO spec, LuandaGameClock clock, Transform origin, int deterministicSeed = 101)
        {
            stopSpec = spec;
            gameClock = clock;
            queueOrigin = origin != null ? origin : transform;
            seedOffset = deterministicSeed;
            SeedInitialQueue();
        }

        public void SeedInitialQueue()
        {
            if (stopSpec == null)
            {
                return;
            }

            float mult = ComputeDemandMultiplier();
            WaitingCount = Mathf.Clamp(
                Mathf.RoundToInt(stopSpec.baseWaitingPassengers * mult),
                0,
                stopSpec.maxQueueSize);

            if (Application.isPlaying)
            {
                RebuildVisualProxies();
            }
        }

        public void ConsumePassengers(int boardedCount)
        {
            if (boardedCount <= 0)
            {
                return;
            }

            WaitingCount = Mathf.Max(0, WaitingCount - boardedCount);
            RebuildVisualProxies();
        }

        private void Update()
        {
            if (stopSpec == null)
            {
                return;
            }

            float interval = stopSpec.replenishIntervalSeconds / Mathf.Max(1f, ComputeDemandMultiplier());
            _replenishTimer += Time.deltaTime;
            if (_replenishTimer >= interval)
            {
                _replenishTimer = 0f;
                if (WaitingCount < stopSpec.maxQueueSize)
                {
                    int add = stopSpec.isMajorTerminal ? 3 : 2;
                    WaitingCount = Mathf.Min(stopSpec.maxQueueSize, WaitingCount + add);
                    RebuildVisualProxies();
                }
            }
        }

        public void SetExternalDemandMultiplier(float multiplier)
        {
            _externalDemandMultiplier = Mathf.Clamp(multiplier, 0.35f, 2.5f);
            SeedInitialQueue();
        }

        private float ComputeDemandMultiplier()
        {
            if (stopSpec == null || gameClock == null)
            {
                return _externalDemandMultiplier;
            }

            float baseMult = 1f;
            if (gameClock.IsPost18hShift)
            {
                baseMult = Mathf.Max(stopSpec.peakHourDemandMultiplier, 1.85f);
            }
            else if (gameClock.IsPeakTrafficHour)
            {
                baseMult = stopSpec.peakHourDemandMultiplier;
            }

            return baseMult * _externalDemandMultiplier;
        }

        private void RebuildVisualProxies()
        {
            EnsureMaterials();
            int needed = Mathf.Min(WaitingCount, 18); // Cap visible proxy count for mobile draw call budget

            while (_visualPool.Count < needed)
            {
                int idx = _visualPool.Count;
                GameObject pax = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                pax.name = $"PaxProxy_{idx:00}";
                Destroy(pax.GetComponent<Collider>()); // Non-colliding visual only
                pax.transform.SetParent(queueOrigin, false);
                pax.transform.localScale = new Vector3(0.42f, 0.72f, 0.42f);

                int col = idx % 6;
                int row = idx / 6;
                // Deterministic slight stagger using seed
                float jitter = ((idx + seedOffset) % 5 - 2) * 0.08f;
                pax.transform.localPosition = new Vector3((col - 2.5f) * 0.85f + jitter, 0.72f, (row * 0.9f) + jitter);

                PassengerProfile profile = PickDeterministicProfile(idx);
                var rend = pax.GetComponent<Renderer>();
                if (rend != null)
                {
                    rend.sharedMaterial = profile switch
                    {
                        PassengerProfile.HeatSensitive => _heatMat,
                        PassengerProfile.Rush => _rushMat,
                        _ => _budgetMat
                    };
                }

                _visualPool.Add(pax);
            }

            for (int i = 0; i < _visualPool.Count; i++)
            {
                if (_visualPool[i] != null)
                {
                    _visualPool[i].SetActive(i < needed);
                }
            }
        }

        private PassengerProfile PickDeterministicProfile(int index)
        {
            float h = stopSpec != null ? stopSpec.heatSensitiveShare : 0.40f;
            float r = stopSpec != null ? stopSpec.rushShare : 0.35f;
            float b = stopSpec != null ? stopSpec.budgetShare : 0.25f;
            float sum = Mathf.Max(0.01f, h + r + b);

            float t = ((index * 37 + seedOffset) % 100) / 100f;
            if (t < (h / sum)) return PassengerProfile.HeatSensitive;
            if (t < ((h + r) / sum)) return PassengerProfile.Rush;
            return PassengerProfile.Budget;
        }

        private void EnsureMaterials()
        {
            if (_heatMat != null) return;
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _heatMat = CreateTintMat(shader, new Color(0.14f, 0.56f, 0.86f));   // Cool cyan/blue
            _rushMat = CreateTintMat(shader, new Color(0.92f, 0.54f, 0.14f));   // Amber rush
            _budgetMat = CreateTintMat(shader, new Color(0.32f, 0.64f, 0.42f)); // Budget green
        }

        private static Material CreateTintMat(Shader shader, Color color)
        {
            var mat = new Material(shader);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            else mat.color = color;
            return mat;
        }
    }
}
