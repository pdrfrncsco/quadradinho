using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.Vehicles;
using Quadradinho.World;

namespace Quadradinho.UI
{
    /// <summary>
    /// Drives the Hiace H200 UI Toolkit HUD and Safe-Area multi-touch controls via PanelRenderer.
    /// Exposes explicit state methods for automated mock HUD verification.
    /// </summary>
    [RequireComponent(typeof(PanelRenderer))]
    public sealed class HiaceHUDController : MonoBehaviour
    {
        private const string PetrolClass = "is-petrol";
        private const string DieselClass = "is-diesel";
        private const string LowFuelClass = "is-low";
        private const string HiddenTouchClass = "touch-cluster-hidden";
        private const string GradeUpClass = "grade-badge--up";
        private const string GradeDownClass = "grade-badge--down";
        private const string ActiveChipClass = "is-active";
        private const string MutedChipClass = "is-muted";
        private const string OpenDoorClass = "is-open";
        private const string AtStopClass = "is-at-stop";
        private const string RefuelReadyClass = "is-refuel-ready";
        private const float MinimapRangeMeters = 360f;
        private const int MaxMinimapStopDots = 8;
        private const int MaxMinimapFuelDots = 24;
        private const int MaxMinimapTrafficDots = 28;

        [Header("Scene References")]
        [SerializeField]
        private HiaceWheelController vehicleController;

        [SerializeField]
        private HiaceFuelSystem fuelSystem;

        [SerializeField]
        private HiaceInputReader inputReader;

        [SerializeField]
        private HiaceCameraController cameraController;

        [SerializeField]
        private LuandaGameClock gameClock;

        [SerializeField]
        private AIConductorBehavior conductorBehavior;

        [SerializeField]
        private VehicleQualityComponent vehicleQuality;

        [SerializeField]
        private BoardingResolverComponent boardingResolver;

        [SerializeField]
        private LuandaAmbientTrafficSystem ambientTraffic;

        [SerializeField]
        private HiaceAudioController audioController;

        [Header("Cenas")]
        [SerializeField]
        private string garageSceneName = "01_Garage_Management";

        [Header("Touch & Safe-Area")]
        [SerializeField]
        private bool showTouchControlsOnDesktop = true;

        [SerializeField]
        private float baseSafeMarginPx = 20f;

        private PanelRenderer _panelRenderer;
        private int _lastReloadVersion = -1;
        private bool _isLoadingGarageScene;

        private VisualElement _safeAreaContainer;
        private VisualElement _leftTouchCluster;
        private VisualElement _rightTouchCluster;
        private VisualElement _fuelBarFill;
        private VisualElement _rpmBarFill;

        private Button _engineBadgeButton;
        private Button _passengersButton;
        private Button _cameraButton;
        private Button _acToggleButton;
        private Button _refuelButton;
        private Button _touchToggleButton;
        private Button _garageButton;
        private Button _closeDayButton;
        private Button _fpsToggleButton;
        private Button _muteAudioButton;
        private Button _doorTouchBtn;

        private Label _fuelPriceLabel;
        private Label _fuelLitersLabel;
        private Label _instantRateLabel;
        private Label _avgRateLabel;
        private Label _distanceLabel;
        private Label _tripCostLabel;
        private Label _dailyProjectionLabel;
        private Label _clockLabel;
        private Label _corridorTickerLabel;
        private Label _routeRevenueLabel;
        private Label _stopNoticeLabel;
        private VisualElement _boundaryNoticeBanner;
        private Label _boundaryNoticeLabel;
        private float _boundaryNoticeTimer;
        private Label _passengersBtnLabel;
        private Label _cameraBtnLabel;
        private Label _doorBtnLabel;
        private Label _speedValueLabel;
        private Label _gearBadgeLabel;
        private Label _massLabel;
        private Label _gradeBadgeLabel;

        private VisualElement _closureModal;
        private Label _closureModalBody;
        private Button _closureContinueBtn;
        private Button _closureGoGarageBtn;

        private VisualElement _minimapCard;
        private VisualElement _minimapViewport;
        private VisualElement _minimapStopsLayer;
        private VisualElement _minimapFuelLayer;
        private VisualElement _minimapTrafficLayer;
        private Label _trafficStateLabel;
        private Label _minimapStopLabel;
        private Label _minimapCompassLabel;
        private readonly List<VisualElement> _minimapStopDots = new List<VisualElement>(MaxMinimapStopDots);
        private readonly List<VisualElement> _minimapFuelDots = new List<VisualElement>(MaxMinimapFuelDots);
        private readonly List<VisualElement> _minimapTrafficDots = new List<VisualElement>(MaxMinimapTrafficDots);
        private StopZoneController[] _fallbackStopsCache;
        private FuelStationZone _activeReadyFuelStation;

        private VisualElement _steerLeftBtn;
        private VisualElement _steerRightBtn;
        private VisualElement _hornTouchBtn;
        private VisualElement _handbrakeTouchBtn;
        private VisualElement _brakeTouchBtn;
        private VisualElement _throttleTouchBtn;

        private TouchHoldManipulator _leftManipulator;
        private TouchHoldManipulator _rightManipulator;
        private TouchHoldManipulator _hornManipulator;
        private TouchHoldManipulator _throttleManipulator;
        private TouchHoldManipulator _brakeManipulator;
        private TouchHoldManipulator _handbrakeManipulator;

        private bool _touchLeftHeld;
        private bool _touchRightHeld;
        private bool _touchVisible = true;
        private bool _isMockStateActive;
        private bool _showFpsIndicator;
        private float _fpsAccumulatedSeconds;
        private int _fpsAccumulatedFrames;
        private float _fpsCurrent = 60f;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private Rect? _simulatedSafeArea;

        public VisualElement Root { get; private set; }
        public bool TouchControlsVisible => _touchVisible;
        public bool IsFpsIndicatorVisible => _showFpsIndicator;
        public string GarageSceneName => garageSceneName;

        private void Awake()
        {
            RuntimeFrameRateBootstrap.ApplyFrameRateTargets();
            _panelRenderer = GetComponent<PanelRenderer>();
            _touchVisible = Application.isMobilePlatform || Touchscreen.current != null || showTouchControlsOnDesktop;
            if (ambientTraffic == null)
            {
                ambientTraffic = FindAnyObjectByType<LuandaAmbientTrafficSystem>();
            }
            ResolveAudioController();
        }

        private void OnEnable()
        {
            if (_panelRenderer == null)
            {
                _panelRenderer = GetComponent<PanelRenderer>();
            }

            _lastReloadVersion = -1;
            _isLoadingGarageScene = false;
            _panelRenderer.RegisterUIReloadCallback(OnUIReload);
        }

        private void OnDisable()
        {
            if (_panelRenderer != null)
            {
                _panelRenderer.UnregisterUIReloadCallback(OnUIReload);
            }

            UnbindCallbacks();
            _lastReloadVersion = -1;
            Root = null;
        }

        private void Update()
        {
            if (Root == null)
            {
                return;
            }

            if (_lastSafeArea != Screen.safeArea ||
                _lastScreenSize.x != Screen.width ||
                _lastScreenSize.y != Screen.height)
            {
                ApplySafeArea();
            }

            if (!_isMockStateActive)
            {
                RefreshLiveTelemetry();
            }

            _fpsAccumulatedFrames++;
            _fpsAccumulatedSeconds += Time.unscaledDeltaTime;
            if (_fpsAccumulatedSeconds >= 0.35f)
            {
                _fpsCurrent = _fpsAccumulatedFrames / Mathf.Max(0.001f, _fpsAccumulatedSeconds);
                _fpsAccumulatedFrames = 0;
                _fpsAccumulatedSeconds = 0f;
                RefreshFpsToggleButton();
            }

            if (_boundaryNoticeTimer > 0f)
            {
                _boundaryNoticeTimer -= Time.unscaledDeltaTime;
                if (_boundaryNoticeTimer <= 0f && _boundaryNoticeBanner != null)
                {
                    _boundaryNoticeBanner.style.display = DisplayStyle.None;
                }
            }
        }

