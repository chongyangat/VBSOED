#if UNITY_EDITOR || UNITY_STANDALONE
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityGameFramework.Runtime;

namespace GameMain
{
    /// <summary>Fit the complete authored PC interface without stretching its cutout background.</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(10000)]
    public sealed class PCManagerCanvasLayout : MonoBehaviour
    {
        public static readonly Vector2 ReferenceSize = new Vector2(1920f, 1080f);
        private const string BackdropName = "[PC] Window Letterbox";
        private bool m_DeferredApply;

        public static PCManagerCanvasLayout Install(Transform canvasRoot)
        {
            if (canvasRoot == null) return null;
            var layout = canvasRoot.GetComponent<PCManagerCanvasLayout>();
            if (layout == null) layout = canvasRoot.gameObject.AddComponent<PCManagerCanvasLayout>();
            layout.Configure();
            return layout;
        }

        private void OnEnable() => Configure();

        // The framework group helper stretches its own RectTransform in Start.
        // Apply after that initialization, including groups created before this component.
        private void Start() => ApplyReferenceGroups();

        private void Configure()
        {
            var backdrop = transform.Find(BackdropName) as RectTransform;
            if (backdrop == null)
            {
                var host = new GameObject(BackdropName, typeof(RectTransform));
                host.layer = gameObject.layer;
                backdrop = (RectTransform)host.transform;
                backdrop.SetParent(transform, false);

                // Only cover surplus margins. A full opaque background would also
                // cover the ordinary scene camera through the main form's opening.
                AddMargin(backdrop, "Top", new Vector2(0f, .5f), Vector2.one,
                    new Vector2(0f, ReferenceSize.y / 2f), Vector2.zero);
                AddMargin(backdrop, "Bottom", Vector2.zero, new Vector2(1f, .5f),
                    Vector2.zero, new Vector2(0f, -ReferenceSize.y / 2f));
                AddMargin(backdrop, "Left", Vector2.zero, new Vector2(.5f, 1f),
                    Vector2.zero, new Vector2(-ReferenceSize.x / 2f, 0f));
                AddMargin(backdrop, "Right", new Vector2(.5f, 0f), Vector2.one,
                    new Vector2(ReferenceSize.x / 2f, 0f), Vector2.zero);
            }
            backdrop.SetAsFirstSibling();
            backdrop.anchorMin = Vector2.zero;
            backdrop.anchorMax = Vector2.one;
            backdrop.offsetMin = backdrop.offsetMax = Vector2.zero;
            ApplyReferenceGroups();
        }

        private static void AddMargin(RectTransform parent, string name, Vector2 min, Vector2 max,
            Vector2 offsetMin, Vector2 offsetMax)
        {
            var host = new GameObject(name, typeof(RectTransform), typeof(Image));
            host.layer = parent.gameObject.layer;
            host.transform.SetParent(parent, false);
            var image = host.GetComponent<Image>();
            image.color = new Color32(3, 11, 32, 255);
            image.raycastTarget = false;
            var rect = image.rectTransform;
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }

        private void OnTransformChildrenChanged()
        {
            ApplyReferenceGroups();
            // A late-created group's Start runs after SetParent. Correct it once
            // afterwards; window resizing needs no Update or per-frame hierarchy scan.
            if (Application.isPlaying && isActiveAndEnabled && !m_DeferredApply)
            {
                m_DeferredApply = true;
                StartCoroutine(ApplyAfterGroupStart());
            }
        }

        private IEnumerator ApplyAfterGroupStart()
        {
            yield return null;
            m_DeferredApply = false;
            ApplyReferenceGroups();
        }

        private void OnDisable() => m_DeferredApply = false;

        public void ApplyReferenceGroups()
        {
            // CanvasScaler Expand scales this reference area to fit the window.
            // Surplus width/height stays outside it, keeping independently loaded
            // forms, the background opening and the bottom toolbar in one space.
            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i);
                if (child.GetComponent<UIGroupHelperBase>() == null) continue;
                var rect = child as RectTransform;
                if (rect == null) continue;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
                rect.anchoredPosition3D = Vector3.zero;
                rect.sizeDelta = ReferenceSize;
                rect.localScale = Vector3.one;
            }
        }
    }
}
#endif
