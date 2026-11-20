using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Button = MotorWorkbench.WorkbenchButton;

namespace MotorWorkbench
{
    internal static class InteractionChecks
    {
        private static T Field<T>(object owner, string name)
        {
            return (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
        }

        private static void Invoke(object owner, string name, params object[] args)
        {
            owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(owner, args);
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        private static void Wheel(Control recipient, Point screen, int delta)
        {
            int coordinates = (screen.X & 0xffff) | (screen.Y << 16);
            Check(PostMessage(recipient.Handle, 0x020A, new IntPtr(delta << 16), new IntPtr(coordinates)), "post wheel");
            Application.DoEvents();
        }

        private static void Click(Button button)
        {
            Check(button.Enabled && button.Visible, "button unavailable: " + button.Text);
            // The test uses a manually pumped window instead of Application.Run.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            button.PerformClick();
            Application.DoEvents();
        }

        private static Button ButtonByText(Control root, string label)
        {
            foreach (Control child in root.Controls)
            {
                var button = child as Button;
                if (button != null && button.Text == label) return button;
                Button nested = ButtonByText(child, label);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void SaveImage(Form form, string path)
        {
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(path);
            }
        }

        private static void PumpUntil(Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            Check(done(), "UI operation did not finish");
        }

        public static void Run(string output)
        {
            CheckModeEntry();
            CheckMultiChartScroll();
            using (var editor = new WaveEditor(new Segment
            {
                Name = "角度接管检查", Mode = ControlMode.Current, Shape = "正弦",
                Duration = 15, Frequency = 1, Amplitude = .2
            }))
            {
                editor.Show();
                editor.Activate();
                Application.DoEvents();
                Field<ComboBox>(editor, "mode").SelectedIndex = (int)ControlMode.Position;
                var upper = Field<NumericUpDown>(editor, "upper");
                var lower = Field<NumericUpDown>(editor, "lower");
                Check(upper.Value == 0 && lower.Value == 0, "current values leaked into degree mode");
                upper.Value = 2;
                lower.Value = -2;
                upper.Focus();

                var chart = Field<WaveCanvas>(editor, "preview");
                var point = new Point(chart.Width / 2, chart.Height / 2);
                double span = Field<double>(chart, "viewSpan");
                Wheel(upper, chart.PointToScreen(point), 120);
                Check(upper.Value == 2 && Field<double>(chart, "viewSpan") < span, "chart wheel must bypass focused numeric control");

                double zoomedSpan = Field<double>(chart, "viewSpan");
                double zoomedStart = Field<double>(chart, "viewStart");
                var axis = (System.Collections.IDictionary)Field<object>(chart, "axes");
                object degrees = axis[ControlMode.Position];
                var verticalSpan = degrees.GetType().GetField("Span");
                var verticalCenter = degrees.GetType().GetField("Center");
                double originalSpan = (double)verticalSpan.GetValue(degrees);
                Wheel(upper, chart.PointToScreen(new Point(35, point.Y)), 120);
                Check((double)verticalSpan.GetValue(degrees) < originalSpan &&
                    Field<double>(chart, "viewSpan") == zoomedSpan, "axis wheel must affect only y");

                double center = (double)verticalCenter.GetValue(degrees);
                Invoke(chart, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 35, point.Y, 0));
                Invoke(chart, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 50, point.Y + 25, 0));
                Invoke(chart, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 50, point.Y + 25, 0));
                Check((double)verticalCenter.GetValue(degrees) > center &&
                    Field<double>(chart, "viewStart") == zoomedStart, "axis drag must affect only y");

                Invoke(chart, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
                Invoke(chart, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, point.X - 40, point.Y, 0));
                Invoke(chart, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, point.X - 40, point.Y, 0));
                Check(Field<double>(chart, "viewStart") > zoomedStart, "plot drag must pan time");

                Invoke(chart, "OnMouseDoubleClick", new MouseEventArgs(MouseButtons.Left, 2, point.X, point.Y, 0));
                Check(Field<double>(chart, "viewStart") == 0 && Field<double>(chart, "viewSpan") == span &&
                    (double)verticalCenter.GetValue(degrees) == 0, "double click must reset both axes");
                SaveImage(editor, Path.Combine(output, "position-editor.png"));
                Click(ButtonByText(editor, "保存波形"));
                Check(editor.Result.Mode == ControlMode.Position && editor.Result.At(.25) == 2, "editor save after mode switch");
            }

