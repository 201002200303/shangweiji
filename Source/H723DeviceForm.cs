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
        readonly H723Connection board;
        readonly DataGridView settings = Grid("参数（协议单位）","值"), ff = Grid("扭矩 mN·m","OUT1 mV");
        readonly CheckedListBox mask = new CheckedListBox { Dock=DockStyle.Fill, CheckOnClick=true };
        readonly Label status = new Label { Dock=DockStyle.Bottom,AutoSize=false,Height=36,TextAlign=ContentAlignment.MiddleLeft };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer {Interval=50};
        readonly NumericUpDown rpm=Number(-10000,10000,30,1), current=Number(0,6553,2,2), outMv=Number(0,10000,0,0);
        readonly NumericUpDown maxNm=Number(.1m,100000,20,1), maxMv=Number(1,10000,5000,0), stepMv=Number(1,10000,500,0);
        readonly NumericUpDown settle=Number(0,60000,500,0), sampleMs=Number(10,60000,300,0);
        readonly TabControl tabs=new TabControl {Dock=DockStyle.Fill};
        BoardV2Params baseline;
        CancellationTokenSource cancellation;
        bool debug, closeAfterSweep;
        uint debugOwner;

        public H723DeviceForm(H723Connection connection)
        {
            board=connection;
            Text="H723 设备调试与参数 · v"+board.Features.Version;
            Size=new Size(860,640); MinimumSize=new Size(670,490); StartPosition=FormStartPosition.CenterParent;
            var debugPage=Page("单步与标定");
            var entries=new FlowLayoutPanel {Dock=DockStyle.Fill, AutoScroll=true, FlowDirection=FlowDirection.TopDown,WrapContents=false};
            debugPage.Controls.Add(entries);
            entries.Controls.Add(Row("电机转速 rpm",rpm,"相电流上限 A",current));
            entries.Controls.Add(Row("OUT1 mV",outMv,Button("施加电压",()=>StartDebug(false)),Button("点动电机",()=>StartDebug(true))));
            entries.Controls.Add(Row(Button("DYN-200 调零",()=>{ IdleRequired();board.ZeroTorque(); LoadParams();Report("调零完成"); }),
                Button("E0 1C 相电流量程",ReadRange),Button("清除故障",()=>{IdleRequired();board.ClearFault();Report("已清除故障");})));
            entries.Controls.Add(Row("双向扫点  最大扭矩 N·m",maxNm,"最大电压 mV",maxMv));
            entries.Controls.Add(Row("电压步长 mV",stepMv,"稳定时间 ms",settle,"采样窗口 ms",sampleMs));
            entries.Controls.Add(Row(Button("开始正反转标定",StartCalibration),Button("保存前馈表到 Flash",()=>Save(true))));
            var paramsPage=Page("设备参数 / Flash");
            var split=new SplitContainer {Dock=DockStyle.Fill,Orientation=Orientation.Vertical};
            split.Panel1.Controls.Add(settings);
            split.Panel2.Controls.Add(mask);
            split.Panel2.Controls.Add(new Label {Text="可选保护项",Dock=DockStyle.Top});
            paramsPage.Controls.Add(split);
            foreach(BoardProtectionMask flag in Enum.GetValues(typeof(BoardProtectionMask)))
                if (flag!=BoardProtectionMask.None) mask.Items.Add(flag);
            settings.Columns[0].ReadOnly=true;
            var ffPage=Page("11 点前馈表");
            ff.AllowUserToAddRows=ff.AllowUserToDeleteRows=true;
            settings.Name="deviceParameters"; mask.Name="protectionMask"; status.Name="deviceStatus";
            ffPage.Controls.Add(ff);
            var actions=Row(Button("读取板卡",()=>{IdleRequired(); LoadParams();}),Button("应用到 RAM",()=>Save(false)),
                Button("写入 Flash",()=>Save(true)),Button("急停 / 零输出",Stop));
            actions.Dock=DockStyle.Bottom;
            Controls.Add(tabs);Controls.Add(actions);Controls.Add(status);
            timer.Tick+=(s,e)=>Guard(()=>{ if (debug) board.SendDebug(debugOwner,debugMotor?(double)rpm.Value:0,(double)current.Value,debugMotor?(ushort)0:(ushort)outMv.Value); ShowLatest(); });
            Shown+=(s,e)=>{ Guard(LoadParams);timer.Start(); };
            FormClosing+=(s,e)=>{
                timer.Stop();
                if(cancellation!=null)
                {
                    closeAfterSweep=true; e.Cancel=true; cancellation.Cancel();
                }
                else if(debug)
                {
                    debug=false;
                    Guard(()=>board.StopIfOwned(debugOwner));
                }
            };
            FormClosed+=(s,e)=>timer.Dispose();
        }
        bool debugMotor;
        void IdleRequired()
        {
            if(debug || cancellation!=null) throw new InvalidOperationException("请先停止当前调试或标定。");
        }
        static NumericUpDown Number(decimal min,decimal max,decimal initial,int decimals)
        {
            return new NumericUpDown { Minimum=min,Maximum=max,Value=initial,DecimalPlaces=decimals,Width=84 };
        }
        static DataGridView Grid(params string[] headers)
        {
            var grid=new DataGridView {Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,RowHeadersVisible=false};
            foreach(var h in headers) grid.Columns.Add(new DataGridViewTextBoxColumn {HeaderText=h,SortMode=DataGridViewColumnSortMode.NotSortable});
            return grid;
        }
        static FlowLayoutPanel Row(params object[] items)
        {
            var row=new FlowLayoutPanel {AutoSize=true,WrapContents=true,Padding=new Padding(4)};
            foreach(var item in items) row.Controls.Add(item as Control ?? new Label {Text=item.ToString(),AutoSize=true,Margin=new Padding(5,6,2,0)});
            return row;
        }
        TabPage Page(string title) {var tab=new TabPage(title);tabs.TabPages.Add(tab);return tab;}
        Button Button(string label, Action action)
        {
            var b=new Button {Text=label, AutoSize=true};
            b.Click+=(s,e)=>Guard(action);return b;
        }
        void Guard(Action op)
        {
            try {op();}
            catch(Exception ex) { if(debug){debug=false;try{board.StopIfOwned(debugOwner);}catch{} } Report(ex.Message); }
        }
        void Report(string s) {if(!IsDisposed)status.Text=s;}
        void ShowLatest()
        {
            var reading=board.Latest;
            if(!debug||!reading.HasValue)return;
            var s=reading.Value;
            Report(string.Format("{0} · {1:0.00} rpm · DYN {2:0.000} N·m · OUT1 {3}/{4} mV",s.Stage,s.SpeedMilliRpm/1000.0,s.TorqueMilliNm/1000.0,s.DacCommandMilliV,s.DacMeasuredMilliV));
        }
        void StartDebug(bool motor)
        {
            IdleRequired();debugOwner=board.BeginRun();
            debug=true;debugMotor=motor;
            board.SendDebug(debugOwner,motor?(double)rpm.Value:0,(double)current.Value,motor?(ushort)0:(ushort)outMv.Value);
        }
        void Stop()
        {
            debug=false;
            if(cancellation!=null)cancellation.Cancel();
            board.Stop(); Report("已发送 Idle / 零电流 / OUT1 归零");
        }
        void ReadRange()
        {
            IdleRequired();
            var r=board.PhaseRange();Report(string.Format("E0 1C · {0:0.###} 至 {1:0.###} A · 样本年龄 {2} ms",r.MinMilliA/1000.0,r.MaxMilliA/1000.0,r.AgeMs));
        }
        static IEnumerable<FieldInfo> EditableFields()
        {
            return typeof(BoardV2Params).GetFields(BindingFlags.Public|BindingFlags.Instance)
                .Where(f=>f.Name!="ProtectMask" && f.Name!="Feedforward" && f.Name!="BootId" && f.Name!="Flags");
        }
        void LoadParams()
        {
            baseline=board.ReadParams();
            settings.Rows.Clear();
            foreach(var field in EditableFields()) settings.Rows.Add(field.Name,Convert.ToString(field.GetValue(baseline),CultureInfo.InvariantCulture));
            for(int i=0;i<mask.Items.Count;i++)mask.SetItemChecked(i,(baseline.ProtectMask&(BoardProtectionMask)mask.Items[i])!=0);
            ShowTable(baseline.Feedforward);
            Report(string.Format("已读取设备参数 · {0} 个前馈点 · {1}",baseline.Feedforward.Length,baseline.LoadedFromFlash?"Flash 已加载":"当前 RAM 参数"));
        }
        void ShowTable(FeedforwardPoint[] points) { ff.Rows.Clear();foreach(var pt in points)ff.Rows.Add(pt.TorqueMilliNm,pt.MilliV); }
        void Save(bool flash)
        {
            IdleRequired();if(baseline==null)throw new InvalidOperationException("请先读取参数。");
            var p=baseline.Clone();
            settings.EndEdit();ff.EndEdit();
            foreach(DataGridViewRow row in settings.Rows)
            {
                var field=typeof(BoardV2Params).GetField((string)row.Cells[0].Value);
                field.SetValue(p,Convert.ChangeType(row.Cells[1].Value,field.FieldType,CultureInfo.InvariantCulture));
            }
            var points=new List<FeedforwardPoint>();
            foreach(DataGridViewRow row in ff.Rows)
                if(!row.IsNewRow) points.Add(new FeedforwardPoint(uint.Parse(Convert.ToString(row.Cells[0].Value)),ushort.Parse(Convert.ToString(row.Cells[1].Value))));
            p.Feedforward=points.ToArray();p.ProtectMask=BoardProtectionMask.None;
            foreach(BoardProtectionMask flag in mask.CheckedItems)p.ProtectMask|=flag;
            baseline=board.ApplyParams(p,flash);Report(flash?"已写入 Flash 并读回核对":"已应用到 RAM 并读回核对");
        }
        async void StartCalibration()
        {
            try
            {
                IdleRequired();
                var sweep=new H723Calibration {SpeedRpm=Math.Abs((double)rpm.Value),CurrentA=(double)current.Value,
                    MaxTorqueNm=(double)maxNm.Value,MaxMv=(ushort)maxMv.Value,StepMv=(ushort)stepMv.Value,
                    SettleMs=(int)settle.Value,SampleMs=(int)sampleMs.Value};
                cancellation=new CancellationTokenSource();
                var token=cancellation.Token;
                try
                {
                    var progress=new Progress<string>(Report);
                    var points=await Task.Run(()=>sweep.Measure(board,((IProgress<string>)progress).Report,token));
                    if(!IsDisposed) {ShowTable(points);tabs.SelectedIndex=2;Report("双向扫点完成。可写入 Flash 保存 11 点前馈表。");}
                }
                finally { cancellation.Dispose();cancellation=null; }
            }
            catch(Exception ex){Report(ex.Message);}
            finally { if(closeAfterSweep && cancellation==null && !IsDisposed) Close(); }
        }
    }
}
