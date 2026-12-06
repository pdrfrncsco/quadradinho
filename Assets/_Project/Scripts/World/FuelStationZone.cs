using System;
using System.Collections.Generic;
using UnityEngine;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Functional refueling trigger zone beneath a Luanda fuel station canopy.
    /// Detects when the player's Toyota Hiace H200 slows down (&lt;= 5 km/h) inside the bay
    /// and notifies the HUD with brand details and active 2026 IRDP prices.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class FuelStationZone : MonoBehaviour
    {
        public static readonly List<FuelStationZone> ActiveStations = new List<FuelStationZone>(32);

        [SerializeField]
        private string stationName = "Sonangol — Posto de Abastecimento";

        [SerializeField]
        private string brandName = "Sonangol";

        [SerializeField, Min(1f)]
        private float refuelSpeedThresholdKmh = 5.0f;

        private HiaceWheelController _playerWheel;
        private bool _playerInside;
        private bool _lastReadyState;

        public string StationName => stationName;
        public string BrandName => brandName;
        public float RefuelSpeedThresholdKmh => refuelSpeedThresholdKmh;
        public bool IsPlayerInside => _playerInside;
        public bool IsPlayerReadyToRefuel
        {
            get
            {
                if (!_playerInside) return false;
                float speedKmh = _playerWheel != null ? _playerWheel.SpeedKmh : 0f;
                return speedKmh <= refuelSpeedThresholdKmh;
            }
        }

        public static event Action<FuelStationZone, bool> OnPlayerFuelZoneChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ActiveStations.Clear();
            OnPlayerFuelZoneChanged = null;
        }

        public void Configure(string displayName, string brand, float maxSpeedKmh = 5.0f)
        {
            stationName = string.IsNullOrWhiteSpace(displayName) ? "Posto de Abastecimento" : displayName.Trim();
            brandName = string.IsNullOrWhiteSpace(brand) ? "Sonangol" : brand.Trim();
            refuelSpeedThresholdKmh = Mathf.Max(1f, maxSpeedKmh);

            var box = GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
            }
        }

        private void Awake()
        {
            var box = GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
            }
        }

        private void OnEnable()
        {
            if (!ActiveStations.Contains(this))
            {
                ActiveStations.Add(this);
            }
        }

        private void OnDisable()
        {
            ActiveStations.Remove(this);
            if (_playerInside)
            {
                _playerInside = false;
                _lastReadyState = false;
                _playerWheel = null;
                OnPlayerFuelZoneChanged?.Invoke(this, false);
            }
        }

        private void Update()
        {
            if (!_playerInside) return;
            bool ready = IsPlayerReadyToRefuel;
            if (ready != _lastReadyState)
            {
                _lastReadyState = ready;
                OnPlayerFuelZoneChanged?.Invoke(this, ready);
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!TryResolvePlayerVehicle(other, out HiaceWheelController wheel))
            {
                return;
            }

            _playerWheel = wheel;
            _playerInside = true;
            _lastReadyState = IsPlayerReadyToRefuel;
            OnPlayerFuelZoneChanged?.Invoke(this, _lastReadyState);
        }

        private void OnTriggerExit(Collider other)
        {
            if (!_playerInside || !TryResolvePlayerVehicle(other, out _))
            {
                return;
            }

            _playerInside = false;
            _lastReadyState = false;
            _playerWheel = null;
            OnPlayerFuelZoneChanged?.Invoke(this, false);
        }

        public string BuildHudNoticeMessage()
        {
            return $"{stationName} ({brandName}) • " +
                   $"{LuandaEconomyConstants.DieselPricePerLiterKz:0} Kz/L Diesel • " +
                   $"{LuandaEconomyConstants.PetrolPricePerLiterKz:0} Kz/L Gasolina — Prima Abastecer [R]";
        }

        private static bool TryResolvePlayerVehicle(Collider other, out HiaceWheelController wheel)
        {
            wheel = null;
            if (other == null) return false;

            wheel = other.GetComponentInParent<HiaceWheelController>();
            if (wheel != null)
            {
                var ai = wheel.GetComponent<AIDriverController>();
                return ai == null || !ai.IsAiEnabled;
            }

            var quality = other.GetComponentInParent<VehicleQualityComponent>();
            if (quality != null && string.Equals(quality.CompanyId, "player_company", StringComparison.Ordinal))
            {
                var ai = quality.GetComponent<AIDriverController>();
                return ai == null || !ai.IsAiEnabled;
            }

            return false;
        }
    }
}
