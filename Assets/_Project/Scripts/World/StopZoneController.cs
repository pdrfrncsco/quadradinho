using System;
using System.Collections.Generic;
using UnityEngine;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Stop/Terminal trigger zone on a Luanda corridor.
    /// Coordinates passenger disembarking and competitive <see cref="PassengerBoardingResolver"/> boarding
    /// whenever one or more collective taxis (player + local AI rivals) halt inside the bay.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class StopZoneController : MonoBehaviour
    {
        [SerializeField]
        private BusStopSO stopSpec;

        [SerializeField]
        private PassengerSpawner spawner;

        [SerializeField, Min(1f)]
        private float stopSpeedThresholdKmh = 6.5f;

        [SerializeField, Min(0.1f)]
        private float dwellBeforeBoardingSeconds = 0.45f;

        [SerializeField, Min(1f)]
        private float reboardCooldownSeconds = 8f;

        private sealed class OccupantState
        {
            public VehicleQualityComponent Quality;
            public HiaceWheelController Wheel;
            public HiaceFuelSystem Fuel;
            public AIConductorBehavior Conductor;
            public AIDriverController AiDriver;
            public float StoppedDuration;
            public bool ProcessedThisStop;
            public float NextEligibleTime;
        }

        private readonly List<OccupantState> _occupants = new List<OccupantState>();
        private string _displayNameOverride;
        private decimal _fareOverrideKz = LuandaEconomyConstants.FarePerPassengerKz;

        public BusStopSO StopSpec => stopSpec;
        public PassengerSpawner Spawner => spawner;
        public int WaitingCount => spawner != null ? spawner.WaitingCount : 0;
        public bool IsPlayerInside
        {
            get
            {
                for (int i = 0; i < _occupants.Count; i++)
                {
                    if (_occupants[i].Quality != null &&
                        _occupants[i].Quality.CompanyId == "player_company" &&
                        (_occupants[i].AiDriver == null || !_occupants[i].AiDriver.IsAiEnabled))
                    {
                        return true;
                    }
                }
                return false;
            }
        }
        public string ActiveStopDisplayName => !string.IsNullOrEmpty(_displayNameOverride)
            ? _displayNameOverride
            : (stopSpec != null ? stopSpec.displayName : "Paragem");

        public event Action<string, int, int> OnPlayerBoardingResolved;

        /// <summary>
        /// Allows the player to manually open/close the sliding door inside this stop bay,
        /// triggering immediate boarding/alighting when opened while stationary.
        /// </summary>
        public bool TryManualToggleDoor(AIConductorBehavior playerConductor)
        {
            if (playerConductor == null || !IsPlayerInside)
            {
                return false;
            }

            for (int i = 0; i < _occupants.Count; i++)
            {
                OccupantState occ = _occupants[i];
                if (occ.Conductor != playerConductor) continue;

                float speed = occ.Wheel != null ? occ.Wheel.SpeedKmh : 0f;
                if (speed > stopSpeedThresholdKmh)
                {
                    return false;
                }

                if (playerConductor.IsDoorOpen)
                {
                    playerConductor.CloseSlidingDoor();
                    return true;
                }

                occ.ProcessedThisStop = false;
                occ.NextEligibleTime = Time.time - 0.1f;
                ResolveStopExchange();
                return true;
            }

            return false;
        }

        public void SetCorridorOverrides(string displayName, decimal fareKz)
        {
            _displayNameOverride = displayName;
            _fareOverrideKz = fareKz > 0m ? fareKz : LuandaEconomyConstants.FarePerPassengerKz;
        }

        private void Awake()
        {
            var col = GetComponent<BoxCollider>();
            col.isTrigger = true;
            if (spawner == null)
            {
                spawner = GetComponentInChildren<PassengerSpawner>();
            }
        }

        public void Configure(BusStopSO spec, PassengerSpawner queueSpawner)
        {
            stopSpec = spec;
            spawner = queueSpawner;
            var col = GetComponent<BoxCollider>();
            if (col != null)
            {
                col.isTrigger = true;
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            var quality = other.GetComponentInParent<VehicleQualityComponent>();
            if (quality == null)
            {
                return;
            }

            for (int i = 0; i < _occupants.Count; i++)
            {
                if (_occupants[i].Quality == quality)
                {
                    return;
                }
            }

            _occupants.Add(new OccupantState
            {
                Quality = quality,
                Wheel = quality.GetComponent<HiaceWheelController>(),
                Fuel = quality.GetComponent<HiaceFuelSystem>(),
                Conductor = quality.GetComponent<AIConductorBehavior>(),
                AiDriver = quality.GetComponent<AIDriverController>(),
                StoppedDuration = 0f,
                ProcessedThisStop = false,
                NextEligibleTime = Time.time - 1f
            });
        }

        private void OnTriggerExit(Collider other)
        {
            var quality = other.GetComponentInParent<VehicleQualityComponent>();
            if (quality == null)
            {
                return;
            }

            for (int i = _occupants.Count - 1; i >= 0; i--)
            {
                if (_occupants[i].Quality == quality)
                {
                    _occupants[i].Conductor?.CloseSlidingDoor();
                    _occupants.RemoveAt(i);
                }
            }
        }

        private void Update()
        {
            if (_occupants.Count == 0 || stopSpec == null)
            {
                return;
            }

            bool anyReadyToBoard = false;

            for (int i = _occupants.Count - 1; i >= 0; i--)
            {
                OccupantState occ = _occupants[i];
                if (occ.Quality == null)
                {
                    _occupants.RemoveAt(i);
                    continue;
                }

                float speed = occ.Wheel != null ? occ.Wheel.SpeedKmh : 0f;
                if (speed <= stopSpeedThresholdKmh)
                {
                    occ.StoppedDuration += Time.deltaTime;
                    if (!occ.ProcessedThisStop && occ.StoppedDuration >= dwellBeforeBoardingSeconds && Time.time >= occ.NextEligibleTime)
                    {
                        anyReadyToBoard = true;
                    }
                }
                else
                {
                    occ.StoppedDuration = 0f;
                    if (occ.ProcessedThisStop)
                    {
                        occ.Conductor?.CloseSlidingDoor();
                    }
                }
            }

            if (anyReadyToBoard)
            {
                ResolveStopExchange();
            }
        }

        /// <summary>
        /// Resolves disembarking and competitive <see cref="PassengerBoardingResolver"/> boarding
        /// across all stationary vehicles currently at this stop.
        /// </summary>
        public void ResolveStopExchange()
        {
            if (stopSpec == null)
            {
                return;
            }

            var eligible = new List<OccupantState>();

            for (int i = 0; i < _occupants.Count; i++)
            {
                OccupantState occ = _occupants[i];
                if (occ.ProcessedThisStop || Time.time < occ.NextEligibleTime)
                {
                    continue;
                }

                float speed = occ.Wheel != null ? occ.Wheel.SpeedKmh : 0f;
                if (speed > stopSpeedThresholdKmh)
                {
                    continue;
                }

                // 1. Open door and alight passengers wanting this stop before calculating open seats
                occ.Conductor?.OpenSlidingDoor(ActiveStopDisplayName);

                if (occ.Fuel != null && occ.Fuel.PassengerCount > 0)
                {
                    int dropCount = stopSpec.typicalAlightFraction >= 0.99f
                        ? occ.Fuel.PassengerCount
                        : Mathf.RoundToInt(occ.Fuel.PassengerCount * stopSpec.typicalAlightFraction);

                    if (dropCount > 0)
                    {
                        occ.Conductor?.DisembarkPassengers(dropCount, countsAsCompletedTrip: stopSpec.isMajorTerminal || dropCount >= 3);
                    }
                }

                eligible.Add(occ);
            }

            if (eligible.Count == 0)
            {
                return;
            }

            int waiting = spawner != null ? spawner.WaitingCount : 0;
            if (waiting > 0)
            {
                var snapshots = new VehicleAtStop[eligible.Count];
                for (int i = 0; i < eligible.Count; i++)
                {
                    snapshots[i] = eligible[i].Quality.ToVehicleAtStop();
                }

                BoardingAssignment[] assignments = PassengerBoardingResolver.Resolve(
                    snapshots,
                    waiting,
                    stopSpec.heatSensitiveShare,
                    stopSpec.rushShare,
                    stopSpec.budgetShare);

                int totalTaken = 0;
                for (int i = 0; i < assignments.Length; i++)
                {
                    int vIdx = assignments[i].VehicleIndex;
                    int want = assignments[i].PassengersAssigned;
                    if (vIdx < 0 || vIdx >= eligible.Count) continue;

                    OccupantState occ = eligible[vIdx];
                    int actualBoarded = 0;
                    if (want > 0)
                    {
                        if (occ.Conductor != null)
                        {
                            actualBoarded = occ.Conductor.BoardPassengers(
                                want,
                                _fareOverrideKz,
                                occ.Quality.HasLotadorBoost);
                        }
                        else if (occ.Fuel != null)
                        {
                            occ.Fuel.SetPassengerCount(occ.Fuel.PassengerCount + want);
                            actualBoarded = want;
                        }
                    }

                    totalTaken += actualBoarded;

                    if (occ.AiDriver != null && occ.AiDriver.IsAiEnabled)
                    {
                        occ.AiDriver.PauseAtStop(3.2f);
                    }
                    else if (occ.Quality.CompanyId == "player_company")
                    {
                        OnPlayerBoardingResolved?.Invoke(ActiveStopDisplayName, actualBoarded, occ.Quality.QualityIndex);
                    }
                }

                if (spawner != null && totalTaken > 0)
                {
                    spawner.ConsumePassengers(totalTaken);
                }
            }
            else
            {
                for (int i = 0; i < eligible.Count; i++)
                {
                    if (eligible[i].AiDriver != null && eligible[i].AiDriver.IsAiEnabled)
                    {
                        eligible[i].AiDriver.PauseAtStop(1.6f);
                    }
                }
            }

            for (int i = 0; i < eligible.Count; i++)
            {
                eligible[i].ProcessedThisStop = true;
                eligible[i].NextEligibleTime = Time.time + reboardCooldownSeconds;
            }
        }
    }
}
