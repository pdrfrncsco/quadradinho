using System;

namespace Quadradinho.Economy
{
    /// <summary>
    /// Snapshot of a vehicle at a bus stop, used by <see cref="PassengerBoardingResolver"/>.
    /// </summary>
    public readonly struct VehicleAtStop
    {
        /// <summary>Unique identifier of the vehicle (matches VehicleSpecSO.vehicleId at runtime).</summary>
        public readonly string VehicleId;

        /// <summary>Company identifier (player or AI rival).</summary>
        public readonly string CompanyId;

        /// <summary>Current quality index (0–100).</summary>
        public readonly int QualityIndex;

        /// <summary>Whether AC is currently functional and running.</summary>
        public readonly bool HasFunctionalAC;

        /// <summary>Current available seats (capacity − already boarded).</summary>
        public readonly int AvailableSeats;

        /// <summary>Total passenger capacity of the vehicle (default 15 if omitted).</summary>
        public readonly int TotalSeats;

        /// <summary>Fare being charged (normally 300 Kz; premium routes may charge more).</summary>
        public readonly decimal FareKz;

        /// <summary>Vehicle tier for profile-specific weighting.</summary>
        public readonly VehicleTier Tier;

        /// <summary>True if the crew paid a lotador/placa commission at this stop for faster loading.</summary>
        public readonly bool HasLotadorBoost;

        public VehicleAtStop(
            string vehicleId,
            string companyId,
            int qualityIndex,
            bool hasFunctionalAC,
            int availableSeats,
            decimal fareKz,
            VehicleTier tier,
            int totalSeats = 15,
            bool hasLotadorBoost = false)
        {
            VehicleId = vehicleId ?? string.Empty;
            CompanyId = companyId ?? string.Empty;
            QualityIndex = qualityIndex < 0 ? 0 : qualityIndex > 100 ? 100 : qualityIndex;
            HasFunctionalAC = hasFunctionalAC;
            AvailableSeats = availableSeats < 0 ? 0 : availableSeats;
            TotalSeats = totalSeats > 0 ? totalSeats : 15;
            FareKz = fareKz < 0m ? 0m : fareKz;
            Tier = tier;
            HasLotadorBoost = hasLotadorBoost;
        }
    }

    /// <summary>
    /// Result of passenger boarding resolution at a stop.
    /// </summary>
    public readonly struct BoardingAssignment
    {
        /// <summary>Index into the original vehicles array.</summary>
        public readonly int VehicleIndex;

        /// <summary>Number of passengers assigned to board this vehicle.</summary>
        public readonly int PassengersAssigned;

        public BoardingAssignment(int vehicleIndex, int passengersAssigned)
        {
            VehicleIndex = vehicleIndex;
            PassengersAssigned = passengersAssigned;
        }
    }

    /// <summary>
    /// Resolves which passengers board which vehicle when multiple collective taxis
    /// arrive at the same stop simultaneously (PvP competitive mechanic).
    ///
    /// Algorithm:
    ///   1. Each waiting passenger has a <see cref="PassengerProfile"/>.
    ///   2. Each profile weights quality, AC, and fare differently.
    ///   3. Passengers board in priority order (highest score first) until all seats are filled.
    ///
    /// Profile weights (sum = 1.0 each):
    ///   HeatSensitive: Quality 0.30, AC 0.50, Fare 0.05, Speed 0.15
    ///   Rush:          Quality 0.10, AC 0.05, Fare 0.10, Speed 0.75
    ///   Budget:        Quality 0.15, AC 0.10, Fare 0.60, Speed 0.15
    ///
    /// "Speed" = how full the vehicle already is (fuller → departs sooner).
    ///
    /// Pure C# for Cloud Code portability.
    /// </summary>
    public static class PassengerBoardingResolver
    {
        /// <summary>
        /// Default Luanda passenger profile distribution:
        /// ~40% HeatSensitive, ~35% Rush, ~25% Budget.
        /// </summary>
        public const double DefaultHeatSensitiveFraction = 0.40;
        public const double DefaultRushFraction = 0.35;
        public const double DefaultBudgetFraction = 0.25;

