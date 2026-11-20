using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MotorWorkbench;
using Button = AntdUI.Button;
using FormsTimer = System.Windows.Forms.Timer;

namespace JointBench
{
    internal sealed partial class MainWindow : Form
    {
        private const string Offline = "离线模拟";
        private static readonly Color Ink = Color.FromArgb(24, 45, 63);
        private static readonly Color Muted = Color.FromArgb(84, 105, 125);
        private static readonly Color Background = Color.FromArgb(239, 244, 248);
        private static readonly Color Teal = Color.FromArgb(0, 126, 110);
        private static readonly Color Danger = Color.FromArgb(168, 56, 50);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly ComboBox ports = Selector();
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly Label connectionState = TextLabel("", 9.5f, true);
        private readonly Label liveReadout = TextLabel("", 9.5f);
        private readonly Label trackingStatsLabel = TextLabel("跟踪指标：尚未运行", 9.5f, true);
        private readonly Label status = TextLabel("", 9.5f);

        private readonly Button connect, scan, clearFaultBtn, estopBtn;
        private readonly Button start, stop, preview, resetZoom, history;
        private readonly Button saveCsv, savePng, saveHtml;
        private readonly Button tpl41s, tplEndurance, tplMulti, importCsvBtn, openQueueBtn, saveQueueBtn;
        private readonly Button addHoldBtn, addRampBtn, addSineBtn, addTriBtn, addPulseBtn, addRestBtn, moveUp, moveDown, deleteSegment;
        private readonly Button liveApplyPidBtn;

        // Queue & step editor controls
        private readonly NumericUpDown queueRoundsBox = Number(1, 999999, 1, 0);
        private readonly DataGridView queueGrid = new DataGridView();
        private readonly TextBox stepNameBox = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        private readonly TextBox stepGroupBox = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        private readonly NumericUpDown stepGroupRounds = Number(1, 999999, 1, 0);
        private readonly ComboBox stepKindBox = Selector();
        private readonly NumericUpDown stepSpeedBox = Number(-100000, 100000, 30, 2);
        private readonly NumericUpDown stepCurrentBox = Number(0.1m, 6500, 15, 2);
        private readonly NumericUpDown stepDurationBox = Number(0.05m, 86400, 5, 2);
        private readonly NumericUpDown stepStartNmBox = Number(0, 100000, 5, 3);
        private readonly NumericUpDown stepEndNmBox = Number(0, 100000, 10, 3);
        private readonly NumericUpDown stepOffsetNmBox = Number(0, 100000, 8, 3);
        private readonly NumericUpDown stepAmpNmBox = Number(0, 100000, 4, 3);
        private readonly NumericUpDown stepFreqHzBox = Number(0.001m, 100, 0.2m, 3);
        private readonly NumericUpDown stepPhaseDegBox = Number(-360, 360, 0, 1);
        private readonly NumericUpDown stepDutyBox = Number(0.05m, 0.95m, 0.5m, 2);

        // Live quick-tune controls on Tab 1
        private readonly NumericUpDown quickKp = Number(0, 10000, 15, 2);
        private readonly NumericUpDown quickKi = Number(0, 10000, 40, 2);
        private readonly NumericUpDown quickKd = Number(0, 1000, 0.5m, 2);
        private readonly NumericUpDown quickBiasMv = Number(0, 10000, 0, 0);
        private readonly NumericUpDown quickSlewMv = Number(0, 500000, 50000, 0);

        // Tab 2: Hardware Debug & Auto-Calibration controls
        private readonly NumericUpDown dbgOutMvBox = Number(0, 10000, 1000, 0);
        private readonly NumericUpDown dbgMotorRpmBox = Number(-100000, 100000, 30, 1);
        private readonly NumericUpDown dbgMotorAmpBox = Number(0.1m, 6500, 10, 1);
        private readonly Label dbgReadoutLabel = TextLabel("单步调试待命", 10f, true);
        private readonly Button dbgOutZeroBtn, dbgOut1vBtn, dbgOut25vBtn, dbgOut5vBtn, dbgOutApplyBtn;
        private readonly Button dbgZeroTorqueBtn, dbgMotorRunBtn, dbgMotorStopBtn;
        private readonly NumericUpDown calRpmBox = Number(1, 100000, 30, 1);
        private readonly NumericUpDown calMaxMvBox = Number(500, 10000, 4000, 0);
        private readonly NumericUpDown calPointsBox = Number(3, 11, 6, 0);
        private readonly NumericUpDown calHoldSecBox = Number(0.5m, 30, 2.0m, 1);
        private readonly Button calStartBtn, calSaveFlashBtn;
        private readonly Label calStatusLabel = TextLabel("自动标定待命：将按步进电压测量稳态扭矩并生成前馈表", 9.5f);
        private readonly DataGridView calPreviewGrid = new DataGridView();

        // Tab 3: Full Device & Protection Parameters + Flash Persistence
        private readonly Button prmReadBtn, prmApplyRamBtn, prmSaveFlashBtn, prmDefaultBtn;
        private readonly Label prmStatusLabel = TextLabel("当前参数：默认基线", 9.5f, true);
        private readonly NumericUpDown prmDynAddr = Number(1, 247, 1, 0);
        private readonly ComboBox prmDynBaud = Selector();
        private readonly ComboBox prmDynStops = Selector();
        private readonly NumericUpDown prmDynDecimals = Number(0, 6, 3, 0);
        private readonly ComboBox prmDynSign = Selector();
        private readonly NumericUpDown prmDynPollMs = Number(10, 500, 25, 0);
        private readonly NumericUpDown prmDynZeroMnm = Number(-2000000, 2000000, 0, 0);
        private readonly NumericUpDown prmCanId = Number(1, 2046, 1, 0);
        private readonly ComboBox prmCanType = Selector();
        private readonly NumericUpDown prmMotorLimitA = Number(0.1m, 6500, 15, 2);
        private readonly NumericUpDown prmT1Speed = Number(1, 65535, 18000, 0);
        private readonly NumericUpDown prmT1Phase = Number(1, 65535, 30000, 0);
        private readonly ComboBox prmDacRange = Selector();
        private readonly NumericUpDown prmDacLimitMv = Number(0, 10000, 0, 0);
        private readonly NumericUpDown prmDacSlewMv = Number(0, 500000, 50000, 0);
        private readonly NumericUpDown prmDacBiasMv = Number(0, 10000, 0, 0);
        private readonly NumericUpDown prmKp = Number(0, 10000, 15, 2);
        private readonly NumericUpDown prmKi = Number(0, 10000, 40, 2);
        private readonly NumericUpDown prmKd = Number(0, 1000, 0.5m, 2);
        private readonly DataGridView ffGrid = new DataGridView();
        private readonly Button ffAddBtn, ffDelBtn, ffClearBtn;
        private readonly CheckBox chkProtOverload = new CheckBox { Text = "启用扭矩过载跳闸", AutoSize = true };
        private readonly NumericUpDown prmTripNm = Number(0, 100000, 0, 2);
        private readonly CheckBox chkProtOvertemp = new CheckBox { Text = "启用电机/板载过温跳闸", AutoSize = true };
        private readonly NumericUpDown prmMotorTripC = Number(0, 200, 95, 1);
        private readonly NumericUpDown prmNtcTripC = Number(0, 150, 85, 1);
        private readonly CheckBox chkProtBus = new CheckBox { Text = "启用 48V 母线窗口监控", AutoSize = true };
        private readonly NumericUpDown prmBusMinV = Number(0, 85, 40, 1);
        private readonly NumericUpDown prmBusMaxV = Number(0, 85, 56, 1);
        private readonly NumericUpDown prmBusMaxA = Number(0, 65, 10, 2);
        private readonly CheckBox chkProtTorqueStale = new CheckBox { Text = "闭环时检查 DYN-200 断线", AutoSize = true };
        private readonly NumericUpDown prmTorqueAgeMs = Number(20, 5000, 300, 0);
        private readonly CheckBox chkProtMotorStale = new CheckBox { Text = "旋转时检查电机 CAN 断线", AutoSize = true };
        private readonly NumericUpDown prmMotorAgeMs = Number(20, 5000, 200, 0);
        private readonly CheckBox chkProtDacMismatch = new CheckBox { Text = "检查 OUT1 回采电压偏差", AutoSize = true };
        private readonly NumericUpDown prmDacMismatchMv = Number(50, 5000, 300, 0);

        private readonly TrialChart chart = new TrialChart();
        private readonly FormsTimer timer = new FormsTimer { Interval = 100 };
        private readonly Func<string[]> enumeratePorts;
        private readonly Func<string, IConnectedBench> connectBoard;
        private readonly Func<string, string, string> chooseExport;
        private readonly Func<WaveQueueDocument, int> simulatedSampleDelay;

        private WaveQueueDocument queueDoc = WaveQueueDocument.Acceptance41s();
        private BoardV2Params activeParams = new BoardV2Params();
        private IConnectedBench serial;
        private IConnectedBench calibratedBoard;
        private CancellationTokenSource cancellation;
        private TrialRecord lastRecord;
        private bool busy, closing, showingRecord, syncingStepEditor, syncingParamsUi;
        private bool debugStreamingActive, calibrating;
        private ushort debugTargetMv;
        private int debugTargetMilliRpm;
        private uint debugTargetMilliA = 10000;

        internal MainWindow() : this(SerialPort.GetPortNames, name => new SerialBench(name), null, null) { }

