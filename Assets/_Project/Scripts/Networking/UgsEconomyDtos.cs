using System;
using System.Collections.Generic;
using System.Globalization;
using Quadradinho.Economy;
using UnityEngine;

namespace Quadradinho.Networking
{
    [Serializable]
    internal sealed class CloudShockDto
    {
        public int dayNumber = 1;
        public int eventType;
        public int targetCorridor; // 0 = global, 1..6 = LuandaCorridorId
        public string radioHeadlinePtAo = "";
        public double dieselPriceKz = 420.0;
        public double petrolPriceKz = 300.0;
        public double demandMultiplier = 1.0;
        public double wearMultiplier = 1.0;

        public ActiveMarketShock ToDomain()
        {
            LuandaCorridorId? target = targetCorridor > 0 && Enum.IsDefined(typeof(LuandaCorridorId), targetCorridor)
                ? (LuandaCorridorId)targetCorridor
                : null;
            MarketEventType evt = Enum.IsDefined(typeof(MarketEventType), eventType)
                ? (MarketEventType)eventType
                : MarketEventType.None;

            return new ActiveMarketShock(
                dayNumber,
                evt,
                target,
                radioHeadlinePtAo,
                (decimal)dieselPriceKz,
                (decimal)petrolPriceKz,
                demandMultiplier,
                wearMultiplier);
        }
    }

    [Serializable]
    internal sealed class CloudPurchaseResponseDto
    {
        public bool success;
        public string messagePtAo = "";
        public double remainingBalanceKz;
        public string assignedPlate = "";
    }

    [Serializable]
    internal sealed class CloudDayClosureResponseDto
    {
        public bool success = true;
        public double adjustedGrossKz;
        public double adjustedPatraoKz;
        public double adjustedFuelCostKz;
        public double totalFinesKz;
        public double adjustedRemainderKz;
        public double driverShareKz;
        public double conductorShareKz;
        public double newCompanyBalanceKz;
        public int newDayNumber;
        public string[] eventsPtAo = Array.Empty<string>();
        public CloudShockDto nextShock = new CloudShockDto();
    }

    [Serializable]
    internal sealed class CloudSaveCompanySnapshotDto
    {
        public string currencyCode = "KWANZA";
        public int dayNumber = 1;
        public double companyBalanceKz;
        public int fleetCount;
        public int activeCorridor = (int)LuandaCorridorId.CircuitoCentral;
        public int closureLevel = (int)ClosureLevel.Standard;
        public int shortRoutePolicy = (int)ShortRoutePolicy.FullRoute;
        public double netWorthKz;
        public string lastSyncUtc = "";
    }

    [Serializable]
    internal sealed class CloudCompanyStateResponseDto
    {
        public bool success;
        public bool created;
        public CloudSaveCompanySnapshotDto state = new CloudSaveCompanySnapshotDto();
    }

    [Serializable]
    internal sealed class LeaderboardMetadataDto
    {
        public string companyName = "";
        public int primaryCorridor = (int)LuandaCorridorId.CircuitoCentral;
        public int fleetSize = 1;
        public int averageQuality = 65;

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                ["companyName"] = companyName ?? string.Empty,
                ["primaryCorridor"] = primaryCorridor,
                ["fleetSize"] = fleetSize,
                ["averageQuality"] = averageQuality
            };
        }

        public static LeaderboardMetadataDto TryParse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new LeaderboardMetadataDto();
            }

            try
            {
                return JsonUtility.FromJson<LeaderboardMetadataDto>(json) ?? new LeaderboardMetadataDto();
            }
            catch
            {
                return new LeaderboardMetadataDto();
            }
        }
    }

    internal static class UgsDtoSerialization
    {
        public static CloudSaveCompanySnapshotDto BuildSnapshot(
            GarageOperationsService garage,
            LuandaCorridorId corridor,
            ClosureLevel closureLevel,
            ShortRoutePolicy shortPolicy,
            decimal netWorthKz)
        {
            return new CloudSaveCompanySnapshotDto
            {
                dayNumber = garage != null ? garage.CurrentDayNumber : 1,
                companyBalanceKz = garage != null ? (double)garage.CompanyBalanceKz : 0.0,
                fleetCount = garage != null ? garage.Fleet.Count : 0,
                activeCorridor = (int)corridor,
                closureLevel = (int)closureLevel,
                shortRoutePolicy = (int)shortPolicy,
                netWorthKz = (double)netWorthKz,
                lastSyncUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };
        }
    }
}
