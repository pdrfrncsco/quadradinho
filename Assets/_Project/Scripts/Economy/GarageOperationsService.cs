using System;
using System.Collections.Generic;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Outcome of an atomic garage operation (purchase, repair, upgrade, compliance, hiring).
    /// Designed to map cleanly to UGS Cloud Code RPC responses.
    /// </summary>
    public readonly struct GarageOperationResult
    {
        public readonly bool Success;
        public readonly string MessagePtAo;
        public readonly decimal AmountChangedKz;
        public readonly decimal NewBalanceKz;

        public GarageOperationResult(bool success, string messagePtAo, decimal amountChangedKz, decimal newBalanceKz)
        {
            Success = success;
            MessagePtAo = messagePtAo ?? string.Empty;
            AmountChangedKz = amountChangedKz;
            NewBalanceKz = newBalanceKz;
        }

        public static GarageOperationResult Fail(string messagePtAo, decimal balanceKz) =>
            new GarageOperationResult(false, messagePtAo, 0m, balanceKz);

        public static GarageOperationResult Ok(string messagePtAo, decimal deltaKz, decimal newBalanceKz) =>
            new GarageOperationResult(true, messagePtAo, deltaKz, newBalanceKz);
    }

    /// <summary>
    /// Authoritative pure-C# manager for company cash, fleet ownership, workshops, upgrades,
    /// crew hiring/retention, and daily fleet closures.
    /// Portable directly to UGS Cloud Code in Phase 3 without engine dependencies.
    /// </summary>
    public sealed class GarageOperationsService
    {
        public const decimal AcRetrofitInstallCostKz = 145_000m;
        public const decimal FullDetailCleanCostKz = 12_500m;
        public const decimal CandongueiroPaintCostKz = 85_000m;

        private readonly List<FleetVehicleRecord> _fleet = new List<FleetVehicleRecord>();
        private int _nextPlateSeq = 10;

        public decimal CompanyBalanceKz { get; private set; }
        public int CurrentDayNumber { get; private set; } = 1;
        public IReadOnlyList<FleetVehicleRecord> Fleet => _fleet;

        public GarageOperationsService(decimal startingBalanceKz = 15_000_000m)
        {
            CompanyBalanceKz = startingBalanceKz < 0m ? 0m : startingBalanceKz;
        }

        /// <summary>
        /// Hydrates the service from a validated snapshot (UGS Cloud Save Protected or offline fallback cache).
        /// </summary>
        public void RestoreSnapshot(decimal balanceKz, int currentDayNumber, IEnumerable<FleetVehicleRecord> fleetRecords)
        {
            CompanyBalanceKz = balanceKz < 0m ? 0m : balanceKz;
            CurrentDayNumber = Math.Max(1, currentDayNumber);

            if (fleetRecords != null)
            {
                _fleet.Clear();
                foreach (FleetVehicleRecord record in fleetRecords)
                {
                    if (record != null)
                    {
                        _fleet.Add(record);
                    }
                }
                _nextPlateSeq = 10 + _fleet.Count;
            }
        }

        /// <summary>
        /// Updates balance and day number from an authoritative UGS Cloud Code / Cloud Save response.
        /// </summary>
        public void ApplyAuthoritativeCloudState(decimal balanceKz, int currentDayNumber)
        {
            if (balanceKz >= 0m)
            {
                CompanyBalanceKz = balanceKz;
            }
            if (currentDayNumber >= 1)
            {
                CurrentDayNumber = currentDayNumber;
            }
        }

        public FleetVehicleRecord FindVehicle(string instanceId)
        {
            for (int i = 0; i < _fleet.Count; i++)
            {
                if (_fleet[i].InstanceId == instanceId)
                {
                    return _fleet[i];
                }
            }
            return null;
        }

        /// <summary>
        /// Purchases a vehicle from the AngoCarro catalog.
        /// Initial quality depends on tier (Tier 1 degraded ~42 mech; Tier 4 brand new 100 mech).
        /// </summary>
        public GarageOperationResult PurchaseVehicle(VehicleCatalogEntry entry, out FleetVehicleRecord purchased)
        {
            purchased = null;
            if (CompanyBalanceKz < entry.PurchasePriceKz)
            {
                return GarageOperationResult.Fail(
                    $"Saldo insuficiente: precisa de {entry.PurchasePriceKz:N0} Kz.",
                    CompanyBalanceKz);
            }

            (int mech, int clean, int paint, int rep) = GetInitialQualityByTier(entry.Tier);
            string plate = $"LD-{_nextPlateSeq:00}-{(10 + (_nextPlateSeq * 7) % 89):00}-GX";
            _nextPlateSeq++;

            purchased = new FleetVehicleRecord(
                instanceId: Guid.NewGuid().ToString("N"),
                catalog: entry,
                plateNumber: plate,
                initialMechanicalHealth: mech,
                initialCleanliness: clean,
                initialPaintAndCompliance: paint,
                initialReputation: rep);

            CompanyBalanceKz -= entry.PurchasePriceKz;
            _fleet.Add(purchased);

            return GarageOperationResult.Ok(
                $"{entry.DisplayName} ({plate}) adquirida com sucesso.",
                -entry.PurchasePriceKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Adds an already-owned starter vehicle without charging cash (for campaign/slice bootstrap).
        /// </summary>
        public FleetVehicleRecord GrantStarterVehicle(VehicleCatalogEntry entry, string plateNumber = "LD-24-01-GX")
        {
            (int mech, int clean, int paint, int rep) = GetInitialQualityByTier(entry.Tier);
            var record = new FleetVehicleRecord(
                instanceId: Guid.NewGuid().ToString("N"),
                catalog: entry,
                plateNumber: plateNumber,
                initialMechanicalHealth: mech,
                initialCleanliness: clean,
                initialPaintAndCompliance: paint,
                initialReputation: rep);
            _fleet.Add(record);
            return record;
        }

        public GarageOperationResult SellVehicle(string instanceId)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada na frota.", CompanyBalanceKz);
            }

            if (_fleet.Count <= 1)
            {
                return GarageOperationResult.Fail("Não é possível vender a única viatura da companhia.", CompanyBalanceKz);
            }

            decimal resaleKz = vehicle.ComputeResaleValueKz();
            _fleet.Remove(vehicle);
            CompanyBalanceKz += resaleKz;

            return GarageOperationResult.Ok(
                $"{vehicle.Catalog.DisplayName} ({vehicle.PlateNumber}) vendida por {resaleKz:N0} Kz.",
                resaleKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Repairs a vehicle at either Estalagem (Informal) or CFAO/Toyota (Official).
        /// Informal repairs break "motor selado" and yield lower durability.
        /// </summary>
        public GarageOperationResult RepairVehicle(
            string instanceId,
            MaintenanceCategory category,
            WorkshopType workshop)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            MaintenanceQuote quote = MaintenanceCalculator.GetQuote(category, workshop, vehicle.Catalog.Tier);
            if (CompanyBalanceKz < quote.CostKz)
            {
                return GarageOperationResult.Fail(
                    $"Saldo insuficiente para reparação ({quote.CostKz:N0} Kz).",
                    CompanyBalanceKz);
            }

            CompanyBalanceKz -= quote.CostKz;
            vehicle.RemainingImmobilisationHours += quote.ImmobilisationHours;

            if (!quote.PreservesMotorSelado)
            {
                vehicle.HasMotorSelado = false;
            }

            int restoredTarget = workshop == WorkshopType.Official ? 98 : 82;
            switch (category)
            {
                case MaintenanceCategory.AirConditioning:
                    if (!vehicle.HasAcInstalled && !vehicle.Catalog.SupportsAcUpgrade)
                    {
                        CompanyBalanceKz += quote.CostKz;
                        return GarageOperationResult.Fail("Este modelo não suporta instalação de AC.", CompanyBalanceKz);
                    }
                    vehicle.HasAcInstalled = true;
                    vehicle.AcCondition = Math.Max(vehicle.AcCondition, restoredTarget);
                    break;

                case MaintenanceCategory.Body:
                    vehicle.PaintAndCompliance = Math.Max(vehicle.PaintAndCompliance, restoredTarget);
                    break;

                default:
                    vehicle.MechanicalHealth = Math.Max(vehicle.MechanicalHealth, restoredTarget);
                    break;
            }

            string workshopLabel = workshop == WorkshopType.Official ? "Oficina Oficial" : "Estalagem Informal";
            return GarageOperationResult.Ok(
                $"{category} reparado na {workshopLabel} ({quote.ImmobilisationHours:0.#}h imobilizada).",
                -quote.CostKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Upgrades / installs Air Conditioning (AtasFrio specialist reference).
        /// </summary>
        public GarageOperationResult UpgradeAirConditioning(string instanceId)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            if (!vehicle.Catalog.SupportsAcUpgrade)
            {
                return GarageOperationResult.Fail("Esta viatura não suporta instalação de AC.", CompanyBalanceKz);
            }

            if (vehicle.IsFunctionalAC && vehicle.AcCondition >= 90)
            {
                return GarageOperationResult.Fail("O ar condicionado já está em excelente estado.", CompanyBalanceKz);
            }

            if (CompanyBalanceKz < AcRetrofitInstallCostKz)
            {
                return GarageOperationResult.Fail($"Precisa de {AcRetrofitInstallCostKz:N0} Kz para instalar/recarregar AC.", CompanyBalanceKz);
            }

            CompanyBalanceKz -= AcRetrofitInstallCostKz;
            vehicle.HasAcInstalled = true;
            vehicle.AcCondition = 96;

            return GarageOperationResult.Ok(
                "AC AtasFrio instalado e carregado — preferência dos passageiros aumentada.",
                -AcRetrofitInstallCostKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Cleans exterior and interior (Previne estética reference).
        /// </summary>
        public GarageOperationResult WashAndDetailVehicle(string instanceId)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            if (CompanyBalanceKz < FullDetailCleanCostKz)
            {
                return GarageOperationResult.Fail($"Precisa de {FullDetailCleanCostKz:N0} Kz para lavagem completa.", CompanyBalanceKz);
            }

            CompanyBalanceKz -= FullDetailCleanCostKz;
            vehicle.Cleanliness = 100;

            return GarageOperationResult.Ok(
                "Limpeza interior e exterior concluída (Previne Estética).",
                -FullDetailCleanCostKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Repaints vehicle in official candongueiro blue+white POT specification.
        /// </summary>
        public GarageOperationResult RepaintCandongueiroPOT(string instanceId)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            if (CompanyBalanceKz < CandongueiroPaintCostKz)
            {
                return GarageOperationResult.Fail($"Precisa de {CandongueiroPaintCostKz:N0} Kz para pintura Azul e Branco POT.", CompanyBalanceKz);
            }

            CompanyBalanceKz -= CandongueiroPaintCostKz;
            vehicle.PaintAndCompliance = 100;

            return GarageOperationResult.Ok(
                "Caracterização Azul e Branco (Projecto POT) aplicada.",
                -CandongueiroPaintCostKz,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Pays a legal compliance item (POT, IVM, SORCA, Technical Inspection).
        /// </summary>
        public GarageOperationResult PayComplianceItem(string instanceId, ComplianceItemType itemType)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            ComplianceSnapshot snap = vehicle.BuildComplianceSnapshot();
            ComplianceStatus status = itemType switch
            {
                ComplianceItemType.POT_License => snap.PotLicense,
                ComplianceItemType.IVM_Tax => snap.IvmTax,
                ComplianceItemType.SORCA_Insurance => snap.SorcaInsurance,
                ComplianceItemType.TechnicalInspection => snap.TechnicalInspection,
                _ => default
            };

            if (status.IsValid)
            {
                return GarageOperationResult.Fail("Este documento já se encontra regularizado.", CompanyBalanceKz);
            }

            if (CompanyBalanceKz < status.CostKz)
            {
                return GarageOperationResult.Fail(
                    $"Saldo insuficiente: precisa de {status.CostKz:N0} Kz.",
                    CompanyBalanceKz);
            }

            CompanyBalanceKz -= status.CostKz;
            switch (itemType)
            {
                case ComplianceItemType.POT_License:
                    vehicle.PotLicensed = true;
                    vehicle.PaintAndCompliance = Math.Max(vehicle.PaintAndCompliance, 85);
                    break;
                case ComplianceItemType.IVM_Tax:
                    vehicle.IvmPaid = true;
                    break;
                case ComplianceItemType.SORCA_Insurance:
                    vehicle.SorcaInsured = true;
                    break;
                case ComplianceItemType.TechnicalInspection:
                    vehicle.InspectionValid = true;
                    break;
            }

            return GarageOperationResult.Ok(
                $"{itemType} regularizado por {status.CostKz:N0} Kz.",
                -status.CostKz,
                CompanyBalanceKz);
        }

        public GarageOperationResult AssignCrew(string instanceId, CrewContract contract)
        {
            FleetVehicleRecord vehicle = FindVehicle(instanceId);
            if (vehicle == null)
            {
                return GarageOperationResult.Fail("Viatura não encontrada.", CompanyBalanceKz);
            }

            int quality = vehicle.ComputeQualityIndex();
            if (contract.IsAssigned && !contract.IsSatisfiedWithVehicle(quality))
            {
                return GarageOperationResult.Fail(
                    $"{contract.DisplayName} recusa esta viatura (exige Qualidade >= {contract.MinVehicleQualityDemand}, actual: {quality}).",
                    CompanyBalanceKz);
            }

            if (contract.Role == CrewRole.Driver)
            {
                vehicle.AssignedDriver = contract;
            }
            else
            {
                vehicle.AssignedConductor = contract;
            }

            vehicle.ConsecutiveLowQualityDays = 0;
            return GarageOperationResult.Ok(
                $"{contract.DisplayName} atribuído à viatura {vehicle.PlateNumber}.",
                0m,
                CompanyBalanceKz);
        }

        /// <summary>
        /// Records a player-driven or AI-driven day's closure into the company balance,
        /// advances workshop repairs, applies road wear, and checks AI crew retention.
        /// Returns notifications in pt-AO for any crew departures or events.
        /// </summary>
        public List<string> FinalizeOperationalDay(
            string activeVehicleInstanceId,
            in DailyClosureResult playerVehicleClosure,
            double playerDistanceKm,
            decimal patraoTargetKz = LuandaEconomyConstants.DefaultPatraoDailyClosureKz)
        {
            var events = new List<string>();
            CurrentDayNumber++;

            // 1. Apply player vehicle daily result (Patrão receives fecho + any direct fuel savings/bonus already settled in garage model)
            if (!string.IsNullOrEmpty(activeVehicleInstanceId))
            {
                FleetVehicleRecord active = FindVehicle(activeVehicleInstanceId);
                if (active != null)
                {
                    CompanyBalanceKz += playerVehicleClosure.PatraoClosureKz;
                    active.CumulativeTrips += playerVehicleClosure.TotalTrips;
                    active.ApplyDailyWear(playerDistanceKm);
                    events.Add($"Viatura {active.PlateNumber}: Fecho recebido +{playerVehicleClosure.PatraoClosureKz:N0} Kz ({playerVehicleClosure.TotalTrips} corridas).");
                }
            }

            // 2. Simulate remaining AI-assigned vehicles and evaluate workshop & crew retention
            for (int i = 0; i < _fleet.Count; i++)
            {
                FleetVehicleRecord v = _fleet[i];

                // Advance workshop immobilisation (1 operational day = 15h window)
                if (v.IsInWorkshop)
                {
                    v.RemainingImmobilisationHours = Math.Max(0.0, v.RemainingImmobilisationHours - 15.0);
                    if (!v.IsInWorkshop)
                    {
                        events.Add($"Viatura {v.PlateNumber} saiu da oficina pronta para a via.");
                    }
                    continue;
                }

                // Skip player-driven active vehicle for AI simulation (already accounted above)
                if (v.InstanceId != activeVehicleInstanceId && v.AssignedDriver.IsAssigned)
                {
                    int quality = v.ComputeQualityIndex();
                    int trips = VehicleQualityIndex.EstimateDailyTrips(quality);
                    double avgPax = VehicleQualityIndex.EstimateAveragePassengersPerTrip(quality, v.Catalog.PassengerCapacity);
                    double distKm = trips * 12.2; // ~12.2 km average loop

                    var input = new DailyClosureInput(
                        tripCount: trips,
                        averagePassengersPerTrip: avgPax,
                        fuelType: v.Catalog.FuelType,
                        baseUrbanLitersPer100Km: v.Catalog.UrbanLitersPer100Km,
                        distanceDrivenKm: distKm,
                        patraoClosureKz: patraoTargetKz,
                        lotadorCostKz: v.HasLotadorActive ? LuandaEconomyConstants.DefaultLotadorDailyCostKz : 0m,
                        finesKz: 0m,
                        driver: v.AssignedDriver,
                        conductor: v.AssignedConductor);

                    DailyClosureResult aiResult = DailyClosureService.ComputeClosure(in input);

                    // If crew earned enough for the Patrão closure, company collects full fecho; otherwise partial net gross after expenses
                    decimal collectedPatrao = aiResult.IsPositiveDay
                        ? aiResult.PatraoClosureKz
                        : Math.Max(0m, aiResult.GrossRevenueKz - aiResult.SkimmedRevenueKz - aiResult.FuelCostKz - aiResult.LotadorCostKz);

                    CompanyBalanceKz += collectedPatrao;
                    v.CumulativeTrips += trips;
                    v.ApplyDailyWear(distKm);
                    events.Add($"AI {v.AssignedDriver.DisplayName} ({v.PlateNumber}): +{collectedPatrao:N0} Kz ({trips} corridas).");
                }

                // Crew retention check (top drivers leave if quality remains below demand for 2+ days)
                EvaluateCrewRetention(v, events);
            }

            return events;
        }

        private static void EvaluateCrewRetention(FleetVehicleRecord v, List<string> events)
        {
            int quality = v.ComputeQualityIndex();
            bool driverUnhappy = v.AssignedDriver.IsAssigned && !v.AssignedDriver.IsSatisfiedWithVehicle(quality);
            bool conductorUnhappy = v.AssignedConductor.IsAssigned && !v.AssignedConductor.IsSatisfiedWithVehicle(quality);

            if (driverUnhappy || conductorUnhappy)
            {
                v.ConsecutiveLowQualityDays++;
                if (v.ConsecutiveLowQualityDays >= 2)
                {
                    if (driverUnhappy)
                    {
                        events.Add($"ALERTA: Motorista {v.AssignedDriver.DisplayName} abandonou a {v.PlateNumber} por degradação (Qualidade {quality}).");
                        v.AssignedDriver = default;
                    }
                    if (conductorUnhappy)
                    {
                        events.Add($"ALERTA: Cobrador {v.AssignedConductor.DisplayName} abandonou a {v.PlateNumber} por degradação (Qualidade {quality}).");
                        v.AssignedConductor = default;
                    }
                    v.ConsecutiveLowQualityDays = 0;
                }
                else
                {
                    events.Add($"AVISO: Tripulação da {v.PlateNumber} reclama da manutenção (Qualidade {quality}).");
                }
            }
            else
            {
                v.ConsecutiveLowQualityDays = 0;
            }
        }

        private static (int mech, int clean, int paint, int rep) GetInitialQualityByTier(VehicleTier tier)
        {
            return tier switch
            {
                VehicleTier.Tier1_Entry => (48, 45, 50, 40),
                VehicleTier.Tier2_Standard => (72, 68, 70, 60),
                VehicleTier.Tier3_Comfort => (88, 88, 85, 75),
                VehicleTier.Tier4_Top => (100, 100, 100, 85),
                _ => (70, 70, 70, 60)
            };
        }
    }
}
