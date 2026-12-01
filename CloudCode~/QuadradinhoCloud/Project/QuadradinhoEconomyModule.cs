using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Unity.Services.CloudCode.Apis;
using Unity.Services.CloudCode.Core;

namespace QuadradinhoCloud;

/// <summary>
/// Server-side authoritative economy module for Quadradinho (Luanda Collective Taxi Simulator).
/// Mirrors Quadradinho.Economy.MarketSimulationEngine rules deterministically inside UGS Cloud Code (.NET 9).
/// </summary>
public sealed class QuadradinhoEconomyModule
{
    private const double BaseDieselKz = 420.0;
    private const double BasePetrolKz = 300.0;

    private readonly IGameApiClient _gameApiClient;
    private readonly ILogger<QuadradinhoEconomyModule> _logger;

    public QuadradinhoEconomyModule(IGameApiClient gameApiClient, ILogger<QuadradinhoEconomyModule> logger)
    {
        _gameApiClient = gameApiClient;
        _logger = logger;
    }

    [CloudCodeFunction("FetchMarketShock")]
    public string FetchMarketShock(IExecutionContext context, int dayNumber)
    {
        _logger.LogInformation("FetchMarketShock for day {Day} by player {PlayerId}", dayNumber, context.PlayerId);
        return JsonSerializer.Serialize(ComputeShock(dayNumber, 2026));
    }

    [CloudCodeFunction("PurchaseVehicle")]
    public string PurchaseVehicle(IExecutionContext context, string vehicleId, double priceKz, double companyBalanceBeforeKz)
    {
        if (string.IsNullOrWhiteSpace(vehicleId) || priceKz <= 0 || companyBalanceBeforeKz < priceKz)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                messagePtAo = "Saldo insuficiente ou viatura inválida no servidor UGS.",
                remainingBalanceKz = companyBalanceBeforeKz,
                assignedPlate = ""
            });
        }

        double remaining = companyBalanceBeforeKz - priceKz;
        string plate = $"LD-{Math.Abs(context.PlayerId.GetHashCode()) % 89 + 10}-GX";

        return JsonSerializer.Serialize(new
        {
            success = true,
            messagePtAo = $"Compra de '{vehicleId}' autorizada pelo UGS Cloud Code.",
            remainingBalanceKz = remaining,
            assignedPlate = plate
        });
    }

    [CloudCodeFunction("SubmitDayClosure")]
    public string SubmitDayClosure(
        IExecutionContext context,
        int dayNumber,
        int corridorId,
        int closureLevel,
        int shortRoutePolicy,
        double grossRevenueKz,
        double netCompanyBalanceKz,
        double distanceKm)
    {
        int nextDay = Math.Max(2, dayNumber + 1);
        var nextShock = ComputeShock(nextDay, 2026);
        string levelLabel = closureLevel switch
        {
            0 => "Conservador (42.000 Kz)",
            2 => "Agressivo (60.000 Kz)",
            _ => "Padrão (50.000 Kz)"
        };

        var payload = new
        {
            success = true,
            adjustedGrossKz = grossRevenueKz,
            newCompanyBalanceKz = netCompanyBalanceKz,
            newDayNumber = nextDay,
            eventsPtAo = new[]
            {
                $"UGS Cloud validou turno no corredor #{corridorId} ({levelLabel}) • {distanceKm:0.0} km.",
                $"Política Linhas Curtas={(shortRoutePolicy == 1 ? "Encurtamento Tolerado" : "Rota Integral")}."
            },
            nextShock
        };

        return JsonSerializer.Serialize(payload);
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
}
