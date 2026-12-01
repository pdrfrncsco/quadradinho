using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Quadradinho.Economy;
using Quadradinho.Networking;
using Quadradinho.Vehicles;

namespace Quadradinho.Economy.Tests
{
    public sealed class Phase3MarketAndLeagueTests
    {
        [Test]
        public void MarketEngine_DefinesAll6UniqueLuandaCorridors()
        {
            CorridorDefinition[] corridors = MarketSimulationEngine.GetAllCorridors();
            Assert.That(corridors.Length, Is.EqualTo(6));

            var ids = new HashSet<LuandaCorridorId>();
            var keys = new HashSet<string>();
            for (int i = 0; i < corridors.Length; i++)
            {
                Assert.That(ids.Add(corridors[i].Id), Is.True, $"Duplicate ID {corridors[i].Id}");
                Assert.That(keys.Add(corridors[i].Key), Is.True, $"Duplicate Key {corridors[i].Key}");
                Assert.That(corridors[i].LengthKm, Is.GreaterThan(0.0));
                Assert.That(corridors[i].IdealFleetCapacity, Is.GreaterThan(0));
            }
        }

        [Test]
        public void MarketEngine_FiniteCorridorDemand_DepressesOvercrowdedAndBoostsNightShift()
        {
            var league = new AsyncLeagueService();
            Dictionary<LuandaCorridorId, int> dist = league.GetCorridorDistribution(
                LuandaCorridorId.CircuitoCentral, playerFleetCount: 1);

            Assert.That(dist[LuandaCorridorId.CircuitoCentral], Is.GreaterThan(dist[LuandaCorridorId.TurnoPos18h]),
                "Circuito Central must attract more competing companies than Turno Pós-18h00.");

            ActiveMarketShock calm = ActiveMarketShock.CalmDay(1);
            CorridorDefinition central = MarketSimulationEngine.GetCorridor(LuandaCorridorId.CircuitoCentral);
            CorridorDefinition night = MarketSimulationEngine.GetCorridor(LuandaCorridorId.TurnoPos18h);

            double centralFactor = MarketSimulationEngine.ComputeFiniteDemandFactor(
                central, dist[LuandaCorridorId.CircuitoCentral], in calm);
            double nightFactor = MarketSimulationEngine.ComputeFiniteDemandFactor(
                night, dist[LuandaCorridorId.TurnoPos18h], in calm);

            Assert.That(nightFactor, Is.GreaterThan(centralFactor));
            Assert.That(centralFactor, Is.LessThan(central.BaseDemandMultiplier));
        }

        [Test]
        public void MarketEngine_EixoSulNovo_RequiresAcAndPenalisesMissingAc()
        {
            CorridorDefinition eixoSul = MarketSimulationEngine.GetCorridor(LuandaCorridorId.EixoSulNovo);
            Assert.That(eixoSul.RequiresAcStrictly, Is.True);

            ActiveMarketShock calm = ActiveMarketShock.CalmDay(1);
            var baseSpecWithAc = new VehicleCatalogEntry(
                "h1", "Hyundai H-1", "CRDi", 2497, VehicleTier.Tier3_Comfort,
                FuelType.Diesel, 18_500_000m, 12, 10.8, true, true, true);
            var baseSpecNoAc = new VehicleCatalogEntry(
                "urvan", "Nissan Urvan", "ZD30", 2953, VehicleTier.Tier1_Entry,
                FuelType.Diesel, 7_500_000m, 15, 13.2, false, true, false);

            var withAc = new FleetVehicleRecord("v1", baseSpecWithAc, "LD-10-01-GX", 90, 90, 90, 90);
            var noAc = new FleetVehicleRecord("v2", baseSpecNoAc, "LD-10-02-GX", 42, 40, 40, 40);

            double multWithAc = MarketSimulationEngine.ComputeCorridorOccupancyMultiplier(eixoSul, withAc, 8, in calm);
            double multNoAc = MarketSimulationEngine.ComputeCorridorOccupancyMultiplier(eixoSul, noAc, 8, in calm);

            Assert.That(multWithAc, Is.GreaterThan(multNoAc * 1.4));
        }

        [Test]
        public void MarketEngine_RollDailyMarketShock_CoversIrdpAndLuandaRadioEvents()
        {
            var seenTypes = new HashSet<MarketEventType>();
            decimal maxDiesel = 0m;
            decimal maxPetrol = 0m;

            for (int day = 1; day <= 60; day++)
            {
                ActiveMarketShock shock = MarketSimulationEngine.RollDailyMarketShock(day);
                seenTypes.Add(shock.EventType);
                Assert.That(shock.RadioHeadlinePtAo, Is.Not.Empty);
                if (shock.DieselPriceKz > maxDiesel) maxDiesel = shock.DieselPriceKz;
                if (shock.PetrolPriceKz > maxPetrol) maxPetrol = shock.PetrolPriceKz;
            }

            Assert.That(maxDiesel, Is.EqualTo(465m));
            Assert.That(maxPetrol, Is.EqualTo(340m));
            Assert.That(seenTypes, Does.Contain(MarketEventType.IrdpFuelShockDieselUp));
            Assert.That(seenTypes, Does.Contain(MarketEventType.IrdpFuelShockPetrolUp));
            Assert.That(seenTypes, Does.Contain(MarketEventType.TculBusReinforcement));
            Assert.That(seenTypes, Does.Contain(MarketEventType.YangoComfortCampaign));
            Assert.That(seenTypes, Does.Contain(MarketEventType.EpalRoadworksDeolinda));
            Assert.That(seenTypes, Does.Contain(MarketEventType.HeavyLuandaRain));
        }

