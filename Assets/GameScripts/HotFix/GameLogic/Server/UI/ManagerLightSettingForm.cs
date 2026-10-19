using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>Operator configuration with independently collapsible sections.</summary>
    public class ManagerLightSettingForm : UIFormLogic
    {
        [Header("Slider引用")]
        [SerializeField] private Slider m_IntensitySlider;
        [Header("Header和Content")]
        [SerializeField] private RectTransform m_Header;
        [SerializeField] private RectTransform m_Content;

        private const float PanelWidth = 406f;
        private const float Padding = 12f;
        private const float BrightnessHeight = 80f;
        private const float SectionGap = 12f;
        private const float HeaderGap = 8f;
        private ManagerLightController m_LightController;
        private RectTransform m_PanelRect;
        private RectTransform m_Body;
        private Button m_HeaderButton;
        private TMP_Text m_Title;
        private float m_HeaderHeight;
        private float m_LayoutHeight;
        private bool m_IsExpanded;
#if MANAGER_SERVER
        private ManagerFixedProductLayoutPanel m_FixedLayoutPanel;
#endif

        protected override void OnOpen(object userData)
        {
            base.OnOpen(userData);
            if (m_Header == null || m_Content == null || m_IntensitySlider == null)
            {
                Log.Error("Config panel header, content or intensity slider is not assigned.");
                return;
            }

            BuildConfigContainer();
            m_LayoutHeight = 0f;
#if MANAGER_SERVER
            // Keep the controller on the form root: folding the Config body
            // must not call the child controller's OnDisable/Close or reset S1.
            if (m_FixedLayoutPanel == null)
                m_FixedLayoutPanel = GetComponent<ManagerFixedProductLayoutPanel>()
                    ?? gameObject.AddComponent<ManagerFixedProductLayoutPanel>();
            m_FixedLayoutPanel.Open(m_Body, BrightnessHeight + SectionGap, OnLayoutHeightChanged);
#endif
            SetExpanded(true);

            m_LightController = Object.FindObjectOfType<ManagerLightController>();
            m_IntensitySlider.onValueChanged.RemoveListener(OnIntensityChanged);
            m_IntensitySlider.interactable = m_LightController != null;
            if (m_LightController == null)
            {
                Log.Warning("Config: no ManagerLightController found; brightness is unavailable.");
                return;
            }
            m_IntensitySlider.minValue = 0f;
            m_IntensitySlider.maxValue = 5f;
            m_IntensitySlider.SetValueWithoutNotify(m_LightController.globalIntensity);
            m_IntensitySlider.onValueChanged.AddListener(OnIntensityChanged);
        }

        private void BuildConfigContainer()
        {
            m_PanelRect = GetComponent<RectTransform>();
            if (m_Body == null)
            {
                // The authored form uses a right-hand pivot. Retain its left
                // edge when widening it to fit the nested layout controls.
                float previousWidth = m_PanelRect.rect.width;
                m_PanelRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, PanelWidth);
                m_PanelRect.anchoredPosition += new Vector2(
                    (PanelWidth - previousWidth) * m_PanelRect.pivot.x, 0f);
                m_HeaderHeight = m_Header.rect.height;
                SetRect(m_Header, Padding, 0f, PanelWidth - 2f * Padding, m_HeaderHeight);

                var body = new GameObject("ConfigContent", typeof(RectTransform));
                body.layer = gameObject.layer;
                m_Body = (RectTransform)body.transform;
                m_Body.SetParent(transform, false);
                SetRect(m_Body, Padding, m_HeaderHeight + HeaderGap,
                    PanelWidth - 2f * Padding, BrightnessHeight);
                m_Content.SetParent(m_Body, false);
                SetRect(m_Content, 0f, 0f, PanelWidth - 2f * Padding, BrightnessHeight);
                m_Content.gameObject.SetActive(true);

                m_Title = m_Header.GetComponentInChildren<TMP_Text>(true);
                if (m_Title != null)
                {
                    SetRect(m_Title.rectTransform, 0f, 0f, PanelWidth - 2f * Padding, m_HeaderHeight);
                    m_Title.alignment = TextAlignmentOptions.MidlineLeft;
                    m_Title.raycastTarget = false;
                }
                var hitArea = m_Header.GetComponent<Image>() ?? m_Header.gameObject.AddComponent<Image>();
                hitArea.color = Color.clear;
                hitArea.raycastTarget = true;
                m_HeaderButton = m_Header.GetComponent<Button>() ?? m_Header.gameObject.AddComponent<Button>();
                m_HeaderButton.targetGraphic = hitArea;
                m_HeaderButton.navigation = new Navigation { mode = Navigation.Mode.None };
            }
            m_HeaderButton.onClick.RemoveListener(ToggleExpanded);
            m_HeaderButton.onClick.AddListener(ToggleExpanded);
        }

        private static void SetRect(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private void ToggleExpanded() => SetExpanded(!m_IsExpanded);

        private void SetExpanded(bool expanded)
        {
            m_IsExpanded = expanded;
            m_Body.gameObject.SetActive(expanded);
            if (m_Title != null) m_Title.text = expanded ? "Config   [-]" : "Config   [+]";
            RefreshHeight();
        }

        private void OnLayoutHeightChanged(float height)
        {
            m_LayoutHeight = height;
            RefreshHeight();
        }

        private void RefreshHeight()
        {
            float bodyHeight = BrightnessHeight + (m_LayoutHeight > 0f ? SectionGap + m_LayoutHeight : 0f);
            m_Body.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, bodyHeight);
            m_PanelRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                m_HeaderHeight + (m_IsExpanded ? HeaderGap + bodyHeight + Padding : 0f));
        }

        public override void OnClose(bool isShutdown, object userData)
        {
            base.OnClose(isShutdown, userData);
            if (m_IntensitySlider != null) m_IntensitySlider.onValueChanged.RemoveListener(OnIntensityChanged);
            if (m_HeaderButton != null) m_HeaderButton.onClick.RemoveListener(ToggleExpanded);
#if MANAGER_SERVER
            m_FixedLayoutPanel?.Close();
#endif
            if (m_Body != null) SetExpanded(false);
        }

        private void OnIntensityChanged(float value)
        {
            if (m_LightController != null) m_LightController.SetIntensity(value);
        }
    }
}
