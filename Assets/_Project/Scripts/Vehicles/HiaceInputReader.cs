using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Unified Input System reader for PC (Keyboard/Gamepad) and Android Touch controls.
    /// Never calls legacy UnityEngine.Input.
    /// </summary>
    public sealed class HiaceInputReader : MonoBehaviour
    {
        [SerializeField]
        private InputActionAsset inputActions;

        [SerializeField]
        private string actionMapName = "Driving";

        private InputActionAsset _runtimeAsset;
        private InputActionMap _drivingMap;
        private InputAction _steerAction;
        private InputAction _throttleAction;
        private InputAction _brakeAction;
        private InputAction _handbrakeAction;
        private InputAction _switchEngineAction;
        private InputAction _toggleCameraAction;
        private InputAction _refuelAction;
        private InputAction _cyclePassengersAction;
        private InputAction _toggleAcAction;

        private bool _ownsRuntimeActions;

        private float _touchSteer;
        private float _touchThrottle;
        private float _touchBrake;
        private bool _touchHandbrake;

        private bool _externalOverrideActive;
        private float _extSteer;
        private float _extThrottle;
        private float _extBrake;
        private bool _extHandbrake;

        public float SteerInput { get; private set; }
        public float ThrottleInput { get; private set; }
        public float BrakeInput { get; private set; }
        public bool HandbrakeInput { get; private set; }
        public bool IsExternalOverrideActive => _externalOverrideActive;
        public bool HasTouchActivity =>
            Mathf.Abs(_touchSteer) > 0.01f ||
            _touchThrottle > 0.01f ||
            _touchBrake > 0.01f ||
            _touchHandbrake;

        public event Action OnSwitchEngineRequested;
        public event Action OnToggleCameraRequested;
        public event Action OnRefuelRequested;
        public event Action OnCyclePassengersRequested;
        public event Action OnToggleAcRequested;

        private void Awake()
        {
            InitializeActions();
        }

        private void OnEnable()
        {
            if (_drivingMap == null)
            {
                InitializeActions();
            }

            SubscribeButtonCallbacks(true);
            _drivingMap?.Enable();
        }

        private void OnDisable()
        {
            SubscribeButtonCallbacks(false);
            _drivingMap?.Disable();
        }

        private void OnDestroy()
        {
            if (_ownsRuntimeActions)
            {
                _drivingMap?.Disable();
                if (_runtimeAsset != null)
                {
                    Destroy(_runtimeAsset);
                    _runtimeAsset = null;
                    _drivingMap = null;
                }
                else if (_drivingMap != null)
                {
                    _drivingMap.Dispose();
                    _drivingMap = null;
                }
            }
        }

        private void Update()
        {
            if (_externalOverrideActive)
            {
                SteerInput = Mathf.Clamp(_extSteer, -1f, 1f);
                ThrottleInput = Mathf.Clamp01(_extThrottle);
                BrakeInput = Mathf.Clamp01(_extBrake);
                HandbrakeInput = _extHandbrake;
                return;
            }

            float hwSteer = _steerAction != null ? ReadSteerValue(_steerAction) : 0f;
            float hwThrottle = _throttleAction != null ? Mathf.Clamp01(_throttleAction.ReadValue<float>()) : 0f;
            float hwBrake = _brakeAction != null ? Mathf.Clamp01(_brakeAction.ReadValue<float>()) : 0f;
            bool hwHandbrake = _handbrakeAction != null && _handbrakeAction.IsPressed();

            SteerInput = Mathf.Abs(_touchSteer) > 0.01f ? Mathf.Clamp(_touchSteer, -1f, 1f) : Mathf.Clamp(hwSteer, -1f, 1f);
            ThrottleInput = _touchThrottle > 0.01f ? Mathf.Clamp01(_touchThrottle) : hwThrottle;
            BrakeInput = _touchBrake > 0.01f ? Mathf.Clamp01(_touchBrake) : hwBrake;
            HandbrakeInput = _touchHandbrake || hwHandbrake;
        }

        public void SetExternalControlOverride(float steer, float throttle, float brake, bool handbrake)
        {
            _externalOverrideActive = true;
            _extSteer = Mathf.Clamp(steer, -1f, 1f);
            _extThrottle = Mathf.Clamp01(throttle);
            _extBrake = Mathf.Clamp01(brake);
            _extHandbrake = handbrake;
        }

        public void ClearExternalControlOverride()
        {
            _externalOverrideActive = false;
            _extSteer = 0f;
            _extThrottle = 0f;
            _extBrake = 0f;
            _extHandbrake = false;
        }

        public void SetTouchSteer(float value) => _touchSteer = Mathf.Clamp(value, -1f, 1f);
        public void SetTouchThrottle(float value) => _touchThrottle = Mathf.Clamp01(value);
        public void SetTouchBrake(float value) => _touchBrake = Mathf.Clamp01(value);
        public void SetTouchHandbrake(bool engaged) => _touchHandbrake = engaged;

        public void TriggerSwitchEngine() => OnSwitchEngineRequested?.Invoke();
        public void TriggerToggleCamera() => OnToggleCameraRequested?.Invoke();
        public void TriggerRefuel() => OnRefuelRequested?.Invoke();
        public void TriggerCyclePassengers() => OnCyclePassengersRequested?.Invoke();
        public void TriggerToggleAc() => OnToggleAcRequested?.Invoke();

        private void InitializeActions()
        {
            if (_drivingMap != null)
            {
                return;
            }

            if (inputActions != null)
            {
                // Clone per-instance so player + rival vehicles or tests never mutate shared asset state.
                _runtimeAsset = Instantiate(inputActions);
                _drivingMap = _runtimeAsset.FindActionMap(actionMapName, throwIfNotFound: false);
                _ownsRuntimeActions = true;
            }

            if (_drivingMap == null)
            {
                _drivingMap = BuildFallbackActionMap();
                _ownsRuntimeActions = true;
            }

            _steerAction = _drivingMap.FindAction("Steer", throwIfNotFound: false);
            _throttleAction = _drivingMap.FindAction("Throttle", throwIfNotFound: false);
            _brakeAction = _drivingMap.FindAction("Brake", throwIfNotFound: false);
            _handbrakeAction = _drivingMap.FindAction("Handbrake", throwIfNotFound: false);
            _switchEngineAction = _drivingMap.FindAction("SwitchEngine", throwIfNotFound: false);
            _toggleCameraAction = _drivingMap.FindAction("ToggleCamera", throwIfNotFound: false);
            _refuelAction = _drivingMap.FindAction("Refuel", throwIfNotFound: false);
            _cyclePassengersAction = _drivingMap.FindAction("CyclePassengers", throwIfNotFound: false);
            _toggleAcAction = _drivingMap.FindAction("ToggleAC", throwIfNotFound: false);
        }

        private static InputActionMap BuildFallbackActionMap()
        {
            var map = new InputActionMap("Driving");

            var steer = map.AddAction("Steer", InputActionType.Value);
            steer.AddCompositeBinding("1DAxis")
                .With("Negative", "<Keyboard>/a")
                .With("Positive", "<Keyboard>/d");
            steer.AddCompositeBinding("1DAxis")
                .With("Negative", "<Keyboard>/leftArrow")
                .With("Positive", "<Keyboard>/rightArrow");
            steer.AddBinding("<Gamepad>/leftStick/x");

            var throttle = map.AddAction("Throttle", InputActionType.Value);
            throttle.AddBinding("<Keyboard>/w");
            throttle.AddBinding("<Keyboard>/upArrow");
            throttle.AddBinding("<Gamepad>/rightTrigger");

            var brake = map.AddAction("Brake", InputActionType.Value);
            brake.AddBinding("<Keyboard>/s");
            brake.AddBinding("<Keyboard>/downArrow");
            brake.AddBinding("<Gamepad>/leftTrigger");

            var handbrake = map.AddAction("Handbrake", InputActionType.Button);
            handbrake.AddBinding("<Keyboard>/space");
            handbrake.AddBinding("<Gamepad>/buttonSouth");

            map.AddAction("SwitchEngine", InputActionType.Button, "<Keyboard>/tab")
                .AddBinding("<Keyboard>/e");
            map.AddAction("ToggleCamera", InputActionType.Button, "<Keyboard>/c");
            map.AddAction("Refuel", InputActionType.Button, "<Keyboard>/r");
            map.AddAction("CyclePassengers", InputActionType.Button, "<Keyboard>/p");
            map.AddAction("ToggleAC", InputActionType.Button, "<Keyboard>/f");

            return map;
        }

        private static float ReadSteerValue(InputAction action)
        {
            if (action.activeControl != null && action.activeControl.valueType == typeof(Vector2))
            {
                return action.ReadValue<Vector2>().x;
            }
            return action.ReadValue<float>();
        }

        private void SubscribeButtonCallbacks(bool subscribe)
        {
            if (_switchEngineAction != null)
            {
                if (subscribe) _switchEngineAction.performed += HandleSwitchEngine;
                else _switchEngineAction.performed -= HandleSwitchEngine;
            }
            if (_toggleCameraAction != null)
            {
                if (subscribe) _toggleCameraAction.performed += HandleToggleCamera;
                else _toggleCameraAction.performed -= HandleToggleCamera;
            }
            if (_refuelAction != null)
            {
                if (subscribe) _refuelAction.performed += HandleRefuel;
                else _refuelAction.performed -= HandleRefuel;
            }
            if (_cyclePassengersAction != null)
            {
                if (subscribe) _cyclePassengersAction.performed += HandleCyclePassengers;
                else _cyclePassengersAction.performed -= HandleCyclePassengers;
            }
            if (_toggleAcAction != null)
            {
                if (subscribe) _toggleAcAction.performed += HandleToggleAc;
                else _toggleAcAction.performed -= HandleToggleAc;
            }
        }

        private void HandleSwitchEngine(InputAction.CallbackContext _) => OnSwitchEngineRequested?.Invoke();
        private void HandleToggleCamera(InputAction.CallbackContext _) => OnToggleCameraRequested?.Invoke();
        private void HandleRefuel(InputAction.CallbackContext _) => OnRefuelRequested?.Invoke();
        private void HandleCyclePassengers(InputAction.CallbackContext _) => OnCyclePassengersRequested?.Invoke();
        private void HandleToggleAc(InputAction.CallbackContext _) => OnToggleAcRequested?.Invoke();
    }
}
