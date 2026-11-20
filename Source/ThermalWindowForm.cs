using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class ThermalWindowForm : Form
    {
        readonly ThermalPlan plan = new ThermalPlan();
        readonly ICanLink link;
        readonly int node;
        readonly PropertyGrid parameters;
        readonly Label status;
        readonly Button start, stop, report;
        CancellationTokenSource running;
        string reportPath;
        bool closing;
        internal bool UsedHardware { get; private set; }

        public ThermalWindowForm(ICanLink link, int node, string requirement)
        {
            this.link = link; this.node = node;
            Text = "堵转热平衡试验";
            Size = new Size(740, 620);
            MinimumSize = new Size(590, 480);
            Font = new Font("Microsoft YaHei UI", 10);
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = "堵转位置固定后开始。电机反馈达到 102 °C 时撤流，冷却后细分电流档位。", AutoSize = true }, 0, 0);
            parameters = new PropertyGrid { Dock = DockStyle.Fill, SelectedObject = plan, ToolbarVisible = false, PropertySort = PropertySort.Alphabetical };
            layout.Controls.Add(parameters, 0, 1);
            status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Text = string.IsNullOrEmpty(requirement) ? "填写本机电流档位后开始试验。":requirement };
            layout.Controls.Add(status, 0, 2);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            start = new Button { Text = "开始实机试验", AutoSize = true, Enabled = string.IsNullOrEmpty(requirement) };
            stop = new Button { Text = "停止并撤流", AutoSize = true, Enabled = false };
            report = new Button { Text = "查看报告", AutoSize = true, Enabled = false };
            start.Click += async delegate { await Run(); };
            stop.Click += delegate { StopTrial(); };
            report.Click += delegate { Process.Start(new ProcessStartInfo(reportPath) { UseShellExecute = true }); };
            bar.Controls.AddRange(new Control[]{start,stop,report});
            layout.Controls.Add(bar,0,3);
            Controls.Add(layout);
            FormClosing += (s,e) => { if (running != null) { e.Cancel = true; closing = true; StopTrial(); } };
        }
        void StopTrial()
        {
            if (running == null) return;
            running.Cancel();
            stop.Enabled = false;
            status.Text = "正在撤流并保存数据…";
        }
        async Task Run()
        {
            if (running != null || UsedHardware) return;
            try
            {
                plan.Validate(SettingsStore.Current);
                if (MessageBox.Show(this, "确认已固定堵转位置，按以下电流档位开始？\n" + plan.Levels + " A",
                    Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                string path = SettingsStore.NewLog("thermal");
                running = new CancellationTokenSource();
                var token = running.Token;
                start.Enabled = parameters.Enabled = false;
                stop.Enabled = true;
                UsedHardware = true;
                string progress = "准备读取设备量程…";
                using (var refresh = new System.Windows.Forms.Timer { Interval = 100 })
                {
                    refresh.Tick += delegate { if (!token.IsCancellationRequested) status.Text = Volatile.Read(ref progress); };
                    refresh.Start();
                    string result = await Task.Run(() => ThermalRunner.Run(plan, link, node, path, token,
                        msg => Volatile.Write(ref progress, msg)));
                    refresh.Stop();
                    status.Text = result + Environment.NewLine + path;
                }
                reportPath = Path.ChangeExtension(path, "html");
                report.Enabled = File.Exists(reportPath);
            }
            catch (Exception error) { status.Text = error.Message; }
            finally
            {
                if (running != null) { running.Dispose(); running = null; }
                stop.Enabled = false;
                if (closing) Close();
            }
        }
    }
}
