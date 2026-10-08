// ===================================================
// Copyright ©. All rights reserved.
// Author：ASSJ
// CreateTime：2024/8/27 11:12:16
// Version: v1.0
// Description：货物
// ===================================================
using System.Collections;
using GameMain;
using Mirror;
#if DEBUG_PRODUCT2
using UnityEditor;
# endif
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// 货物
    /// </summary>
    public class Product : NetworkBehaviour
    {

        // Product prefabs use a dynamic Rigidbody on Quest so that they can be
        // grabbed and thrown. During a network respawn, however, the prefab can
        // receive a physics tick before its authoritative spawn pose arrives.
        // Keep that short window deterministic, then restore the prefab settings.
        private const float SpawnStabilizationDuration = 1.0f;
        private Coroutine m_SpawnStabilizationCoroutine;

        #region 配置

        [SyncVar]
        private int m_Id;

        public int Id => m_Id;

        /// <summary>
        /// 货物价格
        /// </summary>
        private float m_Price;

        /// <summary>
        /// 货物价格
        /// </summary>
        public float Price => m_Price;

        /// <summary>
        /// 配置
        /// </summary>
        /// <param name="id"></param>
        /// <param name="price"></param>
        public void Setup(int? id, float price)
        {
            if (id != null)
            {
                m_Id = id.Value;
            }
            m_Price = price;
        }

        #endregion

        #region Mirror

        public override void OnStartClient()
        {
            if (isServer)
            {
                return;
            }

            StartSpawnStabilization();
            // TODO 工期关系，暂时所有商品都被最近连接的客户端获取所有权，仅适用单一客户端的情况，后期需要修改。
            // 输出日志
            Log.Debug($"商品((id:{m_Id}){gameObject.name})({netId})获取网络所有权");
            // 客户端开始时，获取商品的网络所有权
            GameModule.Event.Fire(AssignNetObjOwnerEventArgs.EventId, AssignNetObjOwnerEventArgs.Create(netIdentity));
        }

        public override void OnStopClient()
        {
            if (m_SpawnStabilizationCoroutine != null)
            {
                StopCoroutine(m_SpawnStabilizationCoroutine);
                m_SpawnStabilizationCoroutine = null;
            }
            if (isServer)
            {
                return;
            }
            // 输出日志
            Log.Debug($"商品((id:{m_Id}){gameObject.name})({netId})释放网络所有权");
            // NetworkServer.Destroy 会在服务端自动清理权限。此时 Mirror 客户端已经
            // 将商品从 spawned 表移除，不能再发送带旧 NetworkIdentity 的 Command；
            // 否则服务端反序列化得到 null，可能因异常断开 Quest。
        }

        #endregion

        private void StartSpawnStabilization()
        {
            if (m_SpawnStabilizationCoroutine != null)
            {
                StopCoroutine(m_SpawnStabilizationCoroutine);
            }

            m_SpawnStabilizationCoroutine = StartCoroutine(SpawnStabilizationRoutine());
        }

        private IEnumerator SpawnStabilizationRoutine()
        {
            var rigidbodies = GetComponentsInChildren<Rigidbody>(true);
            if (rigidbodies == null || rigidbodies.Length == 0)
            {
                m_SpawnStabilizationCoroutine = null;
                yield break;
            }

            var originalKinematic = new bool[rigidbodies.Length];
            var originalUseGravity = new bool[rigidbodies.Length];
            for (int index = 0; index < rigidbodies.Length; index++)
            {
                var rigidbody = rigidbodies[index];
                if (rigidbody == null)
                {
                    continue;
                }

                originalKinematic[index] = rigidbody.isKinematic;
                originalUseGravity[index] = rigidbody.useGravity;
                rigidbody.velocity = Vector3.zero;
                rigidbody.angularVelocity = Vector3.zero;
                rigidbody.isKinematic = true;
                rigidbody.useGravity = false;
            }
            yield return new WaitForSecondsRealtime(SpawnStabilizationDuration);

            if (this == null)
            {
                yield break;
            }

            for (int index = 0; index < rigidbodies.Length; index++)
            {
                var rigidbody = rigidbodies[index];
                if (rigidbody == null)
                {
                    continue;
                }

                rigidbody.velocity = Vector3.zero;
                rigidbody.angularVelocity = Vector3.zero;
                rigidbody.isKinematic = originalKinematic[index];
                rigidbody.useGravity = originalUseGravity[index];
            }

            m_SpawnStabilizationCoroutine = null;
        }

        #region U3D
#if DEBUG_PRODUCT

        private Vector3 m_StartPos;

        [Header("Debug")]

        private int m_ProductId = 465;

        public Vector3 m_EndPos = new Vector3(-1.126518f, 1.086f, 1.540711f);

        public float m_Speed = 0.5f;

        private Rigidbody m_Rigidbody;

        private bool m_IsForword = false;

        private void Start()
        {
            if (!isServer)
            {
                // 记录当前位置
                m_StartPos = transform.position;
                // 获取刚体组件
                m_Rigidbody = GetComponent<Rigidbody>();
            }
        }

        private void Update()
        {
            if (!isServer && m_ProductId == m_Id && isOwned)
            {
                // 
                if (null != m_Rigidbody && !m_Rigidbody.isKinematic)
                {
                    m_Rigidbody.isKinematic = true;
                }
                // 移动到目标点，再移动到起始点
                if (m_IsForword)
                {
                    transform.position = Vector3.MoveTowards(transform.position, m_EndPos, m_Speed * Time.deltaTime);
                }
                else
                {
                    transform.position = Vector3.MoveTowards(transform.position, m_StartPos, m_Speed * Time.deltaTime);
                }
                // 
                if (transform.position == m_EndPos)
                {
                    m_IsForword = false;
                }
                if (transform.position == m_StartPos)
                {
                    m_IsForword = true;
                }
            }
        }

#endif
        private void OnCollisionEnter(Collision collision)
        {
            // 输出日志
            Log.Debug($"商品((id:{m_Id}){gameObject.name})({netId})与{collision.gameObject.name}碰撞");
            // 如果碰撞对象的父对象是Capsules，则暂停编辑器播放
#if DEBUG_PRODUCT2
            var parentObj = collision.gameObject.transform.parent;
            if (parentObj != null && parentObj.name == "Capsules")
            {
                // 输出日志
                Log.Debug($"手{collision.gameObject.name}(位置：{collision.transform.position})(父级：{parentObj.parent.name})撞到" +
                    $"商品((id:{m_Id}){gameObject.name})({netId})的{collision.GetContact(0).point}地方了！");
                EditorApplication.isPaused = true;
            } 
#endif
        }

        #endregion

        private void OnEnable()
        {
            if (ProductMovementRecorder.Instance != null)
            {
                ProductMovementRecorder.Instance.RegisterProduct(this);
            }
        }

        private void OnDisable()
        {
            if (ProductMovementRecorder.Instance != null)
            {
                ProductMovementRecorder.Instance.UnregisterProduct(this);
            }
        }

    }
}