        [Test]
        public void MarketEngine_ShortRoutingAndClosureLevel_AdjustCashWearAndReputation()
        {
            CorridorDefinition sul = MarketSimulationEngine.GetCorridor(LuandaCorridorId.CorredorSulClassico);
            ActiveMarketShock calm = ActiveMarketShock.CalmDay(3);
            var garage = new GarageOperationsService(18_500_000m);
            var entry = new VehicleCatalogEntry(
                "hiace", "Hiace 2KD", "2KD", 2494, VehicleTier.Tier2_Standard,
                FuelType.Diesel, 13_500_000m, 15, 11.5, false, true, false);
            FleetVehicleRecord v = garage.GrantStarterVehicle(entry, "LD-33-11-GX");

            MarketSimulationEngine.EvaluateTacticalClosureModifiers(
                sul, v, ClosureLevel.Aggressive, ShortRoutePolicy.ToleratedShortening, in calm, 7,
                out decimal bonusKz, out _, out int repDelta, out double wearFactor, out _);

            Assert.That(bonusKz, Is.EqualTo(9_500m));
            Assert.That(repDelta, Is.LessThan(0));
            Assert.That(wearFactor, Is.GreaterThan(sul.RoadWearFactor * 1.2));
            Assert.That(MarketSimulationEngine.GetPatraoTargetForLevel(ClosureLevel.Conservative), Is.EqualTo(42_000m));
            Assert.That(MarketSimulationEngine.GetPatraoTargetForLevel(ClosureLevel.Standard), Is.EqualTo(50_000m));
            Assert.That(MarketSimulationEngine.GetPatraoTargetForLevel(ClosureLevel.Aggressive), Is.EqualTo(60_000m));
        }

        [Test]
        public void AsyncLeagueService_Builds60RankedCompaniesWithConsistentMarketShare()
        {
            var garage = new GarageOperationsService(18_500_000m);
            var entry = new VehicleCatalogEntry(
                "hiace", "Hiace 2KD", "2KD", 2494, VehicleTier.Tier2_Standard,
                FuelType.Diesel, 13_500_000m, 15, 11.5, false, true, false);
            garage.GrantStarterVehicle(entry, "LD-40-01-GX");

            var league = new AsyncLeagueService();
            List<LeagueCompanyEntry> standings = league.BuildSortedStandings(
                "player_1", "Minha Empresa", LuandaCorridorId.CircuitoCentral, garage, out LeagueCompanyEntry player);

            Assert.That(standings.Count, Is.EqualTo(60));
            Assert.That(player.IsPlayer, Is.True);
            Assert.That(player.Rank, Is.InRange(1, 60));

            double totalShare = 0.0;
            for (int i = 0; i < standings.Count; i++)
            {
                Assert.That(standings[i].Rank, Is.EqualTo(i + 1));
                totalShare += standings[i].MarketSharePercent;
                if (i > 0)
                {
                    Assert.That(standings[i - 1].NetWorthKz, Is.GreaterThanOrEqualTo(standings[i].NetWorthKz));
                }
            }

            Assert.That(totalShare, Is.InRange(99.0, 101.0));
        }

        [Test]
        public void Gateways_LocalAndUgsFallbackParity_SubmitClosureAndSyncLeagueSynchronously()
        {
            var local = new LocalAuthoritativeGateway();
            var ugsFallback = new UgsCloudEconomyGateway();

            GarageOperationsService g1 = CreateSampleGarage();
            GarageOperationsService g2 = CreateSampleGarage();
            var l1 = new AsyncLeagueService();
            var l2 = new AsyncLeagueService();

            Task<BackendGatewayResult<bool>> auth1 = local.EnsureAuthenticatedAsync();
            Task<BackendGatewayResult<bool>> auth2 = ugsFallback.EnsureAuthenticatedAsync();
            Assert.That(auth1.Result.Success, Is.True);
            Assert.That(auth2.Result.Success, Is.True);

            ActiveMarketShock shock = ActiveMarketShock.CalmDay(1);
            DailyClosureResult roadTelemetry = DailyClosureService.ComputeReferenceDayClosure(
                FuelType.Diesel, 11.5, default, default);

            var sub1 = new DayClosureSubmission(
                g1.Fleet[0].InstanceId, LuandaCorridorId.TurnoPos18h, ClosureLevel.Aggressive, ShortRoutePolicy.FullRoute, roadTelemetry, 180.0);
            var sub2 = new DayClosureSubmission(
                g2.Fleet[0].InstanceId, LuandaCorridorId.TurnoPos18h, ClosureLevel.Aggressive, ShortRoutePolicy.FullRoute, roadTelemetry, 180.0);

            Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> o1 = local.SubmitDayClosureAsync(g1, l1, shock, sub1);
            Task<BackendGatewayResult<AuthoritativeDayClosureOutcome>> o2 = ugsFallback.SubmitDayClosureAsync(g2, l2, shock, sub2);

            Assert.That(o1.IsCompletedSuccessfully && o2.IsCompletedSuccessfully, Is.True);
            Assert.That(o2.Result.Payload.NewCompanyBalanceKz, Is.EqualTo(o1.Result.Payload.NewCompanyBalanceKz));
            Assert.That(o2.Result.Payload.PlayerLeagueRank, Is.EqualTo(o1.Result.Payload.PlayerLeagueRank));
            Assert.That(o2.Result.Payload.NewDayNumber, Is.EqualTo(2));
        }

        private static GarageOperationsService CreateSampleGarage()
        {
            var garage = new GarageOperationsService(18_500_000m);
            var entry = new VehicleCatalogEntry(
                "hiace", "Hiace 2KD", "2KD", 2494, VehicleTier.Tier2_Standard,
                FuelType.Diesel, 13_500_000m, 15, 11.5, false, true, false);
            garage.GrantStarterVehicle(entry, "LD-77-01-GX");
            return garage;
        }
    }
}
