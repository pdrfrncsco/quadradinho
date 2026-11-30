using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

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
            Compliance = 4
        }

        [Header("Catálogos & Cenas")]
        [SerializeField]
        private VehicleCatalogSO vehicleCatalog;

        [SerializeField]
        private CrewCatalogSO crewCatalog;

        [SerializeField]
        private string roadSceneName = "02_Luanda_VerticalSlice";

        [SerializeField]
        private float baseSafeMarginPx = 20f;

        private PanelRenderer _panelRenderer;
        private int _lastReloadVersion = -1;
        private GarageTab _activeTab = GarageTab.Fleet;
        private string _selectedVehicleId;
        private string _feedbackMessage = "Gerência pronta — escolha uma viatura ou expanda a frota.";

        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private Rect? _simulatedSafeArea;

        private VisualElement _safeAreaContainer;
        private Label _companySummaryLabel;
        private Label _balanceLabel;
        private Button _driveCorridorBtn;

        private Button _tabFleetBtn;
        private Button _tabMarketBtn;
        private Button _tabWorkshopBtn;
        private Button _tabCrewBtn;
        private Button _tabComplianceBtn;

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

        private void Awake()
        {
            _panelRenderer = GetComponent<PanelRenderer>();
            CompanyFleetSession.Initialize(vehicleCatalog, crewCatalog);
            _selectedVehicleId = CompanyFleetSession.ActiveVehicleInstanceId;
        }

        private void OnEnable()
        {
            if (_panelRenderer == null) _panelRenderer = GetComponent<PanelRenderer>();
            _lastReloadVersion = -1;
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
            vehicleCatalog = vehicles;
            crewCatalog = crew;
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

            if (CompanyFleetSession.LastClosureResult.HasValue)
            {
                DailyClosureResult res = CompanyFleetSession.LastClosureResult.Value;
                ShowClosureSummaryModal(FormatClosureText(res, null));
            }
        }

        private void QueryElements(VisualElement root)
        {
            _safeAreaContainer = root.Q<VisualElement>("safeAreaContainer");
            _companySummaryLabel = root.Q<Label>("companySummaryLabel");
            _balanceLabel = root.Q<Label>("balanceLabel");
            _driveCorridorBtn = root.Q<Button>("driveCorridorBtn");

            _tabFleetBtn = root.Q<Button>("tabFleetBtn");
            _tabMarketBtn = root.Q<Button>("tabMarketBtn");
            _tabWorkshopBtn = root.Q<Button>("tabWorkshopBtn");
            _tabCrewBtn = root.Q<Button>("tabCrewBtn");
            _tabComplianceBtn = root.Q<Button>("tabComplianceBtn");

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
            if (_simulateDayBtn != null) _simulateDayBtn.clicked -= HandleSimulateAiDayClicked;
            if (_closeModalBtn != null) _closeModalBtn.clicked -= HandleCloseModalClicked;
        }

        private void HandleTabFleet() => SelectTab(GarageTab.Fleet);
        private void HandleTabMarket() => SelectTab(GarageTab.Market);
        private void HandleTabWorkshop() => SelectTab(GarageTab.Workshop);
        private void HandleTabCrew() => SelectTab(GarageTab.Crew);
        private void HandleTabCompliance() => SelectTab(GarageTab.Compliance);

        private void HandleCloseModalClicked()
        {
            if (_closureSummaryModal != null)
            {
                _closureSummaryModal.style.display = DisplayStyle.None;
            }
        }

        private void HandleDriveCorridorClicked()
        {
            if (!string.IsNullOrEmpty(_selectedVehicleId))
            {
                CompanyFleetSession.SetActiveVehicle(_selectedVehicleId);
            }

            if (Application.CanStreamedLevelBeLoaded(roadSceneName))
            {
                SceneManager.LoadScene(roadSceneName);
            }
            else
            {
                SetFeedback($"Cena '{roadSceneName}' definida com viatura activa.");
            }
        }

        private void HandleSimulateAiDayClicked()
        {
            var emptyClosure = default(DailyClosureResult);
            List<string> events = CompanyFleetSession.Garage.FinalizeOperationalDay(
                activeVehicleInstanceId: null,
                playerVehicleClosure: in emptyClosure,
                playerDistanceKm: 0.0);

            var sb = new StringBuilder();
            sb.AppendLine($"Dia {CompanyFleetSession.Garage.CurrentDayNumber} concluído.");
            sb.AppendLine($"Novo Saldo: {CompanyFleetSession.Garage.CompanyBalanceKz:N0} Kz\n");
            if (events.Count == 0)
            {
                sb.AppendLine("Nenhuma viatura tem motorista IA atribuído. Vá ao separador 'Tripulação IA' para escalar motoristas.");
            }
            else
            {
                for (int i = 0; i < events.Count; i++) sb.AppendLine("• " + events[i]);
            }

            SetFeedback($"Dia avançado para Dia {CompanyFleetSession.Garage.CurrentDayNumber}.");
            ShowClosureSummaryModal(sb.ToString());
            RefreshAll();
        }

        private void OnGeometryChanged(GeometryChangedEvent _) => ApplySafeArea();

        private void ApplySafeArea()
        {
            _lastSafeArea = Screen.safeArea;
            _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            SafeAreaHelper.ApplySafeAreaPadding(_safeAreaContainer, baseSafeMarginPx, _simulatedSafeArea);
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

            if (_companySummaryLabel != null)
            {
                _companySummaryLabel.text = $"Dia {garage.CurrentDayNumber} • Frota: {garage.Fleet.Count} Viatura(s)";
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

                string fuelName = v.Catalog.FuelType == FuelType.Petrol ? "Gasolina 300 Kz/L" : "Diesel 420 Kz/L";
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
            }
        }

        private void BuildFleetTab(FleetVehicleRecord v)
        {
            if (v == null) return;
            QualityComponents comp = v.GetQualityComponents();
            int quality = v.ComputeQualityIndex();
            int estTrips = VehicleQualityIndex.EstimateDailyTrips(quality);
            decimal resale = v.ComputeResaleValueKz();
            decimal dailyFuel220 = FuelConsumptionCalculator.ComputeNominalFuelCostKz(
                v.Catalog.FuelType, v.Catalog.UrbanLitersPer100Km, LuandaEconomyConstants.ReferenceDailyDistanceKm);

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
                var buyBtn = new Button(() =>
                {
                    GarageOperationResult res = CompanyFleetSession.Garage.PurchaseVehicle(entry, out FleetVehicleRecord bought);
                    if (res.Success && bought != null)
                    {
                        _selectedVehicleId = bought.InstanceId;
                    }
                    ApplyResult(res);
                })
                {
                    text = $"Comprar • {spec.purchasePriceKz:N0} Kz"
                };
                buyBtn.AddToClassList("action-btn");

                card.Add(info);
                card.Add(buyBtn);
                _tabContentScroll.Add(card);
            }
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
