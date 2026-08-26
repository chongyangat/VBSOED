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

    /// <summary>
    /// Controls only avatar renderers. Animator, bones, Hips/Center transforms,
    /// mocap streaming and calibration references remain active while hidden.
    /// </summary>
    public static class MocapAvatarVisualController
    {
        private const string MotionCaptureRootName = "MotionCapAvatar";
        private const string AvatarName = "avatar_001";

        private static bool s_RequestedVisible = true;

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
        private const float StatusPublishInterval = 0.5f;

        private static MocapAvatarVisibilityRemoteController s_Instance;
        private bool m_EventSubscribed;
        private float m_NextStatusPublishTime;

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
        }

        private void OnDisable()
        {
            UnsubscribeEvents();
        }

        private void OnDestroy()
        {
            UnsubscribeEvents();
            if (s_Instance == this)
            {
                s_Instance = null;
            }
        }

        private void Update()
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            if (Time.unscaledTime < m_NextStatusPublishTime)
            {
                return;
            }

            PublishStatus(0);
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

            MocapAvatarVisibilityRemoteCommand command;
            try
            {
                command = JsonUtility.FromJson<MocapAvatarVisibilityRemoteCommand>(
                    changed.State);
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
            PublishStatus(command.sequence);
#endif
        }

        private void PublishStatus(int acknowledgedSequence)
        {
#if ENABLED_MOTION_CAP_AVATAR && !MANAGER_SERVER
            m_NextStatusPublishTime =
                Time.unscaledTime + StatusPublishInterval;
            if (!NetworkClient.active
                || !NetworkClient.ready
                || NetworkClient.localPlayer == null)
            {
                return;
            }

            MocapAvatarVisibilityStatus status =
                MocapAvatarVisualController.GetStatus(acknowledgedSequence);
            GameModule.Event.Fire(
                NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(
                    MocapAvatarVisibilityRemoteProtocol.StatusStateName,
                    JsonUtility.ToJson(status),
                    ECallState.CMD,
                    true));
#endif
        }
    }
}
