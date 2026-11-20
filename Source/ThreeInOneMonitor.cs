using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class ThreeInOneSample
    {
        private static readonly Regex Report = new Regex(
            @"^DA_status=[0-9]+(?:,[0-9]+){3} INA_status=(?<ina>[0-9]+) BUS_mV=(?<bus>[0-9]+|ERR) CURRENT_uA=(?<current>-?[0-9]+|ERR) SHUNT_uV=(?:-?[0-9]+|ERR) " +
            @"ADC_status=(?<adc>[0-9]+) ADC=(?:[0-9]+(?:,[0-9]+){3}|ERR) OUT_mV=(?<output>[0-9]+(?:,[0-9]+){3}|ERR)$",
            RegexOptions.CultureInvariant);

        public readonly string Raw;
        public readonly uint? BusMilliVolts;
        public readonly int? BusMicroAmps;
        public readonly uint[] OutputMilliVolts;

        private ThreeInOneSample(string raw, uint? busMilliVolts, int? busMicroAmps, uint[] outputMilliVolts)
        {
            Raw = raw;
            BusMilliVolts = busMilliVolts;
            BusMicroAmps = busMicroAmps;
            OutputMilliVolts = outputMilliVolts;
        }

        public static ThreeInOneSample Parse(string line)
        {
            var match = Report.Match(line);
            if (!match.Success) return null;

            uint bus;
            int current;
            bool powerValid = match.Groups["ina"].Value == "0";
            uint? volts = powerValid && uint.TryParse(match.Groups["bus"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out bus) ? (uint?)bus : null;
            int? amps = powerValid && int.TryParse(match.Groups["current"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out current) ? (int?)current : null;

            uint[] outputs = null;
            string rawOutputs = match.Groups["output"].Value;
            if (match.Groups["adc"].Value == "0" && rawOutputs != "ERR")
            {
                var channels = rawOutputs.Split(',');
                outputs = new uint[channels.Length];
                for (int i = 0; i < channels.Length; ++i)
                    if (!uint.TryParse(channels[i], NumberStyles.None, CultureInfo.InvariantCulture, out outputs[i])) return null;
            }

            return new ThreeInOneSample(line, volts, amps, outputs);
        }
    }

    internal sealed class ThreeInOneReader
    {
        private const int MaxLineLength = 288;
        private readonly StringBuilder line = new StringBuilder(MaxLineLength);
        private bool discard;

        public void Feed(byte[] bytes, int count, Action<ThreeInOneSample> accept)
        {
            for (int i = 0; i < count; ++i)
            {
                byte value = bytes[i];
                if (value == '\r' || value == '\n')
                {
                    var sample = discard || line.Length == 0 ? null : ThreeInOneSample.Parse(line.ToString());
                    line.Clear();
                    discard = false;
                    if (sample != null) accept(sample);
                }
                else if (!discard)
                {
                    if (value < 0x20 || value > 0x7e || line.Length == MaxLineLength) discard = true;
                    else line.Append((char)value);
                }
            }
        }
    }

    internal sealed class ThreeInOneMonitor : IDisposable
    {
        private readonly IBoardStreamLink link;
        private readonly Thread reader;
        private readonly object gate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private volatile bool disposed;
        private long lastReport;
        private ThreeInOneSample sample;
        private string failure;

        public ThreeInOneMonitor(IBoardStreamLink link)
        {
            this.link = link;
            reader = new Thread(Read) { IsBackground = true, Name = "Three-in-one diagnostic reader" };
            try { reader.Start(); }
            catch { link.Dispose(); throw; }
        }

        public ThreeInOneSample Latest(out bool timedOut, out string error)
        {
            lock (gate)
            {
                timedOut = clock.ElapsedMilliseconds - lastReport >= 2500;
                error = failure;
                return timedOut || error != null ? null : sample;
            }
        }

        private void Read()
        {
            var decoder = new ThreeInOneReader();
            var buffer = new byte[512];
            try
            {
                while (!disposed)
                {
                    int count = link.Read(buffer);
                    decoder.Feed(buffer, count, report =>
                    {
                        lock (gate)
                        {
                            sample = report;
                            lastReport = clock.ElapsedMilliseconds;
                        }
                    });
                }
            }
            catch (Exception error)
            {
                if (!disposed) lock (gate) failure = error.Message;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { link.Dispose(); }
            finally { reader.Join(500); }
        }
    }
}
