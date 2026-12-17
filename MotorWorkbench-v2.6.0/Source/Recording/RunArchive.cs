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

        readonly BlockingCollection<Entry> pending = new BlockingCollection<Entry>();
        readonly int rawCapacity;
        int dropped,jitter;
        public string Statistics { get { return "周期抖动 "+jitter+" 次 · "+(dropped==0?"原始帧无丢弃":"原始帧存在丢弃 "+dropped+" 条"); } }
        readonly Thread writer;
        readonly long origin = Stopwatch.GetTimestamp();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        string failure;
        int closed;
        public readonly string Folder;
        public static string Root
        {
            get { return ArchiveSettings.ResolveRoot(); }
        }

        static string ExtractRunLabel(object plan, System.Collections.Generic.Dictionary<string, object> bench)
        {
            string scheme = bench != null && bench.ContainsKey("presetName") ? Convert.ToString(bench["presetName"]) : "";
            if (string.IsNullOrWhiteSpace(scheme) && bench != null && bench.ContainsKey("jointModule"))
            {
                var jm = bench["jointModule"] as System.Collections.Generic.Dictionary<string, object>;
                if (jm != null && jm.ContainsKey("model")) scheme = Convert.ToString(jm["model"]);
            }
            string planName = "";
            if (plan != null)
            {
                var t = plan.GetType();
                var nameProp = t.GetProperty("Name") ?? t.GetProperty("Title") ?? t.GetProperty("Id");
                if (nameProp != null) planName = Convert.ToString(nameProp.GetValue(plan, null));
                else
                {
                    var nameField = t.GetField("name") ?? t.GetField("Name") ?? t.GetField("id");
                    if (nameField != null) planName = Convert.ToString(nameField.GetValue(plan));
                }
            }
            if (!string.IsNullOrWhiteSpace(scheme) && !string.IsNullOrWhiteSpace(planName))
                return scheme + "_" + planName;
            return !string.IsNullOrWhiteSpace(scheme) ? scheme : planName;
        }

        public RunArchive(string root, object plan, H723Connection board,int capacity=8192,System.Collections.Generic.Dictionary<string,object> bench=null,int? mode=null,object calibration=null,string port=null,string runId=null,string angleSource=null)
        {
            rawCapacity=capacity;
            Folder = ArchiveSettings.MakeUniqueFolder(root, ExtractRunLabel(plan, bench));
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "manifest.json"), json.Serialize(new {
                jointModule=bench!=null&&bench.ContainsKey("jointModule")?bench["jointModule"]:null,
                transmission=bench!=null&&bench.ContainsKey("transmission")?bench["transmission"]:null,
                calibrationSource=calibration,auxEncoderMode=mode,auxEncoderPort=port,importedBench=bench,
                runId,angleSource,schema = 1, utc = DateTime.UtcNow.ToString("o"), originTicks = origin, ticksPerSecond = Stopwatch.Frequency,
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
                // Keep measurements, limits and stop evidence even under raw frame pressure.
                if ((value is BoardFrame || kind=="flange" || kind=="debug") && pending.Count>=rawCapacity)
                {
                    Interlocked.Increment(ref dropped);
                    return;
                }
                if(kind=="jitter") Interlocked.Increment(ref jitter);
                pending.Add(entry);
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
                stop = stop.State.ToString(), stopMessage = stop.Message, message, error, droppedArchiveEvents=dropped, jitterCount=jitter, statistics=Statistics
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
