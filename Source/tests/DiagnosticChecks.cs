using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class DiagnosticChecks
    {
        private static void Equal(string expected, string actual)
        {
            if (expected != actual) throw new InvalidOperationException("Expected " + expected + ", actual " + actual);
        }

        public static void Run(string output)
        {
            Equal("1.4 N·m/A", MotorDiagnostics.Format(new CanFrame(1, 0xa0, 22, 0, 140)));
            Equal("-12.5 … 12.5 rad", MotorDiagnostics.Format(new CanFrame(1, 0xa0, 25, 0xfb, 0x1e, 4, 0xe2)));
            Equal("KP 0.001 / KI 0.002", MotorDiagnostics.Format(new CanFrame(1, 0xa0, 33, 0, 100, 0, 200)));
            Equal("硬件 1.2.3 / 软件 4.5.6", MotorDiagnostics.Format(new CanFrame(1, 0xa0, 30, 1, 2, 3, 4, 5, 6)));
            Equal("61-FE-0C", BitConverter.ToString(Encos.Current(1, -5).Data));
            Equal("41-41-A0-00-00-00-32", BitConverter.ToString(Encos.Velocity(1, 20, 5).Data));
            Equal("20-00-00-00-00-7D-01-91", BitConverter.ToString(Encos.Position(1, 0, 50, 10).Data));
            MotorFeedback feedback = Encos.Feedback(new CanFrame(1, 0x20, 0x7f, 0xff, 0x7f, 0xf0, 0, 100, 110));
            if (feedback.MotorTemperature != 25 || feedback.DriverTemperature != 30)
                throw new InvalidOperationException("feedback temperature mapping");
            bool malformed = false;
            try { MotorDiagnostics.Format(new CanFrame(1, 0xa0, 22, 0)); }
            catch (IOException) { malformed = true; }
            if (!malformed) throw new InvalidOperationException("query length check");
            Equal("0102030405060708090A0B0C", MotorDiagnostics.Read(new QueryLink(), 1, 29, text => {}));
            try
            {
                MotorDiagnostics.Read(new QueryLink { IncompleteUuid = true }, 1, 29, text => {});
                throw new InvalidOperationException("partial UUID must time out");
            }
            catch (TimeoutException error)
            {
                if (!error.Message.Contains("已收 2/3") || !error.Message.Contains("缺少分片 3")) throw;
            }

            using (var main = new Dashboard())
            {
                main.Show();
                Application.DoEvents();
                Snapshot(main, Path.Combine(output, "dashboard.png"));
                // Render a long port name without opening any hardware connection.
                var ports = (AntdUI.Select)typeof(Dashboard).GetField("ports", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
                ports.SelectedIndex = -1;
                ports.Items.Clear();
                ports.Items.Add("COM1234");
                ports.SelectedIndex = 0;
                Equal("COM1234", ports.Text);
                main.Size = main.MinimumSize;
                Application.DoEvents();
                Snapshot(main, Path.Combine(output, "dashboard-port-narrow.png"));
                main.Close();
            }
            using (var manual = new ManualControl(new QueryLink(), 1, false, text => {}))
            {
                manual.Show();
                Application.DoEvents();
                Snapshot(manual, Path.Combine(output, "manual.png"));
                manual.Size = manual.MinimumSize;
                Application.DoEvents();
                Snapshot(manual, Path.Combine(output, "manual-small.png"));
                var tabs = manual.Controls[0].Controls.OfType<TabControl>().Single();
                tabs.SelectedIndex = 1;
                Application.DoEvents();
                var queryButton = Find(manual, "查询选中项");
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                queryButton.PerformClick();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!queryButton.Enabled && clock.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                var table = (DataGridView)typeof(ManualControl).GetField("parameters", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manual);
                Equal("成功", Convert.ToString(table.Rows[0].Cells[3].Value));
                Equal("30 °", Convert.ToString(table.Rows[0].Cells[2].Value));
                Snapshot(manual, Path.Combine(output, "queries.png"));
                manual.Close();
            }
            Console.WriteLine("PASS: manual vectors, diagnostic decoders, UUID aggregation, dashboard and diagnostics layouts");
        }

        private static WorkbenchButton Find(Control root, string text)
        {
            foreach (Control child in root.Controls)
            {
                var button = child as WorkbenchButton;
                if (button != null && button.Text == text) return button;
                var nested = Find(child, text);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void Snapshot(Form form, string path)
        {
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(path);
            }
        }

        private sealed class QueryLink : ICanLink
        {
            public bool IncompleteUuid;

            public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> trace, int timeout)
            {
                if (request.Data[1] == 1)
                {
                    var position = new CanFrame(1, 0xa0, 1, 0x41, 0xf0, 0, 0);
                    if (!matches(position)) throw new InvalidOperationException("position query filter");
                    return position;
                }
                CanFrame response = null;
                foreach (byte part in new byte[] { 2, 1, 3 })
                {
                    if (IncompleteUuid && part == 3) break;
                    int first = (part - 1) * 4 + 1;
                    response = new CanFrame(1, 0xa0, 29, part, (byte)first, (byte)(first + 1), (byte)(first + 2), (byte)(first + 3));
                    if (matches(response)) return response;
                }
                throw new TimeoutException();
            }
        }
    }
}
