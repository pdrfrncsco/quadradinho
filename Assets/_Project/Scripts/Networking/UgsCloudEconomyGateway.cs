using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Quadradinho.Economy;
using Unity.Services.Authentication;
using Unity.Services.CloudCode;
using Unity.Services.CloudSave;
using Unity.Services.CloudSave.Models;
using Unity.Services.Core;
using Unity.Services.Leaderboards;
using Unity.Services.Leaderboards.Models;
using UnityEngine;
using PlayerLoadOptions = Unity.Services.CloudSave.Models.Data.Player.LoadOptions;
using PlayerProtectedReadAccessClassOptions = Unity.Services.CloudSave.Models.Data.Player.ProtectedReadAccessClassOptions;

namespace Quadradinho.Networking
{
    /// <summary>
    /// Authoritative <see cref="IBackendEconomyGateway"/> backed by Unity Gaming Services
    /// (Authentication, Cloud Code C# Module, Cloud Save Protected Data, Access Control, and Leaderboards).
    /// Falls back transparently to <see cref="LocalAuthoritativeGateway"/> whenever offline,
    /// in EditMode/tests, or before UGS modules/leaderboards are published in Unity Dashboard.
    /// </summary>
    public sealed class UgsCloudEconomyGateway : IBackendEconomyGateway
    {
        public const string DefaultLeaderboardId = "luanda_company_networth";
        public const string DefaultCloudModuleName = "QuadradinhoCloud";
        public const string DefaultCloudSaveKey = "quadradinho_company_state_v1";

        private readonly LocalAuthoritativeGateway _localFallback = new LocalAuthoritativeGateway();
        private readonly string _leaderboardId;
        private readonly string _cloudModuleName;
        private readonly string _cloudSaveKey;

        private bool _ugsAuthenticated;
        private bool _cloudCodeReachable;
        private bool _leaderboardsReachable = true;
        private bool _loggedFallbackNotice;
        private LuandaCorridorId _lastSubmittedCorridor = LuandaCorridorId.CircuitoCentral;
        private ClosureLevel _lastClosureLevel = ClosureLevel.Standard;
        private ShortRoutePolicy _lastShortPolicy = ShortRoutePolicy.FullRoute;

        public UgsCloudEconomyGateway(
            string leaderboardId = DefaultLeaderboardId,
            string cloudModuleName = DefaultCloudModuleName,
            string cloudSaveKey = DefaultCloudSaveKey,
            bool enableCloudCodeModuleRpc = false)
        {
            _leaderboardId = string.IsNullOrWhiteSpace(leaderboardId) ? DefaultLeaderboardId : leaderboardId;
            _cloudModuleName = string.IsNullOrWhiteSpace(cloudModuleName) ? DefaultCloudModuleName : cloudModuleName;
            _cloudSaveKey = string.IsNullOrWhiteSpace(cloudSaveKey) ? DefaultCloudSaveKey : cloudSaveKey;
            _cloudCodeReachable = enableCloudCodeModuleRpc;
        }

        public bool CloudCodeModuleRpcEnabled
        {
            get => _cloudCodeReachable;
            set => _cloudCodeReachable = value;
        }

        public bool IsCloudAuthenticated =>
            Application.isPlaying
            && _ugsAuthenticated
            && UnityServices.State == ServicesInitializationState.Initialized
            && AuthenticationService.Instance.IsSignedIn;

        public BackendGatewayMode Mode =>
            IsCloudAuthenticated && (_cloudCodeReachable || _leaderboardsReachable)
                ? BackendGatewayMode.UnityGamingServicesCloudCode
                : BackendGatewayMode.LocalAuthoritativeSimulator;

        public string PlayerId =>
            IsCloudAuthenticated && !string.IsNullOrEmpty(AuthenticationService.Instance.PlayerId)
                ? AuthenticationService.Instance.PlayerId
                : _localFallback.PlayerId;

        public string LastSyncSummaryPtAo { get; private set; } =
            "UGS pronto — aguardando autenticação ou operando em fallback local.";

        public void SetOperationalContext(LuandaCorridorId corridor, ClosureLevel closureLevel, ShortRoutePolicy shortPolicy)
        {
            _lastSubmittedCorridor = corridor;
            _lastClosureLevel = closureLevel;
            _lastShortPolicy = shortPolicy;
        }

