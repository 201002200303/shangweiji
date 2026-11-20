using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MotorWorkbench
{
    // Rendering is independent from dispatch: changing the viewport never changes the experiment clock.
    internal sealed class TrialRunView : Panel
    {
        static readonly Color Blue=Color.FromArgb(36,100,218),Green=Color.FromArgb(6,128,110),Grid=Color.FromArgb(227,234,244);
        readonly InstrumentMonitor instruments = new InstrumentMonitor { Visible = false };
        readonly List<RunProgress> history=new List<RunProgress>();
        internal readonly AntdUI.Select view=TrialUi.Choice("40秒分页","整段总览","跟随窗口");
        internal readonly AntdUI.Select window=TrialUi.Choice("10 秒","30 秒","1 分钟","5 分钟","30 分钟");
        readonly FlowLayoutPanel toolbar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(14,8,10,4)};
        readonly WorkbenchButton follow, currentDisplay, extremaDisplay;
        internal readonly TrialTimeline timeline=new TrialTimeline{Dock=DockStyle.Bottom,Height=96};
        Segment[] waves=new Segment[0];RunProgress current;bool live,paused,dragging,compressed;string result;
        RectangleF plot;double left,span=10,dragLeft;int dragX;double secondLegStart=double.NaN;
        double? segmentClockOrigin;
        CurrentTrend currentTrend = new CurrentTrend();
        bool rawCurrent, showExtrema = true;
        internal double ViewStart {get{return left;}}
        internal double ViewSpan {get{return span;}}
        internal int HistoryCount {get{return history.Count;}}
        internal bool Paused {get{return paused;}}
        internal string TemperatureText { get; set; }
        public TrialRunView() {
            DoubleBuffered=true;BackColor=Color.White;Dock=DockStyle.Fill;
            view.Dock=window.Dock=DockStyle.None;view.Size=new Size(125,36);window.Size=new Size(120,36);window.SelectedIndex=1;
            follow=UiKit.Button("暂停跟随",()=>{paused=!paused;RefreshViewport();});follow.AutoSize=true;
            currentDisplay=UiKit.Button("查看原始点",()=>{rawCurrent=!rawCurrent;RefreshViewport();});
            currentDisplay.AutoSize=true;
            extremaDisplay=UiKit.Button("隐藏极值",()=>{showExtrema=!showExtrema;RefreshViewport();});
            extremaDisplay.AutoSize=true;
            toolbar.Controls.Add(view);toolbar.Controls.Add(window);toolbar.Controls.Add(follow);toolbar.Controls.Add(currentDisplay);toolbar.Controls.Add(extremaDisplay);
            Controls.Add(instruments);Controls.Add(toolbar);Controls.Add(timeline);
            view.SelectedIndexChanged+=delegate{paused=false;RefreshViewport();};window.SelectedIndexChanged+=delegate{view.SelectedIndex=2;paused=false;RefreshViewport();};
        }
        public void Start(TrialSchedule schedule,bool hardware, bool board=false) {
            instruments.Reset(); instruments.Visible=false; toolbar.Visible=true;
            timeline.Start(schedule,board);waves=schedule.Waves;live=hardware;current=null;result=null;history.Clear();currentTrend=new CurrentTrend();
            rawCurrent=false;paused=false;compressed=false;secondLegStart=double.NaN;segmentClockOrigin=null;RefreshViewport();
        }
        public void Add(RunProgress point) { Add(point, true); }
        public void Add(RunProgress point, bool redraw) {
            if(current!=null&&(point.Segment!=current.Segment||point.Round!=current.Round)) {
                history.Clear();currentTrend=new CurrentTrend();secondLegStart=double.NaN;segmentClockOrigin=null;compressed=false;paused=false;
            }
            if (!segmentClockOrigin.HasValue && point.DispatchTime.HasValue)
                segmentClockOrigin=point.DispatchTime.Value-point.SegmentTime;
            if(point.Leg==1&&double.IsNaN(secondLegStart))secondLegStart=ChartTime(point,false);
            if (point.Board != null) { instruments.Observe(point); instruments.Visible=true; toolbar.Visible=false; }
            current=point;timeline.Add(point,redraw);history.Add(point);
            if (IsLiveTrend) currentTrend.Add(ChartTime(point,true),point.Measured);
            // Bounded display history; keep temporal endpoints and measured/target extrema, raw CSV remains complete.
            if(history.Count>24000) {
                var reduced=new List<RunProgress>();
                for(int i=0;i<history.Count;i+=12) {
                    var block=history.Skip(i).Take(12).ToArray();var keep=new HashSet<RunProgress>{block[0],block[block.Length-1]};
                    keep.Add(block.OrderBy(p=>p.Target).First());keep.Add(block.OrderByDescending(p=>p.Target).First());
                    var measured=block.Where(p=>p.Measured.HasValue).ToArray();
                    if(measured.Length>0){keep.Add(measured.OrderBy(p=>p.Measured.Value).First());keep.Add(measured.OrderByDescending(p=>p.Measured.Value).First());}
                    var gap=block.FirstOrDefault(p=>!p.Measured.HasValue);if(gap!=null)keep.Add(gap);
                    reduced.AddRange(keep.OrderBy(p=>p.SegmentTime));
                }
                history.Clear();history.AddRange(reduced);compressed=true;
            }
            if (redraw) RefreshViewport();
        }
        // A timed group can end partway through a waveform.
        private double ScheduledSegmentDuration(Segment wave)
        {
            double duration = current.SegmentDuration > 0 ? current.SegmentDuration : wave.ScheduledDuration;
            return live ? Math.Max(duration, ChartTime(current,true)) : duration;
        }

        private double ChartTime(RunProgress point, bool measured)
        {
            double? timestamp = measured ? point.MeasurementTime ?? point.DispatchTime : point.DispatchTime;
            return live && timestamp.HasValue && segmentClockOrigin.HasValue
                ? Math.Max(0, timestamp.Value-segmentClockOrigin.Value) : point.SegmentTime;
        }

        public void UpdateClock(double seconds){timeline.UpdateClock(seconds);}
        public void End(string outcome){result=outcome;timeline.End(outcome);RefreshViewport();}
        private bool IsLiveTrend { get { return live && current != null && current.Segment > 0 &&
            current.Segment <= waves.Length && (waves[current.Segment - 1].Mode == ControlMode.Current || waves[current.Segment - 1].Mode == ControlMode.Velocity); } }
        internal void RefreshViewport() {
            if (instruments.Visible) { instruments.Redraw(); return; }
            window.Visible=view.SelectedIndex==2;follow.Text=paused?"恢复跟随":"暂停跟随";
            currentDisplay.Visible=IsLiveTrend;
            currentDisplay.Text=rawCurrent?"查看趋势":"查看原始点";
            extremaDisplay.Text=showExtrema?"隐藏极值":"显示极值";
            if(!paused&&current!=null&&current.Segment>0&&current.Segment<=waves.Length) {
                var w=waves[current.Segment-1];
                if(view.SelectedIndex==0) {
                    double duration=w.WaitsForFeedback?double.PositiveInfinity:ScheduledSegmentDuration(w);
                    PageRange(ChartTime(current,true),duration,out left,out span);
                } else if(view.SelectedIndex==1) {
                    left=0;
                    span=w.WaitsForFeedback?Math.Max(10,Math.Ceiling((current.SegmentTime+1)/10)*10):ScheduledSegmentDuration(w);
                    if(w.IsPositionPair&&w.WaitsForFeedback)span=Math.Max(span,TrialMotion.LegDuration(w,0)+TrialMotion.LegDuration(w,1)+2);
                } else {
                    span=new[]{10.0,30,60,300,1800}[Math.Max(0,window.SelectedIndex)];
                    left=Math.Max(0,ChartTime(current,true)-span*.8);
                }
            }
            Invalidate();
        }
        internal static void PageRange(double time,double duration,out double start,out double width) {
            double now=Math.Max(0,time);
            if(!double.IsPositiveInfinity(duration))now=Math.Min(now,duration);
            start=Math.Floor(now/40)*40;
            // Keep the terminal sample on the final page, including exact multiples of 40 s.
            if(!double.IsPositiveInfinity(duration)&&start>=duration)start=Math.Max(0,(Math.Ceiling(duration/40)-1)*40);
            width=double.IsPositiveInfinity(duration)?40:Math.Max(1e-9,Math.Min(40,duration-start));
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);if(e.Button==MouseButtons.Left&&plot.Contains(e.Location)){dragging=true;dragX=e.X;dragLeft=left;paused=true;Capture=true;RefreshViewport();}
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);if(dragging){left=Math.Max(0,dragLeft-(e.X-dragX)/Math.Max(1,plot.Width)*span);Invalidate();}
        }
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);dragging=false;Capture=false;}
        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);if(!plot.Contains(e.Location)||(ModifierKeys&Keys.Control)==0)return;
            double anchor=(e.X-plot.Left)/Math.Max(1,plot.Width),old=span;
            span=Math.Max(.1,Math.Min(QueueProgram.MaxDuration,span*(e.Delta>0?.8:1.25)));left=Math.Max(0,left+anchor*(old-span));paused=true;RefreshViewport();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e){base.OnMouseDoubleClick(e);if(plot.Contains(e.Location)){view.SelectedIndex=0;paused=false;RefreshViewport();}}
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);if(instruments.Visible)return;if(Width<180||Height<300)return;
            Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var title=new Font(Font.FontFamily,13,FontStyle.Bold))using(var ink=new SolidBrush(UiKit.Ink))using(var muted=new SolidBrush(UiKit.Muted))
            using(var goal=new Pen(Blue,2))using(var actual=new Pen(Green,2))using(var grid=new Pen(Grid)) {
                bool compact=Height<520;
                timeline.Height=compact?86:96;
                float top=toolbar.Bottom+(compact?4:8);
                int active=current==null?-1:current.Segment-1;
                g.DrawString("运行轨迹  ·  "+(live?"实机":"演练"),title,ink,18,top);
                if(active<0||active>=waves.Length)
                {
                    float temperatureY = Height - timeline.Height - 24;
                    g.DrawString(result??"正在准备试验…",Font,muted,new RectangleF(18,top+36,Width-36,Math.Max(24,temperatureY-top-36)));
                    DrawTemperature(g, muted, new RectangleF(18, temperatureY, Width - 42, 24));
                    return;
                }
                var w=waves[active];string unit=QueueProgram.Unit(w.Mode);
                bool trend=IsLiveTrend&&!rawCurrent;
                double duration=ScheduledSegmentDuration(w);
                string measured=current.Measured.HasValue ? current.Measured.Value.ToString("0.##")+" "+unit :
                    !live ? "离线演练无实测" : w.Mode==ControlMode.Torque ? "轴端扭矩未采集" : "暂无反馈";
                string error = current.TrackingError.HasValue
                    ? "    误差 " + current.TrackingError.Value.ToString("+0.##;-0.##;0") + " " + unit : "";
                g.DrawString((view.SelectedIndex==0&&!paused?"第 "+((int)(left/40)+1)+" 页 · ":"")+"第 "+current.Round+" 轮 · "+current.Segment+" / "+waves.Length+" · "+w.Name,Font,ink,new RectangleF(18,top+(compact?25:32),Width-36,22));
                string target = live && !current.HasSentTarget ? "未下发" : current.Target.ToString("0.##")+" "+unit;
                string source = !live ? "" : w.Mode==ControlMode.Position ? "（累计角度）" :
                    w.Mode==ControlMode.Velocity || w.Mode==ControlMode.Current ?
                        (current.CurrentReplyType==3 ? "（类型 3 回包）" : "（类型 1 回包）") : "";
                g.DrawString("蓝：给定 "+target+"     绿"+source+"："+measured+error+
                    (trend?"（光标读数为原始值）":""),Font,muted,new RectangleF(18,top+(compact?47:57),Width-36,22));
                plot=new RectangleF(96,top+(compact?74:88),Math.Max(10,Width-120),Math.Max(30,Height-timeline.Height-top-(compact?160:200)));
                double low,high;w.GetRange(out low,out high);
                if (w.IsPositionPair)
                {
                    double net = w.Offset + w.Amplitude;
                    double lastOffset = (w.PositionCycles - 1) * net;
                    low = Math.Min(0, Math.Min(w.Offset, net)) + Math.Min(0, lastOffset);
                    high = Math.Max(0, Math.Max(w.Offset, net)) + Math.Max(0, lastOffset);
                }
                foreach (var p in history)
                {
                    double time = ChartTime(p, true);
                    if (time < left || time > left + span) continue;
                    low = Math.Min(low, p.Target);
                    high = Math.Max(high, p.Target);
                    if (!trend&&p.Measured.HasValue) { low=Math.Min(low,p.Measured.Value); high=Math.Max(high,p.Measured.Value); }
                }
                if (trend)
                {
                    foreach(var bucket in currentTrend.Buckets)
                    {
                        if(bucket.LastTime<left||bucket.FirstTime>left+span)continue;
                        low=Math.Min(low,bucket.Low);
                        high=Math.Max(high,bucket.High);
                    }
                }
                double pad=Math.Max((high-low)*.12,Math.Max(.01,Math.Abs(high)*.05));low-=pad;high+=pad;
                Func<double,float> x=t=>plot.Left+(float)((t-left)/span)*plot.Width;
                Func<double,float> y=v=>plot.Bottom-(float)((v-low)/(high-low))*plot.Height;
                bool useMeasured = live && w.Mode != ControlMode.Torque;
                ChartExtremum[] extrema = showExtrema ? FindVisibleExtrema(useMeasured) : null;
                Color extremaColor = useMeasured ? Green : Blue;
                double[] yTicks = ChartScale.NiceTicks(low, high, plot.Height < 100 ? 3 : 5);
                float maxLeftWidth = 0;
                foreach (double value in yTicks)
                {
                    float yy = y(value);
                    if (yy < plot.Top - 2 || yy > plot.Bottom + 2) continue;
                    g.DrawLine(grid, plot.Left, yy, plot.Right, yy);
                    bool collides = extrema != null && extrema.Any(pt => Math.Abs(yy - y(pt.Value)) < 16);
                    if (!collides)
                    {
                        string yTickText = value.ToString("0.###");
                        maxLeftWidth = Math.Max(maxLeftWidth, g.MeasureString(yTickText, Font).Width + 6);
                        using (var align = new StringFormat { Alignment = StringAlignment.Far })
                            g.DrawString(yTickText, Font, muted, new RectangleF(24, yy - 8, 66, 20), align);
                    }
                }
                if (extrema != null)
                    foreach (var pt in extrema)
                        maxLeftWidth = Math.Max(maxLeftWidth, g.MeasureString(pt.Value.ToString("0.###"), Font).Width + 11);
                for (int i = 0; i <= 4; i++)
                {
                    double t = left + span * i / 4; float xx = x(t); g.DrawLine(grid, xx, plot.Top, xx, plot.Bottom);
                    string label = span >= 120 ? SettingsStore.Time(t) : t.ToString(span < .1 ? "0.######" : "0.#");
                    float labelX = Math.Max(0, Math.Min(Width - 106, xx - 53));
                    using (var format = new StringFormat { Alignment = StringAlignment.Center })
                        g.DrawString(label, Font, muted, new RectangleF(labelX, plot.Bottom + 4, 106, 20), format);
                }
                string yAxisLabel = (w.Mode == ControlMode.Torque ? "电机扭矩" : QueueProgram.ModeNames[(int)w.Mode]) + " (" + unit + ")";
                ChartScale.DrawVerticalAxisTitle(g, Font, muted, plot, yAxisLabel, maxLeftWidth);
                string xAxisLabel = "时间 (s)";
                float xLabelW = g.MeasureString(xAxisLabel, Font).Width;
                float titleX = plot.Left + (plot.Width - xLabelW) / 2;
                if (!string.IsNullOrEmpty(TemperatureText))
                {
                    const float gap = 12;
                    float availableWidth = Math.Max(0, plot.Width - xLabelW - gap);
                    float temperatureWidth = Math.Min(availableWidth, g.MeasureString(TemperatureText, Font).Width + 2);
                    float temperatureX = plot.Right - temperatureWidth;
                    titleX = Math.Max(plot.Left, Math.Min(titleX, temperatureX - xLabelW - gap));
                    DrawTemperature(g, ink, new RectangleF(temperatureX, plot.Bottom + 21, temperatureWidth, 22));
                }
                g.DrawString(xAxisLabel, Font, muted, titleX, plot.Bottom + 21);
                var saved=g.Save();g.SetClip(plot);
                bool envelope=!live&&w.Action==StepAction.Wave&&w.Frequency*span>plot.Width/8;
                if(envelope) {
                    double lo,hi;w.GetRange(out lo,out hi);float l=x(Math.Max(0,left)),r=x(Math.Min(duration,left+span));
                    using(var fill=new SolidBrush(Color.FromArgb(28,Blue)))if(r>l)g.FillRectangle(fill,l,y(hi),r-l,y(lo)-y(hi));
                    if(r>l){g.DrawLine(goal,l,y(lo),r,y(lo));g.DrawLine(goal,l,y(hi),r,y(hi));}
                } else if(!live&&w.Action==StepAction.Wave) {
                    PointF? prev=null;int n=Math.Max(100,Math.Min(4000,(int)plot.Width*2));
                    for(int i=0;i<=n;i++){double t=left+span*i/n;if(t>duration){prev=null;continue;}var next=new PointF(x(t),y(w.RepeatedValueAt(t)));if(prev.HasValue)g.DrawLine(goal,prev.Value,next);prev=next;}
                } else if(!live&&w.Action==StepAction.PositionTimed) {
                    PointF? prev=null;
                    for (int i = 0; i <= 800; i++)
                    {
                        double t = left + span * i / 800;
                        if (t > duration) break;
                        int cycle = Math.Min(w.PositionCycles - 1, (int)Math.Floor(t / w.Duration));
                        double cycleTime = t - cycle * w.Duration;
                        int leg = cycleTime < w.FirstLegSeconds ? 0 : 1;
                        double from = leg == 0 ? 0 : w.Offset;
                        double to = w.Offset + (leg == 1 ? w.Amplitude : 0);
                        double value = TrialMotion.Curve(w, from, to,
                            cycleTime - (leg == 1 ? w.FirstLegSeconds : 0), TrialMotion.LegDuration(w, leg));
                        var next = new PointF(x(t), y(value + cycle * (w.Offset + w.Amplitude)));
                        if (prev.HasValue) g.DrawLine(goal, prev.Value, next);
                        prev = next;
                    }
                }
                // Adaptive trajectories have no fixed future completion time; plot actual sent targets only.
                if(trend) DrawCurrentTrend(g,actual,x,y);
                if(!envelope)DrawHistory(g,goal,x,y,false);
                if(!trend)DrawHistory(g,actual,x,y,true);
                if(!double.IsNaN(secondLegStart)){using(var dash=new Pen(Color.FromArgb(160,170,190))){dash.DashStyle=DashStyle.Dot;g.DrawLine(dash,x(secondLegStart),plot.Top,x(secondLegStart),plot.Bottom);}}
                float cursor=x(ChartTime(current,true));using(var pen=new Pen(Color.FromArgb(100,125,160))){pen.DashStyle=DashStyle.Dash;g.DrawLine(pen,cursor,plot.Top,cursor,plot.Bottom);}
                if(current.Event!="skipped_late"&&(!live||current.HasSentTarget))Dot(g,Blue,x(ChartTime(current,false)),y(current.Target));if(current.Measured.HasValue)Dot(g,Green,cursor,y(current.Measured.Value));
                if(extrema != null) DrawExtremaGuides(g, extremaColor, x, y, extrema);
                g.Restore(saved);
                if (extrema != null)
                {
                    ChartScale.DrawAxisBadges(g, Font, extremaColor, plot, extrema, y);
                    DrawExtremaSummary(g, unit, top, extrema);
                }
                string help=envelope?"周期密集：显示范围包络，切换跟随窗口或 Ctrl＋滚轮查看细节。":paused?"视图已暂停 · 拖动回看，点击恢复跟随回到当前位置。":"游标表示当前进度 · 拖动回看 · Ctrl＋滚轮缩放 · 双击恢复40秒分页";
                if(trend)help=currentTrend.Combined?"绿线：分窗均值（长时合并） · 淡线：原始最小至最大 · CSV 完整。":
                    "绿线：每 50 ms 均值 · 淡线：原始最小至最大 · 可切换原始点。";
                else if(compressed)help+="  历史为保峰抽样，CSV 完整。";
                g.DrawString(help,Font,muted,new RectangleF(18,plot.Bottom+(compact?38:42),Width-36,compact?20:34));
                g.DrawString(result??current.Notice??current.MotionState??"运行中",Font,ink,new RectangleF(18,plot.Bottom+(compact?58:78),Width-36,Math.Max(22,Height-timeline.Height-plot.Bottom-(compact?58:78))));
            }
        }

        private void DrawTemperature(Graphics graphics, Brush brush, RectangleF bounds)
        {
            if (string.IsNullOrEmpty(TemperatureText) || bounds.Width <= 0) return;
            using (var format = new StringFormat
            {
                Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            })
                graphics.DrawString(TemperatureText, Font, brush, bounds, format);
        }

        private void DrawCurrentTrend(Graphics g, Pen pen, Func<double,float> x, Func<double,float> y)
        {
            PointF? previous=null;
            using(var range=new Pen(Color.FromArgb(75,Green)))
            {
                foreach(var bucket in currentTrend.Buckets)
                {
                    if(bucket.LastTime<left||bucket.FirstTime>left+span)continue;
                    float xx=x(bucket.Time);
                    g.DrawLine(range,xx,y(bucket.Low),xx,y(bucket.High));
                    var point=new PointF(xx,y(bucket.Average));
                    if(previous.HasValue&&!bucket.GapBefore&&!bucket.ContainsGap)g.DrawLine(pen,previous.Value,point);
                    else g.DrawEllipse(pen,point.X,point.Y,1,1);
                    previous=bucket.ContainsGap?(PointF?)null:point;
                }
            }
        }
        void DrawHistory(Graphics g,Pen pen,Func<double,float> x,Func<double,float> y,bool actual) {
            PointF? prev=null;double lastTime=-1;
            foreach(var p in history){double? value=actual?p.Measured:(p.Event=="skipped_late"||(live&&!p.HasSentTarget)?(double?)null:p.Target);
                if(!value.HasValue){prev=null;continue;}double time=ChartTime(p,actual);var next=new PointF(x(time),y(value.Value));
                if(prev.HasValue&&time>=lastTime)g.DrawLine(pen,prev.Value,next);prev=next;lastTime=time;}
        }
        private ChartExtremum[] FindVisibleExtrema(bool useMeasured)
        {
            double minT = 0, maxT = 0, minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            foreach (var p in history)
            {
                double? v = useMeasured ? p.Measured : (p.Event == "skipped_late" || (live && !p.HasSentTarget) ? (double?)null : p.Target);
                if (!v.HasValue) continue;
                double t = ChartTime(p, useMeasured);
                if (t < left || t > left + span) continue;
                if (v.Value < minV) { minV = v.Value; minT = t; }
                if (v.Value > maxV) { maxV = v.Value; maxT = t; }
            }
            if (double.IsInfinity(minV)) return null;
            if (Math.Abs(maxV - minV) < 1e-9) return new[] { new ChartExtremum(maxT, maxV, true) };
            return new[] { new ChartExtremum(maxT, maxV, true), new ChartExtremum(minT, minV, false) };
        }

        private void DrawExtremaGuides(Graphics g, Color color, Func<double, float> x, Func<double, float> y, ChartExtremum[] extrema)
        {
            using (var guide = new Pen(Color.FromArgb(145, color), 1) { DashStyle = DashStyle.Dash })
            using (var ring = new Pen(color, 1.8f))
            using (var fill = new SolidBrush(Color.White))
            {
                foreach (var pt in extrema)
                {
                    float px = x(pt.Time), py = y(pt.Value);
                    if (py < plot.Top - 2 || py > plot.Bottom + 2) continue;
                    g.DrawLine(guide, plot.Left, py, px, py);
                    g.FillEllipse(fill, px - 3.5f, py - 3.5f, 7, 7);
                    g.DrawEllipse(ring, px - 3.5f, py - 3.5f, 7, 7);
                }
            }
        }

        private void DrawExtremaSummary(Graphics g, string unit, float top, ChartExtremum[] extrema)
        {
            string summary = extrema.Length == 1
                ? "极值 " + extrema[0].Value.ToString("0.###") + " " + unit
                : string.Format("最大 {0:0.###} {1} ({2:0.##}s)  ·  最小 {3:0.###} {1} ({4:0.##}s)",
                    extrema[0].Value, unit, extrema[0].Time, extrema[1].Value, extrema[1].Time);
            using (var brush = new SolidBrush(Color.FromArgb(95, 110, 130)))
            {
                float sw = g.MeasureString(summary, Font).Width;
                g.DrawString(summary, Font, brush, Math.Max(180, plot.Right - sw), top + 3);
            }
        }

        static void Dot(Graphics g,Color color,float x,float y){using(var brush=new SolidBrush(color))g.FillEllipse(brush,x-4,y-4,8,8);}
    }
}
