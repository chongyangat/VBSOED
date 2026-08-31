using System;
using Mirror;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Direct Mirror transport independent of a spawned player object. Samples
    /// use the unreliable channel so hand tracking cannot head-of-line block
    /// gameplay; per-hand sequence numbers make packet loss observable.
    /// </summary>
    public static class HandRigidPoseMirrorTransport
    {
#if MANAGER_SERVER
        private static Action<int, HandRigidPoseBatchMessage> s_BatchHandler;
        private static Action<int, HandRigidPoseStatusMessage> s_StatusHandler;
#endif

        public static void BeginServerReception(
            Action<int, HandRigidPoseBatchMessage> batchHandler,
            Action<int, HandRigidPoseStatusMessage> statusHandler)
        {
#if MANAGER_SERVER
            s_BatchHandler = batchHandler;
            s_StatusHandler = statusHandler;
            if (!NetworkServer.active)
            {
                return;
            }

            NetworkServer.ReplaceHandler<HandRigidPoseBatchMessage>(
                OnServerBatchReceived);
            NetworkServer.ReplaceHandler<HandRigidPoseStatusMessage>(
                OnServerStatusReceived);
#endif
        }

        public static void EndServerReception()
        {
#if MANAGER_SERVER
            s_BatchHandler = null;
            s_StatusHandler = null;
            if (NetworkServer.active)
            {
                NetworkServer.UnregisterHandler<HandRigidPoseBatchMessage>();
                NetworkServer.UnregisterHandler<HandRigidPoseStatusMessage>();
            }
#endif
        }

        public static bool TrySendControl(
            uint sessionId,
            bool recording,
            bool recordLeftHand,
            bool recordRightHand,
            out int recipientCount,
            out string failureReason)
        {
            recipientCount = 0;
#if MANAGER_SERVER
            if (!NetworkServer.active)
            {
                failureReason = "Mirror server is not active.";
                return false;
            }

            // Mirror clears custom handlers between server sessions.
            NetworkServer.ReplaceHandler<HandRigidPoseBatchMessage>(
                OnServerBatchReceived);
            NetworkServer.ReplaceHandler<HandRigidPoseStatusMessage>(
                OnServerStatusReceived);

            var message = new HandRigidPoseControlMessage
            {
                ProtocolVersion = HandRigidPoseProtocol.CurrentVersion,
                SessionId = sessionId,
                Recording = recording,
                RecordLeftHand = recordLeftHand,
                RecordRightHand = recordRightHand
            };

            foreach (NetworkConnectionToClient connection
                     in NetworkServer.connections.Values)
            {
                if (connection == null ||
                    !connection.isReady ||
                    connection is LocalConnectionToClient)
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
            return true;
#else
            failureReason = "Hand recording controls are manager-only.";
            return false;
#endif
        }

#if MANAGER_SERVER
        private static void OnServerBatchReceived(
            NetworkConnectionToClient connection,
            HandRigidPoseBatchMessage message)
        {
            if (message.ProtocolVersion != HandRigidPoseProtocol.CurrentVersion)
            {
                return;
            }

            s_BatchHandler?.Invoke(connection.connectionId, message);
        }

        private static void OnServerStatusReceived(
            NetworkConnectionToClient connection,
            HandRigidPoseStatusMessage message)
        {
            if (message.ProtocolVersion != HandRigidPoseProtocol.CurrentVersion)
            {
                return;
            }

            s_StatusHandler?.Invoke(connection.connectionId, message);
        }
#endif
    }
}
