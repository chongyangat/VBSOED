using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>One-shot confirmation state for an applied product layout.</summary>
    public enum ProductLayoutSyncState : byte
    {
        Idle,
        Waiting,
        Confirmed,
        Failed
    }

    /// <summary>
    /// Stable information supplied by the host after a layout has finished
    /// spawning.  ProductId is the experiment/configuration identity; NetId is
    /// the Mirror identity for this particular spawn generation.
    /// </summary>
    public readonly struct ProductLayoutProbeItem
    {
        public readonly int ProductId;
        public readonly uint NetId;
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;

        public ProductLayoutProbeItem(int productId, uint netId, Vector3 position, Quaternion rotation)
        {
            ProductId = productId;
            NetId = netId;
            Position = position;
            Rotation = rotation;
        }
    }

    /// <summary>
    /// Quest capability is opt-in.  This means an older Quest APK never receives
    /// a new layout message merely because a newer PC build is running.
    /// </summary>
    public struct ProductLayoutSyncCapability : NetworkMessage
    {
        public int ProtocolVersion;
    }

    /// <summary>One complete layout probe, sent only after the Quest opts in.</summary>
    public struct ProductLayoutSyncSnapshot : NetworkMessage
    {
        public int ProtocolVersion;
        public int LayoutRevision;
        public string LayoutId;
        public string LayoutHash;
        public string PayloadJson;
    }

    public struct ProductLayoutSyncAck : NetworkMessage
    {
        public int ProtocolVersion;
        public int LayoutRevision;
        public string LayoutId;
        public string LayoutHash;
        public bool Accepted;
        public int ProductCount;
        public string Reason;
    }

    /// <summary>
    /// Low-frequency PC/Quest layout confirmation.  It does not write transforms,
    /// alter Rigidbody state, or run a per-frame product synchronization loop:
    /// after the one snapshot, Quest only checks already-spawned objects until the
    /// bounded confirmation timeout and returns one acknowledgement.
    /// </summary>
    public sealed class ProductLayoutSync : MonoBehaviour
    {
        public const int ProtocolVersion = 1;
        public const double ConfirmationTimeoutSeconds = 12.0;
        private const float PositionTolerance = 0.06f;
        private const float RotationToleranceDegrees = 8f;

        private static ProductLayoutSync s_Instance;

        [Serializable]
        private sealed class WirePayload
        {
            public WireItem[] items;
        }

        [Serializable]
        private sealed class WireItem
        {
            public int productId;
            public uint netId;
            public float px, py, pz;
            public float qx, qy, qz, qw;
        }

        private readonly HashSet<NetworkConnectionToClient> m_Subscribers =
            new HashSet<NetworkConnectionToClient>();
        private NetworkConnectionToServer m_ClientConnection;
        private bool m_ServerHandlersInstalled;
        private bool m_ClientHandlersInstalled;
        private bool m_ClientWasReady;
        private bool m_ClientCapabilitySent;
        private double m_NextCapabilityAt;

        private bool m_HasServerSnapshot;
        private ProductLayoutSyncSnapshot m_ServerSnapshot;
        private double m_ServerDeadline;

        private ProductLayoutSyncState m_State = ProductLayoutSyncState.Idle;
        private string m_Status = string.Empty;
        private double m_ClientDeadline;
        private double m_NextClientValidationAt;
        private WirePayload m_ClientPayload;
        private ProductLayoutSyncSnapshot m_ClientSnapshot;
        private bool m_ClientAckSent;

        public static event Action<ProductLayoutSyncState, string> StatusChanged;
        public static ProductLayoutSyncState State => EnsureInstance().m_State;
        public static bool IsConfirmed => State == ProductLayoutSyncState.Confirmed;
        public static bool IsWaiting => State == ProductLayoutSyncState.Waiting;
        public static string StatusText => EnsureInstance().m_Status;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Instance = null;
            StatusChanged = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap() { EnsureInstance(); }

        private static ProductLayoutSync EnsureInstance()
        {
            if (s_Instance == null)
            {
                GameObject host = new GameObject("[Network] Product Layout Sync");
                DontDestroyOnLoad(host);
                s_Instance = host.AddComponent<ProductLayoutSync>();
            }
            return s_Instance;
        }

        /// <summary>
        /// Starts one host-side confirmation after all respawned products exist.
        /// Call this on the PC/server only; clients receive the snapshot through
        /// the capability handshake.  Empty product lists are rejected explicitly
        /// so a recording cannot be marked confirmed by a partial spawn.
        /// </summary>
        public static bool BeginConfirmation(
            int layoutRevision,
            string layoutId,
            string layoutHash,
            IEnumerable<ProductLayoutProbeItem> products)
        {
            ProductLayoutSync instance = EnsureInstance();
            if (!NetworkServer.active || products == null)
            {
                instance.SetState(ProductLayoutSyncState.Failed, "仅主机可以启动布局确认。");
                return false;
            }

            List<WireItem> items = new List<WireItem>();
            foreach (ProductLayoutProbeItem product in products)
            {
                if (product.NetId == 0 || product.ProductId < 0 ||
                    !IsFinite(product.Position) || !IsFinite(product.Rotation))
                    continue;
                items.Add(new WireItem
                {
                    productId = product.ProductId,
                    netId = product.NetId,
                    px = product.Position.x,
                    py = product.Position.y,
                    pz = product.Position.z,
                    qx = product.Rotation.x,
                    qy = product.Rotation.y,
                    qz = product.Rotation.z,
                    qw = product.Rotation.w
                });
            }
            if (items.Count == 0)
            {
                instance.SetState(ProductLayoutSyncState.Failed, "布局确认没有有效商品。");
                return false;
            }

            instance.m_ServerSnapshot = new ProductLayoutSyncSnapshot
            {
                ProtocolVersion = ProtocolVersion,
                LayoutRevision = layoutRevision,
                LayoutId = layoutId ?? string.Empty,
                LayoutHash = layoutHash ?? string.Empty,
                PayloadJson = JsonUtility.ToJson(new WirePayload { items = items.ToArray() })
            };
            instance.m_HasServerSnapshot = true;
            instance.m_ServerDeadline = Time.realtimeSinceStartupAsDouble + ConfirmationTimeoutSeconds;
            instance.m_ClientAckSent = false;
            instance.SetState(ProductLayoutSyncState.Waiting,
                $"等待 Quest 确认 {instance.m_ServerSnapshot.LayoutId}（{items.Count} 件商品）");
            instance.SendSnapshotToSubscribers();
            return true;
        }

        /// <summary>Clears an old confirmation before entering a new scene/trial.</summary>
        public static void Clear()
        {
            ProductLayoutSync instance = EnsureInstance();
            instance.m_HasServerSnapshot = false;
            instance.m_ServerSnapshot = default(ProductLayoutSyncSnapshot);
            instance.m_ClientPayload = null;
            instance.m_ClientAckSent = false;
            instance.SetState(ProductLayoutSyncState.Idle, string.Empty);
        }

        private void OnEnable()
        {
            EnsureHandlers();
        }

        private void OnDestroy()
        {
            if (NetworkServer.active)
            {
                NetworkServer.UnregisterHandler<ProductLayoutSyncCapability>();
                NetworkServer.UnregisterHandler<ProductLayoutSyncAck>();
                NetworkServer.OnDisconnectedEvent -= OnServerDisconnected;
            }
            if (NetworkClient.active)
            {
                NetworkClient.UnregisterHandler<ProductLayoutSyncSnapshot>();
            }
            if (s_Instance == this) s_Instance = null;
        }

        private void Update()
        {
            EnsureHandlers();
            double now = Time.realtimeSinceStartupAsDouble;

            if (NetworkServer.active)
            {
                if (m_HasServerSnapshot && m_State == ProductLayoutSyncState.Waiting &&
                    now >= m_ServerDeadline)
                {
                    SetState(ProductLayoutSyncState.Failed, "Quest 布局确认超时。");
                }
                return;
            }

            NetworkConnectionToServer connection = NetworkClient.active ? NetworkClient.connection : null;
            bool ready = connection != null && NetworkClient.isConnected && NetworkClient.ready;
            if (!ReferenceEquals(connection, m_ClientConnection) || (ready && !m_ClientWasReady))
            {
                m_ClientConnection = connection;
                m_ClientCapabilitySent = false;
                m_NextCapabilityAt = 0;
                if (connection != null) m_ClientHandlersInstalled = false;
            }
            m_ClientWasReady = ready;
            if (!ready) return;

            if ((!m_ClientCapabilitySent || now >= m_NextCapabilityAt) && m_ClientPayload == null)
            {
                NetworkClient.Send(new ProductLayoutSyncCapability { ProtocolVersion = ProtocolVersion }, Channels.Reliable);
                m_ClientCapabilitySent = true;
                // A new server may install its handlers one frame after the
                // Quest becomes ready. Retry at a low rate until a snapshot is
                // received, without adding a per-frame product message.
                m_NextCapabilityAt = now + 1.0;
            }

            if (m_ClientPayload == null || m_ClientAckSent || now < m_NextClientValidationAt) return;
            m_NextClientValidationAt = now + 0.1;
            if (TryValidateClientSnapshot(out string reason, out int count))
            {
                SendClientAck(true, count, "布局确认成功。");
                return;
            }
            if (now >= m_ClientDeadline)
            {
                SendClientAck(false, count, reason);
            }
        }

        private void EnsureHandlers()
        {
            if (NetworkServer.active && !m_ServerHandlersInstalled)
            {
                NetworkServer.ReplaceHandler<ProductLayoutSyncCapability>(OnCapabilityReceived);
                NetworkServer.ReplaceHandler<ProductLayoutSyncAck>(OnAckReceived);
                NetworkServer.OnDisconnectedEvent -= OnServerDisconnected;
                NetworkServer.OnDisconnectedEvent += OnServerDisconnected;
                m_ServerHandlersInstalled = true;
            }
            else if (!NetworkServer.active)
            {
                m_ServerHandlersInstalled = false;
            }

            if (NetworkClient.active && !m_ClientHandlersInstalled)
            {
                NetworkClient.ReplaceHandler<ProductLayoutSyncSnapshot>(OnSnapshotReceived);
                m_ClientHandlersInstalled = true;
            }
            else if (!NetworkClient.active)
            {
                m_ClientHandlersInstalled = false;
            }
        }

        private void OnCapabilityReceived(NetworkConnectionToClient connection, ProductLayoutSyncCapability message)
        {
            if (!NetworkServer.active || connection == null || !connection.isReady ||
                message.ProtocolVersion != ProtocolVersion || connection is LocalConnectionToClient) return;
            m_Subscribers.Add(connection);
            SendSnapshotTo(connection);
        }

        private void OnAckReceived(NetworkConnectionToClient connection, ProductLayoutSyncAck message)
        {
            if (!NetworkServer.active || connection == null || !m_Subscribers.Contains(connection) ||
                !m_HasServerSnapshot || m_State != ProductLayoutSyncState.Waiting ||
                message.ProtocolVersion != ProtocolVersion ||
                message.LayoutRevision != m_ServerSnapshot.LayoutRevision ||
                !string.Equals(message.LayoutId ?? string.Empty, m_ServerSnapshot.LayoutId ?? string.Empty,
                    StringComparison.Ordinal) ||
                !string.Equals(message.LayoutHash ?? string.Empty, m_ServerSnapshot.LayoutHash ?? string.Empty,
                    StringComparison.Ordinal)) return;

            SetState(message.Accepted ? ProductLayoutSyncState.Confirmed : ProductLayoutSyncState.Failed,
                message.Accepted ? "Quest 已确认布局。" : "Quest 布局确认失败：" + (message.Reason ?? "未知原因"));
        }

        private void OnSnapshotReceived(ProductLayoutSyncSnapshot message)
        {
            if (NetworkServer.active || message.ProtocolVersion != ProtocolVersion ||
                string.IsNullOrEmpty(message.PayloadJson)) return;
            WirePayload payload;
            try { payload = JsonUtility.FromJson<WirePayload>(message.PayloadJson); }
            catch (Exception exception)
            {
                SetState(ProductLayoutSyncState.Failed, "Quest 无法解析布局确认：" + exception.Message);
                return;
            }
            if (payload == null || payload.items == null || payload.items.Length == 0)
            {
                SetState(ProductLayoutSyncState.Failed, "Quest 收到空布局确认。");
                return;
            }
            m_ClientSnapshot = message;
            m_ClientPayload = payload;
            m_ClientAckSent = false;
            m_ClientDeadline = Time.realtimeSinceStartupAsDouble + ConfirmationTimeoutSeconds;
            m_NextClientValidationAt = 0;
            SetState(ProductLayoutSyncState.Waiting, "Quest 正在校验商品布局。");
        }

        private bool TryValidateClientSnapshot(out string reason, out int found)
        {
            found = 0;
            reason = "等待 Quest 商品生成完成。";
            if (m_ClientPayload == null || m_ClientPayload.items == null)
            {
                reason = "布局确认数据为空。";
                return false;
            }

            foreach (WireItem item in m_ClientPayload.items)
            {
                if (item == null || item.netId == 0) { reason = "布局确认包含无效商品 ID。"; return false; }
                if (!NetworkClient.spawned.TryGetValue(item.netId, out NetworkIdentity identity) || identity == null)
                    return false;
                Vector3 expectedPosition = new Vector3(item.px, item.py, item.pz);
                Quaternion expectedRotation = new Quaternion(item.qx, item.qy, item.qz, item.qw);
                if (Vector3.Distance(identity.transform.position, expectedPosition) > PositionTolerance ||
                    Quaternion.Angle(identity.transform.rotation, expectedRotation) > RotationToleranceDegrees)
                {
                    reason = "Quest 商品位姿尚未稳定。";
                    return false;
                }
                found++;
            }
            return found == m_ClientPayload.items.Length;
        }

        private void SendClientAck(bool accepted, int count, string reason)
        {
            if (m_ClientAckSent || !NetworkClient.active || NetworkServer.active) return;
            m_ClientAckSent = true;
            NetworkClient.Send(new ProductLayoutSyncAck
            {
                ProtocolVersion = ProtocolVersion,
                LayoutRevision = m_ClientSnapshot.LayoutRevision,
                LayoutId = m_ClientSnapshot.LayoutId,
                LayoutHash = m_ClientSnapshot.LayoutHash,
                Accepted = accepted,
                ProductCount = count,
                Reason = reason ?? string.Empty
            }, Channels.Reliable);
            SetState(accepted ? ProductLayoutSyncState.Confirmed : ProductLayoutSyncState.Failed, reason);
        }

        private void SendSnapshotToSubscribers()
        {
            if (!m_HasServerSnapshot) return;
            foreach (NetworkConnectionToClient connection in m_Subscribers)
                SendSnapshotTo(connection);
        }

        private void SendSnapshotTo(NetworkConnectionToClient connection)
        {
            if (!m_HasServerSnapshot || connection == null || !connection.isReady ||
                !connection.isAuthenticated) return;
            connection.Send(m_ServerSnapshot, Channels.Reliable);
        }

        private void OnServerDisconnected(NetworkConnectionToClient connection)
        {
            if (connection != null) m_Subscribers.Remove(connection);
        }

        private void SetState(ProductLayoutSyncState state, string status)
        {
            m_State = state;
            m_Status = status ?? string.Empty;
            StatusChanged?.Invoke(state, m_Status);
            Debug.LogWarning($"[ProductLayoutSync] state={state} status={m_Status}");
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private static bool IsFinite(Quaternion value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                !float.IsNaN(value.z) && !float.IsInfinity(value.z) &&
                !float.IsNaN(value.w) && !float.IsInfinity(value.w);
        }
    }
}
