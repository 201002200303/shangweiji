using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class G474Window : Form
    {
        private readonly ComboBox ports = new ComboBox { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown peak = Number(0, 327.67m, .10m, 2);
        private readonly NumericUpDown period = Number(.1m, 65535, 1, 1);
        private readonly NumericUpDown cycle = Number(1, 65535, 2, 0);
        private readonly Label status = new Label { AutoSize = true, Text = "选择 G474 的 COM 口。" };
        private readonly Label feedback = new Label { AutoSize = true, Text = "等待板端遥测。" };
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, WordWrap = false };
        private readonly Timer refresh = new Timer { Interval = 200 };
        private readonly WorkbenchButton scan, connect, probe, start, stop;
        private G474Session session;
        private bool busy, closeAfterStop, stopFailed;

        public G474Window(string selectedPort)
        {
            Text = "G474 / VOFA+ · Test18 正弦电流";
            Size = new Size(900, 620);
            MinimumSize = new Size(740, 490);
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = UiKit.Background;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 7 };
            for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);
            layout.Controls.Add(UiKit.Heading("G474 正弦电流试验", "Test18 · 固件节点 1 · USART2 / 115200 8N1"), 0, 0);

            scan = UiKit.Button("刷新端口", () => RefreshPorts(ports.Text));
            connect = UiKit.Button("打开串口", async () => await ConnectOrClose(), true);
            probe = UiKit.Button("验证板卡", async () => await Probe());
            var connection = Row();
            connection.Controls.AddRange(new Control[] { ports, scan, connect, probe });
            layout.Controls.Add(connection, 0, 1);

            var parameters = Row();
            AddNumber(parameters, "电流峰值 A", peak);
            AddNumber(parameters, "正弦周期 s", period);
            AddNumber(parameters, "运动＋休息周期 s", cycle);
            layout.Controls.Add(parameters, 0, 2);

            start = UiKit.Button("启动 Test18", async () => await Start(), true);
            stop = UiKit.Button("停止 Test18", async () => await Stop(), false, true);
            var actions = Row();
            actions.Controls.AddRange(new Control[] { start, stop, UiKit.Button("导出通信日志", Export) });
            layout.Controls.Add(actions, 0, 3);
            status.Padding = new Padding(0, 6, 0, 6);
            feedback.Padding = new Padding(0, 0, 0, 8);
            layout.Controls.Add(status, 0, 4);
            layout.Controls.Add(feedback, 0, 5);
            layout.Controls.Add(log, 0, 6);

            ports.SelectedIndexChanged += delegate { UpdateControls(); };
            refresh.Tick += delegate { RefreshFeedback(); };
            refresh.Start();
            RefreshPorts(selectedPort);
            UpdateControls();
        }

        private static NumericUpDown Number(decimal min, decimal max, decimal value, int digits)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, Width = 88, DecimalPlaces = digits,
                Increment = digits == 2 ? .01m : digits == 1 ? .1m : 1m };
        }

        private static FlowLayoutPanel Row()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        }

        private static void AddNumber(FlowLayoutPanel row, string title, NumericUpDown number)
        {
            row.Controls.Add(new Label { Text = title, AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            row.Controls.Add(number);
        }

        private void RefreshPorts(string selected)
        {
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            ports.Items.Clear();
            ports.Items.AddRange(names);
            int index = Array.IndexOf(names, selected);
            ports.SelectedIndex = index >= 0 ? index : names.Length == 1 ? 0 : -1;
        }

        private void UpdateControls()
        {
            bool open = session != null;
            bool live = open && session.Failure == null;
            bool mayRun = open && session.MayBeRunning;
            ports.Enabled = scan.Enabled = !busy && !open;
            connect.Enabled = !busy && (open || ports.SelectedIndex >= 0);
            connect.Text = open ? "关闭串口" : "打开串口";
            probe.Enabled = !busy && live && !mayRun;
            start.Enabled = !busy && live && session.BoardConfirmed && !mayRun;
            stop.Enabled = !busy && live && (mayRun || session.BoardConfirmed);
            peak.Enabled = period.Enabled = cycle.Enabled = !busy && !mayRun;
        }

        private async Task Run(Action operation, string completed)
        {
            busy = true;
            UpdateControls();
            try { await Task.Run(operation); status.Text = completed; }
            catch (Exception error)
            {
                status.Text = session != null && session.MayBeRunning
                    ? "板端停机未确认，请检查台架。" : "操作失败，详情见通信日志。";
                AppendLog("ERROR " + error.Message + Environment.NewLine);
            }
            finally
            {
                busy = false;
                RefreshFeedback();
                UpdateControls();
            }
        }

        private async Task ConnectOrClose()
        {
            if (session != null)
            {
                if (session.MayBeRunning)
                {
                    await Stop();
                    if (session.MayBeRunning) return;
                }
                var previous = session;
                session = null;
                await Run(previous.Dispose, "串口已关闭。");
                feedback.Text = "等待板端遥测。";
                return;
            }

            string name = ports.Text;
            await Run(() => session = new G474Session(new G474Serial(name)), "串口已打开。验证板卡后可启动。");
            if (session != null) AppendLog("OPEN " + name + " / 115200 8N1" + Environment.NewLine);
        }

        private async Task Probe()
        {
            if (MessageBox.Show(this, "确认电机已断电、G474 单独供电。验证将发送 TP=0，修改板端电流峰值。",
                "验证 G474 文本协议", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            await Run(session.Probe, "G474 文本协议已验证。电机 CAN 通信待台架核对。");
        }

        private async Task Start()
        {
            decimal amplitude = peak.Value, sinePeriod = period.Value;
            int total = (int)cycle.Value;
            double maxCurrent = SettingsStore.Current.MaxCurrent;
            if (total < sinePeriod || (maxCurrent > 0 && (double)amplitude > maxCurrent))
            {
                status.Text = "总周期须不小于正弦周期，峰值须符合设备档案电流范围。";
                return;
            }
            if (MessageBox.Show(this, "Test18 会设置节点 1 的电机零位并持续循环。确认台架、节点及电流峰值后启动。",
                "启动 G474 实机试验", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            stopFailed = false;
            await Run(() => session.Start(amplitude, sinePeriod, total), "板端已接受 Test18，正在循环试验。");
        }

        private async Task Stop()
        {
            await Run(session.Stop, "板端已回显零峰值和退出测试，请核对台架实际停止。");
            stopFailed = session.MayBeRunning;
        }

        private void RefreshFeedback()
        {
            if (session == null) return;
            AppendLog(session.DrainTrace());
            var sample = session.Latest;
            if (session.Failure != null)
                feedback.Text = "串口通信中断" + (session.MayBeRunning ? " · 板端停机未确认" : "");
            else if (sample != null)
                feedback.Text = string.Format(CultureInfo.CurrentCulture,
                    "{0} · 周期内 {1:0} ms · 转矩字段 {2:0.00} · 电流 {3:0.00} A · 速度 {4:0.00} · 温度 {5:0.00}",
                    (DateTimeOffset.UtcNow - sample.ReceivedUtc).TotalSeconds > 2 ? "上次遥测" : "板端遥测",
                    sample.CycleMs, sample.Torque, sample.Current, sample.Speed, sample.Temperature);
            if (!busy) UpdateControls();
        }

        private void AppendLog(string text)
        {
            if (text.Length == 0) return;
            if (log.TextLength > 64000)
            {
                log.Select(0, 32000);
                log.SelectedText = "";
            }
            log.AppendText(text);
        }

        private void Export()
        {
            using (var dialog = new SaveFileDialog { Filter = "文本日志 (*.txt)|*.txt", FileName = "g474-communication.txt" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dialog.FileName, log.Text + Environment.NewLine + feedback.Text, new UTF8Encoding(true)); }
                catch (Exception error) { AppendLog("ERROR " + error.Message + Environment.NewLine); }
            }
        }

        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (busy) { e.Cancel = true; return; }
            if (session == null || !session.MayBeRunning || closeAfterStop) return;
            e.Cancel = true;
            if (stopFailed || session.Failure != null)
            {
                if (MessageBox.Show(this, "板端停机未确认。使用台架停机并确认后，选择确定关闭本窗口。",
                    "确认台架已停机", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
                {
                    closeAfterStop = true;
                    BeginInvoke(new Action(Close));
                }
                return;
            }
            await Stop();
            if (!session.MayBeRunning) Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refresh.Dispose();
                if (session != null) session.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
