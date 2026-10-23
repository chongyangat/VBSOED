using System;
using System.Threading;
using System.Threading.Tasks;
using GameMain;
using Mirror;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>
    /// PC setup-screen entry for starting the Quest application before selecting a
    /// scene. The ADB work runs off the Unity thread; the panel only applies the
    /// result during Update.
    /// </summary>
    public sealed class ManagerQuestApplicationLaunchPanel : MonoBehaviour
    {
#if MANAGER_SERVER
        private GameObject m_Root;
        private RectTransform m_Rect;
        private TMP_FontAsset m_Font;
        private Button m_Launch;
        private TextMeshProUGUI m_Status;
        private bool m_Open;
        private float m_NextRefresh;
        private QuestApplicationLauncherAdb m_Backend;
        private CancellationTokenSource m_Cancellation;
        private Task<QuestApplicationLaunchResult> m_Pending;
#endif

        public void Open(TMP_FontAsset font)
        {
#if MANAGER_SERVER
            m_Font = font;
            if (m_Root == null) Build();
            m_Open = true;
            m_Root.SetActive(true);
            m_Root.transform.SetAsLastSibling();
            Refresh();
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            m_Open = false;
            if (m_Cancellation != null) m_Cancellation.Cancel();
            m_Cancellation?.Dispose();
            m_Cancellation = null;
            m_Pending = null;
            if (m_Root != null) m_Root.SetActive(false);
#endif
        }

#if MANAGER_SERVER
        private void OnDisable() { Close(); }
        private void OnDestroy() { Close(); }

        private void Update()
        {
            if (!m_Open) return;
            if (m_Pending != null && m_Pending.IsCompleted)
            {
                Task<QuestApplicationLaunchResult> completed = m_Pending;
                m_Pending = null;
                m_Cancellation?.Dispose();
                m_Cancellation = null;
                try
                {
                    QuestApplicationLaunchResult result = completed.GetAwaiter().GetResult();
                    if (result.Success) Debug.Log("[QuestLauncher] " + result.Message + " device=" + result.Serial);
                    else Debug.LogError("[QuestLauncher] " + result.Message);
                    m_Status.text = result.Success
                        ? result.Message + "（设备：" + result.Serial + "）"
                        : "启动失败：" + result.Message;
                }
                catch (OperationCanceledException)
                {
                    m_Status.text = "启动请求已取消。";
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                    m_Status.text = "启动失败：" + error.Message;
                }
                m_Launch.interactable = true;
            }
            if (Time.unscaledTime < m_NextRefresh) return;
            m_NextRefresh = Time.unscaledTime + 0.2f;
            if (m_Pending == null) m_Launch.interactable = true;
        }

        private void LaunchQuestApplication()
        {
            if (m_Pending != null && !m_Pending.IsCompleted) return;
            if (!NetworkServer.active)
            {
                m_Status.text = "PC Host 尚未成功启动，暂不启动 Quest。请先退出重复的 Unity/PC 管理端实例后重试。";
                return;
            }
            m_Launch.interactable = false;
            m_Status.text = "正在检查 ADB 连接并识别 Quest Pro…";
            m_Cancellation?.Dispose();
            m_Cancellation = new CancellationTokenSource();
            m_Backend = m_Backend ?? CreateBackend();
            m_Pending = m_Backend.LaunchAsync(m_Cancellation.Token);
        }

        private static QuestApplicationLauncherAdb CreateBackend()
        {
            string dataPath = Application.dataPath;
            string applicationRoot = System.IO.Directory.GetParent(dataPath)?.FullName;
            return new QuestApplicationLauncherAdb(new[] { dataPath, applicationRoot });
        }

        private void Refresh()
        {
            if (m_Root == null || m_Status == null) return;
            if (m_Pending == null)
                m_Status.text = "进入场景前启动 Quest Pro；点击后将自动检查 USB 调试和设备状态。";
        }

        private void Build()
        {
            m_Root = new GameObject("QuestApplicationLaunchPanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            m_Root.layer = gameObject.layer;
            m_Root.transform.SetParent(transform, false);
            m_Rect = (RectTransform)m_Root.transform;
            m_Rect.anchorMin = m_Rect.anchorMax = m_Rect.pivot = new Vector2(0f, 0f);
            m_Rect.anchoredPosition = new Vector2(34f, 28f);
            m_Rect.sizeDelta = new Vector2(470f, 92f);
            m_Root.GetComponent<Image>().color = new Color(0.025f, 0.065f, 0.11f, 0.98f);

            m_Launch = MakeButton(m_Root.transform, "LaunchQuestApplication", "启动 Quest 程序",
                new Vector2(10f, 48f), new Vector2(205f, 36f), LaunchQuestApplication);
            m_Status = MakeText(m_Root.transform, "Status", "",
                new Vector2(10f, 8f), new Vector2(450f, 32f), 16f);
            m_Status.enableAutoSizing = true;
            m_Status.fontSizeMin = 12f;
            m_Status.fontSizeMax = 16f;
            m_Status.overflowMode = TextOverflowModes.Ellipsis;
        }

        private Button MakeButton(Transform parent, string name, string text, Vector2 position,
            Vector2 size, Action action)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            Image image = child.GetComponent<Image>();
            image.color = new Color(0.10f, 0.31f, 0.40f);
            Button button = child.GetComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => action());
            TextMeshProUGUI label = MakeText(child.transform, "Text", text,
                new Vector2(5f, 2f), size - new Vector2(10f, 4f), 19f);
            label.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private TextMeshProUGUI MakeText(Transform parent, string name, string text,
            Vector2 position, Vector2 size, float fontSize)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.layer = gameObject.layer;
            child.transform.SetParent(parent, false);
            SetRect((RectTransform)child.transform, position, size);
            TextMeshProUGUI label = child.GetComponent<TextMeshProUGUI>();
            if (m_Font != null) label.font = m_Font;
            label.fontSize = fontSize;
            label.text = text;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = true;
            label.raycastTarget = false;
            return label;
        }

        private static void SetRect(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }
#endif
    }
}
