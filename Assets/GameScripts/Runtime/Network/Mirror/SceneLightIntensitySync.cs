using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameMain
{
    public struct SceneLightIntensityRequest : NetworkMessage
    {
        public string scenePath;
    }

    public struct SceneLightIntensityState : NetworkMessage
    {
        public string scenePath;
        public float intensity;
    }

    /// <summary>
    /// Server-authoritative lighting for experiment scenes loaded by GameModule,
    /// outside Mirror's scene-object spawn lifecycle. Main-thread only.
    /// </summary>
    public sealed class SceneLightIntensitySync : MonoBehaviour
    {
        public const double SendIntervalSeconds = 0.1;
        private const double SnapshotRetrySeconds = 1.0;
        private static SceneLightIntensitySync s_Instance;

        private sealed class SceneState
        {
            public Action<float> apply;
            public string wireScenePath;
            public float intensity;
            public bool hasSnapshot;
            public bool dirty;
            public double nextRequestAt;
            public bool hasLoggedRequest;
            public bool hasLoggedState;
        }

        private readonly Dictionary<string, SceneState> m_Scenes = new Dictionary<string, SceneState>();
        private readonly HashSet<NetworkConnectionToClient> m_Subscribers = new HashSet<NetworkConnectionToClient>();
        private NetworkConnectionToServer m_ClientConnection;
        private bool m_ClientWasReady;
        private bool m_ServerRegistered;
        private double m_NextSendAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => s_Instance = null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap() { var instance = Instance; }

        private static SceneLightIntensitySync Instance
        {
            get
            {
                if (s_Instance == null)
                {
                    var host = new GameObject("[Network] Scene Light Intensity");
                    DontDestroyOnLoad(host);
                    s_Instance = host.AddComponent<SceneLightIntensitySync>();
                }
                return s_Instance;
            }
        }

        public static void Bind(string scenePath, float initialIntensity, Action<float> apply)
        {
            string sceneKey = NormalizeSceneKey(scenePath);
            if (string.IsNullOrEmpty(sceneKey) || apply == null) return;
            var instance = Instance;
            if (!instance.m_Scenes.TryGetValue(sceneKey, out SceneState state))
            {
                state = new SceneState
                {
                    wireScenePath = scenePath,
                    intensity = Mathf.Clamp(initialIntensity, 0f, 5f)
                };
                instance.m_Scenes.Add(sceneKey, state);
            }
            else if (!string.IsNullOrEmpty(scenePath) &&
                     (string.IsNullOrEmpty(state.wireScenePath) || scenePath.Contains("/")))
            {
                // Prefer a full path when a later bind provides one.  The
                // normalized key remains the lookup key for both old and new APKs.
                state.wireScenePath = scenePath;
            }
            state.apply += apply;
            // Retain snapshots while a controller is disabled, but not after scene unload.
            apply(state.intensity);
            state.nextRequestAt = 0;
            state.dirty = true;
            Debug.LogWarning($"[SceneLightIntensity] Bind key='{sceneKey}' initial={state.intensity:F3} " +
                $"server={NetworkServer.active} client={NetworkClient.active}");
        }

        public static void Unbind(string scenePath, Action<float> apply)
        {
            string sceneKey = NormalizeSceneKey(scenePath);
            if (s_Instance != null && !string.IsNullOrEmpty(sceneKey)
                && s_Instance.m_Scenes.TryGetValue(sceneKey, out SceneState state))
                state.apply -= apply;
        }

        public static bool TrySetIntensity(string scenePath, float intensity)
        {
            string sceneKey = NormalizeSceneKey(scenePath);
            if (float.IsNaN(intensity) || float.IsInfinity(intensity)
                || (NetworkClient.active && !NetworkServer.active)
                || s_Instance == null || string.IsNullOrEmpty(sceneKey)
                || !s_Instance.m_Scenes.TryGetValue(sceneKey, out SceneState state)) return false;

            float clamped = Mathf.Clamp(intensity, 0f, 5f);
            if (state.intensity == clamped) return true;
            state.intensity = clamped;
            state.dirty = true;
            state.apply?.Invoke(clamped); // PC changes immediately; network changes are coalesced.
            return true;
        }

        private void OnEnable()
        {
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            // Install before experiments/remote scene loading; no scene NetworkIdentity is required.
            NetworkServer.ReplaceHandler<SceneLightIntensityRequest>(OnSnapshotRequested);
            NetworkClient.ReplaceHandler<SceneLightIntensityState>(OnStateReceived);
        }

        private void OnDestroy()
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            if (s_Instance != this) return;
            if (NetworkServer.active) NetworkServer.UnregisterHandler<SceneLightIntensityRequest>();
            if (NetworkClient.active) NetworkClient.UnregisterHandler<SceneLightIntensityState>();
            NetworkServer.OnDisconnectedEvent -= OnServerDisconnected;
            s_Instance = null;
        }

        private void OnSceneUnloaded(Scene scene)
        {
            string pathKey = NormalizeSceneKey(scene.path);
            string nameKey = NormalizeSceneKey(scene.name);
            if (!string.IsNullOrEmpty(pathKey)) m_Scenes.Remove(pathKey);
            if (!string.IsNullOrEmpty(nameKey) && nameKey != pathKey) m_Scenes.Remove(nameKey);
        }
        private void OnServerDisconnected(NetworkConnectionToClient connection) => m_Subscribers.Remove(connection);

        private void Update()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (NetworkServer.active)
            {
                if (!m_ServerRegistered)
                {
                    NetworkServer.ReplaceHandler<SceneLightIntensityRequest>(OnSnapshotRequested);
                    NetworkServer.OnDisconnectedEvent -= OnServerDisconnected;
                    NetworkServer.OnDisconnectedEvent += OnServerDisconnected;
                    m_ServerRegistered = true;
                    foreach (SceneState state in m_Scenes.Values) state.dirty = true;
                    m_NextSendAt = 0;
                }

                if (now < m_NextSendAt) return;
                m_NextSendAt = now + SendIntervalSeconds;
                foreach (KeyValuePair<string, SceneState> entry in m_Scenes)
                {
                    SceneState state = entry.Value;
                    if (!state.dirty) continue;
                    var message = new SceneLightIntensityState
                    {
                        // Keep the legacy full path on the wire.  New clients
                        // normalize it; older Quest clients match the path they
                        // used before the scene-key compatibility change.
                        scenePath = string.IsNullOrEmpty(state.wireScenePath)
                            ? entry.Key
                            : state.wireScenePath,
                        intensity = state.intensity
                    };
                    foreach (NetworkConnectionToClient connection in NetworkServer.connections.Values)
                    {
                        if (connection != null && connection.isReady && connection.isAuthenticated
                            && !(connection is LocalConnectionToClient) && m_Subscribers.Contains(connection))
                            connection.Send(message, Channels.Reliable);
                    }
                    // A late/not-ready Quest explicitly requests a snapshot once its scene is loaded.
                    state.dirty = false;
                }
                return;
            }

            if (m_ServerRegistered)
            {
                m_ServerRegistered = false;
                m_Subscribers.Clear();
            }
            NetworkConnectionToServer client = NetworkClient.active ? NetworkClient.connection : null;
            bool ready = client != null && NetworkClient.isConnected && NetworkClient.ready;
            if (!ReferenceEquals(m_ClientConnection, client) || (ready && !m_ClientWasReady))
            {
                m_ClientConnection = client;
                foreach (SceneState state in m_Scenes.Values)
                {
                    state.hasSnapshot = false;
                    state.nextRequestAt = 0;
                }
                if (client != null)
                    NetworkClient.ReplaceHandler<SceneLightIntensityState>(OnStateReceived);
            }
            m_ClientWasReady = ready;
            if (!ready) return;

            foreach (KeyValuePair<string, SceneState> entry in m_Scenes)
            {
                SceneState state = entry.Value;
                if (state.apply == null || state.hasSnapshot || now < state.nextRequestAt) continue;
                NetworkClient.Send(new SceneLightIntensityRequest { scenePath = entry.Key }, Channels.Reliable);
                state.nextRequestAt = now + SnapshotRetrySeconds;
                if (!state.hasLoggedRequest)
                {
                    state.hasLoggedRequest = true;
                    Debug.LogWarning($"[SceneLightIntensity] Quest snapshot request key='{entry.Key}' ready={ready}");
                }
            }
        }

        private void OnSnapshotRequested(NetworkConnectionToClient connection, SceneLightIntensityRequest message)
        {
            string sceneKey = NormalizeSceneKey(message.scenePath);
            if (!NetworkServer.active || connection == null || !connection.isReady
                || !connection.isAuthenticated || string.IsNullOrEmpty(sceneKey)
                || !m_Scenes.TryGetValue(sceneKey, out SceneState state)) return;
            // Opt-in avoids sending an unknown Mirror message to a headset with an older APK.
            m_Subscribers.Add(connection);
            connection.Send(new SceneLightIntensityState
            {
                // Send the legacy full path when available.  New peers normalize
                // it, while older Quest builds continue to match exact paths.
                scenePath = string.IsNullOrEmpty(state.wireScenePath)
                    ? sceneKey
                    : state.wireScenePath,
                intensity = state.intensity
            }, Channels.Reliable);
            Debug.LogWarning($"[SceneLightIntensity] Snapshot served key='{sceneKey}' intensity={state.intensity:F3}");
        }

        private void OnStateReceived(SceneLightIntensityState message)
        {
            // Host state remains server-owned. Invalid or unrelated scene messages do nothing.
            string sceneKey = NormalizeSceneKey(message.scenePath);
            if (NetworkServer.active || string.IsNullOrEmpty(sceneKey)
                || float.IsNaN(message.intensity) || float.IsInfinity(message.intensity)
                || message.intensity < 0f || message.intensity > 5f
                || !m_Scenes.TryGetValue(sceneKey, out SceneState state)) return;
            state.intensity = message.intensity;
            state.hasSnapshot = true;
            state.apply?.Invoke(message.intensity);
            if (!state.hasLoggedState)
            {
                state.hasLoggedState = true;
                Debug.LogWarning($"[SceneLightIntensity] Quest state received key='{sceneKey}' intensity={message.intensity:F3}");
            }
        }

        /// <summary>
        /// YooAsset/AssetBundle scenes can report either an asset path or only a
        /// scene name on different peers.  The file name is stable on both sides.
        /// The wire field remains named scenePath for backward source compatibility.
        /// </summary>
        private static string NormalizeSceneKey(string scenePath)
        {
            if (string.IsNullOrWhiteSpace(scenePath)) return string.Empty;
            string key = scenePath.Replace('\\', '/').Trim();
            int slash = key.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < key.Length) key = key.Substring(slash + 1);
            int dot = key.LastIndexOf('.');
            if (dot > 0) key = key.Substring(0, dot);
            return key;
        }
    }
}