        public void BindVehicle(
            HiaceWheelController vehicle,
            HiaceFuelSystem fuel,
            HiaceInputReader reader,
            HiaceCameraController cam,
            LuandaGameClock clock,
            AIConductorBehavior conductor = null,
            VehicleQualityComponent quality = null,
            BoardingResolverComponent resolver = null,
            LuandaAmbientTrafficSystem traffic = null,
            HiaceAudioController audio = null)
        {
            SubscribeRuntimeEvents(false);
            vehicleController = vehicle;
            fuelSystem = fuel;
            inputReader = reader;
            cameraController = cam;
            gameClock = clock;
            if (conductor != null) conductorBehavior = conductor;
            if (quality != null) vehicleQuality = quality;
            if (resolver != null) boardingResolver = resolver;
            if (traffic != null) ambientTraffic = traffic;
            if (audio != null) audioController = audio;
            ResolveAudioController();
            SubscribeRuntimeEvents(true);
            _isMockStateActive = false;
            RefreshAudioMuteButton();
            RefreshDoorButtonState(atStop: false, liveSpeedKmh: vehicleController != null ? vehicleController.SpeedKmh : 0f);
            RefreshLiveTelemetry();
        }

        public void ResetState()
        {
            _isMockStateActive = false;
            _simulatedSafeArea = null;
            _touchLeftHeld = false;
            _touchRightHeld = false;
            _showFpsIndicator = false;
            HandleHornTouchChanged(false);
            RefreshFpsToggleButton();
            RefreshAudioMuteButton();
            RefreshDoorButtonState(atStop: false, liveSpeedKmh: 0f);
            if (_closureModal != null) _closureModal.style.display = DisplayStyle.None;
            if (_stopNoticeLabel != null) _stopNoticeLabel.style.display = DisplayStyle.None;
            _activeReadyFuelStation = null;
            _refuelButton?.EnableInClassList(RefuelReadyClass, false);
            _boundaryNoticeTimer = 0f;
            if (_boundaryNoticeBanner != null) _boundaryNoticeBanner.style.display = DisplayStyle.None;
            SetTouchControlsVisible(true);
            ApplySafeArea();
            SetShowcaseTelemetry(
                engineCode: "2KD-FTV 2.5L D-4D",
                fuelType: FuelType.Diesel,
                fuelLiters: 70f,
                tankCapacityLiters: 70f,
                instantLitersPer100Km: 0f,
                averageLitersPer100Km: 11.5f,
                distanceKm: 0f,
                tripCostKz: 0m,
                projected220KmCostKz: 10626m,
                speedKmh: 0f,
                gearText: "1",
                rpmRatio01: 0.18f,
                passengerCount: 8,
                passengerCapacity: 15,
                totalMassKg: 2730f,
                clockText: "06:30 • CIRCUITO CENTRAL",
                roadGrade: 0f);
        }

        public void SetTouchControlsVisible(bool visible)
        {
            _touchVisible = visible;
            if (_leftTouchCluster != null)
            {
                _leftTouchCluster.EnableInClassList(HiddenTouchClass, !visible);
            }
            if (_rightTouchCluster != null)
            {
                _rightTouchCluster.EnableInClassList(HiddenTouchClass, !visible);
            }
            if (_touchToggleButton != null)
            {
                _touchToggleButton.text = visible ? "Touch: ON" : "Touch: OFF";
            }
        }

        public void SetSimulatedSafeArea(Rect? safeAreaPixels)
        {
            _simulatedSafeArea = safeAreaPixels;
            ApplySafeArea();
        }

        public void SetShowcaseTelemetry(
            string engineCode,
            FuelType fuelType,
            float fuelLiters,
            float tankCapacityLiters,
            float instantLitersPer100Km,
            float averageLitersPer100Km,
            float distanceKm,
            decimal tripCostKz,
            decimal projected220KmCostKz,
            float speedKmh,
            string gearText,
            float rpmRatio01,
            int passengerCount,
            int passengerCapacity,
            float totalMassKg,
            string clockText,
            float roadGrade = 0f)
        {
            if (Root == null)
            {
                return;
            }

            _isMockStateActive = true;
            bool isPetrol = fuelType == FuelType.Petrol;

            if (_engineBadgeButton != null)
            {
                _engineBadgeButton.text = $"{engineCode} • {(isPetrol ? "GASOLINA" : "DIESEL")}";
                _engineBadgeButton.EnableInClassList(PetrolClass, isPetrol);
            }

            if (_fuelPriceLabel != null)
            {
                decimal price = LuandaEconomyConstants.GetFuelPricePerLiterKz(fuelType);
                _fuelPriceLabel.text = $"{price:0} Kz/L";
                _fuelPriceLabel.EnableInClassList(PetrolClass, isPetrol);
                _fuelPriceLabel.EnableInClassList(DieselClass, !isPetrol);
            }

            float ratio01 = tankCapacityLiters > 0f ? Mathf.Clamp01(fuelLiters / tankCapacityLiters) : 0f;
            if (_fuelLitersLabel != null)
            {
                _fuelLitersLabel.text = $"{fuelLiters:0.0} / {tankCapacityLiters:0.0} L ({ratio01 * 100f:0}%)";
            }
            if (_fuelBarFill != null)
            {
                _fuelBarFill.style.width = Length.Percent(ratio01 * 100f);
                _fuelBarFill.EnableInClassList(LowFuelClass, ratio01 <= 0.2f);
            }

            if (_instantRateLabel != null)
            {
                if (speedKmh < 5f && instantLitersPer100Km <= 0.01f)
                {
                    double idleLh = isPetrol ? 1.2 : 0.9;
                    _instantRateLabel.text = $"{idleLh:0.0} L/h";
                }
                else
                {
                    _instantRateLabel.text = $"{Mathf.Clamp(instantLitersPer100Km, 0f, 35f):0.0} L/100";
                }
            }
            if (_avgRateLabel != null) _avgRateLabel.text = $"{averageLitersPer100Km:0.0} L/100";
            if (_distanceLabel != null) _distanceLabel.text = $"{distanceKm:0.00} km";
            if (_tripCostLabel != null) _tripCostLabel.text = $"GASTO VIAGEM: {tripCostKz:N0} Kz";
            if (_dailyProjectionLabel != null) _dailyProjectionLabel.text = $"DIA 220 KM: {projected220KmCostKz:N0} Kz";
            if (_clockLabel != null) _clockLabel.text = clockText;
            if (_passengersBtnLabel != null) _passengersBtnLabel.text = $"{passengerCount}/{passengerCapacity} Pax";
            if (_speedValueLabel != null) _speedValueLabel.text = $"{Mathf.RoundToInt(speedKmh)}";
            if (_gearBadgeLabel != null) _gearBadgeLabel.text = gearText;
            if (_rpmBarFill != null) _rpmBarFill.style.width = Length.Percent(Mathf.Clamp01(rpmRatio01) * 100f);
            UpdateMassAndGradeLabels(totalMassKg, passengerCount, roadGrade);

            UpdateShowcaseMinimap(clockText, isPetrol);
        }

