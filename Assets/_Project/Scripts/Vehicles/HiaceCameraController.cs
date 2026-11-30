using UnityEngine;
using Unity.Cinemachine;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Switches Cinemachine 6.6 camera priority between exterior chase and cabin driver view.
    /// </summary>
    public sealed class HiaceCameraController : MonoBehaviour
    {
        public enum CameraViewMode
        {
            ExteriorChase = 0,
            CabinInterior = 1
        }

        [SerializeField]
        private HiaceInputReader inputReader;

        [SerializeField]
        private CinemachineCamera exteriorCamera;

        [SerializeField]
        private CinemachineCamera interiorCamera;

        [SerializeField]
        private CameraViewMode activeView = CameraViewMode.ExteriorChase;

        public CameraViewMode ActiveView => activeView;

        private void Awake()
        {
            ApplyPriorities();
        }

        private void OnEnable()
        {
            if (inputReader != null)
            {
                inputReader.OnToggleCameraRequested += ToggleView;
            }
        }

        private void OnDisable()
        {
            if (inputReader != null)
            {
                inputReader.OnToggleCameraRequested -= ToggleView;
            }
        }

        public void Configure(HiaceInputReader reader, CinemachineCamera exterior, CinemachineCamera interior)
        {
            if (inputReader != null)
            {
                inputReader.OnToggleCameraRequested -= ToggleView;
            }
            inputReader = reader;
            exteriorCamera = exterior;
            interiorCamera = interior;
            if (isActiveAndEnabled && inputReader != null)
            {
                inputReader.OnToggleCameraRequested += ToggleView;
            }
            ApplyPriorities();
        }

        public void ToggleView()
        {
            activeView = activeView == CameraViewMode.ExteriorChase
                ? CameraViewMode.CabinInterior
                : CameraViewMode.ExteriorChase;
            ApplyPriorities();
        }

        public void SetView(CameraViewMode view)
        {
            activeView = view;
            ApplyPriorities();
        }

        private void ApplyPriorities()
        {
            if (exteriorCamera != null)
            {
                exteriorCamera.Priority.Value = activeView == CameraViewMode.ExteriorChase ? 20 : 10;
            }
            if (interiorCamera != null)
            {
                interiorCamera.Priority.Value = activeView == CameraViewMode.CabinInterior ? 20 : 10;
            }
        }
    }
}
