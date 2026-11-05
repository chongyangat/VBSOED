// ===================================================
// Copyright ©. All rights reserved.
// Author：ASSJ
// CreateTime：2025/1/6 19:24:11
// Version: v1.0
// Description：购物篮
// ===================================================

using GameLogic;
using System.Collections.Generic;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace VBSOED
{
    /// <summary>
    /// 购物篮
    /// </summary>
    public class ShoppingBasket : MonoBehaviour
    {

        #region 数量

        //[Tooltip("数量")]
        //[SerializeField]
        //private TextMeshPro m_GoodTotalAmountShower;

        /// <summary>
        /// 总数量
        /// </summary>
        //private int m_GoodTotalAmount;

        ///// <summary>
        ///// 更新总数量
        ///// </summary>
        //private void UpdateTotalAmount()
        //{
        //    //m_GoodTotalAmountShower.text = $"{m_GoodTotalAmount}个";
        //} 

        #endregion

        [Tooltip("购物篮扫描器")]
        [SerializeField]
        private ShoppingBasketScanner m_ShoppingBasketScanner;

        [Tooltip("收银机")]
        [SerializeField]
        private CashRegister m_CashRegister;

        #region 商品

        /// <summary>
        /// 已在购物篮且已扫码商品
        /// </summary>
        private Dictionary<int, GameObject> m_ScannedProdsInBasket = new ();

        ///<summary>
        /// 添加商品
        /// </summary>
        /// <param name="product">商品</param>
        /// <returns></returns>
        public bool AddGood(Product product)
        {
            if (product == null || !MainLogicSystem.ShoppingRoundInputAllowed) return false;
            // 判断是否已经添加过该商品
            if (m_ScannedProdsInBasket.ContainsKey(product.Id))
            {
                Debug.LogWarning($"该商品((id:{product.Id}){product.name})已经添加过");
                return false;
            }
            // 判断商品是否已经扫码
            if (!m_CashRegister.IsScanned(product.Id))
            {
                Debug.LogWarning($"该商品((id:{product.Id}){product.name})未扫码");
                return false;
            }
            // 获得商品
            //m_TaskSys.PickedProduct(product.name);
            // 此处应该传入任务ID，而不是商品ID
#if !MANAGER_SERVER
            // For one-per-SKU research tasks, extra identical copies must not
            // turn a still-satisfied task incomplete when one copy is removed.
            bool isCurrentTarget = TaskSystem.Instance.TryGetCurrentStudyTarget(out TaskVo currentTarget)
                && currentTarget.MatchesTarget(product.Id);
            int taskId = TaskSystem.Instance.GetActiveResearchTaskId(product.Id);
            bool creditProgress = !MainLogicSystem.ResearchProductLayoutActive
                || (isCurrentTarget && taskId >= 0 && !ContainsResearchTask(taskId));
#endif
            // 计算
            // m_GoodTotalAmount++;
            // 添加到购物篮
            m_ScannedProdsInBasket.Add(product.Id, product.gameObject);
#if !MANAGER_SERVER
            // Store before sending: an immediate server/host acknowledgement may
            // clear these references as it automatically advances the V4 queue.
            if (creditProgress)
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().UpdateTaskProgressByProduct(product.Id, 1);
#endif
            // 更新UI
            // UpdateTotalAmount();

            return true;
        }

        /// <summary>
        /// Returns one wrong product currently waiting in the scanned basket.
        /// Correct ordered-study products auto-advance when they enter the
        /// basket; a wrong product remains until the settlement interaction,
        /// where it is recorded as a failed task.
        /// </summary>
        public bool TryGetResearchFailureProduct(out int wrongProductId)
        {
            wrongProductId = -1;
            if (!MainLogicSystem.ResearchProductLayoutActive || !TaskSystem.Instance.IsOrderedStudy
                || !TaskSystem.Instance.TryGetCurrentStudyTarget(out TaskVo current))
                return false;

            foreach (int productId in m_ScannedProdsInBasket.Keys)
            {
                if (!current.MatchesTarget(productId))
                {
                    wrongProductId = productId;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 移除商品
        /// </summary>
        /// <param name="product"></param>
        private void RemoveProduct(Product product)
        {
            if (product == null || !MainLogicSystem.ShoppingRoundInputAllowed) return;
            // 判断是否已经添加过该商品
            if (!m_ScannedProdsInBasket.ContainsKey(product.Id))
            {
                Debug.LogWarning($"该商品((id:{product.Id}){product.name})未添加过");
                return;
            }
            // 同名但非同对象
            if (m_ScannedProdsInBasket[product.Id] != product.gameObject)
            {
                Debug.LogWarning($"该商品((id:{product.Id}){product.name})虽与添加过的商品同名，但非该对象，忽略。");
                return;
            }
            //m_TaskSys.UnpickedProduct(product.name);
            // 移除
            m_ScannedProdsInBasket.Remove(product.Id);
#if !MANAGER_SERVER
            int taskId = TaskSystem.Instance.GetActiveResearchTaskId(product.Id);
            if (!MainLogicSystem.ResearchProductLayoutActive || (taskId >= 0 && !ContainsResearchTask(taskId)))
                GameEvent.EventMgr.GetInterface<ITaskLogicEvent>().UpdateTaskProgressByProduct(product.Id, -1);
#endif
        }

#if !MANAGER_SERVER
        private bool ContainsResearchTask(int taskId)
        {
            foreach (int productId in m_ScannedProdsInBasket.Keys)
                if (TaskSystem.Instance.GetActiveResearchTaskId(productId) == taskId) return true;
            return false;
        }
#endif

        /// <summary>
        /// 清空商品
        /// </summary>
        public void ClearGoods()
        {
            if (!MainLogicSystem.ShoppingRoundInputAllowed || MainLogicSystem.ResearchProductLayoutActive) return;
            // 销毁
            foreach (var item in m_ScannedProdsInBasket.Values)
            {
                Destroy(item);
            }
            // 清空
            m_ScannedProdsInBasket.Clear();
        }

        // Layout commit owns network object replacement. Clear only the old
        // references, without destroying new stock or emitting progress events.
        public void ClearRoundReferences()
        {
            m_ScannedProdsInBasket.Clear();
        }

        /// <summary>
        /// 获取已扫码商品数量
        /// </summary>
        /// <returns></returns>
        public int GetScannedProductCount()
        {
            return m_ScannedProdsInBasket.Count;
        }

        #endregion

        #region U3D

        private void OnEnable()
        {
            m_ShoppingBasketScanner.OnAddProduct += AddGood;
            m_ShoppingBasketScanner.OnRemoveProduct += RemoveProduct;
            // 注册清理购物篮事件
            GameEvent.AddEventListener(IActorLogicEvent_Event.ClearShoppingBasket, ClearGoods);
        }

        private void OnDisable()
        {
            m_ShoppingBasketScanner.OnAddProduct -= AddGood;
            m_ShoppingBasketScanner.OnRemoveProduct -= RemoveProduct;
            // 注销清理购物篮事件
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.ClearShoppingBasket, ClearGoods);
        }

        #endregion
    }

}
