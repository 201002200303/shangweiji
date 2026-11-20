using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class ThreeInOneChecks
    {
        private const string Captured = "DA_status=0,0,0,0 INA_status=0 BUS_mV=48138 CURRENT_uA=128864 SHUNT_uV=2835 ADC_status=0 ADC=3958,4007,4001,3999 OUT_mV=9895,10018,10003,9998";
        private const string SensorError = "DA_status=0,0,0,0 INA_status=1 BUS_mV=ERR CURRENT_uA=ERR SHUNT_uV=ERR ADC_status=1 ADC=ERR OUT_mV=ERR";

        public static void Run()
        {
            var reader = new ThreeInOneReader();
            var reports = new List<ThreeInOneSample>();
            Feed(reader, "Init_OK\r\n" + Captured.Substring(0, 36), reports.Add);
            Check(reports.Count == 0, "partial or unrelated line surfaced");
            Feed(reader, Captured.Substring(36) + "\r\n" + SensorError + "\n", reports.Add);
            Check(reports.Count == 2 && reports[0].BusMilliVolts == 48138 && reports[0].BusMicroAmps == 128864 &&
                reports[0].OutputMilliVolts[0] == 9895 && reports[0].OutputMilliVolts[3] == 9998, "captured report or units lost");
            Check(reports[1].BusMilliVolts == null && reports[1].BusMicroAmps == null && reports[1].OutputMilliVolts == null,
                "sensor error was rendered as a measurement");
            Feed(reader, Captured + new string('x', 290) + "\r\n" + Captured.Replace("128864", "-128864") + "\r", reports.Add);
            Check(reports.Count == 3 && reports[2].BusMicroAmps == -128864, "line resynchronization or current sign wrong");

            var link = new ReadOnlyFixture();
            using (var monitor = new ThreeInOneMonitor(link))
            {
                bool timedOut;
                string error;
                link.Add(Captured);
                Check(SpinWait.SpinUntil(() => monitor.Latest(out timedOut, out error) != null, 1000), "monitor did not consume a report");
                Check(SpinWait.SpinUntil(() => monitor.Latest(out timedOut, out error) == null && timedOut, 3000), "stale diagnostic remained visible");
                link.Add(Captured);
                Check(SpinWait.SpinUntil(() => monitor.Latest(out timedOut, out error) != null, 1000), "monitor did not resume after a new report");
            }
            Check(!link.WriteAttempted && link.Closed, "diagnostic wrote bytes or left the port open");

            using (var dashboard = new Dashboard())
            {
                Field<ComboBox>(dashboard, "transport").SelectedIndex = 2;
                foreach (string name in new[] { "waves", "g474", "manual", "discover", "read", "zeroPosition", "motorEnable", "modeEnable", "clearFault" })
                    Check(!Field<Control>(dashboard, name).Enabled, "diagnostic mode left an action available: " + name);
                Field<ComboBox>(dashboard, "transport").SelectedIndex = 0;
                Check(Field<Control>(dashboard, "waves").Enabled, "leaving diagnostic mode did not restore rehearsal");
            }
            Console.WriteLine("PASS: original USB1 captured ASCII, partial and failed samples, stale recovery, read-only link and dashboard gating");
        }

        private static T Field<T>(Dashboard dashboard, string name) where T : class
        {
            return (T)typeof(Dashboard).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(dashboard);
        }

        private static void Feed(ThreeInOneReader reader, string line, Action<ThreeInOneSample> accept)
        {
            var bytes = Encoding.ASCII.GetBytes(line);
            reader.Feed(bytes, bytes.Length, accept);
        }

        private static void Check(bool ok, string reason) { BoardProtocolChecks.Check(ok, reason); }

        private sealed class ReadOnlyFixture : IBoardStreamLink
        {
            private readonly ConcurrentQueue<byte[]> messages = new ConcurrentQueue<byte[]>();
            public bool WriteAttempted { get; private set; }
            public bool Closed { get; private set; }

            public void Add(string line) { messages.Enqueue(Encoding.ASCII.GetBytes(line + "\r\n")); }

            public int Read(byte[] buffer)
            {
                byte[] next;
                if (!messages.TryDequeue(out next)) { Thread.Sleep(10); return 0; }
                Buffer.BlockCopy(next, 0, buffer, 0, next.Length);
                return next.Length;
            }

            public void Write(byte[] bytes)
            {
                WriteAttempted = true;
                throw new IOException("Unexpected diagnostic transmission");
            }

            public void Dispose() { Closed = true; }
        }
    }
}
