using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Quadradinho.Core;
using Quadradinho.Economy;
using Quadradinho.Vehicles;
using Quadradinho.World;

namespace Quadradinho.UI
{
    /// <summary>
    /// UI Toolkit controller for the ETS 2-style Garage &amp; Fleet Management screen
    /// (`01_Garage_Management.unity`). Delegates all state transitions strictly to
    /// <see cref="CompanyFleetSession"/> / <see cref="GarageOperationsService"/>.
    /// </summary>
    [RequireComponent(typeof(PanelRenderer))]
    public sealed class GarageManagementController : MonoBehaviour
    {
        public enum GarageTab
        {
            Fleet = 0,
            Market = 1,
            Workshop = 2,
            Crew = 3,
            Compliance = 4,
            Corridors = 5,
            League = 6
        }

        [Header("Catálogos & Cenas")]
        [SerializeField]
        private VehicleCatalogSO vehicleCatalog;

        [SerializeField]
        private CrewCatalogSO crewCatalog;

        [SerializeField]
        private CorridorCatalogSO corridorCatalog;

        [SerializeField]
        private string driveSceneName = "03_Luanda_RealMap";

        [SerializeField]
        private float baseSafeMarginPx = 20f;

        private PanelRenderer _panelRenderer;
        private int _lastReloadVersion = -1;
        private bool _isLoadingDriveScene;
        private GarageTab _activeTab = GarageTab.Fleet;
        private string _selectedVehicleId;
        private string _feedbackMessage = "Gerência pronta — escolha uma viatura, corredor ou consulte a Liga.";

        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private Rect? _simulatedSafeArea;

        private VisualElement _safeAreaContainer;
        private Label _companySummaryLabel;
        private Label _ugsStatusBadge;
        private Label _balanceLabel;
        private Button _driveCorridorBtn;

        private Button _tabFleetBtn;
        private Button _tabMarketBtn;
        private Button _tabWorkshopBtn;
        private Button _tabCrewBtn;
        private Button _tabComplianceBtn;
        private Button _tabCorridorsBtn;
        private Button _tabLeagueBtn;

        private ScrollView _fleetScrollView;
        private ScrollView _tabContentScroll;
        private Label _selectedPlateLabel;
        private Label _selectedVehicleTitle;
        private Label _selectedQualityBadge;
        private Label _selectedMotorSeladoBadge;
        private Label _feedbackToastLabel;
        private Button _simulateDayBtn;

        private VisualElement _closureSummaryModal;
        private Label _closureSummaryBody;
        private Button _closeModalBtn;

        public VisualElement Root { get; private set; }
        public GarageTab ActiveTab => _activeTab;
        public string SelectedVehicleId => _selectedVehicleId;
        public string DriveSceneName => driveSceneName;

        private void Awake()
        {
            RuntimeFrameRateBootstrap.ApplyFrameRateTargets();
            _panelRenderer = GetComponent<PanelRenderer>();
            CompanyFleetSession.Initialize(vehicleCatalog, crewCatalog);
            _selectedVehicleId = CompanyFleetSession.ActiveVehicleInstanceId;
        }

        private void OnEnable()
        {
            if (_panelRenderer == null) _panelRenderer = GetComponent<PanelRenderer>();
            _lastReloadVersion = -1;
            _isLoadingDriveScene = false;
            _panelRenderer.RegisterUIReloadCallback(OnUIReload);
            CompanyFleetSession.OnSessionUpdated += RefreshAll;
        }

        private void OnDisable()
        {
            if (_panelRenderer != null) _panelRenderer.UnregisterUIReloadCallback(OnUIReload);
            CompanyFleetSession.OnSessionUpdated -= RefreshAll;
            UnbindStaticButtons();
        }

        private void Update()
        {
            if (Root == null) return;
            if (_lastSafeArea != Screen.safeArea ||
                _lastScreenSize.x != Screen.width ||
                _lastScreenSize.y != Screen.height)
            {
                ApplySafeArea();
            }
        }

        public void ConfigureCatalogs(VehicleCatalogSO vehicles, CrewCatalogSO crew)
        {
            ConfigureCatalogs(vehicles, crew, corridorCatalog);
        }

        public void ConfigureCatalogs(VehicleCatalogSO vehicles, CrewCatalogSO crew, CorridorCatalogSO corridors)
        {
            vehicleCatalog = vehicles;
            crewCatalog = crew;
            if (corridors != null) corridorCatalog = corridors;
            CompanyFleetSession.Initialize(vehicleCatalog, crewCatalog);
            _selectedVehicleId = CompanyFleetSession.ActiveVehicleInstanceId;
            RefreshAll();
        }

        public void SelectTab(GarageTab tab)
        {
            _activeTab = tab;
            UpdateTabButtonStyles();
            RebuildActiveTabContent();
        }

        public void SetSimulatedSafeArea(Rect? safeAreaPixels)
        {
            _simulatedSafeArea = safeAreaPixels;
            ApplySafeArea();
        }

        public void ShowClosureSummaryModal(string summaryText)
        {
            if (_closureSummaryModal == null || _closureSummaryBody == null) return;
            _closureSummaryBody.text = summaryText;
            _closureSummaryModal.style.display = DisplayStyle.Flex;
        }

        private void OnUIReload(PanelRenderer renderer, VisualElement root, int version)
        {
            if (version == _lastReloadVersion && Root == root) return;
            UnbindStaticButtons();
            _lastReloadVersion = version;
            Root = root;
            QueryElements(root);
            BindStaticButtons();
            ApplySafeArea();
            RefreshAll();

            if (CompanyFleetSession.ConsumePendingRoadClosureNotice())
            {
                SetFeedback($"Fecho do dia confirmado • Novo saldo: {CompanyFleetSession.Garage.CompanyBalanceKz:N0} Kz");
            }
            else if (CompanyFleetSession.LastClosureResult.HasValue)
            {
                DailyClosureResult res = CompanyFleetSession.LastClosureResult.Value;
                ShowClosureSummaryModal(FormatClosureText(res, CompanyFleetSession.LastDayEventsPtAo));
            }
        }

