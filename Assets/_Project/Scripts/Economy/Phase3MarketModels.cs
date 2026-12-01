using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Authoritative Luanda operational corridors from 02-fleet-and-routes-catalog.md.
    /// </summary>
    public enum LuandaCorridorId
    {
        CircuitoCentral = 1,
        CorredorLesteViana = 2,
        CorredorSulClassico = 3,
        EixoSulNovo = 4,
        CorredorNorte = 5,
        TurnoPos18h = 6
    }

    /// <summary>
    /// Competitive Mechanic 1: Patrão daily closure target level.
    /// </summary>
    public enum ClosureLevel
    {
        /// <summary>42,000 Kz target — low pressure, preserves mechanical health & crew loyalty.</summary>
        Conservative = 0,
        /// <summary>50,000 Kz target — Luanda 2026 standard benchmark.</summary>
        Standard = 1,
        /// <summary>60,000 Kz target — maximum cash flow, risks short-routing, pothole damage & crew flight.</summary>
        Aggressive = 2
    }

    /// <summary>
    /// Competitive Mechanic 3: Crew policy toward splitting a long corridor into shorter paid hops ("linhas curtas").
    /// </summary>
    public enum ShortRoutePolicy
    {
        /// <summary>Serve end-to-end terminals honestly; builds reputation, avoids fiscal fines.</summary>
        FullRoute = 0,
        /// <summary>Allow splitting trips for quick cash (+18% gross in South Classic), hits reputation & risks fines.</summary>
        ToleratedShortening = 1
    }

    /// <summary>
    /// Competitive Mechanics 2, 7, 8: Server-driven dynamic Luanda market shocks & radio events.
    /// </summary>
    public enum MarketEventType
    {
        None = 0,
        IrdpFuelShockDieselUp = 1,
        IrdpFuelShockPetrolUp = 2,
        TculBusReinforcement = 3,
        YangoComfortCampaign = 4,
        EpalRoadworksDeolinda = 5,
        HeavyLuandaRain = 6
    }

    /// <summary>
    /// Static operational specification + current PvP saturation for one of the 6 Luanda corridors.
    /// </summary>
    public readonly struct CorridorDefinition
    {
        public readonly LuandaCorridorId Id;
        public readonly string Key;
        public readonly string DisplayName;
        public readonly string StopsSummaryPtAo;
        public readonly string RiskAndTacticsPtAo;
        public readonly double LengthKm;
        public readonly double BaseDemandMultiplier;
        public readonly double RoadWearFactor;
        public readonly double FiscalInspectionRisk;
        public readonly bool RequiresAcStrictly;
        public readonly bool SupportsShortRouting;
        public readonly float DefaultStartHour;
        public readonly int IdealFleetCapacity;
        public readonly decimal RecommendedFareKz;

        public CorridorDefinition(
            LuandaCorridorId id,
            string key,
            string displayName,
            string stopsSummaryPtAo,
            string riskAndTacticsPtAo,
            double lengthKm,
            double baseDemandMultiplier,
            double roadWearFactor,
            double fiscalInspectionRisk,
            bool requiresAcStrictly,
            bool supportsShortRouting,
            float defaultStartHour,
            int idealFleetCapacity,
            decimal recommendedFareKz = LuandaEconomyConstants.FarePerPassengerKz)
        {
            Id = id;
            Key = key;
            DisplayName = displayName;
            StopsSummaryPtAo = stopsSummaryPtAo;
            RiskAndTacticsPtAo = riskAndTacticsPtAo;
            LengthKm = lengthKm;
            BaseDemandMultiplier = baseDemandMultiplier;
            RoadWearFactor = roadWearFactor;
            FiscalInspectionRisk = fiscalInspectionRisk;
            RequiresAcStrictly = requiresAcStrictly;
            SupportsShortRouting = supportsShortRouting;
            DefaultStartHour = defaultStartHour;
            IdealFleetCapacity = idealFleetCapacity > 0 ? idealFleetCapacity : 15;
            RecommendedFareKz = recommendedFareKz;
        }
    }

    /// <summary>
    /// Active server or daily dynamic event affecting fuel prices, corridor demand, or road wear.
    /// </summary>
    public readonly struct ActiveMarketShock
    {
        public readonly int DayNumber;
        public readonly MarketEventType EventType;
        public readonly LuandaCorridorId? TargetCorridor;
        public readonly string RadioHeadlinePtAo;
        public readonly decimal DieselPriceKz;
        public readonly decimal PetrolPriceKz;
        public readonly double DemandMultiplier;
        public readonly double WearMultiplier;

        public ActiveMarketShock(
            int dayNumber,
            MarketEventType eventType,
            LuandaCorridorId? targetCorridor,
            string radioHeadlinePtAo,
            decimal dieselPriceKz,
            decimal petrolPriceKz,
            double demandMultiplier,
            double wearMultiplier)
        {
            DayNumber = dayNumber;
            EventType = eventType;
            TargetCorridor = targetCorridor;
            RadioHeadlinePtAo = radioHeadlinePtAo ?? string.Empty;
            DieselPriceKz = dieselPriceKz > 0m ? dieselPriceKz : LuandaEconomyConstants.DieselPricePerLiterKz;
            PetrolPriceKz = petrolPriceKz > 0m ? petrolPriceKz : LuandaEconomyConstants.PetrolPricePerLiterKz;
            DemandMultiplier = demandMultiplier > 0.0 ? demandMultiplier : 1.0;
            WearMultiplier = wearMultiplier > 0.0 ? wearMultiplier : 1.0;
        }

        public static ActiveMarketShock CalmDay(int dayNumber) => new ActiveMarketShock(
            dayNumber,
            MarketEventType.None,
            null,
            "Rádio Luanda: Circulação normal nos 6 corredores; preços IRDP estáveis (420 Kz Diesel / 300 Kz Gasolina).",
            LuandaEconomyConstants.DieselPricePerLiterKz,
            LuandaEconomyConstants.PetrolPricePerLiterKz,
            1.0,
            1.0);
    }
}
