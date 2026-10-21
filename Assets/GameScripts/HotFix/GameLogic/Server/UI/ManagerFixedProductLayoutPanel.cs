using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>
    /// PC-only layout section nested in Config, with its own collapse state.
    /// </summary>
    public sealed class ManagerFixedProductLayoutPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private const float Width = 382f;
        private const float HeaderHeight = 42f;
        private const float ExpandedHeight = 350f;
        private static readonly string[] Difficulties = { "S", "M", "H" };
        private static readonly string[] Materials = { "A", "B", "C" };
        private static readonly Color NormalColor = new Color(.10f, .25f, .34f, 1f);
        private static readonly Color SelectedColor = new Color(.04f, .53f, .62f, 1f);

        private GameObject m_Root;
        private GameObject m_Content;
        private RectTransform m_Rect;
        private Text m_Title;
        private Text m_Status;
        private Text m_Help;
        private Text m_CategoryLabel;
        private Text m_LoadLabel;
        private Text m_RestartLabel;
        private Button m_Load;
        private Button m_Restart;
        private Button m_Restore;
        private Button m_ResearchModeButton;
        private Button m_LegacyModeButton;
        private readonly Button[] m_DifficultyButtons = new Button[3];
        private readonly Button[] m_VariantButtons = new Button[3];
        private Font m_Font;
        private bool m_Open;
        private bool m_Expanded;
        private bool m_ResearchMode = true;
        private int m_Difficulty;
        private int m_Variant = 1;
        private float m_NextRefresh;
        private System.Action<float> m_HeightChanged;
