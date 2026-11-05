using System;
using Mirror;
using UnityEngine;

namespace GameMain
{
    public static class MocapAvatarVisibilityRemoteProtocol
    {
        public const int CurrentVersion = 1;
        public const string CommandStateName = "MocapAvatarVisibilityCommand";
        public const string StatusStateName = "MocapAvatarVisibilityStatus";
    }

    [Serializable]
    public sealed class MocapAvatarVisibilityRemoteCommand
    {
        public int version = MocapAvatarVisibilityRemoteProtocol.CurrentVersion;
        public int sequence;
        public bool visible;
        public bool requestStatusOnly;

        public bool IsSupported =>
            version == MocapAvatarVisibilityRemoteProtocol.CurrentVersion;
    }

    [Serializable]
    public sealed class MocapAvatarVisibilityStatus
    {
        public int version = MocapAvatarVisibilityRemoteProtocol.CurrentVersion;
        public int acknowledgedSequence;
        public bool available;
        public bool requestedVisible;
        public bool effectiveVisible;
        public bool avatarActiveInHierarchy;
        public int rendererCount;
        public int visibleRendererCount;
        public string reason = string.Empty;

        public bool IsSupported =>
            version == MocapAvatarVisibilityRemoteProtocol.CurrentVersion;
    }

    public struct MocapAvatarVisibilityCommandMessage : NetworkMessage
    {
        public string payload;
    }

    public struct MocapAvatarVisibilityStatusMessage : NetworkMessage
    {
        public string payload;
    }

    /// <summary>
    /// Dedicated Mirror transport for avatar visibility. Unlike the generic
    /// NetSyncState RPC path, this does not depend on a local player object being
    /// spawned in the current room scene.
    /// </summary>
    public static class MocapAvatarVisibilityMirrorTransport
    {
        public static bool TrySendCommand(
            MocapAvatarVisibilityRemoteCommand command,
            out string failureReason)
        {
#if MANAGER_SERVER
            if (command == null)
            {
                failureReason = "Invalid avatar visibility command.";
                return false;
            }

            if (!NetworkServer.active)
            {
                failureReason = "Mirror server is not active.";
                return false;
            }

            // Mirror clears custom handlers whenever a server session stops.
            // Replacing it before every send makes reconnects deterministic.
            NetworkServer.ReplaceHandler<MocapAvatarVisibilityStatusMessage>(
                OnServerStatusReceived);

            var message = new MocapAvatarVisibilityCommandMessage
            {
                payload = JsonUtility.ToJson(command)
            };
            int recipientCount = 0;
            foreach (NetworkConnectionToClient connection
                     in NetworkServer.connections.Values)
            {
                if (connection == null
                    || !connection.isReady
                    || connection is LocalConnectionToClient)
                {
                    continue;
                }

                connection.Send(message);
                recipientCount++;
            }

            if (recipientCount == 0)
            {
                failureReason = "No ready Quest connection.";
                return false;
            }

            failureReason = string.Empty;
            Debug.Log(
                "[MocapAvatarVisibility] Command sent directly to "
                + $"{recipientCount} Quest client(s); sequence={command.sequence}.");
            return true;
#else
            failureReason = "Avatar visibility commands are manager-only.";
            return false;
#endif
        }

#if MANAGER_SERVER
        private static void OnServerStatusReceived(
            NetworkConnectionToClient connection,
            MocapAvatarVisibilityStatusMessage message)
        {
            if (string.IsNullOrEmpty(message.payload))
            {
                Debug.LogWarning(
                    "[MocapAvatarVisibility] Empty Quest status ignored.");
                return;
            }

            GameModule.Event.Fire(
                NetSyncStateChangedEventArgs.EventId,
                NetSyncStateChangedEventArgs.Create(
                    MocapAvatarVisibilityRemoteProtocol.StatusStateName,
                    message.payload,
                    connection));
        }
#endif
    }

    /// <summary>
    /// Controls only avatar renderers. Animator, bones, Hips/Center transforms,
    /// mocap streaming and calibration references remain active while hidden.
    /// </summary>
    public static class MocapAvatarVisualController
    {
        private const string MotionCaptureRootName = "MotionCapAvatar";
        private const string AvatarName = "avatar_001";

        // Avatar display is opt-in for each scene. The operator can still turn
        // either endpoint on through the existing panel; this only prevents a
        // stale visibility choice from leaking into a newly entered scene.
        private static bool s_RequestedVisible = false;

        public static bool RequestedVisible => s_RequestedVisible;