        private void QueryElements(VisualElement root)
        {
            _safeAreaContainer = root.Q<VisualElement>("safeAreaContainer");
            _companySummaryLabel = root.Q<Label>("companySummaryLabel");
            _ugsStatusBadge = root.Q<Label>("ugsStatusBadge");
            _balanceLabel = root.Q<Label>("balanceLabel");
            _driveCorridorBtn = root.Q<Button>("driveCorridorBtn");

            _tabFleetBtn = root.Q<Button>("tabFleetBtn");
            _tabMarketBtn = root.Q<Button>("tabMarketBtn");
            _tabWorkshopBtn = root.Q<Button>("tabWorkshopBtn");
            _tabCrewBtn = root.Q<Button>("tabCrewBtn");
            _tabComplianceBtn = root.Q<Button>("tabComplianceBtn");
            _tabCorridorsBtn = root.Q<Button>("tabCorridorsBtn");
            _tabLeagueBtn = root.Q<Button>("tabLeagueBtn");

            _fleetScrollView = root.Q<ScrollView>("fleetScrollView");
            _tabContentScroll = root.Q<ScrollView>("tabContentScroll");
            _selectedPlateLabel = root.Q<Label>("selectedPlateLabel");
            _selectedVehicleTitle = root.Q<Label>("selectedVehicleTitle");
            _selectedQualityBadge = root.Q<Label>("selectedQualityBadge");
            _selectedMotorSeladoBadge = root.Q<Label>("selectedMotorSeladoBadge");
            _feedbackToastLabel = root.Q<Label>("feedbackToastLabel");
            _simulateDayBtn = root.Q<Button>("simulateDayBtn");

            _closureSummaryModal = root.Q<VisualElement>("closureSummaryModal");
            _closureSummaryBody = root.Q<Label>("closureSummaryBody");
            _closeModalBtn = root.Q<Button>("closeModalBtn");
        }

        private void BindStaticButtons()
        {
            if (_safeAreaContainer != null) _safeAreaContainer.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            if (_driveCorridorBtn != null) _driveCorridorBtn.clicked += HandleDriveCorridorClicked;
            if (_tabFleetBtn != null) _tabFleetBtn.clicked += HandleTabFleet;
            if (_tabMarketBtn != null) _tabMarketBtn.clicked += HandleTabMarket;
            if (_tabWorkshopBtn != null) _tabWorkshopBtn.clicked += HandleTabWorkshop;
            if (_tabCrewBtn != null) _tabCrewBtn.clicked += HandleTabCrew;
            if (_tabComplianceBtn != null) _tabComplianceBtn.clicked += HandleTabCompliance;
            if (_tabCorridorsBtn != null) _tabCorridorsBtn.clicked += HandleTabCorridors;
            if (_tabLeagueBtn != null) _tabLeagueBtn.clicked += HandleTabLeague;
            if (_simulateDayBtn != null) _simulateDayBtn.clicked += HandleSimulateAiDayClicked;
            if (_closeModalBtn != null) _closeModalBtn.clicked += HandleCloseModalClicked;
        }

        private void UnbindStaticButtons()
        {
            if (_safeAreaContainer != null) _safeAreaContainer.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            if (_driveCorridorBtn != null) _driveCorridorBtn.clicked -= HandleDriveCorridorClicked;
            if (_tabFleetBtn != null) _tabFleetBtn.clicked -= HandleTabFleet;
            if (_tabMarketBtn != null) _tabMarketBtn.clicked -= HandleTabMarket;
            if (_tabWorkshopBtn != null) _tabWorkshopBtn.clicked -= HandleTabWorkshop;
            if (_tabCrewBtn != null) _tabCrewBtn.clicked -= HandleTabCrew;
            if (_tabComplianceBtn != null) _tabComplianceBtn.clicked -= HandleTabCompliance;
            if (_tabCorridorsBtn != null) _tabCorridorsBtn.clicked -= HandleTabCorridors;
            if (_tabLeagueBtn != null) _tabLeagueBtn.clicked -= HandleTabLeague;
            if (_simulateDayBtn != null) _simulateDayBtn.clicked -= HandleSimulateAiDayClicked;
            if (_closeModalBtn != null) _closeModalBtn.clicked -= HandleCloseModalClicked;
        }

        private void HandleTabFleet() => SelectTab(GarageTab.Fleet);
        private void HandleTabMarket() => SelectTab(GarageTab.Market);
        private void HandleTabWorkshop() => SelectTab(GarageTab.Workshop);
        private void HandleTabCrew() => SelectTab(GarageTab.Crew);
        private void HandleTabCompliance() => SelectTab(GarageTab.Compliance);
        private void HandleTabCorridors() => SelectTab(GarageTab.Corridors);
        private void HandleTabLeague() => SelectTab(GarageTab.League);

        private void HandleCloseModalClicked()
        {
            if (_closureSummaryModal != null)
            {
                _closureSummaryModal.style.display = DisplayStyle.None;
            }
        }

        private void HandleDriveCorridorClicked()
        {
            if (_isLoadingDriveScene)
            {
                return;
            }

            if (!string.IsNullOrEmpty(_selectedVehicleId))
            {
                CompanyFleetSession.SetActiveVehicle(_selectedVehicleId);
            }

            if (string.IsNullOrWhiteSpace(driveSceneName) || !Application.CanStreamedLevelBeLoaded(driveSceneName))
            {
                Debug.LogError(
                    $"[Quadradinho] A cena de condução '{driveSceneName}' não está incluída nem activa no Build Profile / EditorBuildSettings.");
                SetFeedback($"Cena '{driveSceneName}' não encontrada no Build Profile.");
                return;
            }

            _isLoadingDriveScene = true;
            if (_driveCorridorBtn != null)
            {
                _driveCorridorBtn.SetEnabled(false);
                _driveCorridorBtn.text = "A carregar Via...";
            }

            AsyncOperation loadOperation = SceneManager.LoadSceneAsync(driveSceneName, LoadSceneMode.Single);
            if (loadOperation == null)
            {
                _isLoadingDriveScene = false;
                if (_driveCorridorBtn != null)
                {
                    _driveCorridorBtn.SetEnabled(true);
                    RefreshAll();
                }
                Debug.LogError($"[Quadradinho] Falha ao iniciar LoadSceneAsync para '{driveSceneName}'.");
            }
        }

        private void HandleSimulateAiDayClicked()
        {
            var emptyClosure = default(DailyClosureResult);
            Task<AuthoritativeDayClosureOutcome> task =
                CompanyFleetSession.SubmitOperationalDayAsync(emptyClosure, 0.0);

            if (task.IsCompletedSuccessfully)
            {
                PresentSimulatedDayOutcome(task.Result);
            }
            else
            {
                _ = AwaitSimulatedDayOutcomeAsync(task);
            }
        }

        private async Task AwaitSimulatedDayOutcomeAsync(Task<AuthoritativeDayClosureOutcome> task)
        {
            AuthoritativeDayClosureOutcome outcome = await task;
            if (this == null) return;
            PresentSimulatedDayOutcome(outcome);
        }

        private void PresentSimulatedDayOutcome(in AuthoritativeDayClosureOutcome outcome)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Dia {outcome.NewDayNumber - 1} concluído • Ranking Liga: #{outcome.PlayerLeagueRank} ({outcome.PlayerMarketSharePercent:0.##}% quota)");
            sb.AppendLine($"Novo Saldo: {outcome.NewCompanyBalanceKz:N0} Kz\n");

