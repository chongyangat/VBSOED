using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>
    /// PC-only operator controls for reproducible product layouts. The panel is
    /// a sibling of Lighting, so its controls never disappear on pointer exit.
    /// </summary>
    public sealed class ManagerFixedProductLayoutPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private const float Width = 382f;
        private const float HeaderHeight = 42f;
        private const float ExpandedHeight = 270f;
        private static readonly string[] Difficulties = { "S", "M", "H" };
        private static readonly Color NormalColor = new Color(.10f, .25f, .34f, 1f);
        private static readonly Color SelectedColor = new Color(.04f, .53f, .62f, 1f);

        private GameObject m_Root;
        private GameObject m_Content;
        private RectTransform m_Rect;
        private Text m_Title;
        private Text m_Status;
        private Text m_LoadLabel;
        private Button m_Load;
        private Button m_Restore;
        private readonly Button[] m_DifficultyButtons = new Button[3];
        private readonly Button[] m_VariantButtons = new Button[3];
        private Font m_Font;
        private bool m_Open;
        private bool m_Expanded;
        private int m_Difficulty;
        private int m_Variant = 1;
        private float m_NextRefresh;
#endif

        public void Open(RectTransform lighting)
        {
#if MANAGER_SERVER
            if (lighting == null || lighting.parent == null)
                return;

            if (m_Root == null)
                Build(lighting);

            // A pooled form can be opened in a new UI group. Bind once at open,
            // never by a scene-wide search on Update.
            m_Rect.SetParent(lighting.parent, false);
            m_Rect.anchorMin = lighting.anchorMin;
            m_Rect.anchorMax = lighting.anchorMax;
            m_Rect.pivot = new Vector2(0f, 1f);
            m_Rect.anchoredPosition = lighting.anchoredPosition + new Vector2(
                (1f - lighting.pivot.x) * lighting.rect.width + 12f,
                (1f - lighting.pivot.y) * lighting.rect.height);
            m_Rect.localScale = lighting.localScale;
            m_Rect.localRotation = lighting.localRotation;
            m_Rect.SetAsLastSibling();
            m_Difficulty = 0;
            m_Variant = 1;
            m_Open = true;
            m_Root.SetActive(true);
            SetExpanded(true);
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            m_Open = false;
            if (m_Root != null)
                m_Root.SetActive(false);
#endif
        }

