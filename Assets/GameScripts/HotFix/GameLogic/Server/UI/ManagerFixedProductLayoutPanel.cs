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
        private const float ExpandedHeight = 334f;
        private static readonly string[] Groups = { "F", "G" };
        private static readonly Color NormalColor = new Color(.10f, .25f, .34f, 1f);
        private static readonly Color SelectedColor = new Color(.04f, .53f, .62f, 1f);

        private GameObject m_Root;
        private GameObject m_Content;
        private RectTransform m_Rect;
        private Text m_Title;
        private Text m_Status;
        private Text m_Help;
        private Text m_LoadLabel;
        private Text m_RestartLabel;
        private Button m_Load;
        private Button m_Restart;
        private Button m_Restore;
        private readonly Button[] m_GroupButtons = new Button[2];
        private readonly Button[] m_StartConfigButtons = new Button[ResearchStudyV4Rules.StartConfigCount];
        private readonly Button[] m_RoundButtons = new Button[ResearchStudyV4Rules.RoundCount];
        private Font m_Font;
        private bool m_Open;
        private bool m_Expanded;
        private int m_Group;
        private int m_StartConfig = 1;
        private int m_Round = 1;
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

        private void SelectGroup(int group)
        {
            m_Group = group;
            Refresh();
        }

        private void SelectStartConfig(int startConfig)
        {
            m_StartConfig = startConfig;
            Refresh();
        }

        private void SelectRound(int round)
        {
            m_Round = round;
            Refresh();
        }

        private void Load()
        {
            MainLogicSystem.RequestStudyV4ProductLayout(Groups[m_Group], m_StartConfig, m_Round);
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
            string layoutId = ResearchStudyV4Rules.GetLayoutId(Groups[m_Group], m_StartConfig, m_Round);
            string selection = Groups[m_Group] + " / S" + m_StartConfig + " / R" + m_Round + " / " + layoutId;
            m_Title.text = "Study V4  |  " + selection +
                (busy ? "  [waiting]" : "") + (m_Expanded ? "     [-]" : "     [+]");
            m_LoadLabel.text = "Load " + layoutId + " / New Round";
            m_RestartLabel.text = researchActive ? "Restart Current Round" : "Restore Current Layout";
            m_Load.interactable = available && !busy;
            m_Restart.interactable = available && !busy;
            m_Restore.interactable = available && !busy;
            for (int i = 0; i < m_GroupButtons.Length; ++i)
            {
                m_GroupButtons[i].interactable = !busy;
                m_GroupButtons[i].image.color = i == m_Group ? SelectedColor : NormalColor;
            }
            for (int i = 0; i < m_StartConfigButtons.Length; ++i)
            {
                m_StartConfigButtons[i].interactable = !busy;
                m_StartConfigButtons[i].image.color = i + 1 == m_StartConfig ? SelectedColor : NormalColor;
            }
            for (int i = 0; i < m_RoundButtons.Length; ++i)
            {
                m_RoundButtons[i].interactable = !busy;
                m_RoundButtons[i].image.color = i + 1 == m_Round ? SelectedColor : NormalColor;
            }

            m_Help.text = researchActive
                ? "Load / Restart clears eight counts and basket. F keeps one layout; G changes layout by round."
                : "Select a layout, then Load. F keeps one mapping; G changes it by round. Restore Original uses the authored scene.";

            string status = MainLogicSystem.ProductLayoutStatus;
            if (string.IsNullOrWhiteSpace(status))
                status = busy ? "Waiting for Quest confirmation..." :
                    available ? "Choose a layout, then Load. Restore Original uses the authored scene." :
                    "Waiting for scene and Quest readiness...";
            // Button selection is deliberately separate from application.  A
            // round button only changes the pending protocol parameters; the
            // scene and the Quest list change after Load completes the
            // handshake.  Show both values so a title such as R2 cannot be
            // mistaken for a scene that is already active.
            string appliedId = MainLogicSystem.ProductLayoutId;
            string applyState = appliedId == layoutId
                ? "Selected/applied: " + layoutId
                : "Selected: " + layoutId + " | applied: " + appliedId + ". Click Load.";
            // Backend status is authoritative: a click must never claim that
            // both endpoints applied a layout before the Quest acknowledgement.
            m_Status.text = applyState + "\n" + status;
            m_Status.color = busy ? new Color(1f, .80f, .35f) : Color.white;
        }

        private void Build(RectTransform parent)
        {
            m_Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Root = NewObject(parent, "FixedProductLayoutPanel", typeof(Image));
            m_Rect = (RectTransform)m_Root.transform;
            m_Root.GetComponent<Image>().color = new Color(.025f, .07f, .10f, .97f);

            Button header = MakeButton(m_Root.transform, "Header", "Study V4 Layout", 0f, 0f,
                Width, HeaderHeight, () => SetExpanded(!m_Expanded));
            m_Title = header.GetComponentInChildren<Text>();
            m_Title.fontSize = 19;
            m_Title.alignment = TextAnchor.MiddleLeft;
            SetRect(m_Title.rectTransform, 12f, 0f, Width - 24f, HeaderHeight);

            m_Content = NewObject(m_Root.transform, "Controls");
            RectTransform contentRect = (RectTransform)m_Content.transform;
            SetRect(contentRect, 0f, HeaderHeight, Width, ExpandedHeight - HeaderHeight);

            MakeText(m_Content.transform, "GroupLabel", "Group", 12f, 8f, 100f, 30f, 17);
            MakeText(m_Content.transform, "StartConfigLabel", "Start", 12f, 46f, 100f, 30f, 17);
            MakeText(m_Content.transform, "RoundLabel", "Round", 12f, 84f, 100f, 30f, 17);
            for (int i = 0; i < m_GroupButtons.Length; ++i)
            {
                int index = i;
                m_GroupButtons[i] = MakeButton(m_Content.transform,
                    "Group" + i, Groups[i],
                    116f + i * 86f, 8f, 78f, 30f, () => SelectGroup(index));
            }
            for (int i = 0; i < m_StartConfigButtons.Length; ++i)
            {
                int startConfig = i + 1;
                m_StartConfigButtons[i] = MakeButton(m_Content.transform,
                    "StartConfig" + startConfig, startConfig.ToString(),
                    116f + i * 64f, 46f, 56f, 30f, () => SelectStartConfig(startConfig));
            }
            for (int i = 0; i < m_RoundButtons.Length; ++i)
            {
                int round = i + 1;
                m_RoundButtons[i] = MakeButton(m_Content.transform,
                    "Round" + round, round.ToString(),
                    116f + i * 64f, 84f, 56f, 30f, () => SelectRound(round));
            }

            m_Load = MakeButton(m_Content.transform, "Load", "Load L1 / New Round", 12f, 124f,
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
            m_Status = MakeText(m_Content.transform, "Status", "", 12f, 246f, 358f, 68f, 16);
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