        public static bool TrySetVisible(
            bool visible,
            out MocapAvatarVisibilityStatus status)
        {
            s_RequestedVisible = visible;
            status = BuildStatus(
                0,
                true,
                visible);
            if (!status.available)
            {
                return false;
            }

            Debug.Log(
                $"[MocapAvatarVisibility] Renderers set to "
                + $"{(visible ? "visible" : "hidden")}; "
                + $"count={status.rendererCount}.");
            return true;
        }

        public static MocapAvatarVisibilityStatus GetStatus(
            int acknowledgedSequence = 0)
        {
            return BuildStatus(
                acknowledgedSequence,
                true,
                false);
        }

        private static MocapAvatarVisibilityStatus BuildStatus(
            int acknowledgedSequence,
            bool applyRequestedState,
            bool activateAvatarRoot)
        {
            Transform avatar = FindAvatar();
            if (avatar == null)
            {
                return new MocapAvatarVisibilityStatus
                {
                    acknowledgedSequence = acknowledgedSequence,
                    available = false,
                    requestedVisible = s_RequestedVisible,
                    reason = "MotionCapAvatar/avatar_001 was not found."
                };
            }

            Renderer[] renderers = avatar.GetComponentsInChildren<Renderer>(true);
            if (applyRequestedState)
            {
                bool forceOff = !s_RequestedVisible;
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null)
                    {
                        continue;
                    }

                    if (s_RequestedVisible)
                    {
                        ActivateRendererHierarchy(
                            avatar,
                            renderer.transform,
                            activateAvatarRoot);
                        renderer.enabled = true;
                    }
                    renderer.forceRenderingOff = forceOff;
                }
            }

            int visibleRendererCount = 0;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer != null
                    && renderer.gameObject.activeInHierarchy
                    && renderer.enabled
                    && !renderer.forceRenderingOff)
                {
                    visibleRendererCount++;
                }
            }

            bool active = avatar.gameObject.activeInHierarchy;
            string reason = string.Empty;
            if (renderers.Length == 0)
            {
                reason = "No Renderer was found below avatar_001.";
            }
            else if (!active)
            {
                reason = "Avatar is inactive in the current room scene.";
            }
            else if (s_RequestedVisible && visibleRendererCount == 0)
            {
                reason = "Avatar render objects are still inactive or disabled.";
            }

            return new MocapAvatarVisibilityStatus
            {
                acknowledgedSequence = acknowledgedSequence,
                available = renderers.Length > 0,
                requestedVisible = s_RequestedVisible,
                effectiveVisible = active
                    && s_RequestedVisible
                    && visibleRendererCount > 0,
                avatarActiveInHierarchy = active,
                rendererCount = renderers.Length,
                visibleRendererCount = visibleRendererCount,
                reason = reason
            };
        }

        private static void ActivateRendererHierarchy(
            Transform avatarRoot,
            Transform rendererTransform,
            bool activateAvatarRoot)
        {
            Transform current = rendererTransform;
            while (current != null)
            {
                if (current == avatarRoot && !activateAvatarRoot)
                {
                    break;
                }

                if (!current.gameObject.activeSelf)
                {
                    current.gameObject.SetActive(true);
                }

                if (current == avatarRoot)
                {
                    break;
                }
                current = current.parent;
            }
        }

        private static Transform FindAvatar()
        {
            GameObject motionCaptureRoot = GameObject.Find(MotionCaptureRootName);
            if (motionCaptureRoot != null)
            {
                Transform directAvatar =
                    motionCaptureRoot.transform.Find(AvatarName);
                if (directAvatar != null)
                {
                    return directAvatar;
                }
            }

            Transform[] transforms = UnityEngine.Object.FindObjectsOfType<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform candidate = transforms[i];
                if (candidate.name == AvatarName
                    && candidate.parent != null
                    && candidate.parent.name == MotionCaptureRootName
                    && candidate.gameObject.scene.IsValid())
                {
                    return candidate;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Quest-side endpoint for the manager visibility switch. It publishes the
    /// actual renderer state over the existing Mirror NetSync channel.
    /// </summary>
    public sealed class MocapAvatarVisibilityRemoteController : MonoBehaviour
    {
        private const string ObjectName = "[MocapQuest] Avatar Visibility";

        private static MocapAvatarVisibilityRemoteController s_Instance;
        private bool m_EventSubscribed;
        private NetworkConnectionToServer m_RegisteredConnection;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootstrapOnQuest()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (s_Instance != null)
            {
                return;
            }

            var host = new GameObject(ObjectName);
            DontDestroyOnLoad(host);
            host.AddComponent<MocapAvatarVisibilityRemoteController>();

            // Apply the scene-entry default immediately, before the manager
            // requests the first status. FindAvatar also searches inactive
            // scene objects, so a later MotionCapAvatarSetup activation cannot
            // reveal the avatar without an explicit ON command.
            MocapAvatarVisualController.TrySetVisible(false, out _);
#endif
        }

        private void Awake()
        {
            if (s_Instance != null && s_Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            s_Instance = this;
        }

        private void OnEnable()
        {
            SubscribeEvents();
            EnsureNetworkHandler();
        }

        private void OnDisable()
        {
            UnsubscribeEvents();
            UnregisterNetworkHandler();
        }

        private void OnDestroy()
        {
            UnsubscribeEvents();
            UnregisterNetworkHandler();
            if (s_Instance == this)
            {
                s_Instance = null;
            }
        }

        private void Update()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            EnsureNetworkHandler();
#endif
        }

        private void EnsureNetworkHandler()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            NetworkConnectionToServer connection = NetworkClient.connection;
            if (!NetworkClient.active || connection == null)
            {
                m_RegisteredConnection = null;
                return;
            }

            if (ReferenceEquals(m_RegisteredConnection, connection))
            {
                return;
            }

            NetworkClient.ReplaceHandler<MocapAvatarVisibilityCommandMessage>(
                OnNetworkCommand);
            m_RegisteredConnection = connection;
            Debug.Log(
                "[MocapAvatarVisibility] Direct Quest command handler registered.",
                this);
#endif
        }

        private void UnregisterNetworkHandler()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (m_RegisteredConnection != null && NetworkClient.active)
            {
                NetworkClient.UnregisterHandler<
                    MocapAvatarVisibilityCommandMessage>();
            }
            m_RegisteredConnection = null;
#endif
        }

        private void OnNetworkCommand(
            MocapAvatarVisibilityCommandMessage message)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            HandleCommand(message.payload, "direct Mirror");