        private void OnUIReload(PanelRenderer renderer, VisualElement rootElement, int version)
        {
            if (version == _lastReloadVersion && Root == rootElement)
            {
                return;
            }

            UnbindCallbacks();
            _lastReloadVersion = version;
            Root = rootElement;

            QueryElements(rootElement);
            BindCallbacks();
            SetTouchControlsVisible(_touchVisible);
            RefreshFpsToggleButton();
            RefreshAudioMuteButton();
            RefreshDoorButtonState(atStop: false, liveSpeedKmh: 0f);
            ApplySafeArea();

            if (!_isMockStateActive)
            {
                RefreshLiveTelemetry();
            }

            _fpsAccumulatedFrames++;
            _fpsAccumulatedSeconds += Time.unscaledDeltaTime;
            if (_fpsAccumulatedSeconds >= 0.35f)
            {
                _fpsCurrent = _fpsAccumulatedFrames / Mathf.Max(0.001f, _fpsAccumulatedSeconds);
                _fpsAccumulatedFrames = 0;
                _fpsAccumulatedSeconds = 0f;
                RefreshFpsToggleButton();
            }

            if (_boundaryNoticeTimer > 0f)
            {
                _boundaryNoticeTimer -= Time.unscaledDeltaTime;
                if (_boundaryNoticeTimer <= 0f && _boundaryNoticeBanner != null)
                {
                    _boundaryNoticeBanner.style.display = DisplayStyle.None;
                }
            }
        }

        private void QueryElements(VisualElement root)
        {
            _safeAreaContainer = root.Q<VisualElement>("safeAreaContainer");
            _leftTouchCluster = root.Q<VisualElement>("leftTouchCluster");
            _rightTouchCluster = root.Q<VisualElement>("rightTouchCluster");
            _fuelBarFill = root.Q<VisualElement>("fuelBarFill");
            _rpmBarFill = root.Q<VisualElement>("rpmBarFill");

            _engineBadgeButton = root.Q<Button>("engineBadgeButton");
            _passengersButton = root.Q<Button>("passengersButton");
            _cameraButton = root.Q<Button>("cameraButton");
            _acToggleButton = root.Q<Button>("acToggleButton");
            _refuelButton = root.Q<Button>("refuelButton");
            _touchToggleButton = root.Q<Button>("touchToggleButton");
            _garageButton = root.Q<Button>("garageButton");
            _closeDayButton = root.Q<Button>("closeDayButton");
            _fpsToggleButton = root.Q<Button>("fpsToggleButton");
            _muteAudioButton = root.Q<Button>("muteAudioButton");
            _doorTouchBtn = root.Q<Button>("doorTouchBtn");

            _fuelPriceLabel = root.Q<Label>("fuelPriceLabel");
            _fuelLitersLabel = root.Q<Label>("fuelLitersLabel");
            _instantRateLabel = root.Q<Label>("instantRateLabel");
            _avgRateLabel = root.Q<Label>("avgRateLabel");
            _distanceLabel = root.Q<Label>("distanceLabel");
            _tripCostLabel = root.Q<Label>("tripCostLabel");
            _dailyProjectionLabel = root.Q<Label>("dailyProjectionLabel");
            _clockLabel = root.Q<Label>("clockLabel");
            _corridorTickerLabel = root.Q<Label>("corridorTickerLabel");
            _routeRevenueLabel = root.Q<Label>("routeRevenueLabel");
            _stopNoticeLabel = root.Q<Label>("stopNoticeLabel");
            _boundaryNoticeBanner = root.Q<VisualElement>("boundaryNoticeBanner");
            _boundaryNoticeLabel = root.Q<Label>("boundaryNoticeLabel");
            _passengersBtnLabel = root.Q<Label>("passengersBtnLabel");
            _cameraBtnLabel = root.Q<Label>("cameraBtnLabel");
            _doorBtnLabel = root.Q<Label>("doorBtnLabel");
            _speedValueLabel = root.Q<Label>("speedValueLabel");
            _gearBadgeLabel = root.Q<Label>("gearBadgeLabel");
            _massLabel = root.Q<Label>("massLabel");
            _gradeBadgeLabel = root.Q<Label>("gradeBadgeLabel");

            _closureModal = root.Q<VisualElement>("closureModal");
            _closureModalBody = root.Q<Label>("closureModalBody");
            _closureContinueBtn = root.Q<Button>("closureContinueBtn");
            _closureGoGarageBtn = root.Q<Button>("closureGoGarageBtn");

            _minimapCard = root.Q<VisualElement>("minimapCard");
            _minimapViewport = root.Q<VisualElement>("minimapViewport");
            _minimapStopsLayer = root.Q<VisualElement>("minimapStopsLayer");
            _minimapFuelLayer = root.Q<VisualElement>("minimapFuelLayer");
            _minimapTrafficLayer = root.Q<VisualElement>("minimapTrafficLayer");
            _trafficStateLabel = root.Q<Label>("trafficStateLabel");
            _minimapStopLabel = root.Q<Label>("minimapStopLabel");
            _minimapCompassLabel = root.Q<Label>("minimapCompassLabel");

            InitializeMinimapPools();

            _steerLeftBtn = root.Q<VisualElement>("steerLeftBtn");
            _steerRightBtn = root.Q<VisualElement>("steerRightBtn");
            _hornTouchBtn = root.Q<VisualElement>("hornTouchBtn");
            _handbrakeTouchBtn = root.Q<VisualElement>("handbrakeTouchBtn");
            _brakeTouchBtn = root.Q<VisualElement>("brakeTouchBtn");
            _throttleTouchBtn = root.Q<VisualElement>("throttleTouchBtn");
        }

