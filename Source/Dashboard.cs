using System;
using System.Drawing;
using System.IO.Ports;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = MotorWorkbench.WorkbenchButton;
using Label = AntdUI.Label;
using CheckBox = AntdUI.Checkbox;

namespace MotorWorkbench
{
    internal sealed class Dashboard : Form
    {
        private static readonly Color Navy = Color.FromArgb(16, 30, 49);
        private static readonly Color Blue = Color.FromArgb(25, 91, 199);
        private static readonly Color Ink = Color.FromArgb(28, 45, 67);
        private static readonly Color Muted = Color.FromArgb(77, 96, 119);
        private readonly AntdUI.Select ports = Environment.GetEnvironmentVariable("MWB_GUI_TEST") == "1"
            ? (AntdUI.Select)new AccessibleSelect { List=true, WheelModifyEnabled=false, Height=42 }
            : new AntdUI.Select { List=true, WheelModifyEnabled=false, Height=42 };
        private readonly Button refresh = ButtonFor("刷新", false);
        private readonly Button connect = ButtonFor("连接串口", true);
        private readonly Button discover = ButtonFor("查询电机 ID", true);
        private readonly Button read = ButtonFor("读取当前反馈", false);
        private readonly Button zeroPosition = ButtonFor("位置归零", false);
        private readonly Button waves = ButtonFor("试验编排", true);
        private readonly Button manual = ButtonFor("基本调试", false);
        private readonly Button g474 = ButtonFor("G474", false);
        private readonly CheckBox motorEnable = new CheckBox { Text = "电机使能", AutoSize = true, Margin = new Padding(16, 9, 4, 0) };
        private readonly CheckBox modeEnable = new CheckBox { Text = "模式使能", AutoSize = true, Margin = new Padding(8, 9, 4, 0) };
        private readonly Label status = LabelFor("串口未连接", 10, Muted);
        private readonly Label serialHint = LabelFor("关闭 MotorTool 串口后再连接。", 10, Muted);
        private readonly Label motor = LabelFor("—", 25, Ink);
        private readonly Label position = LabelFor("—", 25, Ink);
        private readonly Label positionDetail = LabelFor("输出轴角度", 9, Muted);
        private readonly Label speed = LabelFor("—", 25, Ink);
        private readonly Label amps = LabelFor("—", 25, Ink);
        private readonly Label temperature = LabelFor("温度 · 暂无实测", 10, Muted);
        private readonly AntdUI.Input log = new AntdUI.Input { Multiline=true };
        private readonly ComboBox transport = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 185 };
        private readonly Label boardMetrics = LabelFor("主控板未连接", 10, Ink);
        private readonly Button clearFault = ButtonFor("清除故障", false);
        private readonly Timer boardTimer = new Timer { Interval = 200 };
        private H723Connection board;
        private bool BoardMode { get { return transport.SelectedIndex == 0; } }
        private bool DiagnosticMode { get { return transport.SelectedIndex == 2; } }
        private ThreeInOneMonitor diagnostic;
        private ThreeInOneSample loggedDiagnostic;
        private ICanLink adapter;
        private TrialComposer waveWindow;
        private int id;
        private double? displayOrigin;
        private bool busy;
        private bool closePending;

