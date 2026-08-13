using GameFramework.Event;
using Mirror;
using UnityEngine;
using UnityGameFramework.Runtime;

namespace GameMain
{
    /// <summary>
    /// 虚拟玩家控制器
    /// </summary>
    public class VirtualPlayerControllor : NetworkBehaviour
    {
        #region 网络同步状态改变

        /// <summary>
        /// 网络同步状态改变
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnNetSyncStateWillChange(object sender, GameEventArgs e)
        {
            var ne = (NetSyncStateWillChangeEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (!isLocalPlayer)
            {
                return;
            }
            if (!ne.IsInGameScene)
            {
                return;
            }
            // 输出日志
            Log.Info($"网络同步状态将改变:{ne.StateName} {ne.State}");
            // 如果ne.UserData不为空，则序列化为Json字符串，网络同步不支持传输object类型
            string userData = "";
            if (ne.UserData != null && ne.UserData is not string)
            {
                userData = JsonUtility.ToJson(ne.UserData);
            }
            switch (ne.CallState)
            {
                case ECallState.CMD:
                    CmdNetSyncStateChange(ne.StateName, ne.State, userData);
                    break;
                case ECallState.CLIENT_RPC:
                    RpcNetSyncStateChange(ne.StateName, ne.State, userData);
                    break;
                default:
                    // 输出日志
                    Log.Warning($"未知的网络同步状态改变调用方式:{ne.CallState}");
                    return;
            }
        }

        /// <summary>
        /// 设置网络同步状态
        /// </summary>
        /// <param name="stateName"></param>
        /// <param name="state"></param>
        /// <param name="data"></param>
        [Command]
        void CmdNetSyncStateChange(string stateName, string state, string data)
        {
            // 输出日志
            Log.Info($"网络同步状态已改变:{stateName} {state} {data}");
            // 触发事件
            GameModule.Event.Fire(NetSyncStateChangedEventArgs.EventId, NetSyncStateChangedEventArgs.Create(stateName, state, data));
        }

        /// <summary>
        /// 设置网络同步状态
        /// </summary>
        /// <param name="stateName"></param>
        /// <param name="state"></param>
        /// <param name="data"></param>
        [ClientRpc]
        void RpcNetSyncStateChange(string stateName, string state, string data)
        {
            // 输出日志
            Log.Info($"网络同步状态已改变:{stateName} {state} {data}");
            // 
            GameModule.Event.Fire(NetSyncStateChangedEventArgs.EventId, NetSyncStateChangedEventArgs.Create(stateName, state, data));
        }

        #endregion

        #region 生成网络物体

        /// <summary>
        /// 生成网络物体
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnCreateNetObj(object sender, GameEventArgs e)
        {
            var ne = (CreateNetObjEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (!isLocalPlayer)
            {
                return;
            }
            // TODO: ObjPrefab未生成，不能序列化，传过去。
            CmdCreateNetObj(ne.ObjPrefab);
        }

        /// <summary>
        /// 生成网络物体
        /// </summary>
        /// <param name="netObjPrefab"></param>
        [Command]
        void CmdCreateNetObj(GameObject netObjPrefab)
        {
            NetworkServer.Spawn(netObjPrefab, connectionToClient);
        }

        #endregion

        #region 客户端就绪状态

        private void OnClientReadyChanged(object sender, GameEventArgs e)
        {
            var ne = (ClientReadyChangedEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (!isLocalPlayer)
            {
                return;
            }
            // 输出日志 
            Debug.Log($"OnClientReadyChanged:{ne.IsReady}");
            //
            CmdSetCleintReady(ne.IsReady);
        }

        [Command]
        void CmdSetCleintReady(bool isReady)
        {
            // 输出日志
            Debug.Log($"CmdSetCleintReady:{isReady}");
            if (isReady)
            {
                NetworkServer.SetClientReady(connectionToClient);
            }
            else
            {
                NetworkServer.SetClientNotReady(connectionToClient);
            }
        }

        #endregion

        #region 网络物体权限分配

        private void OnReassignNetObjOwner(object sender, GameEventArgs e)
        {
            var ne = (AssignNetObjOwnerEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (!isLocalPlayer)
            {
                return;
            }
            CmdReassignNetObjOwner(ne.NetID);
        }

        private void OnRemoveNetObjOwner(object sender, GameEventArgs e)
        {
            var ne = (RemoveNetObjOwnerEventArgs)e;
            if (ne == null)
            {
                return;
            }
            if (!isLocalPlayer)
            {
                return;
            }
            CmdRemoveNetObjOwner(ne.NetID);
        }

        ///<summary>
        /// 重新分配网络物体所有者
        /// </summary>
        /// <param name="objId"></param>
        [Command]
        void CmdReassignNetObjOwner(NetworkIdentity objId)
        {
            objId.AssignClientAuthority(connectionToClient);
            // 输出日志
            Debug.Log("Reassign authority to network object " + objId + " for client " + connectionToClient);
        }

        ///<summary>
        /// 移除网络物体所有者
        /// </summary>
        /// <param name="objId"></param>
        [Command]
        void CmdRemoveNetObjOwner(NetworkIdentity objId)
        {
            objId.RemoveClientAuthority();
            // 输出日志
            Debug.Log("Remove authority from network object " + objId);
        }

        #endregion

        #region 同步位置

        /// <summary>
        /// 头显的朝向（欧拉角）
        /// </summary>
        [SyncVar]
        private Vector3 m_PlayerDir;

        /// <summary>
        /// 头显的朝向（欧拉角）
        /// </summary>
        public Vector3 PlayerDir => m_PlayerDir;

#if MANAGER_SERVER
        /// <summary>
        /// 更新头显方位
        /// </summary>
        private void UpdateHDMPosDir()
        {
            GameModule.Event.Fire(UpdateHMDInfoEventArgs.EventId, 
                // 自身的位置就是用户端HMD同步过来的数据
                UpdateHMDInfoEventArgs.Create(transform.position, m_PlayerDir));
        }
#else
        /// <summary>
        /// 角色对象（头显两眼中间的位置）
        /// </summary>
        private Transform m_PlayerTransform;

        /// <summary>
        /// 同步位置
        /// </summary>
        private void UpdateByPlayer()
        {
            if (m_PlayerTransform == null)
            {
                return;
            }
            // 同步位置
            transform.position = m_PlayerTransform.position;
            // 只同步Y轴旋转（因如果全同步，当用户戴着头显抬头时，胶囊的底部会翘起来，导致产生预期半径外的碰撞）
            transform.rotation = Quaternion.Euler(
                transform.eulerAngles.x, m_PlayerTransform.eulerAngles.y,
                transform.eulerAngles.z);
            // 同步朝向数据
            m_PlayerDir = m_PlayerTransform.rotation.eulerAngles;
        }
#endif

            #endregion

            #region Mirror

        public override void OnStartAuthority()
        {
            if (!isOwned)
            {
                // 取消Player标签
                gameObject.tag = "Untagged";
            }
        }

        public override void OnStopAuthority()
        {
            if (!isOwned)
            {
                // 恢复Player标签
                gameObject.tag = "Player";
            }
        }

        #endregion

        #region U3D


        private void Start()
        {
#if !MANAGER_SERVER
            m_PlayerTransform = GameObject.Find("UserClient/[BuildingBlock] Camera Rig/TrackingSpace/CenterEyeAnchor").transform;
#endif
        }

        private void OnEnable()
        {
            // 此时isLocalPlayer还没有设置
            //if (!isLocalPlayer)
            //{
            //    return;
            //}
            //
            // 输出日志
            Debug.Log("Player " + gameObject.name + " is spawned: Enabled ");
            GameModule.Event.Subscribe(AssignNetObjOwnerEventArgs.EventId, OnReassignNetObjOwner);
            GameModule.Event.Subscribe(RemoveNetObjOwnerEventArgs.EventId, OnRemoveNetObjOwner);
            GameModule.Event.Subscribe(ClientReadyChangedEventArgs.EventId, OnClientReadyChanged);
            GameModule.Event.Subscribe(CreateNetObjEventArgs.EventId, OnCreateNetObj);
            GameModule.Event.Subscribe(NetSyncStateWillChangeEventArgs.EventId, OnNetSyncStateWillChange);
        }

        private void OnDisable()
        {
            // 此时isLocalPlayer还没有设置
            //if (!isLocalPlayer)
            //{
            //    return;
            //}
            //
            GameModule.Event.Unsubscribe(AssignNetObjOwnerEventArgs.EventId, OnReassignNetObjOwner);
            GameModule.Event.Unsubscribe(RemoveNetObjOwnerEventArgs.EventId, OnRemoveNetObjOwner);
            GameModule.Event.Unsubscribe(ClientReadyChangedEventArgs.EventId, OnClientReadyChanged);
            GameModule.Event.Unsubscribe(CreateNetObjEventArgs.EventId, OnCreateNetObj);
            GameModule.Event.Unsubscribe(NetSyncStateWillChangeEventArgs.EventId, OnNetSyncStateWillChange);
        }

        private void Update()
        {
#if MANAGER_SERVER
            // 仅用户端副本执行
            if (!isLocalPlayer)
            {
                UpdateHDMPosDir();
            }
#else
            UpdateByPlayer();
#endif
        }

        #endregion
    }
}