            if (outcome.EventsPtAo == null || outcome.EventsPtAo.Count == 0)
            {
                sb.AppendLine("Nenhuma viatura tem motorista IA atribuído. Vá ao separador 'Tripulação IA' para escalar motoristas.");
            }
            else
            {
                for (int i = 0; i < outcome.EventsPtAo.Count; i++) sb.AppendLine("• " + outcome.EventsPtAo[i]);
            }

            sb.AppendLine();
            sb.AppendLine($"Previsão Dia {outcome.NewDayNumber}: {outcome.NextDayShock.RadioHeadlinePtAo}");

            SetFeedback($"Dia avançado para Dia {outcome.NewDayNumber} • Ranking #{outcome.PlayerLeagueRank}.");
            ShowClosureSummaryModal(sb.ToString());
            RefreshAll();
        }

        private void OnGeometryChanged(GeometryChangedEvent _) => ApplySafeArea();

        private void ApplySafeArea()
        {
            if (SafeAreaHelper.ApplySafeAreaPadding(_safeAreaContainer, baseSafeMarginPx, _simulatedSafeArea))
            {
                _lastSafeArea = Screen.safeArea;
                _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            }
        }

        public void RefreshAll()
        {
            if (Root == null) return;
            GarageOperationsService garage = CompanyFleetSession.Garage;

            if (string.IsNullOrEmpty(_selectedVehicleId) || garage.FindVehicle(_selectedVehicleId) == null)
            {
                _selectedVehicleId = CompanyFleetSession.ActiveVehicleInstanceId;
                if (string.IsNullOrEmpty(_selectedVehicleId) && garage.Fleet.Count > 0)
                {
                    _selectedVehicleId = garage.Fleet[0].InstanceId;
                }
            }

            CorridorDefinition activeCorridor = MarketSimulationEngine.GetCorridor(CompanyFleetSession.SelectedCorridor);

            if (_companySummaryLabel != null)
            {
                _companySummaryLabel.text = $"Dia {garage.CurrentDayNumber} • Frota: {garage.Fleet.Count} Viatura(s) • {activeCorridor.DisplayName}";
            }

            if (_ugsStatusBadge != null)
            {
                IBackendEconomyGateway backend = CompanyFleetSession.Backend;
                bool isCloud = backend.Mode == BackendGatewayMode.UnityGamingServicesCloudCode;
                _ugsStatusBadge.text = isCloud
                    ? $"UGS Cloud Online ({backend.PlayerId})"
                    : "Gateway: Simulador Local (Pronto UGS Cloud)";
                _ugsStatusBadge.EnableInClassList("ugs-badge-cloud", isCloud);
            }

            if (_driveCorridorBtn != null)
            {
                _driveCorridorBtn.text = $"Conduzir • {activeCorridor.DisplayName} ▶";
            }

            if (_balanceLabel != null)
            {
                _balanceLabel.text = $"{garage.CompanyBalanceKz:N0} Kz";
            }

            if (_feedbackToastLabel != null)
            {
                _feedbackToastLabel.text = _feedbackMessage;
            }

            RebuildFleetSidebar();
            RefreshSelectedBanner();
            UpdateTabButtonStyles();
            RebuildActiveTabContent();
        }

        private void RebuildFleetSidebar()
        {
            if (_fleetScrollView == null) return;
            _fleetScrollView.Clear();

            IReadOnlyList<FleetVehicleRecord> fleet = CompanyFleetSession.Garage.Fleet;
            for (int i = 0; i < fleet.Count; i++)
            {
                FleetVehicleRecord v = fleet[i];
                int q = v.ComputeQualityIndex();
                bool isSelected = v.InstanceId == _selectedVehicleId;
                bool isActiveRoad = v.InstanceId == CompanyFleetSession.ActiveVehicleInstanceId;

                var card = new VisualElement();
                card.AddToClassList("fleet-card");
                if (isSelected) card.AddToClassList("fleet-card-selected");

                var top = new VisualElement();
                top.AddToClassList("fleet-card-top");

                var plate = new Label(v.PlateNumber);
                plate.AddToClassList("plate-badge");
                top.Add(plate);

                var statusLabel = new Label(isActiveRoad ? "ACTIVA NA VIA" : (v.IsInWorkshop ? $"OFICINA ({v.RemainingImmobilisationHours:0.#}h)" : $"Qual. {q}/100"));
                statusLabel.AddToClassList("caption-label");
                top.Add(statusLabel);
                card.Add(top);

                var title = new Label(v.Catalog.DisplayName);
                title.AddToClassList("card-title");
                card.Add(title);

                decimal effPrice = MarketSimulationEngine.GetEffectiveFuelPriceKz(v.Catalog.FuelType, CompanyFleetSession.CurrentMarketShock);
                string fuelName = v.Catalog.FuelType == FuelType.Petrol ? $"Gasolina {effPrice:0} Kz/L" : $"Diesel {effPrice:0} Kz/L";
                string driverName = v.AssignedDriver.IsAssigned ? v.AssignedDriver.DisplayName : "Sem Motorista IA";
                var sub = new Label($"{fuelName} • AC {(v.IsFunctionalAC ? "ON" : "OFF")} • {driverName}");
                sub.AddToClassList("card-subtitle");
                card.Add(sub);

                string idCopy = v.InstanceId;
                card.RegisterCallback<ClickEvent>(_ =>
                {
                    _selectedVehicleId = idCopy;
                    RefreshAll();
                });

                _fleetScrollView.Add(card);
            }
        }

        private void RefreshSelectedBanner()
        {
            FleetVehicleRecord v = CompanyFleetSession.Garage.FindVehicle(_selectedVehicleId);
            if (v == null) return;

            int quality = v.ComputeQualityIndex();
            string label = VehicleQualityIndex.GetQualityLabel(quality);

            if (_selectedPlateLabel != null) _selectedPlateLabel.text = v.PlateNumber;
            if (_selectedVehicleTitle != null) _selectedVehicleTitle.text = v.Catalog.DisplayName;
            if (_selectedQualityBadge != null) _selectedQualityBadge.text = $"Qualidade {quality}/100 • {label}";
            if (_selectedMotorSeladoBadge != null)
            {
                _selectedMotorSeladoBadge.text = v.HasMotorSelado ? "Motor Selado ✓" : "Motor Aberto";
                _selectedMotorSeladoBadge.EnableInClassList("selado-badge-ok", v.HasMotorSelado);
            }
        }

