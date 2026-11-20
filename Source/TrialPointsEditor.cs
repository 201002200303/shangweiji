using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class TrialPoint
    {
        public double Time {get;set;}
        public double Value {get;set;}
    }
    internal sealed class TrialPointsEditor : AntdUI.Window
    {
        public Segment Result;
        readonly AntdUI.Table table=new AntdUI.Table{Dock=DockStyle.Fill,RowHeight=40,AutoSizeColumnsMode=AntdUI.ColumnsMode.Fill};
        readonly AntdUI.InputNumber time=TrialUi.Number(0,1000000000,6),value=TrialUi.Number(-1000000000,1000000000,6);
        readonly AntdUI.Select interpolation=TrialUi.Choice("线性插值","阶梯保持");
        readonly AntdUI.Label status=TrialUi.Label("");
        readonly WaveCanvas chart=new WaveCanvas{Dock=DockStyle.Fill,RequireControlWheel=true};
        readonly List<TrialPoint> points=new List<TrialPoint>();
        readonly Segment source;TrialPoint selected;
        public TrialPointsEditor(Segment wave) {
            source=wave.Copy();Text="自定义控制点";Size=new Size(960,700);MinimumSize=new Size(800,600);StartPosition=FormStartPosition.CenterParent;Font=new Font("Microsoft YaHei UI",10);BackColor=UiKit.Background;AutoScaleMode=AutoScaleMode.Dpi;
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=5};root.RowStyles.Add(new RowStyle(SizeType.Absolute,54));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,70));root.RowStyles.Add(new RowStyle(SizeType.Absolute,54));root.RowStyles.Add(new RowStyle(SizeType.Absolute,64));Controls.Add(root);
            root.Controls.Add(new AntdUI.PageHeader{Text="控制点编辑",SubText=QueueProgram.Unit(wave.Mode)+" · 时间从 0 开始，给定值可非零",SubFont=Font,Dock=DockStyle.Fill},0,0);
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2};body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,42));body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,58));body.Controls.Add(table);body.Controls.Add(chart);root.Controls.Add(body,0,1);
            table.Columns=new AntdUI.ColumnCollection{new AntdUI.Column("Time","时间 s"){Width="50%"},new AntdUI.Column("Value","给定 "+QueueProgram.Unit(wave.Mode)){Width="50%"}};table.CellClick+=(s,e)=>{var p=e.Record as TrialPoint;if(p==null)return;selected=p;time.Value=(decimal)p.Time;value.Value=(decimal)p.Value;};
            var fields=TrialUi.Form();fields.ColumnCount=4;fields.ColumnStyles.Clear();fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,70));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,80));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));fields.RowCount=1;fields.RowStyles.Add(new RowStyle(SizeType.Absolute,44));fields.Controls.Add(TrialUi.Label("时间 s"),0,0);fields.Controls.Add(time,1,0);fields.Controls.Add(TrialUi.Label("给定值"),2,0);fields.Controls.Add(value,3,0);root.Controls.Add(fields,0,2);
            var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};interpolation.Width=135;interpolation.Height=42;interpolation.Dock=DockStyle.None;
            actions.Controls.AddRange(new Control[]{UiKit.Button("新增点",()=>Change(false)),UiKit.Button("更新选中点",()=>Change(true)),UiKit.Button("删除点",()=>{if(selected!=null){points.Remove(selected);selected=null;RefreshPoints();}},false,true),interpolation,UiKit.Button("应用控制点",Apply,true),UiKit.Button("取消",()=>{DialogResult=DialogResult.Cancel;})});root.Controls.Add(actions,0,3);root.Controls.Add(status,0,4);
            if(wave.Times!=null){for(int i=0;i<wave.Times.Length;i++)points.Add(new TrialPoint{Time=wave.Times[i]/wave.Times.Last()*wave.Duration,Value=wave.Values[i]});}
            else{points.Add(new TrialPoint{Time=0,Value=wave.At(0)});points.Add(new TrialPoint{Time=wave.Duration,Value=wave.At(wave.Duration)});}
            interpolation.SelectedIndex=wave.StepPoints?1:0;interpolation.SelectedIndexChanged+=delegate{RefreshPoints();};RefreshPoints();
        }
        void Change(bool update){if(update&&selected==null){status.Text="请先选择一行。";return;}double t=(double)time.Value;if(points.Any(p=>p!= (update?selected:null)&&Math.Abs(p.Time-t)<1e-10)){status.Text="时间不能重复；阶跃请使用阶梯保持。";return;}if(update){selected.Time=t;selected.Value=(double)value.Value;}else points.Add(new TrialPoint{Time=t,Value=(double)value.Value});RefreshPoints();}
        Segment Build(){if(points.Count<2||points[0].Time!=0||points.Last().Time<QueueProgram.TrialMinimumSegment)throw new ArgumentException("至少两个点，第一点时间为0，末点时间至少 0.005 秒（5 ms）。");var s=source.Copy();s.Shape="CSV";s.Times=points.Select(p=>p.Time).ToArray();s.Values=points.Select(p=>p.Value).ToArray();s.Duration=s.Times.Last();s.StepPoints=interpolation.SelectedIndex==1;s.JoinPrevious=false;s.Frequency=0;s.TimingMode="给定时长";s.Infinite=false;QueueProgram.ValidateQueue(new[]{s},false,trial:true);return s;}
        void RefreshPoints(){points.Sort((a,b)=>a.Time.CompareTo(b.Time));table.DataSource=points.ToArray();try{var w=Build();chart.SetWaves(new[]{w},true);status.Text="点间方式："+interpolation.Text+" · Ctrl＋滚轮缩放，拖动平移；数值在下方精确编辑。";}catch(Exception e){status.Text=e.Message;chart.SetWaves(new Segment[0],false);}}
        void Apply(){try{Result=Build();DialogResult=DialogResult.OK;}catch(Exception e){status.Text=e.Message;}}
    }
}