#endif

        public void Open(RectTransform parent, float top, System.Action<float> heightChanged)
        {
#if MANAGER_SERVER
            if (parent == null)
                return;

            if (m_Root == null)
                Build(parent);

            m_HeightChanged = heightChanged;
            m_Rect.SetParent(parent, false);
            SetRect(m_Rect, 0f, top, Width, ExpandedHeight);
            m_Rect.localScale = Vector3.one;
            m_Rect.localRotation = Quaternion.identity;
            m_Rect.SetAsLastSibling();
            m_Open = true;
            m_Root.SetActive(true);
            SetExpanded(true);
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            m_Open = false;
            m_HeightChanged = null;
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
            // Also support removal of just this controller from a live form.
            if (m_Root != null)
                Destroy(m_Root);
        }

        private void Update()
        {
            if (!m_Open || m_Root == null || !m_Root.activeInHierarchy
                || Time.unscaledTime < m_NextRefresh)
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
            m_HeightChanged?.Invoke(m_Rect.sizeDelta.y);
        }

        private void SelectDifficulty(int difficulty)
        {
            m_Difficulty = difficulty;
            Refresh();
        }

        private void SelectMode(bool research)
        {
            m_ResearchMode = research;
            if (research && m_Variant > 2)
                m_Variant = 1;
            Refresh();
        }

        private void SelectVariant(int variant)
        {
            m_Variant = variant;
            Refresh();
        }

        private void Load()
        {
            if (m_ResearchMode)
                MainLogicSystem.RequestResearchProductLayout(Materials[m_Difficulty], m_Variant);
            else
                MainLogicSystem.RequestFixedProductLayout(Difficulties[m_Difficulty], m_Variant);
            Refresh();
        }

        private void Restart()
        {
            MainLogicSystem.RequestCurrentProductLayoutRestore();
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
            bool researchActive = MainLogicSystem.ResearchProductLayoutActive;
            string[] categories = m_ResearchMode ? Materials : Difficulties;
            string selection = categories[m_Difficulty] + m_Variant;
            m_Title.text = "Fixed Layout  |  " + selection +
                (busy ? "  [waiting]" : "") + (m_Expanded ? "     [-]" : "     [+]");
            m_CategoryLabel.text = m_ResearchMode ? "Material" : "Difficulty";
            m_LoadLabel.text = m_ResearchMode ? "Load " + selection + " / New Round" : "Load " + selection;
            m_RestartLabel.text = researchActive ? "Restart Current Round" : "Restore Current Layout";
            m_Load.interactable = available && !busy;
            m_Restart.interactable = available && !busy;
            m_Restore.interactable = available && !busy;
            m_ResearchModeButton.interactable = !busy;
            m_LegacyModeButton.interactable = !busy;
            m_ResearchModeButton.image.color = m_ResearchMode ? SelectedColor : NormalColor;
            m_LegacyModeButton.image.color = m_ResearchMode ? NormalColor : SelectedColor;

            for (int i = 0; i < 3; ++i)
            {
                m_DifficultyButtons[i].interactable = !busy;
                m_DifficultyButtons[i].GetComponentInChildren<Text>().text = categories[i];
                m_VariantButtons[i].interactable = !busy;
                m_VariantButtons[i].gameObject.SetActive(!m_ResearchMode || i < 2);
                m_DifficultyButtons[i].image.color = i == m_Difficulty ? SelectedColor : NormalColor;
                m_VariantButtons[i].image.color = i + 1 == m_Variant ? SelectedColor : NormalColor;
            }

            m_Help.text = researchActive
                ? "Load / Restart clears five task counts and basket. Set the vision condition separately."
                : m_ResearchMode
                    ? "Load starts a research round. Restore Current uses the active layout. Set vision separately."
                    : "Legacy S/M/H layouts. Restore Current uses the active layout, not the selected layout.";

            string status = MainLogicSystem.ProductLayoutStatus;
            if (string.IsNullOrWhiteSpace(status))
                status = busy ? "Waiting for Quest confirmation..." :
                    available ? "Choose a layout, then Load. Restore Original uses the authored scene." :
                    "Waiting for scene and Quest readiness...";
            // Backend status is authoritative: a click must never claim that
            // both endpoints applied a layout before the Quest acknowledgement.
            m_Status.text = status;
            m_Status.color = busy ? new Color(1f, .80f, .35f) : Color.white;
        }

        private void Build(RectTransform parent)
        {
            m_Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Root = NewObject(parent, "FixedProductLayoutPanel", typeof(Image));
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

            m_ResearchModeButton = MakeButton(m_Content.transform, "ResearchMode", "Research A/B/C",
                12f, 8f, 173f, 30f, () => SelectMode(true));
            m_LegacyModeButton = MakeButton(m_Content.transform, "LegacyMode", "Legacy S/M/H",
                197f, 8f, 173f, 30f, () => SelectMode(false));
            m_CategoryLabel = MakeText(m_Content.transform, "CategoryLabel", "Material", 12f, 46f, 100f, 30f, 17);
            MakeText(m_Content.transform, "VariantLabel", "Layout", 12f, 84f, 100f, 30f, 17);
            for (int i = 0; i < 3; ++i)
            {
                int index = i;
                m_DifficultyButtons[i] = MakeButton(m_Content.transform,
                    "Category" + i, Materials[i],
                    116f + i * 86f, 46f, 78f, 30f, () => SelectDifficulty(index));
                m_VariantButtons[i] = MakeButton(m_Content.transform,
                    "Variant" + (i + 1), (i + 1).ToString(),
                    116f + i * 86f, 84f, 78f, 30f, () => SelectVariant(index + 1));
            }

            m_Load = MakeButton(m_Content.transform, "Load", "Load A1 / New Round", 12f, 124f,
                173f, 34f, Load);
            m_LoadLabel = m_Load.GetComponentInChildren<Text>();
            m_LoadLabel.fontSize = 14;
            m_Restart = MakeButton(m_Content.transform, "RestartCurrent", "Restart Current Round", 197f, 124f,
                173f, 34f, Restart);
            m_RestartLabel = m_Restart.GetComponentInChildren<Text>();
            m_RestartLabel.fontSize = 14;
            m_Restore = MakeButton(m_Content.transform, "Restore", "Restore Original Scene", 12f, 166f,
                358f, 30f, Restore);
            m_Help = MakeText(m_Content.transform, "Help", "", 12f, 202f, 358f, 38f, 14);
            m_Help.alignment = TextAnchor.UpperLeft;
            m_Help.horizontalOverflow = HorizontalWrapMode.Wrap;
            m_Help.verticalOverflow = VerticalWrapMode.Truncate;
            m_Status = MakeText(m_Content.transform, "Status", "", 12f, 246f, 358f, 58f, 16);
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
