using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Unity.Services.CloudCode.Apis;
using Unity.Services.CloudCode.Core;
using Unity.Services.CloudSave.Model;

namespace QuadradinhoCloud;

/// <summary>
/// Server-side authoritative economy module for Quadradinho (Luanda Collective Taxi Simulator).
/// Replaces Unity Economy currencies with Cloud Code + Cloud Save Protected Player Data ("KWANZA")
/// and mirrors Quadradinho.Economy.MarketSimulationEngine rules deterministically (.NET 9).
/// </summary>
public sealed class QuadradinhoEconomyModule
{
    public const string CloudSaveKey = "quadradinho_company_state_v1";
    public const string CurrencyCode = "KWANZA";
    public const double StartingCapitalKz = 18_500_000.0;

    private const double BaseDieselKz = 420.0;
    private const double BasePetrolKz = 300.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Dictionary<string, double> VehicleCatalogPricesKz = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nissan_urvan_entry"] = 7_500_000.0,
        ["hiace_h200_2kd"] = 13_500_000.0,
        ["hiace_h200_2tr"] = 13_500_000.0,
        ["hyundai_h1_comfort"] = 18_500_000.0,
        ["hiace_2024_top"] = 41_950_000.0
    };

    private readonly IGameApiClient _gameApiClient;
    private readonly ILogger<QuadradinhoEconomyModule> _logger;

    public QuadradinhoEconomyModule(IGameApiClient gameApiClient, ILogger<QuadradinhoEconomyModule> logger)
    {
        _gameApiClient = gameApiClient;
        _logger = logger;
    }

    [CloudCodeFunction("GetOrInitCompanyState")]
    public async Task<string> GetOrInitCompanyState(IExecutionContext context)
    {
        (CompanyProtectedState state, bool created) = await LoadOrInitProtectedStateAsync(context);
        if (created)
        {
            await SaveProtectedStateAsync(context, state);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            created,
            state
        }, JsonOptions);
    }

    [CloudCodeFunction("FetchMarketShock")]
    public string FetchMarketShock(IExecutionContext context, int dayNumber)
    {
        _logger.LogInformation("FetchMarketShock for day {Day} by player {PlayerId}", dayNumber, context.PlayerId ?? "unknown");
        return JsonSerializer.Serialize(ComputeShock(dayNumber, 2026));
    }

    [CloudCodeFunction("PurchaseVehicle")]
    public async Task<string> PurchaseVehicle(
        IExecutionContext context,
        string vehicleId,
        double priceKz,
        double companyBalanceBeforeKz)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                messagePtAo = "Identificador de viatura inválido no servidor UGS.",
                remainingBalanceKz = companyBalanceBeforeKz,
                assignedPlate = ""
            });
        }

        double authoritativePriceKz = VehicleCatalogPricesKz.TryGetValue(vehicleId.Trim(), out double catalogPrice)
            ? catalogPrice
            : priceKz;

        if (authoritativePriceKz <= 0.0 || (!VehicleCatalogPricesKz.ContainsKey(vehicleId.Trim()) && priceKz <= 0.0))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                messagePtAo = $"Viatura '{vehicleId}' não autorizada no catálogo UGS.",
                remainingBalanceKz = companyBalanceBeforeKz,
                assignedPlate = ""
            });
        }

        (CompanyProtectedState state, _) = await LoadOrInitProtectedStateAsync(context);
        if (state.CompanyBalanceKz < authoritativePriceKz)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                messagePtAo = $"Saldo KWANZA insuficiente no servidor ({state.CompanyBalanceKz:N0} Kz < {authoritativePriceKz:N0} Kz).",
                remainingBalanceKz = state.CompanyBalanceKz,
                assignedPlate = ""
            });
        }

        state.CompanyBalanceKz = Math.Round(state.CompanyBalanceKz - authoritativePriceKz, 2);
        state.FleetCount = Math.Max(1, state.FleetCount) + 1;
        state.NetWorthKz = Math.Max(state.NetWorthKz, state.CompanyBalanceKz + authoritativePriceKz * 0.85);
        state.LastSyncUtc = DateTime.UtcNow.ToString("O");

        string playerKey = context.PlayerId ?? "local";
        int seq = 10 + (Math.Abs(playerKey.GetHashCode()) + state.FleetCount * 13) % 89;
        int suffix = 10 + (state.FleetCount * 17) % 89;
        string plate = $"LD-{seq:00}-{suffix:00}-GX";

        await SaveProtectedStateAsync(context, state);

        return JsonSerializer.Serialize(new
        {
            success = true,
            messagePtAo = $"Compra de '{vehicleId}' validada em Cloud Save Protegido ({state.CompanyBalanceKz:N0} Kz).",
            remainingBalanceKz = state.CompanyBalanceKz,
            assignedPlate = plate
        });
    }

    [CloudCodeFunction("SubmitDayClosure")]
    public async Task<string> SubmitDayClosure(
        IExecutionContext context,
        int dayNumber,
        int corridorId,
        int closureLevel,
        int shortRoutePolicy,
        double grossRevenueKz,
        double netCompanyBalanceKz,
        double distanceKm)
    {
        (CompanyProtectedState state, _) = await LoadOrInitProtectedStateAsync(context);

        int safeDay = Math.Max(Math.Max(1, state.DayNumber), Math.Max(1, dayNumber));
        int safeCorridor = Math.Clamp(corridorId, 1, 6);
        int safeClosureLevel = Math.Clamp(closureLevel, 0, 2);
        int safeShortPolicy = Math.Clamp(shortRoutePolicy, 0, 1);
        double safeDistance = Math.Max(0.0, distanceKm);
        double safeGross = Math.Max(0.0, grossRevenueKz);

        double maxAllowedDailyBalance = state.CompanyBalanceKz + (Math.Max(1, state.FleetCount) * 65_000.0) + 15_000.0;
        double authoritativeBalanceKz = Math.Round(Math.Clamp(netCompanyBalanceKz, 0.0, maxAllowedDailyBalance), 2);

        int nextDay = safeDay + 1;
        state.DayNumber = nextDay;
        state.CompanyBalanceKz = authoritativeBalanceKz;
        state.ActiveCorridor = safeCorridor;
        state.ClosureLevel = safeClosureLevel;
        state.ShortRoutePolicy = safeShortPolicy;
        state.NetWorthKz = Math.Max(authoritativeBalanceKz, state.NetWorthKz);
        state.LastSyncUtc = DateTime.UtcNow.ToString("O");

        await SaveProtectedStateAsync(context, state);

        var nextShock = ComputeShock(nextDay, 2026);
        string levelLabel = safeClosureLevel switch
        {
            0 => "Conservador (42.000 Kz)",
            2 => "Agressivo (60.000 Kz)",
            _ => "Padrão (50.000 Kz)"
        };

        var payload = new
        {
            success = true,
            adjustedGrossKz = safeGross,
            newCompanyBalanceKz = authoritativeBalanceKz,
            newDayNumber = nextDay,
            eventsPtAo = new[]
            {
                $"UGS Cloud Code validou turno no corredor #{safeCorridor} ({levelLabel}) • {safeDistance:0.0} km.",
                $"Saldo {CurrencyCode} protegido actualizado: {authoritativeBalanceKz:N0} Kz • Linhas Curtas={(safeShortPolicy == 1 ? "Encurtamento Tolerado" : "Rota Integral")}."
            },
            nextShock
        };

        return JsonSerializer.Serialize(payload);
    }

    private async Task<(CompanyProtectedState state, bool created)> LoadOrInitProtectedStateAsync(IExecutionContext context)
    {
        string playerId = context.PlayerId ?? string.Empty;
        if (!string.IsNullOrEmpty(playerId) && !string.IsNullOrEmpty(context.ServiceToken))
        {
            try
            {
                var response = await _gameApiClient.CloudSaveData.GetProtectedItemsAsync(
                    context,
                    context.ServiceToken,
                    context.ProjectId,
                    playerId,
                    new List<string> { CloudSaveKey });

                Item? item = response.Data?.Results?.FirstOrDefault(r => string.Equals(r.Key, CloudSaveKey, StringComparison.Ordinal));
                CompanyProtectedState? parsed = TryDeserializeState(item?.Value);
                if (parsed != null)
                {
                    if (string.IsNullOrWhiteSpace(parsed.CurrencyCode))
                    {
                        parsed.CurrencyCode = CurrencyCode;
                    }
                    return (parsed, false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Protected Cloud Save load returned empty or missing key for {PlayerId}; seeding initial state.", playerId);
            }
        }

        return (CreateInitialState(), true);
    }

    private async Task SaveProtectedStateAsync(IExecutionContext context, CompanyProtectedState state)
    {
        string playerId = context.PlayerId ?? string.Empty;
        if (string.IsNullOrEmpty(playerId) || string.IsNullOrEmpty(context.ServiceToken))
        {
            return;
        }

        state.CurrencyCode = CurrencyCode;
        var payload = new Dictionary<string, object>
        {
            ["currencyCode"] = state.CurrencyCode,
            ["dayNumber"] = state.DayNumber,
            ["companyBalanceKz"] = state.CompanyBalanceKz,
            ["fleetCount"] = state.FleetCount,
            ["activeCorridor"] = state.ActiveCorridor,
            ["closureLevel"] = state.ClosureLevel,
            ["shortRoutePolicy"] = state.ShortRoutePolicy,
            ["netWorthKz"] = state.NetWorthKz,
            ["lastSyncUtc"] = state.LastSyncUtc
        };
        var body = new SetItemBody(CloudSaveKey, payload);
        await _gameApiClient.CloudSaveData.SetProtectedItemAsync(
            context,
            context.ServiceToken,
            context.ProjectId,
            playerId,
            body);
    }

    private static CompanyProtectedState CreateInitialState() => new()
    {
        CurrencyCode = CurrencyCode,
        DayNumber = 1,
        CompanyBalanceKz = StartingCapitalKz,
        FleetCount = 1,
        ActiveCorridor = 1,
        ClosureLevel = 1,
        ShortRoutePolicy = 0,
        NetWorthKz = StartingCapitalKz + 13_500_000.0,
        LastSyncUtc = DateTime.UtcNow.ToString("O")
    };

    private static CompanyProtectedState? TryDeserializeState(object? rawValue)
    {
        if (rawValue == null) return null;

        try
        {
            if (rawValue is string jsonStr)
            {
                return string.IsNullOrWhiteSpace(jsonStr)
                    ? null
                    : JsonSerializer.Deserialize<CompanyProtectedState>(jsonStr, JsonOptions);
            }

            if (rawValue is JsonElement el)
            {
                return JsonSerializer.Deserialize<CompanyProtectedState>(el.GetRawText(), JsonOptions);
            }

            string serialized = rawValue.ToString() ?? string.Empty;
            if (serialized.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                return JsonSerializer.Deserialize<CompanyProtectedState>(serialized, JsonOptions);
            }

            string fallbackJson = JsonSerializer.Serialize(rawValue, JsonOptions);
            return JsonSerializer.Deserialize<CompanyProtectedState>(fallbackJson, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, object> ComputeShock(int dayNumber, int leagueSeed)
    {
        if (dayNumber <= 1)
        {
            return ShockDict(dayNumber, 0, 0,
                "Rádio Luanda: Circulação normal nos 6 corredores; preços IRDP estáveis (420 Kz Diesel / 300 Kz Gasolina).",
                BaseDieselKz, BasePetrolKz, 1.0, 1.0);
        }

        int hash = Math.Abs((dayNumber * 1103515245 + leagueSeed * 12345) % 100);
        if (hash < 28)
        {
            return ShockDict(dayNumber, 0, 0,
                "Rádio Luanda: Circulação normal nos 6 corredores; preços IRDP estáveis (420 Kz Diesel / 300 Kz Gasolina).",
                BaseDieselKz, BasePetrolKz, 1.0, 1.0);
        }
        if (hash < 42)
        {
            return ShockDict(dayNumber, 1, 0,
                "Rádio Luanda (IRDP): Ajuste logístico eleva Gasóleo para 465 Kz/L hoje; frotas a gasolina ganham folga.",
                465.0, BasePetrolKz, 1.0, 1.0);
        }
        if (hash < 54)
        {
            return ShockDict(dayNumber, 2, 0,
                "Rádio Luanda (IRDP): Pico de procura nos postos coloca Gasolina em 340 Kz/L por 24h.",
                BaseDieselKz, 340.0, 1.0, 1.0);
        }
        if (hash < 68)
        {
            return ShockDict(dayNumber, 3, 5,
                "Rádio Luanda: Reforço de +80 autocarros TCUL (GiraMais 200 Kz) reduz procura de candongueiros no Corredor Norte (-22%).",
                BaseDieselKz, BasePetrolKz, 0.78, 1.0);
        }
        if (hash < 80)
        {
            return ShockDict(dayNumber, 4, 4,
                "Rádio Luanda: Campanha Yango em Talatona/Kilamba (-18% procura em carrinhas sem AC no Eixo Sul Novo).",
                BaseDieselKz, BasePetrolKz, 0.82, 1.0);
        }
        if (hash < 91)
        {
            return ShockDict(dayNumber, 5, 2,
                "Rádio Luanda (Trânsito): Conduta da EPAL aberta na Av. Deolinda Rodrigues — desvios e +55% desgaste no Corredor Viana.",
                BaseDieselKz, BasePetrolKz, 0.90, 1.55);
        }

        return ShockDict(dayNumber, 6, 0,
            "Rádio Luanda (Meteorologia): Chuvas fortes na baixa — procura sobe +28%, mas desgaste mecânico e sujidade aumentam +35%.",
            BaseDieselKz, BasePetrolKz, 1.28, 1.35);
    }

    private static Dictionary<string, object> ShockDict(
        int dayNumber, int eventType, int targetCorridor, string headline,
        double dieselKz, double petrolKz, double demandMult, double wearMult) => new()
    {
        ["dayNumber"] = dayNumber,
        ["eventType"] = eventType,
        ["targetCorridor"] = targetCorridor,
        ["radioHeadlinePtAo"] = headline,
        ["dieselPriceKz"] = dieselKz,
        ["petrolPriceKz"] = petrolKz,
        ["demandMultiplier"] = demandMult,
        ["wearMultiplier"] = wearMult
    };

    public sealed class CompanyProtectedState
    {
        public string CurrencyCode { get; set; } = QuadradinhoEconomyModule.CurrencyCode;
        public int DayNumber { get; set; } = 1;
        public double CompanyBalanceKz { get; set; } = StartingCapitalKz;
        public int FleetCount { get; set; } = 1;
        public int ActiveCorridor { get; set; } = 1;
        public int ClosureLevel { get; set; } = 1;
        public int ShortRoutePolicy { get; set; } = 0;
        public double NetWorthKz { get; set; } = StartingCapitalKz + 13_500_000.0;
        public string LastSyncUtc { get; set; } = string.Empty;
    }
}
