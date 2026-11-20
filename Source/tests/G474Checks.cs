using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class G474Checks
    {
        public static void Run(string directory)
        {
            var link = new SimulatedBoard(Encoding.GetEncoding(936));
            using (var session = new G474Session(link, 500))
            {
                Check(link.Commands.Count == 0, "opening G474 must not send commands");
                session.Probe();
                Check(session.BoardConfirmed && !session.MayBeRunning, "probe distinguishes board response from test state");
                var oldCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
                try
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                    session.Start(.25m, 1.2m, 3);
                }
                finally { System.Threading.Thread.CurrentThread.CurrentCulture = oldCulture; }
                Check(session.MayBeRunning, "Test18 acknowledgment must update state");
                Check(session.Latest != null && session.Latest.CycleMs == 123 && session.Latest.Torque == -2.5,
                    "split GBK telemetry interleaved with commands");
                session.Stop();
                Check(!session.MayBeRunning, "Test0 acknowledgment must release running state");
                Check(link.Commands.SequenceEqual(new[] { "TP=0.00", "TP=0.00", "TS=1.2", "TT=3", "T=18", "TP=0.25", "TP=0.00", "T=0" }),
                    "G474 command order, locale and stop sequence");
            }

            link = new SimulatedBoard(Encoding.UTF8);
            using (var session = new G474Session(link, 500))
            {
                session.Probe();
                link.Ignore = "T=18";
                ExpectFailure(() => session.Start(.2m, 1, 2));
                Check(!session.MayBeRunning && link.Commands.Last() == "T=0", "lost start reply must attempt zero and exit");
                link.Ignore = null;
                session.Start(.2m, 1, 2);
                link.Ignore = "TP=0.00";
                ExpectFailure(session.Stop);
                Check(session.MayBeRunning && link.Commands.Last() == "TP=0.00", "missing zero reply must leave stop unconfirmed");
                link.Ignore = null;
                session.Stop();
            }

            using (var window = new G474Window(null))
            {
                window.Show();
                Application.DoEvents();
                using (var image = new Bitmap(window.Width, window.Height))
                {
                    window.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(directory, "g474-test18.png"));
                }
                window.Close();
            }
            Console.WriteLine("PASS: G474 text replies, UTF-8/GBK, split telemetry, command order, start timeout cleanup and unconfirmed stop");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void ExpectFailure(Action operation)
        {
            try { operation(); }
            catch (TimeoutException) { return; }
            catch (IOException) { return; }
            throw new InvalidOperationException("expected failed G474 operation");
        }

        private sealed class SimulatedBoard : IG474Link
        {
            private readonly BlockingCollection<byte> bytes = new BlockingCollection<byte>();
            private readonly Encoding encoding;
            public readonly List<string> Commands = new List<string>();
            public string Ignore;

            public SimulatedBoard(Encoding encoding) { this.encoding = encoding; }

            public void Write(string command)
            {
                Commands.Add(command);
                if (command == Ignore) return;
                string[] fields = command.Split('=');
                string reply;
                switch (fields[0])
                {
                    case "TP": reply = "已设置正弦电流峰值为：" + fields[1] + " A"; break;
                    case "TS": reply = "已设置正弦周期为：" + fields[1] + " s (运动1.2 s + 休息0.8 s)"; break;
                    case "TT": reply = "已设置总周期为：" + fields[1] + " s (运动1.2 s + 休息1.8 s)"; break;
                    case "T": reply = "测试" + fields[1] + "启动, 状态已自动复位"; break;
                    default: throw new InvalidOperationException("unexpected G474 command " + command);
                }
                string sample = "时间:123,转矩:-2.50,反馈电流:0.12,速度:-0.02,温度:29.00\r\n";
                foreach (byte value in encoding.GetBytes(sample + reply + "\r\n")) bytes.Add(value);
            }

            public int Read(byte[] buffer)
            {
                if (!bytes.TryTake(out buffer[0], 20)) return 0;
                int count = 1;
                while (count < 3 && bytes.TryTake(out buffer[count])) count++;
                return count;
            }

            public void Dispose() { bytes.CompleteAdding(); }
        }
    }
}
