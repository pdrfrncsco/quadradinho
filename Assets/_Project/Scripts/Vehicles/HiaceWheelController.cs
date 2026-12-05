using UnityEngine;
using Quadradinho.Core;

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
        private int _lastAppliedPassengerCount = -1;
        private float _smoothedRoadGrade;
        private float _surfaceRollingMultiplier = 1f;
        private bool _isDegradedSurface;
        private float _hillHoldTimer;
        private bool _hillAssistHolding;

        public float SpeedKmh { get; private set; }
        public float SignedSpeedKmh { get; private set; }
        public float EngineRpm => _engineRpm;
        public float NormalizedRpm => fuelSystem != null && fuelSystem.ActiveSpec != null
            ? Mathf.InverseLerp(fuelSystem.ActiveSpec.idleRpm, fuelSystem.ActiveSpec.redlineRpm, _engineRpm)
            : 0f;
        public int CurrentGear => _currentGear;
        public bool IsReversing => _isReversing;
        public float CurrentSteerAngle => _currentSteerAngle;
        public float CurrentRoadGrade => _smoothedRoadGrade;
        public float CurrentSurfaceRollingMultiplier => _surfaceRollingMultiplier;
        public bool IsDegradedSurface => _isDegradedSurface;
        public bool IsHillAssistActive => _hillAssistHolding;
        public float LastAppliedAxleTorqueNm { get; private set; }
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
            UpdateRoadGradeAndSurface(0f);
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
                fuelSystem.OnTelemetryUpdated += HandleFuelTelemetryUpdated;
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
                fuelSystem.OnTelemetryUpdated -= HandleFuelTelemetryUpdated;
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
            UpdateRoadGradeAndSurface(Time.fixedDeltaTime);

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
                float massRatio = spec.ComputeMassRatio(fuelSystem.PassengerCount);
                fuelSystem.ConsumeStep(
                    SpeedKmh,
                    activeLoad,
                    NormalizedRpm,
                    Time.fixedDeltaTime,
                    _smoothedRoadGrade,
                    massRatio,
                    _surfaceRollingMultiplier);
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
            _lastAppliedPassengerCount = -1;
            ApplyVehicleSpecMassAndGeometry();
        }

        private void HandleFuelTelemetryUpdated()
        {
            SyncMassIfNeeded(CurrentSpec);
        }

        public void ForceSyncMassAndCenterOfMass()
        {
            _lastAppliedMass = -1f;
            _lastAppliedPassengerCount = -1;
            SyncMassIfNeeded(CurrentSpec);
        }

        private void ApplyVehicleSpecMassAndGeometry()
        {
            VehicleSpecSO spec = CurrentSpec;
            if (spec == null || _rigidbody == null)
            {
                return;
            }

            SyncMassIfNeeded(spec);

            if (frontLeftCollider != null) frontLeftCollider.radius = spec.wheelRadiusMeters;
            if (frontRightCollider != null) frontRightCollider.radius = spec.wheelRadiusMeters;
            if (rearLeftCollider != null) rearLeftCollider.radius = spec.wheelRadiusMeters;
            if (rearRightCollider != null) rearRightCollider.radius = spec.wheelRadiusMeters;
        }

        private void SyncMassIfNeeded(VehicleSpecSO spec)
        {
            if (spec == null || _rigidbody == null)
            {
                return;
            }

            int pax = fuelSystem != null ? fuelSystem.PassengerCount : 0;
            float targetMass = spec.ComputeTotalMassKg(pax);
            if (!Mathf.Approximately(_lastAppliedMass, targetMass) || _lastAppliedPassengerCount != pax)
            {
                _rigidbody.mass = targetMass;
                _rigidbody.centerOfMass = spec.ComputeCenterOfMassOffset(pax);
                _lastAppliedMass = targetMass;
                _lastAppliedPassengerCount = pax;
            }
        }

        private void UpdateSteering(VehicleSpecSO spec, float steerInput)
        {
            float speedFactor = Mathf.Clamp01(SpeedKmh / Mathf.Max(1f, spec.highSpeedSteerThresholdKmh));
            float maxAngle = Mathf.Lerp(spec.maxSteerAngleDeg, spec.highSpeedSteerAngleDeg, speedFactor);

            bool isTouch = inputReader != null && inputReader.IsTouchSteerActive;
            float absInput = Mathf.Clamp01(Mathf.Abs(steerInput));
            float curveExponent = isTouch ? 1.38f : 1.15f;
            float shapedInput = Mathf.Sign(steerInput) * Mathf.Pow(absInput, curveExponent);
            float targetSteer = shapedInput * maxAngle;

            bool isReturningToCenter = absInput < 0.04f;
            if (isReturningToCenter)
            {
                float returnSpeed = spec.steerResponseSpeed * Mathf.Lerp(1.05f, 1.35f, speedFactor) * maxAngle;
                float moved = Mathf.MoveTowards(_currentSteerAngle, 0f, returnSpeed * Time.fixedDeltaTime);
                float damped = Mathf.Lerp(_currentSteerAngle, 0f, Mathf.Clamp01(Time.fixedDeltaTime * (7.5f + speedFactor * 4.5f)));
                _currentSteerAngle = Mathf.Abs(moved) < Mathf.Abs(damped) ? moved : damped;
                if (Mathf.Abs(_currentSteerAngle) < 0.08f)
                {
                    _currentSteerAngle = 0f;
                }
            }
            else
            {
                float responseScale = isTouch ? Mathf.Lerp(0.76f, 0.62f, speedFactor) : 1f;
                _currentSteerAngle = Mathf.MoveTowards(
                    _currentSteerAngle,
                    targetSteer,
                    spec.steerResponseSpeed * responseScale * maxAngle * Time.fixedDeltaTime);
            }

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

            // Smooth Hill-Start Assist holds rollback briefly when releasing brakes on >2.5% inclines.
            if (brakeAmount > 0.08f && _smoothedRoadGrade > 0.025f && SpeedKmh < 3f)
            {
                _hillHoldTimer = 0.75f * Mathf.Clamp01(spec.hillAssistFactor);
            }
            else if (throttleInput > 0.08f || handbrake || _isReversing || _smoothedRoadGrade <= 0.015f)
            {
                _hillHoldTimer = 0f;
            }
            else if (_hillHoldTimer > 0f)
            {
                _hillHoldTimer = Mathf.Max(0f, _hillHoldTimer - Time.fixedDeltaTime);
            }

            _hillAssistHolding = !_isReversing
                && !handbrake
                && _hillHoldTimer > 0f
                && throttleInput <= 0.08f
                && brakeInput <= 0.08f
                && _smoothedRoadGrade > 0.025f
                && SpeedKmh < 2.2f;

            float wheelTorquePerSide = 0f;
            if (hasFuel && !handbrake && Mathf.Abs(driveRequest) > 0.01f)
            {
                float speedRatio = Mathf.Clamp01(SpeedKmh / Mathf.Max(1f, spec.maxForwardSpeedKmh));
                float engineTorque = spec.EvaluateEngineTorqueNm(_engineRpm, speedRatio);
                float hillLaunchAssist = (!_isReversing && _smoothedRoadGrade > 0.025f && SpeedKmh < 18f)
                    ? 1f + (Mathf.Clamp01(_smoothedRoadGrade * 4f) * Mathf.Clamp01(spec.hillAssistFactor) * 0.18f)
                    : 1f;
                float totalAxleTorque = engineTorque * activeGearRatio * spec.finalDriveRatio * spec.drivetrainEfficiency * hillLaunchAssist;
                wheelTorquePerSide = (totalAxleTorque * 0.5f) * driveRequest;
            }
            LastAppliedAxleTorqueNm = wheelTorquePerSide * 2f;

            // RWD Hiace H200: rear wheels receive drive torque.
            frontLeftCollider.motorTorque = 0f;
            frontRightCollider.motorTorque = 0f;
            rearLeftCollider.motorTorque = wheelTorquePerSide;
            rearRightCollider.motorTorque = wheelTorquePerSide;

            // Loaded (>2800 kg) downhill braking suffers subtle fade, lengthening stopping distance.
            float currentMassKg = _rigidbody != null ? _rigidbody.mass : spec.ComputeTotalMassKg(0);
            float downhillFadeMultiplier = 1f;
            if (currentMassKg > 2800f && _smoothedRoadGrade < -0.015f)
            {
                float overload01 = Mathf.Clamp01((currentMassKg - 2800f) / 600f);
                float steepness01 = Mathf.Clamp01((-_smoothedRoadGrade - 0.015f) / 0.075f);
                downhillFadeMultiplier = 1f - (0.20f * overload01 * (0.4f + (0.6f * steepness01)));
            }

            float hillHoldBrake = _hillAssistHolding
                ? spec.maxBrakeTorqueNm * 0.45f * Mathf.Clamp01(spec.hillAssistFactor)
                : 0f;
            float frontBrakeTorque = Mathf.Max(brakeAmount * spec.maxBrakeTorqueNm * downhillFadeMultiplier, hillHoldBrake);
            float serviceRearBrake = brakeAmount * spec.maxBrakeTorqueNm * 0.85f * downhillFadeMultiplier;
            float rearBrakeTorque = Mathf.Max(
                serviceRearBrake,
                Mathf.Max(handbrake ? spec.handbrakeRearTorqueNm : 0f, hillHoldBrake));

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

                if (_surfaceRollingMultiplier > 1.01f && _rigidbody.mass > 0f)
                {
                    float extraRollingResistance = (_surfaceRollingMultiplier - 1f) * 0.14f * _rigidbody.mass * Physics.gravity.magnitude * 0.12f;
                    _rigidbody.AddForce(-velocity.normalized * extraRollingResistance, ForceMode.Force);
                }
            }
        }

        private void UpdateRoadGradeAndSurface(float fixedDeltaTime)
        {
            Vector3 normalSum = Vector3.zero;
            int groundedCount = 0;
            float surfaceSum = 0f;
            bool anyDegraded = false;

            AccumulateWheelGroundSample(frontLeftCollider, ref normalSum, ref groundedCount, ref surfaceSum, ref anyDegraded);
            AccumulateWheelGroundSample(frontRightCollider, ref normalSum, ref groundedCount, ref surfaceSum, ref anyDegraded);
            AccumulateWheelGroundSample(rearLeftCollider, ref normalSum, ref groundedCount, ref surfaceSum, ref anyDegraded);
            AccumulateWheelGroundSample(rearRightCollider, ref normalSum, ref groundedCount, ref surfaceSum, ref anyDegraded);

            Vector3 tangentForward = groundedCount > 0 && normalSum.sqrMagnitude > 0.001f
                ? Vector3.ProjectOnPlane(transform.forward, normalSum.normalized)
                : transform.forward;
            tangentForward = tangentForward.sqrMagnitude > 0.001f ? tangentForward.normalized : transform.forward;

            float horizontal = Mathf.Sqrt(Mathf.Max(0.01f, (tangentForward.x * tangentForward.x) + (tangentForward.z * tangentForward.z)));
            float rawGrade = Mathf.Clamp(tangentForward.y / horizontal, -0.25f, 0.25f);
            float blend = fixedDeltaTime > 0f ? (1f - Mathf.Exp(-fixedDeltaTime * 7.5f)) : 1f;
            _smoothedRoadGrade = Mathf.Lerp(_smoothedRoadGrade, rawGrade, blend);

            if (groundedCount > 0)
            {
                _surfaceRollingMultiplier = Mathf.Clamp(surfaceSum / groundedCount, 0.85f, 1.50f);
                _isDegradedSurface = anyDegraded;
            }
            else
            {
                _surfaceRollingMultiplier = 1f;
                _isDegradedSurface = false;
            }
        }

        private static void AccumulateWheelGroundSample(
            WheelCollider wheel,
            ref Vector3 normalSum,
            ref int groundedCount,
            ref float surfaceSum,
            ref bool anyDegraded)
        {
            if (wheel == null || !wheel.GetGroundHit(out WheelHit hit))
            {
                return;
            }

            normalSum += hit.normal;
            groundedCount++;

            IRoadSurfaceInfo surfaceInfo = hit.collider != null
                ? hit.collider.GetComponentInParent<IRoadSurfaceInfo>()
                : null;
            if (surfaceInfo != null)
            {
                surfaceSum += Mathf.Max(0.85f, surfaceInfo.RollingResistanceMultiplier);
                if (surfaceInfo.IsDegradedOrUnpaved)
                {
                    anyDegraded = true;
                }
            }
            else
            {
                surfaceSum += 1f;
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