        private void UpdateTabButtonStyles()
        {
            SetTabActive(_tabFleetBtn, _activeTab == GarageTab.Fleet);
            SetTabActive(_tabMarketBtn, _activeTab == GarageTab.Market);
            SetTabActive(_tabWorkshopBtn, _activeTab == GarageTab.Workshop);
            SetTabActive(_tabCrewBtn, _activeTab == GarageTab.Crew);
            SetTabActive(_tabComplianceBtn, _activeTab == GarageTab.Compliance);
            SetTabActive(_tabCorridorsBtn, _activeTab == GarageTab.Corridors);
            SetTabActive(_tabLeagueBtn, _activeTab == GarageTab.League);
        }

        private static void SetTabActive(Button btn, bool active)
        {
            if (btn != null) btn.EnableInClassList("tab-btn-active", active);
        }

        private void RebuildActiveTabContent()
        {
            if (_tabContentScroll == null) return;
            _tabContentScroll.Clear();

            FleetVehicleRecord selected = CompanyFleetSession.Garage.FindVehicle(_selectedVehicleId);
            switch (_activeTab)
            {
                case GarageTab.Fleet:
                    BuildFleetTab(selected);
                    break;
                case GarageTab.Market:
                    BuildMarketTab();
                    break;
                case GarageTab.Workshop:
                    BuildWorkshopTab(selected);
                    break;
                case GarageTab.Crew:
                    BuildCrewTab(selected);
                    break;
                case GarageTab.Compliance:
                    BuildComplianceTab(selected);
                    break;
                case GarageTab.Corridors:
                    BuildCorridorsAndMarketTab();
                    break;
                case GarageTab.League:
                    BuildLeagueTab();
                    break;
            }
        }