            using (var window = new WaveQueue(null, 0))
            {
                window.Show();
                Application.DoEvents();
                var live = Field<CheckBox>(window, "live");
                var start = Field<Button>(window, "start");
                var stop = Field<Button>(window, "stop");
                var status = Field<Label>(window, "status");
                var requirement = Field<Label>(window, "liveReason");
                var motorEnable = Field<CheckBox>(window, "motorEnable");
                var modeEnable = Field<CheckBox>(window, "modeEnable");

                live.Checked = true;
                Check(live.Enabled && !start.Enabled && requirement.Text.Contains("连接串口"), "missing serial status");
                var link = new FakeLink(30);
                window.SetConnection(link, 0, false, false);
                live.Checked = true;
                Check(!start.Enabled && requirement.Text.Contains("电机 ID"), "missing node status");
                window.SetConnection(link, 1, false, false);
                live.Checked = true;
                Check(motorEnable.Visible && motorEnable.Enabled && !modeEnable.Enabled && !start.Enabled, "gates visible in queue");
                motorEnable.Checked = true;
                Check(modeEnable.Enabled && !start.Enabled, "only motor enabled");
                modeEnable.Checked = true;
                Check(start.Enabled && start.Text.Contains("实机"), "live available after both gates");
                SaveImage(window, Path.Combine(output, "live-ready.png"));
                motorEnable.Checked = false;
                Check(!modeEnable.Checked && !start.Enabled, "disarming motor clears mode");
                Check(link.RequestCount == 0, "selecting live and enabling gates must never send frames");
                live.Checked = false;

                var grid = Field<DataGridView>(window, "grid");
                Click(ButtonByText(window, "复制"));
                Check(grid.Rows.Count == 3, "duplicate selected segment");
                Click(ButtonByText(window, "上移"));
                Check(grid.CurrentRow.Index == 1, "move copied segment");
                Click(ButtonByText(window, "删除"));
                Check(grid.Rows.Count == 2, "delete copied segment");

                Click(start);
                Check(stop.Enabled && !start.Enabled && !live.Enabled, "controls locked while running");
                Click(stop);
                PumpUntil(() => start.Enabled);
                string log = Field<string>(window, "logPath");
                Check(status.Text.Contains("手动停止") && File.ReadAllText(log).Contains(",end,offline,"), "offline stop and log");
                Check(link.RequestCount == 0, "offline exercise must never send frames");

                Click(start);
                window.Close();
                PumpUntil(() => !window.Visible);
                Check(File.ReadAllText(Field<string>(window, "logPath")).Contains("手动停止"), "closing active queue must finish cancellation");
            }
            Console.WriteLine("PASS: mode switch, native wheel routing, both axes, live gating, queue edit, start/stop, close and logs");
        }

        private static void CheckMultiChartScroll()
        {
            using (var form = new Form { Size = new Size(900, 400) })
            {
                var host = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var chart = new WaveCanvas { Dock = DockStyle.Top, Height = 900, ScrollGraphs = true };
                chart.SetWaves(new[]
                {
                    new Segment { Name = "电流", Shape = "正弦", Mode = ControlMode.Current, Duration = 10, Frequency = .5, Amplitude = .2 },
                    new Segment { Name = "角度", Shape = "正弦", Mode = ControlMode.Position, Duration = 10, Frequency = .5, Amplitude = 2 },
                    new Segment { Name = "速度", Shape = "正弦", Mode = ControlMode.Velocity, Duration = 10, Frequency = .5, Amplitude = 1 }
                }, false);
                host.Controls.Add(chart);
                form.Controls.Add(host);
                form.Show();
                Application.DoEvents();
                double span = Field<double>(chart, "viewSpan");
                Wheel(chart, chart.PointToScreen(new Point(160, 70)), -120);
                Check(host.AutoScrollPosition.Y < 0 && Field<double>(chart, "viewSpan") == span,
                    "multi-chart wheel must scroll list without zooming");
                host.AutoScrollPosition = Point.Empty;
                chart.ScrollGraphs = false;
                Wheel(chart, chart.PointToScreen(new Point(160, 70)), 120);
                Check(host.AutoScrollPosition.Y == 0 && Field<double>(chart, "viewSpan") < span,
                    "chart wheel must zoom without scrolling after mode switch");
                form.Close();
            }
        }