        public async Task<BackendGatewayResult<bool>> EnsureAuthenticatedAsync()
        {
            if (!Application.isPlaying)
            {
                LastSyncSummaryPtAo = "Modo Editor/Teste — Simulador Local activo.";
                return await _localFallback.EnsureAuthenticatedAsync();
            }

            try
            {
                if (UnityServices.State == ServicesInitializationState.Uninitialized)
                {
                    await UnityServices.InitializeAsync();
                }

                if (!AuthenticationService.Instance.IsSignedIn)
                {
                    await AuthenticationService.Instance.SignInAnonymouslyAsync();
                }

                _ugsAuthenticated = AuthenticationService.Instance.IsSignedIn;
                _leaderboardsReachable = true;

                LastSyncSummaryPtAo = _cloudCodeReachable
                    ? $"UGS autenticado ({PlayerId}) • Cloud Code + KWANZA Protegido activos."
                    : $"UGS autenticado ({PlayerId}) • Auth/Leaderboards UGS activos (Cloud Code local até deploy).";
                return new BackendGatewayResult<bool>(true, true, LastSyncSummaryPtAo, true);
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _ugsAuthenticated = false;
                LogFallbackOnce($"UGS Authentication indisponível ({ex.Message}); fallback local activo.");
                LastSyncSummaryPtAo = "Sem ligação UGS — Simulador Local autoritativo activo.";
                return new BackendGatewayResult<bool>(true, false, LastSyncSummaryPtAo, false);
            }
        }

        /// <summary>
        /// Ensures the player's server-authoritative KWANZA &amp; company snapshot exists inside
        /// Cloud Save Protected Player Data (written strictly by Cloud Code, never by the client)
        /// and verifies read access using <see cref="PlayerProtectedReadAccessClassOptions"/>.
        /// </summary>
        public async Task<BackendGatewayResult<decimal>> SyncProtectedCompanyStateAsync()
        {
            if (!IsCloudAuthenticated || !_cloudCodeReachable)
            {
                return new BackendGatewayResult<decimal>(false, false, LastSyncSummaryPtAo, 0m);
            }

            try
            {
                string json = await CloudCodeService.Instance.CallModuleEndpointAsync(
                    _cloudModuleName,
                    "GetOrInitCompanyState");

                CloudCompanyStateResponseDto dto = string.IsNullOrWhiteSpace(json)
                    ? null
                    : JsonUtility.FromJson<CloudCompanyStateResponseDto>(json);

                CloudSaveCompanySnapshotDto protectedSnap = await TryLoadProtectedCloudSnapshotAsync();
                double effectiveKz = protectedSnap != null
                    ? protectedSnap.companyBalanceKz
                    : (dto?.state != null ? dto.state.companyBalanceKz : 0.0);

                decimal balanceKz = (decimal)Math.Max(0.0, effectiveKz);
                LastSyncSummaryPtAo = $"KWANZA Protegido UGS activo: {balanceKz:N0} Kz (Dia {(protectedSnap?.dayNumber ?? dto?.state?.dayNumber ?? 1)}).";
                return new BackendGatewayResult<decimal>(true, true, LastSyncSummaryPtAo, balanceKz);
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _cloudCodeReachable = false;
                LogFallbackOnce($"Cloud Code '{_cloudModuleName}/GetOrInitCompanyState' indisponível ({ex.Message}); usando regra local.");
                return new BackendGatewayResult<decimal>(false, false, LastSyncSummaryPtAo, 0m);
            }
        }

        public Task<BackendGatewayResult<ActiveMarketShock>> FetchMarketShockAsync(int dayNumber)
        {
            if (!IsCloudAuthenticated || !_cloudCodeReachable)
            {
                Task<BackendGatewayResult<ActiveMarketShock>> local = _localFallback.FetchMarketShockAsync(dayNumber);
                LastSyncSummaryPtAo = _localFallback.LastSyncSummaryPtAo;
                return local;
            }

            return FetchMarketShockCloudInternalAsync(dayNumber);
        }

