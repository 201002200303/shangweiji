using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class ManualControl : Form
    {
        private readonly ICanLink adapter;
        private readonly int id;
        private readonly Action<string> log;
        private readonly ComboBox mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ComboBox angleReference = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly NumericUpDown target = Number(-360, 360, 0, 2);
        private readonly NumericUpDown current = Number(.1m, 409.5m, (decimal)SettingsStore.Current.ServoCurrent, 1);
        private readonly NumericUpDown duration = Number(.05m, 1000000000, 3, 2);
        private readonly CheckBox infinite = new CheckBox {Text="持续运行，直到停止",AutoSize=true};
        private readonly Label valueLabel = new Label { Text = "相对转角 (°)", AutoSize = true };
        private readonly Label state = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10), BackColor = Color.FromArgb(230, 244, 255) };
        private readonly Label feedback = new Label { Dock = DockStyle.Top, AutoSize = true, Text = "尚未读取反馈", Padding = new Padding(10) };
        private readonly CheckBox motorEnable = new CheckBox { Text = "电机使能", AutoSize = true };
        private readonly CheckBox modeEnable = new CheckBox { Text = "模式使能", AutoSize = true };
        private readonly FlowLayoutPanel commands = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        private readonly DataGridView parameters = new DataGridView();
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly WorkbenchButton read;
        private readonly WorkbenchButton run;
        private readonly WorkbenchButton stop;
        private readonly WorkbenchButton readOne;
        private readonly WorkbenchButton readAll;
        private static readonly ControlMode[] MotionModes =
        {
            ControlMode.Position, ControlMode.Velocity, ControlMode.Current, ControlMode.Torque
        };
        private CancellationTokenSource cancellation;
        private bool closePending;
        private bool zeroUnconfirmed;

        public ManualControl(ICanLink adapter, int id, bool motionEnabled, Action<string> log)
        {
            this.adapter = adapter;
            this.id = id;
            this.log = log;
            Text = "基础调试 · 电机 " + id;
            Size = new Size(1000, 800);
            MinimumSize = new Size(780, 630);
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = UiKit.Background;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(UiKit.Heading("基础调试 · 电机 " + id, "读取当前状态 / 定时点动 / 参数查询"), 0, 0);
            root.Controls.Add(tabs, 0, 1);
            root.Controls.Add(feedback, 0, 2);
            root.Controls.Add(state, 0, 3);
            Controls.Add(root);
            root.SizeChanged += delegate
            {
                feedback.MaximumSize = state.MaximumSize = new Size(Math.Max(250, root.Width - 50), 0);
            };

            var motion = new TabPage("定时调试") { BackColor = Color.White, Padding = new Padding(16) };
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            mode.Items.AddRange(new[] { "位置", "转速", "电流", "扭矩给定" });
            angleReference.Items.AddRange(new[] { "相对本次读取位置", "绝对输出轴位置" });
            mode.SelectedIndex = angleReference.SelectedIndex = 0;
            AddField(fields, "控制模式", mode);
            AddField(fields, "伺服电流阈值 (A)", current);
            AddField(fields, "位置基准", angleReference);
            AddField(fields, valueLabel, target);
            AddField(fields, "运行时长 (秒)", duration);AddField(fields,"运行方式",infinite);infinite.CheckedChanged+=delegate{duration.Enabled=!infinite.Checked;};
            var gates = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
            gates.Controls.AddRange(new Control[] { motorEnable, modeEnable });
            AddField(fields, "实机运行授权", gates);
            read = UiKit.Button("读取当前状态", async () => await Execute(false));
            run = UiKit.Button("运行测试", async () => await Execute(true), true);
            stop = UiKit.Button("停止 / 零电流", () => cancellation.Cancel(), false, true);
            commands.Controls.AddRange(new Control[] { read, run, stop });
            fields.Controls.Add(commands, 0, fields.RowCount);
            fields.SetColumnSpan(commands, 2);
            fields.RowCount++;
            motion.Controls.Add(fields);
            tabs.TabPages.Add(motion);

            var query = new TabPage("参数查询") { BackColor = Color.White, Padding = new Padding(12) };
            parameters.Dock = DockStyle.Fill;
            parameters.BackgroundColor = Color.White;
            parameters.AllowUserToAddRows = parameters.AllowUserToDeleteRows = false;
            parameters.ReadOnly = true;
            parameters.RowHeadersVisible = false;
            parameters.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            parameters.MultiSelect = false;
            parameters.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            parameters.RowTemplate.Height = 30;
            parameters.BorderStyle = BorderStyle.None;
            parameters.EnableHeadersVisualStyles = false;
            parameters.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(237, 242, 249);
            parameters.ColumnHeadersDefaultCellStyle.ForeColor = UiKit.Ink;
            parameters.ColumnHeadersHeight = 36;
            parameters.DefaultCellStyle.SelectionBackColor = Color.FromArgb(221, 234, 252);
            parameters.DefaultCellStyle.SelectionForeColor = UiKit.Ink;
            parameters.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 253);
            parameters.GridColor = Color.FromArgb(225, 233, 244);
            parameters.Columns.Add("Code", "代码");
            parameters.Columns.Add("Name", "参数");
            parameters.Columns.Add("Value", "查询值");
            parameters.Columns.Add("Status", "状态");
            parameters.Columns.Add("Time", "更新时间");
            parameters.Columns[0].FillWeight = 35;
            parameters.Columns[2].FillWeight = 160;
            foreach (DiagnosticItem item in MotorDiagnostics.Items)
                parameters.Rows.Add(item.Code, item.Name, "—", "尚未查询", "—");
            var queryTools = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
            readOne = UiKit.Button("查询选中项", async () => await QueryParameters(false), true);
            readAll = UiKit.Button("一键查询", async () => await QueryParameters(true));
            queryTools.Controls.AddRange(new Control[]
            {
                readOne, readAll, UiKit.Button("导出查询记录", ExportParameters),
                UiKit.Button("取消查询", () => { if (cancellation != null) cancellation.Cancel(); })
            });
            query.Controls.Add(parameters);
            query.Controls.Add(queryTools);
            tabs.TabPages.Add(query);

            motorEnable.CheckedChanged += delegate
            {
                if (!motorEnable.Checked) modeEnable.Checked = false;
                UpdateControls();
            };
            modeEnable.CheckedChanged += delegate { UpdateControls(); };
            mode.SelectedIndexChanged += delegate { SelectMode(); };
            angleReference.SelectedIndexChanged += delegate { SelectMode(); };
            motorEnable.Checked = modeEnable.Checked = motionEnabled;
            SelectMode();
            UpdateControls();
            state.Text = "先读取反馈，再设置目标和运行时长。位置控制可选择相对转角或绝对位置。";

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (cancellation == null) return;
                e.Cancel = true;
                closePending = true;
                cancellation.Cancel();
                state.Text = "正在完成当前操作并停止…";
            };
        }

        private void SelectMode()
        {
            int selected = mode.SelectedIndex;
            decimal limit = (decimal)QueueProgram.LivePeak(MotionModes[selected]);
            target.Value = 0;
            target.Minimum = -limit;
            target.Maximum = limit;
            valueLabel.Text = selected == 0 ? (angleReference.SelectedIndex == 0 ? "相对转角 (°)" : "绝对位置 (°)")
                : selected == 1 ? "目标转速 (rpm)" : selected == 2 ? "目标电流 (A)" : "目标扭矩 (N·m)";
            angleReference.Enabled = selected == 0;
            current.Enabled = selected < 2;
        }

        private void UpdateControls()
        {
            bool idle = cancellation == null;
            bool connected = adapter != null && id > 0;
            motorEnable.Enabled = idle && connected;
            modeEnable.Enabled = motorEnable.Enabled && motorEnable.Checked;
            run.Enabled = idle && connected && motorEnable.Checked && modeEnable.Checked;
            read.Enabled = readOne.Enabled = readAll.Enabled = idle && connected;
            stop.Enabled = !idle;
            mode.Enabled = target.Enabled = infinite.Enabled = idle;duration.Enabled=idle&&!infinite.Checked;
            angleReference.Enabled = idle && mode.SelectedIndex == 0;
            current.Enabled = idle && mode.SelectedIndex < 2;
        }

        static string Csv(string value){string q=Convert.ToChar(34).ToString();return q+value.Replace(q,q+q)+q;}
        private async Task Execute(bool motion)
        {
            if (cancellation != null) return;
            if (motion && (!motorEnable.Checked || !modeEnable.Checked)) return;
            int selected = mode.SelectedIndex;
            bool relative = angleReference.SelectedIndex == 0;
            double requested = (double)target.Value;
            double amps = (double)current.Value;
            double seconds = (double)duration.Value;
            if (motion && MessageBox.Show(this, "即将驱动电机 " + id + "，" + (infinite.Checked ? "持续运行直至停止。" : "运行 "+seconds+" 秒。"), "定时调试", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            StreamWriter sessionLog=null;
            if(motion)try{string path=SettingsStore.NewLog("manual");SettingsStore.Save(path+".settings.xml",SettingsStore.Current);sessionLog=new StreamWriter(path,false,new UTF8Encoding(true)){AutoFlush=true};sessionLog.WriteLine("utc,event,message");sessionLog.WriteLine(DateTimeOffset.UtcNow.ToString("o")+",parameters,"+Csv("mode="+MotionModes[selected]+";target="+requested+";relative="+relative+";current_limit="+amps+";seconds="+seconds+";infinite="+infinite.Checked));log("调试记录："+path);}catch(Exception e){if(sessionLog!=null)sessionLog.Dispose();state.Text="无法创建调试记录："+e.Message;return;}
            Action<string> trace=text=>{log(text);if(sessionLog!=null)sessionLog.WriteLine(DateTimeOffset.UtcNow.ToString("o")+",trace,"+Csv(text));};
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            zeroUnconfirmed = false;
            UpdateControls();
            try
            {
                string result;
                if (motion)
                {
                    var settings = new MotionTest
                    {
                        Mode = MotionModes[selected], RelativePosition = relative, Target = requested,
                        CurrentLimit = amps, Seconds = seconds, Infinite=infinite.Checked
                    };
                    MotionTestResult outcome = await Task.Run(() => TimedMotion.Run(adapter, id, settings, token, trace,
                        text => {trace(text);BeginInvoke(new Action(() => feedback.Text = text));}));
                    zeroUnconfirmed = outcome.ZeroUnconfirmed;
                    result = outcome.Message;
                }
                else
                {
                    result = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        double angle = ReadValue(1);
                        token.ThrowIfCancellationRequested();
                        double speed = ReadValue(2);
                        token.ThrowIfCancellationRequested();
                        double actualCurrent = ReadValue(3);
                        token.ThrowIfCancellationRequested();
                        return string.Format("位置 {0:0.000}°（累计 {1:0.000}°） · 转速 {2:0.000} rpm · 相电流 {3:0.000} A",
                            QueueProgram.FoldDegrees(angle), angle, speed, actualCurrent);
                    });
                }
                state.Text = result;
                if (!motion) feedback.Text = result;
            }
            catch (OperationCanceledException) { state.Text = "操作已停止。"; }
            catch (Exception error) { state.Text = "操作失败 · " + error.Message; log(state.Text); }
            finally
            {
                if(sessionLog!=null)try{sessionLog.WriteLine(DateTimeOffset.UtcNow.ToString("o")+",end,"+Csv(state.Text));}catch(Exception e){state.Text+=" · 日志收尾失败："+e.Message;}finally{try{sessionLog.Dispose();}catch(Exception e){state.Text+=" · 日志关闭失败："+e.Message;}}
                cancellation.Dispose();
                cancellation = null;
                if (motion) modeEnable.Checked = false;
                UpdateControls();
            }
            if (zeroUnconfirmed) state.Text = "零电流回包未确认，请使用台架停机并检查连接。";
            if (closePending && !zeroUnconfirmed) Close();
            closePending = false;
        }

        private double ReadValue(byte code)
        {
            return Encos.Value(adapter.Query(Encos.ReadValue(id, code),
                frame => frame.Id == id && frame.Data.Length == 6 && frame.Data[0] >> 5 == 5 && frame.Data[1] == code, log));
        }

        private async Task QueryParameters(bool all)
        {
            if (cancellation != null) return;
            int[] rows = all ? Enumerable.Range(0, parameters.Rows.Count).ToArray()
                : parameters.CurrentRow == null ? new int[0] : new[] { parameters.CurrentRow.Index };
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            UpdateControls();
            try
            {
                foreach (int index in rows)
                {
                    token.ThrowIfCancellationRequested();
                    DataGridViewRow row = parameters.Rows[index];
                    byte code = Convert.ToByte(row.Cells[0].Value);
                    row.Cells[3].Value = "查询中";
                    try
                    {
                        string value = await Task.Run(() => MotorDiagnostics.Read(adapter, id, code, log));
                        row.Cells[2].Value = value;
                        row.Cells[3].Value = "成功";
                    }
                    catch (Exception error)
                    {
                        row.Cells[2].Value = "—";
                        row.Cells[3].Value = error.Message;
                        log("参数 " + code + " · " + error.Message);
                    }
                    row.Cells[4].Value = DateTime.Now.ToString("HH:mm:ss.fff");
                }
                state.Text = "参数查询完成，各项结果见状态列。";
            }
            catch (OperationCanceledException) { state.Text = "参数查询已取消。"; }
            finally
            {
                cancellation.Dispose();
                cancellation = null;
                UpdateControls();
            }
            if (closePending) Close();
            closePending = false;
        }

        private void ExportParameters()
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "motor-parameters.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true)))
                    {
                        writer.WriteLine("code,name,value,status,time");
                        foreach (DataGridViewRow row in parameters.Rows)
                            writer.WriteLine(string.Join(",", row.Cells.Cast<DataGridViewCell>().Select(cell =>
                                "\"" + Convert.ToString(cell.Value).Replace("\"", "\"\"") + "\"")));
                    }
                    state.Text = "查询记录已导出。";
                }
                catch (Exception error) { state.Text = error.Message; }
            }
        }

        private static NumericUpDown Number(decimal min, decimal max, decimal value, int decimals)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals, Increment = .1m, Dock = DockStyle.Fill };
        }

        private static void AddField(TableLayoutPanel layout, string text, Control field)
        {
            AddField(layout, new Label { Text = text, AutoSize = true }, field);
        }

        private static void AddField(TableLayoutPanel layout, Control label, Control field)
        {
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            label.Dock = DockStyle.Fill;
            layout.Controls.Add(label, 0, row);
            layout.Controls.Add(field, 1, row);
        }
    }
}
