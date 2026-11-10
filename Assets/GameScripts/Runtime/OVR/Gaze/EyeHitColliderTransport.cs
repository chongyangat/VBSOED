using System;
using System.Collections.Generic;
using GameMain;
using Mirror;
using UnityEngine;

namespace GameLogic
{
    public static class EyeHitColliderTransport
    {
        // Bootstrap through the existing string RPC: an old Quest safely ignores the unknown state.
        // A new typed Mirror message sent to a peer without its handler would disconnect that peer.
        public const string ControlChannel = "EyeHitColliders.V1";
        private const int ChunkRows = 16;
#if !MANAGER_SERVER
        private static string clientToken;
        private static int clientSequence, latestSnapshot, ackedSnapshot, nextClientOffset;
        private const int ChunksPerFrame = 4; // at most 64 rows serialized per Quest frame
        private static readonly Queue<EyeHitColliderMapMessage> outgoing = new Queue<EyeHitColliderMapMessage>();
        private static bool sendFailed;
#endif

        public static void HandleQuestControl(string command)
        {
#if !MANAGER_SERVER
            if (string.IsNullOrEmpty(command)) return;
            if (command[0] == '=')
            {
                string[] fields = command.Substring(1).Split('/');
                if (fields.Length == 4 && fields[0] == clientToken &&
                    long.TryParse(fields[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long session) &&
                    int.TryParse(fields[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int epoch) &&
                    int.TryParse(fields[3], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int sequence) &&
                    currentSession == session && currentEpoch == epoch && latestSnapshot == sequence)
                    ackedSnapshot = sequence;
                return;
            }
            if (command.Length != 33 ||
                !Guid.TryParseExact(command.Substring(1), "N", out _)) return;
            string token = command.Substring(1);
            if (command[0] == '+')
            {
                if (clientToken == token) return;
                EndQuest(false);
                clientToken = token;
                clientSequence = latestSnapshot = ackedSnapshot = 0;
                sendFailed = false;
                Publish(0, 0, null, 0, EyeHitMapOperation.Started, null);
                EyeHitColliderRegistry.BeginRecording();
            }
            else if (command[0] == '-' && clientToken == token) EndQuest(true);
#endif
        }

        public static void EndQuest(bool acknowledge)
        {
#if !MANAGER_SERVER
            if (!acknowledge)
            {
                bool active = clientToken != null;
                clientToken = null;
                ClearOutgoing();
                if (active) EyeHitColliderRegistry.EndRecording();
                return;
            }
            if (clientToken == null) return;
            try
            {
                EyeHitColliderRegistry.EndRecording();
                Publish(0, 0, null, 0, EyeHitMapOperation.Stopped, null);
            }
            finally { clientToken = null; } // queued chunks retain their original token, including the stop barrier
#endif
        }

        public static bool RequiresSnapshotAcknowledgement
        {
            get
            {
#if !MANAGER_SERVER
                return clientToken != null;
#else
                return false;
#endif
            }
        }

        public static bool IsCurrentSnapshotAcknowledged(long session, int epoch)
        {
#if !MANAGER_SERVER
            return clientToken != null && !sendFailed && currentLayout != null && currentSession == session &&
                currentEpoch == epoch && latestSnapshot > 0 && ackedSnapshot == latestSnapshot;
#else
            return false;
#endif
        }

        public static void Watermark(long session, int epoch, int frame)
        {
#if !MANAGER_SERVER
            if (clientToken != null && session == currentSession && epoch == currentEpoch && currentLayout != null)
                Publish(session, epoch, currentLayout, frame, EyeHitMapOperation.Watermark, null);
#endif
        }

#if !MANAGER_SERVER
        private static long currentSession;
        private static int currentEpoch;
        private static string currentLayout;
#endif
        public static void Publish(long session, int epoch, string layoutId, int frame,
            EyeHitMapOperation operation, EyeHitColliderEntry[] entries)
        {
#if !MANAGER_SERVER
            if (clientToken == null || sendFailed || !NetworkClient.isConnected) return;
            if (operation == EyeHitMapOperation.Snapshot)
            {
                currentSession = session;
                currentEpoch = epoch;
                currentLayout = layoutId;
                latestSnapshot = clientSequence + 1;
            }
            else if (operation == EyeHitMapOperation.EndEpoch || operation == EyeHitMapOperation.Started)
                currentLayout = null;
            // Registry hands over detached arrays. No Collider, GameObject or mutable list survives
            // this call. Let Mirror serialize bounded chunks on the main thread over subsequent frames.
            if (outgoing.Count >= 8192)
            {
                FailSend("Pending batch limit exceeded.");
                return;
            }
            if (outgoing.Count == 0) NetworkLoop.OnLateUpdate += PumpQuest;
            outgoing.Enqueue(new EyeHitColliderMapMessage { recording = clientToken, sequence = ++clientSequence,
                session = session, epoch = epoch, frame = frame, layoutId = layoutId, operation = operation,
                total = entries?.Length ?? 0, entries = entries });
#endif
        }

#if !MANAGER_SERVER
        private static void PumpQuest()
        {
            if (!NetworkClient.isConnected) { EndQuest(false); return; }
            try
            {
                for (int i = 0; i < ChunksPerFrame && outgoing.Count != 0; i++)
                {
                    var chunk = outgoing.Peek();
                    chunk.offset = nextClientOffset;
                    if (chunk.total > ChunkRows)
                    {
                        int count = Math.Min(ChunkRows, chunk.total - nextClientOffset);
                        var slice = new EyeHitColliderEntry[count];
                        Array.Copy(chunk.entries, nextClientOffset, slice, 0, count);
                        chunk.entries = slice;
                    }
                    NetworkClient.Send(chunk, Channels.Reliable);
                    nextClientOffset += chunk.entries?.Length ?? 0;
                    if (nextClientOffset == chunk.total)
                    {
                        outgoing.Dequeue();
                        nextClientOffset = 0;
                    }
                }
                if (outgoing.Count == 0) NetworkLoop.OnLateUpdate -= PumpQuest;
            }
            catch (Exception error) { FailSend(error.Message); }
        }

        private static void ClearOutgoing()
        {
            NetworkLoop.OnLateUpdate -= PumpQuest;
            outgoing.Clear();
            nextClientOffset = 0;
        }

        private static void FailSend(string reason)
        {
            sendFailed = true;
            ClearOutgoing(); // keep the current token, and its release guard, until Stop or disconnect
            Debug.LogError("[EyeHitColliders] Cannot send this recording's map: " + reason);
        }
#endif

#if MANAGER_SERVER
        private static string token, directory;
        private static Action<string> finalized;
        private static EyeHitColliderFile file;
        private static bool stopping;
        private static double nextOffer, deadline;
        private static readonly Dictionary<int, int> offers = new Dictionary<int, int>();
        private static readonly HashSet<int> acknowledged = new HashSet<int>();
        private static readonly HashSet<int> stopped = new HashSet<int>();

        public static bool Closing => stopping;

        public static void StartServerHandler() =>
            NetworkServer.ReplaceHandler<EyeHitColliderMapMessage>(Receive);

        public static void BeginServer(string folder, Action<string> onFinalized)
        {
            if (token != null) throw new InvalidOperationException("The previous eye collider session is still open.");
            token = Guid.NewGuid().ToString("N");
            directory = folder;
            finalized = onFinalized;
            if (NetworkServer.active) StartServerHandler();
            nextOffer = 0;
            TickServer();
        }

        public static void TickServer()
        {
            if (token == null) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (stopping)
            {
                if (now >= deadline || AllPeersStopped()) FinishServer();
                return;
            }
            while (file != null && file.TryTakeReceipt(out var receipt))
                SendControlText(FormattableString.Invariant($"={token}/{receipt.session}/{receipt.epoch}/{receipt.sequence}"));
            if (now < nextOffer || !NetworkServer.active) return;
            nextOffer = now + 2;
            OfferToReadyPeers(false);
        }

        // Call before the reliable layout release RPC. A recently ready participant must
        // have the recording token before processing a layout that requires a mapping receipt.
        public static void OfferBeforeLayoutRelease()
        {
            if (NetworkServer.active && token != null && !stopping) OfferToReadyPeers(true);
        }

        private static void OfferToReadyPeers(bool layoutBoundary)
        {
            if (NetworkClient.localPlayer == null || GameModule.Event == null) return;
            bool send = false;
            foreach (var peer in NetworkServer.connections.Values)
            {
                if (peer == null || !peer.isReady || peer is LocalConnectionToClient ||
                    acknowledged.Contains(peer.connectionId)) continue;
                offers.TryGetValue(peer.connectionId, out int retries);
                if (!layoutBoundary && retries >= 3) continue; // legacy client or missing experimental scene
                offers[peer.connectionId] = retries + 1;
                send = true;
            }
            if (send) SendControlText("+" + token);
        }

        private static void SendControlText(string command)
        {
            if (!NetworkServer.active || token == null || NetworkClient.localPlayer == null || GameModule.Event == null) return;
            GameModule.Event.FireNow(NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(ControlChannel, command, ECallState.CLIENT_RPC));
        }

        private static void Receive(NetworkConnectionToClient peer, EyeHitColliderMapMessage m)
        {
            if (peer is LocalConnectionToClient || token == null || token != m.recording ||
                !offers.ContainsKey(peer.connectionId) || stopped.Contains(peer.connectionId)) return;
            if (file == null) file = new EyeHitColliderFile(directory);
            acknowledged.Add(peer.connectionId);
            file.Receive(peer.connectionId, m);
            if (m.operation == EyeHitMapOperation.Stopped && stopping) stopped.Add(peer.connectionId);
        }

        public static void DisconnectServerPeer(int connection)
        {
            if (offers.Remove(connection))
            {
                file?.Disconnect(connection);
                bool wasMapping = acknowledged.Remove(connection);
                bool ended = stopped.Remove(connection);
                if (wasMapping && !ended) Debug.LogWarning("[EyeHitColliders] Quest disconnected. Unverified tail excluded.");
            }
        }

        public static void RequestStop()
        {
            if (token == null || stopping) return;
            stopping = true;
            deadline = Time.realtimeSinceStartupAsDouble + 5;
            if (offers.Count > 0) SendControlText("-" + token);
            if (offers.Count == 0 || AllPeersStopped()) FinishServer();
        }

        private static bool AllPeersStopped()
        {
            // Give even a just-requested snapshot time to reply; legacy headsets send no status.
            foreach (var pair in offers)
                if (!stopped.Contains(pair.Key) && (acknowledged.Contains(pair.Key) || pair.Value < 3)) return false;
            return true;
        }

        public static void ShutdownServerRecording()
        {
            if (token == null) return;
            try { RequestStop(); }
            finally { if (token != null) FinishServer(); }
        }

        private static void FinishServer()
        {
            try
            {
                if (file == null && offers.Count > 0)
                    Debug.LogWarning("[EyeHitColliders] No mapping received from Quest for this recording.");
                if (file != null)
                {
                    if (!AllPeersStopped())
                        Debug.LogWarning("[EyeHitColliders] Stop unconfirmed. Unverified tails excluded.");
                    if (file.Finish()) finalized?.Invoke(directory);
                    if (file.IgnoredBatches != 0)
                        Debug.LogWarning("[EyeHitColliders] Missing/invalid batches: " + file.IgnoredBatches);
                }
            }
            catch (Exception error) { Debug.LogError("[EyeHitColliders] " + error); }
            finally
            {
                file = null;
                finalized = null;
                token = directory = null;
                stopping = false;
                offers.Clear();
                acknowledged.Clear();
                stopped.Clear();
            }
        }
#endif
    }
}
