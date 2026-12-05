using UnityEngine;

namespace Quadradinho.Core
{
    /// <summary>
    /// Enforces consistent 60 FPS targeting on mobile devices (disabling VSync on Android)
    /// at startup and across quality profile switches.
    /// </summary>
    public static class RuntimeFrameRateBootstrap
    {
        public const int TargetMobileFrameRate = 60;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeBeforeSceneLoad()
        {
            ApplyFrameRateTargets();
        }

        public static void ApplyFrameRateTargets()
        {
            if (Application.platform == RuntimePlatform.Android || Application.isMobilePlatform)
            {
                QualitySettings.vSyncCount = 0;
            }

            Application.targetFrameRate = TargetMobileFrameRate;
        }
    }
}
