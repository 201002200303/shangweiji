using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MotorWorkbench
{
    internal interface IG474Link : IDisposable
    {
        void Write(string command);
        int Read(byte[] buffer);
    }

    internal sealed class G474Serial : IG474Link
    {
        private readonly SerialPort port;

        public G474Serial(string name)
        {
            port = new SerialPort(name, 115200, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None, ReadTimeout = 100, WriteTimeout = 500
            };
            try { port.Open(); }
            catch { port.Dispose(); throw; }
        }

        public void Write(string command) { port.Write(command + "\r\n"); }
        public int Read(byte[] buffer)
        {
            try { return port.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { return 0; }
        }
        public void Dispose() { port.Dispose(); }
    }

    internal sealed class G474Sample
    {
        private const string Number = @"([-+]?\d+(?:\.\d+)?)";
        private static readonly Regex Pattern = new Regex(
            @"^时间:(\d+),转矩:" + Number + ",反馈电流:" + Number + ",速度:" + Number + ",温度:" + Number + "$",
            RegexOptions.CultureInvariant);

        public readonly DateTimeOffset ReceivedUtc = DateTimeOffset.UtcNow;
        public readonly double CycleMs, Torque, Current, Speed, Temperature;

        private G474Sample(Match match)
        {
            CycleMs = Parse(match, 1); Torque = Parse(match, 2); Current = Parse(match, 3);
            Speed = Parse(match, 4); Temperature = Parse(match, 5);
        }

        private static double Parse(Match match, int group)
        {
            return double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        }

        public static G474Sample Read(string line)
        {
            var match = Pattern.Match(line);
            if (!match.Success) return null;
            try { return new G474Sample(match); }
            catch (OverflowException) { return null; }
        }
    }

    internal sealed class G474Session : IDisposable
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Encoding LegacyChinese = Encoding.GetEncoding(54936);
        private readonly IG474Link link;
        private readonly object gate = new object();
        private readonly Task reader;
        private readonly int timeout;
        private readonly StringBuilder trace = new StringBuilder();
        private volatile bool disposed;
        private Func<string, bool> matches;
        private TaskCompletionSource<string> reply;
        private G474Sample latest;
        private string failure;

        // The form serializes operations. One reader handles both replies and streaming telemetry.
        public G474Session(IG474Link link, int timeout = 1500)
        {
            this.link = link;
            this.timeout = timeout;
            reader = Task.Factory.StartNew(ReadLoop, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public G474Sample Latest { get { lock (gate) return latest; } }
        public string Failure { get { lock (gate) return failure; } }
        public bool BoardConfirmed { get; private set; }
        public bool MayBeRunning { get; private set; }

        public string DrainTrace()
        {
            lock (gate)
            {
                string result = trace.ToString();
                trace.Clear();
                return result;
            }
        }

        private void Trace(string line)
        {
            lock (gate)
            {
                if (trace.Length >= 32000) trace.Remove(0, 16000);
                trace.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(line);
            }
        }

        private void ReadLoop()
        {
            var chunk = new byte[2048];
            var line = new byte[4096];
            int length = 0;
            bool overflow = false;
            try
            {
                while (!disposed)
                {
                    int count = link.Read(chunk);
                    for (int i = 0; i < count; i++)
                    {
                        if (chunk[i] == 10)
                        {
                            if (!overflow && length > 0) ReceiveLine(line, length);
                            length = 0;
                            overflow = false;
                        }
                        else if (length < line.Length) line[length++] = chunk[i];
                        else overflow = true;
                    }
                }
            }
            catch (Exception error)
            {
                if (disposed) return;
                lock (gate)
                {
                    failure = error.Message;
                    if (reply != null) reply.TrySetException(new IOException("G474 串口读取失败。", error));
                }
                Trace("ERROR " + error.Message);
            }
        }

        private void ReceiveLine(byte[] buffer, int length)
        {
            string line;
            try { line = Utf8.GetString(buffer, 0, length).Trim(); }
            catch (DecoderFallbackException) { line = LegacyChinese.GetString(buffer, 0, length).Trim(); }
            var sample = G474Sample.Read(line);
            if (sample != null)
            {
                lock (gate) latest = sample;
                return;
            }
            Trace("RX " + line);
            lock (gate)
            {
                if (reply != null && matches(line)) reply.TrySetResult(line);
            }
        }

        private void Exchange(string command, Func<string, bool> match)
        {
            var pending = new TaskCompletionSource<string>();
            lock (gate)
            {
                if (disposed || failure != null) throw new IOException("G474 串口不可用。" + failure);
                if (reply != null) throw new InvalidOperationException("另一条 G474 命令正在等待回显。");
                reply = pending;
                matches = match;
            }
            try
            {
                Trace("TX " + command);
                link.Write(command);
                if (!pending.Task.Wait(timeout)) throw new TimeoutException(command + " 未收到匹配的 G474 文本回显。");
            }
            finally
            {
                lock (gate) { reply = null; matches = null; }
            }
        }

        private void SetNumber(string key, decimal value, string format, string prefix, string unit)
        {
            Exchange(key + "=" + value.ToString(format, CultureInfo.InvariantCulture), line =>
            {
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) return false;
                int end = line.IndexOf(unit, prefix.Length, StringComparison.Ordinal);
                decimal actual;
                return end >= 0 && decimal.TryParse(line.Substring(prefix.Length, end - prefix.Length),
                    NumberStyles.Number, CultureInfo.InvariantCulture, out actual) && actual == value;
            });
        }

        private void SetPeak(decimal value)
        {
            SetNumber("TP", value, "0.00", "已设置正弦电流峰值为：", " A");
        }

        public void Probe()
        {
            BoardConfirmed = false;
            SetPeak(0);
            BoardConfirmed = true;
        }

        public void Start(decimal peak, decimal period, int cycle)
        {
            if (!BoardConfirmed || MayBeRunning) throw new InvalidOperationException("请先验证板卡，并确认上一轮已收尾。");
            if (peak < 0 || peak > 327.67m || decimal.Round(peak, 2) != peak ||
                period < .1m || decimal.Round(period, 1) != period || cycle < period || cycle > 65535)
                throw new ArgumentException("检查峰值、正弦周期及总周期。总周期为整数秒且不小于正弦周期。");

            // Configure timing with zero amplitude. The nonzero amplitude is applied only after Test18 is confirmed.
            SetPeak(0);
            SetNumber("TS", period, "0.0", "已设置正弦周期为：", " s");
            SetNumber("TT", cycle, "0", "已设置总周期为：", " s");
            lock (gate) latest = null;
            MayBeRunning = true;
            try
            {
                SelectTest(18);
                SetPeak(peak);
            }
            catch (Exception startError)
            {
                try { Stop(); }
                catch (Exception stopError) { throw new IOException(startError.Message + " 停机未确认。" + stopError.Message, startError); }
                throw new IOException(startError.Message + " 板端已回显零峰值和退出测试。", startError);
            }
        }

        private void SelectTest(int test)
        {
            string number = test.ToString(CultureInfo.InvariantCulture);
            Exchange("T=" + number, line => line == "测试" + number + "启动, 状态已自动复位");
        }

        public void Stop()
        {
            MayBeRunning = true;
            SetPeak(0);
            // Give the motor task time to send zero current before exiting Test18.
            // Leaving the test first could leave the previous setpoint on the drive.
            Thread.Sleep(100);
            SelectTest(0);
            MayBeRunning = false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { link.Dispose(); }
            finally { reader.Wait(500); }
        }
    }
}
