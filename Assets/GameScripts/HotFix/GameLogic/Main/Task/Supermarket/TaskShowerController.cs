using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Cysharp.Threading.Tasks;
using System.Threading.Tasks;

namespace GameLogic.Supermarket
{
    public class TaskShowerController : MonoBehaviour
    {
        [Tooltip("任务根节点")]
        public GameObject m_Root;

        /// <summary>
        /// 任务ID
        /// </summary>
        public int m_TaskID { get; set; }

        #region 进度

        [Tooltip("任务进度显示")]
        public TextMeshProUGUI m_CurrentProgressShower; // 当前完成个数

        /// <summary>
        /// 当前进度
        /// </summary>
        //[SyncVar(hook = nameof(OnCurProgressChanged))]
        int m_CurProgressValue = 0;

        /// <summary>
        /// 当前进度变化时
        /// </summary>
        /// <param name="oldValue"></param>
        /// <param name="newValue"></param>
        private void OnCurProgressChanged(int oldValue, int newValue)
        {
            if (Mathf.Abs(newValue - oldValue) > Mathf.Epsilon)
            {
                SetProgress(m_CurProgressValue, m_TotalProgressValue);
            }
        }

        /// <summary>
        /// 总进度
        /// </summary>
        //[SyncVar(hook = nameof(OnTotalProgressChanged))]
        int m_TotalProgressValue = 0;

        /// <summary>
        /// 总进度变化时
        /// </summary>
        private void OnTotalProgressChanged(int oldValue, int newValue)
        {
            if (Mathf.Abs(newValue - oldValue) > Mathf.Epsilon)
            {
                SetProgress(m_CurProgressValue, m_TotalProgressValue);
            }
        }

        /// <summary>
        /// 设置任务进度
        /// </summary>
        public void SetProgress(int currentValue, int totalValue)
        {
            ConfigureCueRegions();
            // 记录进度
            m_CurProgressValue = currentValue;
            m_TotalProgressValue = totalValue;

#if MANAGER_SERVER
            // 显示进度
            m_CurrentProgressShower.text = $"{currentValue}/ {totalValue}";

            // 样式调整
            if (currentValue == 0)
            {
                m_CurrentProgressShower.color = Color.white;
                m_CurrentProgressShower.fontStyle = FontStyles.Normal;
            }
            else if (currentValue == totalValue)
            {
                // 设置为绿色
                m_CurrentProgressShower.color = Color.green;
                m_CurrentProgressShower.fontStyle = FontStyles.Normal;
            }
            else
            {
                m_CurrentProgressShower.color = Color.blue;
                m_CurrentProgressShower.fontStyle = FontStyles.Bold;
            }
#else
            // 客户端不显示进度文本
            m_CurrentProgressShower.text = "";
#endif
        }

        // The compact eight-card manager grid used percentage-based image
        // anchors that overlapped 0/1. Reserve a fixed progress band on both
        // endpoints, leaving the remaining region for the complete silhouette.
        private void ConfigureCueRegions()
        {
            if (m_CurrentProgressShower == null || m_ProductImgShower == null) return;
#if MANAGER_SERVER
            const float progressHeight = 22f;
            m_CurrentProgressShower.fontSize = 18f;
#else
            const float progressHeight = 33f;
            m_CurrentProgressShower.fontSize = 25f;
#endif
            RectTransform progress = m_CurrentProgressShower.rectTransform;
            progress.anchorMin = new Vector2(0f, 0f);
            progress.anchorMax = new Vector2(1f, 0f);
            progress.pivot = new Vector2(.5f, 0f);
            progress.anchoredPosition = Vector2.zero;
            progress.sizeDelta = new Vector2(0f, progressHeight);
            RectTransform picture = m_ProductImgShower.rectTransform;
            picture.anchorMin = new Vector2(picture.anchorMin.x, 0f);
            picture.anchorMax = new Vector2(picture.anchorMax.x, 1f);
            picture.offsetMin = new Vector2(picture.offsetMin.x, progressHeight + 4f);
            picture.offsetMax = new Vector2(picture.offsetMax.x, -8f);
#if !MANAGER_SERVER
            if (ResearchStudyV4Rules.GetTargetDefinitionIndex(m_TaskID) >= 0)
            {
                // A single Quest target can use the full card width. Reserve
                // the upper 50 px for the existing 43 px completion Toggle and
                // the lower progress band so neither overlays the package.
                picture.anchorMin = Vector2.zero;
                picture.anchorMax = Vector2.one;
                picture.offsetMin = new Vector2(8f, progressHeight + 4f);
                picture.offsetMax = new Vector2(-8f, -50f);
            }
#endif
            m_ProductImgShower.preserveAspect = true;
        }