        private async Task<BackendGatewayResult<ActiveMarketShock>> FetchMarketShockCloudInternalAsync(int dayNumber)
        {
            try
            {
                string json = await CloudCodeService.Instance.CallModuleEndpointAsync(
                    _cloudModuleName,
                    "FetchMarketShock",
                    new Dictionary<string, object> { ["dayNumber"] = dayNumber });

                CloudShockDto dto = string.IsNullOrWhiteSpace(json)
                    ? null
                    : JsonUtility.FromJson<CloudShockDto>(json);

                if (dto != null)
                {
                    ActiveMarketShock domain = dto.ToDomain();
                    LastSyncSummaryPtAo = domain.RadioHeadlinePtAo;
                    return new BackendGatewayResult<ActiveMarketShock>(true, true, domain.RadioHeadlinePtAo, domain);
                }
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _cloudCodeReachable = false;
                LogFallbackOnce($"Cloud Code '{_cloudModuleName}/FetchMarketShock' ainda não publicado ({ex.Message}); usando regra local idêntica.");
            }

            BackendGatewayResult<ActiveMarketShock> fallback = await _localFallback.FetchMarketShockAsync(dayNumber);
            LastSyncSummaryPtAo = fallback.StatusMessagePtAo;
            return fallback;
        }

        public Task<BackendGatewayResult<GarageOperationResult>> PurchaseVehicleAsync(
            GarageOperationsService garage,
            VehicleCatalogEntry entry)
        {
            if (!IsCloudAuthenticated || !_cloudCodeReachable)
            {
                Task<BackendGatewayResult<GarageOperationResult>> local = _localFallback.PurchaseVehicleAsync(garage, entry);
                LastSyncSummaryPtAo = _localFallback.LastSyncSummaryPtAo;
                return local;
            }

            return PurchaseVehicleCloudInternalAsync(garage, entry);
        }

        private async Task<BackendGatewayResult<GarageOperationResult>> PurchaseVehicleCloudInternalAsync(
            GarageOperationsService garage,
            VehicleCatalogEntry entry)
        {
            BackendGatewayResult<GarageOperationResult> localRes = await _localFallback.PurchaseVehicleAsync(garage, entry);
            if (!localRes.Success)
            {
                LastSyncSummaryPtAo = localRes.StatusMessagePtAo;
                return localRes;
            }

            bool syncedCloud = false;
            try
            {
                string json = await CloudCodeService.Instance.CallModuleEndpointAsync(
                    _cloudModuleName,
                    "PurchaseVehicle",
                    new Dictionary<string, object>
                    {
                        ["vehicleId"] = entry.VehicleId,
                        ["priceKz"] = (double)entry.PurchasePriceKz,
                        ["companyBalanceBeforeKz"] = (double)(garage.CompanyBalanceKz + entry.PurchasePriceKz)
                    });

                CloudPurchaseResponseDto dto = string.IsNullOrWhiteSpace(json)
                    ? null
                    : JsonUtility.FromJson<CloudPurchaseResponseDto>(json);
                syncedCloud = dto != null && dto.success;
                if (syncedCloud && !string.IsNullOrWhiteSpace(dto.messagePtAo))
                {
                    LastSyncSummaryPtAo = dto.messagePtAo;
                    return new BackendGatewayResult<GarageOperationResult>(true, true, LastSyncSummaryPtAo, localRes.Payload);
                }
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _cloudCodeReachable = false;
                LogFallbackOnce($"Cloud Code PurchaseVehicle indisponível ({ex.Message}); compra validada localmente.");
            }

            LastSyncSummaryPtAo = syncedCloud
                ? $"{localRes.StatusMessagePtAo} [UGS Cloud]"
                : localRes.StatusMessagePtAo;
            return new BackendGatewayResult<GarageOperationResult>(true, syncedCloud, LastSyncSummaryPtAo, localRes.Payload);
        }

        public Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> SubmitDayClosureAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            ActiveMarketShock currentShock,
            DayClosureSubmission submission)
        {
            _lastSubmittedCorridor = submission.CorridorId;
            _lastClosureLevel = submission.ClosureLevel;
            _lastShortPolicy = submission.ShortRoutePolicy;

            if (!IsCloudAuthenticated)
            {
                Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> local =
                    _localFallback.SubmitDayClosureAsync(garage, league, currentShock, submission);
                LastSyncSummaryPtAo = _localFallback.LastSyncSummaryPtAo;
                return local;
            }

            return SubmitDayClosureCloudInternalAsync(garage, league, currentShock, submission);
        }

