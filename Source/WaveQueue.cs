using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Button = MotorWorkbench.WorkbenchButton;

namespace MotorWorkbench
{
    internal sealed class WaveQueue : Form
    {
        private static readonly Color Ink = Color.FromArgb(22, 42, 68);
        private static readonly Color Blue = Color.FromArgb(25, 91, 199);
        private readonly DataGridView grid = new DataGridView();
        private readonly WaveCanvas plot = new WaveCanvas();
        private readonly Panel plotHost = new Panel { Dock=DockStyle.Fill, AutoScroll=true };
        private readonly CheckBox whole = new CheckBox { Text = "整个队列（按单位分图）", AutoSize = true };
        private readonly CheckBox scrollGraphs = new CheckBox { Text = "滚轮滚动多图", AutoSize = true };
        private readonly CheckBox samples = new CheckBox { Text = "显示发送采样点", AutoSize = true };
        private Segment[] previewQueue = new Segment[0];
        private readonly Label status = new Label { AutoSize = true };
        private readonly Label summary = new Label { AutoSize = true };
        private readonly TableLayoutPanel page = new TableLayoutPanel();
        private readonly CheckBox live = new CheckBox { Text = "实机发送", AutoSize = true };
        private readonly FlowLayoutPanel edits = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        private readonly Button start;
        private readonly Button stop;
        private readonly Button export;
        private ICanLink adapter;
        private readonly CheckBox motorEnable = new CheckBox { Text = "电机使能", AutoSize = true };
        private readonly CheckBox modeEnable = new CheckBox { Text = "模式使能", AutoSize = true };
        private readonly Label liveReason = new Label { AutoSize = true, ForeColor = Ink };
        private int id;
        private bool closePending;
        private readonly CheckBox repeat = new CheckBox { Text = "持续循环", AutoSize = true };
        private readonly Label elapsed = new Label { AutoSize = true };
        private readonly Label wheelHint = new Label { AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(10, 4, 0, 0) };
        private readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 150 };
        private Stopwatch clock;
        private RunProgress progress;private double plannedDuration;private bool endless;
        private string logPath;
        private CancellationTokenSource cancel;

