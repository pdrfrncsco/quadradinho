using UnityEngine;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// 4-wheel WheelCollider physics controller calibrated for the Toyota Hiace H200
    /// (RWD, 15-seater load dynamics, anti-roll bars, speed-sensitive steering, automatic gearbox).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class HiaceWheelController : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField]
        private HiaceInputReader inputReader;

        [SerializeField]
        private HiaceFuelSystem fuelSystem;

        [Header("Wheel Colliders")]
        [SerializeField]
        private WheelCollider frontLeftCollider;
        [SerializeField]
        private WheelCollider frontRightCollider;
        [SerializeField]
        private WheelCollider rearLeftCollider;
        [SerializeField]
        private WheelCollider rearRightCollider;

        [Header("Wheel Visuals")]
        [SerializeField]
        private Transform frontLeftMesh;
        [SerializeField]
        private Transform frontRightMesh;
        [SerializeField]
        private Transform rearLeftMesh;
        [SerializeField]
        private Transform rearRightMesh;

        private Rigidbody _rigidbody;
        private float _currentSteerAngle;
        private int _currentGear = 1;
        private bool _isReversing;
        private float _engineRpm = 750f;
        private float _lastAppliedMass = -1f;

        public float SpeedKmh { get; private set; }
        public float SignedSpeedKmh { get; private set; }
        public float EngineRpm => _engineRpm;
        public float NormalizedRpm => fuelSystem != null && fuelSystem.ActiveSpec != null
            ? Mathf.InverseLerp(fuelSystem.ActiveSpec.idleRpm, fuelSystem.ActiveSpec.redlineRpm, _engineRpm)
            : 0f;
        public int CurrentGear => _currentGear;
        public bool IsReversing => _isReversing;
        public float CurrentSteerAngle => _currentSteerAngle;
        public VehicleSpecSO CurrentSpec => fuelSystem != null ? fuelSystem.ActiveSpec : null;
        public HiaceInputReader InputReader => inputReader;
        public HiaceFuelSystem FuelSystem => fuelSystem;

        private void Awake()
        {
            _rigidbody = GetComponent<Rigidbody>();
            if (inputReader == null) inputReader = GetComponent<HiaceInputReader>();
            if (fuelSystem == null) fuelSystem = GetComponent<HiaceFuelSystem>();

            ApplyVehicleSpecMassAndGeometry();
        }

        private void Start()
        {
            ApplyVehicleSpecMassAndGeometry();
        }

        private void OnEnable()
        {
            if (inputReader != null && fuelSystem != null)
            {
                inputReader.OnSwitchEngineRequested += fuelSystem.CycleSpec;
                inputReader.OnRefuelRequested += fuelSystem.RefuelFull;
                inputReader.OnCyclePassengersRequested += fuelSystem.CyclePassengerPreset;
                inputReader.OnToggleAcRequested += fuelSystem.ToggleAc;
            }
            if (fuelSystem != null)
            {
                fuelSystem.OnSpecChanged += HandleSpecChanged;
            }
        }

        private void OnDisable()
        {
            if (inputReader != null && fuelSystem != null)
            {
                inputReader.OnSwitchEngineRequested -= fuelSystem.CycleSpec;
                inputReader.OnRefuelRequested -= fuelSystem.RefuelFull;
                inputReader.OnCyclePassengersRequested -= fuelSystem.CyclePassengerPreset;
                inputReader.OnToggleAcRequested -= fuelSystem.ToggleAc;
            }
            if (fuelSystem != null)
            {
                fuelSystem.OnSpecChanged -= HandleSpecChanged;
            }
        }

        public void AssignWheels(
            WheelCollider fl, WheelCollider fr, WheelCollider rl, WheelCollider rr,
            Transform flMesh, Transform frMesh, Transform rlMesh, Transform rrMesh)
        {
            frontLeftCollider = fl;
            frontRightCollider = fr;
            rearLeftCollider = rl;
            rearRightCollider = rr;
            frontLeftMesh = flMesh;
            frontRightMesh = frMesh;
            rearLeftMesh = rlMesh;
            rearRightMesh = rrMesh;
        }

        private void FixedUpdate()
        {
            VehicleSpecSO spec = CurrentSpec;
            if (spec == null || frontLeftCollider == null || frontRightCollider == null ||
                rearLeftCollider == null || rearRightCollider == null)
            {
                return;
            }

            SyncMassIfNeeded(spec);

            Vector3 velocity = _rigidbody.linearVelocity;
            float forwardVelocityMs = Vector3.Dot(velocity, transform.forward);
            SignedSpeedKmh = forwardVelocityMs * 3.6f;
            SpeedKmh = Mathf.Abs(SignedSpeedKmh);

            float steerInput = inputReader != null ? inputReader.SteerInput : 0f;
            float throttleInput = inputReader != null ? inputReader.ThrottleInput : 0f;
            float brakeInput = inputReader != null ? inputReader.BrakeInput : 0f;
            bool handbrake = inputReader != null && inputReader.HandbrakeInput;

            UpdateSteering(spec, steerInput);
            UpdateDrivetrainAndBraking(spec, throttleInput, brakeInput, handbrake);
            ApplyAntiRollBar(frontLeftCollider, frontRightCollider, spec.antiRollStiffness);
            ApplyAntiRollBar(rearLeftCollider, rearRightCollider, spec.antiRollStiffness);
            ApplyAerodynamicAndRollingDrag(spec, velocity);

            if (fuelSystem != null)
            {
                float activeLoad = fuelSystem.IsOutOfFuel ? 0f : (_isReversing ? brakeInput : throttleInput);
                fuelSystem.ConsumeStep(SpeedKmh, activeLoad, NormalizedRpm, Time.fixedDeltaTime);
            }
        }

        private void Update()
        {
            SyncWheelVisual(frontLeftCollider, frontLeftMesh);
            SyncWheelVisual(frontRightCollider, frontRightMesh);
            SyncWheelVisual(rearLeftCollider, rearLeftMesh);
            SyncWheelVisual(rearRightCollider, rearRightMesh);
        }

        private void HandleSpecChanged(VehicleSpecSO _)
        {
            _lastAppliedMass = -1f;
            ApplyVehicleSpecMassAndGeometry();
        }

        private void ApplyVehicleSpecMassAndGeometry()
        {
            VehicleSpecSO spec = CurrentSpec;
            if (spec == null || _rigidbody == null)
            {
                return;
            }

            SyncMassIfNeeded(spec);
            _rigidbody.centerOfMass = spec.centerOfMassOffset;

            if (frontLeftCollider != null) frontLeftCollider.radius = spec.wheelRadiusMeters;
            if (frontRightCollider != null) frontRightCollider.radius = spec.wheelRadiusMeters;
            if (rearLeftCollider != null) rearLeftCollider.radius = spec.wheelRadiusMeters;
            if (rearRightCollider != null) rearRightCollider.radius = spec.wheelRadiusMeters;
        }

        private void SyncMassIfNeeded(VehicleSpecSO spec)
        {
            int pax = fuelSystem != null ? fuelSystem.PassengerCount : 0;
            float targetMass = spec.ComputeTotalMassKg(pax);
            if (!Mathf.Approximately(_lastAppliedMass, targetMass))
            {
                _rigidbody.mass = targetMass;
                _lastAppliedMass = targetMass;
            }
        }

        private void UpdateSteering(VehicleSpecSO spec, float steerInput)
        {
            float speedFactor = Mathf.Clamp01(SpeedKmh / Mathf.Max(1f, spec.highSpeedSteerThresholdKmh));
            float maxAngle = Mathf.Lerp(spec.maxSteerAngleDeg, spec.highSpeedSteerAngleDeg, speedFactor);
            float targetSteer = steerInput * maxAngle;
            _currentSteerAngle = Mathf.MoveTowards(
                _currentSteerAngle,
                targetSteer,
                spec.steerResponseSpeed * maxAngle * Time.fixedDeltaTime);

            frontLeftCollider.steerAngle = _currentSteerAngle;
            frontRightCollider.steerAngle = _currentSteerAngle;
        }

        private void UpdateDrivetrainAndBraking(
            VehicleSpecSO spec,
            float throttleInput,
            float brakeInput,
            bool handbrake)
        {
            bool hasFuel = fuelSystem == null || !fuelSystem.IsOutOfFuel;

            // Reverse logic: hold Brake when stopped/slow and not pressing Throttle.
            if (SignedSpeedKmh <= 1.5f && brakeInput > 0.1f && throttleInput < 0.05f)
            {
                _isReversing = true;
            }
            else if (throttleInput > 0.05f && SignedSpeedKmh >= -1.5f)
            {
                _isReversing = false;
            }

            float driveRequest = 0f;
            float brakeAmount = 0f;

            if (_isReversing)
            {
                if (throttleInput > 0.05f)
                {
                    // Pressing W while rolling backward brakes first.
                    brakeAmount = throttleInput;
                }
                else if (hasFuel && SpeedKmh < spec.maxReverseSpeedKmh)
                {
                    driveRequest = -brakeInput;
                }
            }
            else
            {
                if (brakeInput > 0.05f)
                {
                    brakeAmount = brakeInput;
                }
                else if (hasFuel && throttleInput > 0.01f && SpeedKmh < spec.maxForwardSpeedKmh)
                {
                    driveRequest = throttleInput;
                }
            }

            float averageRearWheelRpm = Mathf.Abs((rearLeftCollider.rpm + rearRightCollider.rpm) * 0.5f);
            float activeGearRatio = ResolveGearAndRpm(spec, averageRearWheelRpm, Mathf.Abs(driveRequest));

            float wheelTorquePerSide = 0f;
            if (hasFuel && !handbrake && Mathf.Abs(driveRequest) > 0.01f)
            {
                float engineTorque = spec.EvaluateEngineTorqueNm(_engineRpm);
                float totalAxleTorque = engineTorque * activeGearRatio * spec.finalDriveRatio * spec.drivetrainEfficiency;
                wheelTorquePerSide = (totalAxleTorque * 0.5f) * driveRequest;
            }

            // RWD Hiace H200: rear wheels receive drive torque.
            frontLeftCollider.motorTorque = 0f;
            frontRightCollider.motorTorque = 0f;
            rearLeftCollider.motorTorque = wheelTorquePerSide;
            rearRightCollider.motorTorque = wheelTorquePerSide;

            float frontBrakeTorque = brakeAmount * spec.maxBrakeTorqueNm;
            float rearBrakeTorque = Mathf.Max(
                brakeAmount * spec.maxBrakeTorqueNm * 0.85f,
                handbrake ? spec.handbrakeRearTorqueNm : 0f);

            frontLeftCollider.brakeTorque = frontBrakeTorque;
            frontRightCollider.brakeTorque = frontBrakeTorque;
            rearLeftCollider.brakeTorque = rearBrakeTorque;
            rearRightCollider.brakeTorque = rearBrakeTorque;
        }

        private float ResolveGearAndRpm(VehicleSpecSO spec, float wheelRpm, float driveMagnitude)
        {
            if (_isReversing)
            {
                _currentGear = 0;
                float rawRevRpm = wheelRpm * spec.reverseGearRatio * spec.finalDriveRatio;
                float targetRevRpm = Mathf.Max(spec.idleRpm + (driveMagnitude * 950f), rawRevRpm);
                _engineRpm = Mathf.Lerp(_engineRpm, Mathf.Clamp(targetRevRpm, spec.idleRpm, spec.redlineRpm), Time.fixedDeltaTime * 10f);
                return spec.reverseGearRatio;
            }

            float[] ratios = spec.forwardGearRatios != null && spec.forwardGearRatios.Length > 0
                ? spec.forwardGearRatios
                : new[] { 4.31f, 2.33f, 1.44f, 1.00f, 0.83f };

            _currentGear = Mathf.Clamp(_currentGear, 1, ratios.Length);
            float currentRatio = ratios[_currentGear - 1];
            float coupledRpm = wheelRpm * currentRatio * spec.finalDriveRatio;

            float upshiftRpm = Mathf.Lerp(spec.idleRpm, spec.redlineRpm, 0.82f);
            float downshiftRpm = Mathf.Lerp(spec.idleRpm, spec.redlineRpm, 0.34f);

            if (coupledRpm > upshiftRpm && _currentGear < ratios.Length && driveMagnitude > 0.1f)
            {
                _currentGear++;
                currentRatio = ratios[_currentGear - 1];
                coupledRpm = wheelRpm * currentRatio * spec.finalDriveRatio;
            }
            else if (coupledRpm < downshiftRpm && _currentGear > 1)
            {
                _currentGear--;
                currentRatio = ratios[_currentGear - 1];
                coupledRpm = wheelRpm * currentRatio * spec.finalDriveRatio;
            }

            float launchSlipRpm = spec.idleRpm + (driveMagnitude * 1100f);
            float targetRpm = Mathf.Max(launchSlipRpm, coupledRpm);
            _engineRpm = Mathf.Lerp(_engineRpm, Mathf.Clamp(targetRpm, spec.idleRpm, spec.redlineRpm), Time.fixedDeltaTime * 9f);
            return currentRatio;
        }

        private void ApplyAntiRollBar(WheelCollider leftWheel, WheelCollider rightWheel, float stiffness)
        {
            if (stiffness <= 0f)
            {
                return;
            }

            float travelLeft = 1f;
            float travelRight = 1f;

            bool groundedLeft = leftWheel.GetGroundHit(out WheelHit hitLeft);
            if (groundedLeft)
            {
                travelLeft = (-leftWheel.transform.InverseTransformPoint(hitLeft.point).y - leftWheel.radius) /
                             Mathf.Max(0.01f, leftWheel.suspensionDistance);
            }

            bool groundedRight = rightWheel.GetGroundHit(out WheelHit hitRight);
            if (groundedRight)
            {
                travelRight = (-rightWheel.transform.InverseTransformPoint(hitRight.point).y - rightWheel.radius) /
                              Mathf.Max(0.01f, rightWheel.suspensionDistance);
            }

            float antiRollForce = (travelLeft - travelRight) * stiffness;

            if (groundedLeft)
            {
                _rigidbody.AddForceAtPosition(leftWheel.transform.up * -antiRollForce, leftWheel.transform.position);
            }
            if (groundedRight)
            {
                _rigidbody.AddForceAtPosition(rightWheel.transform.up * antiRollForce, rightWheel.transform.position);
            }
        }

        private void ApplyAerodynamicAndRollingDrag(VehicleSpecSO spec, Vector3 velocity)
        {
            float speedSq = velocity.sqrMagnitude;
            if (speedSq > 0.05f)
            {
                Vector3 dragForce = -velocity.normalized * (speedSq * spec.aerodynamicDrag * _rigidbody.mass * 0.015f);
                _rigidbody.AddForce(dragForce, ForceMode.Force);
            }
        }

        private static void SyncWheelVisual(WheelCollider collider, Transform mesh)
        {
            if (collider == null || mesh == null)
            {
                return;
            }

            collider.GetWorldPose(out Vector3 position, out Quaternion rotation);
            mesh.SetPositionAndRotation(position, rotation);
        }
    }
}
