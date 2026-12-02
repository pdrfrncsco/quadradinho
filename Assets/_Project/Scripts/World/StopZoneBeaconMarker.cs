using UnityEngine;

namespace Quadradinho.World
{
    /// <summary>
    /// Lightweight 3D beacon hovering above a bus stop bay in <c>03_Luanda_RealMap</c>.
    /// Uses shared URP materials and transforms (zero allocations / zero runtime material clones)
    /// to signal waiting queues and active player boarding states.
    /// </summary>
    public sealed class StopZoneBeaconMarker : MonoBehaviour
    {
        [SerializeField]
        private StopZoneController stopZone;

        [SerializeField]
        private MeshRenderer diamondRenderer;

        [SerializeField]
        private Material waitingMaterial;

        [SerializeField]
        private Material activeStopMaterial;

        [SerializeField]
        private float baseLocalY = 4.6f;

        private bool _isShowingActiveMaterial;

        public void Configure(
            StopZoneController zone,
            MeshRenderer beaconRenderer,
            Material waitingMat,
            Material activeMat,
            float hoverHeightY = 4.6f)
        {
            stopZone = zone;
            diamondRenderer = beaconRenderer;
            waitingMaterial = waitingMat;
            activeStopMaterial = activeMat;
            baseLocalY = hoverHeightY;
            _isShowingActiveMaterial = false;
            if (diamondRenderer != null && waitingMaterial != null)
            {
                diamondRenderer.sharedMaterial = waitingMaterial;
            }
        }

        private void Awake()
        {
            if (stopZone == null)
            {
                stopZone = GetComponentInParent<StopZoneController>();
            }
            if (diamondRenderer == null)
            {
                diamondRenderer = GetComponent<MeshRenderer>();
            }
            if (diamondRenderer != null && waitingMaterial != null)
            {
                diamondRenderer.sharedMaterial = waitingMaterial;
            }
        }

        private void Update()
        {
            if (diamondRenderer == null || stopZone == null)
            {
                return;
            }

            bool hasWaiting = stopZone.WaitingCount > 0;
            bool playerInside = stopZone.IsPlayerInside;
            diamondRenderer.enabled = hasWaiting || playerInside;
            if (!diamondRenderer.enabled)
            {
                return;
            }

            if (playerInside != _isShowingActiveMaterial)
            {
                _isShowingActiveMaterial = playerInside;
                Material target = playerInside && activeStopMaterial != null
                    ? activeStopMaterial
                    : waitingMaterial;
                if (target != null)
                {
                    diamondRenderer.sharedMaterial = target;
                }
            }

            float pulseFreq = playerInside ? 4.2f : 2.1f;
            float bobOffset = Mathf.Sin(Time.time * pulseFreq) * 0.22f;
            Vector3 lp = transform.localPosition;
            lp.y = baseLocalY + bobOffset;
            transform.localPosition = lp;
            transform.Rotate(Vector3.up, (playerInside ? 120f : 55f) * Time.deltaTime, Space.Self);
        }
    }
}
