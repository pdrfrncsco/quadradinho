using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Connection mode of the authoritative economy gateway.
    /// </summary>
    public enum BackendGatewayMode
    {
        LocalAuthoritativeSimulator = 0,
        UnityGamingServicesCloudCode = 1
    }

    /// <summary>
    /// Typed RPC response wrapper for UGS Cloud Code / Local fallback parity.
    /// </summary>
    public readonly struct BackendGatewayResult<T>
    {
        public readonly bool Success;
        public readonly bool ServedByCloud;
        public readonly string StatusMessagePtAo;
        public readonly T Payload;

        public BackendGatewayResult(bool success, bool servedByCloud, string statusMessagePtAo, T payload)
        {
            Success = success;
            ServedByCloud = servedByCloud;
            StatusMessagePtAo = statusMessagePtAo ?? string.Empty;
            Payload = payload;
        }
    }

    /// <summary>
    /// Payload submitted at the end of an operational shift for authoritative validation.
    /// </summary>
    public readonly struct DayClosureSubmission
    {
        public readonly string ActiveVehicleInstanceId;
        public readonly LuandaCorridorId CorridorId;
        public readonly ClosureLevel ClosureLevel;
        public readonly ShortRoutePolicy ShortRoutePolicy;
        public readonly DailyClosureResult RoadTelemetryClosure;
        public readonly double PlayerDistanceKm;

        public DayClosureSubmission(
            string activeVehicleInstanceId,
            LuandaCorridorId corridorId,
            ClosureLevel closureLevel,
            ShortRoutePolicy shortRoutePolicy,
            DailyClosureResult roadTelemetryClosure,
            double playerDistanceKm)
        {
            ActiveVehicleInstanceId = activeVehicleInstanceId ?? string.Empty;
            CorridorId = corridorId;
            ClosureLevel = closureLevel;
            ShortRoutePolicy = shortRoutePolicy;
            RoadTelemetryClosure = roadTelemetryClosure;
            PlayerDistanceKm = Math.Max(0.0, playerDistanceKm);
        }
    }

    /// <summary>
    /// Output summary returned after authoritative day closure + market + league update.
    /// </summary>
    public readonly struct AuthoritativeDayClosureOutcome
    {
        public readonly DailyClosureResult EffectiveClosure;
        public readonly List<string> EventsPtAo;
        public readonly ActiveMarketShock NextDayShock;
        public readonly decimal NewCompanyBalanceKz;
        public readonly int NewDayNumber;
        public readonly int PlayerLeagueRank;
        public readonly double PlayerMarketSharePercent;

        public AuthoritativeDayClosureOutcome(
            DailyClosureResult effectiveClosure,
            List<string> eventsPtAo,
            ActiveMarketShock nextDayShock,
            decimal newCompanyBalanceKz,
            int newDayNumber,
            int playerLeagueRank,
            double playerMarketSharePercent)
        {
            EffectiveClosure = effectiveClosure;
            EventsPtAo = eventsPtAo ?? new List<string>();
            NextDayShock = nextDayShock;
            NewCompanyBalanceKz = newCompanyBalanceKz;
            NewDayNumber = newDayNumber;
            PlayerLeagueRank = playerLeagueRank;
            PlayerMarketSharePercent = playerMarketSharePercent;
        }
    }

    /// <summary>
    /// Clean platform-agnostic boundary between client UI/scenes and UGS Cloud Code / Cloud Save / Leaderboards.
    /// Keeps Quadradinho.Economy 100% pure C#.
    /// </summary>
    public interface IBackendEconomyGateway
    {
        BackendGatewayMode Mode { get; }
        string PlayerId { get; }
        string LastSyncSummaryPtAo { get; }

        Task<BackendGatewayResult<bool>> EnsureAuthenticatedAsync();
        Task<BackendGatewayResult<ActiveMarketShock>> FetchMarketShockAsync(int dayNumber);
        Task<BackendGatewayResult<GarageOperationResult>> PurchaseVehicleAsync(
            GarageOperationsService garage,
            VehicleCatalogEntry entry);
        Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> SubmitDayClosureAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            ActiveMarketShock currentShock,
            DayClosureSubmission submission);
        Task<BackendGatewayResult<List<LeagueCompanyEntry>>> SyncLeaderboardAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            LuandaCorridorId playerCorridor,
            string companyName);
    }

    /// <summary>
    /// Pure-C# local authoritative implementation of <see cref="IBackendEconomyGateway"/>.
    /// Executes identical rules offline, in EditMode/PlayMode tests, and as seamless fallback when UGS modules are not yet deployed.
    /// </summary>
    public sealed class LocalAuthoritativeGateway : IBackendEconomyGateway
    {
        public BackendGatewayMode Mode => BackendGatewayMode.LocalAuthoritativeSimulator;
        public string PlayerId { get; } = "local_patrao_01";
        public string LastSyncSummaryPtAo { get; private set; } = "Simulador Local Autoritativo activo (pronto para UGS Cloud Code).";

        public Task<BackendGatewayResult<bool>> EnsureAuthenticatedAsync()
        {
            LastSyncSummaryPtAo = "Modo Offline / Local activo.";
            return Task.FromResult(new BackendGatewayResult<bool>(true, false, LastSyncSummaryPtAo, true));
        }

        public Task<BackendGatewayResult<ActiveMarketShock>> FetchMarketShockAsync(int dayNumber)
        {
            ActiveMarketShock shock = MarketSimulationEngine.RollDailyMarketShock(dayNumber);
            LastSyncSummaryPtAo = shock.RadioHeadlinePtAo;
            return Task.FromResult(new BackendGatewayResult<ActiveMarketShock>(true, false, shock.RadioHeadlinePtAo, shock));
        }

        public Task<BackendGatewayResult<GarageOperationResult>> PurchaseVehicleAsync(
            GarageOperationsService garage,
            VehicleCatalogEntry entry)
        {
            if (garage == null)
            {
                return Task.FromResult(new BackendGatewayResult<GarageOperationResult>(
                    false, false, "Serviço de garagem indisponível.", GarageOperationResult.Fail("Erro interno.", 0m)));
            }

            GarageOperationResult res = garage.PurchaseVehicle(entry, out _);
            LastSyncSummaryPtAo = res.MessagePtAo;
            return Task.FromResult(new BackendGatewayResult<GarageOperationResult>(res.Success, false, res.MessagePtAo, res));
        }

        public Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> SubmitDayClosureAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            ActiveMarketShock currentShock,
            DayClosureSubmission submission)
        {
            CorridorDefinition corridor = MarketSimulationEngine.GetCorridor(submission.CorridorId);
            FleetVehicleRecord activeVehicle = garage.FindVehicle(submission.ActiveVehicleInstanceId);

            MarketSimulationEngine.EvaluateTacticalClosureModifiers(
                corridor,
                activeVehicle,
                submission.ClosureLevel,
                submission.ShortRoutePolicy,
                in currentShock,
                garage.CurrentDayNumber,
                out decimal shortRouteBonusKz,
                out decimal tacticalFinesKz,
                out int repDelta,
                out double effectiveWearFactor,
                out string tacticalNote);

            decimal adjustedGross = submission.RoadTelemetryClosure.GrossRevenueKz + shortRouteBonusKz;
            decimal adjustedPatrao = submission.RoadTelemetryClosure.PatraoClosureKz > 0m
                ? MarketSimulationEngine.GetPatraoTargetForLevel(submission.ClosureLevel)
                : 0m;

            // Apply effective shocked fuel price if an IRDP shock was active during the day
            FuelType activeFuelType = activeVehicle != null ? activeVehicle.Catalog.FuelType : FuelType.Diesel;
            decimal nominalPrice = LuandaEconomyConstants.GetFuelPricePerLiterKz(activeFuelType);
            decimal effectivePrice = MarketSimulationEngine.GetEffectiveFuelPriceKz(activeFuelType, in currentShock);
            decimal adjustedFuelCost = submission.RoadTelemetryClosure.FuelCostKz;
            if (effectivePrice != nominalPrice && nominalPrice > 0m)
            {
                adjustedFuelCost = Math.Round((decimal)submission.RoadTelemetryClosure.FuelLitersConsumed * effectivePrice, 2);
            }

            decimal totalFines = submission.RoadTelemetryClosure.FinesKz + tacticalFinesKz;
            decimal adjustedRemainder = adjustedGross
                - submission.RoadTelemetryClosure.SkimmedRevenueKz
                - adjustedPatrao
                - adjustedFuelCost
                - submission.RoadTelemetryClosure.LotadorCostKz
                - totalFines
                - submission.RoadTelemetryClosure.CrewBonusKz;

            decimal driverShare = Math.Round(adjustedRemainder * DailyClosureService.DriverSplitRatio, 2);
            decimal conductorShare = adjustedRemainder - driverShare;

            var effectiveClosure = new DailyClosureResult(
                submission.RoadTelemetryClosure.TotalTrips,
                submission.RoadTelemetryClosure.TotalPassengersCarried,
                adjustedGross,
                adjustedPatrao,
                adjustedFuelCost,
                submission.RoadTelemetryClosure.FuelLitersConsumed,
                submission.RoadTelemetryClosure.LotadorCostKz,
                totalFines,
                submission.RoadTelemetryClosure.CrewBonusKz,
                submission.RoadTelemetryClosure.SkimmedRevenueKz,
                adjustedRemainder,
                driverShare,
                conductorShare);

            // Apply corridor-specific reputation & extra wear cleanly
            if (activeVehicle != null)
            {
                activeVehicle.Reputation = Math.Clamp(activeVehicle.Reputation + repDelta, 0, 100);
                if (effectiveWearFactor > 1.05)
                {
                    activeVehicle.ApplyDailyWear(submission.PlayerDistanceKm * (effectiveWearFactor - 1.0), 1.0);
                }
            }

            List<string> events = garage.FinalizeOperationalDay(
                submission.ActiveVehicleInstanceId,
                in effectiveClosure,
                submission.PlayerDistanceKm,
                MarketSimulationEngine.GetPatraoTargetForLevel(submission.ClosureLevel));
            events.Insert(0, tacticalNote);

            ActiveMarketShock nextShock = MarketSimulationEngine.RollDailyMarketShock(garage.CurrentDayNumber);
            league.AdvanceDay(garage.CurrentDayNumber, in nextShock);
            league.BuildSortedStandings(PlayerId, "Companhia Quadradinho (Tu)", submission.CorridorId, garage, out LeagueCompanyEntry standing);

            var outcome = new AuthoritativeDayClosureOutcome(
                effectiveClosure,
                events,
                nextShock,
                garage.CompanyBalanceKz,
                garage.CurrentDayNumber,
                standing.Rank,
                standing.MarketSharePercent);

            LastSyncSummaryPtAo = $"Fecho Dia {garage.CurrentDayNumber - 1} validado • Ranking #{standing.Rank}.";
            return Task.FromResult(new BackendGatewayResult<AuthoritativeDayClosureOutcome>(true, false, LastSyncSummaryPtAo, outcome));
        }

        public Task<BackendGatewayResult<List<LeagueCompanyEntry>>> SyncLeaderboardAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            LuandaCorridorId playerCorridor,
            string companyName)
        {
            List<LeagueCompanyEntry> table = league.BuildSortedStandings(
                PlayerId, companyName, playerCorridor, garage, out LeagueCompanyEntry playerEntry);
            LastSyncSummaryPtAo = $"Liga Luanda sincronizada — #{playerEntry.Rank}/{table.Count} ({playerEntry.MarketSharePercent:0.##}% quota).";
            return Task.FromResult(new BackendGatewayResult<List<LeagueCompanyEntry>>(true, false, LastSyncSummaryPtAo, table));
        }
    }
}
