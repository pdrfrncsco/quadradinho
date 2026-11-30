using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Waypoint-following AI driver controlling a vehicle via <see cref="HiaceInputReader"/> override,
    /// using the exact same <see cref="HiaceWheelController"/> physics and fuel system as the player.
    /// </summary>
    [RequireComponent(typeof(HiaceInputReader))]
    [RequireComponent(typeof(HiaceWheelController))]
    public sealed class AIDriverController : MonoBehaviour
    {
        [Header("Navegação na Via")]
        [SerializeField]
        private bool aiEnabled;

        [SerializeField]
        private Transform[] waypoints = System.Array.Empty<Transform>();

        [SerializeField, Min(10f)]
        private float cruiseSpeedKmh = 42f;

        [SerializeField, Min(5f)]
        private float cornerSpeedKmh = 20f;

        [SerializeField, Min(2f)]
        private float waypointReachRadiusMeters = 7.5f;

        [SerializeField, Min(2f)]
        private float lookaheadDistanceMeters = 10f;

        private HiaceInputReader _inputReader;
        private HiaceWheelController _wheelController;
        private HiaceFuelSystem _fuelSystem;

        private int _currentWaypointIndex;
        private float _stopPauseRemaining;
        private CrewContract _driverContract;

        public bool IsAiEnabled => aiEnabled;
        public bool IsPausedAtStop => _stopPauseRemaining > 0f;
        public int CurrentWaypointIndex => _currentWaypointIndex;

        private void Awake()
        {
            _inputReader = GetComponent<HiaceInputReader>();
            _wheelController = GetComponent<HiaceWheelController>();
            _fuelSystem = GetComponent<HiaceFuelSystem>();
        }

        private void Start()
        {
            if (aiEnabled && waypoints != null && waypoints.Length > 0)
            {
                _currentWaypointIndex = FindForwardStartingWaypointIndex();
            }
        }

        private void OnDisable()
        {
            if (_inputReader != null && aiEnabled)
            {
                _inputReader.ClearExternalControlOverride();
            }
        }

        public void ConfigureAI(Transform[] routeWaypoints, CrewContract driverContract, bool startEnabled = true)
        {
            waypoints = routeWaypoints ?? System.Array.Empty<Transform>();
            _driverContract = driverContract;
            _currentWaypointIndex = FindForwardStartingWaypointIndex();

            if (_fuelSystem == null) _fuelSystem = GetComponent<HiaceFuelSystem>();
            if (_fuelSystem != null && driverContract.IsAssigned)
            {
                _fuelSystem.SetCrewEfficiencyMultiplier((float)driverContract.GetConsumptionMultiplier());
            }

            SetAiEnabled(startEnabled);
        }

        public void SetAiEnabled(bool enabled)
        {
            aiEnabled = enabled;
            if (!aiEnabled && _inputReader != null)
            {
                _inputReader.ClearExternalControlOverride();
            }
        }

        public void PauseAtStop(float durationSeconds)
        {
            _stopPauseRemaining = Mathf.Max(_stopPauseRemaining, durationSeconds);
        }

        public void ResumeFromStop()
        {
            _stopPauseRemaining = 0f;
        }

        private void Update()
        {
            if (!aiEnabled || _inputReader == null)
            {
                return;
            }

            if (_stopPauseRemaining > 0f)
            {
                _stopPauseRemaining -= Time.deltaTime;
                _inputReader.SetExternalControlOverride(0f, 0f, 1f, true);
                return;
            }

            if (waypoints == null || waypoints.Length == 0)
            {
                _inputReader.SetExternalControlOverride(0f, 0f, 0.5f, true);
                return;
            }

            AdvanceWaypointIfReached();
            Vector3 targetPoint = ComputeLookaheadTarget();
            Vector3 localTarget = transform.InverseTransformPoint(targetPoint);

            float angleRad = Mathf.Atan2(localTarget.x, Mathf.Max(0.5f, localTarget.z));
            float steerDeg = angleRad * Mathf.Rad2Deg;
            float maxSteer = _wheelController != null && _wheelController.CurrentSpec != null
                ? _wheelController.CurrentSpec.maxSteerAngleDeg
                : 35f;
            float steerInput = Mathf.Clamp(steerDeg / Mathf.Max(15f, maxSteer), -1f, 1f);

            // Reduce target speed sharply around tight corners
            float turnSeverity = Mathf.Clamp01(Mathf.Abs(steerDeg) / 40f);
            float targetSpeedKmh = Mathf.Lerp(cruiseSpeedKmh, cornerSpeedKmh, turnSeverity);
            float currentSpeedKmh = _wheelController != null ? _wheelController.SpeedKmh : 0f;

            float throttleInput = 0f;
            float brakeInput = 0f;

            if (currentSpeedKmh < targetSpeedKmh - 2f)
            {
                float error = targetSpeedKmh - currentSpeedKmh;
                throttleInput = Mathf.Clamp(error / 15f, 0.28f, 0.78f);
            }
            else if (currentSpeedKmh > targetSpeedKmh + 4f)
            {
                brakeInput = Mathf.Clamp01((currentSpeedKmh - targetSpeedKmh) / 20f);
            }

            _inputReader.SetExternalControlOverride(steerInput, throttleInput, brakeInput, false);
        }

        private void AdvanceWaypointIfReached()
        {
            Transform wp = waypoints[_currentWaypointIndex];
            if (wp == null)
            {
                _currentWaypointIndex = (_currentWaypointIndex + 1) % waypoints.Length;
                return;
            }

            Vector3 flatDelta = wp.position - transform.position;
            flatDelta.y = 0f;
            if (flatDelta.magnitude <= waypointReachRadiusMeters)
            {
                _currentWaypointIndex = (_currentWaypointIndex + 1) % waypoints.Length;
            }
        }

        private Vector3 ComputeLookaheadTarget()
        {
            Transform wp = waypoints[_currentWaypointIndex];
            if (wp == null)
            {
                return transform.position + transform.forward * lookaheadDistanceMeters;
            }

            Transform nextWp = waypoints[(_currentWaypointIndex + 1) % waypoints.Length];
            if (nextWp == null)
            {
                return wp.position;
            }

            Vector3 toWp = wp.position - transform.position;
            toWp.y = 0f;
            if (toWp.magnitude < lookaheadDistanceMeters)
            {
                Vector3 dir = (nextWp.position - wp.position);
                dir.y = 0f;
                float extra = lookaheadDistanceMeters - toWp.magnitude;
                return wp.position + dir.normalized * Mathf.Min(extra, dir.magnitude);
            }

            return wp.position;
        }

        private int FindForwardStartingWaypointIndex()
        {
            if (waypoints == null || waypoints.Length == 0)
            {
                return 0;
            }

            int bestForwardIdx = -1;
            float bestForwardDistSq = float.MaxValue;
            int bestAnyIdx = 0;
            float bestAnyDistSq = float.MaxValue;

            for (int i = 0; i < waypoints.Length; i++)
            {
                if (waypoints[i] == null) continue;
                Vector3 delta = waypoints[i].position - transform.position;
                delta.y = 0f;
                float dSq = delta.sqrMagnitude;
                if (dSq < bestAnyDistSq)
                {
                    bestAnyDistSq = dSq;
                    bestAnyIdx = i;
                }

                if (Vector3.Dot(transform.forward, delta) > 0.25f && dSq > 9f && dSq < bestForwardDistSq)
                {
                    bestForwardDistSq = dSq;
                    bestForwardIdx = i;
                }
            }

            return bestForwardIdx >= 0 ? bestForwardIdx : (bestAnyIdx + 1) % waypoints.Length;
        }
    }
}