        /// <summary>
        /// Resolves boarding for a batch of waiting passengers across competing vehicles at a stop.
        /// Returns an assignment array parallel to <paramref name="vehicles"/>.
        /// </summary>
        /// <param name="vehicles">Vehicles currently at the stop with available seats.</param>
        /// <param name="waitingPassengers">Total passengers waiting at the stop.</param>
        /// <param name="heatSensitiveFraction">Fraction of passengers with HeatSensitive profile (0–1).</param>
        /// <param name="rushFraction">Fraction with Rush profile (0–1).</param>
        /// <param name="budgetFraction">Fraction with Budget profile (0–1).</param>
        /// <returns>Boarding assignments for each vehicle.</returns>
        public static BoardingAssignment[] Resolve(
            VehicleAtStop[] vehicles,
            int waitingPassengers,
            double heatSensitiveFraction,
            double rushFraction,
            double budgetFraction)
        {
            if (vehicles == null || vehicles.Length == 0 || waitingPassengers <= 0)
            {
                return vehicles == null
                    ? Array.Empty<BoardingAssignment>()
                    : CreateEmptyAssignments(vehicles.Length);
            }

            // Normalise profile fractions
            double totalFraction = heatSensitiveFraction + rushFraction + budgetFraction;
            if (totalFraction <= 0.0) totalFraction = 1.0;
            double normHeat = heatSensitiveFraction / totalFraction;
            double normRush = rushFraction / totalFraction;
            double normBudget = budgetFraction / totalFraction;

            // Split waiting passengers into profile groups without leaking into zero-fraction profiles
            int heatCount = (int)Math.Round(waitingPassengers * normHeat, MidpointRounding.AwayFromZero);
            int rushCount = (int)Math.Round(waitingPassengers * normRush, MidpointRounding.AwayFromZero);
            if (heatCount + rushCount > waitingPassengers)
            {
                if (normRush >= normHeat && rushCount > 0) rushCount = waitingPassengers - heatCount;
                else heatCount = waitingPassengers - rushCount;
            }
            int budgetCount = waitingPassengers - heatCount - rushCount;
            if (normBudget <= 0.0 && budgetCount > 0)
            {
                if (normHeat >= normRush && normHeat > 0.0) heatCount += budgetCount;
                else if (normRush > 0.0) rushCount += budgetCount;
                budgetCount = 0;
            }

            // Track remaining seats per vehicle
            int[] remainingSeats = new int[vehicles.Length];
            int[] assigned = new int[vehicles.Length];
            for (int i = 0; i < vehicles.Length; i++)
            {
                remainingSeats[i] = vehicles[i].AvailableSeats;
            }

            // Process each profile group: score all vehicles, assign passengers in priority order
            AssignProfileGroup(vehicles, remainingSeats, assigned, heatCount, PassengerProfile.HeatSensitive);
            AssignProfileGroup(vehicles, remainingSeats, assigned, rushCount, PassengerProfile.Rush);
            AssignProfileGroup(vehicles, remainingSeats, assigned, budgetCount, PassengerProfile.Budget);

            var results = new BoardingAssignment[vehicles.Length];
            for (int i = 0; i < vehicles.Length; i++)
            {
                results[i] = new BoardingAssignment(i, assigned[i]);
            }
            return results;
        }

        /// <summary>
        /// Convenience overload using default Luanda passenger profile distribution.
        /// </summary>
        public static BoardingAssignment[] Resolve(VehicleAtStop[] vehicles, int waitingPassengers)
        {
            return Resolve(vehicles, waitingPassengers,
                DefaultHeatSensitiveFraction, DefaultRushFraction, DefaultBudgetFraction);
        }

