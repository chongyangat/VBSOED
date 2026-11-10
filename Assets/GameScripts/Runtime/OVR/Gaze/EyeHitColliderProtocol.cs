namespace GameLogic
{
    // Immutable once queued. Unity object references never cross the transport/writer boundary.
    public struct EyeHitColliderEntry
    {
        public int colliderInstanceId, productId; // -1 for a non-product.
        public string objectType, skuKey, productName;
    }

    public enum EyeHitMapOperation : byte { Started, Snapshot, Open, Close, EndEpoch, Watermark, Stopped }

    // Each logical batch has one sequence and may span multiple reliable Mirror messages.
    public struct EyeHitColliderMapMessage : Mirror.NetworkMessage
    {
        public string recording;
        public int sequence, epoch, frame, offset, total;
        public long session;
        public string layoutId;
        public EyeHitMapOperation operation;
        public EyeHitColliderEntry[] entries;
    }
}
