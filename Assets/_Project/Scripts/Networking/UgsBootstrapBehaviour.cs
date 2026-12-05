using System.Threading.Tasks;
using Quadradinho.Economy;
using Quadradinho.Vehicles;
using UnityEngine;

namespace Quadradinho.Networking
{
    /// <summary>
    /// Attaches in Garage and Road scenes to wire <see cref="UgsCloudEconomyGateway"/> onto
    /// <see cref="CompanyFleetSession"/> and perform non-blocking UGS authentication + shock sync.
    /// </summary>
    public sealed class UgsBootstrapBehaviour : MonoBehaviour
    {
        [SerializeField]
        private string leaderboardId = UgsCloudEconomyGateway.DefaultLeaderboardId;

        [SerializeField]
        private string cloudModuleName = UgsCloudEconomyGateway.DefaultCloudModuleName;

        [SerializeField]
        private string cloudSaveKey = UgsCloudEconomyGateway.DefaultCloudSaveKey;

        [SerializeField]
        [Tooltip("Activar após publicar QuadradinhoCloud.ccmr na janela Services > Deployment.")]
        private bool cloudCodeModuleDeployed = false;

        private UgsCloudEconomyGateway _gateway;

        private void Awake()
        {
            if (!(CompanyFleetSession.Backend is UgsCloudEconomyGateway existing))
            {
                _gateway = new UgsCloudEconomyGateway(
                    leaderboardId,
                    cloudModuleName,
                    cloudSaveKey,
                    cloudCodeModuleDeployed);
                CompanyFleetSession.RegisterBackendGateway(_gateway);
            }
            else
            {
                _gateway = existing;
                _gateway.CloudCodeModuleRpcEnabled = cloudCodeModuleDeployed;
            }
        }

        private void Start()
        {
            _ = WarmUpAsync();
        }

        private async Task WarmUpAsync()
        {
            if (_gateway == null || !Application.isPlaying) return;

            await _gateway.EnsureAuthenticatedAsync();
            if (!Application.isPlaying || this == null) return;

            if (_gateway.CloudCodeModuleRpcEnabled)
            {
                BackendGatewayResult<decimal> cloudState = await _gateway.SyncProtectedCompanyStateAsync();
                if (!Application.isPlaying || this == null) return;

                if (cloudState.Success && cloudState.ServedByCloud && cloudState.Payload > 0m)
                {
                    CompanyFleetSession.SyncAuthoritativeBalanceFromCloud(
                        cloudState.Payload,
                        CompanyFleetSession.Garage.CurrentDayNumber);
                }
            }

            BackendGatewayResult<ActiveMarketShock> shockResult =
                await _gateway.FetchMarketShockAsync(CompanyFleetSession.Garage.CurrentDayNumber);
            if (!Application.isPlaying || this == null) return;

            if (shockResult.Success)
            {
                CompanyFleetSession.ApplyMarketShock(shockResult.Payload);
            }

            await _gateway.SyncLeaderboardAsync(
                CompanyFleetSession.Garage,
                CompanyFleetSession.League,
                CompanyFleetSession.SelectedCorridor,
                CompanyFleetSession.DefaultCompanyName);
            if (!Application.isPlaying || this == null) return;

            CompanyFleetSession.NotifyChanged();
        }
    }
}