        private void BuildFleetTab(FleetVehicleRecord v)
        {
            if (v == null) return;
            QualityComponents comp = v.GetQualityComponents();
            int quality = v.ComputeQualityIndex();
            int estTrips = VehicleQualityIndex.EstimateDailyTrips(quality);
            decimal resale = v.ComputeResaleValueKz();
            decimal effPrice = MarketSimulationEngine.GetEffectiveFuelPriceKz(v.Catalog.FuelType, CompanyFleetSession.CurrentMarketShock);
            decimal dailyFuel220 = Math.Round(
                (decimal)((v.Catalog.UrbanLitersPer100Km / 100.0) * LuandaEconomyConstants.ReferenceDailyDistanceKm) * effPrice, 0);

            var metricsCard = new VisualElement();
            metricsCard.AddToClassList("panel-card");
            metricsCard.Add(CreateHeading($"ÍNDICE DE QUALIDADE ({quality}/100) — PREVISÃO ~{estTrips} CORRIDAS/DIA"));
            metricsCard.Add(CreateQualityBar("Estado Mecânico (30%)", comp.MechanicalHealth));
            metricsCard.Add(CreateQualityBar("Ar Condicionado (20%)", comp.AcCondition));
            metricsCard.Add(CreateQualityBar("Limpeza Estética (15%)", comp.Cleanliness));
            metricsCard.Add(CreateQualityBar("Pintura Azul/Branco & POT (15%)", comp.PaintAndCompliance));
            metricsCard.Add(CreateQualityBar("Reputação na Via (20%)", comp.Reputation));
            metricsCard.Add(CreateSubtitle($"Odómetro: {v.OdometerKm:N1} km • Combustível (220 km): {dailyFuel220:N0} Kz/dia • Valor Revenda: {resale:N0} Kz"));
            _tabContentScroll.Add(metricsCard);

            var upgradesCard = new VisualElement();
            upgradesCard.AddToClassList("panel-card");
            upgradesCard.Add(CreateHeading("MELHORIAS & OPERAÇÃO DA VIATURA"));

            var wrap = new VisualElement();
            wrap.AddToClassList("actions-wrap");

            var acBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.UpgradeAirConditioning(v.InstanceId)))
            {
                text = $"Instalar/Carregar AC AtasFrio ({GarageOperationsService.AcRetrofitInstallCostKz:N0} Kz)"
            };
            acBtn.AddToClassList("action-btn");
            wrap.Add(acBtn);

            var cleanBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.WashAndDetailVehicle(v.InstanceId)))
            {
                text = $"Lavagem Previne ({GarageOperationsService.FullDetailCleanCostKz:N0} Kz)"
            };
            cleanBtn.AddToClassList("action-btn");
            wrap.Add(cleanBtn);

            var paintBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.RepaintCandongueiroPOT(v.InstanceId)))
            {
                text = $"Pintura POT Azul/Branco ({GarageOperationsService.CandongueiroPaintCostKz:N0} Kz)"
            };
            paintBtn.AddToClassList("action-btn");
            wrap.Add(paintBtn);

            var lotadorBtn = new Button(() =>
            {
                v.HasLotadorActive = !v.HasLotadorActive;
                SetFeedback($"Lotador/Placa na {v.PlateNumber}: {(v.HasLotadorActive ? "ACTIVO (+3.000 Kz/dia)" : "DESACTIVADO")}.");
                RefreshAll();
            })
            {
                text = v.HasLotadorActive ? "Lotador/Placa: ON (Desligar)" : "Contratar Lotador (+3.000 Kz/dia)"
            };
            lotadorBtn.AddToClassList("action-btn");
            lotadorBtn.AddToClassList("action-btn-secondary");
            wrap.Add(lotadorBtn);

            var activeBtn = new Button(() =>
            {
                CompanyFleetSession.SetActiveVehicle(v.InstanceId);
                SetFeedback($"Viatura {v.PlateNumber} definida para condução na via.");
            })
            {
                text = "Definir para Conduzir na Via"
            };
            activeBtn.AddToClassList("action-btn");
            activeBtn.AddToClassList("action-btn-good");
            wrap.Add(activeBtn);

            var sellBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.SellVehicle(v.InstanceId)))
            {
                text = $"Vender ({resale:N0} Kz)"
            };
            sellBtn.AddToClassList("action-btn");
            sellBtn.AddToClassList("action-btn-warn");
            wrap.Add(sellBtn);

            upgradesCard.Add(wrap);
            _tabContentScroll.Add(upgradesCard);
        }

        private void BuildMarketTab()
        {
            VehicleSpecSO[] list = vehicleCatalog != null && vehicleCatalog.vehicles != null
                ? vehicleCatalog.vehicles
                : (CompanyFleetSession.Catalog != null ? CompanyFleetSession.Catalog.vehicles : Array.Empty<VehicleSpecSO>());

            if (list.Length == 0)
            {
                _tabContentScroll.Add(CreateSubtitle("Catálogo de viaturas não configurado."));
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                VehicleSpecSO spec = list[i];
                if (spec == null) continue;

                decimal daily220 = FuelConsumptionCalculator.ComputeNominalFuelCostKz(
                    spec.fuelType, spec.urbanConsumptionLitersPer100Km, LuandaEconomyConstants.ReferenceDailyDistanceKm);

                var card = new VisualElement();
                card.AddToClassList("panel-card");
                card.AddToClassList("panel-card-row");

                var info = new VisualElement();
                info.AddToClassList("panel-card-info");
                var title = new Label($"[{spec.tier}] {spec.displayName}");
                title.AddToClassList("card-title");
                info.Add(title);

                string fuelLabel = spec.fuelType == FuelType.Petrol ? "Gasolina (300 Kz/L)" : "Diesel (420 Kz/L)";
                string acLabel = spec.hasFunctionalAC ? "AC de Série ✓" : "Sem AC (Elegível Retrofit)";
                var sub = new Label($"{spec.engineCode} ({spec.engineDisplacementCc} cc) • {spec.passengerCapacity} Lugares • {fuelLabel} • {spec.urbanConsumptionLitersPer100Km:0.0} L/100km (~{daily220:N0} Kz/dia) • {acLabel}");
                sub.AddToClassList("card-subtitle");
                info.Add(sub);

                VehicleCatalogEntry entry = spec.ToCatalogEntry();
                var buyBtn = new Button(() => HandleBuyVehicleClicked(entry))
                {
                    text = $"Comprar • {spec.purchasePriceKz:N0} Kz"
                };
                buyBtn.AddToClassList("action-btn");

                card.Add(info);
                card.Add(buyBtn);
                _tabContentScroll.Add(card);
            }
        }

        private void HandleBuyVehicleClicked(VehicleCatalogEntry entry)
        {
            Task<BackendGatewayResult<GarageOperationResult>> task =
                CompanyFleetSession.Backend.PurchaseVehicleAsync(CompanyFleetSession.Garage, entry);

            if (task.IsCompletedSuccessfully)
            {
                FinalizePurchaseResult(task.Result.Payload);
            }
            else
            {
                _ = AwaitPurchaseResultAsync(task);
            }
        }

        private async Task AwaitPurchaseResultAsync(Task<BackendGatewayResult<GarageOperationResult>> task)
        {
            BackendGatewayResult<GarageOperationResult> resp = await task;
            if (this == null) return;
            FinalizePurchaseResult(resp.Payload);
        }

        private void FinalizePurchaseResult(GarageOperationResult res)
        {
            if (res.Success && CompanyFleetSession.Garage.Fleet.Count > 0)
            {
                _selectedVehicleId = CompanyFleetSession.Garage.Fleet[CompanyFleetSession.Garage.Fleet.Count - 1].InstanceId;
            }
            ApplyResult(res);
            CompanyFleetSession.PersistLocalSnapshot();
        }

        private void BuildWorkshopTab(FleetVehicleRecord v)
        {
            if (v == null) return;

            var intro = new VisualElement();
            intro.AddToClassList("panel-card");
            intro.Add(CreateHeading("ESCOLHA TÁCTICA DE OFICINA"));
            intro.Add(CreateSubtitle("Estalagem (Viana KM 22): 55% mais barata e mais rápida, mas quebra 'Motor Selado' e eleva risco de reprovação na Inspecção (22%).\nOficina Oficial (CFAO / Toyota / Caetano / MForce): peças originais com garantia e preserva 'Motor Selado'."));
            _tabContentScroll.Add(intro);

            MaintenanceCategory[] categories = (MaintenanceCategory[])Enum.GetValues(typeof(MaintenanceCategory));
            for (int i = 0; i < categories.Length; i++)
            {
                MaintenanceCategory cat = categories[i];
                MaintenanceQuote informal = MaintenanceCalculator.GetQuote(cat, WorkshopType.Informal, v.Catalog.Tier);
                MaintenanceQuote official = MaintenanceCalculator.GetQuote(cat, WorkshopType.Official, v.Catalog.Tier);

                var card = new VisualElement();
                card.AddToClassList("panel-card");
                card.AddToClassList("panel-card-row");

                var left = new VisualElement();
                left.AddToClassList("panel-card-info");
                var t = new Label(TranslateCategory(cat));
                t.AddToClassList("card-title");
                left.Add(t);
                left.Add(CreateSubtitle($"Estalagem: {informal.CostKz:N0} Kz ({informal.ImmobilisationHours:0.#}h) • Oficial: {official.CostKz:N0} Kz ({official.ImmobilisationHours:0.#}h)"));
                card.Add(left);

                var btns = new VisualElement();
                btns.AddToClassList("actions-wrap");

                var infBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.RepairVehicle(v.InstanceId, cat, WorkshopType.Informal)))
                {
                    text = $"Estalagem ({informal.CostKz:N0} Kz)"
                };
                infBtn.AddToClassList("action-btn");
                infBtn.AddToClassList("action-btn-secondary");

                var offBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.RepairVehicle(v.InstanceId, cat, WorkshopType.Official)))
                {
                    text = $"Oficial ({official.CostKz:N0} Kz)"
                };
                offBtn.AddToClassList("action-btn");
                offBtn.AddToClassList("action-btn-good");

                btns.Add(infBtn);
                btns.Add(offBtn);
                card.Add(btns);
                _tabContentScroll.Add(card);
            }
        }

        private void BuildCrewTab(FleetVehicleRecord v)
        {
            if (v == null) return;

            var assignedCard = new VisualElement();
            assignedCard.AddToClassList("panel-card");
            assignedCard.Add(CreateHeading($"TRIPULAÇÃO ACTUAL DA {v.PlateNumber}"));
            string driverTxt = v.AssignedDriver.IsAssigned
                ? $"{v.AssignedDriver.DisplayName} (Consumo {v.AssignedDriver.GetConsumptionMultiplier():0.00}x • Exige Qual. {v.AssignedDriver.MinVehicleQualityDemand})"
                : "Motorista: Não atribuído (Conduzido pelo Patrão)";
            string condTxt = v.AssignedConductor.IsAssigned
                ? $"{v.AssignedConductor.DisplayName} (Honestidade {v.AssignedConductor.HonestyRating * 100:0}% • Exige Qual. {v.AssignedConductor.MinVehicleQualityDemand})"
                : "Cobrador: Padrão";
            assignedCard.Add(CreateSubtitle($"{driverTxt}\n{condTxt}"));
            _tabContentScroll.Add(assignedCard);

            CrewMemberSO[] list = crewCatalog != null && crewCatalog.candidates != null
                ? crewCatalog.candidates
                : (CompanyFleetSession.CrewCatalog != null ? CompanyFleetSession.CrewCatalog.candidates : Array.Empty<CrewMemberSO>());

            for (int i = 0; i < list.Length; i++)
            {
                CrewMemberSO c = list[i];
                if (c == null) continue;
                CrewContract contract = c.ToContract();

                var card = new VisualElement();
                card.AddToClassList("panel-card");
                card.AddToClassList("panel-card-row");

                var left = new VisualElement();
                left.AddToClassList("panel-card-info");
                string roleStr = c.role == CrewRole.Driver ? "Motorista" : "Cobrador";
                var title = new Label($"[{roleStr}] {c.displayName}");
                title.AddToClassList("card-title");
                left.Add(title);

                string perfStr = $"Consumo {contract.GetConsumptionMultiplier():0.00}x • Honestidade {c.honestyRating * 100:0}% • Exige Qual. >= {c.minVehicleQualityDemand}";
                left.Add(CreateSubtitle($"{c.bioPtAo}\n{perfStr}"));
                card.Add(left);

                var hireBtn = new Button(() => ApplyResult(CompanyFleetSession.Garage.AssignCrew(v.InstanceId, contract)))
                {
                    text = "Atribuir à Viatura"
                };
                hireBtn.AddToClassList("action-btn");
                card.Add(hireBtn);
                _tabContentScroll.Add(card);
            }
        }

        private void BuildComplianceTab(FleetVehicleRecord v)
        {
            if (v == null) return;
            ComplianceSnapshot snap = v.BuildComplianceSnapshot();

            var summary = new VisualElement();
            summary.AddToClassList("panel-card");
            summary.Add(CreateHeading(snap.IsFullyCompliant ? "VIATURA 100% FORMALIZADA ✓" : "OPERAÇÃO INFORMAL — RISCO DE MULTAS"));
            summary.Add(CreateSubtitle($"Custo Anual Legal: {snap.TotalAnnualCostKz:N0} Kz • Exposição a Multas: {snap.TotalFineExposureKz:N0} Kz"));
            _tabContentScroll.Add(summary);

            AddComplianceCard(v.InstanceId, "Licença Projecto POT / ANTT (Actividade + Veículo)", snap.PotLicense);
            AddComplianceCard(v.InstanceId, "IVM — Imposto sobre Veículos Motorizados (AGT)", snap.IvmTax);
            AddComplianceCard(v.InstanceId, "SORCA — Seguro Obrigatório Táxi Colectivo (ARSEG)", snap.SorcaInsurance);
            AddComplianceCard(v.InstanceId, "Inspecção Técnica Periódica", snap.TechnicalInspection);
        }

        private void BuildCorridorsAndMarketTab()
        {
            ActiveMarketShock shock = CompanyFleetSession.CurrentMarketShock;
            LuandaCorridorId selectedCorridor = CompanyFleetSession.SelectedCorridor;
            ClosureLevel closureLevel = CompanyFleetSession.ActiveClosureLevel;
            ShortRoutePolicy shortPolicy = CompanyFleetSession.ActiveShortRoutePolicy;

            // 1. Rádio Luanda & Choque IRDP Card
            var radioCard = new VisualElement();
            radioCard.AddToClassList("panel-card");
            radioCard.AddToClassList("radio-ticker-card");
            radioCard.Add(CreateHeading("RÁDIO LUANDA • CONJUNTURA DIÁRIA & IRDP"));
            var headline = new Label(shock.RadioHeadlinePtAo);
            headline.AddToClassList("card-title");
            radioCard.Add(headline);
            radioCard.Add(CreateSubtitle(
                $"Preços Pump Hoje — Diesel: {shock.DieselPriceKz:N0} Kz/L • Gasolina: {shock.PetrolPriceKz:N0} Kz/L • " +
                $"Procura Choque: {shock.DemandMultiplier:0.00}x • Desgaste Choque: {shock.WearMultiplier:0.00}x"));
            _tabContentScroll.Add(radioCard);

            // 2. Plano Táctico do Patrão (Fecho & Linhas Curtas)
            var tacticsCard = new VisualElement();
            tacticsCard.AddToClassList("panel-card");
            tacticsCard.Add(CreateHeading("ESTRATÉGIA DO PATRÃO — NÍVEL DE FECHO & LINHAS CURTAS"));
            tacticsCard.Add(CreateSubtitle(
                $"Meta de Fecho Activa: {MarketSimulationEngine.GetPatraoTargetForLevel(closureLevel):N0} Kz/dia • " +
                $"Política Rotas: {(shortPolicy == ShortRoutePolicy.FullRoute ? "Rota Integral (Honesto)" : "Encurtamento Tolerado (+Caixa / -Rep)")}"));

            var closureRow = new VisualElement();
            closureRow.AddToClassList("actions-wrap");
            closureRow.Add(CreateTacticalButton(
                "closureBtn_Conservative",
                "Fecho Conservador (42.000 Kz)",
                closureLevel == ClosureLevel.Conservative,
                () =>
                {
                    CompanyFleetSession.SetOperationalPlan(selectedCorridor, ClosureLevel.Conservative, shortPolicy);
                    SetFeedback("Fecho Conservador (42.000 Kz) definido — preserva mecânica e tripulação.");
                }));
            closureRow.Add(CreateTacticalButton(
                "closureBtn_Standard",
                "Fecho Padrão (50.000 Kz)",
                closureLevel == ClosureLevel.Standard,
                () =>
                {
                    CompanyFleetSession.SetOperationalPlan(selectedCorridor, ClosureLevel.Standard, shortPolicy);
                    SetFeedback("Fecho Padrão (50.000 Kz) definido — referência Luanda 2026.");
                }));
            closureRow.Add(CreateTacticalButton(
                "closureBtn_Aggressive",
                "Fecho Agressivo (60.000 Kz)",
                closureLevel == ClosureLevel.Aggressive,
                () =>
                {
                    CompanyFleetSession.SetOperationalPlan(selectedCorridor, ClosureLevel.Aggressive, shortPolicy);
                    SetFeedback("Fecho Agressivo (60.000 Kz) definido — caixa máximo (+25% desgaste).");
                }));
            tacticsCard.Add(closureRow);

            var shortRow = new VisualElement();
            shortRow.AddToClassList("actions-wrap");
            shortRow.Add(CreateTacticalButton(
                "shortPolicyBtn_Full",
                "Rota Integral (Terminal a Terminal)",
                shortPolicy == ShortRoutePolicy.FullRoute,
                () =>
                {
                    CompanyFleetSession.SetOperationalPlan(selectedCorridor, closureLevel, ShortRoutePolicy.FullRoute);
                    SetFeedback("Política de Rota Integral activa — evita multas e constrói reputação.");
                }));
            shortRow.Add(CreateTacticalButton(
                "shortPolicyBtn_Short",
                "Tolerar Linhas Curtas (+9.500 Kz / Risco Multa)",
                shortPolicy == ShortRoutePolicy.ToleratedShortening,
                () =>
                {
                    CompanyFleetSession.SetOperationalPlan(selectedCorridor, closureLevel, ShortRoutePolicy.ToleratedShortening);
                    SetFeedback("Linhas Curtas toleradas nos corredores sul/norte (+caixa rápido, -4 rep).");
                }));
            tacticsCard.Add(shortRow);
            _tabContentScroll.Add(tacticsCard);

            // 3. Os 6 Corredores de Luanda
            CorridorDefinition[] corridors = MarketSimulationEngine.GetAllCorridors();
            Dictionary<LuandaCorridorId, int> dist = CompanyFleetSession.League.GetCorridorDistribution(
                selectedCorridor, CompanyFleetSession.Garage.Fleet.Count);
            FleetVehicleRecord activeVeh = CompanyFleetSession.ActiveVehicle;

            for (int i = 0; i < corridors.Length; i++)
            {
                CorridorDefinition def = corridors[i];
                RouteCorridorSO so = corridorCatalog != null ? corridorCatalog.FindById(def.Id) : null;
                bool isSelected = def.Id == selectedCorridor;
                int companyCount = dist.TryGetValue(def.Id, out int c) ? c : 10;
                double occMult = MarketSimulationEngine.ComputeCorridorOccupancyMultiplier(def, activeVeh, companyCount, in shock);

                var card = new VisualElement();
                card.AddToClassList("panel-card");
                card.AddToClassList("panel-card-row");
                if (isSelected) card.AddToClassList("corridor-card-active");

                var left = new VisualElement();
                left.AddToClassList("panel-card-info");
                var title = new Label(isSelected ? $"{def.DisplayName}  [ACTIVO]" : def.DisplayName);
                title.AddToClassList("card-title");
                left.Add(title);

                string stopsTxt = so != null && !string.IsNullOrEmpty(so.stopsSummaryPtAo)
                    ? so.stopsSummaryPtAo
                    : def.StopsSummaryPtAo;
                string notesTxt = so != null && !string.IsNullOrEmpty(so.tacticalNotesPtAo)
                    ? so.tacticalNotesPtAo
                    : def.RiskAndTacticsPtAo;

                left.Add(CreateSubtitle(
                    $"{stopsTxt}\n" +
                    $"{def.LengthKm:0.0} km • {companyCount} Companhias (Ideal {def.IdealFleetCapacity}) • " +
                    $"Procura Efectiva: {occMult:0.00}x • Desgaste: {def.RoadWearFactor:0.00}x • Risco POT: {def.FiscalInspectionRisk * 100:0}%\n" +
                    notesTxt));

                var badges = new VisualElement();
                badges.AddToClassList("badges-row");
                if (def.RequiresAcStrictly)
                {
                    bool hasAc = activeVeh != null && activeVeh.IsFunctionalAC;
                    badges.Add(CreateTagPill(
                        hasAc ? "EXIGE AC ✓ (Tens AC)" : "EXIGE AC (Penalização -38%)",
                        hasAc ? "tag-pill-ok" : "tag-pill-warn"));
                }
                if (def.SupportsShortRouting)
                {
                    badges.Add(CreateTagPill("Aceita Linhas Curtas", null));
                }
                if (def.Id == LuandaCorridorId.TurnoPos18h)
                {
                    badges.Add(CreateTagPill("Turno Nocturno 18h00 • 100% Procura", "tag-pill-ok"));
                }
                left.Add(badges);

                LuandaCorridorId capturedId = def.Id;
                string capturedName = def.DisplayName;
                var selectBtn = new Button(() =>
                {
                    CompanyFleetSession.SetCorridor(capturedId);
                    SetFeedback($"Corredor alterado para {capturedName}.");
                })
                {
                    name = $"corridorBtn_{def.Key}",
                    text = isSelected ? "Corredor Activo ✓" : "Operar Neste Corredor"
                };
                selectBtn.AddToClassList("action-btn");
                if (isSelected) selectBtn.AddToClassList("action-btn-good");

                card.Add(left);
                card.Add(selectBtn);
                _tabContentScroll.Add(card);
            }
        }

        private void BuildLeagueTab()
        {
            IBackendEconomyGateway backend = CompanyFleetSession.Backend;
            List<LeagueCompanyEntry> standings = CompanyFleetSession.League.BuildSortedStandings(
                backend.PlayerId,
                CompanyFleetSession.DefaultCompanyName,
                CompanyFleetSession.SelectedCorridor,
                CompanyFleetSession.Garage,
                out LeagueCompanyEntry playerStanding);

            var summaryCard = new VisualElement();
            summaryCard.AddToClassList("panel-card");
            summaryCard.AddToClassList("panel-card-row");

            var info = new VisualElement();
            info.AddToClassList("panel-card-info");
            info.Add(CreateHeading($"LIGA ASSÍNCRONA DE LUANDA — {standings.Count} COMPANHIAS"));
            var rankLbl = new Label($"Posição Actual: #{playerStanding.Rank} / {standings.Count} • Património: {playerStanding.NetWorthKz:N0} Kz • Quota Mercado: {playerStanding.MarketSharePercent:0.##}%");
            rankLbl.AddToClassList("card-title");
            info.Add(rankLbl);
            info.Add(CreateSubtitle($"Backend ({backend.Mode}): {backend.LastSyncSummaryPtAo}"));

            var syncBtn = new Button(HandleSyncUgsClicked)
            {
                name = "syncUgsBtn",
                text = "Sincronizar UGS Cloud"
            };
            syncBtn.AddToClassList("action-btn");
            summaryCard.Add(info);
            summaryCard.Add(syncBtn);
            _tabContentScroll.Add(summaryCard);

            for (int i = 0; i < standings.Count; i++)
            {
                LeagueCompanyEntry e = standings[i];
                var row = new VisualElement();
                row.AddToClassList("league-row");
                if (e.IsPlayer) row.AddToClassList("league-row-player");
                else if (e.IsRemoteUgsPlayer) row.AddToClassList("league-row-ugs");

                var rankCol = new Label($"#{e.Rank}");
                rankCol.AddToClassList("league-col-rank");

                var nameCol = new Label($"{e.CompanyName} ({e.FleetSize} viat. • Q{e.AverageQuality})");
                nameCol.AddToClassList("league-col-name");

                CorridorDefinition cDef = MarketSimulationEngine.GetCorridor(e.PrimaryCorridor);
                var corrCol = new Label(cDef.DisplayName);
                corrCol.AddToClassList("league-col-corridor");

                var nwCol = new Label($"{e.NetWorthKz:N0} Kz");
                nwCol.AddToClassList("league-col-networth");

                var shareCol = new Label($"{e.MarketSharePercent:0.##}%");
                shareCol.AddToClassList("league-col-share");

                row.Add(rankCol);
                row.Add(nameCol);
                row.Add(corrCol);
                row.Add(nwCol);
                row.Add(shareCol);
                _tabContentScroll.Add(row);
            }
        }

        private void HandleSyncUgsClicked()
        {
            Task syncTask = SyncUgsInternalAsync();
            if (syncTask.IsCompleted)
            {
                RefreshAll();
            }
        }

        private async Task SyncUgsInternalAsync()
        {
            IBackendEconomyGateway backend = CompanyFleetSession.Backend;
            await backend.EnsureAuthenticatedAsync();
            if (this == null) return;

            BackendGatewayResult<ActiveMarketShock> shockRes =
                await backend.FetchMarketShockAsync(CompanyFleetSession.Garage.CurrentDayNumber);
            if (this == null) return;
            if (shockRes.Success)
            {
                CompanyFleetSession.ApplyMarketShock(shockRes.Payload);
            }

            BackendGatewayResult<List<LeagueCompanyEntry>> lbRes = await backend.SyncLeaderboardAsync(
                CompanyFleetSession.Garage,
                CompanyFleetSession.League,
                CompanyFleetSession.SelectedCorridor,
                CompanyFleetSession.DefaultCompanyName);
            if (this == null) return;

            SetFeedback(lbRes.StatusMessagePtAo);
            RefreshAll();
        }

        private static Button CreateTacticalButton(string name, string text, bool active, Action onClick)
        {
            var btn = new Button(onClick)
            {
                name = name,
                text = active ? text + " ✓" : text
            };
            btn.AddToClassList("action-btn");
            btn.AddToClassList(active ? "action-btn-good" : "action-btn-secondary");
            return btn;
        }

        private static Label CreateTagPill(string text, string extraClass)
        {
            var lbl = new Label(text);
            lbl.AddToClassList("tag-pill");
            if (!string.IsNullOrEmpty(extraClass)) lbl.AddToClassList(extraClass);
            return lbl;
        }

        private void AddComplianceCard(string vehicleId, string titleText, ComplianceStatus status)
        {
            var card = new VisualElement();
            card.AddToClassList("panel-card");
            card.AddToClassList("panel-card-row");

            var left = new VisualElement();
            left.AddToClassList("panel-card-info");
            var t = new Label(titleText);
            t.AddToClassList("card-title");
            left.Add(t);
            left.Add(CreateSubtitle(status.IsValid
                ? "Estado: Regularizado ✓"
                : $"Taxa: {status.CostKz:N0} Kz • Multa em falta: {status.FineIfMissingKz:N0} Kz"));
            card.Add(left);

            var btn = new Button(() => ApplyResult(CompanyFleetSession.Garage.PayComplianceItem(vehicleId, status.ItemType)))
            {
                text = status.IsValid ? "Pago ✓" : $"Pagar ({status.CostKz:N0} Kz)"
            };
            btn.SetEnabled(!status.IsValid);
            btn.AddToClassList("action-btn");
            if (status.IsValid) btn.AddToClassList("action-btn-good");
            card.Add(btn);
            _tabContentScroll.Add(card);
        }

        private void ApplyResult(GarageOperationResult result)
        {
            if (result.Success)
            {
                CompanyFleetSession.PersistLocalSnapshot();
            }
            SetFeedback(result.MessagePtAo);
            RefreshAll();
        }

        private void SetFeedback(string message)
        {
            _feedbackMessage = message;
            if (_feedbackToastLabel != null)
            {
                _feedbackToastLabel.text = message;
            }
        }

        private static VisualElement CreateQualityBar(string name, int value)
        {
            var container = new VisualElement();
            container.AddToClassList("quality-bar-row");

            var hdr = new VisualElement();
            hdr.AddToClassList("quality-bar-header");
            var nameLbl = new Label(name);
            nameLbl.AddToClassList("caption-label");
            var valLbl = new Label($"{value}/100");
            valLbl.AddToClassList("caption-label");
            hdr.Add(nameLbl);
            hdr.Add(valLbl);
            container.Add(hdr);

            var track = new VisualElement();
            track.AddToClassList("quality-bar-track");
            var fill = new VisualElement();
            fill.AddToClassList("quality-bar-fill");
            fill.style.width = Length.Percent(Mathf.Clamp(value, 0, 100));
            track.Add(fill);
            container.Add(track);
            return container;
        }

        private static Label CreateHeading(string text)
        {
            var lbl = new Label(text);
            lbl.AddToClassList("section-heading");
            return lbl;
        }

        private static Label CreateSubtitle(string text)
        {
            var lbl = new Label(text);
            lbl.AddToClassList("card-subtitle");
            return lbl;
        }

        private static string TranslateCategory(MaintenanceCategory category)
        {
            return category switch
            {
                MaintenanceCategory.Engine => "Motor & Injectores",
                MaintenanceCategory.Suspension => "Suspensão & Amortecedores",
                MaintenanceCategory.Brakes => "Sistema de Travagem",
                MaintenanceCategory.AirConditioning => "Ar Condicionado (Compressor/Gás)",
                MaintenanceCategory.Body => "Carroçaria & Pintura",
                MaintenanceCategory.Electrical => "Sistema Eléctrico",
                MaintenanceCategory.Tyres => "Jogo de 4 Pneus",
                _ => category.ToString()
            };
        }

        public static string FormatClosureText(in DailyClosureResult r, IReadOnlyList<string> events)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Corridas Concluídas: {r.TotalTrips} ({r.TotalPassengersCarried} passageiros × 300 Kz)");
            sb.AppendLine($"Receita Bruta: {r.GrossRevenueKz:N0} Kz");
            if (r.SkimmedRevenueKz > 0m)
            {
                sb.AppendLine($"Desvio Tripulação: -{r.SkimmedRevenueKz:N0} Kz");
            }
            sb.AppendLine($"Fecho do Patrão: -{r.PatraoClosureKz:N0} Kz");
            sb.AppendLine($"Combustível ({r.FuelLitersConsumed:0.0} L): -{r.FuelCostKz:N0} Kz");
            sb.AppendLine($"Lotadores / Placa: -{r.LotadorCostKz:N0} Kz");
            if (r.FinesKz > 0m)
            {
                sb.AppendLine($"Multas Rodoviárias: -{r.FinesKz:N0} Kz");
            }
            sb.AppendLine($"────────────────────────────────────────");
            sb.AppendLine($"Sobra Líquida Tripulação: {r.CrewRemainderKz:N0} Kz");
            sb.AppendLine($"  • Motorista (65%): {r.DriverShareKz:N0} Kz");
            sb.AppendLine($"  • Cobrador (35%): {r.ConductorShareKz:N0} Kz");
            sb.AppendLine($"Caixa da Companhia: {CompanyFleetSession.Garage.CompanyBalanceKz:N0} Kz");

            if (events != null && events.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Eventos da Frota:");
                for (int i = 0; i < events.Count; i++)
                {
                    sb.AppendLine("• " + events[i]);
                }
            }
            return sb.ToString();
        }
    }
}
