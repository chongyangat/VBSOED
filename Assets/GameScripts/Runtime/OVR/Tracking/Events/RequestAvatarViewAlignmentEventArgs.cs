using GameFramework;
using GameFramework.Event;

namespace GameMain
{
    /// <summary>
    /// Requests an exact HMD alignment to the active motion-capture avatar.
    /// The runtime tracking layer raises this after a Meta system recenter has settled;
    /// the hot-update gameplay layer owns the avatar lookup and target-pose calculation.
    /// </summary>
    public sealed class RequestAvatarViewAlignmentEventArgs : GameEventArgs
    {
        public static readonly int EventId =
            typeof(RequestAvatarViewAlignmentEventArgs).GetHashCode();

        public override int Id => EventId;

        public string Reason { get; private set; }

        public static RequestAvatarViewAlignmentEventArgs Create(string reason)
        {
            RequestAvatarViewAlignmentEventArgs args =
                ReferencePool.Acquire<RequestAvatarViewAlignmentEventArgs>();
            args.Reason = reason;
            return args;
        }

        public override void Clear()
        {
            Reason = null;
        }
    }
}
