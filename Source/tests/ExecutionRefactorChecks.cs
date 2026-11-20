using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace MotorWorkbench
{
    internal static class ExecutionRefactorChecks
    {
        public static void Run(string dir)
        {
            CheckCoupledRecipe(dir);
            CheckCommandFailureAndTelemetry();
            Console.WriteLine("PASS: coupled XML v6, independent limits, legacy execution guard, failed command cleanup and CSV schema");
        }

        private static void CheckCoupledRecipe(string dir)
        {
            var legacy = TrialDocument.Example();
            Check((int)legacy.ToXml().Attribute("version") == 1, "unmodified recipe keeps its legacy version");
            var document = new TrialDocument { CoupledSafety = new CoupledSafetyLimits(50, 20, 25) };
            var block = new TrialBlock();
            var segment = new Segment {
                Mode = ControlMode.Velocity, Name = "联合加载", Shape = "恒值", Offset = 30, Duration = 1,
                CoupledLoad = new CoupledLoadPlan(16.5, 5)
            };
            document.Blocks.Add(block);
            block.Steps.Add(segment);
            string path = Path.Combine(dir, "coupled-v6.trial.xml");
            document.Save(path);
            XElement xml = TrialDocument.ReadXml(path);
            Check((int)xml.Attribute("version") == 6 && (int)xml.Attribute("waveVersion") == 4,
                "coupled recipe uses v6 with existing wave encoding");
            var restored = TrialDocument.Load(path);
            var restoredPlan = restored.Compile(false);
            Check(restored.CoupledSafety.SensorRangeNm == 50 && restored.CoupledSafety.CoupledMaxTorqueNm == 20 &&
                restored.CoupledSafety.OverloadTripNm == 25 && restoredPlan.Waves[0].CoupledLoad.TargetTorqueNm == 16.5 &&
                restoredPlan.Waves[0].CoupledLoad.RampNmPerSecond == 5 && restoredPlan.Waves[0].Offset == 30 &&
                restoredPlan.Waves[0].Duration == 1 && restored.ToXml().ToString() == xml.ToString(), "all v6 fields roundtrip");

            Throws<InvalidOperationException>(() => restored.Compile(true), "live legacy compilation must reject coupled recipes");
            var link = new FailingCanLink();
            Throws<InvalidOperationException>(() => QueueProgram.Execute(restoredPlan.Waves, restoredPlan.Plan(), false,
                link, 1, CancellationToken.None, Stopwatch.StartNew(), new StringWriter(), x => { }, null, restoredPlan),
                "legacy execution must refuse a precompiled coupled recipe");
            Check(link.Commands.Count == 0, "rejected coupled recipe never touches the CAN link");

            document.CoupledSafety = null;
            Throws<ArgumentException>(() => document.Compile(false), "coupled limits cannot fall back to the legacy profile");
            document.CoupledSafety = new CoupledSafetyLimits(50, 16, 25);
            Throws<ArgumentException>(() => document.Compile(false), "target cannot exceed coupled cap");
            Throws<ArgumentException>(() => new CoupledSafetyLimits(20, 15, 21), "trip must be within sensor range");
            Throws<ArgumentException>(() => new CoupledSafetyLimits(50, 25, 25), "trip must exceed the permitted target");
            Throws<ArgumentException>(() => new CoupledLoadPlan(double.NaN, 5), "nonfinite coupled target rejected");

            xml.Descendants("coupledLoad").Single().SetAttributeValue("holdStart", "SpeedOnly");
            Throws<FormatException>(() => TrialDocument.FromXml(xml, path, true), "holding cannot start from motor speed alone");
            xml.SetAttributeValue("version", 5);
            Throws<FormatException>(() => TrialDocument.FromXml(xml, path, true), "legacy schema cannot silently swallow coupled data");
        }

        private static void CheckCommandFailureAndTelemetry()
        {
            var originalSettings = SettingsStore.Current;
            SettingsStore.Current = new WorkbenchSettings { EntryAction = MonitorAction.关闭, LostReplyCount = 1 };
            try
            {
                var queue = new[] { new Segment { Name = "有逗号,\"引号\"", Mode = ControlMode.Current, Shape = "恒值", Duration = .1, Offset = .2 } };
                var link = new FailingCanLink();
                var output = new StringWriter();
                string result = QueueProgram.Execute(queue, QueueProgram.Prepare(queue, false, true), false, link, 1,
                    CancellationToken.None, Stopwatch.StartNew(), output, x => { });
                Check(link.Commands.Count == 2 && link.Commands[0].SequenceEqual(new byte[] { 0x61, 0, 20 }) &&
                    link.Commands[1].SequenceEqual(new byte[] { 0x61, 0, 0 }) && result.StartsWith("中止", StringComparison.Ordinal) &&
                    result.Contains("零电流已回包"), "a timed-out movement command still gets a zero-current cleanup");
                using (var parser = new TextFieldParser(new StringReader(output.ToString())))
                {
                    parser.SetDelimiters(",");
                    var header = parser.ReadFields();
                    int width = header.Length;
                    Check(width == 44 && header[2] == "event" && header[43] == "current_query_elapsed_s", "legacy CSV schema");
                    var events = new List<string>();
                    while (!parser.EndOfData)
                    {
                        var row = parser.ReadFields();
                        Check(row.Length == width, "all CSV events must match the legacy header");
                        if (row[2] == "fault") Check(row[7] == queue[0].Name, "CSV escapes the original segment name");
                        events.Add(row[2]);
                    }
                    Check(events.SequenceEqual(new[] { "start", "reply_timeout", "fault", "execution_result", "tracking_result", "stop_result", "end" }),
                        "legacy execution, fault and cleanup events retain their order");
                }
            }
            finally { SettingsStore.Current = originalSettings; }
        }

        private sealed class FailingCanLink : ICanLink
        {
            public readonly List<byte[]> Commands = new List<byte[]>();

            public CanFrame Query(CanFrame command, Func<CanFrame, bool> matches, Action<string> trace, int timeout)
            {
                Commands.Add(command.Data);
                trace("TX fixture");
                if (Commands.Count == 1) throw new TimeoutException("fixture lost reply");
                var reply = new CanFrame(command.Id, 0x20, 0, 0, 0, 0, 0, 100, 100);
                Check(matches(reply), "zero current must expect its type 1 reply");
                return reply;
            }
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException(message);
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