        private void BindCallbacks()
        {
            if (_safeAreaContainer != null)
            {
                _safeAreaContainer.RegisterCallback<GeometryChangedEvent>(OnSafeAreaGeometryChanged);
            }

            if (_engineBadgeButton != null) _engineBadgeButton.clicked += HandleEngineSwitchClicked;
            if (_passengersButton != null) _passengersButton.clicked += HandlePassengersClicked;
            if (_cameraButton != null) _cameraButton.clicked += HandleCameraClicked;
            if (_acToggleButton != null) _acToggleButton.clicked += HandleAcToggleClicked;
            if (_refuelButton != null) _refuelButton.clicked += HandleRefuelClicked;
            if (_touchToggleButton != null) _touchToggleButton.clicked += HandleTouchToggleClicked;
            if (_garageButton != null) _garageButton.clicked += HandleGarageClicked;
            if (_closeDayButton != null) _closeDayButton.clicked += HandleCloseDayClicked;
            if (_fpsToggleButton != null) _fpsToggleButton.clicked += HandleFpsToggleClicked;
            if (_muteAudioButton != null) _muteAudioButton.clicked += HandleMuteAudioClicked;
            if (_doorTouchBtn != null) _doorTouchBtn.clicked += HandleDoorToggleClicked;
            if (_closureContinueBtn != null) _closureContinueBtn.clicked += HandleClosureContinueClicked;
            if (_closureGoGarageBtn != null) _closureGoGarageBtn.clicked += HandleConfirmClosureGoGarageClicked;
            SubscribeRuntimeEvents(true);
            CircuitBoundaryTrigger.OnBoundaryNoticeRequested += ShowBoundaryNotice;
            FuelStationZone.OnPlayerFuelZoneChanged += HandleFuelZoneChanged;

            _leftManipulator = new TouchHoldManipulator(pressed =>
            {
                _touchLeftHeld = pressed;
                UpdateTouchSteer();
            });
            _rightManipulator = new TouchHoldManipulator(pressed =>
            {
                _touchRightHeld = pressed;
                UpdateTouchSteer();
            });
            _hornManipulator = new TouchHoldManipulator(HandleHornTouchChanged);
            _throttleManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchThrottle(pressed ? 1f : 0f));
            _brakeManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchBrake(pressed ? 1f : 0f));
            _handbrakeManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchHandbrake(pressed));

            _steerLeftBtn?.AddManipulator(_leftManipulator);
            _steerRightBtn?.AddManipulator(_rightManipulator);
            _hornTouchBtn?.AddManipulator(_hornManipulator);
            _throttleTouchBtn?.AddManipulator(_throttleManipulator);
            _brakeTouchBtn?.AddManipulator(_brakeManipulator);
            _handbrakeTouchBtn?.AddManipulator(_handbrakeManipulator);
        }

        private void UnbindCallbacks()
        {
            if (_safeAreaContainer != null)
            {
                _safeAreaContainer.UnregisterCallback<GeometryChangedEvent>(OnSafeAreaGeometryChanged);
            }

            if (_engineBadgeButton != null) _engineBadgeButton.clicked -= HandleEngineSwitchClicked;
            if (_passengersButton != null) _passengersButton.clicked -= HandlePassengersClicked;
            if (_cameraButton != null) _cameraButton.clicked -= HandleCameraClicked;
            if (_acToggleButton != null) _acToggleButton.clicked -= HandleAcToggleClicked;
            if (_refuelButton != null) _refuelButton.clicked -= HandleRefuelClicked;
            if (_touchToggleButton != null) _touchToggleButton.clicked -= HandleTouchToggleClicked;
            if (_garageButton != null) _garageButton.clicked -= HandleGarageClicked;
            if (_closeDayButton != null) _closeDayButton.clicked -= HandleCloseDayClicked;
            if (_fpsToggleButton != null) _fpsToggleButton.clicked -= HandleFpsToggleClicked;
            if (_muteAudioButton != null) _muteAudioButton.clicked -= HandleMuteAudioClicked;
            if (_doorTouchBtn != null) _doorTouchBtn.clicked -= HandleDoorToggleClicked;
            if (_closureContinueBtn != null) _closureContinueBtn.clicked -= HandleClosureContinueClicked;
            if (_closureGoGarageBtn != null) _closureGoGarageBtn.clicked -= HandleConfirmClosureGoGarageClicked;
            SubscribeRuntimeEvents(false);
            CircuitBoundaryTrigger.OnBoundaryNoticeRequested -= ShowBoundaryNotice;
            FuelStationZone.OnPlayerFuelZoneChanged -= HandleFuelZoneChanged;

            if (_steerLeftBtn != null && _leftManipulator != null) _steerLeftBtn.RemoveManipulator(_leftManipulator);
            if (_steerRightBtn != null && _rightManipulator != null) _steerRightBtn.RemoveManipulator(_rightManipulator);
            if (_hornTouchBtn != null && _hornManipulator != null) _hornTouchBtn.RemoveManipulator(_hornManipulator);
            if (_throttleTouchBtn != null && _throttleManipulator != null) _throttleTouchBtn.RemoveManipulator(_throttleManipulator);
            if (_brakeTouchBtn != null && _brakeManipulator != null) _brakeTouchBtn.RemoveManipulator(_brakeManipulator);
            if (_handbrakeTouchBtn != null && _handbrakeManipulator != null) _handbrakeTouchBtn.RemoveManipulator(_handbrakeManipulator);
        }

        private void OnSafeAreaGeometryChanged(GeometryChangedEvent _)
        {
            ApplySafeArea();
        }

        private void ApplySafeArea()
        {
            if (SafeAreaHelper.ApplySafeAreaPadding(_safeAreaContainer, baseSafeMarginPx, _simulatedSafeArea))
            {
                _lastSafeArea = Screen.safeArea;
                _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            }
        }

        private void UpdateTouchSteer()
        {
            float steer = (_touchRightHeld ? 1f : 0f) - (_touchLeftHeld ? 1f : 0f);
            inputReader?.SetTouchSteer(steer);
        }

        private void HandleEngineSwitchClicked()
        {
            _isMockStateActive = false;
            if (inputReader != null) inputReader.TriggerSwitchEngine();
            else fuelSystem?.CycleSpec();
        }

        private void HandlePassengersClicked()
        {
            _isMockStateActive = false;
            if (inputReader != null) inputReader.TriggerCyclePassengers();
            else fuelSystem?.CyclePassengerPreset();
        }

        private void HandleCameraClicked()
        {
            if (inputReader != null) inputReader.TriggerToggleCamera();
            else cameraController?.ToggleView();
        }

        private void HandleRefuelClicked()
        {
            _isMockStateActive = false;
            if (inputReader != null) inputReader.TriggerRefuel();
            else fuelSystem?.RefuelFull();
        }

        private void HandleTouchToggleClicked()
        {
            SetTouchControlsVisible(!_touchVisible);
        }

        private void HandleAcToggleClicked()
        {
            _isMockStateActive = false;
            if (inputReader != null) inputReader.TriggerToggleAc();
            else fuelSystem?.ToggleAc();
        }

        private void HandleFpsToggleClicked()
        {
            _showFpsIndicator = !_showFpsIndicator;
            RefreshFpsToggleButton();
        }

        private void HandleMuteAudioClicked()
        {
            ResolveAudioController();
            if (audioController != null)
            {
                audioController.ToggleMute();
            }
            else
            {
                bool nextMuted = PlayerPrefs.GetInt(HiaceAudioController.MutePlayerPrefsKey, 0) != 1;
                PlayerPrefs.SetInt(HiaceAudioController.MutePlayerPrefsKey, nextMuted ? 1 : 0);
                PlayerPrefs.Save();
            }
            RefreshAudioMuteButton();
        }

        private void HandleHornTouchChanged(bool pressed)
        {
            inputReader?.SetTouchHorn(pressed);
            if (inputReader == null)
            {
                ResolveAudioController();
                audioController?.SetHornActive(pressed);
            }
        }

        private void HandleDoorToggleClicked()
        {
            _isMockStateActive = false;
            if (conductorBehavior == null && vehicleController != null)
            {
                conductorBehavior = vehicleController.GetComponent<AIConductorBehavior>();
            }
            if (conductorBehavior == null && fuelSystem != null)
            {
                conductorBehavior = fuelSystem.GetComponent<AIConductorBehavior>();
            }

            float liveSpeedKmh = vehicleController != null ? vehicleController.SpeedKmh : 0f;
            IReadOnlyList<StopZoneController> stops = ResolveStopsList();
            StopZoneController activeStop = null;
            for (int i = 0; i < stops.Count; i++)
            {
                if (stops[i] != null && stops[i].IsPlayerInside)
                {
                    activeStop = stops[i];
                    break;
                }
            }

            if (activeStop != null)
            {
                if (liveSpeedKmh > 6.5f)
                {
                    HandleStopNotice($"Abrande abaixo de 6 km/h para abrir a porta em {activeStop.ActiveStopDisplayName}.");
                    return;
                }

                bool toggled = activeStop.TryManualToggleDoor(conductorBehavior);
                if (!toggled && conductorBehavior != null)
                {
                    conductorBehavior.ToggleSlidingDoor(activeStop.ActiveStopDisplayName);
                }

                if (conductorBehavior != null)
                {
                    HandleStopNotice(conductorBehavior.IsDoorOpen
                        ? $"Porta aberta em {activeStop.ActiveStopDisplayName}."
                        : $"Porta fechada em {activeStop.ActiveStopDisplayName}.");
                }
                RefreshDoorButtonState(true, liveSpeedKmh);
                return;
            }

            if (liveSpeedKmh > 12f)
            {
                HandleStopNotice("Abrande a viatura para abrir a porta lateral em segurança.");
                return;
            }

            if (conductorBehavior != null)
            {
                conductorBehavior.ToggleSlidingDoor("Via Urbana");
                HandleStopNotice(conductorBehavior.IsDoorOpen ? "Porta lateral aberta." : "Porta lateral fechada.");
                RefreshDoorButtonState(false, liveSpeedKmh);
            }
        }

        private void HandleConfirmClosureGoGarageClicked()
        {
            CompanyFleetSession.ConfirmRoadClosureAndPersist();
            HandleGarageClicked();
        }

        private void HandleGarageClicked()
        {
            if (_isLoadingGarageScene)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(garageSceneName) || !Application.CanStreamedLevelBeLoaded(garageSceneName))
            {
                Debug.LogError(
                    $"[Quadradinho] A cena da garagem '{garageSceneName}' não está incluída nem activa no Build Profile / EditorBuildSettings.");
                HandleStopNotice($"Garagem '{garageSceneName}' disponível via EditorBuildSettings.");
                return;
            }

            _isLoadingGarageScene = true;
            _garageButton?.SetEnabled(false);
            _closureGoGarageBtn?.SetEnabled(false);

            AsyncOperation loadOperation = SceneManager.LoadSceneAsync(garageSceneName, LoadSceneMode.Single);
            if (loadOperation == null)
            {
                _isLoadingGarageScene = false;
                _garageButton?.SetEnabled(true);
                _closureGoGarageBtn?.SetEnabled(true);
                Debug.LogError($"[Quadradinho] Falha ao iniciar LoadSceneAsync para '{garageSceneName}'.");
            }
        }

        public void HandleCloseDayClicked()
        {
            if (boardingResolver != null)
            {
                _closeDayButton?.SetEnabled(false);
                try
                {
                    Task<AuthoritativeDayClosureOutcome> task = boardingResolver.CompleteOperationalDayAsync();
                    if (task.IsCompletedSuccessfully)
                    {
                        _closeDayButton?.SetEnabled(true);
                        AuthoritativeDayClosureOutcome outcome = task.Result;
                        PresentClosureModal(outcome.EffectiveClosure, outcome.EventsPtAo);
                    }
                    else
                    {
                        _ = AwaitClosureModalAsync(task);
                    }
                    return;
                }
                catch (Exception ex)
                {
                    _closeDayButton?.SetEnabled(true);
                    Debug.LogWarning($"[Quadradinho] Fallback local ao fechar dia na HUD: {ex.Message}");
                }
            }

            DailyClosureResult closure = conductorBehavior != null
                ? conductorBehavior.BuildDailyClosureResult()
                : DailyClosureService.ComputeReferenceDayClosure(
                    fuelSystem != null && fuelSystem.ActiveSpec != null ? fuelSystem.ActiveSpec.fuelType : FuelType.Diesel,
                    fuelSystem != null && fuelSystem.ActiveSpec != null ? fuelSystem.ActiveSpec.urbanConsumptionLitersPer100Km : 11.5,
                    default,
                    default);

            PresentClosureModal(closure, null);
        }

        private async Task AwaitClosureModalAsync(Task<AuthoritativeDayClosureOutcome> task)
        {
            try
            {
                AuthoritativeDayClosureOutcome outcome = await task;
                if (this == null) return;
                PresentClosureModal(outcome.EffectiveClosure, outcome.EventsPtAo);
            }
            catch (Exception ex)
            {
                if (this == null) return;
                Debug.LogWarning($"[Quadradinho] Erro assíncrono no fecho do dia ({ex.Message}); apresentando resumo local.");
                DailyClosureResult fallback = conductorBehavior != null
                    ? conductorBehavior.BuildDailyClosureResult()
                    : DailyClosureService.ComputeReferenceDayClosure(
                        fuelSystem != null && fuelSystem.ActiveSpec != null ? fuelSystem.ActiveSpec.fuelType : FuelType.Diesel,
                        fuelSystem != null && fuelSystem.ActiveSpec != null ? fuelSystem.ActiveSpec.urbanConsumptionLitersPer100Km : 11.5,
                        default,
                        default);
                PresentClosureModal(fallback, null);
            }
            finally
            {
                if (this != null)
                {
                    _closeDayButton?.SetEnabled(true);
                }
            }
        }

        private void PresentClosureModal(in DailyClosureResult closure, IReadOnlyList<string> eventsPtAo)
        {
            if (_closureModal != null && _closureModalBody != null)
            {
                _closureModalBody.text = GarageManagementController.FormatClosureText(in closure, eventsPtAo);
                _closureModal.style.display = DisplayStyle.Flex;
            }
        }

        private void HandleClosureContinueClicked()
        {
            if (_closureModal != null)
            {
                _closureModal.style.display = DisplayStyle.None;
            }
        }

        private void ResolveAudioController()
        {
            if (audioController != null) return;
            if (vehicleController != null) audioController = vehicleController.GetComponent<HiaceAudioController>();
            if (audioController == null && fuelSystem != null) audioController = fuelSystem.GetComponent<HiaceAudioController>();
            if (audioController == null) audioController = FindAnyObjectByType<HiaceAudioController>();
        }

        private void SubscribeRuntimeEvents(bool subscribe)
        {
            if (boardingResolver != null)
            {
                boardingResolver.OnStatusBannerUpdated -= HandleStopNotice;
                if (subscribe) boardingResolver.OnStatusBannerUpdated += HandleStopNotice;
            }
            if (fuelSystem != null)
            {
                fuelSystem.OnRefueled -= HandleVehicleRefueled;
                if (subscribe) fuelSystem.OnRefueled += HandleVehicleRefueled;
            }
            if (gameClock != null)
            {
                gameClock.OnOperationalShiftEnded -= HandleOperationalShiftEnded;
                if (subscribe) gameClock.OnOperationalShiftEnded += HandleOperationalShiftEnded;
            }
            if (inputReader != null)
            {
                inputReader.OnToggleDoorRequested -= HandleDoorToggleClicked;
                if (subscribe) inputReader.OnToggleDoorRequested += HandleDoorToggleClicked;
            }
            if (conductorBehavior != null)
            {
                conductorBehavior.OnSlidingDoorStateChanged -= HandleConductorDoorChanged;
                conductorBehavior.OnFareCollected -= HandleConductorFareCollected;
                if (subscribe)
                {
                    conductorBehavior.OnSlidingDoorStateChanged += HandleConductorDoorChanged;
                    conductorBehavior.OnFareCollected += HandleConductorFareCollected;
                }
            }
            if (audioController != null)
            {
                audioController.OnMuteChanged -= HandleAudioMuteChanged;
                if (subscribe) audioController.OnMuteChanged += HandleAudioMuteChanged;
            }
        }

        private void HandleFuelZoneChanged(FuelStationZone station, bool isReady)
        {
            RefreshFuelStationPrompt(station != null && isReady ? station : null);
        }

        private void RefreshFuelStationPrompt(FuelStationZone readyStation)
        {
            _refuelButton?.EnableInClassList(RefuelReadyClass, readyStation != null);
            if (readyStation != null && _activeReadyFuelStation != readyStation)
            {
                string msg = readyStation.BuildHudNoticeMessage();
                ShowBoundaryNotice(msg, 4.5f);
                if (!IsVehicleAtAnyStop())
                {
                    HandleStopNotice(msg);
                }
            }
            else if (readyStation == null && _activeReadyFuelStation != null && !IsVehicleAtAnyStop())
            {
                HandleStopNotice(string.Empty);
            }
            _activeReadyFuelStation = readyStation;
        }

        private void HandleVehicleRefueled(float litersAdded, decimal costKz)
        {
            if (litersAdded <= 0.05f || fuelSystem == null)
            {
                return;
            }

            ShowBoundaryNotice(
                $"Abastecido: +{litersAdded:0.0} L • -{costKz:N0} Kz ({fuelSystem.EffectiveFuelPricePerLiterKz:0} Kz/L)",
                3.5f);
        }

        private void HandleOperationalShiftEnded(int _)
        {
            if (_closureModal != null && _closureModal.style.display == DisplayStyle.Flex)
            {
                return;
            }
            HandleCloseDayClicked();
        }

        private void HandleConductorDoorChanged(bool _)
        {
            float liveSpeed = vehicleController != null ? vehicleController.SpeedKmh : 0f;
            bool atStop = IsVehicleAtAnyStop();
            RefreshDoorButtonState(atStop, liveSpeed);
        }

        private void HandleConductorFareCollected(int paxCount, decimal fareKz)
        {
            if (paxCount <= 0 || fareKz <= 0m)
            {
                return;
            }
            HandleStopNotice($"+{fareKz:N0} Kz ({paxCount} pax cobrados)");
        }

        private void HandleAudioMuteChanged(bool _)
        {
            RefreshAudioMuteButton();
        }

        private bool IsVehicleAtAnyStop()
        {
            IReadOnlyList<StopZoneController> stops = ResolveStopsList();
            for (int i = 0; i < stops.Count; i++)
            {
                if (stops[i] != null && stops[i].IsPlayerInside)
                {
                    return true;
                }
            }
            return false;
        }

        private void RefreshFpsToggleButton()
        {
            if (_fpsToggleButton == null)
            {
                return;
            }

            _fpsToggleButton.EnableInClassList(ActiveChipClass, _showFpsIndicator);
            if (_showFpsIndicator)
            {
                float frameMs = 1000f / Mathf.Max(1f, _fpsCurrent);
                _fpsToggleButton.text = $"{Mathf.RoundToInt(_fpsCurrent)} FPS • {frameMs:0.0}ms";
            }
            else
            {
                _fpsToggleButton.text = "FPS";
            }
        }

        private void RefreshAudioMuteButton()
        {
            if (_muteAudioButton == null)
            {
                return;
            }

            bool isMuted = audioController != null
                ? audioController.IsMuted
                : (PlayerPrefs.GetInt(HiaceAudioController.MutePlayerPrefsKey, 0) == 1);
            _muteAudioButton.text = isMuted ? "Som: OFF" : "Som: ON";
            _muteAudioButton.EnableInClassList(MutedChipClass, isMuted);
        }

        private void RefreshDoorButtonState(bool atStop, float liveSpeedKmh)
        {
            if (_doorTouchBtn == null)
            {
                return;
            }

            bool isOpen = conductorBehavior != null && conductorBehavior.IsDoorOpen;
            _doorTouchBtn.EnableInClassList(OpenDoorClass, isOpen);
            _doorTouchBtn.EnableInClassList(AtStopClass, !isOpen && atStop && liveSpeedKmh <= 6.5f);

            if (_doorBtnLabel != null)
            {
                _doorBtnLabel.text = isOpen
                    ? "ABERTA"
                    : (atStop && liveSpeedKmh <= 6.5f ? "EMBARCAR" : "FECHADA");
            }
        }

        private void HandleStopNotice(string message)
        {
            if (_stopNoticeLabel == null) return;
            _stopNoticeLabel.text = message;
            _stopNoticeLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public void ShowBoundaryNotice(string message, float durationSeconds = 4.5f)
        {
            if (_boundaryNoticeBanner == null || _boundaryNoticeLabel == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(message))
            {
                _boundaryNoticeTimer = 0f;
                _boundaryNoticeBanner.style.display = DisplayStyle.None;
                return;
            }

            _boundaryNoticeLabel.text = message;
            _boundaryNoticeBanner.style.display = DisplayStyle.Flex;
            _boundaryNoticeTimer = Mathf.Max(0.5f, durationSeconds);
        }

        private void RefreshLiveTelemetry()
        {
            if (Root == null || fuelSystem == null || fuelSystem.ActiveSpec == null)
            {
                return;
            }

            VehicleSpecSO spec = fuelSystem.ActiveSpec;
            bool isPetrol = spec.fuelType == FuelType.Petrol;

            if (_engineBadgeButton != null)
            {
                _engineBadgeButton.text = $"{spec.engineCode} • {(isPetrol ? "GASOLINA" : "DIESEL")}";
                _engineBadgeButton.EnableInClassList(PetrolClass, isPetrol);
            }

            if (_fuelPriceLabel != null)
            {
                _fuelPriceLabel.text = $"{fuelSystem.EffectiveFuelPricePerLiterKz:0} Kz/L";
                _fuelPriceLabel.EnableInClassList(PetrolClass, isPetrol);
                _fuelPriceLabel.EnableInClassList(DieselClass, !isPetrol);
            }

            float ratio01 = fuelSystem.FuelRatio01;
            if (_fuelLitersLabel != null)
            {
                _fuelLitersLabel.text = $"{fuelSystem.CurrentFuelLiters:0.0} / {fuelSystem.TankCapacityLiters:0.0} L ({ratio01 * 100f:0}%)";
            }
            if (_fuelBarFill != null)
            {
                _fuelBarFill.style.width = Length.Percent(ratio01 * 100f);
                _fuelBarFill.EnableInClassList(LowFuelClass, ratio01 <= 0.2f);
            }

            double displayAvg = fuelSystem.DistanceTraveledKm > 0.05
                ? fuelSystem.AverageLitersPer100Km
                : spec.urbanConsumptionLitersPer100Km;

            float liveSpeedKmh = vehicleController != null ? vehicleController.SpeedKmh : (float)fuelSystem.CurrentSpeedKmh;
            if (_instantRateLabel != null)
            {
                if (liveSpeedKmh < 5f)
                {
                    double idleRate = fuelSystem.InstantLitersPerHour > 0.0
                        ? fuelSystem.InstantLitersPerHour
                        : fuelSystem.EffectiveIdleLitersPerHour;
                    _instantRateLabel.text = $"{idleRate:0.0} L/h";
                }
                else
                {
                    float clampedInstant = Mathf.Clamp((float)fuelSystem.InstantLitersPer100Km, 0f, 35f);
                    _instantRateLabel.text = $"{clampedInstant:0.0} L/100";
                }
            }
            if (_avgRateLabel != null) _avgRateLabel.text = $"{displayAvg:0.0} L/100";
            if (_distanceLabel != null) _distanceLabel.text = $"{fuelSystem.DistanceTraveledKm:0.00} km";
            if (_tripCostLabel != null) _tripCostLabel.text = $"GASTO VIAGEM: {fuelSystem.TotalFuelCostKz:N0} Kz";
            if (_dailyProjectionLabel != null) _dailyProjectionLabel.text = $"DIA 220 KM: {fuelSystem.Projected220KmCostKz:N0} Kz";

            if (_clockLabel != null)
            {
                string timeText = gameClock != null ? gameClock.FormatClock() : "06:30";
                string corridorLabel = boardingResolver != null
                    ? boardingResolver.ActiveCorridorDisplayName.ToUpperInvariant()
                    : MarketSimulationEngine.GetCorridor(CompanyFleetSession.SelectedCorridor).DisplayName.ToUpperInvariant();
                _clockLabel.text = $"{timeText} • {corridorLabel}";
            }

            if (_corridorTickerLabel != null)
            {
                _corridorTickerLabel.text = CompanyFleetSession.CurrentMarketShock.RadioHeadlinePtAo;
            }

            if (_passengersBtnLabel != null)
            {
                _passengersBtnLabel.text = $"{fuelSystem.PassengerCount}/{spec.passengerCapacity} Pax";
            }

            if (_acToggleButton != null)
            {
                _acToggleButton.text = !fuelSystem.HasFunctionalAcInstalled
                    ? "AC: N/D"
                    : (fuelSystem.IsAcRunning ? "AC: ON" : "AC: OFF");
            }

            if (_routeRevenueLabel != null)
            {
                int qual = vehicleQuality != null ? vehicleQuality.QualityIndex : 70;
                int trips = conductorBehavior != null ? conductorBehavior.DailyTripsCompleted : 0;
                decimal gross = conductorBehavior != null ? conductorBehavior.DailyGrossCollectedKz : 0m;
                _routeRevenueLabel.text = $"Qualidade {qual}/100 • {trips} Corridas • {gross:N0} Kz";
            }

            if (_cameraBtnLabel != null && cameraController != null)
            {
                _cameraBtnLabel.text = cameraController.ActiveView == HiaceCameraController.CameraViewMode.ExteriorChase
                    ? "Ext. [C]"
                    : "Cabine [C]";
            }

            float totalMass = fuelSystem.CurrentMassKg;
            float liveGrade = vehicleController != null ? vehicleController.CurrentRoadGrade : fuelSystem.CurrentRoadGrade;

            if (vehicleController != null)
            {
                if (_speedValueLabel != null) _speedValueLabel.text = $"{Mathf.RoundToInt(vehicleController.SpeedKmh)}";
                if (_gearBadgeLabel != null) _gearBadgeLabel.text = vehicleController.IsReversing ? "R" : $"{vehicleController.CurrentGear}";
                if (_rpmBarFill != null) _rpmBarFill.style.width = Length.Percent(Mathf.Clamp01(vehicleController.NormalizedRpm) * 100f);
            }

            UpdateMassAndGradeLabels(totalMass, fuelSystem.PassengerCount, liveGrade);

            RefreshMinimapAndStops(liveSpeedKmh);

            FuelStationZone readyFuel = null;
            var stations = FuelStationZone.ActiveStations;
            for (int i = 0; i < stations.Count; i++)
            {
                FuelStationZone st = stations[i];
                if (st != null && st.IsPlayerInside && liveSpeedKmh <= st.RefuelSpeedThresholdKmh)
                {
                    readyFuel = st;
                    break;
                }
            }
            RefreshFuelStationPrompt(readyFuel);
        }

        private void UpdateMassAndGradeLabels(float totalMassKg, int passengerCount, float roadGrade)
        {
            if (_massLabel != null)
            {
                string tonnageText = (Mathf.Max(0f, totalMassKg) / 1000f)
                    .ToString("0.00", CultureInfo.InvariantCulture)
                    .Replace('.', ',');
                _massLabel.text = $"{tonnageText} t • {passengerCount} Pax";
            }

            if (_gradeBadgeLabel != null)
            {
                int gradePct = Mathf.RoundToInt(roadGrade * 100f);
                bool isUp = gradePct >= 1;
                bool isDown = gradePct <= -1;

                _gradeBadgeLabel.text = isUp
                    ? $"+{gradePct}%"
                    : (isDown ? $"{gradePct}%" : "0%");
                _gradeBadgeLabel.EnableInClassList(GradeUpClass, isUp);
                _gradeBadgeLabel.EnableInClassList(GradeDownClass, isDown);
            }
        }

        private void InitializeMinimapPools()
        {
            _minimapStopDots.Clear();
            _minimapFuelDots.Clear();
            _minimapTrafficDots.Clear();

            if (_minimapTrafficLayer != null)
            {
                _minimapTrafficLayer.Clear();
                for (int i = 0; i < MaxMinimapTrafficDots; i++)
                {
                    var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                    dot.AddToClassList("minimap-traffic-dot");
                    dot.style.display = DisplayStyle.None;
                    _minimapTrafficLayer.Add(dot);
                    _minimapTrafficDots.Add(dot);
                }
            }

            if (_minimapFuelLayer != null)
            {
                _minimapFuelLayer.Clear();
                for (int i = 0; i < MaxMinimapFuelDots; i++)
                {
                    var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                    dot.AddToClassList("minimap-fuel-dot");
                    dot.style.display = DisplayStyle.None;
                    _minimapFuelLayer.Add(dot);
                    _minimapFuelDots.Add(dot);
                }
            }

            if (_minimapStopsLayer != null)
            {
                _minimapStopsLayer.Clear();
                for (int i = 0; i < MaxMinimapStopDots; i++)
                {
                    var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                    dot.AddToClassList("minimap-stop-dot");
                    dot.style.display = DisplayStyle.None;
                    _minimapStopsLayer.Add(dot);
                    _minimapStopDots.Add(dot);
                }
            }
        }

        private void UpdateShowcaseMinimap(string clockText, bool isPeakShowcase)
        {
            if (_trafficStateLabel != null)
            {
                bool peak = isPeakShowcase || (!string.IsNullOrEmpty(clockText) && clockText.Contains("PICO"));
                _trafficStateLabel.text = peak ? "PICO • 28 viat." : "MOD. • 20 viat.";
                _trafficStateLabel.EnableInClassList("is-peak", peak);
                _trafficStateLabel.EnableInClassList("is-night", false);
            }

            if (_minimapCard != null)
            {
                _minimapCard.EnableInClassList("is-approaching", true);
                _minimapCard.EnableInClassList("is-at-stop", false);
            }

            if (_minimapStopLabel != null)
            {
                _minimapStopLabel.text = "PRÓXIMA ↑: Terminal da Mutamba • 180 m (12 pax)";
                _minimapStopLabel.EnableInClassList("is-approaching", true);
                _minimapStopLabel.EnableInClassList("is-at-stop", false);
            }

            if (_minimapStopDots.Count >= 2)
            {
                GetViewportSize(out float vw, out float vh);
                PositionMinimapDot(_minimapStopDots[0], vw * 0.5f, vh * 0.24f, 11f, isActive: false, isNext: true);
                PositionMinimapDot(_minimapStopDots[1], vw * 0.72f, vh * 0.42f, 9f, isActive: false, isNext: false);
                for (int i = 2; i < _minimapStopDots.Count; i++)
                {
                    _minimapStopDots[i].style.display = DisplayStyle.None;
                }
            }

            for (int i = 0; i < _minimapFuelDots.Count; i++)
            {
                _minimapFuelDots[i].style.display = DisplayStyle.None;
            }

            for (int i = 0; i < _minimapTrafficDots.Count; i++)
            {
                _minimapTrafficDots[i].style.display = DisplayStyle.None;
            }
        }

        private void RefreshMinimapAndStops(float liveSpeedKmh)
        {
            if (_minimapCard == null)
            {
                return;
            }

            if (ambientTraffic == null)
            {
                ambientTraffic = FindAnyObjectByType<LuandaAmbientTrafficSystem>();
            }

            if (_trafficStateLabel != null)
            {
                int count = ambientTraffic != null ? ambientTraffic.ActiveVehicleCount : 0;
                bool isPeak = ambientTraffic != null
                    ? ambientTraffic.IsRushHourDensity
                    : (gameClock != null && gameClock.IsPeakTrafficHour);
                bool isNight = ambientTraffic != null
                    ? ambientTraffic.IsPost18hReducedDensity
                    : (gameClock != null && gameClock.IsPost18hShift);

                string prefix = isPeak ? "PICO" : (isNight ? "PÓS-18H" : "NORMAL");
                _trafficStateLabel.text = $"{prefix} • {count} viat.";
                _trafficStateLabel.EnableInClassList("is-peak", isPeak);
                _trafficStateLabel.EnableInClassList("is-night", !isPeak && isNight);
            }

            Transform playerTf = vehicleController != null
                ? vehicleController.transform
                : (fuelSystem != null ? fuelSystem.transform : null);
            Vector3 playerPos = playerTf != null ? playerTf.position : Vector3.zero;
            Vector3 playerFwd = playerTf != null ? playerTf.forward : Vector3.forward;
            playerFwd.y = 0f;
            if (playerFwd.sqrMagnitude < 0.001f) playerFwd = Vector3.forward;
            playerFwd.Normalize();
            Vector3 playerRight = Vector3.Cross(Vector3.up, playerFwd).normalized;

            if (_minimapCompassLabel != null)
            {
                float headingDeg = Mathf.Atan2(playerFwd.x, playerFwd.z) * Mathf.Rad2Deg;
                _minimapCompassLabel.text = FormatCardinalDirection(headingDeg);
            }

            GetViewportSize(out float vw, out float vh);
            IReadOnlyList<StopZoneController> stops = ResolveStopsList();

            int activeIdx = -1;
            int nearestIdx = -1;
            float nearestDist = float.MaxValue;
            Vector3 nearestLocal = Vector3.zero;

            for (int i = 0; i < stops.Count; i++)
            {
                StopZoneController stop = stops[i];
                if (stop == null) continue;

                Vector3 delta = stop.transform.position - playerPos;
                delta.y = 0f;
                float dist = delta.magnitude;
                if (stop.IsPlayerInside)
                {
                    activeIdx = i;
                }
                if (dist < nearestDist)
                {
                    nearestDist = dist;
                    nearestIdx = i;
                    nearestLocal = new Vector3(Vector3.Dot(delta, playerRight), 0f, Vector3.Dot(delta, playerFwd));
                }
            }

            // Place pooled stop markers inside radar viewport
            int placedStops = 0;
            for (int i = 0; i < stops.Count && placedStops < _minimapStopDots.Count; i++)
            {
                StopZoneController stop = stops[i];
                if (stop == null) continue;

                Vector3 delta = stop.transform.position - playerPos;
                delta.y = 0f;
                float localR = Vector3.Dot(delta, playerRight);
                float localF = Vector3.Dot(delta, playerFwd);

                ProjectToRadar(localR, localF, vw, vh, clampToEdge: true, out float px, out float py);
                bool isActive = i == activeIdx;
                bool isNext = !isActive && i == nearestIdx;
                float size = isActive ? 13f : (isNext ? 11f : 9f);
                PositionMinimapDot(_minimapStopDots[placedStops], px, py, size, isActive, isNext);
                placedStops++;
            }

            for (int i = placedStops; i < _minimapStopDots.Count; i++)
            {
                _minimapStopDots[i].style.display = DisplayStyle.None;
            }

            // Place pooled fuel station markers inside radar viewport
            int placedFuel = 0;
            IReadOnlyList<FuelStationZone> fuelStations = FuelStationZone.ActiveStations;
            for (int i = 0; i < fuelStations.Count && placedFuel < _minimapFuelDots.Count; i++)
            {
                FuelStationZone st = fuelStations[i];
                if (st == null) continue;
                Vector3 delta = st.transform.position - playerPos;
                delta.y = 0f;
                if (delta.sqrMagnitude > (MinimapRangeMeters * 1.45f) * (MinimapRangeMeters * 1.45f)) continue;

                float localR = Vector3.Dot(delta, playerRight);
                float localF = Vector3.Dot(delta, playerFwd);
                ProjectToRadar(localR, localF, vw, vh, clampToEdge: true, out float px, out float py);
                VisualElement fDot = _minimapFuelDots[placedFuel];
                fDot.style.left = px - 3.5f;
                fDot.style.top = py - 3.5f;
                fDot.style.display = DisplayStyle.Flex;
                placedFuel++;
            }
            for (int i = placedFuel; i < _minimapFuelDots.Count; i++)
            {
                _minimapFuelDots[i].style.display = DisplayStyle.None;
            }

            // Place pooled ambient traffic markers
            int placedTraffic = 0;
            if (ambientTraffic != null)
            {
                IReadOnlyList<Vector3> cars = ambientTraffic.GetActiveVehiclePositions();
                for (int i = 0; i < cars.Count && placedTraffic < _minimapTrafficDots.Count; i++)
                {
                    Vector3 delta = cars[i] - playerPos;
                    delta.y = 0f;
                    if (delta.sqrMagnitude > MinimapRangeMeters * MinimapRangeMeters) continue;

                    float localR = Vector3.Dot(delta, playerRight);
                    float localF = Vector3.Dot(delta, playerFwd);
                    ProjectToRadar(localR, localF, vw, vh, clampToEdge: false, out float px, out float py);
                    VisualElement dot = _minimapTrafficDots[placedTraffic];
                    dot.style.left = px - 2f;
                    dot.style.top = py - 2f;
                    dot.style.display = DisplayStyle.Flex;
                    placedTraffic++;
                }
            }

            for (int i = placedTraffic; i < _minimapTrafficDots.Count; i++)
            {
                _minimapTrafficDots[i].style.display = DisplayStyle.None;
            }

            // Update active/next stop banner text & highlight states
            bool atStop = activeIdx >= 0;
            bool approaching = !atStop && nearestIdx >= 0 && nearestDist <= 125f;

            RefreshDoorButtonState(atStop, liveSpeedKmh);
            _minimapCard.EnableInClassList("is-at-stop", atStop);
            _minimapCard.EnableInClassList("is-approaching", approaching);

            if (_minimapStopLabel != null)
            {
                _minimapStopLabel.EnableInClassList("is-at-stop", atStop);
                _minimapStopLabel.EnableInClassList("is-approaching", approaching);

                if (atStop)
                {
                    StopZoneController activeStop = stops[activeIdx];
                    string stateVerb = liveSpeedKmh <= 6.5f ? "EMBARQUE" : "NA PARAGEM (TRAVE)";
                    _minimapStopLabel.text = $"{stateVerb}: {activeStop.ActiveStopDisplayName} • {activeStop.WaitingCount} pax";
                }
                else if (nearestIdx >= 0)
                {
                    StopZoneController nextStop = stops[nearestIdx];
                    string arrow = FormatRelativeArrow(nearestLocal.x, nearestLocal.z);
                    _minimapStopLabel.text = $"PRÓXIMA {arrow}: {nextStop.ActiveStopDisplayName} • {Mathf.RoundToInt(nearestDist)} m ({nextStop.WaitingCount} pax)";
                }
                else
                {
                    _minimapStopLabel.text = "ROTA ACTIVA • SEM PARAGENS CONFIGURADAS";
                }
            }
        }

        private IReadOnlyList<StopZoneController> ResolveStopsList()
        {
            if (boardingResolver != null && boardingResolver.Stops != null && boardingResolver.Stops.Count > 0)
            {
                return boardingResolver.Stops;
            }

            if (_fallbackStopsCache == null)
            {
                _fallbackStopsCache = FindObjectsByType<StopZoneController>();
            }
            return _fallbackStopsCache ?? Array.Empty<StopZoneController>();
        }

        private void GetViewportSize(out float vw, out float vh)
        {
            vw = _minimapViewport != null ? _minimapViewport.resolvedStyle.width : 0f;
            vh = _minimapViewport != null ? _minimapViewport.resolvedStyle.height : 0f;
            if (float.IsNaN(vw) || vw < 40f) vw = 230f;
            if (float.IsNaN(vh) || vh < 40f) vh = 92f;
        }

        private static void ProjectToRadar(float localRight, float localForward, float vw, float vh, bool clampToEdge, out float px, out float py)
        {
            float nx = localRight / MinimapRangeMeters;
            float ny = localForward / MinimapRangeMeters;
            if (clampToEdge)
            {
                float maxAxis = Mathf.Max(Mathf.Abs(nx), Mathf.Abs(ny));
                if (maxAxis > 0.86f)
                {
                    float scale = 0.86f / maxAxis;
                    nx *= scale;
                    ny *= scale;
                }
            }
            else
            {
                nx = Mathf.Clamp(nx, -0.92f, 0.92f);
                ny = Mathf.Clamp(ny, -0.92f, 0.92f);
            }

            float halfW = vw * 0.5f;
            float halfH = vh * 0.5f;
            px = halfW + (nx * halfW);
            py = halfH - (ny * halfH);
        }

        private static void PositionMinimapDot(VisualElement dot, float px, float py, float size, bool isActive, bool isNext)
        {
            float half = size * 0.5f;
            dot.style.left = px - half;
            dot.style.top = py - half;
            dot.style.display = DisplayStyle.Flex;
            dot.EnableInClassList("is-active", isActive);
            dot.EnableInClassList("is-next", isNext);
        }

        private static string FormatRelativeArrow(float localRight, float localForward)
        {
            float angleDeg = Mathf.Atan2(localRight, localForward) * Mathf.Rad2Deg;
            if (angleDeg < 0f) angleDeg += 360f;
            if (angleDeg < 22.5f || angleDeg >= 337.5f) return "↑";
            if (angleDeg < 67.5f) return "↗";
            if (angleDeg < 112.5f) return "→";
            if (angleDeg < 157.5f) return "↘";
            if (angleDeg < 202.5f) return "↓";
            if (angleDeg < 247.5f) return "↙";
            if (angleDeg < 292.5f) return "←";
            return "↖";
        }

        private static string FormatCardinalDirection(float worldHeadingDeg)
        {
            if (worldHeadingDeg < 0f) worldHeadingDeg += 360f;
            if (worldHeadingDeg < 45f || worldHeadingDeg >= 315f) return "N";
            if (worldHeadingDeg < 135f) return "E";
            if (worldHeadingDeg < 225f) return "S";
            return "O";
        }
    }
}
