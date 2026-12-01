using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Pure C# simulation engine implementing the 6 Luanda corridors and 8 competitive mechanics
    /// from 02-fleet-and-routes-catalog.md and 04-gameplay-loops-and-roadmap.md.
    /// Zero Unity references — executes identically offline and inside UGS Cloud Code.
    /// </summary>
    public static class MarketSimulationEngine
    {
        private static readonly CorridorDefinition[] Corridors =
        {
            new CorridorDefinition(
                LuandaCorridorId.CircuitoCentral,
                "01_Circuito_Central",
                "01 • Circuito Central",
                "Mutamba ↔ São Paulo ↔ Congolenses ↔ Kinaxixe",
                "Procura muito alta e regular; fiscalização frequente; distâncias curtas, rota inicial segura.",
                lengthKm: 8.5,
                baseDemandMultiplier: 1.05,
                roadWearFactor: 0.85,
                fiscalInspectionRisk: 0.25,
                requiresAcStrictly: false,
                supportsShortRouting: false,
                defaultStartHour: 6.5f,
                idealFleetCapacity: 14),

            new CorridorDefinition(
                LuandaCorridorId.CorredorLesteViana,
                "02_Corredor_Leste_Viana",
                "02 • Corredor Leste (Viana)",
                "Congolenses ↔ Estalagem ↔ Viana ↔ Zango (Av. Deolinda Rodrigues)",
                "Picos massivos (14 km); obras EPAL e desgaste severo de suspensão; acesso rápido a peças na Estalagem.",
                lengthKm: 14.0,
                baseDemandMultiplier: 1.25,
                roadWearFactor: 1.45,
                fiscalInspectionRisk: 0.14,
                requiresAcStrictly: false,
                supportsShortRouting: true,
                defaultStartHour: 7.0f,
                idealFleetCapacity: 12),

            new CorridorDefinition(
                LuandaCorridorId.CorredorSulClassico,
                "03_Corredor_Sul_Classico",
                "03 • Corredor Sul Clássico",
                "Aeroporto 4 de Fev / Gamek ↔ Benfica (Av. 21 de Janeiro)",
                "Arena do dilema das 'linhas curtas': fraccionar em 3 troços dá caixa imediato mas destrói reputação.",
                lengthKm: 17.5,
                baseDemandMultiplier: 1.15,
                roadWearFactor: 1.10,
                fiscalInspectionRisk: 0.20,
                requiresAcStrictly: false,
                supportsShortRouting: true,
                defaultStartHour: 7.5f,
                idealFleetCapacity: 11),

            new CorridorDefinition(
                LuandaCorridorId.EixoSulNovo,
                "04_Eixo_Sul_Novo",
                "04 • Eixo Sul Novo (Talatona/Kilamba)",
                "Kilamba ↔ Camama / Talatona ↔ Nova Vida / Gamek (Van-Dúnem Loy)",
                "Passageiros exigentes (AC e limpeza obrigatórios); concorrência directa da Yango/Heetch.",
                lengthKm: 11.0,
                baseDemandMultiplier: 1.10,
                roadWearFactor: 0.72,
                fiscalInspectionRisk: 0.18,
                requiresAcStrictly: true,
                supportsShortRouting: false,
                defaultStartHour: 8.0f,
                idealFleetCapacity: 9,
                recommendedFareKz: 350m),

            new CorridorDefinition(
                LuandaCorridorId.CorredorNorte,
                "05_Corredor_Norte",
                "05 • Corredor Norte (Cacuaco)",
                "Cacuaco ↔ Boavista / Porto ↔ Largo 1.º de Maio / São Paulo",
                "Comércio intenso, pavimento irregular; muito rentável para frotas robustas ou a gasolina.",
                lengthKm: 15.0,
                baseDemandMultiplier: 1.20,
                roadWearFactor: 1.35,
                fiscalInspectionRisk: 0.12,
                requiresAcStrictly: false,
                supportsShortRouting: true,
                defaultStartHour: 6.0f,
                idealFleetCapacity: 10),

            new CorridorDefinition(
                LuandaCorridorId.TurnoPos18h,
                "06_Turno_Pos18h",
                "06 • Turno Pós-18h00",
                "Congolenses / Mutamba ↔ Periferias (Benfica / Viana / Cacuaco)",
                "Excesso extremo de procura quando rivais recolhem às 18h00; 100% ocupação + bónus reputação.",
                lengthKm: 16.0,
                baseDemandMultiplier: 1.60,
                roadWearFactor: 1.25,
                fiscalInspectionRisk: 0.06,
                requiresAcStrictly: false,
                supportsShortRouting: false,
                defaultStartHour: 18.0f,
                idealFleetCapacity: 8)
        };

        public static CorridorDefinition[] GetAllCorridors()
        {
            var copy = new CorridorDefinition[Corridors.Length];
            Array.Copy(Corridors, copy, Corridors.Length);
            return copy;
        }

        public static CorridorDefinition GetCorridor(LuandaCorridorId id)
        {
            for (int i = 0; i < Corridors.Length; i++)
            {
                if (Corridors[i].Id == id) return Corridors[i];
            }
            return Corridors[0];
        }

        public static CorridorDefinition GetCorridorByKey(string key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                for (int i = 0; i < Corridors.Length; i++)
                {
                    if (string.Equals(Corridors[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return Corridors[i];
                    }
                }
            }
            return Corridors[0];
        }

        public static decimal GetPatraoTargetForLevel(ClosureLevel level)
        {
            return level switch
            {
                ClosureLevel.Conservative => 42_000m,
                ClosureLevel.Aggressive => 60_000m,
                _ => LuandaEconomyConstants.DefaultPatraoDailyClosureKz
            };
        }

        /// <summary>
        /// Competitive Mechanic 6 — Finite Corridor Demand (PvP crowding).
        /// Excessive competing companies in the same corridor depress occupancy down to 0.58x;
        /// under-served corridors boost occupancy up to 1.28x.
        /// </summary>
        public static double ComputeFiniteDemandFactor(
            CorridorDefinition corridor,
            int competingCompaniesInCorridor,
            in ActiveMarketShock shock)
        {
            double ideal = Math.Max(1.0, corridor.IdealFleetCapacity);
            double ratio = Math.Max(1, competingCompaniesInCorridor) / ideal;

            double pvpFactor = ratio <= 1.0
                ? 1.0 + (1.0 - ratio) * 0.28
                : Math.Max(0.58, 1.0 - (ratio - 1.0) * 0.35);

            double shockMult = (!shock.TargetCorridor.HasValue || shock.TargetCorridor.Value == corridor.Id)
                ? shock.DemandMultiplier
                : 1.0;

            return Math.Round(corridor.BaseDemandMultiplier * pvpFactor * shockMult, 3);
        }

        /// <summary>
        /// Computes vehicle quality modifier in this corridor (e.g., Eixo Sul Novo penalises broken AC).
        /// </summary>
        public static double ComputeCorridorOccupancyMultiplier(
            CorridorDefinition corridor,
            FleetVehicleRecord vehicle,
            int competingCompaniesInCorridor,
            in ActiveMarketShock shock)
        {
            double demand = ComputeFiniteDemandFactor(corridor, competingCompaniesInCorridor, in shock);

            if (corridor.RequiresAcStrictly && (vehicle == null || !vehicle.IsFunctionalAC))
            {
                // Yango/Heetch steal non-AC riders in Talatona/Kilamba
                demand *= 0.62;
            }

            return Math.Max(0.45, Math.Min(1.65, demand));
        }

        public static decimal GetEffectiveFuelPriceKz(FuelType fuelType, in ActiveMarketShock shock)
        {
            return fuelType == FuelType.Diesel ? shock.DieselPriceKz : shock.PetrolPriceKz;
        }

        /// <summary>
        /// Deterministic daily market/radio event generator supporting Mechanics 2, 7 & 8.
        /// </summary>
        public static ActiveMarketShock RollDailyMarketShock(int dayNumber, int leagueSeed = 2026)
        {
            if (dayNumber <= 1)
            {
                return ActiveMarketShock.CalmDay(dayNumber);
            }

            int hash = Math.Abs((dayNumber * 1103515245 + leagueSeed * 12345) % 100);

            if (hash < 28)
            {
                return ActiveMarketShock.CalmDay(dayNumber);
            }
            if (hash < 42)
            {
                // Choque IRDP Gasóleo (sobe 420 -> 465 Kz/L)
                return new ActiveMarketShock(
                    dayNumber,
                    MarketEventType.IrdpFuelShockDieselUp,
                    null,
                    "Rádio Luanda (IRDP): Ajuste logístico eleva Gasóleo para 465 Kz/L hoje; frotas a gasolina ganham folga.",
                    dieselPriceKz: 465m,
                    petrolPriceKz: LuandaEconomyConstants.PetrolPricePerLiterKz,
                    demandMultiplier: 1.0,
                    wearMultiplier: 1.0);
            }
            if (hash < 54)
            {
                // Choque IRDP Gasolina (300 -> 340 Kz/L)
                return new ActiveMarketShock(
                    dayNumber,
                    MarketEventType.IrdpFuelShockPetrolUp,
                    null,
                    "Rádio Luanda (IRDP): Pico de procura nos postos coloca Gasolina em 340 Kz/L por 24h.",
                    dieselPriceKz: LuandaEconomyConstants.DieselPricePerLiterKz,
                    petrolPriceKz: 340m,
                    demandMultiplier: 1.0,
                    wearMultiplier: 1.0);
            }
            if (hash < 68)
            {
                // Reforço autocarros TCUL a 200 Kz no Corredor Norte
                return new ActiveMarketShock(
                    dayNumber,
                    MarketEventType.TculBusReinforcement,
                    LuandaCorridorId.CorredorNorte,
                    "Rádio Luanda: Reforço de +80 autocarros TCUL (GiraMais 200 Kz) reduz procura de candongueiros no Corredor Norte (-22%).",
                    dieselPriceKz: LuandaEconomyConstants.DieselPricePerLiterKz,
                    petrolPriceKz: LuandaEconomyConstants.PetrolPricePerLiterKz,
                    demandMultiplier: 0.78,
                    wearMultiplier: 1.0);
            }
            if (hash < 80)
            {
                // Campanha Yango/Heetch no Eixo Sul Novo
                return new ActiveMarketShock(
                    dayNumber,
                    MarketEventType.YangoComfortCampaign,
                    LuandaCorridorId.EixoSulNovo,
                    "Rádio Luanda: Campanha Yango em Talatona/Kilamba (-18% procura em carrinhas sem AC no Eixo Sul Novo).",
                    dieselPriceKz: LuandaEconomyConstants.DieselPricePerLiterKz,
                    petrolPriceKz: LuandaEconomyConstants.PetrolPricePerLiterKz,
                    demandMultiplier: 0.82,
                    wearMultiplier: 1.0);
            }
            if (hash < 91)
            {
                // Obras EPAL Deolinda Rodrigues
                return new ActiveMarketShock(
                    dayNumber,
                    MarketEventType.EpalRoadworksDeolinda,
                    LuandaCorridorId.CorredorLesteViana,
                    "Rádio Luanda (Trânsito): Conduta da EPAL aberta na Av. Deolinda Rodrigues — desvios e +55% desgaste no Corredor Viana.",
                    dieselPriceKz: LuandaEconomyConstants.DieselPricePerLiterKz,
                    petrolPriceKz: LuandaEconomyConstants.PetrolPricePerLiterKz,
                    demandMultiplier: 0.90,
                    wearMultiplier: 1.55);
            }

            // Chuvas fortes em Luanda
            return new ActiveMarketShock(
                dayNumber,
                MarketEventType.HeavyLuandaRain,
                null,
                "Rádio Luanda (Meteorologia): Chuvas fortes na baixa — procura sobe +28%, mas desgaste mecânico e sujidade aumentam +35%.",
                dieselPriceKz: LuandaEconomyConstants.DieselPricePerLiterKz,
                petrolPriceKz: LuandaEconomyConstants.PetrolPricePerLiterKz,
                demandMultiplier: 1.28,
                wearMultiplier: 1.35);
        }

        /// <summary>
        /// Evaluates tactical adjustments (short-routing cash vs reputation & fines, aggressive closure risk,
        /// formal compliance fines, corridor wear) for a daily closure calculation.
        /// </summary>
        public static void EvaluateTacticalClosureModifiers(
            CorridorDefinition corridor,
            FleetVehicleRecord vehicle,
            ClosureLevel closureLevel,
            ShortRoutePolicy shortPolicy,
            in ActiveMarketShock shock,
            int randomSeed,
            out decimal extraShortRouteGrossKz,
            out decimal roadAndComplianceFinesKz,
            out int reputationDelta,
            out double effectiveWearFactor,
            out string tacticalNotePtAo)
        {
            extraShortRouteGrossKz = 0m;
            roadAndComplianceFinesKz = 0m;
            reputationDelta = 0;

            double wearShock = (!shock.TargetCorridor.HasValue || shock.TargetCorridor.Value == corridor.Id)
                ? shock.WearMultiplier
                : 1.0;
            effectiveWearFactor = corridor.RoadWearFactor * wearShock;

            if (closureLevel == ClosureLevel.Aggressive)
            {
                effectiveWearFactor *= 1.25;
            }
            else if (closureLevel == ClosureLevel.Conservative)
            {
                effectiveWearFactor *= 0.85;
                reputationDelta += 1;
            }

            // Short-routing ("linhas curtas") mechanics
            if (shortPolicy == ShortRoutePolicy.ToleratedShortening && corridor.SupportsShortRouting)
            {
                extraShortRouteGrossKz = 9_500m; // Fraccionamento gera caixa imediato
                reputationDelta -= 4;
                if ((Math.Abs(randomSeed + (int)corridor.Id) % 100) < 35)
                {
                    roadAndComplianceFinesKz += 25_000m; // Multa infracção/incompatibilidade linhas curtas
                }
            }
            else if (corridor.Id == LuandaCorridorId.TurnoPos18h)
            {
                reputationDelta += 3; // Servir turno pós-18h dá bónus reputação
            }

            // Fiscalisation on informal operation
            if (vehicle != null && !vehicle.PotLicensed)
            {
                int roll = Math.Abs((randomSeed * 31 + vehicle.PlateNumber.GetHashCode()) % 100);
                if (roll < (int)Math.Round(corridor.FiscalInspectionRisk * 100.0))
                {
                    roadAndComplianceFinesKz += ComplianceLedger.PotFineNoLicenseKz;
                    tacticalNotePtAo = $"Fiscalização POT em {corridor.DisplayName}: multa de {ComplianceLedger.PotFineNoLicenseKz:N0} Kz por licença em falta.";
                    return;
                }
            }

            tacticalNotePtAo = extraShortRouteGrossKz > 0m
                ? "Linhas curtas geraram caixa rápido, mas penalizaram reputação da companhia."
                : "Operação regular concluída no corredor.";
        }
    }
}