#endif
        }

        private void SubscribeEvents()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (m_EventSubscribed || s_Instance != this)
            {
                return;
            }

            GameModule.Event.Subscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnRemoteCommand);
            m_EventSubscribed = true;
#endif
        }

        private void UnsubscribeEvents()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (!m_EventSubscribed)
            {
                return;
            }

            GameModule.Event.Unsubscribe(
                NetSyncStateChangedEventArgs.EventId,
                OnRemoteCommand);
            m_EventSubscribed = false;
#endif
        }

        private void OnRemoteCommand(
            object sender,
            GameFramework.Event.GameEventArgs eventArgs)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            var changed = eventArgs as NetSyncStateChangedEventArgs;
            if (changed == null
                || changed.StateName
                    != MocapAvatarVisibilityRemoteProtocol.CommandStateName)
            {
                return;
            }

            HandleCommand(changed.State, "legacy NetSync");
#endif
        }

        private void HandleCommand(string json, string transportName)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER

            MocapAvatarVisibilityRemoteCommand command;
            try
            {
                command = JsonUtility.FromJson<MocapAvatarVisibilityRemoteCommand>(
                    json);
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    "[MocapAvatarVisibility] Invalid command JSON: "
                    + exception.Message,
                    this);
                return;
            }

            if (command == null || !command.IsSupported)
            {
                Debug.LogWarning(
                    "[MocapAvatarVisibility] Unsupported command ignored.",
                    this);
                return;
            }

            if (!command.requestStatusOnly)
            {
                MocapAvatarVisualController.TrySetVisible(
                    command.visible,
                    out _);
            }
            Debug.Log(
                "[MocapAvatarVisibility] Command received through "
                + $"{transportName}; visible={command.visible}, "
                + $"statusOnly={command.requestStatusOnly}, "
                + $"sequence={command.sequence}.",
                this);
            PublishStatus(command.sequence);
#endif
        }

        private void PublishStatus(int acknowledgedSequence)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (!NetworkClient.active
                || !NetworkClient.ready
                || NetworkClient.connection == null)
            {
                return;
            }

            MocapAvatarVisibilityStatus status =
                MocapAvatarVisualController.GetStatus(acknowledgedSequence);
            NetworkClient.Send(new MocapAvatarVisibilityStatusMessage
            {
                payload = JsonUtility.ToJson(status)
            });
#endif
        }
    }
}