        private async Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> SubmitDayClosureCloudInternalAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            ActiveMarketShock currentShock,
            DayClosureSubmission submission)
        {
            // Execute deterministic baseline rules first so local fleet wear, crew, & AI never stall
            BackendGatewayResult<AuthoritativeDayClosureOutcome> localResult =
                await _localFallback.SubmitDayClosureAsync(garage, league, currentShock, submission);

            AuthoritativeDayClosureOutcome outcome = localResult.Payload;
            bool servedByCloud = false;

            if (_cloudCodeReachable)
            {
                try
                {
                    await CloudCodeService.Instance.CallModuleEndpointAsync(
                        _cloudModuleName,
                        "SubmitDayClosure",
                        new Dictionary<string, object>
                        {
                            ["dayNumber"] = Math.Max(1, garage.CurrentDayNumber - 1),
                            ["corridorId"] = (int)submission.CorridorId,
                            ["closureLevel"] = (int)submission.ClosureLevel,
                            ["shortRoutePolicy"] = (int)submission.ShortRoutePolicy,
                            ["grossRevenueKz"] = (double)outcome.EffectiveClosure.GrossRevenueKz,
                            ["netCompanyBalanceKz"] = (double)outcome.NewCompanyBalanceKz,
                            ["distanceKm"] = submission.PlayerDistanceKm
                        });
                    servedByCloud = true;
                }
                catch (Exception ex) when (IsRecoverableUgsException(ex))
                {
                    _cloudCodeReachable = false;
                    LogFallbackOnce($"Cloud Code SubmitDayClosure ainda não publicado ({ex.Message}); usando motor local.");
                }
            }

            league.BuildSortedStandings(
                PlayerId,
                Quadradinho.Vehicles.CompanyFleetSession.DefaultCompanyName,
                submission.CorridorId,
                garage,
                out LeagueCompanyEntry playerStanding);

            bool leaderboardPosted = await TrySubmitLeaderboardScoreAsync(playerStanding);
            servedByCloud = servedByCloud || leaderboardPosted;

            LastSyncSummaryPtAo = servedByCloud
                ? $"Fecho Dia {outcome.NewDayNumber - 1} persistido em UGS Cloud Protegido • Ranking #{playerStanding.Rank}."
                : _localFallback.LastSyncSummaryPtAo;

            return new BackendGatewayResult<AuthoritativeDayClosureOutcome>(
                true, servedByCloud, LastSyncSummaryPtAo, outcome);
        }

        public Task<BackendGatewayResult<List<LeagueCompanyEntry>>> SyncLeaderboardAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            LuandaCorridorId playerCorridor,
            string companyName)
        {
            if (!IsCloudAuthenticated || !_leaderboardsReachable)
            {
                Task<BackendGatewayResult<List<LeagueCompanyEntry>>> local =
                    _localFallback.SyncLeaderboardAsync(garage, league, playerCorridor, companyName);
                LastSyncSummaryPtAo = _localFallback.LastSyncSummaryPtAo;
                return local;
            }

            return SyncLeaderboardCloudInternalAsync(garage, league, playerCorridor, companyName);
        }

        private async Task<BackendGatewayResult<List<LeagueCompanyEntry>>> SyncLeaderboardCloudInternalAsync(
            GarageOperationsService garage,
            AsyncLeagueService league,
            LuandaCorridorId playerCorridor,
            string companyName)
        {
            bool servedByCloud = false;
            try
            {
                // Submit latest net worth before querying standings
                league.BuildSortedStandings(PlayerId, companyName, playerCorridor, garage, out LeagueCompanyEntry currentStanding);
                await TrySubmitLeaderboardScoreAsync(currentStanding);

                LeaderboardScoresPage page = await LeaderboardsService.Instance.GetScoresAsync(
                    _leaderboardId,
                    new GetScoresOptions
                    {
                        Offset = 0,
                        Limit = 50,
                        IncludeMetadata = true
                    });

                if (page != null && page.Results != null)
                {
                    var remoteEntries = new List<LeagueCompanyEntry>(page.Results.Count);
                    for (int i = 0; i < page.Results.Count; i++)
                    {
                        LeaderboardEntry item = page.Results[i];
                        if (string.IsNullOrEmpty(item.PlayerId) || item.PlayerId == PlayerId)
                        {
                            continue;
                        }

                        LeaderboardMetadataDto meta = LeaderboardMetadataDto.TryParse(item.Metadata);
                        LuandaCorridorId corridor = Enum.IsDefined(typeof(LuandaCorridorId), meta.primaryCorridor)
                            ? (LuandaCorridorId)meta.primaryCorridor
                            : LuandaCorridorId.CircuitoCentral;
                        string remoteName = !string.IsNullOrWhiteSpace(meta.companyName)
                            ? meta.companyName
                            : (!string.IsNullOrWhiteSpace(item.PlayerName) ? item.PlayerName : $"Operador {item.PlayerId}");

                        remoteEntries.Add(new LeagueCompanyEntry(
                            0,
                            item.PlayerId,
                            remoteName,
                            isPlayer: false,
                            isRemoteUgsPlayer: true,
                            primaryCorridor: corridor,
                            fleetSize: Math.Max(1, meta.fleetSize),
                            averageQuality: Mathf.Clamp(meta.averageQuality, 25, 100),
                            netWorthKz: (decimal)Math.Max(0.0, item.Score),
                            marketSharePercent: 0.0));
                    }

                    league.MergeRemoteUgsLeaderboardEntries(remoteEntries);
                    servedByCloud = true;
                }
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _leaderboardsReachable = false;
                LogFallbackOnce($"UGS Leaderboards '{_leaderboardId}' ainda não publicado ({ex.Message}); usando liga IA local.");
            }

            List<LeagueCompanyEntry> table = league.BuildSortedStandings(
                PlayerId, companyName, playerCorridor, garage, out LeagueCompanyEntry finalStanding);

            LastSyncSummaryPtAo = servedByCloud
                ? $"Liga UGS sincronizada ({table.Count} companhias) • #{finalStanding.Rank} ({finalStanding.MarketSharePercent:0.##}%)."
                : $"Liga Local sincronizada ({table.Count} companhias) • #{finalStanding.Rank} ({finalStanding.MarketSharePercent:0.##}%).";

            return new BackendGatewayResult<List<LeagueCompanyEntry>>(true, servedByCloud, LastSyncSummaryPtAo, table);
        }

        private async Task<CloudSaveCompanySnapshotDto> TryLoadProtectedCloudSnapshotAsync()
        {
            if (!IsCloudAuthenticated) return null;
            try
            {
                Dictionary<string, Item> items = await CloudSaveService.Instance.Data.Player.LoadAsync(
                    new HashSet<string> { _cloudSaveKey },
                    new PlayerLoadOptions(new PlayerProtectedReadAccessClassOptions()));

                if (items != null && items.TryGetValue(_cloudSaveKey, out Item item) && item?.Value != null)
                {
                    return item.Value.GetAs<CloudSaveCompanySnapshotDto>();
                }
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex) || ex is CloudSaveException)
            {
                LogFallbackOnce($"Leitura Cloud Save Protegido indisponível ({ex.Message}); usando estado da sessão.");
            }

            return null;
        }

        private async Task<bool> TrySubmitLeaderboardScoreAsync(LeagueCompanyEntry standing)
        {
            if (!IsCloudAuthenticated || !_leaderboardsReachable) return false;
            try
            {
                var meta = new LeaderboardMetadataDto
                {
                    companyName = standing.CompanyName,
                    primaryCorridor = (int)standing.PrimaryCorridor,
                    fleetSize = standing.FleetSize,
                    averageQuality = standing.AverageQuality
                };

                await LeaderboardsService.Instance.AddPlayerScoreAsync(
                    _leaderboardId,
                    Convert.ToDouble(standing.NetWorthKz, CultureInfo.InvariantCulture),
                    new AddPlayerScoreOptions { Metadata = meta.ToDictionary() });
                return true;
            }
            catch (Exception ex) when (IsRecoverableUgsException(ex))
            {
                _leaderboardsReachable = false;
                LogFallbackOnce($"UGS Leaderboards '{_leaderboardId}' não acessível ({ex.Message}).");
                return false;
            }
        }

        private static bool IsRecoverableUgsException(Exception ex)
        {
            return ex is ServicesInitializationException
                || ex is RequestFailedException
                || ex is TaskCanceledException
                || ex is TimeoutException;
        }

        private void LogFallbackOnce(string msg)
        {
            if (_loggedFallbackNotice) return;
            _loggedFallbackNotice = true;
            Debug.Log("[Quadradinho UGS] " + msg);
        }
    }
}