        public WaveQueue(ICanLink adapter, int id)
        {
            this.adapter = adapter;
            this.id = id;
            Text = "ENCOS 电机工作台 · 波形试验队列";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1240, 860);
            MinimumSize = new Size(1050, 760);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = UiKit.Background;
            page.Dock = DockStyle.Fill;
            page.Padding = new Padding(20);
            page.ColumnCount = 1;
            page.RowCount = 8;
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 37));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 63));
            for (int row = 4; row < 8; row++) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(page);
            var banner = UiKit.Heading("波形试验队列", "编辑参数与顺序，预览目标曲线，然后选择离线或实机运行");
            page.Controls.Add(banner, 0, 0);

            edits.Dock = DockStyle.Top;
            edits.Margin = new Padding(0, 0, 0, 8);
            edits.Padding = new Padding(0, 5, 0, 0);
            edits.Controls.AddRange(new Control[] {
                ActionButton("＋ 新建波形", NewWave, true),
                ActionButton("编辑参数", EditWave),
                ActionButton("复制", CopyWave),
                ActionButton("编辑控制点", EditCurve),
                ActionButton("导入 CSV", Import),
                ActionButton("上移", () => MoveSegment(-1)),
                ActionButton("下移", () => MoveSegment(1)),
                ActionButton("删除", Delete),

                ActionButton("保存队列", () => QueueFile(true)),
                ActionButton("打开队列", () => QueueFile(false)), ActionButton("设备与监控",()=>SettingsStore.Edit(this))
            });
            page.Controls.Add(edits, 0, 1);
            ConfigureGrid();
            page.Controls.Add(grid, 0, 2);
            plot.Dock = DockStyle.Top;
            plot.Margin = new Padding(3, 9, 3, 3);
            var chart = new TableLayoutPanel { Dock=DockStyle.Fill, RowCount=2, ColumnCount=1, BackColor=Color.White };
            chart.RowStyles.Add(new RowStyle(SizeType.AutoSize)); chart.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var chartTools = new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize = true, Padding=new Padding(8,6,0,0) };
            chartTools.Controls.AddRange(new Control[] { new Label { Text="目标波形预览", AutoSize=true, Margin=new Padding(0,0,20,0) }, whole, samples, scrollGraphs, ActionButton("复位视图", plot.ResetView), wheelHint });
            plotHost.Controls.Add(plot);plotHost.Resize += delegate { ResizeChart(); };
            chart.Controls.Add(chartTools,0,0); chart.Controls.Add(plotHost,0,1); page.Controls.Add(chart,0,3);
            whole.CheckedChanged += delegate { SelectPlotMode(); };
            samples.CheckedChanged += delegate { plot.Samples=samples.Checked; plot.Invalidate(); };
            scrollGraphs.CheckedChanged += delegate
            {
                plot.ScrollGraphs = scrollGraphs.Checked;
                wheelHint.Text = scrollGraphs.Checked ? "滚轮滚动多图列表" : "滚轮缩放时间 · 纵轴滚轮缩放幅值 · 拖动平移";
            };
            wheelHint.Text = "滚轮缩放时间 · 纵轴滚轮缩放幅值 · 拖动平移";

            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
            live.Margin = new Padding(3, 9, 12, 0);
            live.CheckedChanged += delegate { UpdateRunControls(); };
            motorEnable.CheckedChanged += delegate
            {
                if (!motorEnable.Checked) modeEnable.Checked = false;
                UpdateRunControls();
            };
            modeEnable.CheckedChanged += delegate { UpdateRunControls(); };
            start = ActionButton("离线演练", async () => await Run(), true);
            stop = ActionButton("停止", () => { cancel.Cancel(); stopButtonState(); });
            stop.Enabled = false;
            export = ActionButton("导出运行记录", Export);
            export.Enabled = false;
            repeat.CheckedChanged += delegate { if (IsHandleCreated) Preview(); };
            repeat.Margin = new Padding(3, 9, 12, 0);
            elapsed.Margin = new Padding(0, 9, 0, 0);
            elapsed.Text = "用时 00:00:00";
            ticker.Tick += delegate { UpdateElapsed(); };
            grid.SelectionChanged += delegate { SelectPlotMode(); };
            controls.Controls.AddRange(new Control[] { live, repeat, start, stop, export,
                ActionButton("日志目录", OpenLogDirectory), elapsed });
            controls.SetFlowBreak(controls.Controls[controls.Controls.Count-2],true);
            page.Controls.Add(controls, 0, 4);
            var authorization = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            liveReason.Margin = new Padding(12, 4, 0, 0);
            authorization.Controls.AddRange(new Control[] { motorEnable, modeEnable });
            motorEnable.TabIndex = 0;
            modeEnable.TabIndex = 1;
            page.Controls.Add(authorization, 0, 5);
            liveReason.Dock = DockStyle.Top;
            liveReason.Padding = new Padding(10);
            liveReason.BackColor = Color.FromArgb(230, 244, 255);
            page.Controls.Add(liveReason, 0, 6);
            status.Dock = DockStyle.Top;
            status.Padding = new Padding(0, 5, 0, 5);
            status.ForeColor = Ink;
                        var details = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            summary.ForeColor = UiKit.Muted;
            details.Controls.Add(summary);
            details.Controls.Add(status);
            details.SetFlowBreak(summary, true);
            page.Controls.Add(details, 0, 7);
            page.SizeChanged += delegate
            {
                int width = Math.Max(250, page.ClientSize.Width - page.Padding.Horizontal - 10);
                elapsed.MaximumSize = liveReason.MaximumSize = status.MaximumSize = summary.MaximumSize = new Size(width, 0);
            };
            PutWave(new Segment { Name = "正弦测试", Shape = "正弦", Duration = 4, Amplitude = .20, Frequency = .5 });
            PutWave(new Segment { Name = "三角测试", Shape = "三角", Duration = 4, Offset = .08, Amplitude = .08, Frequency = .5 });
            grid.CurrentCell = grid.Rows[0].Cells[0];
            UpdateRunControls();
            Preview();

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (cancel != null)
                {
                    e.Cancel = true;
                    closePending = true;
                    cancel.Cancel();
                    stopButtonState();
                }
            };
        }

        public void SetConnection(ICanLink connection, int motorId, bool motorArmed, bool modeArmed)
        {
            adapter = connection;
            id = motorId;
            live.Checked = false;
            motorEnable.Checked = motorArmed && adapter != null && id > 0;
            modeEnable.Checked = modeArmed && motorEnable.Checked;
            UpdateRunControls();
            Preview();
        }

        private string LiveRequirement()
        {
            if (adapter == null) return "返回主窗口连接串口，再打开波形队列。";
            if (id <= 0) return "返回主窗口查询电机 ID，再打开波形队列。";
            if (!motorEnable.Checked) return "勾选电机使能，再勾选模式使能。";
            if (!modeEnable.Checked) return "勾选模式使能后可启动。";
            return "";
        }

        private void UpdateRunControls()
        {
            bool idle = cancel == null;
            bool ready = adapter != null && id > 0;
            motorEnable.Visible = modeEnable.Visible = true;
            motorEnable.Enabled = idle && ready && live.Checked;
            modeEnable.Enabled = motorEnable.Enabled && motorEnable.Checked;
            live.Enabled = idle;
            string requirement = LiveRequirement();
            liveReason.Text = !idle ? (live.Checked ? "电机 " + id + " · 实机队列运行中。" : "离线队列运行中。")
                : !live.Checked ? "当前为离线演练。勾选「实机发送」可查看实机启动条件。"
                : requirement.Length == 0 ? "电机 " + id + " · 实机发送已就绪。" : requirement;
            start.Text = live.Checked ? "启动实机队列" : "离线演练";
            start.Enabled = idle && (!live.Checked || requirement.Length == 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ticker.Dispose();
            base.Dispose(disposing);
        }

        private void stopButtonState()
        {
            stop.Enabled = false;
            status.Text = "正在停止…";
        }

        private static Button ActionButton(string label, Action action, bool primary = false)
        {
            return UiKit.Button(label, action, primary, label == "删除" || label.StartsWith("停止"));
        }

        private void ConfigureGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.None;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.MultiSelect = false;
            grid.ReadOnly = true;
            grid.CellDoubleClick += (sender, e) => { if (e.RowIndex >= 0) EditWave(); };
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(237, 242, 249);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(245, 248, 253);
            grid.RowTemplate.Height = 36;
            grid.ColumnHeadersHeight = 38;
            grid.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(221, 234, 252);
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.GridColor = Color.FromArgb(225, 233, 244);
            grid.Columns.Add("Name", "波形名称");
            grid.Columns.Add("Mode", "控制量");
            grid.Columns.Add("Shape", "类型");
            grid.Columns.Add("Range", "给定范围 / 单位");
            grid.Columns.Add("CycleLabel", "周期");
            grid.Columns.Add("TimeLabel", "运行时长");
            foreach (DataGridViewColumn column in grid.Columns)
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
        }

        private Segment SelectedWave { get { return grid.CurrentRow == null ? null : (Segment)grid.CurrentRow.Tag; } }

        private void MoveSegment(int delta)
        {
            if (grid.CurrentRow == null) return;
            int index = grid.CurrentRow.Index;
            int target = index + delta;
            if (target < 0 || target >= grid.Rows.Count) return;
            DataGridViewRow row = grid.Rows[index];
            grid.Rows.RemoveAt(index);
            grid.Rows.Insert(target, row);
            grid.CurrentCell = row.Cells[0];
            Preview();
        }

        private void Delete()
        {
            if (grid.CurrentRow != null) grid.Rows.Remove(grid.CurrentRow);
            Preview();
        }

        private void Import()
        {
            using (var dialog = new OpenFileDialog { Filter = "CSV 波形 (*.csv)|*.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Segment csv = Segment.FromCsv(dialog.FileName, SelectedMode());
                    PutWave(csv, InsertionIndex());
                    Preview();
                }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

        private void EditCurve()
        {
            DataGridViewRow row = grid.CurrentRow;
            Segment source = SelectedWave;
            ControlMode mode = SelectedMode();
            if (source != null && source.Times == null) source = null;
            using (var editor = new CurveEditor(source, mode))
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                Segment curve = editor.Result;
                curve.Mode = mode;
                if (source != null)
                {
                    curve.Infinite = source.Infinite;
                    curve.DurationUnit = source.DurationUnit;
                    if (Math.Abs(source.Duration - source.Times.Last()) > 1e-9) curve.Duration = source.Duration;
                    SetRow(row, curve);
                }
                else PutWave(curve, InsertionIndex());
                Preview();
            }
        }

        private Segment[] ReadQueue()
        {
            return grid.Rows.Cast<DataGridViewRow>().Select(row => (Segment)row.Tag).ToArray();
        }

        private void Preview()
        {
            previewQueue = ReadQueue();
            try
            {
                QueueProgram.ValidateQueue(previewQueue, repeat.Checked);
                status.Text = "";
                summary.Text = string.Format("{0} 段 · {1} · 平滑曲线为目标，采样点为 20 Hz 指令", previewQueue.Length, previewQueue.Any(w=>w.Infinite)?"末段无限运行": "单轮 "+previewQueue.Sum(w=>w.Duration).ToString("0.##")+" 秒");
            }
            catch (InvalidOperationException error) { status.Text = error.Message; }
            SelectPlotMode();
        }

        private ControlMode SelectedMode()
        {
            return SelectedWave == null ? ControlMode.Torque : SelectedWave.Mode;
        }

        private void SelectPlotMode()
        {
            int index = grid.CurrentRow == null ? -1 : grid.CurrentRow.Index;
            if (whole.Checked) plot.SetWaves(previewQueue, false);
            else if (index >= 0 && index < previewQueue.Length)
                plot.SetWaves(new[] { previewQueue[index] }, true, previewQueue.Take(index).Sum(w => w.Duration));
            else plot.SetWaves(new Segment[0], false);
            plotHost.AutoScrollPosition = Point.Empty;
            ResizeChart();
        }

        private void ResizeChart()
        {
            plot.Height = Math.Max(plotHost.ClientSize.Height - 4, plot.LaneCount * 170);
        }

        private static string FormatTime(double seconds, string unit)
        {
            double factor;
            switch (unit)
            {
                case "毫秒": factor = .001; break;
                case "分钟": factor = 60; break;
                case "小时": factor = 3600; break;
                default: factor = 1; break;
            }
            return (seconds / factor).ToString("0.######") + " " + unit;
        }

        private static void SetRow(DataGridViewRow row, Segment wave)
        {
            double low, high;
            wave.GetRange(out low, out high);
            string range = low == high ? high.ToString("0.###") : string.Format("{0:0.###} … {1:0.###}", low, high);
            row.Tag = wave;
            row.SetValues(wave.Name, QueueProgram.ModeNames[(int)wave.Mode], wave.Shape,
                range + " " + QueueProgram.Unit(wave.Mode),
                wave.Frequency > 0 ? FormatTime(1 / wave.Frequency, wave.PeriodUnit) : "—",
                wave.Infinite ? "∞ 直到停止" : FormatTime(wave.Duration, wave.DurationUnit));
        }

        private void PutWave(Segment wave, int index = -1)
        {
            if (index < 0) index = grid.Rows.Count;
            grid.Rows.Insert(index, 1);
            SetRow(grid.Rows[index], wave);
            grid.CurrentCell = grid.Rows[index].Cells[0];
        }

        private int InsertionIndex()
        {
            int count = grid.Rows.Count;
            return count > 0 && ((Segment)grid.Rows[count - 1].Tag).Infinite ? count - 1 : count;
        }

        private void NewWave()
        {
            using (var editor = new WaveEditor(new Segment
                { Name = "新波形", Shape = "正弦", Mode = ControlMode.Current, Duration = 10, Amplitude = .2, Frequency = .5 }))
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                PutWave(editor.Result, editor.Result.Infinite ? -1 : InsertionIndex());
                Preview();
            }
        }

        private void EditWave()
        {
            if (cancel != null || SelectedWave == null) return;
            DataGridViewRow row = grid.CurrentRow;
            using (var editor = new WaveEditor(SelectedWave))
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                SetRow(row, editor.Result);
                Preview();
            }
        }

        private void CopyWave()
        {
            if (SelectedWave == null) return;
            Segment wave = SelectedWave.Copy();
            wave.Name += " 副本";
            wave.Infinite = false;
            PutWave(wave, InsertionIndex());
            Preview();
        }

        private void QueueFile(bool save)
        {
            using (FileDialog dialog = save ? (FileDialog)new SaveFileDialog() : new OpenFileDialog())
            {
                dialog.Filter = "MotorWorkbench 队列 (*.xml)|*.xml";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (save) { var queue=ReadQueue();QueueProgram.ValidateQueue(queue, repeat.Checked);QueueProgram.Save(dialog.FileName,queue,repeat.Checked); }
                    else
                    {
                        bool loop;
                        Segment[] queue = QueueProgram.Load(dialog.FileName, out loop);
                        grid.Rows.Clear();
                        foreach (Segment wave in queue)
                            PutWave(wave);
                        repeat.Checked = loop;
                        Preview();
                    }
                    status.Text = (save ? "已保存 " : "已打开 ") + Path.GetFileName(dialog.FileName);
                }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

        private async Task Run()
        {
            Segment[] queue;
            IEnumerable<RunSample> plan;
            if (cancel != null) return;
            bool hardware = live.Checked;
            if (hardware && LiveRequirement().Length != 0)
            {
                status.Text = LiveRequirement();
                return;
            }
            bool loop = repeat.Checked;
            try
            {
                queue = ReadQueue();
                plan = QueueProgram.Prepare(queue, loop, hardware);
            }
            catch (Exception error) { status.Text = error.Message; return; }
            string positionHelp = queue.Any(w => w.Mode == ControlMode.Position)
                ? Environment.NewLine + QueueProgram.PositionReferenceHelp : "";
            if (hardware && MessageBox.Show(this, "即将驱动电机 " + id + "。" + (loop || queue.Any(w=>w.Infinite) ? "将持续运行，直至停止。" : "队列将运行一轮。") + positionHelp,
                "启动实机队列", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            string path;
            try
            {
                string directory = SettingsStore.Logs;
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".csv");
            }
            catch (Exception error) { status.Text = "无法创建运行记录 · " + error.Message; return; }
            try{SettingsStore.Save(path+".settings.xml",SettingsStore.Current);QueueProgram.Save(path+".recipe.xml",queue,loop);}catch(Exception e){status.Text="无法保存试验快照："+e.Message;return;}
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            plannedDuration=queue.Sum(w=>w.Duration);endless=loop||queue.Any(w=>w.Infinite);progress=null;

            clock = Stopwatch.StartNew();
            ticker.Start();
            SetRunning(true);
            status.Text = "正在启动…";
            try
            {
                string outcome = await Task.Run(() =>
                {
                    using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true })
                        return QueueProgram.Execute(queue, plan, loop, hardware ? adapter : null, id, token, clock, writer,
                            message => BeginInvoke(new Action(() => { if (cancel != null && !token.IsCancellationRequested) status.Text = message; })), p=>progress=p);
                });
                status.Text = outcome;
                if(outcome.StartsWith("完成")&&progress!=null){progress.Planned=plannedDuration;progress.SegmentTime=progress.SegmentDuration;}
                logPath = path;
            }
            catch (Exception error) { status.Text = "运行失败 · " + error.Message; }
            finally
            {
                clock.Stop();
                ticker.Stop();
                UpdateElapsed();
                cancel.Dispose();
                cancel = null;
                if (File.Exists(path)) logPath = path;
                if (hardware) modeEnable.Checked = false;
                SetRunning(false);
            }
            bool shouldClose = closePending;
            closePending = false;
            if (shouldClose && !status.Text.Contains("零电流未确认")) Close();
        }

        private void UpdateElapsed()
        {
            if(clock==null)return;
            var p=progress;
            elapsed.Text="实际 "+SettingsStore.Time(clock.Elapsed.TotalSeconds)+" · 计划 "+(endless?"持续运行":SettingsStore.Time(plannedDuration))
                +(p==null?" · 准备中":" · 第"+p.Round+"轮/第"+p.Segment+"段 · 段进度 "+SettingsStore.Time(p.SegmentTime)+" / "+SettingsStore.Time(p.SegmentDuration)
                +" · 计划剩余 "+(endless?"—":SettingsStore.Time(Math.Max(0,plannedDuration-p.Planned)))+" · 发送 "+p.Samples+" / 跳过 "+p.Skipped+" / 超时 "+p.Timeouts);
        }

        private void SetRunning(bool running)
        {
            grid.Enabled = edits.Enabled = repeat.Enabled = !running;
            UpdateRunControls();
            stop.Enabled = running;
            stop.Type = running ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Default;
            export.Enabled = !running && logPath != null;
        }

        private void OpenLogDirectory()
        {
            try
            {
                string directory = SettingsStore.Logs;
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
            catch (Exception error) { status.Text = error.Message; }
        }

        private void Export()
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV 记录 (*.csv)|*.csv", FileName = "motor-run.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.Copy(logPath, dialog.FileName, true); status.Text = "已导出 " + Path.GetFileName(dialog.FileName); }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

    }
}
