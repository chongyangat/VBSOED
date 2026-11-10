using System;
using System.IO;
using System.Linq;
using System.Threading;
using GameLogic;

namespace Mirror { public interface NetworkMessage { } }

internal static class Program
{
    private const long Session = 639298754594658380L;
    private static EyeHitColliderEntry Oreo(int collider) => new EyeHitColliderEntry {
        colliderInstanceId = collider, productId = 14, objectType = "product", skuKey = "Aoliao_yuanwei", productName = "奥利奥原味" };
    private static EyeHitColliderEntry Shelf(int collider) => new EyeHitColliderEntry {
        colliderInstanceId = collider, productId = -1, objectType = "shelf" };

    private static EyeHitColliderMapMessage Batch(int seq, int epoch, int frame, EyeHitMapOperation operation,
        params EyeHitColliderEntry[] entries) => new EyeHitColliderMapMessage {
            sequence = seq, session = Session, epoch = epoch, frame = frame, layoutId = "L1",
            operation = operation, total = entries.Length, entries = entries };

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (args.Length != 2 || args[0] != "--export")
                throw new ArgumentException("Use --export <new output directory>.");
            string destination = Path.GetFullPath(args[1]);
            if (Directory.Exists(destination)) throw new IOException("Export path already exists.");
            Directory.CreateDirectory(destination);
            var exported = new EyeHitColliderFile(destination);
            exported.Receive(1, Batch(1, 0, 0, EyeHitMapOperation.Started));
            exported.Receive(1, Batch(2, 1, 100, EyeHitMapOperation.Snapshot, Oreo(-21001), Oreo(-21002)));
            exported.Receive(1, Batch(3, 1, 150, EyeHitMapOperation.EndEpoch));
            exported.Receive(1, Batch(4, 2, 200, EyeHitMapOperation.Snapshot, Shelf(-21001)));
            exported.Receive(1, Batch(5, 2, 260, EyeHitMapOperation.EndEpoch));
            exported.Receive(1, Batch(6, 0, 0, EyeHitMapOperation.Stopped));
            Require(exported.Finish() && exported.IgnoredBatches == 0, "Cross-project export failed.");
            Console.WriteLine(Path.Combine(destination, EyeHitColliderFile.Name));
            return;
        }
        string root = Path.Combine(Path.GetTempPath(), "mosaic-eyehitmap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string normal = Directory.CreateDirectory(Path.Combine(root, "complete")).FullName;
            var file = new EyeHitColliderFile(normal);
            var items = Enumerable.Range(0, 23).Select(i => Shelf(i + 1)).ToList();
            items.Add(Oreo(-21001)); items.Add(Oreo(-21002));
            var first = Batch(2, 7, 100, EyeHitMapOperation.Snapshot, items.ToArray());
            file.Receive(10, Batch(1, 0, 0, EyeHitMapOperation.Started));
            first.entries = items.Take(16).ToArray();
            file.Receive(10, first);
            file.Receive(10, first); // duplicate chunk within the same logical snapshot
            Require(!file.TryTakeReceipt(out _), "Partial snapshot acknowledged.");
            first.offset = 16;
            first.entries = items.Skip(16).ToArray();
            file.Receive(10, first);
            EyeHitColliderFile.SnapshotReceipt receipt = default;
            Require(SpinWait.SpinUntil(() => file.TryTakeReceipt(out receipt), 3000) && receipt.epoch == 7 &&
                receipt.session == Session && receipt.sequence == 2, "Complete durable snapshot was not acknowledged.");
            Require(File.Exists(Path.Combine(normal, EyeHitColliderFile.Name + ".partial")), "Missing snapshot journal.");
            var close = Batch(3, 7, 120, EyeHitMapOperation.Close, Oreo(-21001));
            file.Receive(10, close);
            file.Receive(10, close); // retransmission
            var renamed = Oreo(-21001); renamed.productId = 15; renamed.productName = "A,\"B\"";
            file.Receive(10, Batch(4, 7, 120, EyeHitMapOperation.Open, renamed));
            file.Receive(10, Batch(5, 7, 125, EyeHitMapOperation.EndEpoch));
            file.Receive(10, Batch(6, 8, 130, EyeHitMapOperation.Snapshot, Oreo(-21001)));
            file.Receive(10, Batch(7, 8, 145, EyeHitMapOperation.EndEpoch));
            file.Receive(10, Batch(8, 0, 0, EyeHitMapOperation.Stopped));
            Require(file.Finish() && file.IgnoredBatches == 0, "Clean finish failed.");
            var lines = File.ReadAllLines(Path.Combine(normal, EyeHitColliderFile.Name));
            Require(lines.Length == 28, "Expected 27 independent collider intervals.");
            Require(lines.Contains(Session + ",7,L1,-21001,product,14,Aoliao_yuanwei,奥利奥原味,100,120"), "Wrong first Oreo.");
            Require(lines.Contains(Session + ",7,L1,-21002,product,14,Aoliao_yuanwei,奥利奥原味,100,125"), "Second collider lost.");
            Require(lines.Contains(Session + ",7,L1,-21001,product,15,Aoliao_yuanwei,\"A,\"\"B\"\"\",120,125"), "CSV escaping.");
            Require(lines.Contains(Session + ",8,L1,-21001,product,14,Aoliao_yuanwei,奥利奥原味,130,145"), "L1 reload conflated.");
            Require(lines.Contains(Session + ",7,L1,1,shelf,,,,100,125"), "Non-product has product fields.");
            Require(!File.Exists(Path.Combine(normal, EyeHitColliderFile.Name + ".partial")), "Unfinalized journal after close.");

            string interrupted = Directory.CreateDirectory(Path.Combine(root, "interrupted")).FullName;
            file = new EyeHitColliderFile(interrupted);
            file.Receive(11, Batch(1, 0, 0, EyeHitMapOperation.Started));
            file.Receive(11, Batch(2, 1, 1, EyeHitMapOperation.Snapshot, Shelf(3)));
            file.Receive(11, Batch(3, 1, 5, EyeHitMapOperation.Watermark));
            file.Receive(11, Batch(5, 1, 19, EyeHitMapOperation.Open, Oreo(4))); // omitted seq 4: state is unknown
            file.Receive(11, Batch(6, 1, 21, EyeHitMapOperation.Snapshot, Oreo(3)));
            file.Receive(11, Batch(7, 1, 25, EyeHitMapOperation.Watermark));
            file.Disconnect(11);
            file.Receive(12, Batch(1, 0, 0, EyeHitMapOperation.Started));
            var next = Batch(2, 1, 2, EyeHitMapOperation.Snapshot, Shelf(3)); next.session = Session + 1;
            file.Receive(12, next);
            next = Batch(3, 1, 8, EyeHitMapOperation.EndEpoch); next.session = Session + 1;
            file.Receive(12, next);
            Require(file.Finish() && file.IgnoredBatches > 0, "Gap was silently accepted.");
            lines = File.ReadAllLines(Path.Combine(interrupted, EyeHitColliderFile.Name));
            Require(lines.Length == 4 && lines.Contains(Session + ",1,L1,3,shelf,,,,1,5") &&
                lines.Contains(Session + ",1,L1,3,product,14,Aoliao_yuanwei,奥利奥原味,21,25") &&
                lines.Contains((Session+1) + ",1,L1,3,shelf,,,,2,8"), "Stale peer/gap coverage or truncated Int64 session.");
            Console.WriteLine("PASS durable chunk ACK, stop/drain, signed collider, multi-collider, same-frame reuse, reload, independent sessions, quoted CSV, duplicate, gap and disconnect.");
        }
        finally { Directory.Delete(root, true); }
    }
}