        private static void CheckModeEntry()
        {
            var current = new Segment { Name = "电流", Shape = "恒值", Mode = ControlMode.Current, Duration = .1 };
            var position = new Segment { Name = "角度", Shape = "恒值", Mode = ControlMode.Position, Duration = .1, Offset = .2 };
            var queue = new[] { current, position, current, position };
            var link = new FakeLink(30, 30, 30, 30, 30.7f);
            var log = new StringWriter();
            string result = Execute(queue, link, log);
            Check(result.StartsWith("完成") && link.Targets.Count == 4 &&
                link.Targets.All(target => Math.Abs(target - 30.2) < .001), "absolute CAN targets must share origin after re-entry");
            Check(log.ToString().Contains("position_reference") && log.ToString().Contains(",30.000000,30.200000"), "record origin and absolute target");
            Check(link.LastRequest.Data.SequenceEqual(new byte[] { 0x61, 0, 0 }), "finish must send zero current");

            SettingsStore.Current.PositionEntryAction=MonitorAction.停止;
            link = new FakeLink(30, 30, 30, 30, 33);
            result = Execute(queue, link, TextWriter.Null);
            Check(result.Contains("角度接管失败") && link.Targets.Count == 2, "misaligned re-entry must block position command");

            link = new FakeLink(359.9f);
            result = Execute(new[] { current, position }, link, TextWriter.Null);
            Check(result.StartsWith("完成") && link.Targets.Count >= 1
                && link.Targets.All(target => Math.Abs(target - 360.1) < .05),
                "position command keeps the motor's cumulative angle");

            SettingsStore.Current.EntryAction=MonitorAction.停止;
            link = new FakeLink(30) { Speed = .9f };
            result = Execute(new[] { current, position }, link, TextWriter.Null);
            Check(result.Contains("实测 0.90 rpm") && link.Targets.Count == 0, "moving motor must block position command");
            SettingsStore.Current.EntryAction=MonitorAction.关闭;SettingsStore.Current.PositionEntryAction=MonitorAction.关闭;
            Console.WriteLine("PASS: position commands and feedback using simulated CAN link");
        }

        private static string Execute(Segment[] queue, FakeLink link, TextWriter log)
        {
            return QueueProgram.Execute(queue, QueueProgram.Prepare(queue, false, true), false, link, 1,
                CancellationToken.None, Stopwatch.StartNew(), log, text => {});
        }

        private sealed class FakeLink : ICanLink
        {
            private readonly Queue<float> positions;
            public readonly List<float> Targets = new List<float>();
            public CanFrame LastRequest;
            public int RequestCount;
            public float Speed;

            public FakeLink(params float[] values)
            {
                positions = new Queue<float>(values);
            }

            public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> trace, int timeout)
            {
                RequestCount++;
                LastRequest = request;
                trace("TX    simulated");
                byte[] data = request.Data;
                CanFrame response;
                if (data[0] == 0xe0)
                {
                    byte code = data[1];
                    byte[] bytes = BitConverter.GetBytes(code == 1
                        ? positions.Count > 1 ? positions.Dequeue() : positions.Peek()
                        : Speed);
                    if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
                    response = new CanFrame(request.Id, new byte[] { 0xa0, code }.Concat(bytes).ToArray());
                }
                else
                {
                    if (data.Length == 8 && data[0] >> 5 == 1)
                    {
                        ulong bits = 0;
                        foreach (byte value in data) bits = (bits << 8) | value;
                        Targets.Add(BitConverter.ToSingle(BitConverter.GetBytes((uint)(bits >> 29)), 0));
                    }
                    response = new CanFrame(request.Id, 0x20, 0, 0, 0x80, 0, 0, 0, 0);
                }
                Check(matches(response), "fake reply did not match transport filter");
                return response;
            }
        }
    }
}
