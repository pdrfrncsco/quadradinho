using System;
using System.Collections.Generic;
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
        private Label _passengersBtnLabel;
        private Label _cameraBtnLabel;
        private Label _speedValueLabel;
        private Label _gearBadgeLabel;
        private Label _massLabel;

        private VisualElement _closureModal;
        private Label _closureModalBody;
        private Button _closureContinueBtn;
        private Button _closureGoGarageBtn;

        private VisualElement _steerLeftBtn;
        private VisualElement _steerRightBtn;
        private VisualElement _handbrakeTouchBtn;
        private VisualElement _brakeTouchBtn;
        private VisualElement _throttleTouchBtn;

        private TouchHoldManipulator _leftManipulator;
        private TouchHoldManipulator _rightManipulator;
        private TouchHoldManipulator _throttleManipulator;
        private TouchHoldManipulator _brakeManipulator;
        private TouchHoldManipulator _handbrakeManipulator;

        private bool _touchLeftHeld;
        private bool _touchRightHeld;
        private bool _touchVisible = true;
        private bool _isMockStateActive;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private Rect? _simulatedSafeArea;

        public VisualElement Root { get; private set; }
        public bool TouchControlsVisible => _touchVisible;

        private void Awake()
        {
            _panelRenderer = GetComponent<PanelRenderer>();
            _touchVisible = Application.isMobilePlatform || Touchscreen.current != null || showTouchControlsOnDesktop;
        }

        private void OnEnable()
        {
            if (_panelRenderer == null)
            {
                _panelRenderer = GetComponent<PanelRenderer>();
            }

            _lastReloadVersion = -1;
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
        }

        public void BindVehicle(
            HiaceWheelController vehicle,
            HiaceFuelSystem fuel,
            HiaceInputReader reader,
            HiaceCameraController cam,
            LuandaGameClock clock,
            AIConductorBehavior conductor = null,
            VehicleQualityComponent quality = null,
            BoardingResolverComponent resolver = null)
        {
            if (boardingResolver != null) boardingResolver.OnStatusBannerUpdated -= HandleStopNotice;
            vehicleController = vehicle;
            fuelSystem = fuel;
            inputReader = reader;
            cameraController = cam;
            gameClock = clock;
            if (conductor != null) conductorBehavior = conductor;
            if (quality != null) vehicleQuality = quality;
            if (resolver != null) boardingResolver = resolver;
            if (boardingResolver != null) boardingResolver.OnStatusBannerUpdated += HandleStopNotice;
            _isMockStateActive = false;
            RefreshLiveTelemetry();
        }

        public void ResetState()
        {
            _isMockStateActive = false;
            _simulatedSafeArea = null;
            _touchLeftHeld = false;
            _touchRightHeld = false;
            if (_closureModal != null) _closureModal.style.display = DisplayStyle.None;
            if (_stopNoticeLabel != null) _stopNoticeLabel.style.display = DisplayStyle.None;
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
                totalMassKg: 2701f,
                clockText: "06:30 • CIRCUITO CENTRAL");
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
            string clockText)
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
            if (_massLabel != null) _massLabel.text = $"H200 • {totalMassKg / 1000f:0.00} t • {passengerCount} Pax";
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
            ApplySafeArea();

            if (!_isMockStateActive)
            {
                RefreshLiveTelemetry();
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
            _passengersBtnLabel = root.Q<Label>("passengersBtnLabel");
            _cameraBtnLabel = root.Q<Label>("cameraBtnLabel");
            _speedValueLabel = root.Q<Label>("speedValueLabel");
            _gearBadgeLabel = root.Q<Label>("gearBadgeLabel");
            _massLabel = root.Q<Label>("massLabel");

            _closureModal = root.Q<VisualElement>("closureModal");
            _closureModalBody = root.Q<Label>("closureModalBody");
            _closureContinueBtn = root.Q<Button>("closureContinueBtn");
            _closureGoGarageBtn = root.Q<Button>("closureGoGarageBtn");

            _steerLeftBtn = root.Q<VisualElement>("steerLeftBtn");
            _steerRightBtn = root.Q<VisualElement>("steerRightBtn");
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
            if (_closureContinueBtn != null) _closureContinueBtn.clicked += HandleClosureContinueClicked;
            if (_closureGoGarageBtn != null) _closureGoGarageBtn.clicked += HandleGarageClicked;
            if (boardingResolver != null) boardingResolver.OnStatusBannerUpdated += HandleStopNotice;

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
            _throttleManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchThrottle(pressed ? 1f : 0f));
            _brakeManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchBrake(pressed ? 1f : 0f));
            _handbrakeManipulator = new TouchHoldManipulator(pressed => inputReader?.SetTouchHandbrake(pressed));

            _steerLeftBtn?.AddManipulator(_leftManipulator);
            _steerRightBtn?.AddManipulator(_rightManipulator);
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
            if (_closureContinueBtn != null) _closureContinueBtn.clicked -= HandleClosureContinueClicked;
            if (_closureGoGarageBtn != null) _closureGoGarageBtn.clicked -= HandleGarageClicked;
            if (boardingResolver != null) boardingResolver.OnStatusBannerUpdated -= HandleStopNotice;

            if (_steerLeftBtn != null && _leftManipulator != null) _steerLeftBtn.RemoveManipulator(_leftManipulator);
            if (_steerRightBtn != null && _rightManipulator != null) _steerRightBtn.RemoveManipulator(_rightManipulator);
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
            _lastSafeArea = Screen.safeArea;
            _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            SafeAreaHelper.ApplySafeAreaPadding(_safeAreaContainer, baseSafeMarginPx, _simulatedSafeArea);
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

        private void HandleGarageClicked()
        {
            if (Application.CanStreamedLevelBeLoaded(garageSceneName))
            {
                SceneManager.LoadScene(garageSceneName);
            }
            else
            {
                HandleStopNotice($"Garagem '{garageSceneName}' disponível via EditorBuildSettings.");
            }
        }

        public void HandleCloseDayClicked()
        {
            if (boardingResolver != null)
            {
                Task<AuthoritativeDayClosureOutcome> task = boardingResolver.CompleteOperationalDayAsync();
                if (task.IsCompletedSuccessfully)
                {
                    AuthoritativeDayClosureOutcome outcome = task.Result;
                    PresentClosureModal(outcome.EffectiveClosure, outcome.EventsPtAo);
                }
                else
                {
                    _ = AwaitClosureModalAsync(task);
                }
                return;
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
            AuthoritativeDayClosureOutcome outcome = await task;
            if (this == null) return;
            PresentClosureModal(outcome.EffectiveClosure, outcome.EventsPtAo);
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

        private void HandleStopNotice(string message)
        {
            if (_stopNoticeLabel == null) return;
            _stopNoticeLabel.text = message;
            _stopNoticeLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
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

            if (vehicleController != null)
            {
                if (_speedValueLabel != null) _speedValueLabel.text = $"{Mathf.RoundToInt(vehicleController.SpeedKmh)}";
                if (_gearBadgeLabel != null) _gearBadgeLabel.text = vehicleController.IsReversing ? "R" : $"{vehicleController.CurrentGear}";
                if (_rpmBarFill != null) _rpmBarFill.style.width = Length.Percent(Mathf.Clamp01(vehicleController.NormalizedRpm) * 100f);
                float totalMass = spec.ComputeTotalMassKg(fuelSystem.PassengerCount);
                if (_massLabel != null) _massLabel.text = $"H200 • {totalMass / 1000f:0.00} t • {fuelSystem.PassengerCount} Pax";
            }
        }
    }
}
