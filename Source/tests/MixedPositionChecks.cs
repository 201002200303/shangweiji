using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class MixedPositionChecks
    {
        public static void Run(string directory)
        {
            var link = new MixedLink(0);
            var encoder = EncosMixedPosition.Read(link, 1, _ => { }, 100, CancellationToken.None);
            var step = new Segment { Name = "对照", Mode = ControlMode.Position, Shape = "正弦",
                Amplitude = 12, Frequency = 1, Duration = .25, MixedPosition = true, MixedKp = 20, MixedKd = 5 };
            double angle, speed;
            var example = encoder.Command(1, step, 0, 0, out angle, out speed);
            Check(BitConverter.ToString(example.Data) == "01-47-FF-7F-FF-7F-F7-FF", "manufacturer mixed frame");
            Check(Math.Abs(angle) < .012 && Math.Abs(speed) < .043, "signed midpoint quantization");

            using (var form = new Form { Width = 520, Height = 820 })
            using (var editor = new TrialSegmentEditor())
            {
                form.Controls.Add(editor);
                form.Show();
                var servo = step.Copy();
                servo.MixedPosition = false;
                editor.LoadWave(servo);
                Application.DoEvents();
                Check(editor.positionMode.Visible && editor.positionMode.SelectedIndex == 0 && editor.current.Visible,
                    "existing position recipe opens as servo");
                editor.positionMode.SelectedIndex = 1;
                editor.mixedKp.Value = 2;
                editor.mixedKd.Value = .2m;
                editor.mixedTorque.Value = -.3m;
                Application.DoEvents();
                Check(editor.mixedKp.Visible && !editor.current.Visible, "mixed editor shows the fields supported by its frame");
                step = editor.Build();
                Check(step.MixedPosition && step.MixedKp == 2 && step.MixedKd == .2 && step.MixedTorque == -.3,
                    "mixed editor applies changed gains");
                form.Close();
            }

            var doc = Document(step);
            string recipe = Path.Combine(directory, "mixed-position.xml");
            doc.Save(recipe);
            doc = TrialDocument.Load(recipe);
            Check(doc.Blocks[0].Steps[0].MixedTorque == -.3 && doc.Blocks[0].Steps[0].MixedPosition, "mixed recipe round trip");
            var schedule = doc.Compile(true);
            link = new MixedLink(0);
            string csv = Path.Combine(directory, "mixed-position.csv");
            string outcome = Execute(schedule, link, csv);
            Check(outcome.StartsWith("完成") && link.Commands.Count >= 4 && link.ZeroCurrent == 1, "mixed trajectory and zero-current cleanup");
            var first = link.Commands[0];
            Check(first.Data[3] == 0x7f && first.Data[4] == 0xff && first.Data[5] > 0x80,
                "sine starts at zero position with nonzero target velocity");
            var terminal = link.Commands.Last();
            Check(terminal.Data[5] == 0x7f || terminal.Data[5] == 0x80, "sine velocity reaches zero at its peak");
            string report = Path.Combine(directory, "mixed-position.html");
            TrialReport.Export(csv, report);
            Check(File.ReadAllText(report).Contains("力位混控") && File.ReadAllText(report).Contains("相电流绝对峰值") &&
                File.ReadAllText(report).Contains("平均绝对误差"), "report labels mixed mode, feedback and tracking");

            var arrival = step.Copy();
            arrival.Action = StepAction.PositionArrival;
            arrival.Shape = "恒值";
            arrival.Offset = 12;
            arrival.Amplitude = -12;
            arrival.ArrivalTimeout = 1;
            link = new MixedLink(0) { FaultOnSecondCommand = true };
            outcome = Execute(Document(arrival).Compile(true), link, csv);
            var expectedArrival = encoder.Command(1, arrival, 12, 0, out angle, out speed);
            Check(outcome.Contains("母线过压") && link.ZeroCurrent == 1 && link.Commands.Count == 2 &&
                link.Commands.All(command => command.Data.SequenceEqual(expectedArrival.Data)),
                "mixed arrival holds its final angle with zero target velocity while waiting for feedback");

            var pair = step.Copy();
            pair.Action = StepAction.PositionTimed;
            pair.Shape = "恒值";
            pair.Offset = 720;
            pair.Amplitude = -360;
            pair.Duration = 4;
            pair.FirstLegSeconds = 2;
            pair.PositionCycles = 10;
            pair.MotionCurve = "平滑正弦";
            var originalSpeed = pair.Copy();
            originalSpeed.Duration = 2;
            originalSpeed.FirstLegSeconds = 1;
            CheckStartupMessage(originalSpeed);
            link = new MixedLink(0);
            outcome = Execute(Document(pair).Compile(true), link, csv);
            Check(outcome.Contains("累计目标") && link.Commands.Count == 0 && link.ZeroCurrent == 0,
                "known out-of-range repeated trajectory stops before motion");
            link = new MixedLink(2000);
            outcome = Execute(schedule, link, csv);
            Check(outcome.Contains("当前累计角度") && link.Commands.Count == 0, "no folding or resetting a multi-turn driver coordinate");

            link = new MixedLink(0) { FaultOnSecondCommand = true };
            outcome = Execute(schedule, link, csv);
            Check(outcome.Contains("母线过压") && link.ZeroCurrent == 1, "mixed drive fault triggers existing stop path");
            Console.WriteLine("PASS: ENCOS mixed frame, position mode editor, recipe and report, trajectory velocity, range rejection and fault cleanup");
        }

        private static void CheckStartupMessage(Segment step)
        {
            var link = new MixedLink(0);
            using (var window = new TrialComposer(link, 1))
            using (var confirm = new System.Windows.Forms.Timer { Interval = 20 })
            {
                window.document = Document(step);
                window.Show();
                window.live.Checked = true;
                window.motorEnable.Checked = true;
                window.modeEnable.Checked = true;
                confirm.Tick += delegate
                {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Owner == window && form.Modal);
                    if (dialog != null) { confirm.Stop(); dialog.DialogResult = DialogResult.OK; }
                };
                confirm.Start();
                window.start.PerformClick();
                var clock = Stopwatch.StartNew();
                while (!window.liveReason.Text.Contains("首段峰值转速") && clock.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                Check(!window.modeEnable.Checked && !window.start.Enabled && window.liveReason.Text.Contains("188.496") &&
                    window.elapsed.Text.Contains("未下发给定") && link.Commands.Count == 0 && link.ZeroCurrent == 0,
                    "real startup rejection stays visible after mode enable resets");
                window.modeEnable.Checked = true;
                Check(window.start.Enabled && window.liveReason.Text.Contains("首段峰值转速"), "rearming preserves the last startup error");
                window.Close();
            }
        }

        private static TrialDocument Document(Segment step)
        {
            var doc = new TrialDocument();
            var group = new TrialBlock();
            group.Steps.Add(step);
            doc.Blocks.Add(group);
            return doc;
        }

        private static string Execute(TrialSchedule schedule, ICanLink link, string path)
        {
            using (var writer = File.CreateText(path))
                return QueueProgram.Execute(schedule.Waves, schedule.Plan(), false, link, 1,
                    CancellationToken.None, Stopwatch.StartNew(), writer, _ => { }, null, schedule);
        }

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }

        private sealed class MixedLink : ICanLink
        {
            private readonly float position;
            public readonly List<CanFrame> Commands = new List<CanFrame>();
            public bool FaultOnSecondCommand;
            public int ZeroCurrent;

            public MixedLink(float position) { this.position = position; }

            public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> trace, int timeout)
            {
                trace("TX fixture");
                CanFrame reply;
                if (request.Data[0] == 0xe0)
                {
                    byte code = request.Data[1];
                    switch (code)
                    {
                        case 1:
                        case 2:
                            var bytes = BitConverter.GetBytes(code == 1 ? position : 0f);
                            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
                            reply = new CanFrame(1, new byte[] { 0xa0, code }.Concat(bytes).ToArray());
                            break;
                        case 23: reply = Range(code, 0, 500); break;
                        case 24: reply = Range(code, 0, 5); break;
                        case 25: reply = Range(code, -1250, 1250); break;
                        case 26: reply = Range(code, -1800, 1800); break;
                        case 27:
                        case 28: reply = Range(code, -300, 300); break;
                        default: throw new InvalidOperationException("unexpected query " + code);
                    }
                }
                else
                {
                    if (request.Data.SequenceEqual(new byte[] { 0x61, 0, 0 })) ZeroCurrent++;
                    else
                    {
                        Check(request.Data.Length == 8 && request.Data[0] >> 5 == 0, "only mixed commands expected");
                        Commands.Add(request);
                    }
                    byte status = FaultOnSecondCommand && Commands.Count == 2 && ZeroCurrent == 0 ? (byte)0x23 : (byte)0x20;
                    reply = new CanFrame(1, status, 0x7f, 0xff, 0x80, 0x08, 0x55, 100, 100);
                }
                Check(matches(reply), "simulated reply matches request");
                return reply;
            }

            private static CanFrame Range(byte code, int low, int high)
            {
                return new CanFrame(1, 0xa0, code, (byte)(low >> 8), (byte)low, (byte)(high >> 8), (byte)high);
            }
        }
    }
}
