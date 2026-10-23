#if MANAGER_SERVER
using UnityEngine;

namespace GameLogic
{
    /// <summary>PC canvas-space placement shared by operator launchers and expanded windows.</summary>
    public static class ManagerOperatorPanelLayout
    {
        // SupermarketTasksListForm is right anchored: 142 offset + 356.6914 width.
        // Reserve its full column (including content outside its root height) plus a gap.
        public const float ShoppingListColumn = 520f;
        public const float Margin = 28f;
        public const float LauncherWidth = 420f;

        public static Rect AvailableArea(RectTransform parent)
        {
            float width = parent != null && parent.rect.width > 0f ? parent.rect.width : 1920f;
            float height = parent != null && parent.rect.height > 0f ? parent.rect.height : 1080f;
            return new Rect(Margin, Margin, Mathf.Max(1f, width - ShoppingListColumn - Margin),
                Mathf.Max(1f, height * .68f - Margin));
        }

        public static void Fit(RectTransform panel, Vector2 size, float bottomOffset = 0f)
        {
            Rect area = AvailableArea(panel.parent as RectTransform);
            // The common stack scale keeps the four collapsed entries aligned on short views.
            float stackScale = Mathf.Min(1f, area.width / LauncherWidth, area.height / 288f);
            float offset = bottomOffset * stackScale;
            float scale = Mathf.Min(stackScale, area.width / size.x, (area.height - offset) / size.y);
            Place(panel, size, Mathf.Max(.001f, scale), area.y + offset);
        }

        public static void FitScrollable(RectTransform panel, float width, float maximumHeight)
        {
            Rect area = AvailableArea(panel.parent as RectTransform);
            float scale = Mathf.Min(1f, area.width / width);
            Place(panel, new Vector2(width, Mathf.Min(maximumHeight, area.height / scale)), scale, area.y);
        }

        private static void Place(RectTransform panel, Vector2 size, float scale, float bottom)
        {
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(1f, 0f);
            panel.anchoredPosition = new Vector2(-ShoppingListColumn, bottom);
            panel.sizeDelta = size;
            panel.localScale = Vector3.one * scale;
        }
    }
}
#endif
