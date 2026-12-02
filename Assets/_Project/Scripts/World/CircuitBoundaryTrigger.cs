using System;
using UnityEngine;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Lightweight roadblock proximity trigger placed a few meters ahead of temporary
    /// Luanda circuit borders to warn the player on the HUD without blocking U-turn maneuvers.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class CircuitBoundaryTrigger : MonoBehaviour
    {
        [SerializeField]
        private string corridorId = "Viana";

        [SerializeField]
        private string boundaryMessagePtAo = "Limite do Circuito Central — Corredor Leste (Viana) em desenvolvimento";

        [SerializeField, Min(0.5f)]
        private float noticeCooldownSeconds = 3.5f;

        [SerializeField, Min(1f)]
        private float noticeDurationSeconds = 4.5f;

        private float _nextEligibleUnscaledTime = -10f;

        public string CorridorId => corridorId;
        public string BoundaryMessagePtAo => boundaryMessagePtAo;
        public float NoticeDurationSeconds => noticeDurationSeconds;

        public event Action<string> OnBoundaryTriggered;
        public static event Action<string, float> OnBoundaryNoticeRequested;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            OnBoundaryNoticeRequested = null;
        }

        private void Awake()
        {
            var box = GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
            }
        }

        public void Configure(
            string targetCorridorId,
            string messagePtAo,
            float cooldownSeconds = 3.5f,
            float durationSeconds = 4.5f)
        {
            corridorId = string.IsNullOrWhiteSpace(targetCorridorId) ? "Circuito" : targetCorridorId.Trim();
            boundaryMessagePtAo = string.IsNullOrWhiteSpace(messagePtAo)
                ? "Limite do Circuito Central — Via em desenvolvimento"
                : messagePtAo.Trim();
            noticeCooldownSeconds = Mathf.Max(0.5f, cooldownSeconds);
            noticeDurationSeconds = Mathf.Max(1f, durationSeconds);

            var box = GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (other == null || !IsPlayerVehicleCollider(other))
            {
                return;
            }

            if (Time.unscaledTime < _nextEligibleUnscaledTime)
            {
                return;
            }

            _nextEligibleUnscaledTime = Time.unscaledTime + noticeCooldownSeconds;
            OnBoundaryTriggered?.Invoke(boundaryMessagePtAo);
            OnBoundaryNoticeRequested?.Invoke(boundaryMessagePtAo, noticeDurationSeconds);
        }

        private static bool IsPlayerVehicleCollider(Collider other)
        {
            var wheel = other.GetComponentInParent<HiaceWheelController>();
            if (wheel != null)
            {
                var ai = wheel.GetComponent<AIDriverController>();
                return ai == null || !ai.IsAiEnabled;
            }

            var quality = other.GetComponentInParent<VehicleQualityComponent>();
            if (quality != null && string.Equals(quality.CompanyId, "player_company", StringComparison.Ordinal))
            {
                var ai = quality.GetComponent<AIDriverController>();
                return ai == null || !ai.IsAiEnabled;
            }

            return false;
        }
    }
}
