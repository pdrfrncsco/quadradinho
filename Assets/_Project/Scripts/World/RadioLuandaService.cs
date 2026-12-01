using UnityEngine;
using Quadradinho.Economy;
using Quadradinho.Vehicles;

namespace Quadradinho.World
{
    /// <summary>
    /// Broadcasts Luanda In-Game Radio operational bulletins (EPAL roadworks, IRDP fuel price adjustments,
    /// TCUL/Yango rival surges, weather alerts) from <see cref="CompanyFleetSession.CurrentMarketShock"/>.
    /// </summary>
    public sealed class RadioLuandaService : MonoBehaviour
    {
        public string ActiveBulletinPtAo => CompanyFleetSession.CurrentMarketShock.RadioHeadlinePtAo;

        public void SyncBulletin(out ActiveMarketShock shock)
        {
            shock = CompanyFleetSession.CurrentMarketShock;
        }
    }
}