        public Dashboard()
        {
            try{SettingsStore.Load();}catch(Exception error){MessageBox.Show("设备配置读取失败："+error.Message);}
            Text = "ENCOS 电机工作台  v" + Application.ProductVersion;
            MinimumSize = new Size(1080, 680);
            Size = new Size(1180, 760);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = UiKit.Background;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 6 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            var banner = UiKit.Heading("电机试验工作台", "传统 USB-CAN 与主控板联合台架");
            layout.Controls.Add(banner, 0, 0);

            var connection = Row(Color.White);
            // Reserve space for the full port name plus AntdUI's arrow and padding.
            // WinForms DPI scaling applies to both the preferred and minimum width.
            ports.Width = 180;
            ports.MinimumSize = new Size(180, 42);
            ports.List = true;
            var baud = LabelFor("115200 / 8N1", 10, Muted);
            baud.Margin = new Padding(8, 8, 12, 0);
            status.Margin = new Padding(8, 8, 0, 0);
            motorEnable.Margin = new Padding(12, 8, 4, 0);
            modeEnable.Margin = new Padding(8, 8, 4, 0);
            transport.Name = "cmbTransport";
            ports.Name = "cmbPort";
            refresh.Name = "btnRefresh";
            connect.Name = "btnConnect";
            discover.Name = "btnDiscover";
            read.Name = "btnRead";
            zeroPosition.Name = "btnZeroPosition";
            waves.Name = "btnTrialComposer";
            manual.Name = "btnManual";
            g474.Name = "btnG474";
            motorEnable.Name = "chkMotorEnable";
            modeEnable.Name = "chkModeEnable";
            status.Name = "lblStatus";
            boardMetrics.Name = "lblBoardMetrics";
            clearFault.Name = "btnClearFault";
            log.Name = "txtLog";
            temperature.Name = "lblTemperature";
            transport.Items.AddRange(new object[] { "H723 主控板 USB", "传统 USB-CAN", "三合一诊断 USB1" });
            transport.SelectedIndex = -1;
            transport.Margin = new Padding(4, 8, 8, 0);
            connection.Controls.AddRange(new Control[] { transport, ports, refresh, connect, baud, motorEnable, modeEnable, status });
            motorEnable.CheckedChanged += delegate { UpdateControls(); };
            layout.Controls.Add(connection, 0, 1);

            var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
            for (int i = 0; i < 4; i++)
                metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            metrics.Controls.Add(Card("电机 ID", "CAN 节点", motor, false), 0, 0);
            metrics.Controls.Add(Card("当前位置", positionDetail, position, false), 1, 0);
            metrics.Controls.Add(Card("当前速度", "输出轴转速", speed, false), 2, 0);
            metrics.Controls.Add(Card("相电流", "驱动器反馈", amps, true), 3, 0);
            var device = ButtonFor("设备参数 / 标定", false);
            device.Name = "btnH723Device";
            device.Click += delegate { if (board != null) using (var window = new H723DeviceForm(board)) window.ShowDialog(this); };
            var boardCard = Row(Color.White);
            boardMetrics.Margin = new Padding(8, 10, 12, 8);
            boardCard.Controls.AddRange(new Control[] { boardMetrics, clearFault, device });
            var metricHost = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            metricHost.SizeChanged += delegate { metrics.Width = boardCard.Width = metricHost.ClientSize.Width; };
            metrics.Height = 100;
            metricHost.Controls.Add(metrics);
            metricHost.Controls.Add(boardCard);
            layout.Controls.Add(metricHost, 0, 2);
            boardCard.Hide();
            transport.SelectedIndexChanged += delegate
            {
                ResetMotor();
                metrics.Visible = !BoardMode && !DiagnosticMode;
                boardCard.Visible = BoardMode || DiagnosticMode;
                if (metricHost.ClientSize.Width > 0) metrics.Width = boardCard.Width = metricHost.ClientSize.Width;
                device.Visible = clearFault.Visible = BoardMode;
                RefreshPorts();
                baud.Text = BoardMode ? "921600 / 8N1" : "115200 / 8N1";
                serialHint.Text = DiagnosticMode ? "使用板卡 USB1，关闭占用同一串口的软件。" : "关闭 MotorTool 串口后再连接。";
                SetStatus("串口未连接", false);
                UpdateControls();
                UpdateTelemetryCard();
            };
            boardTimer.Tick += delegate { device.Enabled = board != null && !busy; UpdateTelemetryCard(); };
            boardTimer.Start();
            clearFault.Click += async delegate
            {
                var session = board;
                if (session == null) return;
                await Run(() => Task.Run(() => session.ClearFault()));
            };

            var actions = Row(BackColor);
            actions.Padding = new Padding(0, 6, 0, 0);
            serialHint.Margin = new Padding(8, 8, 0, 0);
            waves.Click += delegate
            {
                if (waveWindow == null || waveWindow.IsDisposed)
                    waveWindow = new TrialComposer(adapter, id, Environment.GetEnvironmentVariable("MWB_GUI_TEST") != "1");
                if (BoardMode) waveWindow.SetBoardConnection(board, motorEnable.Checked, modeEnable.Checked);
                else waveWindow.SetConnection(adapter, id, motorEnable.Checked, modeEnable.Checked);
                waveWindow.ShowDialog(this);
                temperature.Text = waveWindow.LastTemperatureText;
                modeEnable.Checked = false;
            };
            manual.Click += delegate
            {
                using (var window = new ManualControl(adapter, id, motorEnable.Checked && modeEnable.Checked, PostLog))
                    window.ShowDialog(this);
                modeEnable.Checked = false;
            };
            var export = ButtonFor("导出通信日志", false);
            export.Name = "btnExportLog";
            export.Click += delegate { ExportLog(); };
            g474.Click += delegate
            {
                if (adapter != null || board != null)
                {
                    MessageBox.Show(this, "请先断开主窗口的 USB-CAN 串口，再打开 G474 页面。");
                    return;
                }
                using (var window = new G474Window(ports.Text)) window.ShowDialog(this);
            };
            var settingsBtn = UiKit.Button("设备与监控", () => SettingsStore.Edit(this));
            settingsBtn.Name = "btnSettings";
            var versionBtn = UiKit.Button("版本信息", () => UiKit.ShowVersion(this));
            versionBtn.Name = "btnVersion";
            actions.Controls.AddRange(new Control[] { discover, read, zeroPosition, manual, waves, g474, export, settingsBtn, versionBtn, serialHint });
            layout.Controls.Add(actions, 0, 3);

            var logHeading = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
            };
            logHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            logHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            logHeading.Controls.Add(LabelFor("通信日志", 12, Ink), 0, 0);
            temperature.AutoSize = false;
            temperature.Dock = DockStyle.Fill;
            temperature.TextAlign = ContentAlignment.MiddleRight;
            logHeading.Controls.Add(temperature, 1, 0);
            layout.Controls.Add(logHeading, 0, 4);

