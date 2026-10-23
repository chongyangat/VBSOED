#if MANAGER_SERVER
using UnityEngine;

namespace GameLogic
{
    /// <summary>PC canvas-space bottom toolbar and upward-opening operator windows.</summary>
    public static class ManagerOperatorPanelLayout
    {
        // The authored main-view bottom is 65 in the 1920x1080 reference canvas.
        // A 48-high row at y=10 fits below it. These are canvas units, not pixels.
        public const float ShoppingListColumn = 520f;
        public const float Margin = 28f;
        public const float ToolbarBottom = 10f;
        public const float LauncherWidth = 420f;
        public const float LauncherHeight = 48f;
        private const float Gap = 12f;
        private const float RowWidth = LauncherWidth * 4f + Gap * 3f;

        private static Vector2 ParentSize(RectTransform parent) => new Vector2(
            parent != null && parent.rect.width > 0f ? parent.rect.width : 1920f,
            parent != null && parent.rect.height > 0f ? parent.rect.height : 1080f);

        public static float ToolbarScale(RectTransform parent) =>
            Mathf.Min(1f, Mathf.Max(.001f, (ParentSize(parent).x - Margin * 2f) / RowWidth));

        public static float PopupBottom(RectTransform parent) =>
            ToolbarBottom + LauncherHeight * ToolbarScale(parent) + 12f;

        private static float SlotLeft(RectTransform parent, int slot)
        {
            float scale = ToolbarScale(parent);
            return (ParentSize(parent).x - RowWidth * scale) * .5f + slot * (LauncherWidth + Gap) * scale;
        }

        public static void FitLauncher(RectTransform launcher, int slot)
        {
            var parent = launcher.parent as RectTransform;
            Place(launcher, new Vector2(LauncherWidth, LauncherHeight), ToolbarScale(parent), SlotLeft(parent, slot), ToolbarBottom);
        }

        public static Rect AvailableArea(RectTransform parent)
        {
            Vector2 size = ParentSize(parent);
            float bottom = PopupBottom(parent);
            return new Rect(Margin, bottom, Mathf.Max(1f, size.x - ShoppingListColumn - Margin),
                Mathf.Max(1f, size.y * .68f - bottom));
        }

        public static void FitPopup(RectTransform panel, Vector2 size, int slot, bool scrollable = false)
        {
            var parent = panel.parent as RectTransform;
            Rect area = AvailableArea(parent);
            float scale = Mathf.Min(1f, area.width / size.x);
            if (scrollable) size.y = Mathf.Min(size.y, area.height / scale);
            else scale = Mathf.Min(scale, area.height / size.y);
            float left = Mathf.Clamp(SlotLeft(parent, slot), area.xMin, area.xMax - size.x * scale);
            Place(panel, size, Mathf.Max(.001f, scale), left, area.y);
        }

        // Presentation only: switching tools never cancels their running task.
        public static void CollapseOthers(MonoBehaviour selected)
        {
            var head = selected.GetComponent<ManagerEyeMotionCalibrationPanel>();
            var assessment = selected.GetComponent<ManagerEyeTrackingValidationPanel>();
            var vision = selected.GetComponent<ManagerVisionSimulationPanel>();
            var system = selected.GetComponent<ManagerQuestSystemEyeCalibrationPanel>();
            if (head != null && head != selected) head.Collapse();
            if (assessment != null && assessment != selected) assessment.Collapse();
            if (vision != null && vision != selected) vision.Collapse();
            if (system != null && system != selected) system.Collapse();
        }

        private static void Place(RectTransform rect, Vector2 size, float scale, float left, float bottom)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(left, bottom);
            rect.sizeDelta = size;
            rect.localScale = Vector3.one * scale;
        }
    }
}
#endif