        #endregion

        #region 状态

        /// <summary>
        /// 任务状态图片
        /// </summary>
        public ETaskStatus Status { get; set; }

        #endregion

        #region 完成状态

        [Tooltip("任务完成状态图片")]
        [SerializeField]
        private Toggle m_CompletedStatus;   // 任务已完成（显示时，未完成隐藏）

        /// <summary>
        /// 任务完成状态
        /// </summary>
        //[SyncVar(hook = nameof(OnCompletedStatusChanged))]
        bool m_IsCompleted = false;

        /// <summary>
        /// 任务完成状态变化时
        /// </summary>
        /// <param name="oldValue"></param>
        /// <param name="newValue"></param>
        private void OnCompletedStatusChanged(bool oldValue, bool newValue)
        {
            if (oldValue != newValue)
            {
                SetCompletedStatus(newValue);
            }
        }

        /// <summary>
        /// 设置任务完成状态
        /// </summary>
        /// <param name="isCompleted"></param>
        public void SetCompletedStatus(bool isCompleted)
        {
            m_IsCompleted = isCompleted;

            // 设置显示
#if !MANAGER_SERVER
            if (ResearchStudyV4Rules.GetTargetDefinitionIndex(m_TaskID) >= 0)
#endif
            m_CompletedStatus.isOn = isCompleted;
        }

        /// <summary>
        /// Shows a failed ordered-study target on the PC list.  The authored
        /// prefab already has a compact progress/status text, so using that
        /// reserved band for a red X avoids changing the prefab hierarchy and
        /// keeps Quest's single-current-card layout unchanged.
        /// </summary>
        public void SetFailedStatus(bool failed)
        {
#if MANAGER_SERVER
            if (m_CurrentProgressShower == null) return;
            if (failed)
            {
                m_CurrentProgressShower.text = "X";
                m_CurrentProgressShower.color = Color.red;
                m_CurrentProgressShower.fontStyle = FontStyles.Bold;
            }
#endif
        }

        /// <summary>
        /// 完成状态
        /// </summary>
#if MANAGER_SERVER
        public bool IsCompleted => m_CompletedStatus.isOn;
#else
        public bool IsCompleted => m_IsCompleted;
#endif

        #endregion

        #region 图片

        [Tooltip("任务图片显示")]
        public Image m_ProductImgShower;

        /// <summary>
        /// 图片URL
        /// </summary>
        //[SyncVar(hook = nameof(OnImageURLChanged))]
        private string m_ImageURL;

        /// <summary>
        /// 图片
        /// </summary>
        private Sprite m_Image;
        private int m_ImageLoadGeneration;

        /// <summary>
        /// 图片URL变化时
        /// </summary>
        /// <param name="oldValue"></param>
        /// <param name="newValue"></param>
        private void OnImageURLChanged(string oldValue, string newValue)
        {
            if (oldValue != newValue)
            {
                _ = SetImage(newValue);
            }
        }

        /// <summary>Load the latest round's icon; a previous async completion may never overwrite it.</summary>
        public async Task SetImage(string url)
        {
            if (m_ImageURL == url) return;
            int generation = ++m_ImageLoadGeneration;
            m_ImageURL = url;
            Sprite previous = m_Image;
            m_Image = null;
            if (m_ProductImgShower != null) m_ProductImgShower.sprite = null;
            if (previous != null) GameModule.Resource.UnloadAsset(previous);
            if (string.IsNullOrEmpty(url)) return;

            Sprite loaded = await GameModule.Resource.LoadAssetAsync<Sprite>(url);
            if (this == null || generation != m_ImageLoadGeneration || m_ImageURL != url || m_ProductImgShower == null)
            {
                if (loaded != null) GameModule.Resource.UnloadAsset(loaded);
                return;
            }
            m_Image = loaded;
            m_ProductImgShower.sprite = loaded;
            m_ProductImgShower.preserveAspect = true;
        }

        #endregion

        #region U3D

        private void OnDestroy()
        {
            ++m_ImageLoadGeneration;
            if (m_Image != null) GameModule.Resource.UnloadAsset(m_Image);
            m_Image = null;
        }

        #endregion
    }
}