            log.Dock = DockStyle.Fill;
            log.Margin = new Padding(0);
            log.BorderWidth = 0;
            log.BackColor = Navy;
            log.ForeColor = Color.FromArgb(200, 222, 244);
            log.Font = new Font("Consolas", 11);
            log.ReadOnly = true;
            log.WordWrap = false;
            layout.Controls.Add(log, 0, 5);

            refresh.Click += delegate { RefreshPorts(); };
            ports.SelectedIndexChanged += delegate { UpdateControls(); };
            connect.Click += async delegate
            {
                if (DiagnosticMode)
                {
                    await ToggleDiagnostic();
                    return;
                }
                if (BoardMode)
                {
                    if (board != null)
                    {
                        var previous = board;
                        board = null;
                        ResetMotor();
                        SetStatus("串口未连接", false);
                        await Run(() => Task.Run(() => previous.Dispose()));
                    }
                    else
                    {
                        string boardPort = (string)ports.SelectedValue;
                        await Run(async delegate
                        {
                            var session = await Task.Run(() => H723Connection.Open(boardPort));
                            AttachBoard(session);
                        });
                    }
                    UpdateBoardCard();
                    return;
                }
                if (adapter != null)
                {
                    ICanLink previous = adapter;
                    adapter = null;
                    ResetMotor();
                    SetStatus("串口未连接", false);
                    await Run(() => Task.Run(() => ((IDisposable)previous).Dispose()));
                    return;
                }
                string name = (string)ports.SelectedValue;
                await Run(async delegate
                {
                    adapter = await Task.Run(() =>
                        name == "virtual-can" && Environment.GetEnvironmentVariable("MWB_GUI_TEST") == "1"
                            ? (ICanLink)new VirtualCanLink()
                            : new Adapter(name));
                    SetStatus(name + " 已打开 · 等待查询", false);
                    WriteLog("INFO  " + name + " 已打开");
                });
            };
            discover.Click += async delegate
            {
                ResetMotor();
                await Run(async delegate
                {
                    CanFrame response = await Task.Run(() => adapter.Query(Encos.FindMotor(), f => f.Id == 0x7ff, PostLog));
                    id = Encos.MotorId(response);
                    motor.Text = id.ToString();
                    SetStatus("电机已回复", true);
                });
            };
            read.Click += async delegate
            {
                position.Text = "—";
                speed.Text = amps.Text = "—";
                await Run(async delegate
                {
                    float shaft = await Task.Run(() => ReadMetric(1));
                    ShowPosition(shaft);
                    speed.Text = (await Task.Run(() => ReadMetric(2))).ToString("0.0000") + " rpm";
                    amps.Text = (await Task.Run(() => ReadMetric(3))).ToString("0.000") + " A";
                    SetStatus("读数已更新", true);
                });
            };
            zeroPosition.Click += async delegate
            {
                await Run(async delegate
                {
                    float shaft = await Task.Run(() => ReadMetric(1));
                    if(!TrialDocument.Finite(shaft))throw new IOException("累计位置反馈无效。");
                    displayOrigin=shaft;
                    ShowPosition(shaft);
                    SetStatus("已归零显示",true);
                });
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy)
                {
                    e.Cancel = true;
                    closePending = true;
                    SetStatus("正在完成串口操作并退出…", false);
                    return;
                }
                if (waveWindow != null) waveWindow.Dispose();
                boardTimer.Dispose();
                if (board != null) { board.Dispose(); board = null; }
                if (diagnostic != null) { diagnostic.Dispose(); diagnostic = null; }
                if (adapter != null)
                {
                    ((IDisposable)adapter).Dispose();
                    adapter = null;
                }
            };
            transport.SelectedIndex = 0;
            RefreshPorts();
        }

        private void ShowPosition(double shaft)
        {
            double value=displayOrigin.HasValue?shaft-displayOrigin.Value:QueueProgram.FoldDegrees(shaft);
            position.Text=value.ToString("0.000")+"°";
            positionDetail.Text=(displayOrigin.HasValue?"相对显示":"本圈角度")+string.Format(" · 累计 {0:0.000}°",shaft);
        }

        private float ReadMetric(byte code)
        {
            return Encos.Value(adapter.Query(Encos.ReadValue(id, code),
                f => f.Id == id && f.Data.Length >= 2 && f.Data[0] >> 5 == 5 && f.Data[1] == code,
                PostLog));
        }

        private async Task Run(Func<Task> action)
        {
            busy = true;
            UpdateControls();
            try { await action(); }
            catch (Exception error)
            {
                SetStatus("操作失败 · 查看日志", false);
                WriteLog("ERROR " + error.Message);
            }
            finally
            {
                busy = false;
                UpdateControls();
                if (closePending) Close();
            }
        }

        private void PostLog(string message)
        {
            BeginInvoke(new Action(() => WriteLog(message)));
        }

        private void ExportLog()
        {
            using (var dialog = new SaveFileDialog { Filter = "文本日志 (*.txt)|*.txt", FileName = "motor-communication.txt" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dialog.FileName, log.Text, new UTF8Encoding(true)); }
                catch (Exception error) { WriteLog("ERROR " + error.Message); }
            }
        }

        private void WriteLog(string message)
        {
            if (log.Text.Length > 30000)
            {
                log.Select(0, 10000);
                log.SelectedText = "";
            }
            log.AppendText("  " + DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine);
            log.ScrollToCaret();
        }

        private void SetStatus(string message, bool online)
        {
            status.Text = message;
            status.ForeColor = online ? Color.FromArgb(0, 111, 78) : Muted;
        }

        private void ResetMotor()
        {
            id = 0;
            displayOrigin=null;
            motorEnable.Checked = modeEnable.Checked = false;
            motor.Text = position.Text = speed.Text = amps.Text = "—";
            positionDetail.Text = "输出轴角度";
            temperature.Text = "温度 · 暂无实测";
        }

        private void RefreshPorts()
        {
            string previous = ports.SelectedValue as string;
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            ports.SelectedIndex = -1;
            ports.Items.Clear();
            ports.Items.AddRange(names);
            if (BoardMode) ports.Items.AddRange(new string[] { "virtual", "virtual:2" });
            else if (!DiagnosticMode && Environment.GetEnvironmentVariable("MWB_GUI_TEST") == "1") ports.Items.Add("virtual-can");
            int index = Array.IndexOf(names, previous ?? "COM5");
            ports.SelectedIndex = index >= 0 ? index : (names.Length == 1 ? 0 : -1);
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool legacy = adapter != null;
            bool connected = legacy || board != null || diagnostic != null;
            transport.Enabled = !busy && !connected;
            ports.Enabled = refresh.Enabled = !busy && !connected;
            connect.Enabled = !busy && (connected || ports.SelectedIndex >= 0);
            connect.Text = connected ? "断开串口" : "连接串口";
            discover.Enabled = !busy && legacy;
            read.Enabled = zeroPosition.Enabled = !busy && legacy && id > 0;
            waves.Enabled = !busy && !DiagnosticMode;
            g474.Enabled = !busy && !BoardMode && !DiagnosticMode;
            if (!BoardMode) clearFault.Enabled = false;
            serialHint.Visible = !connected;
            manual.Enabled = !busy && legacy && id > 0;
            motorEnable.Enabled = !busy && (legacy && id > 0 || board != null);
            modeEnable.Enabled = motorEnable.Enabled && motorEnable.Checked;
            if (!motorEnable.Checked) modeEnable.Checked = false;
        }

        private async Task ToggleDiagnostic()
        {
            if (diagnostic != null)
            {
                var previous = diagnostic;
                diagnostic = null;
                loggedDiagnostic = null;
                SetStatus("串口未连接", false);
                await Run(() => Task.Run(() => previous.Dispose()));
            }
            else
            {
                string name = (string)ports.SelectedValue;
                await Run(async delegate
                {
                    diagnostic = await Task.Run(() => new ThreeInOneMonitor(new BoardSerialLink(name, 115200)));
                    WriteLog("INFO  " + name + " 三合一 USB1 · 115200 / 8N1 · 被动监听");
                });
            }
            UpdateDiagnosticCard();
        }

        private void UpdateTelemetryCard()
        {
            if (DiagnosticMode) UpdateDiagnosticCard();
            else UpdateBoardCard();
        }

        private void UpdateDiagnosticCard()
        {
            if (diagnostic == null)
            {
                boardMetrics.Text = "三合一诊断 · 请连接 USB1";
                return;
            }

            bool timedOut;
            string error;
            var sample = diagnostic.Latest(out timedOut, out error);
            if (error != null)
            {
                SetStatus("诊断串口中断", false);
                boardMetrics.Text = error;
                return;
            }
            if (sample == null)
            {
                SetStatus(timedOut ? "诊断数据超时" : "等待诊断数据", false);
                boardMetrics.Text = timedOut ? "请核对 USB1 和板载 I/O 诊断程序。" : "等待母线和四路模拟量回采。";
                return;
            }

            SetStatus("诊断数据已接收", true);
            if (sample == loggedDiagnostic) return;
            loggedDiagnostic = sample;
            string voltage = sample.BusMilliVolts.HasValue ? (sample.BusMilliVolts.Value / 1000.0).ToString("0.000") + " V" : "—";
            string current = sample.BusMicroAmps.HasValue ? (sample.BusMicroAmps.Value / 1000000.0).ToString("+0.000;-0.000;0.000") + " A" : "—";
            string outputs = sample.OutputMilliVolts == null ? "—" : string.Join(" / ", Array.ConvertAll(sample.OutputMilliVolts, mv => (mv / 1000.0).ToString("0.000"))) + " V";
            boardMetrics.Text = "只读诊断    母线 " + voltage + "    板载电流 " + current + "    OUT1–4 回采 " + outputs;
            WriteLog("RX  " + sample.Raw);
        }

        private void UpdateBoardCard()
        {
            if (!BoardMode) return;
            var session = board;
            var sample = session == null ? null : session.Latest;
            string failure = null;
            if (failure != null) SetStatus("板卡会话中断", false);
            boardMetrics.Text = BoardSummary(session, sample, failure);
            clearFault.Enabled = !busy && session != null && failure == null &&
                (sample.HasValue ? sample.Value.Stage : BoardStage.Idle) == BoardStage.FaultLatched;
        }

        private static string BoardSummary(H723Connection session, BoardSample? sample, string failure)
        {
            if (session == null) return "主控板未连接";
            if (failure != null) return failure;
            if (!sample.HasValue) return "已握手 · 等待板卡遥测";
            var p = sample.Value;
            return string.Format("{0}    母线 {1}    DYN-200 {2}    DAC {3} / 回采 {4}",
                p.Fault == BoardFault.None ? BoardStageText.Name(p.Stage) : "故障锁存 " + p.Fault,
                p.PowerAgeMs <= 160 ? (p.BusMilliV / 1000.0).ToString("0.#") + " V" : "—",
                p.TorqueAgeMs <= 160 ? (p.TorqueMilliNm / 1000.0).ToString("0.###") + " N·m" : "—",
                p.DacCommandMilliV + " mV", p.DacAgeMs <= 160 ? p.DacMeasuredMilliV + " mV" : "—");
        }

        internal void AttachBoard(H723Connection session)
        {
            transport.SelectedIndex = 0;
            board = session;
            SetStatus("H723 已握手 · " + board.PeriodMs + " ms", true);
            UpdateControls();
            UpdateBoardCard();
        }


        private static FlowLayoutPanel Row(Color color)
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = color, Padding = new Padding(10, 9, 0, 0), Margin = new Padding(0, 0, 0, 9), WrapContents = true };
        }

        private static Label LabelFor(string text, float size, Color color)
        {
            return new Label { AutoSize = true, Text = text, ForeColor = color, Font = new Font("Microsoft YaHei UI", size) };
        }

        private static Panel Card(string title, string detail, Label value, bool last)
        {
            return Card(title, LabelFor(detail, 9, Muted), value, last);
        }

        private static Panel Card(string title, Label detail, Label value, bool last)
        {
            var card = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, BackColor = Color.White, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(16, 10, 16, 10), Margin = new Padding(0, 0, last ? 0 : 12, 9)
            };
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            value.Dock = DockStyle.Fill;
            value.Margin = new Padding(0, 4, 0, 2);
            card.Controls.Add(LabelFor(title, 10, Muted), 0, 0);
            card.Controls.Add(value, 0, 1);
            detail.AutoSize = true;
            card.Controls.Add(detail, 0, 2);
            return card;
        }

        private static Button ButtonFor(string text, bool primary)
        {
            return UiKit.Button(text, delegate { }, primary);
        }
    }
}
