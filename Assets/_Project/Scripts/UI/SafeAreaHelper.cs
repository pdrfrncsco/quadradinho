using UnityEngine;
using UnityEngine.UIElements;

namespace Quadradinho.UI
{
    /// <summary>
    /// Converts Screen.safeArea insets (Android notches / punch-holes / gesture bars)
    /// into UI Toolkit panel-space padding on the target safe-area container.
    /// </summary>
    public static class SafeAreaHelper
    {
        public static bool ApplySafeAreaPadding(
            VisualElement container,
            float baseMarginPx = 20f,
            Rect? simulatedSafeAreaPixels = null)
        {
            if (container == null)
            {
                return false;
            }

            float panelWidth = container.layout.width;
            float panelHeight = container.layout.height;
            if (panelWidth <= 1f || panelHeight <= 1f)
            {
                return false;
            }

            float screenW = Mathf.Max(1, Screen.width);
            float screenH = Mathf.Max(1, Screen.height);
            Rect safeArea = simulatedSafeAreaPixels ?? Screen.safeArea;

            float leftRatio = Mathf.Clamp01(safeArea.xMin / screenW);
            float rightRatio = Mathf.Clamp01((screenW - safeArea.xMax) / screenW);
            float bottomRatio = Mathf.Clamp01(safeArea.yMin / screenH);
            float topRatio = Mathf.Clamp01((screenH - safeArea.yMax) / screenH);

            container.style.paddingLeft = baseMarginPx + (leftRatio * panelWidth);
            container.style.paddingRight = baseMarginPx + (rightRatio * panelWidth);
            container.style.paddingTop = baseMarginPx + (topRatio * panelHeight);
            container.style.paddingBottom = baseMarginPx + (bottomRatio * panelHeight);
            return true;
        }
    }
}