        internal MainWindow(Func<string[]> enumeratePorts, Func<string, IConnectedBench> connectBoard,
            Func<string, string, string> chooseExport, Func<WaveQueueDocument, int> simulatedSampleDelay)
        {
            this.enumeratePorts = enumeratePorts;
            this.connectBoard = connectBoard;
            this.chooseExport = chooseExport ?? ChooseExport;
            this.simulatedSampleDelay = simulatedSampleDelay;

            Text = "JointBench 联合台架扭矩曲线控制工作台 v" + Application.ProductVersion;
            ClientSize = new Size(1380, 860);
            MinimumSize = new Size(1160, 760);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            ForeColor = Ink;
            BackColor = Background;
            AutoScaleMode = AutoScaleMode.Dpi;

            connect = Command("连接", ConnectOrDisconnect, AntdUI.TTypeMini.Primary, 86);
            scan = Command("刷新端口", RefreshPorts, width: 92);
            clearFaultBtn = Command("清除故障", ClearFaultClicked, width: 92);
            estopBtn = Command("紧急停止", EmergencyStopClicked, AntdUI.TTypeMini.Error, 98);

            start = Command("开始试验", StartTrial, AntdUI.TTypeMini.Primary, 108);
            stop = Command("停止", StopTrial, AntdUI.TTypeMini.Error, 80);
            preview = Command("预览曲线", Preview, width: 92);
            resetZoom = Command("重置视图", chart.ResetZoom, width: 88);
            history = Command("上次记录", ShowRecord, width: 88);
            savePng = Command("导出高清 PNG", SavePng, AntdUI.TTypeMini.Primary, 126);
            saveCsv = Command("导出 CSV", SaveCsv, width: 92);
            saveHtml = Command("导出 HTML 报告", SaveHtml, width: 126);

            tpl41s = Command("41秒验收模板", () => LoadQueueTemplate(WaveQueueDocument.Acceptance41s()), width: 112);
            tplEndurance = Command("耐久循环模板", () => LoadQueueTemplate(WaveQueueDocument.EnduranceCycle(2)), width: 112);
            tplMulti = Command("多波形综合模板", () => LoadQueueTemplate(WaveQueueDocument.MultiWaveformDemo()), width: 122);
            importCsvBtn = Command("导入 CSV 点", ImportCsvStep, width: 102);
            openQueueBtn = Command("打开队列", OpenQueueFile, width: 86);
            saveQueueBtn = Command("保存队列", SaveQueueFile, width: 86);

            addHoldBtn = Command("+保持", () => AddQueueStep(WaveKind.Hold), width: 58);
            addRampBtn = Command("+斜坡", () => AddQueueStep(WaveKind.Ramp), width: 58);
            addSineBtn = Command("+正弦", () => AddQueueStep(WaveKind.Sine), width: 58);
            addTriBtn = Command("+三角", () => AddQueueStep(WaveKind.Triangle), width: 58);
            addPulseBtn = Command("+脉冲", () => AddQueueStep(WaveKind.Pulse), width: 58);
            addRestBtn = Command("+休息", () => AddQueueStep(WaveKind.Rest), width: 58);
            moveUp = Command("上移", () => MoveQueueStep(-1), width: 50);
            moveDown = Command("下移", () => MoveQueueStep(1), width: 50);
            deleteSegment = Command("删除", DeleteQueueStep, width: 50);

            liveApplyPidBtn = Command("实时应用调参", ApplyQuickTuningLive, AntdUI.TTypeMini.Primary, 112);

            dbgOutZeroBtn = Command("0 mV 归零", () => SetDebugOut1(0), width: 92);
            dbgOut1vBtn = Command("1000 mV", () => SetDebugOut1(1000), width: 86);
            dbgOut25vBtn = Command("2500 mV", () => SetDebugOut1(2500), width: 86);
            dbgOut5vBtn = Command("5000 mV", () => SetDebugOut1(5000), width: 86);
            dbgOutApplyBtn = Command("输出设定电压", () => SetDebugOut1((ushort)dbgOutMvBox.Value), AntdUI.TTypeMini.Primary, 118);
            dbgZeroTorqueBtn = Command("一键扭矩调零 (Tare)", ZeroTorqueClicked, AntdUI.TTypeMini.Primary, 160);
            dbgMotorRunBtn = Command("启动电机点动", StartDebugMotor, AntdUI.TTypeMini.Primary, 118);
            dbgMotorStopBtn = Command("停止电机与输出", StopTrial, AntdUI.TTypeMini.Error, 126);

            calStartBtn = Command("开始自动扫点标定", StartAutoCalibration, AntdUI.TTypeMini.Primary, 152);
            calSaveFlashBtn = Command("保存前馈表至板端 Flash", SaveCalibrationToFlash, width: 196);

            prmReadBtn = Command("从板卡读取当前参数", ReadParamsFromBoardClicked, width: 172);
            prmApplyRamBtn = Command("立即应用到板卡 (RAM)", () => SaveParamsFromUi(false), AntdUI.TTypeMini.Primary, 184);
            prmSaveFlashBtn = Command("永久保存到板端 Flash", () => SaveParamsFromUi(true), AntdUI.TTypeMini.Primary, 188);
            prmDefaultBtn = Command("恢复默认基线", ResetDefaultParamsClicked, width: 124);
            ffAddBtn = Command("+ 加标定点", AddFeedforwardRow, width: 96);
            ffDelBtn = Command("- 删选中点", DeleteFeedforwardRow, width: 96);
            ffClearBtn = Command("清空前馈表", () => { ffGrid.Rows.Clear(); }, width: 96);

            var root = new TableLayoutPanel
            {
                BackColor = Background,
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 10, 12, 8),
                RowCount = 3,
                ColumnCount = 1
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));

            root.Controls.Add(BuildTopBar(), 0, 0);
            BuildTabs();
            root.Controls.Add(tabs, 0, 1);
            status.Dock = DockStyle.Fill;
            status.Padding = new Padding(4, 4, 0, 0);
            root.Controls.Add(status, 0, 2);
            Controls.Add(root);

