using System;
using UnityEngine;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Catalog of available AI drivers and conductors for hiring in the Garage scene.
    /// Asset lives at Assets/_Project/Data/Crew/CrewCatalog.asset.
    /// </summary>
    [CreateAssetMenu(fileName = "CrewCatalog", menuName = "Quadradinho/Crew/Crew Catalog")]
    public sealed class CrewCatalogSO : ScriptableObject
    {
        public CrewMemberSO[] candidates = Array.Empty<CrewMemberSO>();
    }
}
