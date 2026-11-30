using System;
using UnityEngine;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Authoritative catalog listing all purchasable collective taxi models (Tiers 1–4).
    /// Asset lives at Assets/_Project/Data/Vehicles/VehicleCatalog.asset.
    /// </summary>
    [CreateAssetMenu(fileName = "VehicleCatalog", menuName = "Quadradinho/Vehicles/Vehicle Catalog")]
    public sealed class VehicleCatalogSO : ScriptableObject
    {
        public VehicleSpecSO[] vehicles = Array.Empty<VehicleSpecSO>();

        public VehicleSpecSO FindById(string vehicleId)
        {
            if (string.IsNullOrEmpty(vehicleId) || vehicles == null)
            {
                return null;
            }

            for (int i = 0; i < vehicles.Length; i++)
            {
                if (vehicles[i] != null && vehicles[i].vehicleId == vehicleId)
                {
                    return vehicles[i];
                }
            }
            return null;
        }
    }
}
