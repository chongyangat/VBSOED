using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    public class ManagerLightSettingForm : UIFormLogic, IPointerEnterHandler, IPointerExitHandler
    {
        [Header("Slider引用")]
        [Tooltip("光照强度滑块")]
        [SerializeField]
        private Slider m_IntensitySlider;

        [Header("Header和Content")]
        [Tooltip("Header(标题区域,始终显示)")]
        [SerializeField]
        private RectTransform m_Header;

        [Tooltip("Content(Slider区域,悬停展开)")]
        [SerializeField]
        private RectTransform m_Content;

        [Header("动画设置")]
        [Tooltip("展开/收起动画时长(秒)")]
        [SerializeField]
        private float m_AnimDuration = 0.2f;

        private ManagerLightController m_LightController;
        private InputField m_DifficultyInput;
        private InputField m_LayoutNumberInput;
        private Button m_LoadLayoutButton;
        private Button m_RestoreLayoutButton;
        private bool m_IsExpanded = false;
        private Coroutine m_AnimCoroutine;

        private float m_CollapsedHeight;
        private float m_ExpandedHeight;

        protected override void OnOpen(object userData)
        {
            base.OnOpen(userData);

            if (m_IntensitySlider == null)
            {
                Log.Error("光照强度Slider未绑定");
                return;
            }

            if (m_Header == null)
            {
                Log.Error("Header未绑定");
                return;
            }

            if (m_Content == null)
            {
                Log.Error("Content未绑定");
                return;
            }

            m_LightController = UnityEngine.Object.FindObjectOfType<ManagerLightController>();
            if (m_LightController == null)
            {
                Log.Error("未找到ManagerLightController，无法控制灯光");
                return;
            }

            m_IntensitySlider.minValue = 0f;
            m_IntensitySlider.maxValue = 5f;
            m_IntensitySlider.SetValueWithoutNotify(m_LightController.globalIntensity);
            m_IntensitySlider.onValueChanged.AddListener(OnIntensityChanged);

            var panelRect = GetComponent<RectTransform>();
            if (panelRect == null) return;

            // The original prefab was only tall enough for the lighting slider.
            // Fixed-layout controls are created below it at runtime, so reserve
            // enough room for both input fields and both action buttons.
            m_ExpandedHeight = Mathf.Max(panelRect.sizeDelta.y, 250f);
            m_CollapsedHeight = m_Header.sizeDelta.y;

            CreateFixedLayoutControls();

            // Keep the condition controls visible when the form opens.  The
            // manager is a desktop-only control surface and relying on a
            // pointer-hover event made the fields unreachable when the cursor
            // was captured by the Game view or when the form was opened while
            // the pointer was already over the panel.
            m_IsExpanded = true;
            panelRect.sizeDelta = new Vector2(panelRect.sizeDelta.x, m_ExpandedHeight);
            m_Content.gameObject.SetActive(true);
        }

        public override void OnClose(bool isShutdown, object userData)
        {
            base.OnClose(isShutdown, userData);
            if (m_IntensitySlider != null)
            {
                m_IntensitySlider.onValueChanged.RemoveListener(OnIntensityChanged);
            }
            if (m_LoadLayoutButton != null)
            {
                m_LoadLayoutButton.onClick.RemoveListener(OnLoadLayoutClicked);
            }
            if (m_RestoreLayoutButton != null)
            {
                m_RestoreLayoutButton.onClick.RemoveListener(OnRestoreLayoutClicked);
            }
        }

        private void OnIntensityChanged(float value)
        {
            if (m_LightController == null) return;

            m_LightController.SetIntensity(value);
        }

        private void CreateFixedLayoutControls()
        {
            if (m_Content == null) return;
            m_ExpandedHeight = Mathf.Max(m_ExpandedHeight, 250f);
            if (m_DifficultyInput == null)
            {
                m_DifficultyInput = CreateInputField("Difficulty (S/M/H)", new Vector2(-82f, -28f), new Vector2(145f, 28f), "S");
                m_LayoutNumberInput = CreateInputField("Layout (1-3)", new Vector2(82f, -28f), new Vector2(145f, 28f), "1");
                m_LoadLayoutButton = CreateActionButton("Load fixed layout", new Vector2(0f, -70f), OnLoadLayoutClicked);
                m_RestoreLayoutButton = CreateActionButton("Restore current layout", new Vector2(0f, -105f), OnRestoreLayoutClicked);
            }
        }

        private InputField CreateInputField(string placeholder, Vector2 position, Vector2 size, string initialValue)
        {
            var inputObject = new GameObject(placeholder, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(InputField));
            inputObject.layer = gameObject.layer;
            inputObject.transform.SetParent(m_Content, false);
            var rect = (RectTransform)inputObject.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            var image = inputObject.GetComponent<Image>();
            image.color = new Color(0.04f, 0.12f, 0.18f, 0.96f);
            var input = inputObject.GetComponent<InputField>();
            input.text = initialValue;
            input.textComponent = CreateText(inputObject.transform, "Text", Color.white, TextAnchor.MiddleCenter);
            input.textComponent.fontSize = 14;
            var placeholderText = CreateText(inputObject.transform, "Placeholder", new Color(1f, 1f, 1f, 0.45f), TextAnchor.MiddleCenter);
            placeholderText.text = placeholder;
            placeholderText.fontSize = 13;
            input.placeholder = placeholderText;
            input.contentType = placeholder.StartsWith("Layout", StringComparison.Ordinal)
                ? InputField.ContentType.IntegerNumber
                : InputField.ContentType.Alphanumeric;
            return input;
        }

        private Button CreateActionButton(string labelText, Vector2 position, UnityEngine.Events.UnityAction action)
        {
            var buttonObject = new GameObject(labelText, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            buttonObject.layer = gameObject.layer;
            buttonObject.transform.SetParent(m_Content, false);
            var rect = (RectTransform)buttonObject.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = new Vector2(300f, 28f);
            var image = buttonObject.GetComponent<Image>();
            image.color = new Color(0.08f, 0.32f, 0.46f, 0.96f);
            var button = buttonObject.GetComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(action);
            var text = CreateText(buttonObject.transform, "Text", Color.white, TextAnchor.MiddleCenter);
            text.fontSize = 14;
            text.text = labelText;
            return button;
        }

        private Text CreateText(Transform parent, string name, Color color, TextAnchor alignment)
        {
            var textObject = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            textObject.layer = gameObject.layer;
            textObject.transform.SetParent(parent, false);
            var rect = (RectTransform)textObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            var text = textObject.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            text.color = color;
            text.alignment = alignment;
            text.raycastTarget = false;
            return text;
        }

        private void OnLoadLayoutClicked()
        {
            string difficulty = m_DifficultyInput == null ? "S" : m_DifficultyInput.text.Trim().ToUpperInvariant();
            int layoutNumber;
            if (!int.TryParse(m_LayoutNumberInput == null ? "1" : m_LayoutNumberInput.text.Trim(), out layoutNumber))
            {
                Log.Warning("固定布局未加载：摆放方式必须是 1、2 或 3");
                return;
            }
            if (!MainLogicSystem.RequestFixedProductLayout(difficulty, layoutNumber))
            {
                Log.Warning("固定布局未加载：请确认场景已进入且当前布局没有正在应用");
            }
        }

        private void OnRestoreLayoutClicked()
        {
            if (!MainLogicSystem.RequestFixedProductLayoutRestore())
            {
                Log.Warning("固定布局未还原：请先加载一个固定布局");
            }
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (m_IsExpanded) return;
            m_IsExpanded = true;

            if (m_AnimCoroutine != null) StopCoroutine(m_AnimCoroutine);
            m_AnimCoroutine = StartCoroutine(AnimatePanelHeight(m_CollapsedHeight, m_ExpandedHeight, true));
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (!m_IsExpanded) return;
            m_IsExpanded = false;

            if (m_AnimCoroutine != null) StopCoroutine(m_AnimCoroutine);
            m_AnimCoroutine = StartCoroutine(AnimatePanelHeight(m_ExpandedHeight, m_CollapsedHeight, false));
        }

        private IEnumerator AnimatePanelHeight(float fromHeight, float toHeight, bool expanding)
        {
            var panelRect = GetComponent<RectTransform>();
            if (panelRect == null) yield break;

            if (!expanding)
            {
                m_Content.gameObject.SetActive(false);
            }

            float width = panelRect.sizeDelta.x;
            float elapsed = 0f;
            while (elapsed < m_AnimDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / m_AnimDuration);
                float smoothT = t * t * (3f - 2f * t);

                float currentHeight = Mathf.Lerp(fromHeight, toHeight, smoothT);
                panelRect.sizeDelta = new Vector2(width, currentHeight);

                yield return null;
            }

            panelRect.sizeDelta = new Vector2(width, toHeight);

            if (expanding)
            {
                m_Content.gameObject.SetActive(true);
            }

            m_AnimCoroutine = null;
        }
    }
}
