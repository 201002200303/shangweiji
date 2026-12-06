using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    // Only the writer touches JSON or disk during motion. An absent result
    // marker means an interrupted archive, even if the last line is readable.
    internal sealed class RunArchive : ICapture, IDisposable
    {
        sealed class Entry
        {
            public long ticks;
            public string kind;
            public object value;
        }

        readonly BlockingCollection<Entry> pending = new BlockingCollection<Entry>(8192);
        readonly Thread writer;
        readonly long origin = Stopwatch.GetTimestamp();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        string failure;
        int closed;
        public readonly string Folder;
        public static string Root
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MotorWorkbench", "Runs"); }
        }

        public RunArchive(string root, object plan, H723Connection board)
        {
            Folder = Path.Combine(root, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "manifest.json"), json.Serialize(new {
                schema = 1, utc = DateTime.UtcNow.ToString("o"), originTicks = origin, ticksPerSecond = Stopwatch.Frequency,
                version = typeof(RunArchive).Assembly.GetName().Version.ToString(),
                simulated = board.IsVirtual, boot = board.Features.BootId, firmware = board.Features.Version, plan
            }), Encoding.UTF8);
            var file = new StreamWriter(Path.Combine(Folder, "events.jsonl"), false, new UTF8Encoding(false));
            writer = new Thread(() => Write(file)) { IsBackground = true, Name = "MWB-Archive" };
            writer.Start();
        }

        void Write(StreamWriter file)
        {
            try
            {
                using (file)
                {
                    int count = 0;
                    foreach (var row in pending.GetConsumingEnumerable())
                    {
                        var frame = row.value as BoardFrame;
                        if (frame != null) row.value = Convert.ToBase64String(BoardProtocol.Encode(frame));
                        file.WriteLine(json.Serialize(row));
                        if (++count % 32 == 0) file.Flush();
                    }
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref failure, "写入失败 · " + ex.Message, null); }
        }

        public void Frame(string direction, BoardFrame frame) { Event(direction, frame); }
        public void Event(string kind, object value)
        {
            var entry = new Entry { ticks = Stopwatch.GetTimestamp() - origin, kind = kind, value = value };
            try
            {
                if (!pending.TryAdd(entry))
                    Interlocked.CompareExchange(ref failure, "原始记录积压达到 8192 条，采集不完整。请检查磁盘空间和写入速度。", null);
            }
            catch (InvalidOperationException) { /* A detached reader may finish an in-flight notification. */ }
        }

        public void Check()
        {
            var reason = Volatile.Read(ref failure);
            if (reason != null) throw new IOException("试验记录 · " + reason + " · " + Folder);
        }

        public void Finish(BoardStopResult stop, string message, string error)
        {
            Dispose();
            Check();
            string target = Path.Combine(Folder, "result.json");
            File.WriteAllText(target + ".tmp", json.Serialize(new {
                stop = stop.State.ToString(), stopMessage = stop.Message, message, error
            }), Encoding.UTF8);
            File.Move(target + ".tmp", target);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) == 0) pending.CompleteAdding();
            writer.Join();
        }
    }
}