#if MANAGER_SERVER
        private void OnDisable()
        {
            Close();
        }

        private void OnDestroy()
        {
            // The panel is a sibling rather than a child, so dispose it with
            // its owning form instead of leaving controls in the next scene.
            if (m_Root != null)
                Destroy(m_Root);
        }

        private void Update()
        {
            if (!m_Open || Time.unscaledTime < m_NextRefresh)
                return;
            m_NextRefresh = Time.unscaledTime + .25f;
            Refresh();
        }

        private void SetExpanded(bool expanded)
        {
            m_Expanded = expanded;
            m_Content.SetActive(expanded);
            m_Rect.sizeDelta = new Vector2(Width, expanded ? ExpandedHeight : HeaderHeight);
            m_Rect.SetAsLastSibling();
            Refresh();
        }

        private void SelectDifficulty(int difficulty)
        {
            m_Difficulty = difficulty;
            Refresh();
        }

        private void SelectVariant(int variant)
        {
            m_Variant = variant;
            Refresh();
        }

        private void Load()
        {
            MainLogicSystem.RequestFixedProductLayout(Difficulties[m_Difficulty], m_Variant);
            Refresh();
        }

        private void Restore()
        {
            MainLogicSystem.RequestOriginalProductLayout();
            Refresh();
        }

        private void Refresh()
        {
            if (m_Root == null)
                return;

            bool busy = MainLogicSystem.ProductLayoutBusy;
            bool available = MainLogicSystem.ProductLayoutAvailable;
            string selection = Difficulties[m_Difficulty] + m_Variant;
            m_Title.text = "Fixed Layout  |  " + selection +
                (busy ? "  [waiting]" : "") + (m_Expanded ? "     [-]" : "     [+]");
            m_LoadLabel.text = "Load " + selection;
            m_Load.interactable = available && !busy;
            m_Restore.interactable = available && !busy;

            for (int i = 0; i < 3; ++i)
            {
                m_DifficultyButtons[i].interactable = !busy;
                m_VariantButtons[i].interactable = !busy;
                m_DifficultyButtons[i].image.color = i == m_Difficulty ? SelectedColor : NormalColor;
                m_VariantButtons[i].image.color = i + 1 == m_Variant ? SelectedColor : NormalColor;
            }

            string status = MainLogicSystem.ProductLayoutStatus;
            if (string.IsNullOrWhiteSpace(status))
                status = busy ? "Waiting for Quest confirmation..." :
                    available ? "Choose a condition, then Load. Restore uses the original scene." :
                    "Waiting for scene and Quest readiness...";
            // Backend status is authoritative: a click must never claim that
            // both endpoints applied a layout before the Quest acknowledgement.
            m_Status.text = status;
            m_Status.color = busy ? new Color(1f, .80f, .35f) : Color.white;
        }

        private void Build(RectTransform lighting)
        {
            m_Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Root = NewObject(lighting.parent, "FixedProductLayoutPanel", typeof(Image));
            m_Rect = (RectTransform)m_Root.transform;
            m_Root.GetComponent<Image>().color = new Color(.025f, .07f, .10f, .97f);

            Button header = MakeButton(m_Root.transform, "Header", "Fixed Layout", 0f, 0f,
                Width, HeaderHeight, () => SetExpanded(!m_Expanded));
            m_Title = header.GetComponentInChildren<Text>();
            m_Title.fontSize = 19;
            m_Title.alignment = TextAnchor.MiddleLeft;
            SetRect(m_Title.rectTransform, 12f, 0f, Width - 24f, HeaderHeight);

            m_Content = NewObject(m_Root.transform, "Controls");
            RectTransform contentRect = (RectTransform)m_Content.transform;
            SetRect(contentRect, 0f, HeaderHeight, Width, ExpandedHeight - HeaderHeight);

            MakeText(m_Content.transform, "DifficultyLabel", "Difficulty", 12f, 12f, 100f, 32f, 17);
            MakeText(m_Content.transform, "VariantLabel", "Layout", 12f, 54f, 100f, 32f, 17);
            for (int i = 0; i < 3; ++i)
            {
                int index = i;
                m_DifficultyButtons[i] = MakeButton(m_Content.transform,
                    "Difficulty" + Difficulties[i], Difficulties[i],
                    116f + i * 86f, 12f, 78f, 32f, () => SelectDifficulty(index));
                m_VariantButtons[i] = MakeButton(m_Content.transform,
                    "Variant" + (i + 1), (i + 1).ToString(),
                    116f + i * 86f, 54f, 78f, 32f, () => SelectVariant(index + 1));
            }

            m_Load = MakeButton(m_Content.transform, "Load", "Load S1", 12f, 98f,
                173f, 38f, Load);
            m_LoadLabel = m_Load.GetComponentInChildren<Text>();
            m_Restore = MakeButton(m_Content.transform, "Restore", "Restore Original", 197f, 98f,
                173f, 38f, Restore);
            m_Status = MakeText(m_Content.transform, "Status", "", 12f, 145f, 358f, 72f, 16);
            m_Status.alignment = TextAnchor.UpperLeft;
            m_Status.horizontalOverflow = HorizontalWrapMode.Wrap;
            m_Status.verticalOverflow = VerticalWrapMode.Truncate;
            m_Status.resizeTextForBestFit = true;
            m_Status.resizeTextMinSize = 12;
            m_Status.resizeTextMaxSize = 16;
        }

        private GameObject NewObject(Transform parent, string name, params System.Type[] components)
        {
            var result = new GameObject(name, typeof(RectTransform));
            result.layer = gameObject.layer;
            result.transform.SetParent(parent, false);
            foreach (System.Type component in components)
                result.AddComponent(component);
            return result;
        }

        private static void SetRect(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private Text MakeText(Transform parent, string name, string value,
            float x, float y, float width, float height, int fontSize)
        {
            GameObject label = NewObject(parent, name, typeof(Text));
            SetRect((RectTransform)label.transform, x, y, width, height);
            Text text = label.GetComponent<Text>();
            text.font = m_Font;
            text.fontSize = fontSize;
            text.color = Color.white;
            text.alignment = TextAnchor.MiddleLeft;
            text.raycastTarget = false;
            text.text = value;
            return text;
        }

        private Button MakeButton(Transform parent, string name, string caption,
            float x, float y, float width, float height, UnityAction action)
        {
            GameObject buttonObject = NewObject(parent, name, typeof(Image), typeof(Button));
            SetRect((RectTransform)buttonObject.transform, x, y, width, height);
            Image background = buttonObject.GetComponent<Image>();
            background.color = NormalColor;
            Button button = buttonObject.GetComponent<Button>();
            button.targetGraphic = background;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(action);
            ColorBlock colors = button.colors;
            colors.highlightedColor = new Color(1.2f, 1.2f, 1.2f, 1f);
            colors.pressedColor = new Color(.7f, .7f, .7f, 1f);
            colors.disabledColor = new Color(.5f, .5f, .5f, .6f);
            button.colors = colors;
            Text label = MakeText(buttonObject.transform, "Label", caption, 0f, 0f, width, height, 17);
            label.alignment = TextAnchor.MiddleCenter;
            return button;
        }
#endif
    }
}
