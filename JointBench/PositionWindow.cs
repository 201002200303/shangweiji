using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MotorWorkbench;
using Button = AntdUI.Button;

namespace JointBench
{
    internal sealed partial class MainWindow
    {
        private readonly NumericUpDown positionSpeed = Number(0, 117, 0, 1);
        private readonly NumericUpDown positionCurrent = Number(0, 409.5m, 0, 1);
        private readonly NumericUpDown positionLoad = Number(0, 1000, 0, 3);
        private readonly Label positionStatus = TextLabel("等待支持位置控制的板卡。", 10, true);
        private Button positionRead, positionStart, positionExport;
        private PositionCycleResult positionResult;
        private bool positionRunning;

        private TabPage BuildPositionTab()
        {
            var tab = new TabPage("4. 位置往返基准") { BackColor = Background, Padding = new Padding(12) };
            var layout = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true
            };
            var inputs = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(980, 0) };
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(980, 0) };
            positionRead = Command("读取当前角度", ReadPositionClicked, width: 122);
            positionStart = Command("运行一轮往返", RunPositionClicked, AntdUI.TTypeMini.Primary, 132);
            positionExport = Command("导出本轮报告", ExportPositionClicked, width: 132);
            AddInlineField(inputs, "速度上限 (rpm)", positionSpeed, 74);
            AddInlineField(inputs, "相电流上限 (A)", positionCurrent, 74);
            AddInlineField(inputs, "制动目标 (N·m)", positionLoad, 78);
            actions.Controls.Add(positionRead);
            actions.Controls.Add(positionStart);
            actions.Controls.Add(positionExport);
            layout.Controls.Add(TextLabel("正向 360° 到位后反向返回起点", 13, true));
            layout.Controls.Add(inputs);
            layout.Controls.Add(actions);
            layout.Controls.Add(positionStatus);
            tab.Controls.Add(layout);
            return tab;
        }

        private void RefreshPositionControls()
        {
            if (positionRead == null) return;
            var board = serial as IPositionBench;
            var latest = board == null ? null : board.Latest;
            bool available = !busy && board != null && board.SupportsPosition && board.Failure == null;
            positionRead.Enabled = available;
            positionStart.Enabled = available && latest.HasValue && latest.Value.Stage == BoardStage.Idle &&
                positionSpeed.Value >= 1 && positionCurrent.Value >= 0.1m;
            positionExport.Enabled = !busy && positionResult != null;
        }

        private async void ReadPositionClicked()
        {
            var board = serial as IPositionBench;
            if (busy || board == null || !board.SupportsPosition) return;
            try
            {
                var reading = await Task.Run(() => board.ReadAngle());
                if (ReferenceEquals(serial, board))
                    positionStatus.Text = reading.AgeMs <= 150 ?
                        string.Format(Inv, "累计角度 {0:F3}°，采样延迟 {1} ms。", reading.AngleMilliDegrees / 1000.0, reading.AgeMs) :
                        "累计角度反馈过期。";
            }
            catch (Exception error) { Message(error.Message, true); }
        }

        private async void RunPositionClicked()
        {
            var board = serial as IPositionBench;
            if (busy || closing || board == null || !board.SupportsPosition) return;
            uint speed = (uint)Math.Round(positionSpeed.Value * 1000);
            uint current = (uint)Math.Round(positionCurrent.Value * 1000);
            uint load = (uint)Math.Round(positionLoad.Value * 1000);
            StopDebugStream();
            positionResult = null;
            var taskStop = new CancellationTokenSource();
            cancellation = taskStop;
            busy = positionRunning = true;
            RefreshControls();
            try
            {
                positionStatus.Text = "核对待机状态和起始累计角度。";
                positionResult = await Task.Run(() => PositionCycle.Run(board, speed, current, load, taskStop.Token,
                    value => BeginInvoke(new Action(() => positionStatus.Text = value))));
                positionStatus.Text = string.Format(Inv, "{0} · 正向 {1:F3} s，返回 {2:F3} s，合计 {3:F3} s。",
                    positionResult.LoadTracked ? "往返到位" : "负载跟踪未达标",
                    positionResult.ForwardSeconds, positionResult.ReverseSeconds, positionResult.PeriodSeconds);
            }
            catch (OperationCanceledException) { positionStatus.Text = "本轮已取消。"; }
            catch (Exception error)
            {
                positionStatus.Text = "本轮中止。";
                Message(error.Message, true);
            }
            finally
            {
                busy = positionRunning = false;
                cancellation = null;
                taskStop.Dispose();
                RefreshControls();
                if (closing) Close();
            }
        }

        private void ExportPositionClicked()
        {
            if (busy || positionResult == null) return;
            string file = chooseExport("html", "JointBench-位置往返-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", Inv) + ".html");
            if (string.IsNullOrEmpty(file)) return;
            try { PositionCycleReport.Export(file, positionResult); Message("往返报告已导出。"); }
            catch (Exception error) { Message("导出失败 · " + error.Message, true); }
        }
    }
}
