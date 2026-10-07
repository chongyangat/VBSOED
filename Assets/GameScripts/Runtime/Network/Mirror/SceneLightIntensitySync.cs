using System;
using System.Collections.Generic;
using System.IO;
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
            public float intensity;
            public bool hasSnapshot;
            public bool dirty;
            public double nextRequestAt;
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
            string key = NormalizeSceneKey(scenePath);
            if (string.IsNullOrEmpty(key) || apply == null) return;
            var instance = Instance;
            if (!instance.m_Scenes.TryGetValue(key, out SceneState state))
            {
                state = new SceneState { intensity = Mathf.Clamp(initialIntensity, 0f, 5f) };
                instance.m_Scenes.Add(key, state);
            }
            state.apply += apply;
            // Retain snapshots while a controller is disabled, but not after scene unload.
            apply(state.intensity);
            state.nextRequestAt = 0;
            state.dirty = true;
        }

        public static void Unbind(string scenePath, Action<float> apply)
        {
            string key = NormalizeSceneKey(scenePath);
            if (s_Instance != null && !string.IsNullOrEmpty(key)
                && s_Instance.TryFindState(key, out _, out SceneState state))
                state.apply -= apply;
        }

        public static bool TrySetIntensity(string scenePath, float intensity)
        {
            if (float.IsNaN(intensity) || float.IsInfinity(intensity)
                || (NetworkClient.active && !NetworkServer.active)
                || s_Instance == null || string.IsNullOrEmpty(NormalizeSceneKey(scenePath))
                || !s_Instance.TryFindState(scenePath, out _, out SceneState state)) return false;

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
            string key = NormalizeSceneKey(scene.path);
            if (m_Scenes.Remove(key)) return;

            // If the controller had to use Scene.name because Scene.path was
            // empty, Unity may still report the full path on unload. Remove the
            // unambiguous name alias as well to avoid leaking the old snapshot.
            string sceneName = SceneNameFromKey(string.IsNullOrEmpty(scene.name) ? key : scene.name);
            if (string.IsNullOrEmpty(sceneName)) return;
            string alias = null;
            foreach (string existingKey in m_Scenes.Keys)
            {
                if (string.Equals(SceneNameFromKey(existingKey), sceneName, StringComparison.OrdinalIgnoreCase))
                {
                    if (alias != null) return;
                    alias = existingKey;
                }
            }
            if (alias != null) m_Scenes.Remove(alias);
        }
        private void OnServerDisconnected(NetworkConnectionToClient connection) => m_Subscribers.Remove(connection);

        private static string NormalizeSceneKey(string sceneKey)
        {
            return string.IsNullOrWhiteSpace(sceneKey) ? string.Empty : sceneKey.Replace('\\', '/').Trim();
        }

        private static string SceneNameFromKey(string sceneKey)
        {
            string normalized = NormalizeSceneKey(sceneKey);
            return string.IsNullOrEmpty(normalized) ? string.Empty : Path.GetFileNameWithoutExtension(normalized);
        }

        // Prefer the exact asset path. If one peer reports only Scene.name (or
        // uses different path separators), accept an unambiguous scene-name
        // match so requests/states are not silently discarded.
        private bool TryFindState(string sceneKey, out string resolvedKey, out SceneState state)
        {
            resolvedKey = NormalizeSceneKey(sceneKey);
            if (string.IsNullOrEmpty(resolvedKey))
            {
                state = null;
                return false;
            }
            if (m_Scenes.TryGetValue(resolvedKey, out state)) return true;

            string requestedName = SceneNameFromKey(resolvedKey);
            if (string.IsNullOrEmpty(requestedName)) return false;
            string candidateKey = null;
            SceneState candidate = null;
            foreach (KeyValuePair<string, SceneState> entry in m_Scenes)
            {
                if (!string.Equals(SceneNameFromKey(entry.Key), requestedName, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate != null)
                {
                    state = null;
                    resolvedKey = string.Empty;
                    return false;
                }
                candidateKey = entry.Key;
                candidate = entry.Value;
            }
            resolvedKey = candidateKey;
            state = candidate;
            return candidate != null;
        }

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
                        scenePath = entry.Key,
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
            }
        }

        private void OnSnapshotRequested(NetworkConnectionToClient connection, SceneLightIntensityRequest message)
        {
            if (!NetworkServer.active || connection == null || !connection.isReady
                || !connection.isAuthenticated || string.IsNullOrEmpty(message.scenePath)
                || !TryFindState(message.scenePath, out string resolvedKey, out SceneState state)) return;
            // Opt-in avoids sending an unknown Mirror message to a headset with an older APK.
            m_Subscribers.Add(connection);
            connection.Send(new SceneLightIntensityState
            {
                scenePath = resolvedKey,
                intensity = state.intensity
            }, Channels.Reliable);
        }

        private void OnStateReceived(SceneLightIntensityState message)
        {
            // Host state remains server-owned. Invalid or unrelated scene messages do nothing.
            if (NetworkServer.active || string.IsNullOrEmpty(message.scenePath)
                || float.IsNaN(message.intensity) || float.IsInfinity(message.intensity)
                || message.intensity < 0f || message.intensity > 5f
                || !TryFindState(message.scenePath, out _, out SceneState state)) return;
            state.intensity = message.intensity;
            state.hasSnapshot = true;
            state.apply?.Invoke(message.intensity);
        }
    }
}
