using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class BoardUiChecks
    {
        public static void Run(string dir)
        {
            var recipe = BoardIntegrationChecks.Recipe();
            var output = Path.Combine(dir, "board-report.html");
            TrialReport.Export(Path.Combine(dir, "board-integration.csv"), output);
            string html = File.ReadAllText(output);
            Check(html.Contains("data:image/png;base64,") && html.Contains("外部实测扭矩") && html.Contains("平均绝对幅值偏差") &&
                html.Contains("已卸载并停稳") && html.Contains("rotate(-90") && !html.Contains("轴端扭矩未采集"), "board report uses torque tracking");

            using (var session = new BoardSession(new VirtualBoardStreamLink(new VirtualBoard(255))))
            {
                var points = new List<RunProgress>();
                Check(BoardIntegrationChecks.Execute(session, new StringWriter(), points.Add).StartsWith("完成"), "board fixture completes");
                using (var dashboard = new Dashboard())
                {
                    using (var h723 = H723Connection.OpenVirtual(5, true))
                    {
                        dashboard.AttachBoard(h723);
                    ShowAndSave(dashboard, dir, "board-dashboard.png");
                    }
                }
                var throughHold = points.TakeWhile(p => p.Segment != 2 || p.Board.Point.Stage != BoardStage.Unloading).ToArray();
                using (var window = new Form { ClientSize = new Size(940, 600) })
                using (var run = new TrialRunView())
                {
                    window.Controls.Add(run);
                    run.Start(recipe, true);
                    foreach (var point in throughHold) run.Add(point, false);
                    run.UpdateClock(throughHold.Last().Elapsed);
                    Check(!run.timeline.HasKnownDuration, "board timeline shows stage instead of a PC time percentage");
                    run.RefreshViewport();
                    ShowAndSave(window, dir, "board-run.png");
                    Check(run.Controls.OfType<InstrumentMonitor>().Single().CurveCount > 0, "ScottPlot monitor has measured curves");
                }
            }

            using (var window = new Form { ClientSize = new Size(760, 470) })
            using (var plot = new WaveCanvas { Dock = DockStyle.Fill, TrialSampling = true })
            {
                window.Controls.Add(plot);
                plot.SetWaves(new[] { recipe.Waves[1] }, false);
                Check(plot.LaneCount == 2, "planned torque lane shares the waveform view");
                ShowAndSave(window, dir, "board-preview.png");
            }
            using (var window = new Form { ClientSize = new Size(470, 620) })
            using (var editor = new TrialSegmentEditor())
            {
                window.Controls.Add(editor);
                editor.LoadWave(recipe.Waves[1]);
                Check(editor.Build().CoupledLoad.TargetTorqueNm == 16.5, "editor preserves loaded plan");
                ShowAndSave(window, dir, "board-editor.png");
                editor.mode.SelectedIndex = (int)ControlMode.Current;
                Check(editor.Build().CoupledLoad == null, "switching control mode clears incompatible torque");
            }
            using (var board = H723Connection.OpenVirtual(5, true))
            using (var device = new H723DeviceForm(board))
            using (var composer = new TrialComposer(null, 0))
            {
                ShowAndSave(device, dir, "h723-device.png");
                composer.SetBoardConnection(board, true, true);
                composer.Show();
                Application.DoEvents();
                composer.table.SelectedIndex = 2;
                composer.editor.LoadWave(new Segment { Name = "制动换向", Mode = ControlMode.Velocity,
                    Shape = "恒值", Offset = 30, ServoCurrent = 2, Duration = .2, BrakeTorque = 10 });
                Check(composer.ApplyDraft(), "apply H723 draft");
                Check(composer.plot.LaneCount == 2, "v7 brake preview lane");
                ShowAndSave(composer, dir, "h723-composer.png");
            }
            Console.WriteLine("PASS: coupled editor, planned torque, dashboard and dual-track render, board CSV/HTML torque and unload");
        }

        private static void ShowAndSave(Form form, string path, string name)
        {
            form.Show();
            Application.DoEvents();
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(path, name));
            }
            form.Hide();
        }

        private static void Check(bool ok, string message) { BoardProtocolChecks.Check(ok, message); }
    }
}
