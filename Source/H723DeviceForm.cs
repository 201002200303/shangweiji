using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class H723DeviceForm : Form
    {
        private static readonly Color Blue = Color.FromArgb(25, 91, 199);
        private static readonly Color Red = Color.FromArgb(220, 38, 38);
        private static readonly Color Ink = Color.FromArgb(28, 45, 67);
        private static readonly Color Muted = Color.FromArgb(77, 96, 119);
        private static readonly Color Line = Color.FromArgb(226, 232, 240);

        readonly H723Connection board;
        readonly DataGridView settings = Grid("参数（协议单位）", "值"), ff = Grid("扭矩 mN·m", "OUT1 mV");
        readonly CheckedListBox mask = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BorderStyle = BorderStyle.None };
        readonly Label status = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 38, Padding = new Padding(16, 0, 16, 0), TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White, ForeColor = Ink };
        readonly Label liveMeter = new Label { AutoSize = true, Text = "待机 · DYN-200 -- N·m · OUT1 -- mV", Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold), ForeColor = Blue };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };
        readonly NumericUpDown rpm = Number(-10000, 10000, 10, 1), current = Number(0.5m, 6553, 10, 2), outMv = Number(0, 10000, 0, 0);
        readonly NumericUpDown maxNm = Number(.1m, 100000, 12, 1), maxMv = Number(1, 10000, 5000, 0), stepMv = Number(1, 10000, 150, 0);
        readonly NumericUpDown settle = Number(0, 60000, 500, 0), sampleMs = Number(10, 60000, 300, 0);
        readonly CheckBox autoSaveFlash = new CheckBox { Text = "标定完成后自动写入 Flash", Checked = true, AutoSize = true, ForeColor = Ink };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        BoardV2Params baseline;
        CancellationTokenSource cancellation;
        bool debug, closeAfterSweep, stepCustom;
        uint debugOwner;

        public H723DeviceForm(H723Connection connection)
        {
            board = connection;
            Text = "H723 设备调试与参数 · 上位机 v" + Application.ProductVersion + " · 固件 v" + board.Features.Version;
            Size = new Size(920, 720);
            MinimumSize = new Size(720, 520);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = UiKit.Background;

            tabs.Name = "deviceTabs";
            rpm.Name = "debugRpm"; current.Name = "debugCurrent"; outMv.Name = "debugOutMv";
            maxNm.Name = "calibMaxNm"; maxMv.Name = "calibMaxMv"; stepMv.Name = "calibStepMv";
            settle.Name = "calibSettleMs"; sampleMs.Name = "calibSampleMs";

            // Auto-adapt step size for target torque unless user manually edits stepMv
            maxNm.ValueChanged += (s, e) => { if (!stepCustom) stepMv.Value = maxNm.Value <= 15m ? 150m : 250m; };
            stepMv.ValueChanged += (s, e) => { if (stepMv.Focused) stepCustom = true; };

            var debugPage = Page("标定与调试");
            var root = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), BackColor = UiKit.Background };
            debugPage.Controls.Add(root);

            // Card 1: Simplified Bidirectional Calibration
            var calCard = Card("一键正反转自动标定", "只需设置目标扭矩与限流；达到目标扭矩后自动停扫并生成 11 点前馈表", 850);
            calCard.Controls.Add(Row("目标最大扭矩 N·m", maxNm, "相电流上限 A", current));
            var advPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false, Margin = new Padding(0, 4, 0, 4) };
            advPanel.Controls.Add(Row("标定转速 rpm", rpm, "最大扫描电压 mV", maxMv));
            advPanel.Controls.Add(Row("电压步长 mV", stepMv, "稳定 ms", settle, "采样 ms", sampleMs));
            var advToggle = FlatButton("▸ 展开高级扫描参数（转速 / 步长 / 稳态窗口）", false);
            advToggle.Width = 380;
            advToggle.Click += (s, e) =>
            {
                advPanel.Visible = !advPanel.Visible;
                advToggle.Text = advPanel.Visible ? "▾ 收起高级扫描参数" : "▸ 展开高级扫描参数（转速 / 步长 / 稳态窗口）";
            };
            var calBtn = Named(FlatButton("开始正反转标定", true), "btnCalibrate");
            calBtn.Click += delegate { StartCalibration(); };
            var saveFfBtn = Named(FlatButton("保存前馈表到 Flash", false), "btnSaveFf");
            saveFfBtn.Click += delegate { Save(true); };
            calCard.Controls.Add(Row(calBtn, saveFfBtn, autoSaveFlash));
            calCard.Controls.Add(advToggle);
            calCard.Controls.Add(advPanel);
            calCard.Controls.Add(liveMeter);
            root.Controls.Add(calCard);

            // Card 2: Single-step Debug & Quick Diagnostics
            var dbgCard = Card("单步调试与快捷诊断", "无外载联调、OUT1 模拟输出验证与传感器调零", 850);
            var applyVoltBtn = Named(FlatButton("施加电压", false), "btnApplyVolt");
            applyVoltBtn.Click += delegate { StartDebug(false); };
            var jogBtn = Named(FlatButton("点动电机", false), "btnJog");
            jogBtn.Click += delegate { StartDebug(true); };
            var zeroBtn = Named(FlatButton("DYN-200 调零", false), "btnZeroTorque");
            zeroBtn.Click += delegate { Guard(() => { IdleRequired(); board.ZeroTorque(); LoadParams(); Report("调零完成"); }); };
            var rangeBtn = Named(FlatButton("E0 1C 相电流量程", false), "btnReadRange");
            rangeBtn.Click += delegate { Guard(ReadRange); };
            var clrBtn = Named(FlatButton("清除故障", false), "btnClearFault");
            clrBtn.Click += delegate { Guard(() => { IdleRequired(); board.ClearFault(); Report("已清除故障"); }); };
            dbgCard.Controls.Add(Row("OUT1 mV", outMv, applyVoltBtn, jogBtn));
            dbgCard.Controls.Add(Row(zeroBtn, rangeBtn, clrBtn));
            root.Controls.Add(dbgCard);

            // Page 2: Device Params / Flash
            var paramsPage = Page("设备参数 / Flash");
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 490, BackColor = UiKit.Background };
            split.Panel1.Padding = new Padding(8);
            split.Panel2.Padding = new Padding(8);
            var maskCard = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(12) };
            maskCard.Controls.Add(mask);
            maskCard.Controls.Add(new Label { Text = "可选安全联锁（默认全关，靠人工急停）", Dock = DockStyle.Top, Height = 28, Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold), ForeColor = Ink });
            split.Panel1.Controls.Add(settings);
            split.Panel2.Controls.Add(maskCard);
            paramsPage.Controls.Add(split);
            foreach (BoardProtectionMask flag in Enum.GetValues(typeof(BoardProtectionMask)))
                if (flag != BoardProtectionMask.None) mask.Items.Add(flag);
            settings.Columns[0].ReadOnly = true;

            // Page 3: 11-pt Feedforward Table
            var ffPage = Page("11 点前馈表");
            ffPage.Padding = new Padding(12);
            ff.AllowUserToAddRows = ff.AllowUserToDeleteRows = true;
            settings.Name = "deviceParameters"; mask.Name = "protectionMask"; status.Name = "deviceStatus";
            ffPage.Controls.Add(ff);

            // Bottom Action Bar
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, BackColor = Color.White, Padding = new Padding(14, 10, 14, 10) };
            var readBtn = Named(FlatButton("读取板卡", false), "btnReadParams");
            readBtn.Click += delegate { Guard(() => { IdleRequired(); LoadParams(); }); };
            var ramBtn = Named(FlatButton("应用到 RAM", false), "btnApplyRam");
            ramBtn.Click += delegate { Guard(() => Save(false)); };
            var flashBtn = Named(FlatButton("写入 Flash", true), "btnWriteFlash");
            flashBtn.Click += delegate { Guard(() => Save(true)); };
            var estopBtn = Named(DangerButton("急停 / 零输出"), "btnEstop");
            estopBtn.Click += delegate { Guard(Stop); };
            actions.Controls.AddRange(new Control[] { readBtn, ramBtn, flashBtn, estopBtn });

            Controls.Add(tabs);
            Controls.Add(actions);
            Controls.Add(status);

            timer.Tick += (s, e) => Guard(() =>
            {
                if (debug) board.SendDebug(debugOwner, debugMotor ? (double)rpm.Value : 0, (double)current.Value, debugMotor ? (ushort)0 : (ushort)outMv.Value);
                ShowLatest();
            });
            Shown += (s, e) => { Guard(LoadParams); timer.Start(); };
            FormClosing += (s, e) =>
            {
                timer.Stop();
                if (cancellation != null)
                {
                    closeAfterSweep = true; e.Cancel = true; cancellation.Cancel();
                }
                else if (debug)
                {
                    debug = false;
                    Guard(() => board.StopIfOwned(debugOwner));
                }
            };
            FormClosed += (s, e) => timer.Dispose();
        }

        bool debugMotor;

        void IdleRequired()
        {
            if (debug || cancellation != null) throw new InvalidOperationException("请先停止当前调试或标定。");
        }

        TabPage Page(string text)
        {
            var p = new TabPage(text) { BackColor = UiKit.Background };
            tabs.TabPages.Add(p);
            return p;
        }

        static FlowLayoutPanel Card(string title, string subtitle, int width)
        {
            var card = new FlowLayoutPanel
            {
                AutoSize = true,
                MinimumSize = new Size(width, 0),
                MaximumSize = new Size(width, 0),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.White,
                Padding = new Padding(16, 10, 16, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            card.Controls.Add(new Label { AutoSize = true, Text = title, Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold), ForeColor = Ink, Margin = new Padding(0, 0, 0, 2) });
            card.Controls.Add(new Label { AutoSize = true, Text = subtitle, Font = new Font("Microsoft YaHei UI", 9f), ForeColor = Muted, Margin = new Padding(0, 0, 0, 6) });
            return card;
        }

        static FlowLayoutPanel Row(params object[] items)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 6) };
            foreach (var item in items)
            {
                if (item is string)
                    row.Controls.Add(new Label { AutoSize = true, Text = (string)item, Margin = new Padding(0, 8, 8, 0), ForeColor = Muted });
                else
                    row.Controls.Add((Control)item);
            }
            return row;
        }

        static DataGridView Grid(string a, string b)
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                GridColor = Line,
                EnableHeadersVisualStyles = false
            };
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            g.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            g.ColumnHeadersHeight = 32;
            g.RowTemplate.Height = 28;
            g.Columns.Add(a, a); g.Columns.Add(b, b);
            return g;
        }

        static NumericUpDown Number(decimal min, decimal max, decimal value, int decimals)
        {
            return new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals,
                Width = 98, Margin = new Padding(0, 4, 16, 0), BorderStyle = BorderStyle.FixedSingle
            };
        }

        static Button FlatButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(100, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Blue : Color.FromArgb(241, 245, 249),
                ForeColor = primary ? Color.White : Ink,
                Padding = new Padding(10, 4, 10, 4),
                Margin = new Padding(0, 2, 10, 2),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = primary ? Blue : Line;
            b.FlatAppearance.BorderSize = 1;
            return b;
        }

        static Button DangerButton(string text)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(110, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Red,
                ForeColor = Color.White,
                Padding = new Padding(10, 4, 10, 4),
                Margin = new Padding(0, 2, 10, 2),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Red;
            return b;
        }

        void Guard(Action op)
        {
            try { op(); }
            catch (Exception ex) { if (debug) { debug = false; try { board.StopIfOwned(debugOwner); } catch { } } Report(ex.Message); }
        }

        static Button Named(Button button, string name) { button.Name = name; return button; }
        void Report(string s) { if (!IsDisposed) status.Text = s; }

        void ShowLatest()
        {
            var reading = board.Latest;
            if (!reading.HasValue) return;
            var s = reading.Value;
            liveMeter.Text = string.Format("{0} · 转速 {1:0.0} rpm · DYN-200 {2:0.00} N·m · 相电流 {3:0.00} A · OUT1 {4}/{5} mV",
                s.Stage, s.SpeedMilliRpm / 1000.0, s.TorqueMilliNm / 1000.0, s.MotorCurrentMilliA / 1000.0, s.DacCommandMilliV, s.DacMeasuredMilliV);
            if (debug)
                Report(string.Format("{0} · {1:0.00} rpm · DYN {2:0.000} N·m · OUT1 {3}/{4} mV", s.Stage, s.SpeedMilliRpm / 1000.0, s.TorqueMilliNm / 1000.0, s.DacCommandMilliV, s.DacMeasuredMilliV));
        }

        void StartDebug(bool motor)
        {
            IdleRequired();
            debugOwner = board.BeginRun();
            debug = true; debugMotor = motor;
            board.SendDebug(debugOwner, motor ? (double)rpm.Value : 0, (double)current.Value, motor ? (ushort)0 : (ushort)outMv.Value);
        }

        void Stop()
        {
            debug = false;
            if (cancellation != null) cancellation.Cancel();
            board.Stop();
            Report("已发送 Idle / 零电流 / OUT1 归零");
        }

        void ReadRange()
        {
            IdleRequired();
            var r = board.PhaseRange();
            Report(string.Format("E0 1C · {0:0.###} 至 {1:0.###} A · 样本年龄 {2} ms", r.MinMilliA / 1000.0, r.MaxMilliA / 1000.0, r.AgeMs));
        }

        static IEnumerable<FieldInfo> EditableFields()
        {
            return typeof(BoardV2Params).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.Name != "ProtectMask" && f.Name != "Feedforward" && f.Name != "BootId" && f.Name != "Flags");
        }

        void LoadParams()
        {
            baseline = board.ReadParams();
            settings.Rows.Clear();
            foreach (var field in EditableFields()) settings.Rows.Add(field.Name, Convert.ToString(field.GetValue(baseline), CultureInfo.InvariantCulture));
            for (int i = 0; i < mask.Items.Count; i++) mask.SetItemChecked(i, (baseline.ProtectMask & (BoardProtectionMask)mask.Items[i]) != 0);
            ShowTable(baseline.Feedforward);
            Report(string.Format("已读取设备参数 · {0} 个前馈点 · {1}", baseline.Feedforward.Length, baseline.LoadedFromFlash ? "Flash 已加载" : "当前 RAM 参数"));
        }

        void ShowTable(FeedforwardPoint[] points) { ff.Rows.Clear(); foreach (var pt in points) ff.Rows.Add(pt.TorqueMilliNm, pt.MilliV); }

        void Save(bool flash)
        {
            IdleRequired();
            if (baseline == null) throw new InvalidOperationException("请先读取参数。");
            var p = baseline.Clone();
            settings.EndEdit(); ff.EndEdit();
            foreach (DataGridViewRow row in settings.Rows)
            {
                var field = typeof(BoardV2Params).GetField((string)row.Cells[0].Value);
                field.SetValue(p, Convert.ChangeType(row.Cells[1].Value, field.FieldType, CultureInfo.InvariantCulture));
            }
            var points = new List<FeedforwardPoint>();
            foreach (DataGridViewRow row in ff.Rows)
                if (!row.IsNewRow) points.Add(new FeedforwardPoint(uint.Parse(Convert.ToString(row.Cells[0].Value)), ushort.Parse(Convert.ToString(row.Cells[1].Value))));
            p.Feedforward = points.ToArray(); p.ProtectMask = BoardProtectionMask.None;
            foreach (BoardProtectionMask flag in mask.CheckedItems) p.ProtectMask |= flag;
            baseline = board.ApplyParams(p, flash);
            Report(flash ? "已写入 Flash 并读回核对" : "已应用到 RAM 并读回核对");
        }

        async void StartCalibration()
        {
            try
            {
                IdleRequired();
                var sweep = new H723Calibration
                {
                    SpeedRpm = Math.Abs((double)rpm.Value),
                    CurrentA = (double)current.Value,
                    MaxTorqueNm = (double)maxNm.Value,
                    MaxMv = (ushort)maxMv.Value,
                    StepMv = (ushort)stepMv.Value,
                    SettleMs = (int)settle.Value,
                    SampleMs = (int)sampleMs.Value
                };
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                try
                {
                    var progress = new Progress<string>(Report);
                    var points = await Task.Run(() => sweep.Measure(board, ((IProgress<string>)progress).Report, token));
                    if (!IsDisposed)
                    {
                        ShowTable(points);
                        tabs.SelectedIndex = 2;
                        if (autoSaveFlash.Checked && baseline != null)
                        {
                            cancellation.Dispose(); cancellation = null;
                            Save(true);
                            Report("双向扫点完成并已自动写入 Flash（" + points.Length + " 个前馈点）。");
                        }
                        else
                        {
                            Report("双向扫点完成。可写入 Flash 保存 " + points.Length + " 点前馈表。");
                        }
                    }
                }
                finally { if (cancellation != null) { cancellation.Dispose(); cancellation = null; } }
            }
            catch (Exception ex) { Report(ex.Message); }
            finally { if (closeAfterSweep && cancellation == null && !IsDisposed) Close(); }
        }
    }
}
