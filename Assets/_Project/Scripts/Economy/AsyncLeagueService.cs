using System;
using System.Collections.Generic;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Ranked entry in the persistent Luanda Asynchronous League (50–200 companies).
    /// Blends local deterministic AI rivals with real player/UGS Leaderboard entries.
    /// </summary>
    public readonly struct LeagueCompanyEntry
    {
        public readonly int Rank;
        public readonly string CompanyId;
        public readonly string CompanyName;
        public readonly bool IsPlayer;
        public readonly bool IsRemoteUgsPlayer;
        public readonly LuandaCorridorId PrimaryCorridor;
        public readonly int FleetSize;
        public readonly int AverageQuality;
        public readonly decimal NetWorthKz;
        public readonly double MarketSharePercent;

        public LeagueCompanyEntry(
            int rank,
            string companyId,
            string companyName,
            bool isPlayer,
            bool isRemoteUgsPlayer,
            LuandaCorridorId primaryCorridor,
            int fleetSize,
            int averageQuality,
            decimal netWorthKz,
            double marketSharePercent)
        {
            Rank = rank;
            CompanyId = companyId ?? string.Empty;
            CompanyName = companyName ?? string.Empty;
            IsPlayer = isPlayer;
            IsRemoteUgsPlayer = isRemoteUgsPlayer;
            PrimaryCorridor = primaryCorridor;
            FleetSize = fleetSize;
            AverageQuality = averageQuality;
            NetWorthKz = netWorthKz;
            MarketSharePercent = marketSharePercent;
        }
    }

    /// <summary>
    /// Pure C# persistent Luanda League (60 companies baseline, 50–200 range per roadmap).
    /// Drives finite corridor competition (Mechanic 6) and global NetWorth / Market Share rankings.
    /// Ready for direct UGS Cloud Code & Leaderboards synchronization.
    /// </summary>
    public sealed class AsyncLeagueService
    {
        public const int DefaultAiCompetitorCount = 59; // + Player = 60 companies league

        private static readonly string[] LuandaCompanyPrefixes =
        {
            "TransMutamba", "Expresso Viana", "Kilamba Shuttle", "Cacuaco Colectivos",
            "Samba Azul", "Golf-2 Transportes", "Kinaxixe Line", "Rocha Pinto Mobil",
            "Congolenses Hub", "Talatona Exec", "Maianga Frota", "Rangel Express",
            "Cazenga Rota", "Boavista Mar", "Benfica Sul", "Estalagem Pro",
            "Camama Drive", "Sambizanga Azul", "Alvalade Fleet", "Hoji-ya-Henda Mov"
        };

        private static readonly string[] LuandaCompanySuffixes = { "Lda", "S.A.", "Transportes" };

        // Realistic 59-slot weighted distribution mirroring Luanda's 6 corridors:
        // Central & Viana crowded; Eixo Sul & Turno Pós-18h less crowded.
        private static readonly LuandaCorridorId[] WeightedCorridorPattern = BuildWeightedCorridorPattern();

        private static LuandaCorridorId[] BuildWeightedCorridorPattern()
        {
            var slots = new List<LuandaCorridorId>(59);
            void Add(LuandaCorridorId id, int n)
            {
                for (int k = 0; k < n; k++) slots.Add(id);
            }

            Add(LuandaCorridorId.CircuitoCentral, 15);
            Add(LuandaCorridorId.CorredorLesteViana, 13);
            Add(LuandaCorridorId.CorredorSulClassico, 10);
            Add(LuandaCorridorId.CorredorNorte, 9);
            Add(LuandaCorridorId.EixoSulNovo, 7);
            Add(LuandaCorridorId.TurnoPos18h, 5);
            return slots.ToArray();
        }

        private sealed class RivalState
        {
            public string Id;
            public string Name;
            public LuandaCorridorId Corridor;
            public int FleetSize;
            public int AvgQuality;
            public decimal NetWorthKz;
            public double GrowthRateDaily;
        }

        private readonly List<RivalState> _rivals = new List<RivalState>();
        private readonly List<LeagueCompanyEntry> _remoteUgsEntries = new List<LeagueCompanyEntry>();

        public int TotalCompanies => 1 + _rivals.Count + _remoteUgsEntries.Count;

        public AsyncLeagueService(int competitorCount = DefaultAiCompetitorCount, int seed = 2026)
        {
            int count = Math.Max(49, Math.Min(199, competitorCount));
            var rng = new Random(seed);

            for (int i = 0; i < count; i++)
            {
                string prefix = LuandaCompanyPrefixes[i % LuandaCompanyPrefixes.Length];
                string suffix = LuandaCompanySuffixes[(i / LuandaCompanyPrefixes.Length) % LuandaCompanySuffixes.Length];
                string name = $"{prefix} {suffix}";
                if (i >= LuandaCompanyPrefixes.Length * LuandaCompanySuffixes.Length)
                {
                    name += $" #{(i % 9) + 1}";
                }

                int tierBias = rng.Next(1, 6); // 1..5
                int fleet = Math.Max(1, tierBias + (rng.Next(0, 4) == 0 ? 2 : 0));
                int avgQual = Math.Clamp(38 + tierBias * 9 + rng.Next(-8, 12), 25, 96);
                decimal netWorth = (fleet * rng.Next(8_500_000, 19_000_000)) + rng.Next(400_000, 3_500_000);

                _rivals.Add(new RivalState
                {
                    Id = $"ai_comp_{i + 1:000}",
                    Name = name,
                    Corridor = WeightedCorridorPattern[i % WeightedCorridorPattern.Length],
                    FleetSize = fleet,
                    AvgQuality = avgQual,
                    NetWorthKz = netWorth,
                    GrowthRateDaily = 0.008 + (avgQual / 100.0) * 0.014
                });
            }
        }

        public void MergeRemoteUgsLeaderboardEntries(IEnumerable<LeagueCompanyEntry> entries)
        {
            _remoteUgsEntries.Clear();
            if (entries == null) return;
            foreach (var e in entries)
            {
                if (!e.IsPlayer)
                {
                    _remoteUgsEntries.Add(e);
                }
            }
        }

        /// <summary>
        /// Evolves AI league competitors by one operational day and rotates some fleets out of over-crowded corridors.
        /// </summary>
        public void AdvanceDay(int dayNumber, in ActiveMarketShock shock)
        {
            for (int i = 0; i < _rivals.Count; i++)
            {
                RivalState r = _rivals[i];
                double shockHit = (shock.TargetCorridor.HasValue && shock.TargetCorridor.Value == r.Corridor)
                    ? shock.DemandMultiplier
                    : 1.0;

                decimal dailyProfit = Math.Round((decimal)(r.FleetSize * 46_000.0 * r.GrowthRateDaily * 8.0 * shockHit), 0);
                r.NetWorthKz = Math.Max(4_500_000m, r.NetWorthKz + dailyProfit);

                // Tactical AI migration every few days while respecting Luanda corridor weighting
                if ((dayNumber + i) % 13 == 0)
                {
                    r.Corridor = WeightedCorridorPattern[(dayNumber + i * 3) % WeightedCorridorPattern.Length];
                }
            }
        }

        /// <summary>
        /// Counts competing companies operating in each corridor for PvP finite demand calculation (Mechanic 6).
        /// </summary>
        public Dictionary<LuandaCorridorId, int> GetCorridorDistribution(LuandaCorridorId playerCorridor, int playerFleetCount)
        {
            var counts = new Dictionary<LuandaCorridorId, int>
            {
                [LuandaCorridorId.CircuitoCentral] = 0,
                [LuandaCorridorId.CorredorLesteViana] = 0,
                [LuandaCorridorId.CorredorSulClassico] = 0,
                [LuandaCorridorId.EixoSulNovo] = 0,
                [LuandaCorridorId.CorredorNorte] = 0,
                [LuandaCorridorId.TurnoPos18h] = 0
            };

            for (int i = 0; i < _rivals.Count; i++)
            {
                counts[_rivals[i].Corridor] += 1;
            }

            for (int i = 0; i < _remoteUgsEntries.Count; i++)
            {
                counts[_remoteUgsEntries[i].PrimaryCorridor] += 1;
            }

            if (playerFleetCount > 0)
            {
                counts[playerCorridor] += 1;
            }
            return counts;
        }

        /// <summary>
        /// Builds the full sorted Luanda League ranking table including player company, AI rivals, and UGS remote entries.
        /// </summary>
        public List<LeagueCompanyEntry> BuildSortedStandings(
            string playerCompanyId,
            string playerCompanyName,
            LuandaCorridorId playerCorridor,
            GarageOperationsService playerGarage,
            out LeagueCompanyEntry playerStanding)
        {
            decimal fleetAssetValue = 0m;
            int totalQual = 0;
            int fleetCount = playerGarage != null ? playerGarage.Fleet.Count : 0;

            if (playerGarage != null && fleetCount > 0)
            {
                for (int i = 0; i < fleetCount; i++)
                {
                    fleetAssetValue += playerGarage.Fleet[i].ComputeResaleValueKz();
                    totalQual += playerGarage.Fleet[i].ComputeQualityIndex();
                }
            }

            decimal playerNetWorth = (playerGarage != null ? playerGarage.CompanyBalanceKz : 0m) + fleetAssetValue;
            int playerAvgQual = fleetCount > 0 ? totalQual / fleetCount : 0;

            var combined = new List<LeagueCompanyEntry>(1 + _rivals.Count + _remoteUgsEntries.Count);
            decimal totalLeagueNetWorth = playerNetWorth;

            for (int i = 0; i < _rivals.Count; i++)
            {
                totalLeagueNetWorth += _rivals[i].NetWorthKz;
            }
            for (int i = 0; i < _remoteUgsEntries.Count; i++)
            {
                totalLeagueNetWorth += _remoteUgsEntries[i].NetWorthKz;
            }

            double safeTotal = totalLeagueNetWorth > 0m ? (double)totalLeagueNetWorth : 1.0;

            combined.Add(new LeagueCompanyEntry(
                0,
                string.IsNullOrEmpty(playerCompanyId) ? "player_company" : playerCompanyId,
                string.IsNullOrEmpty(playerCompanyName) ? "Companhia Quadradinho (Tu)" : playerCompanyName,
                isPlayer: true,
                isRemoteUgsPlayer: false,
                primaryCorridor: playerCorridor,
                fleetSize: fleetCount,
                averageQuality: playerAvgQual,
                netWorthKz: playerNetWorth,
                marketSharePercent: Math.Round(((double)playerNetWorth / safeTotal) * 100.0, 2)));

            for (int i = 0; i < _rivals.Count; i++)
            {
                RivalState r = _rivals[i];
                combined.Add(new LeagueCompanyEntry(
                    0,
                    r.Id,
                    r.Name,
                    isPlayer: false,
                    isRemoteUgsPlayer: false,
                    primaryCorridor: r.Corridor,
                    fleetSize: r.FleetSize,
                    averageQuality: r.AvgQuality,
                    netWorthKz: r.NetWorthKz,
                    marketSharePercent: Math.Round(((double)r.NetWorthKz / safeTotal) * 100.0, 2)));
            }

            for (int i = 0; i < _remoteUgsEntries.Count; i++)
            {
                LeagueCompanyEntry e = _remoteUgsEntries[i];
                combined.Add(new LeagueCompanyEntry(
                    0,
                    e.CompanyId,
                    e.CompanyName + " [UGS]",
                    isPlayer: false,
                    isRemoteUgsPlayer: true,
                    primaryCorridor: e.PrimaryCorridor,
                    fleetSize: e.FleetSize,
                    averageQuality: e.AverageQuality,
                    netWorthKz: e.NetWorthKz,
                    marketSharePercent: Math.Round(((double)e.NetWorthKz / safeTotal) * 100.0, 2)));
            }

            combined.Sort((a, b) => b.NetWorthKz.CompareTo(a.NetWorthKz));

            playerStanding = default;
            for (int i = 0; i < combined.Count; i++)
            {
                LeagueCompanyEntry item = combined[i];
                var ranked = new LeagueCompanyEntry(
                    i + 1,
                    item.CompanyId,
                    item.CompanyName,
                    item.IsPlayer,
                    item.IsRemoteUgsPlayer,
                    item.PrimaryCorridor,
                    item.FleetSize,
                    item.AverageQuality,
                    item.NetWorthKz,
                    item.MarketSharePercent);
                combined[i] = ranked;
                if (ranked.IsPlayer)
                {
                    playerStanding = ranked;
                }
            }

            return combined;
        }
    }
}
