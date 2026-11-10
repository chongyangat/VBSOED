using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace GameLogic
{
    // Single PC worker. A complete validated snapshot is appended to the partial journal before
    // later deltas are processed. Only a finalized interval table is exposed at the canonical name.
    internal sealed class EyeHitColliderFile
    {
        public const string Name = "EyeHitColliders.csv";
        private const int MaxPendingMessages = 32768;
        private const string Header = "EyeGeometrySessionId,sceneLoadEpoch,layoutId,colliderInstanceId,objectType,productId,skuKey,productName,validFromFrame,validToFrame";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private sealed class Interval
        {
            public long session;
            public int epoch, from, to;
            public string layout;
            public EyeHitColliderEntry identity;
        }

        private sealed class Peer
        {
            public int expected = 1, nextOffset, watermark;
            public long session;
            public int epoch;
            public string layout;
            public bool mapped;
            public EyeHitColliderMapMessage batch;
            public readonly List<EyeHitColliderEntry> staged = new List<EyeHitColliderEntry>();
            public readonly Dictionary<int, Interval> active = new Dictionary<int, Interval>();
        }

        private struct Work
        {
            public int connection;
            public bool lost;
            public EyeHitColliderMapMessage message;
        }

        internal struct SnapshotReceipt
        {
            public long session;
            public int epoch, sequence;
        }

        private readonly Queue<SnapshotReceipt> receipts = new Queue<SnapshotReceipt>();
        public bool TryTakeReceipt(out SnapshotReceipt receipt)
        {
            lock (receipts)
            {
                if (receipts.Count > 0) { receipt = receipts.Dequeue(); return true; }
                receipt = default;
                return false;
            }
        }

        private readonly string folder;
        private readonly Thread thread;
        private readonly Queue<Work> queue = new Queue<Work>();
        private readonly Dictionary<int, Peer> peers = new Dictionary<int, Peer>();
        private readonly List<Interval> intervals = new List<Interval>();
        private StreamWriter journal;
        private bool closing;
        private Exception failure;
        private int ignoredBatches;
        public int IgnoredBatches => ignoredBatches;

        public EyeHitColliderFile(string folder)
        {
            this.folder = folder;
            thread = new Thread(Run) { IsBackground = true, Name = "Eye hit collider table" };
            thread.Start();
        }

        public void Receive(int connection, EyeHitColliderMapMessage message) =>
            Push(new Work { connection = connection, message = message });
        public void Disconnect(int connection) => Push(new Work { connection = connection, lost = true });

        private void Push(Work work)
        {
            lock (queue)
            {
                if (closing) return;
                if (queue.Count >= MaxPendingMessages)
                {
                    failure = new IOException("Eye collider input queue exhausted before disk write completed.");
                    closing = true;
                    queue.Clear();
                    Monitor.Pulse(queue);
                    return;
                }
                queue.Enqueue(work);
                Monitor.Pulse(queue);
            }
        }

        public bool Finish()
        {
            lock (queue)
            {
                closing = true;
                Monitor.Pulse(queue);
            }
            thread.Join();
            if (failure != null) throw new IOException("Eye collider table could not be finalized.", failure);
            return File.Exists(Path.Combine(folder, Name));
        }

        private void Run()
        {
            try
            {
                using (journal = new StreamWriter(new FileStream(Path.Combine(folder, Name + ".partial"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)))
                {
                    journal.WriteLine("peer,sequence,event," + Header);
                    while (true)
                    {
                        Work work;
                        lock (queue)
                        {
                            while (queue.Count == 0 && !closing) Monitor.Wait(queue);
                            if (queue.Count == 0) break;
                            work = queue.Dequeue();
                        }
                        if (work.lost)
                        {
                            if (peers.TryGetValue(work.connection, out var peer))
                            {
                                End(peer, peer.watermark);
                                peers.Remove(work.connection);
                            }
                        }
                        else Consume(work.connection, work.message);
                    }
                    if (failure != null) return; // preserve the partial journal, no incomplete canonical file
                    foreach (var peer in peers.Values) End(peer, peer.watermark);
                }
                // A crashed/failed write can leave a journal or .tmp, never a half-published table.
                string destination = Path.Combine(folder, Name);
                using (var output = new StreamWriter(new FileStream(destination + ".tmp", FileMode.CreateNew,
                    FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
                {
                    output.WriteLine(Header);
                    foreach (var row in intervals)
                        if (row.to > row.from) output.WriteLine(CsvRow(row, true));
                }
                File.Move(destination + ".tmp", destination);
                File.Delete(destination + ".partial");
            }
            catch (Exception ex)
            {
                lock (queue) { failure = ex; closing = true; queue.Clear(); }
            }
        }

        private void Consume(int connection, EyeHitColliderMapMessage m)
        {
            if (!peers.TryGetValue(connection, out var peer))
                peers.Add(connection, peer = new Peer());
            if (m.sequence < peer.expected) return;
            if (m.sequence > peer.expected)
            {
                Reject(peer, m.sequence);
                peer.expected = m.sequence;
            }
            int count = m.entries == null ? 0 : m.entries.Length;
            if (m.offset >= 0 && count > 0 && m.offset < peer.nextOffset &&
                m.offset <= peer.nextOffset - count && SameBatch(m, peer.batch))
            {
                bool identical = true;
                for (int i = 0; i < count && identical; ++i)
                {
                    var old = peer.staged[m.offset + i];
                    var entry = m.entries[i];
                    identical = old.colliderInstanceId == entry.colliderInstanceId && old.productId == entry.productId &&
                        old.objectType == entry.objectType && old.skuKey == entry.skuKey && old.productName == entry.productName;
                }
                if (identical) return;
            }
            if (m.offset != peer.nextOffset || m.total < 0 || m.total > 250000 ||
                m.offset < 0 || count > 16 || m.offset > m.total - count || (count == 0 && m.total != 0))
            {
                Reject(peer, m.sequence);
                return;
            }
            if (m.offset == 0) peer.batch = m;
            else if (!SameBatch(m, peer.batch))
            {
                Reject(peer, m.sequence);
                return;
            }
            if (count > 0) peer.staged.AddRange(m.entries);
            peer.nextOffset += count;
            if (peer.nextOffset < m.total) return;
            if (!Apply(connection, peer, m)) Reject(peer, m.sequence);
            peer.expected = m.sequence + 1;
            peer.nextOffset = 0;
            peer.staged.Clear();
        }

        private static bool SameBatch(EyeHitColliderMapMessage a, EyeHitColliderMapMessage b) =>
            a.session == b.session && a.epoch == b.epoch && a.frame == b.frame &&
            a.layoutId == b.layoutId && a.operation == b.operation && a.total == b.total;

        private void Reject(Peer peer, int sequence)
        {
            // A missing batch may have reassigned any collider. Keep only intervals before the
            // last proved boundary, never carry the previous open mapping into a gap.
            ++ignoredBatches;
            End(peer, peer.watermark);
            peer.expected = sequence + 1;
            peer.staged.Clear();
            peer.nextOffset = 0;
        }

        private bool Apply(int connection, Peer peer, EyeHitColliderMapMessage m)
        {
            if (m.operation == EyeHitMapOperation.Started) return m.total == 0 && m.sequence == 1;
            if (m.operation == EyeHitMapOperation.Stopped)
            {
                End(peer, peer.watermark);
                return m.total == 0;
            }
            if (m.session <= 0 || m.epoch <= 0 || m.frame < 0 || string.IsNullOrEmpty(m.layoutId)) return false;
            bool same = peer.mapped && peer.session == m.session && peer.epoch == m.epoch && peer.layout == m.layoutId;
            if (peer.session == m.session && (m.epoch < peer.epoch ||
                (peer.epoch == m.epoch && (m.frame < peer.watermark || m.layoutId != peer.layout)))) return false;
            if (m.operation != EyeHitMapOperation.Snapshot && !same) return false;
            if (m.operation == EyeHitMapOperation.Watermark || m.operation == EyeHitMapOperation.EndEpoch)
            {
                if (m.total != 0) return false;
                peer.watermark = m.frame;
                WriteBoundary(connection, m);
                journal.Flush();
                if (m.operation == EyeHitMapOperation.EndEpoch) End(peer, m.frame);
                return true;
            }
            if (m.operation != EyeHitMapOperation.Snapshot && m.operation != EyeHitMapOperation.Open &&
                m.operation != EyeHitMapOperation.Close) return false;
            // Validate the entire batch before touching the previous committed snapshot.
            var ids = new HashSet<int>();
            foreach (var entry in peer.staged)
            {
                if (entry.colliderInstanceId == 0 || !ids.Add(entry.colliderInstanceId)) return false;
                if (m.operation == EyeHitMapOperation.Close)
                {
                    if (!peer.active.ContainsKey(entry.colliderInstanceId)) return false;
                }
                else if (string.IsNullOrEmpty(entry.objectType) ||
                    (m.operation == EyeHitMapOperation.Open && peer.active.ContainsKey(entry.colliderInstanceId)))
                    return false;
            }
            if (m.operation == EyeHitMapOperation.Snapshot)
            {
                End(peer, same ? m.frame : peer.watermark);
                peer.session = m.session;
                peer.epoch = m.epoch;
                peer.layout = m.layoutId;
                peer.mapped = true;
            }
            peer.watermark = m.frame;
            // Write a header even for an empty snapshot, so its presence is durable in the journal.
            string prefix = connection.ToString(Invariant) + "," + m.sequence.ToString(Invariant) + ",";
            WriteBoundary(connection, m);
            foreach (var entry in peer.staged)
            {
                if (m.operation == EyeHitMapOperation.Close)
                {
                    var row = peer.active[entry.colliderInstanceId];
                    row.to = m.frame;
                    peer.active.Remove(entry.colliderInstanceId);
                    journal.WriteLine(prefix + "CloseRow," + CsvRow(row, true));
                }
                else
                {
                    var row = new Interval { session = m.session, epoch = m.epoch, layout = m.layoutId,
                        identity = entry, from = m.frame };
                    peer.active.Add(entry.colliderInstanceId, row);
                    intervals.Add(row);
                    journal.WriteLine(prefix + "OpenRow," + CsvRow(row, false));
                }
            }
            journal.Flush();
            if (m.operation == EyeHitMapOperation.Snapshot)
            {
                ((FileStream)journal.BaseStream).Flush(true);
                lock (receipts) receipts.Enqueue(new SnapshotReceipt { session = m.session, epoch = m.epoch, sequence = m.sequence });
            }
            return true;
        }

        private void WriteBoundary(int connection, EyeHitColliderMapMessage m)
        {
            journal.WriteLine(connection.ToString(Invariant) + "," + m.sequence.ToString(Invariant) + "," +
                m.operation + "," + m.session.ToString(Invariant) + "," + m.epoch.ToString(Invariant) + "," +
                Escape(m.layoutId) + ",,,,,," + m.frame.ToString(Invariant) + ",");
        }

        private static void End(Peer peer, int exclusive)
        {
            foreach (var row in peer.active.Values) row.to = exclusive;
            peer.active.Clear();
            peer.mapped = false;
        }

        private static string CsvRow(Interval row, bool hasEnd)
        {
            var entry = row.identity;
            return string.Join(",", row.session.ToString(Invariant), row.epoch.ToString(Invariant), Escape(row.layout),
                entry.colliderInstanceId.ToString(Invariant), Escape(entry.objectType),
                entry.productId >= 0 ? entry.productId.ToString(Invariant) : "", Escape(entry.skuKey),
                Escape(entry.productName), row.from.ToString(Invariant), hasEnd ? row.to.ToString(Invariant) : "");
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.IndexOfAny(CsvSpecials) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        private static readonly char[] CsvSpecials = { ',', '"', '\r', '\n' };
    }
}
