using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MotorWorkbench
{
    // Read-only experiment timeline. Its timebase is independent of the chart viewport.
    internal sealed class TrialTimeline : Control
    {
        TrialSchedule schedule;
        RunProgress progress;
        double elapsed;
        bool ended,completed,boardRun;
        readonly ToolTip tip=new ToolTip();
        RectangleF bar;
        string tooltip;
        internal double ElapsedSeconds {get{return elapsed;}}
        internal bool HasKnownDuration {get{return schedule!=null&&!boardRun&&!schedule.WaitsForFeedback&&!double.IsInfinity(schedule.Duration);}}
        internal double Fraction {get{return !HasKnownDuration?0:completed?1:Math.Max(0,Math.Min(1,(progress==null?0:progress.Planned)/schedule.Duration));}}
        public TrialTimeline(){DoubleBuffered=true;BackColor=Color.White;}
        public void Start(TrialSchedule value,bool board=false){schedule=value;progress=null;elapsed=0;ended=completed=false;boardRun=board;Invalidate();}
        public void Add(RunProgress value,bool redraw=true){progress=value;boardRun|=value.Board!=null;if(redraw)UpdateClock(value.Elapsed);}
        public void UpdateClock(double seconds){if(!ended){elapsed=Math.Max(elapsed,seconds);Invalidate();}}
        public void End(string outcome){completed=outcome.StartsWith("完成",StringComparison.Ordinal);ended=true;Invalidate();}
        internal int SegmentAt(double time) {
            if(schedule==null||schedule.Waves.Length==0)return -1;
            double start=0;int index=0;
            foreach(var block in schedule.Document.Blocks) {
                double end=start+block.TotalSeconds;
                if(time<end||block==schedule.Document.Blocks[schedule.Document.Blocks.Count-1]) {
                    // Terminal point belongs to the last executed step, not a nonexistent next round.
                    double local=Math.Max(0,Math.Min(time-start,Math.Max(0,block.TotalSeconds-1e-8)));
                    double within=local%block.CycleSeconds;
                    foreach(var wave in block.Steps){if(within<wave.ScheduledDuration)return index;within-=wave.ScheduledDuration;index++;}
                    return index-1;
                }
                start=end;index+=block.Steps.Count;
            }
            return schedule.Waves.Length-1;
        }
        internal static Color SegmentColor(int index) {
            // Stable colors by step; no repeat-list allocation even for billion-cycle plans.
            double hue=((index*137.508+215)%360)/60;int sector=(int)hue;
            double f=hue-sector,v=.79,p=v*.45,q=v*(1-.55*f),t=v*(1-.55*(1-f));
            double r=0,g=0,b=0;
            switch(sector){case 0:r=v;g=t;b=p;break;case 1:r=q;g=v;b=p;break;case 2:r=p;g=v;b=t;break;case 3:r=p;g=q;b=v;break;case 4:r=t;g=p;b=v;break;default:r=v;g=p;b=q;break;}
            return Color.FromArgb((int)(255*r),(int)(255*g),(int)(255*b));
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);if(schedule==null||Width<260)return;
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var line=new Pen(Color.FromArgb(227,234,244)))g.DrawLine(line,16,0,Width-16,0);
            int active=progress==null?-1:progress.Segment-1;
            using(var ink=new SolidBrush(UiKit.Ink))using(var muted=new SolidBrush(UiKit.Muted))using(var clockFont=new Font(Font.FontFamily,14,FontStyle.Bold)) {
                string title=boardRun?"本轮步骤 · 主控板反馈":HasKnownDuration?"试验总进度 · 计划 "+SettingsStore.Time(schedule.Duration):"当前轮步骤 · "+(schedule.WaitsForFeedback?"按反馈完成，总时长不固定":"无限运行");
                g.DrawString(title,Font,ink,new RectangleF(18,9,Width-212,24));
                bar=new RectangleF(18,39,Math.Max(20,Width-215),17);
                int width=Math.Max(1,(int)bar.Width);int prev=-1,runStart=0;
                for(int pixel=0;pixel<=width;pixel++) {
                    int id=pixel==width?-1:HasKnownDuration?SegmentAt((pixel+.5)/width*schedule.Duration):Math.Min(schedule.Waves.Length-1,(int)((pixel+.5)/width*schedule.Waves.Length));
                    if(id!=prev){if(prev>=0)DrawSpan(g,prev,runStart,pixel,width,active);prev=id;runStart=pixel;}
                }
                double fraction=HasKnownDuration?Fraction:active<0?0:(active+.5)/Math.Max(1,schedule.Waves.Length);
                float x=bar.Left+(float)fraction*bar.Width;
                using(var cursor=new Pen(UiKit.Ink,2))g.DrawLine(cursor,x,bar.Top-4,x,bar.Bottom+4);
                string label=active<0?"等待开始":(active+1)+" · "+schedule.Waves[active].Name+(progress==null?"":" · 第 "+progress.Round+" 轮");
                if(active>=0){using(var brush=new SolidBrush(SegmentColor(active)))g.FillEllipse(brush,19,68,8,8);}
                g.DrawString(label,Font,muted,new RectangleF(32,62,Width-228,24));
                g.DrawString(ended?"总用时":"已运行",Font,muted,Width-177,9);
                g.DrawString(SettingsStore.Time(elapsed),clockFont,ink,new RectangleF(Width-177,33,166,32));
                g.DrawString(boardRun&&progress!=null&&progress.Board!=null?BoardStageText.Name(progress.Board.Point.Stage):
                    HasKnownDuration?(Fraction*100).ToString("0.#")+"% 计划进度":"持续计时",Font,muted,Width-177,67);
            }
        }
        void DrawSpan(Graphics g,int id,int start,int end,int width,int active) {
            float x=bar.Left+start*(bar.Width/width),w=(end-start)*(bar.Width/width);
            var color=SegmentColor(id);using(var light=new SolidBrush(Color.FromArgb(65,color)))g.FillRectangle(light,x,bar.Top,w,bar.Height);
            float fill=HasKnownDuration?Math.Max(0,Math.Min(w,(float)(bar.Width*Fraction)-(x-bar.Left))):(completed||id<active?w:0);
            using(var solid=new SolidBrush(color))if(fill>0)g.FillRectangle(solid,x,bar.Top,fill,bar.Height);
            if(!HasKnownDuration&&id==active)using(var hatch=new HatchBrush(HatchStyle.LightDownwardDiagonal,color,Color.Transparent))g.FillRectangle(hatch,x,bar.Top,w,bar.Height);
            if(w>28){using(var ink=new SolidBrush(UiKit.Ink))using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})g.DrawString((id+1).ToString(),Font,ink,new RectangleF(x,bar.Top,w,bar.Height),fmt);}
            using(var separator=new Pen(Color.White))g.DrawLine(separator,x,bar.Top,x,bar.Bottom);
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);string text="";
            if(schedule!=null&&bar.Contains(e.Location)) {
                double ratio=Math.Max(0,Math.Min(1,(e.X-bar.Left)/bar.Width));int id=HasKnownDuration?SegmentAt(ratio*schedule.Duration):Math.Min(schedule.Waves.Length-1,(int)(ratio*schedule.Waves.Length));
                if(id>=0)text=(id+1)+" · "+schedule.Waves[id].Name+(HasKnownDuration?" · 计划时刻 "+SettingsStore.Time(ratio*schedule.Duration):" · 顺序示意，宽度不代表时长");
            }
            if(text!=tooltip){tooltip=text;tip.SetToolTip(this,text);}
        }
        protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
    }
}