            LoadParamsToUi(activeParams);
            ReloadQueueGrid(0);
            chart.PreviewQueue(queueDoc);
            RefreshPorts();
            ports.SelectedIndexChanged += delegate { RefreshControls(); };
            timer.Tick += delegate { OnTimerTick(); };
            timer.Start();
            RefreshControls();
            Message("就绪：可自由编排波形队列、在线微调前馈/PID 参数，或切换至「硬件调试与自动标定」单步测试。");
        }

        private Control BuildTopBar()
        {
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(10, 6, 10, 6),
                Margin = new Padding(0, 0, 0, 6)
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 206));

            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var title = TextLabel("联合台架 v2.1.0", 13f, true);
            title.Margin = new Padding(0, 6, 10, 0);
            ports.Width = 120;
            ports.Margin = new Padding(0, 5, 6, 0);
            left.Controls.Add(title);
            left.Controls.Add(ports);
            left.Controls.Add(connect);
            left.Controls.Add(scan);
            bar.Controls.Add(left, 0, 0);

            var center = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
            center.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            center.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            connectionState.Dock = DockStyle.Fill;
            liveReadout.Dock = DockStyle.Fill;
            center.Controls.Add(connectionState, 0, 0);
            center.Controls.Add(liveReadout, 0, 1);
            bar.Controls.Add(center, 1, 0);

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            right.Controls.Add(estopBtn);
            right.Controls.Add(clearFaultBtn);
            bar.Controls.Add(right, 2, 0);
            return bar;
        }

        private void BuildTabs()
        {
            var tabQueue = new TabPage("1. 试验编排与实时波形") { BackColor = Background, Padding = new Padding(4) };
            var tabDebug = new TabPage("2. 硬件单步调试与自动标定") { BackColor = Background, Padding = new Padding(4) };
            var tabParams = new TabPage("3. 设备参数与板端 Flash 存储") { BackColor = Background, Padding = new Padding(4) };

            tabQueue.Controls.Add(BuildQueueTab());
            tabDebug.Controls.Add(BuildDebugTab());
            tabParams.Controls.Add(BuildParamsTab());

            tabs.TabPages.Add(tabQueue);
            tabs.TabPages.Add(tabDebug);
            tabs.TabPages.Add(tabParams);
            tabs.TabPages.Add(BuildPositionTab());
        }

        private Control BuildQueueTab()
        {
            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 470));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // Left: Queue Editor
            var left = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(10),
                Margin = new Padding(0, 0, 8, 0),
                RowCount = 6,
                ColumnCount = 1
            };
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 255));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            var tplBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            tplBar.Controls.AddRange(new Control[] { tpl41s, tplEndurance, tplMulti, importCsvBtn });
            left.Controls.Add(tplBar, 0, 0);

            var fileBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            fileBar.Controls.Add(openQueueBtn);
            fileBar.Controls.Add(saveQueueBtn);
            fileBar.Controls.Add(moveUp);
            fileBar.Controls.Add(moveDown);
            fileBar.Controls.Add(deleteSegment);
            var qRoundLabel = TextLabel("总轮数:", 9f);
            qRoundLabel.Margin = new Padding(4, 8, 2, 0);
            queueRoundsBox.Width = 54;
            queueRoundsBox.Margin = new Padding(0, 4, 0, 0);
            queueRoundsBox.ValueChanged += delegate { queueDoc.QueueRounds = (int)queueRoundsBox.Value; PreviewIfIdle(); };
            fileBar.Controls.Add(qRoundLabel);
            fileBar.Controls.Add(queueRoundsBox);
            left.Controls.Add(fileBar, 0, 1);

            ConfigureQueueGrid();
            left.Controls.Add(queueGrid, 0, 2);

            var addBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 2, 0, 0) };
            addBar.Controls.AddRange(new Control[] { addHoldBtn, addRampBtn, addSineBtn, addTriBtn, addPulseBtn, addRestBtn });
            left.Controls.Add(addBar, 0, 3);

            left.Controls.Add(BuildStepInspector(), 0, 4);

            var runBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
            runBar.Controls.AddRange(new Control[] { start, stop, preview });
            left.Controls.Add(runBar, 0, 5);

            split.Controls.Add(left, 0, 0);

            // Right: ScottPlot Chart + Live Error Metrics + Quick Live PID/FF Tuning
            var right = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(10, 8, 10, 8),
                Margin = Padding.Empty,
                RowCount = 4,
                ColumnCount = 1
            };
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            var chartBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            chartBar.Controls.AddRange(new Control[] { savePng, saveCsv, saveHtml, history, resetZoom });
            var tip = TextLabel("提示：鼠标滚轮缩放、左键拖拽平移、右键拖拽框选缩放", 8.5f);
            tip.Margin = new Padding(8, 10, 0, 0);
            chartBar.Controls.Add(tip);
            right.Controls.Add(chartBar, 0, 0);

            trackingStatsLabel.Dock = DockStyle.Fill;
            trackingStatsLabel.ForeColor = Teal;
            right.Controls.Add(trackingStatsLabel, 0, 1);

            chart.Dock = DockStyle.Fill;
            right.Controls.Add(chart, 0, 2);

            var quickTuneBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = Color.FromArgb(245, 249, 252),
                Padding = new Padding(8, 4, 8, 4),
                Margin = Padding.Empty
            };
            var qtTitle = TextLabel("在线拟合微调:", 9f, true);
            qtTitle.Margin = new Padding(0, 8, 4, 0);
            quickTuneBar.Controls.Add(qtTitle);
            AddInlineField(quickTuneBar, "Kp", quickKp, 54);
            AddInlineField(quickTuneBar, "Ki", quickKi, 54);
            AddInlineField(quickTuneBar, "Kd", quickKd, 50);
            AddInlineField(quickTuneBar, "死区mV", quickBiasMv, 56);
            AddInlineField(quickTuneBar, "斜率mV/s", quickSlewMv, 66);
            quickTuneBar.Controls.Add(liveApplyPidBtn);
            right.Controls.Add(quickTuneBar, 0, 3);

            split.Controls.Add(right, 1, 0);
            return split;
        }

        private Control BuildStepInspector()
        {
            var box = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(247, 250, 252),
                Padding = new Padding(8, 6, 8, 6),
                ColumnCount = 4,
                RowCount = 6
            };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int r = 0; r < 6; r++) box.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            stepKindBox.Items.AddRange(new object[] { "恒值保持", "线性斜坡", "正弦波", "三角波", "脉冲方波", "CSV 点表", "零输出休息" });
            stepKindBox.SelectedIndex = 0;

            AddGridPair(box, 0, 0, "步骤名称", stepNameBox, "波形类型", stepKindBox);
            AddGridPair(box, 1, 0, "所属分组", stepGroupBox, "组循环数", stepGroupRounds);
            AddGridPair(box, 2, 0, "转速 (rpm)", stepSpeedBox, "段时长 (s)", stepDurationBox);
            AddGridPair(box, 3, 0, "起点/恒值Nm", stepStartNmBox, "终点扭矩Nm", stepEndNmBox);
            AddGridPair(box, 4, 0, "正弦偏置Nm", stepOffsetNmBox, "幅值 (N·m)", stepAmpNmBox);
            AddGridPair(box, 5, 0, "频率 (Hz)", stepFreqHzBox, "占空比/限流A", stepCurrentBox);

            EventHandler applyEdit = delegate { CommitStepEditorToSelected(); };
            stepNameBox.TextChanged += applyEdit;
            stepGroupBox.TextChanged += applyEdit;
            stepGroupRounds.ValueChanged += applyEdit;
            stepKindBox.SelectedIndexChanged += applyEdit;
            stepSpeedBox.ValueChanged += applyEdit;
            stepCurrentBox.ValueChanged += applyEdit;
            stepDurationBox.ValueChanged += applyEdit;
            stepStartNmBox.ValueChanged += applyEdit;
            stepEndNmBox.ValueChanged += applyEdit;
            stepOffsetNmBox.ValueChanged += applyEdit;
            stepAmpNmBox.ValueChanged += applyEdit;
            stepFreqHzBox.ValueChanged += applyEdit;
            return box;
        }

        private Control BuildDebugTab()
        {
            var page = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Padding.Empty
            };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 250));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // Top-Left: OUT1 & DYN-200 Single-step Test
            var cardOut = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(14),
                Margin = new Padding(0, 0, 8, 8),
                RowCount = 5,
                ColumnCount = 1
            };
            cardOut.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            cardOut.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            cardOut.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            cardOut.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            cardOut.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cardOut.Controls.Add(TextLabel("OUT1 模拟电压输出与 DYN-200 扭矩传感器单步测试", 11f, true), 0, 0);

            var outRow1 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            AddInlineField(outRow1, "OUT1 设定电压 (mV):", dbgOutMvBox, 90);
            outRow1.Controls.Add(dbgOutApplyBtn);
            outRow1.Controls.Add(dbgOutZeroBtn);
            cardOut.Controls.Add(outRow1, 0, 1);

            var outRow2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            outRow2.Controls.AddRange(new Control[] { dbgOut1vBtn, dbgOut25vBtn, dbgOut5vBtn, dbgZeroTorqueBtn });
            cardOut.Controls.Add(outRow2, 0, 2);

            dbgReadoutLabel.ForeColor = Teal;
            cardOut.Controls.Add(dbgReadoutLabel, 0, 3);
            cardOut.Controls.Add(TextLabel("说明：V1 实板跳帽空置时已实测为 0–10 V (10000 mV) 满量程。可在不接制动器时核验指令与回采电压一致性。", 9f), 0, 4);
            page.Controls.Add(cardOut, 0, 0);

            // Top-Right: ENCOS Motor Jog Test
            var cardMotor = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(14),
                Margin = new Padding(0, 0, 0, 8),
                RowCount = 4,
                ColumnCount = 1
            };
            cardMotor.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            cardMotor.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            cardMotor.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            cardMotor.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cardMotor.Controls.Add(TextLabel("ENCOS 电机 CAN1 单步空载 / 点动测试", 11f, true), 0, 0);

            var mRow1 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            AddInlineField(mRow1, "点动目标转速 (rpm):", dbgMotorRpmBox, 90);
            AddInlineField(mRow1, "相电流上限 (A):", dbgMotorAmpBox, 80);
            cardMotor.Controls.Add(mRow1, 0, 1);

            var mRow2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            mRow2.Controls.Add(dbgMotorRunBtn);
            mRow2.Controls.Add(dbgMotorStopBtn);
            cardMotor.Controls.Add(mRow2, 0, 2);
            cardMotor.Controls.Add(TextLabel("说明：点动期间板端持续维持 600 ms 看门狗心跳；点击「停止电机与输出」或按下板载 K2 按键立即发零电流停机。", 9f), 0, 3);
            page.Controls.Add(cardMotor, 1, 0);

            // Bottom (Span 2 columns): Auto-Calibration Sweep
            var cardCal = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(14),
                Margin = Padding.Empty,
                RowCount = 4,
                ColumnCount = 1
            };
            cardCal.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            cardCal.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            cardCal.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            cardCal.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cardCal.Controls.Add(TextLabel("磁粉制动器扭矩-电压特性自动扫点标定（自动生成分段线性前馈表）", 11f, true), 0, 0);

            var calBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            AddInlineField(calBar, "标定转速(rpm):", calRpmBox, 76);
            AddInlineField(calBar, "最大扫点电压(mV):", calMaxMvBox, 86);
            AddInlineField(calBar, "标定点数:", calPointsBox, 64);
            AddInlineField(calBar, "单点保持(s):", calHoldSecBox, 68);
            calBar.Controls.Add(calStartBtn);
            calBar.Controls.Add(calSaveFlashBtn);
            cardCal.Controls.Add(calBar, 0, 1);
            cardCal.Controls.Add(calStatusLabel, 0, 2);

            ConfigureSimpleGrid(calPreviewGrid);
            calPreviewGrid.Columns.Add("Idx", "序号");
            calPreviewGrid.Columns.Add("Torque", "实测稳态扭矩 (N·m)");
            calPreviewGrid.Columns.Add("Mv", "OUT1 控制电压 (mV)");
            calPreviewGrid.ReadOnly = true;
            cardCal.Controls.Add(calPreviewGrid, 0, 3);

            page.Controls.Add(cardCal, 0, 1);
            page.SetColumnSpan(cardCal, 2);
            return page;
        }

        private Control BuildParamsTab()
        {
            var page = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 2,
                ColumnCount = 1,
                Margin = Padding.Empty
            };
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(10, 7, 10, 7),
                Margin = new Padding(0, 0, 0, 8),
                WrapContents = false
            };
            topBar.Controls.AddRange(new Control[] { prmReadBtn, prmApplyRamBtn, prmSaveFlashBtn, prmDefaultBtn });
            prmStatusLabel.Margin = new Padding(12, 8, 0, 0);
            prmStatusLabel.ForeColor = Teal;
            topBar.Controls.Add(prmStatusLabel);
            page.Controls.Add(topBar, 0, 0);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = Padding.Empty
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));

            // Col 1: DYN-200 & ENCOS CAN
            var col1 = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(12),
                Margin = new Padding(0, 0, 8, 0),
                ColumnCount = 2,
                RowCount = 14
            };
            col1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            col1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            for (int i = 0; i < 14; i++) col1.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

            prmDynBaud.Items.AddRange(new object[] { "9600", "19200", "38400", "57600", "115200" });
            prmDynStops.Items.AddRange(new object[] { "1 停止位", "2 停止位 (DYN默认)" });
            prmDynSign.Items.AddRange(new object[] { "+1 (正向)", "-1 (反向)" });
            prmCanType.Items.AddRange(new object[] { "类型 3 (0x43 浮点转速)", "类型 1 (0x41 12位编码)" });
            prmDacRange.Items.AddRange(new object[] { "10000 mV (0–10 V 实测档)", "5000 mV (0–5 V)" });

            AddSectionHeader(col1, 0, "DYN-200 扭矩传感器 (CN5 RS485)");
            AddRowField(col1, 1, "Modbus 站号 (1-247)", prmDynAddr);
            AddRowField(col1, 2, "RS485 波特率 (bps)", prmDynBaud);
            AddRowField(col1, 3, "停止位", prmDynStops);
            AddRowField(col1, 4, "扭矩小数位数 (0-6)", prmDynDecimals);
            AddRowField(col1, 5, "扭矩方向符号", prmDynSign);
            AddRowField(col1, 6, "轮询周期 (ms)", prmDynPollMs);
            AddRowField(col1, 7, "零点偏移 (mN·m)", prmDynZeroMnm);

            AddSectionHeader(col1, 8, "ENCOS 电机驱动器 (CN1 CAN1)");
            AddRowField(col1, 9, "电机 CAN ID", prmCanId);
            AddRowField(col1, 10, "CAN 回包类型", prmCanType);
            AddRowField(col1, 11, "默认相电流限值 (A)", prmMotorLimitA);
            AddRowField(col1, 12, "类型1 速度半量程(mrad/s)", prmT1Speed);
            AddRowField(col1, 13, "类型1 电流半量程(mA)", prmT1Phase);
            grid.Controls.Add(col1, 0, 0);

            // Col 2: OUT1 & Feedforward + PID Table
            var col2 = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(12),
                Margin = new Padding(0, 0, 8, 0),
                ColumnCount = 2,
                RowCount = 11
            };
            col2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            col2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            for (int i = 0; i < 8; i++) col2.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            col2.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            col2.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            col2.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            AddSectionHeader(col2, 0, "OUT1 制动器控制与前馈 + PID 闭环");
            AddRowField(col2, 1, "OUT1 硬件满量程", prmDacRange);
            AddRowField(col2, 2, "输出上限 (mV, 0=不限)", prmDacLimitMv);
            AddRowField(col2, 3, "斜率限制 (mV/s, 0=不限)", prmDacSlewMv);
            AddRowField(col2, 4, "死区偏置电压 (mV)", prmDacBiasMv);
            AddRowField(col2, 5, "比例增益 Kp (mV/N·m)", prmKp);
            AddRowField(col2, 6, "积分增益 Ki (mV/N·m·s)", prmKi);
            AddRowField(col2, 7, "微分增益 Kd (mV·s/N·m)", prmKd);

            var ffTitle = TextLabel("分段线性扭矩-电压前馈表 (最多 11 点，升序):", 9f, true);
            col2.Controls.Add(ffTitle, 0, 8);
            col2.SetColumnSpan(ffTitle, 2);

            ConfigureSimpleGrid(ffGrid);
            ffGrid.Columns.Add("TorqueNm", "目标扭矩 (N·m)");
            ffGrid.Columns.Add("OutMv", "前馈电压 (mV)");
            col2.Controls.Add(ffGrid, 0, 9);
            col2.SetColumnSpan(ffGrid, 2);

            var ffBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            ffBtns.Controls.AddRange(new Control[] { ffAddBtn, ffDelBtn, ffClearBtn });
            col2.Controls.Add(ffBtns, 0, 10);
            col2.SetColumnSpan(ffBtns, 2);
            grid.Controls.Add(col2, 1, 0);

            // Col 3: Optional Protections (Engineer configurable, 0 / unchecked = no restriction)
            var col3 = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(12),
                Margin = Padding.Empty,
                ColumnCount = 2,
                RowCount = 15
            };
            col3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
            col3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            for (int i = 0; i < 15; i++) col3.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));

            AddSectionHeader(col3, 0, "可选安全联锁开关 (未勾选 = 不限制)");
            col3.Controls.Add(chkProtOverload, 0, 1); col3.SetColumnSpan(chkProtOverload, 2);
            AddRowField(col3, 2, "过载跳闸扭矩 (N·m)", prmTripNm);
            col3.Controls.Add(chkProtOvertemp, 0, 3); col3.SetColumnSpan(chkProtOvertemp, 2);
            AddRowField(col3, 4, "电机/驱动过温 (°C)", prmMotorTripC);
            AddRowField(col3, 5, "板载 NTC 过温 (°C)", prmNtcTripC);
            col3.Controls.Add(chkProtBus, 0, 6); col3.SetColumnSpan(chkProtBus, 2);
            AddRowField(col3, 7, "母线最低电压 (V)", prmBusMinV);
            AddRowField(col3, 8, "母线最高电压 (V)", prmBusMaxV);
            AddRowField(col3, 9, "板载母线限流 (A)", prmBusMaxA);
            col3.Controls.Add(chkProtTorqueStale, 0, 10); col3.SetColumnSpan(chkProtTorqueStale, 2);
            AddRowField(col3, 11, "扭矩反馈超时 (ms)", prmTorqueAgeMs);
            col3.Controls.Add(chkProtMotorStale, 0, 12); col3.SetColumnSpan(chkProtMotorStale, 2);
            AddRowField(col3, 13, "电机反馈超时 (ms)", prmMotorAgeMs);
            col3.Controls.Add(chkProtDacMismatch, 0, 14);
            col3.Controls.Add(prmDacMismatchMv, 1, 14);
            grid.Controls.Add(col3, 2, 0);

            page.Controls.Add(grid, 0, 1);
            return page;
        }

        private void ConfigureQueueGrid()
        {
            ConfigureSimpleGrid(queueGrid);
            queueGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "启用", FillWeight = 42 });
            queueGrid.Columns.Add("Group", "组/轮数");
            queueGrid.Columns.Add("Name", "步骤名称");
            queueGrid.Columns.Add("Kind", "波形");
            queueGrid.Columns.Add("Rpm", "转速 rpm");
            queueGrid.Columns.Add("Summary", "扭矩曲线参数");
            queueGrid.Columns.Add("Dur", "时长 s");
            queueGrid.Columns[1].FillWeight = 75;
            queueGrid.Columns[2].FillWeight = 110;
            queueGrid.Columns[3].FillWeight = 75;
            queueGrid.Columns[4].FillWeight = 68;
            queueGrid.Columns[5].FillWeight = 135;
            queueGrid.Columns[6].FillWeight = 58;
            for (int i = 1; i < queueGrid.Columns.Count; i++) queueGrid.Columns[i].ReadOnly = true;
            queueGrid.SelectionChanged += delegate { SyncSelectedStepToEditor(); };
            queueGrid.CurrentCellDirtyStateChanged += delegate
            {
                if (queueGrid.IsCurrentCellDirty && queueGrid.CurrentCell is DataGridViewCheckBoxCell)
                    queueGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            queueGrid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (syncingStepEditor || e.RowIndex < 0 || e.ColumnIndex != 0 || e.RowIndex >= queueDoc.Steps.Count) return;
                queueDoc.Steps[e.RowIndex].Included = Convert.ToBoolean(queueGrid.Rows[e.RowIndex].Cells[0].Value, Inv);
                PreviewIfIdle();
            };
        }

        private static void ConfigureSimpleGrid(DataGridView grid)
        {
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.GridColor = Color.FromArgb(221, 230, 237);
            grid.RowHeadersVisible = false;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Background;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(213, 238, 235);
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.Dock = DockStyle.Fill;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.RowTemplate.Height = 28;
            grid.ColumnHeadersHeight = 30;
        }

        private void ReloadQueueGrid(int selectIndex)
        {
            syncingStepEditor = true;
            try
            {
                queueRoundsBox.Value = Math.Max(1, Math.Min(999999, queueDoc.QueueRounds));
                queueGrid.Rows.Clear();
                foreach (var s in queueDoc.Steps)
                {
                    queueGrid.Rows.Add(
                        s.Included,
                        (s.GroupName ?? "组") + " ×" + s.GroupRounds,
                        s.Name,
                        WaveQueueStep.KindLabel(s.Kind),
                        s.EffectiveSpeedRpm.ToString("0.#", Inv),
                        s.SummaryText,
                        s.DurationS.ToString("0.##", Inv));
                }
                if (queueGrid.Rows.Count > 0)
                {
                    int idx = Math.Max(0, Math.Min(queueGrid.Rows.Count - 1, selectIndex));
                    queueGrid.CurrentCell = queueGrid.Rows[idx].Cells[2];
                    queueGrid.Rows[idx].Selected = true;
                }
            }
            finally { syncingStepEditor = false; }
            SyncSelectedStepToEditor();
        }

        private int SelectedStepIndex
        {
            get { return queueGrid.CurrentRow == null ? -1 : queueGrid.CurrentRow.Index; }
        }

        private void SyncSelectedStepToEditor()
        {
            if (syncingStepEditor) return;
            int idx = SelectedStepIndex;
            if (idx < 0 || idx >= queueDoc.Steps.Count) return;
            var s = queueDoc.Steps[idx];
            syncingStepEditor = true;
            try
            {
                stepNameBox.Text = s.Name ?? "";
                stepGroupBox.Text = s.GroupName ?? "默认组";
                stepGroupRounds.Value = Math.Max(1, Math.Min(999999, s.GroupRounds));
                stepKindBox.SelectedIndex = (int)s.Kind;
                stepSpeedBox.Value = ClampDec((decimal)s.SpeedRpm, stepSpeedBox);
                stepCurrentBox.Value = ClampDec((decimal)s.CurrentLimitA, stepCurrentBox);
                stepDurationBox.Value = ClampDec((decimal)s.DurationS, stepDurationBox);
                stepStartNmBox.Value = ClampDec((decimal)s.StartNm, stepStartNmBox);
                stepEndNmBox.Value = ClampDec((decimal)s.EndNm, stepEndNmBox);
                stepOffsetNmBox.Value = ClampDec((decimal)s.OffsetNm, stepOffsetNmBox);
                stepAmpNmBox.Value = ClampDec((decimal)s.AmplitudeNm, stepAmpNmBox);
                stepFreqHzBox.Value = ClampDec((decimal)s.FrequencyHz, stepFreqHzBox);
                UpdateStepEditorFieldStates(s.Kind);
            }
            finally { syncingStepEditor = false; }
        }

        private void UpdateStepEditorFieldStates(WaveKind kind)
        {
            bool rest = kind == WaveKind.Rest;
            stepSpeedBox.Enabled = !rest;
            stepStartNmBox.Enabled = kind == WaveKind.Hold || kind == WaveKind.Ramp;
            stepEndNmBox.Enabled = kind == WaveKind.Ramp;
            stepOffsetNmBox.Enabled = kind == WaveKind.Sine || kind == WaveKind.Triangle || kind == WaveKind.Pulse;
            stepAmpNmBox.Enabled = kind == WaveKind.Sine || kind == WaveKind.Triangle || kind == WaveKind.Pulse;
            stepFreqHzBox.Enabled = kind == WaveKind.Sine || kind == WaveKind.Triangle || kind == WaveKind.Pulse;
        }

        private void CommitStepEditorToSelected()
        {
            if (syncingStepEditor || busy) return;
            int idx = SelectedStepIndex;
            if (idx < 0 || idx >= queueDoc.Steps.Count) return;
            var s = queueDoc.Steps[idx];
            s.Name = string.IsNullOrWhiteSpace(stepNameBox.Text) ? "步骤 " + (idx + 1) : stepNameBox.Text.Trim();
            s.GroupName = string.IsNullOrWhiteSpace(stepGroupBox.Text) ? "默认组" : stepGroupBox.Text.Trim();
            s.GroupRounds = (int)stepGroupRounds.Value;
            s.Kind = (WaveKind)Math.Max(0, stepKindBox.SelectedIndex);
            s.SpeedRpm = (double)stepSpeedBox.Value;
            s.CurrentLimitA = (double)stepCurrentBox.Value;
            s.DurationS = (double)stepDurationBox.Value;
            s.StartNm = (double)stepStartNmBox.Value;
            s.EndNm = s.Kind == WaveKind.Hold ? s.StartNm : (double)stepEndNmBox.Value;
            s.OffsetNm = (double)stepOffsetNmBox.Value;
            s.AmplitudeNm = (double)stepAmpNmBox.Value;
            s.FrequencyHz = (double)stepFreqHzBox.Value;
            UpdateStepEditorFieldStates(s.Kind);

            var row = queueGrid.Rows[idx];
            row.Cells[1].Value = s.GroupName + " ×" + s.GroupRounds;
            row.Cells[2].Value = s.Name;
            row.Cells[3].Value = WaveQueueStep.KindLabel(s.Kind);
            row.Cells[4].Value = s.EffectiveSpeedRpm.ToString("0.#", Inv);
            row.Cells[5].Value = s.SummaryText;
            row.Cells[6].Value = s.DurationS.ToString("0.##", Inv);
            PreviewIfIdle();
        }

        private void AddQueueStep(WaveKind kind)
        {
            if (busy) return;
            double prevEndNm = queueDoc.Steps.Count > 0 ? queueDoc.Steps[queueDoc.Steps.Count - 1].EvaluateTorqueNm(queueDoc.Steps[queueDoc.Steps.Count - 1].DurationS) : 5.0;
            string prevGroup = queueDoc.Steps.Count > 0 ? queueDoc.Steps[queueDoc.Steps.Count - 1].GroupName : "默认组";
            int prevRounds = queueDoc.Steps.Count > 0 ? queueDoc.Steps[queueDoc.Steps.Count - 1].GroupRounds : 1;
            double prevRpm = queueDoc.Steps.Count > 0 && queueDoc.Steps[queueDoc.Steps.Count - 1].SpeedRpm != 0 ? queueDoc.Steps[queueDoc.Steps.Count - 1].SpeedRpm : 30.0;
            var step = new WaveQueueStep
            {
                Name = (queueDoc.Steps.Count + 1) + ". " + WaveQueueStep.KindLabel(kind),
                GroupName = prevGroup,
                GroupRounds = prevRounds,
                Kind = kind,
                SpeedRpm = kind == WaveKind.Rest ? 0 : prevRpm,
                DurationS = kind == WaveKind.Ramp ? 2.0 : 5.0,
                StartNm = prevEndNm > 0 ? prevEndNm : 5.0,
                EndNm = kind == WaveKind.Ramp ? prevEndNm + 5.0 : prevEndNm,
                OffsetNm = Math.Max(4.0, prevEndNm),
                AmplitudeNm = 3.0,
                FrequencyHz = 0.25
            };
            queueDoc.Steps.Add(step);
            ReloadQueueGrid(queueDoc.Steps.Count - 1);
            Preview();
        }

        private void MoveQueueStep(int dir)
        {
            if (busy) return;
            int idx = SelectedStepIndex;
            int target = idx + dir;
            if (idx < 0 || target < 0 || target >= queueDoc.Steps.Count) return;
            var item = queueDoc.Steps[idx];
            queueDoc.Steps.RemoveAt(idx);
            queueDoc.Steps.Insert(target, item);
            ReloadQueueGrid(target);
            Preview();
        }

        private void DeleteQueueStep()
        {
            if (busy) return;
            int idx = SelectedStepIndex;
            if (idx < 0 || idx >= queueDoc.Steps.Count) return;
            queueDoc.Steps.RemoveAt(idx);
            ReloadQueueGrid(Math.Max(0, idx - 1));
            Preview();
        }

        private void LoadQueueTemplate(WaveQueueDocument tpl)
        {
            if (busy) return;
            queueDoc = tpl;
            ReloadQueueGrid(0);
            Preview();
            Message("已加载模板：" + tpl.Title);
        }

        private void ImportCsvStep()
        {
            if (busy) return;
            using (var open = new OpenFileDialog { Title = "导入 CSV 扭矩控制点 (time_s,torque_nm)", Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*" })
            {
                if (open.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var step = WaveQueueStep.FromCsvFile(open.FileName, (double)stepSpeedBox.Value);
                    queueDoc.Steps.Add(step);
                    ReloadQueueGrid(queueDoc.Steps.Count - 1);
                    Preview();
                    Message("已从 CSV 导入波形段：" + step.Name + " (" + step.CsvTimes.Length + " 点)");
                }
                catch (Exception ex) { Message("CSV 导入失败 · " + ex.Message, true); }
            }
        }

        private void OpenQueueFile()
        {
            if (busy) return;
            using (var open = new OpenFileDialog { Title = "打开波形队列文件", Filter = "波形队列 (*.xml)|*.xml" })
            {
                if (open.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    queueDoc = WaveQueueDocument.LoadXml(open.FileName);
                    ReloadQueueGrid(0);
                    Preview();
                    Message("已加载波形队列：" + Path.GetFileName(open.FileName));
                }
                catch (Exception ex) { Message("打开队列失败 · " + ex.Message, true); }
            }
        }

        private void SaveQueueFile()
        {
            if (busy) return;
            string path = chooseExport("xml", "WaveQueue-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".xml");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                queueDoc.SaveXml(path);
                Message("已保存波形队列：" + Path.GetFileName(path));
            }
            catch (Exception ex) { Message("保存队列失败 · " + ex.Message, true); }
        }

        private void PreviewIfIdle()
        {
            if (!busy && !showingRecord) chart.PreviewQueue(queueDoc);
        }

        private void Preview()
        {
            if (busy) return;
            showingRecord = false;
            chart.PreviewQueue(queueDoc);
            Message("已更新波形队列预览（总时长 " + queueDoc.TotalDurationS.ToString("0.##", Inv) + " s）。");
            RefreshControls();
        }

        private void ShowRecord()
        {
            if (lastRecord == null || showingRecord) return;
            chart.Observe(lastRecord);
            showingRecord = true;
            RefreshView();
        }

        internal void ShowSimulationResult(TrialRecord result)
        {
            lastRecord = result;
            showingRecord = false;
            ShowRecord();
            Message("模拟完成，可导出 CSV、高清 PNG 和 HTML 报告。");
        }

        private void RefreshPorts()
        {
            if (busy || serial != null) return;
            string selected = ports.SelectedItem as string;
            ports.Items.Clear();
            ports.Items.Add(Offline);
            foreach (string port in enumeratePorts().OrderBy(value => value)) ports.Items.Add(port);
            ports.SelectedItem = selected != null && ports.Items.Contains(selected) ? selected : Offline;
        }

        private bool OfflineSelected
        {
            get { return string.Equals(ports.SelectedItem as string, Offline, StringComparison.Ordinal); }
        }

        private async void ConnectOrDisconnect()
        {
            if (busy || closing) return;
            if (serial != null)
            {
                StopDebugStream();
                serial.Dispose();
                serial = null;
                calibratedBoard = null;
                Message("串口已断开。");
                RefreshControls();
                return;
            }
            if (OfflineSelected) return;
            string name = ports.SelectedItem as string;
            if (string.IsNullOrEmpty(name)) return;
            busy = true;
            Message("正在连接 " + name + " 并读取 V1 板端参数...");
            RefreshControls();
            try
            {
                var board = await Task.Run(() => connectBoard(name));
                serial = board;
                if (board.SupportsLiveStream)
                {
                    var prm = await Task.Run(() => board.ReadV2Params());
                    activeParams = prm;
                    LoadParamsToUi(prm);
                }
                Message("已连接 " + name + " · V1 v" + board.Firmware + (activeParams.LoadedFromFlash ? "（已加载板端 Flash 参数）" : "（使用默认基线参数）"));
            }
            catch (Exception error)
            {
                Message("连接失败 · " + error.Message, true);
            }
            finally
            {
                busy = false;
                RefreshControls();
                if (closing) Close();
            }
        }

        private async void StartTrial()
        {
            if (busy || closing) return;
            StopDebugStream();
            var slices = queueDoc.Compile();
            if (slices.Count == 0)
            {
                Message("请至少勾选一段有效波形。", true);
                return;
            }
            bool simulated = OfflineSelected || serial == null;
            string fw = simulated ? "模拟板 2.0.0" : serial.Firmware;
            var run = new TrialRecord(queueDoc, simulated, fw);
            lastRecord = run;
            showingRecord = true;
            chart.Observe(run);
            var cts = new CancellationTokenSource();
            cancellation = cts;
            busy = true;
            RefreshControls();
            int simDelay = simulatedSampleDelay == null ? 25 : simulatedSampleDelay(queueDoc);
            try
            {
                Message(simulated ? "正在运行离线模拟波形队列..." : "正在运行 V1 实机闭环波形队列...");
                await Task.Run(() => WaveQueueRunner.RunQueue(simulated ? null : serial, activeParams, queueDoc, run, simDelay, cts.Token));
                if (run.Result == "completed") Message("波形队列运行完成，可导出 CSV、高清 PNG 和 HTML 拟合报告。");
                else if (run.Result == "stopped_confirmed") Message("已平稳卸载并停止，可导出已采集数据。");
                else Message(run.Result, true);
            }
            finally
            {
                busy = false;
                cancellation = null;
                cts.Dispose();
                RefreshView();
                RefreshControls();
                if (closing) Close();
            }
        }

        private void StopTrial()
        {
            if (cancellation != null && !cancellation.IsCancellationRequested)
            {
                cancellation.Cancel();
                Message("正在停止并卸载扭矩...");
            }
            StopDebugStream();
            RefreshControls();
        }

        private void EmergencyStopClicked()
        {
            debugStreamingActive = false;
            if (cancellation != null && !cancellation.IsCancellationRequested) cancellation.Cancel();
            if (serial != null)
            {
                Task.Run(() => serial.EmergencyStopNow());
                Message("已发送紧急停止指令（OUT1 与电机立即归零）！", true);
            }
            else
            {
                Message("已触发停止。", true);
            }
            RefreshControls();
        }

        private async void ClearFaultClicked()
        {
            if (serial == null || busy) return;
            try
            {
                await Task.Run(() => serial.ClearBoardFault());
                Message("板端故障已清除，恢复待机。");
            }
            catch (Exception ex) { Message("清除故障失败 · " + ex.Message, true); }
        }

        // Tab 2: Single-step Debug & Auto-Calibration
        private void SetDebugOut1(ushort mv)
        {
            if (busy) return;
            dbgOutMvBox.Value = Math.Min(dbgOutMvBox.Maximum, mv);
            debugTargetMv = mv;
            if (mv == 0 && debugTargetMilliRpm == 0)
            {
                StopDebugStream();
                Message("OUT1 已归零 (0 mV)。");
                return;
            }
            debugStreamingActive = true;
            PumpDebugCommand();
            Message(OfflineSelected || serial == null ? "模拟单步输出 OUT1 = " + mv + " mV" : "实板单步输出 OUT1 = " + mv + " mV");
        }

        private void StartDebugMotor()
        {
            if (busy) return;
            debugTargetMilliRpm = (int)Math.Round((double)dbgMotorRpmBox.Value * 1000.0);
            debugTargetMilliA = (uint)Math.Max(100, Math.Round((double)dbgMotorAmpBox.Value * 1000.0));
            debugStreamingActive = true;
            PumpDebugCommand();
            Message("已启动电机单步点动 (" + dbgMotorRpmBox.Value + " rpm)。");
        }

        private void StopDebugStream()
        {
            debugStreamingActive = false;
            debugTargetMv = 0;
            debugTargetMilliRpm = 0;
            if (serial != null)
            {
                try { serial.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                catch { }
            }
        }

        private void PumpDebugCommand()
        {
            if (!debugStreamingActive) return;
            if (serial != null && serial.Failure == null)
            {
                try
                {
                    serial.SendLiveCommand(new BoardLiveCommand
                    {
                        RunId = 88,
                        Mode = BoardLiveMode.Debug,
                        MotorMilliRpm = debugTargetMilliRpm,
                        MotorLimitMilliA = debugTargetMilliA,
                        DirectDacMilliV = debugTargetMv
                    }, queueTelemetry: false);
                }
                catch (Exception ex)
                {
                    debugStreamingActive = false;
                    Message("单步调试通信异常 · " + ex.Message, true);
                }
            }
        }

        private async void ZeroTorqueClicked()
        {
            if (busy) return;
            if (serial == null)
            {
                prmDynZeroMnm.Value = 0;
                Message("模拟模式下已将扭矩零偏归零。");
                return;
            }
            try
            {
                await Task.Run(() => serial.ZeroTorqueSensor());
                var prm = await Task.Run(() => serial.ReadV2Params());
                activeParams = prm;
                LoadParamsToUi(prm);
                Message("DYN-200 扭矩已一键调零（新零偏 " + prm.DynZeroMilliNm + " mN·m）。");
            }
            catch (Exception ex)
            {
                Message("扭矩调零失败（请确认 DYN-200 已连接且有新鲜读数）· " + ex.Message, true);
            }
        }

        private async void StartAutoCalibration()
        {
            if (busy || closing) return;
            var board = OfflineSelected ? null : serial;
            if (!OfflineSelected && (board == null || !board.SupportsLiveStream || board.Failure != null)) return;
            StopDebugStream();
            double rpm = (double)calRpmBox.Value;
            double currentA = (double)prmMotorLimitA.Value;
            ushort maxMv = (ushort)calMaxMvBox.Value;
            int pts = (int)calPointsBox.Value;
            double holdS = (double)calHoldSecBox.Value;
            calPreviewGrid.Rows.Clear();
            calibratedBoard = null;

            var cts = new CancellationTokenSource();
            cancellation = cts;
            busy = calibrating = true;
            RefreshControls();
            ushort detectedBias = 0;
            try
            {
                calStatusLabel.Text = board == null ? "正在执行模拟扫点。" : "OUT1 保持 0 mV，等待实际转速稳定。";
                Message(calStatusLabel.Text);
                var table = await Task.Run(() => WaveQueueRunner.RunAutoCalibration(
                    board, rpm, currentA, maxMv, pts, holdS,
                    (stepMsg, mv, nm) => BeginInvoke(new Action(() =>
                    {
                        if (!ReferenceEquals(cancellation, cts) || cts.IsCancellationRequested) return;
                        string source = board == null ? "模拟扭矩" : "实测扭矩";
                        calStatusLabel.Text = stepMsg + "：OUT1 = " + mv + " mV → " + source + " = " + nm.ToString("0.###", Inv) + " N·m";
                        calPreviewGrid.Rows.Add(calPreviewGrid.Rows.Count + 1, nm.ToString("0.###", Inv), mv.ToString(Inv));
                    })),
                    cts.Token, out detectedBias));

                cts.Token.ThrowIfCancellationRequested();
                var updated = activeParams.Clone();
                updated.DacBiasMilliV = detectedBias;
                updated.Feedforward = table;
                if (board != null)
                {
                    updated = await Task.Run(() =>
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        return board.ApplyV2Params(updated, false);
                    });
                }
                activeParams = updated;
                LoadParamsToUi(activeParams);
                calibratedBoard = board;
                calStatusLabel.Text = "自动标定完成！已生成 " + table.Length + " 点前馈表（死区偏置 " + detectedBias + " mV），已同步至前馈设置。";
                Message(board == null ? "模拟扫点完成，已生成模拟前馈表。" : "自动扫点标定完成，前馈表已应用到板端 RAM。");
            }
            catch (OperationCanceledException)
            {
                calPreviewGrid.Rows.Clear();
                calStatusLabel.Text = "自动标定已取消。";
                Message("自动标定已停止。");
            }
            catch (Exception ex)
            {
                calPreviewGrid.Rows.Clear();
                calStatusLabel.Text = "本轮标定已作废。" + ex.Message;
                Message("自动标定失败 · " + ex.Message, true);
            }
            finally
            {
                busy = calibrating = false;
                cancellation = null;
                cts.Dispose();
                RefreshControls();
                if (closing) Close();
            }
        }

        private void SaveCalibrationToFlash()
        {
            if (calSaveFlashBtn.Enabled) SaveParamsFromUi(true);
        }

        // Tab 3 & Quick Live Tuning: Parameter Management
        private void LoadParamsToUi(BoardV2Params p)
        {
            syncingParamsUi = true;
            try
            {
                prmDynAddr.Value = ClampDec(p.DynAddress, prmDynAddr);
                string baudStr = p.DynBaud.ToString(Inv);
                prmDynBaud.SelectedItem = prmDynBaud.Items.Contains(baudStr) ? baudStr : "19200";
                prmDynStops.SelectedIndex = p.DynStopBits == 1 ? 0 : 1;
                prmDynDecimals.Value = ClampDec(p.DynDecimals, prmDynDecimals);
                prmDynSign.SelectedIndex = p.DynSign < 0 ? 1 : 0;
                prmDynPollMs.Value = ClampDec(p.DynPollMs, prmDynPollMs);
                prmDynZeroMnm.Value = ClampDec(p.DynZeroMilliNm, prmDynZeroMnm);

                prmCanId.Value = ClampDec(p.CanId, prmCanId);
                prmCanType.SelectedIndex = p.CanReplyType == 1 ? 1 : 0;
                prmMotorLimitA.Value = ClampDec(p.MotorLimitMilliA / 1000m, prmMotorLimitA);
                prmT1Speed.Value = ClampDec(p.Type1SpeedRangeMradS, prmT1Speed);
                prmT1Phase.Value = ClampDec(p.Type1PhaseRangeMilliA, prmT1Phase);

                prmDacRange.SelectedIndex = p.DacRangeMilliV == 5000 ? 1 : 0;
                prmDacLimitMv.Value = ClampDec(p.DacLimitMilliV, prmDacLimitMv);
                prmDacSlewMv.Value = ClampDec(p.DacSlewMilliVPerS, prmDacSlewMv);
                prmDacBiasMv.Value = ClampDec(p.DacBiasMilliV, prmDacBiasMv);
                prmKp.Value = ClampDec(p.KpX100 / 100m, prmKp);
                prmKi.Value = ClampDec(p.KiX100 / 100m, prmKi);
                prmKd.Value = ClampDec(p.KdX100 / 100m, prmKd);

                quickKp.Value = prmKp.Value;
                quickKi.Value = prmKi.Value;
                quickKd.Value = prmKd.Value;
                quickBiasMv.Value = prmDacBiasMv.Value;
                quickSlewMv.Value = prmDacSlewMv.Value;

                ffGrid.Rows.Clear();
                if (p.Feedforward != null)
                {
                    foreach (var pt in p.Feedforward)
                        ffGrid.Rows.Add((pt.TorqueMilliNm / 1000m).ToString("0.###", Inv), pt.MilliV.ToString(Inv));
                }

                chkProtOverload.Checked = (p.ProtectMask & BoardProtectionMask.Overload) != 0;
                prmTripNm.Value = ClampDec(p.TripMilliNm / 1000m, prmTripNm);
                chkProtOvertemp.Checked = (p.ProtectMask & BoardProtectionMask.Overtemp) != 0;
                prmMotorTripC.Value = ClampDec(p.MotorTripCentiC / 100m, prmMotorTripC);
                prmNtcTripC.Value = ClampDec(p.NtcTripCentiC / 100m, prmNtcTripC);
                chkProtBus.Checked = (p.ProtectMask & BoardProtectionMask.BusPower) != 0;
                prmBusMinV.Value = ClampDec(p.BusMinMilliV / 1000m, prmBusMinV);
                prmBusMaxV.Value = ClampDec(p.BusMaxMilliV / 1000m, prmBusMaxV);
                prmBusMaxA.Value = ClampDec(p.BusMaxMilliA / 1000m, prmBusMaxA);
                chkProtTorqueStale.Checked = (p.ProtectMask & BoardProtectionMask.TorqueStale) != 0;
                prmTorqueAgeMs.Value = ClampDec(p.TorqueMaxAgeMs, prmTorqueAgeMs);
                chkProtMotorStale.Checked = (p.ProtectMask & BoardProtectionMask.MotorStale) != 0;
                prmMotorAgeMs.Value = ClampDec(p.MotorMaxAgeMs, prmMotorAgeMs);
                chkProtDacMismatch.Checked = (p.ProtectMask & BoardProtectionMask.DacMismatch) != 0;
                prmDacMismatchMv.Value = ClampDec(p.DacMismatchMilliV, prmDacMismatchMv);

                prmStatusLabel.Text = p.LoadedFromFlash ? "状态：已与板端内部 Flash 参数同步" : "状态：当前为 RAM / 默认参数";
            }
            finally { syncingParamsUi = false; }
        }

        private BoardV2Params CaptureParamsFromUi()
        {
            ffGrid.EndEdit();
            var p = new BoardV2Params
            {
                DynAddress = (byte)prmDynAddr.Value,
                DynBaud = uint.Parse(Convert.ToString(prmDynBaud.SelectedItem ?? "19200", Inv), Inv),
                DynStopBits = (byte)(prmDynStops.SelectedIndex == 0 ? 1 : 2),
                DynDecimals = (byte)prmDynDecimals.Value,
                DynSign = (sbyte)(prmDynSign.SelectedIndex == 1 ? -1 : 1),
                DynPollMs = (ushort)prmDynPollMs.Value,
                DynZeroMilliNm = (int)prmDynZeroMnm.Value,
                CanId = (ushort)prmCanId.Value,
                CanReplyType = (byte)(prmCanType.SelectedIndex == 1 ? 1 : 3),
                MotorLimitMilliA = (uint)Math.Round(prmMotorLimitA.Value * 1000m),
                Type1SpeedRangeMradS = (ushort)prmT1Speed.Value,
                Type1PhaseRangeMilliA = (ushort)prmT1Phase.Value,
                DacRangeMilliV = (ushort)(prmDacRange.SelectedIndex == 1 ? 5000 : 10000),
                DacLimitMilliV = (ushort)prmDacLimitMv.Value,
                DacSlewMilliVPerS = (uint)prmDacSlewMv.Value,
                DacBiasMilliV = (ushort)prmDacBiasMv.Value,
                KpX100 = (uint)Math.Round(prmKp.Value * 100m),
                KiX100 = (uint)Math.Round(prmKi.Value * 100m),
                KdX100 = (uint)Math.Round(prmKd.Value * 100m),
                TripMilliNm = (uint)Math.Round(prmTripNm.Value * 1000m),
                MotorTripCentiC = (short)Math.Round(prmMotorTripC.Value * 100m),
                NtcTripCentiC = (short)Math.Round(prmNtcTripC.Value * 100m),
                BusMinMilliV = (uint)Math.Round(prmBusMinV.Value * 1000m),
                BusMaxMilliV = (uint)Math.Round(prmBusMaxV.Value * 1000m),
                BusMaxMilliA = (uint)Math.Round(prmBusMaxA.Value * 1000m),
                TorqueMaxAgeMs = (ushort)prmTorqueAgeMs.Value,
                MotorMaxAgeMs = (ushort)prmMotorAgeMs.Value,
                DacMismatchMilliV = (ushort)prmDacMismatchMv.Value
            };

            BoardProtectionMask mask = BoardProtectionMask.None;
            if (chkProtOverload.Checked) mask |= BoardProtectionMask.Overload;
            if (chkProtOvertemp.Checked) mask |= BoardProtectionMask.Overtemp;
            if (chkProtBus.Checked) mask |= BoardProtectionMask.BusPower;
            if (chkProtTorqueStale.Checked) mask |= BoardProtectionMask.TorqueStale;
            if (chkProtMotorStale.Checked) mask |= BoardProtectionMask.MotorStale;
            if (chkProtDacMismatch.Checked) mask |= BoardProtectionMask.DacMismatch;
            p.ProtectMask = mask;

            var ffList = new List<FeedforwardPoint>();
            foreach (DataGridViewRow row in ffGrid.Rows)
            {
                if (row.IsNewRow) continue;
                double nm;
                ushort mv;
                if (!double.TryParse(Convert.ToString(row.Cells[0].Value, Inv), NumberStyles.Float, Inv, out nm) || nm <= 0 ||
                    !ushort.TryParse(Convert.ToString(row.Cells[1].Value, Inv), NumberStyles.Integer, Inv, out mv))
                    throw new ArgumentException("前馈表每一行需填写正扭矩 (N·m) 和有效电压 (mV)。");
                ffList.Add(new FeedforwardPoint((uint)Math.Round(nm * 1000.0), Math.Min(p.DacRangeMilliV, mv)));
            }
            p.Feedforward = ffList
                .GroupBy(x => x.TorqueMilliNm)
                .Select(g => g.Last())
                .OrderBy(x => x.TorqueMilliNm)
                .Take(BoardV2Params.MaxFeedforwardPoints)
                .ToArray();
            return p;
        }

        private async void ApplyQuickTuningLive()
        {
            if (syncingParamsUi || calibrating || positionRunning) return;
            prmKp.Value = quickKp.Value;
            prmKi.Value = quickKi.Value;
            prmKd.Value = quickKd.Value;
            prmDacBiasMv.Value = quickBiasMv.Value;
            prmDacSlewMv.Value = quickSlewMv.Value;
            try
            {
                var p = CaptureParamsFromUi();
                activeParams = p;
                if (serial != null && serial.SupportsLiveStream)
                {
                    var verified = await Task.Run(() => serial.ApplyV2Params(p, false));
                    activeParams = verified;
                    Message("在线微调参数 (Kp=" + quickKp.Value + ", Ki=" + quickKi.Value + ", Kd=" + quickKd.Value + ") 已实时写入板卡生效！");
                }
                else
                {
                    Message("在线微调参数已更新到模拟控制器。");
                }
            }
            catch (Exception ex) { Message("在线调参失败 · " + ex.Message, true); }
        }

        private async void ReadParamsFromBoardClicked()
        {
            if (busy || serial == null) return;
            try
            {
                var p = await Task.Run(() => serial.ReadV2Params());
                activeParams = p;
                LoadParamsToUi(p);
                Message("已从 V1 板卡读取当前参数。");
            }
            catch (Exception ex) { Message("读取板卡参数失败 · " + ex.Message, true); }
        }

        private async void SaveParamsFromUi(bool persistToFlash)
        {
            if (calibrating || positionRunning) return;
            if (busy && persistToFlash)
            {
                Message("运行期间仅支持 RAM 实时调参；请先停止运行再写入板端 Flash。", true);
                return;
            }
            try
            {
                var p = CaptureParamsFromUi();
                activeParams = p;
                if (serial != null && serial.SupportsLiveStream)
                {
                    var verified = await Task.Run(() => serial.ApplyV2Params(p, persistToFlash));
                    activeParams = verified;
                    LoadParamsToUi(verified);
                    Message(persistToFlash ? "参数已永久保存到 V1 板端内部 Flash 并读回校验一致！" : "参数已应用到 V1 板卡 RAM 并立即生效！");
                }
                else
                {
                    if (persistToFlash) activeParams.Flags |= 1;
                    LoadParamsToUi(activeParams);
                    Message(persistToFlash ? "参数已保存到模拟板存储。" : "参数已应用到模拟板。");
                }
            }
            catch (Exception ex) { Message("参数写入失败 · " + ex.Message, true); }
        }

        private void ResetDefaultParamsClicked()
        {
            if (calibrating || positionRunning) return;
            calibratedBoard = null;
            activeParams = new BoardV2Params();
            LoadParamsToUi(activeParams);
            Message("已恢复默认基线参数（可点击「应用到板卡」或「永久保存到板端 Flash」）。");
        }

        private void AddFeedforwardRow()
        {
            if (ffGrid.Rows.Count >= BoardV2Params.MaxFeedforwardPoints)
            {
                Message("前馈表最多支持 11 个标定点。", true);
                return;
            }
            double nextNm = (ffGrid.Rows.Count + 1) * 3.0;
            ushort nextMv = (ushort)Math.Min(10000, (ffGrid.Rows.Count + 1) * 500);
            ffGrid.Rows.Add(nextNm.ToString("0.#", Inv), nextMv.ToString(Inv));
        }

        private void DeleteFeedforwardRow()
        {
            if (ffGrid.CurrentRow != null && !ffGrid.CurrentRow.IsNewRow)
                ffGrid.Rows.Remove(ffGrid.CurrentRow);
        }

        private void OnTimerTick()
        {
            if (debugStreamingActive && !busy) PumpDebugCommand();
            RefreshView();
        }

        private void RefreshView()
        {
            if (showingRecord && lastRecord != null)
            {
                chart.UpdateSamples();
                var stats = lastRecord.Summarize();
                trackingStatsLabel.Text = "实时拟合统计 · 样本: " + stats.ValidTorqueSamples +
                    "   平均绝对误差 (MAE): " + stats.MaeNm.ToString("0.000", Inv) + " N·m" +
                    "   均方根误差 (RMSE): " + stats.RmseNm.ToString("0.000", Inv) + " N·m" +
                    "   最大误差: " + stats.MaxAbsErrorNm.ToString("0.000", Inv) + " N·m" +
                    "   当前偏差: " + stats.LatestErrorNm.ToString("+0.000;-0.000;0.000", Inv) + " N·m";
            }

            if (serial != null)
            {
                var current = serial.Latest;
                if (current.HasValue)
                {
                    var s = current.Value;
                    string tqStr = s.TorqueAgeMs < 1000 ? (s.TorqueMilliNm / 1000.0).ToString("0.000", Inv) + " N·m" : "未接/待机";
                    string rpmStr = s.MotorAgeMs < 1000 ? (s.SpeedMilliRpm / 1000.0).ToString("0.0", Inv) + " rpm" : "未接/待机";
                    string ampStr = s.MotorAgeMs < 1000 ? (s.MotorCurrentMilliA / 1000.0).ToString("0.00", Inv) + " A" : "—";
                    string outCmd = (s.DacCommandMilliV / 1000.0).ToString("0.000", Inv) + " V";
                    string outRead = s.DacAgeMs <= 100 ? (s.DacMeasuredMilliV / 1000.0).ToString("0.000", Inv) + " V" : "—";
                    string busStr = s.PowerAgeMs <= 200 ? (s.BusMilliV / 1000.0).ToString("0.00", Inv) + " V / " + (s.BusCurrentMilliA / 1000.0).ToString("0.00", Inv) + " A" : "—";
                    string ntcStr = s.NtcAgeMs <= 200 ? (s.NtcCentiC / 100.0).ToString("0.1", Inv) + " °C" : "—";

                    liveReadout.Text = "扭矩: " + tqStr + "  |  转速: " + rpmStr + " (" + ampStr + ")  |  OUT1 指令/回采: " + outCmd + " / " + outRead +
                        "  |  48V母线: " + busStr + "  |  板温: " + ntcStr + "  |  阶段: " + StageText(s.Stage) +
                        (s.Fault == BoardFault.None ? "" : " [故障: " + s.Fault + "]");
                    dbgReadoutLabel.Text = "实板实时回采 → OUT1 指令: " + s.DacCommandMilliV + " mV  |  MCP3204 实测回采: " + s.DacMeasuredMilliV +
                        " mV  |  DYN-200 扭矩: " + tqStr + "  |  母线: " + busStr;
                }
            }
            else if (showingRecord && chart.LastSample != null)
            {
                var last = chart.LastSample;
                liveReadout.Text = "模拟读数 → 扭矩: " + Read(last.ActualNm, "N·m") + "  |  转速: " + Read(last.ActualRpm, "rpm") +
                    "  |  OUT1: " + Read(last.OutReadV, "V") + "  |  相电流: " + Read(last.MotorA, "A") +
                    "  |  母线: " + Read(last.BusV, "V") + "  |  板温: " + Read(last.BoardC, "°C");
            }
            else
            {
                liveReadout.Text = "离线模拟待命：可自由编辑左侧波形队列并点击「开始试验」，或切换 COM12 连接 V1 实板。";
            }
            RefreshControls();
        }

        private void RefreshControls()
        {
            ports.Enabled = !busy && serial == null;
            scan.Enabled = !busy && serial == null;
            connect.Enabled = !busy && (serial != null || (!OfflineSelected && ports.SelectedItem != null));
            connect.Text = serial == null ? "连接" : "断开";

            var latest = serial == null ? null : serial.Latest;
            bool hasFault = latest.HasValue && latest.Value.Fault != BoardFault.None;
            clearFaultBtn.Enabled = !busy && latest.HasValue;
            estopBtn.Enabled = busy || debugStreamingActive || serial != null;

            bool realCalibrationReady = serial != null && serial.SupportsLiveStream && serial.Failure == null && !hasFault;
            calStartBtn.Enabled = !busy && (OfflineSelected || realCalibrationReady);
            calSaveFlashBtn.Enabled = !busy && realCalibrationReady && ReferenceEquals(serial, calibratedBoard) &&
                latest.HasValue && latest.Value.Stage == BoardStage.Idle;
            prmApplyRamBtn.Enabled = prmDefaultBtn.Enabled = liveApplyPidBtn.Enabled = !calibrating && !positionRunning;
            RefreshPositionControls();

            start.Enabled = !busy && (OfflineSelected || (serial != null && serial.Failure == null && !hasFault));
            start.Text = OfflineSelected ? "开始模拟" : "开始实机";
            stop.Enabled = busy || debugStreamingActive;
            preview.Enabled = !busy;
            saveCsv.Enabled = !busy && lastRecord != null;
            savePng.Enabled = !busy && lastRecord != null;
            saveHtml.Enabled = !busy && lastRecord != null;
            history.Enabled = !busy && !showingRecord && lastRecord != null;

            connectionState.ForeColor = (OfflineSelected || (serial != null && serial.Failure == null && !hasFault)) ? Teal : Danger;
            connectionState.Text = OfflineSelected ? "当前模式：离线模拟 · 全部波形队列与参数可直接运行" :
                serial == null ? "当前模式：串口未连接（请选择 COM12 并点击连接）" :
                serial.Failure != null ? "连接异常：" + serial.Failure :
                hasFault ? "V1 v" + serial.Firmware + " · 故障锁存 (" + latest.Value.Fault + ") · 请点击右侧「清除故障」" :
                "已连接 V1 v" + serial.Firmware + " · 实时流式控制就绪（无参数锁死，板载 K2 键随时可停机）";
        }

        private static string StageText(BoardStage stage)
        {
            switch (stage)
            {
                case BoardStage.Idle: return "待机";
                case BoardStage.SpinUp: return "升速";
                case BoardStage.Stabilizing: return "稳速";
                case BoardStage.Loading: return "加载";
                case BoardStage.Holding: return "保持";
                case BoardStage.Unloading: return "卸载";
                case BoardStage.Stopping: return "停稳检查";
                case BoardStage.Complete: return "已停稳";
                case BoardStage.FaultLatched: return "故障锁存";
                case BoardStage.DebugOpen: return "单步开环调试";
                case BoardStage.LiveTrack: return "实时曲线闭环跟踪";
                default: return stage.ToString();
            }
        }

        private static string Read(double? value, string unit)
        {
            return value.HasValue ? value.Value.ToString("0.##", Inv) + " " + unit : "—";
        }

        private void SaveCsv() { Export("csv", file => TrialCsv.Export(file, lastRecord)); }
        private void SavePng() { Export("png", chart.Export); }
        private void SaveHtml() { Export("html", file => TrialHtmlReport.Export(file, lastRecord)); }

        private void Export(string extension, Action<string> save)
        {
            if (lastRecord == null || busy) return;
            string file = chooseExport(extension, "JointBench-" + lastRecord.TrialId + "." + extension);
            if (string.IsNullOrEmpty(file)) return;
            try { save(file); Message("已导出 " + Path.GetFileName(file)); }
            catch (Exception error) { Message("导出失败 · " + error.Message, true); }
        }

        private string ChooseExport(string extension, string name)
        {
            using (var dialog = new SaveFileDialog
            {
                Filter = extension.ToUpperInvariant() + " 文件|*." + extension,
                DefaultExt = extension,
                AddExtension = true,
                FileName = name
            })
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
        }

        private void Message(string message, bool error = false)
        {
            status.Text = message;
            status.ForeColor = error ? Danger : Muted;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy)
            {
                e.Cancel = true;
                closing = true;
                StopTrial();
                return;
            }
            StopDebugStream();
            timer.Stop();
            timer.Dispose();
            if (serial != null) serial.Dispose();
            base.OnFormClosing(e);
        }

        // UI Layout helpers
        private static decimal ClampDec(decimal val, NumericUpDown box)
        {
            return Math.Max(box.Minimum, Math.Min(box.Maximum, val));
        }

        private static Label TextLabel(string text, float size, bool bold = false)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Margin = Padding.Empty,
                ForeColor = bold ? Ink : Muted,
                Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular)
            };
        }

        private static ComboBox Selector()
        {
            return new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Ink
            };
        }

        private static NumericUpDown Number(decimal min, decimal max, decimal value, int decimals)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = value,
                DecimalPlaces = decimals,
                Increment = decimals == 0 ? 1 : (decimals == 1 ? 0.5m : 0.1m),
                TextAlign = HorizontalAlignment.Right,
                ForeColor = Ink,
                BorderStyle = BorderStyle.FixedSingle
            };
        }

        private static Button Command(string text, Action click, AntdUI.TTypeMini kind = AntdUI.TTypeMini.Default, int width = 94)
        {
            var button = new Button
            {
                Text = text,
                AccessibleName = text,
                Type = kind,
                Width = width,
                Height = 32,
                Radius = 6,
                BorderWidth = kind == AntdUI.TTypeMini.Default ? 1 : 0,
                WaveSize = 0,
                Margin = new Padding(0, 0, 5, 0),
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };
            button.Click += delegate { click(); };
            return button;
        }

        private static void AddInlineField(FlowLayoutPanel panel, string caption, Control control, int width)
        {
            var lbl = TextLabel(caption, 9f);
            lbl.Margin = new Padding(4, 8, 3, 0);
            control.Width = width;
            control.Margin = new Padding(0, 4, 6, 0);
            panel.Controls.Add(lbl);
            panel.Controls.Add(control);
        }

        private static void AddGridPair(TableLayoutPanel grid, int row, int colOffset, string label1, Control c1, string label2, Control c2)
        {
            var l1 = TextLabel(label1, 8.8f);
            l1.Padding = new Padding(0, 6, 0, 0);
            c1.Dock = DockStyle.Fill;
            c1.Margin = new Padding(0, 3, 8, 3);
            var l2 = TextLabel(label2, 8.8f);
            l2.Padding = new Padding(0, 6, 0, 0);
            c2.Dock = DockStyle.Fill;
            c2.Margin = new Padding(0, 3, 0, 3);
            grid.Controls.Add(l1, colOffset, row);
            grid.Controls.Add(c1, colOffset + 1, row);
            grid.Controls.Add(l2, colOffset + 2, row);
            grid.Controls.Add(c2, colOffset + 3, row);
        }

        private static void AddSectionHeader(TableLayoutPanel grid, int row, string title)
        {
            var lbl = TextLabel(title, 10f, true);
            lbl.ForeColor = Teal;
            lbl.Padding = new Padding(0, 6, 0, 0);
            grid.Controls.Add(lbl, 0, row);
            grid.SetColumnSpan(lbl, 2);
        }

        private static void AddRowField(TableLayoutPanel grid, int row, string caption, Control input)
        {
            var lbl = TextLabel(caption, 9f);
            lbl.Padding = new Padding(0, 5, 0, 0);
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(lbl, 0, row);
            grid.Controls.Add(input, 1, row);
        }
    }
}
