using System;
using UnityEngine;
using Quadradinho.Economy;

namespace Quadradinho.World
{
    /// <summary>
    /// Catalog referencing all 6 Luanda corridors.
    /// Asset lives at Assets/_Project/Data/Corridors/CorridorCatalog.asset.
    /// </summary>
    [CreateAssetMenu(fileName = "CorridorCatalog", menuName = "Quadradinho/World/Corridor Catalog")]
    public sealed class CorridorCatalogSO : ScriptableObject
    {
        public RouteCorridorSO[] corridors = Array.Empty<RouteCorridorSO>();

        public RouteCorridorSO FindById(LuandaCorridorId id)
        {
            if (corridors == null) return null;
            for (int i = 0; i < corridors.Length; i++)
            {
                if (corridors[i] != null && corridors[i].corridorId == id)
                {
                    return corridors[i];
                }
            }
            return corridors.Length > 0 ? corridors[0] : null;
        }
    }
}