        /// <summary>
        /// Scores a vehicle for a given passenger profile. Higher = more attractive.
        /// </summary>
        public static double ScoreVehicle(in VehicleAtStop vehicle, PassengerProfile profile, int? currentAvailableSeats = null)
        {
            double qualityNorm = vehicle.QualityIndex / 100.0;
            double acScore = vehicle.HasFunctionalAC ? 1.0 : 0.0;

            // Fare score: lower fare = higher score. Normalised around 300 Kz reference.
            double fareScore = vehicle.FareKz > 0m
                ? Math.Max(0.0, 1.0 - (double)(vehicle.FareKz - 300m) / 300.0)
                : 1.0;
            fareScore = fareScore < 0.0 ? 0.0 : fareScore > 1.0 ? 1.0 : fareScore;

            // Speed score: fewer available seats = vehicle is fuller = departs sooner
            double capacity = vehicle.TotalSeats > 0 ? vehicle.TotalSeats : 15.0;
            int seatsOpen = currentAvailableSeats ?? vehicle.AvailableSeats;
            double speedScore = 1.0 - (seatsOpen / capacity);
            speedScore = speedScore < 0.0 ? 0.0 : speedScore > 1.0 ? 1.0 : speedScore;

            double lotadorBonus = vehicle.HasLotadorBoost
                ? (profile == PassengerProfile.Rush ? 0.12 : 0.08)
                : 0.0;

            switch (profile)
            {
                case PassengerProfile.HeatSensitive:
                    return qualityNorm * 0.30 + acScore * 0.50 + fareScore * 0.05 + speedScore * 0.15 + lotadorBonus;

                case PassengerProfile.Rush:
                    return qualityNorm * 0.10 + acScore * 0.05 + fareScore * 0.10 + speedScore * 0.75 + lotadorBonus;

                case PassengerProfile.Budget:
                    return qualityNorm * 0.15 + acScore * 0.10 + fareScore * 0.60 + speedScore * 0.15 + lotadorBonus;

                default:
                    return qualityNorm * 0.25 + acScore * 0.25 + fareScore * 0.25 + speedScore * 0.25 + lotadorBonus;
            }
        }

        private static void AssignProfileGroup(
            VehicleAtStop[] vehicles,
            int[] remainingSeats,
            int[] assigned,
            int passengersToAssign,
            PassengerProfile profile)
        {
            if (passengersToAssign <= 0) return;

            // Score and sort vehicle indices by attractiveness (descending)
            int len = vehicles.Length;
            double[] scores = new double[len];
            int[] sortedIndices = new int[len];

            for (int i = 0; i < len; i++)
            {
                scores[i] = remainingSeats[i] > 0
                    ? ScoreVehicle(in vehicles[i], profile, remainingSeats[i])
                    : -1.0;
                sortedIndices[i] = i;
            }

            // Simple insertion sort (small N, typically 2–5 vehicles at a stop)
            for (int i = 1; i < len; i++)
            {
                int key = sortedIndices[i];
                double keyScore = scores[key];
                int j = i - 1;
                while (j >= 0 && scores[sortedIndices[j]] < keyScore)
                {
                    sortedIndices[j + 1] = sortedIndices[j];
                    j--;
                }
                sortedIndices[j + 1] = key;
            }

            // Assign passengers to highest-scored vehicles first
            int remaining = passengersToAssign;
            for (int s = 0; s < len && remaining > 0; s++)
            {
                int vi = sortedIndices[s];
                int canTake = Math.Min(remaining, remainingSeats[vi]);
                if (canTake > 0)
                {
                    assigned[vi] += canTake;
                    remainingSeats[vi] -= canTake;
                    remaining -= canTake;
                }
            }
        }

        private static BoardingAssignment[] CreateEmptyAssignments(int count)
        {
            var results = new BoardingAssignment[count];
            for (int i = 0; i < count; i++)
            {
                results[i] = new BoardingAssignment(i, 0);
            }
            return results;
        }
    }
}
