using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class WaveCanvas : Panel, IMessageFilter
    {
        private sealed class Axis
        {
            public double Low;
            public double High;
            public double Center;
            public double Span;
        }

        private const int LeftMargin = 96;
        private const int RightMargin = 33;
        private static readonly Color[] Colors =
        {
            Color.FromArgb(37, 99, 235), Color.FromArgb(14, 145, 130),
            Color.FromArgb(128, 75, 197), Color.FromArgb(189, 105, 23)
        };
        private Segment[] queue = new Segment[0];
        private ControlMode[] modes = new ControlMode[0];
        private readonly Dictionary<ControlMode, Axis> axes = new Dictionary<ControlMode, Axis>();
        private double duration, viewStart, viewSpan, sampleOffset;
        private bool compact;
        private int dragLane = -1;
        private bool axisDrag;
        private Point dragOrigin;
        private double dragTime, dragCenter;
        private Point? hover;

        private BoardChartPoint[] loadPreview = new BoardChartPoint[0];
        public int LaneCount { get { return modes.Length + (loadPreview.Length == 0 ? 0 : 1); } }
        public bool Samples { get; set; }
        public bool ShowExtrema { get; set; }
        public bool TrialSampling { get; set; }
        public bool RequireControlWheel { get; set; }
        public bool ScrollGraphs { get; set; }

        public WaveCanvas()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            ShowExtrema = true;
        }

        public void SetWaves(Segment[] waves, bool compactView, double samplingOffset = 0, bool preserveView = false)
        {
            loadPreview = new BoardChartPoint[0];
            if (waves.Any(w => w.BrakeTargetNm > 0))
            {
                var points = new List<BoardChartPoint>();
                double start = 0;
                foreach (var wave in waves)
                {
                    double end = start + wave.Duration;
                    double target = wave.BrakeTargetNm;
                    if (wave.CoupledLoad != null)
                    {
                        points.Add(new BoardChartPoint { Time = start, Target = 0 });
                        double ramp = Math.Min(wave.Duration, target / wave.CoupledLoad.RampNmPerSecond);
                        start += ramp;
                        target = ramp * wave.CoupledLoad.RampNmPerSecond;
                    }
                    points.Add(new BoardChartPoint { Time = start, Target = target });
                    points.Add(new BoardChartPoint { Time = end, Target = target });
                    start = end;
                }
                loadPreview = points.ToArray();
            }
            double total = waves.Sum(w => w.Duration);
            ControlMode[] nextModes = waves.Select(w => w.Mode).Distinct().ToArray();
            preserveView &= total == duration && modes.SequenceEqual(nextModes)
                && waves.Length == queue.Length && waves.Select(w => w.Frequency).SequenceEqual(queue.Select(w => w.Frequency));
            queue = waves;
            modes = nextModes;
            duration = total;
            compact = compactView;
            sampleOffset = samplingOffset;
            foreach (ControlMode mode in modes)
            {
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (Segment wave in queue.Where(w => w.Mode == mode))
                {
                    double bottom, top;
                    wave.GetRange(out bottom, out top);
                    low = Math.Min(low, bottom);
                    high = Math.Max(high, top);
                }
                double pad = Math.Max((high - low) * .12, Math.Max(Math.Max(Math.Abs(low), Math.Abs(high)) * .05, .01));
                Axis axis;
                if (!axes.TryGetValue(mode, out axis)) axes[mode] = axis = new Axis();
                bool automatic = axis.Span == axis.High - axis.Low && axis.Center == (axis.Low + axis.High) / 2;
                axis.Low = low - pad;
                axis.High = high + pad;
                if (automatic) ResetAxis(axis);
            }

            if (!preserveView) ResetView();
            else Invalidate();
        }

        public void ResetView()
        {
            viewStart = 0;
            viewSpan = duration;
            if (compact && queue.Length == 1 && queue[0].Frequency > 0)
                viewSpan = Math.Min(duration, 3 / queue[0].Frequency);
            foreach (Axis axis in axes.Values) ResetAxis(axis);
            Invalidate();
        }

        private static void ResetAxis(Axis axis)
        {
            axis.Center = (axis.Low + axis.High) / 2;
            axis.Span = axis.High - axis.Low;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Application.AddMessageFilter(this);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Application.RemoveMessageFilter(this);
            base.OnHandleDestroyed(e);
        }

        public bool PreFilterMessage(ref Message message)
        {
            // WM_MOUSEWHEEL normally goes to the focused control, including numeric editors.
            if (message.Msg != 0x020A || !Visible) return false;
            Control recipient = Control.FromChildHandle(message.HWnd);
            if (recipient == null || recipient.FindForm() != FindForm()) return false;
            long packed = message.LParam.ToInt64();
            var screen = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
            Point point = PointToClient(screen);
            if (!ClientRectangle.Contains(point)) return false;
            for (Control parent = Parent; parent != null; parent = parent.Parent)
                if (!parent.ClientRectangle.Contains(parent.PointToClient(screen))) return false;
            int delta = unchecked((short)(message.WParam.ToInt64() >> 16));
            if ((ScrollGraphs || (RequireControlWheel && (Control.ModifierKeys & Keys.Control) == 0)) && Parent is ScrollableControl)
            {
                var host = (ScrollableControl)Parent;
                int offset = Math.Max(0, -host.AutoScrollPosition.Y - delta);
                host.AutoScrollPosition = new Point(0, offset);
                return true;
            }
            Zoom(point, delta);
            return true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ScrollGraphs || (RequireControlWheel && (Control.ModifierKeys & Keys.Control) == 0) || !Zoom(e.Location, e.Delta))
            {
                base.OnMouseWheel(e);
                return;
            }
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private RectangleF PlotArea(int lane)
        {
            float height = (float)Height / LaneCount;
            return new RectangleF(LeftMargin, lane * height + 29,
                Math.Max(1, Width - LeftMargin - RightMargin), Math.Max(1, height - 68));
        }

        private int HitLane(Point point)
        {
            for (int lane = 0; lane < modes.Length; lane++)
            {
                RectangleF area = PlotArea(lane);
                if (point.X >= 0 && point.X <= area.Right && point.Y >= area.Top && point.Y <= area.Bottom)
                    return lane;
            }
            return -1;
        }

        private bool Zoom(Point point, int delta)
        {
            int lane = HitLane(point);
            if (lane < 0 || delta == 0) return false;
            RectangleF area = PlotArea(lane);
            double factor = Math.Pow(.75, delta / 120.0);
            if (point.X < area.Left)
            {
                Axis axis = axes[modes[lane]];
                double fraction = .5 - (point.Y - area.Top) / area.Height;
                double span = Clamp(axis.Span * factor, (axis.High - axis.Low) / 500, (axis.High - axis.Low) * 100);
                axis.Center += (axis.Span - span) * fraction;
                axis.Span = span;
            }
            else
            {
                double fraction = (point.X - area.Left) / area.Width;
                double span = Clamp(viewSpan * factor, Math.Min(.01, duration), duration);
                viewStart = Clamp(viewStart + (viewSpan - span) * fraction, 0, duration - span);
                viewSpan = span;
            }
            hover = point;
            Invalidate();
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragLane = HitLane(e.Location);
            if (dragLane < 0) return;
            axisDrag = e.X < PlotArea(dragLane).Left;
            dragOrigin = e.Location;
            dragTime = viewStart;
            dragCenter = axes[modes[dragLane]].Center;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            hover = e.Location;
            if (dragLane >= 0)
            {
                RectangleF area = PlotArea(dragLane);
                Axis axis = axes[modes[dragLane]];
                if (!axisDrag)
                    viewStart = Clamp(dragTime - (e.X - dragOrigin.X) * viewSpan / area.Width, 0, duration - viewSpan);
                axis.Center = dragCenter + (e.Y - dragOrigin.Y) * axis.Span / area.Height;
                Cursor = Cursors.SizeAll;
            }
            else
            {
                int lane = HitLane(e.Location);
                Cursor = lane < 0 ? Cursors.Default : e.X < LeftMargin ? Cursors.SizeNS : Cursors.Cross;
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) dragLane = -1;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = null;
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) ResetView();
        }

        private static double Clamp(double value, double low, double high)
        {
            return Math.Max(low, Math.Min(high, value));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (queue.Length == 0)
            {
                e.Graphics.DrawString("添加或选择波形，查看目标曲线", Font, Brushes.Gray, 24, 30);
                return;
            }
            if (Width < 180 || viewSpan <= 0) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            for (int lane = 0; lane < modes.Length; lane++)
            {
                RectangleF area = PlotArea(lane);
                if (area.Bottom < e.ClipRectangle.Top || area.Top - 29 > e.ClipRectangle.Bottom) continue;
                DrawLane(e.Graphics, lane, area);
            }
            if (loadPreview.Length != 0)
            {
                var area = PlotArea(modes.Length);
                e.Graphics.DrawString("外部负载计划 · 斜坡与保持示意", Font, Brushes.DimGray, area.Left, area.Top - 25);
                BoardChart.Draw(e.Graphics, Font, area, viewStart, viewSpan, "外部扭矩 (N·m)", loadPreview, ShowExtrema, false);
            }
        }

        private void DrawLane(Graphics graphics, int lane, RectangleF area)
        {
            ControlMode mode = modes[lane];
            Axis axis = axes[mode];
            Func<double, float> x = time => area.Left + (float)((time - viewStart) / viewSpan) * area.Width;
            Func<double, float> y = value => area.Top + (float)(.5 - (value - axis.Center) / axis.Span) * area.Height;
            Color color = Colors[(int)mode];
            using (var curve = new Pen(color, 2))
            using (var grid = new Pen(Color.FromArgb(230, 235, 243)))
            using (var ink = new SolidBrush(Color.FromArgb(46, 60, 79)))
            {
                string unit = QueueProgram.Unit(mode);
                string yTitle = (mode == ControlMode.Torque ? "电机扭矩给定" : QueueProgram.ModeNames[(int)mode]) + " (" + unit + ")";
                double yLow = axis.Center - axis.Span / 2, yHigh = axis.Center + axis.Span / 2;
                var yTicks = ChartScale.NiceTicks(yLow, yHigh, 5);
                var extrema = ShowExtrema ? FindExtrema(mode) : null;
                float maxLeftWidth = 0;
                foreach (double value in yTicks)
                {
                    float yy = y(value);
                    graphics.DrawLine(grid, area.Left, yy, area.Right, yy);
                    if (extrema != null && extrema.Any(pt => Math.Abs(y(pt.Value) - yy) < 16)) continue;
                    string yLabel = value.ToString("0.####");
                    float yw = graphics.MeasureString(yLabel, Font).Width;
                    maxLeftWidth = Math.Max(maxLeftWidth, yw + 6);
                    graphics.DrawString(yLabel, Font, ink, Math.Max(24, area.Left - yw - 6), yy - 8);
                }
                if (extrema != null)
                    foreach (var pt in extrema)
                        maxLeftWidth = Math.Max(maxLeftWidth, graphics.MeasureString(pt.Value.ToString("0.###"), Font).Width + 11);
                ChartScale.DrawVerticalAxisTitle(graphics, Font, ink, area, yTitle, maxLeftWidth);
                for (int tick = 0; tick <= 4; tick++)
                {
                    double time = viewStart + viewSpan * tick / 4;
                    graphics.DrawLine(grid, x(time), area.Top, x(time), area.Bottom);
                    string label = time.ToString("0.###");
                    float width = graphics.MeasureString(label, Font).Width;
                    graphics.DrawString(label, Font, ink, Math.Min(Width - width, Math.Max(0, x(time) - width / 2)), area.Bottom + 3);
                }
                string xTitle = "时间 (s)";
                float xTitleWidth = graphics.MeasureString(xTitle, Font).Width;
                graphics.DrawString(xTitle, Font, ink, area.Left + (area.Width - xTitleWidth) / 2, area.Bottom + 19);

                GraphicsState saved = graphics.Save();
                graphics.SetClip(area, CombineMode.Intersect);
                double start = 0;
                Segment previous = null;
                foreach (Segment wave in queue)
                {
                    double from = Math.Max(0, viewStart - start);
                    double to = Math.Min(wave.Duration, viewStart + viewSpan - start);
                    if (wave.Mode == mode && from < to)
                    {
                        if(previous!=null && previous.Mode==mode && start>=viewStart && start<=viewStart+viewSpan) {
                            using(var boundary=new Pen(Color.FromArgb(145,color),1)){boundary.DashStyle=DashStyle.Dash;
                                graphics.DrawLine(boundary,x(start),y(previous.At(previous.Duration)),x(start),y(wave.At(0)));}
                        }
                        DrawWave(graphics, curve, wave, start, from, to, x, y);
                        if (Samples) DrawSamples(graphics, ink, wave, start, from, to, x, y);
                    }
                    start += wave.Duration;
                    previous = wave;
                }
                if (extrema != null) DrawExtremaGuides(graphics, color, area, extrema, x, y);
                graphics.Restore(saved);
                if (extrema != null) DrawExtremaLeftBadgesAndSummary(graphics, color, unit, area, extrema, y, !hover.HasValue || !area.Contains(hover.Value));
                DrawCursor(graphics, grid, ink, lane, area, x, y);
            }
        }

        private static void DrawWave(Graphics graphics, Pen curve, Segment wave, double start, double from, double to,
            Func<double, float> x, Func<double, float> y)
        {
            float left = x(start + from);
            float right = x(start + to);
            int columns = Math.Max(2, (int)Math.Ceiling(right) - (int)Math.Floor(left));
            bool dense = wave.Frequency > 0 && (to - from) * wave.Frequency > columns / 2.0;
            if(wave.Times!=null) {
                var knots=new List<PointF>();knots.Add(new PointF(x(start+from),y(wave.At(from))));
                for(int i=0;i<wave.Times.Length;i++) {
                    double t=wave.Times[i]/wave.Times[wave.Times.Length-1]*wave.Duration;
                    if(t<=from||t>to)continue;
                    if(wave.StepPoints&&i>0)knots.Add(new PointF(x(start+t),y(wave.Values[i-1])));
                    knots.Add(new PointF(x(start+t),y(wave.Values[i])));
                }
                knots.Add(new PointF(x(start+to),y(wave.At(to))));graphics.DrawLines(curve,knots.ToArray());return;
            }
            if(wave.Shape=="脉冲"&&!dense) {
                var times=new List<double>{from,to};double shift=wave.PhaseDegrees/360.0;
                long first=(long)Math.Floor(from*wave.Frequency+shift)-1,last=(long)Math.Ceiling(to*wave.Frequency+shift)+1;
                for(long k=first;k<=last;k++)foreach(double fraction in new[]{0.0,wave.Duty}){double t=(k+fraction-shift)/wave.Frequency;if(t>from&&t<to)times.Add(t);}
                times.Sort();var knots=new List<PointF>();foreach(double t in times){if(t>from)knots.Add(new PointF(x(start+t),y(wave.At(t-1e-8/wave.Frequency))));knots.Add(new PointF(x(start+t),y(wave.At(t))));}
                graphics.DrawLines(curve,knots.ToArray());return;
            }
            if (!dense)
            {
                int count = Math.Max(2, Math.Min(4000, columns * 3));
                var points = new PointF[count + 1];
                for (int i = 0; i <= count; i++)
                {
                    double time = from + (to - from) * i / count;
                    points[i] = new PointF(x(start + time), y(wave.At(time)));
                }
                graphics.DrawLines(curve, points);
                return;
            }
            var upper = new PointF[columns];
            var lower = new PointF[columns];
            for (int column = 0; column < columns; column++)
            {
                double t0 = from + (to - from) * column / columns;
                double t1 = from + (to - from) * (column + 1) / columns;
                double low, high;
                SampleRange(wave, t0, t1, out low, out high);
                float px = left + (right - left) * (column + .5f) / columns;
                upper[column] = new PointF(px, y(high));
                lower[column] = new PointF(px, y(low));
            }
            var outline = new PointF[columns * 2];
            for (int column = 0; column < columns; column++) outline[column] = upper[column];
            for (int column = 0; column < columns; column++) outline[columns + column] = lower[columns - 1 - column];
            using (var fill = new SolidBrush(Color.FromArgb(72, curve.Color)))
                graphics.FillPolygon(fill, outline);
            graphics.DrawLines(curve, upper);
            graphics.DrawLines(curve, lower);
        }

        private static void SampleRange(Segment wave, double start, double end, out double low, out double high)
        {
            if (wave.Frequency > 0
                && (wave.Shape == "正弦" || wave.Shape == "三角"))
            {
                var partial=wave.Copy();partial.PhaseDegrees+=start*wave.Frequency*360;partial.Duration=end-start;
                partial.GetRange(out low,out high);
                return;
            }
            if(wave.Shape=="脉冲"){wave.GetRange(out low,out high);return;}
            low = high = wave.At(start);
            for (int i = 1; i <= 8; i++)
            {
                double value = wave.At(start + (end - start) * i / 8);
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }
        }

        private void DrawSamples(Graphics graphics, Brush ink, Segment wave, double start, double from, double to,
            Func<double, float> x, Func<double, float> y)
        {
            double tick = TrialSampling ? WaveRunner.TrialPeriod(wave) : WaveRunner.PeriodMs / 1000.0;
            double origin = TrialSampling ? 0 : sampleOffset + start;
            long first = (long)Math.Ceiling((origin + from - 1e-9) / tick);
            long stride = Math.Max(1L, (long)Math.Ceiling((to - from) / tick / 1200));
            for (long index = first; ; index += stride)
            {
                double time = index * tick - origin;
                if (time > to || time >= wave.Duration - 1e-9) break;
                double target = wave.At(Math.Max(0, time));
                if(wave.Mode==ControlMode.Current||wave.Mode==ControlMode.Torque)target=Math.Round(target,2,MidpointRounding.AwayFromZero);
                graphics.FillEllipse(ink, x(start + time) - 2, y(target) - 2, 4, 4);
            }
        }

        private ChartExtremum[] FindExtrema(ControlMode mode)
        {
            double minT = 0, maxT = 0, minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            double start = 0;
            Action<double, double> consider = (t, v) =>
            {
                if (v < minV) { minV = v; minT = t; }
                if (v > maxV) { maxV = v; maxT = t; }
            };
            foreach (Segment wave in queue)
            {
                double from = Math.Max(0, viewStart - start);
                double to = Math.Min(wave.Duration, viewStart + viewSpan - start);
                if (wave.Mode == mode && from < to)
                {
                    consider(start + from, wave.At(from));
                    consider(start + to, wave.At(to));
                    for (int i = 1; i < 200; i++)
                    {
                        double t = from + (to - from) * i / 200.0;
                        consider(start + t, wave.At(t));
                    }
                    if (wave.Times != null)
                    {
                        for (int i = 0; i < wave.Times.Length; i++)
                        {
                            double t = wave.Times[i] / wave.Times[wave.Times.Length - 1] * wave.Duration;
                            if (t > from && t < to) consider(start + t, wave.Values[i]);
                        }
                    }
                    else if (wave.Frequency > 0 && (wave.Shape == "正弦" || wave.Shape == "三角"))
                    {
                        double[] extrema = wave.Shape == "正弦" ? new[] { .25, .75 } : new[] { 0.0, .5 };
                        double shift = wave.PhaseDegrees / 360.0;
                        long k0 = (long)Math.Floor(from * wave.Frequency + shift) - 1;
                        long k1 = (long)Math.Ceiling(to * wave.Frequency + shift) + 1;
                        for (long k = k0; k <= k1; k++)
                        {
                            foreach (double e in extrema)
                            {
                                double t = (k + e - shift) / wave.Frequency;
                                if (t >= from && t <= to) consider(start + t, wave.At(t));
                            }
                        }
                    }
                }
                start += wave.Duration;
            }
            if (double.IsInfinity(minV)) return null;
            if (Math.Abs(maxV - minV) < 1e-9) return new[] { new ChartExtremum(maxT, maxV, true) };
            return new[] { new ChartExtremum(maxT, maxV, true), new ChartExtremum(minT, minV, false) };
        }

        private static void DrawExtremaGuides(Graphics g, Color color, RectangleF area, ChartExtremum[] extrema,
            Func<double, float> x, Func<double, float> y)
        {
            using (var guide = new Pen(Color.FromArgb(145, color), 1) { DashStyle = DashStyle.Dash })
            using (var ring = new Pen(color, 1.8f))
            using (var fill = new SolidBrush(Color.White))
            {
                foreach (var pt in extrema)
                {
                    float px = x(pt.Time), py = y(pt.Value);
                    if (py < area.Top - 2 || py > area.Bottom + 2) continue;
                    g.DrawLine(guide, area.Left, py, px, py);
                    g.FillEllipse(fill, px - 3.5f, py - 3.5f, 7, 7);
                    g.DrawEllipse(ring, px - 3.5f, py - 3.5f, 7, 7);
                }
            }
        }

        private void DrawExtremaLeftBadgesAndSummary(Graphics g, Color color, string unit, RectangleF area,
            ChartExtremum[] extrema, Func<double, float> y, bool showSummary)
        {
            ChartScale.DrawAxisBadges(g, Font, color, area, extrema, y);
            if (!showSummary) return;
            string summary = extrema.Length == 1
                ? "极值 " + extrema[0].Value.ToString("0.###") + " " + unit
                : string.Format("最大 {0:0.###} {1} ({2:0.##}s)  ·  最小 {3:0.###} {1} ({4:0.##}s)",
                    extrema[0].Value, unit, extrema[0].Time, extrema[1].Value, extrema[1].Time);
            using (var brush = new SolidBrush(Color.FromArgb(95, 110, 130)))
            {
                float sw = g.MeasureString(summary, Font).Width;
                g.DrawString(summary, Font, brush, Math.Max(area.Left, area.Right - sw), area.Top - 24);
            }
        }

        private void DrawCursor(Graphics graphics, Pen grid, Brush ink, int lane, RectangleF area,
            Func<double, float> x, Func<double, float> y)
        {
            if (!hover.HasValue || !area.Contains(hover.Value)) return;
            double time = viewStart + (hover.Value.X - area.Left) * viewSpan / area.Width;
            double start = 0;
            foreach (Segment wave in queue)
            {
                if (time >= start && time < start + wave.Duration && wave.Mode == modes[lane])
                {
                    double value = wave.At(time - start);
                    float marker = y(value);
                    graphics.DrawLine(grid, x(time), area.Top, x(time), area.Bottom);
                    if (marker >= area.Top && marker <= area.Bottom)
                        graphics.FillEllipse(ink, x(time) - 3, marker - 3, 6, 6);
                    string label = string.Format("{0:0.###} s   {1:0.###} {2}", time, value, QueueProgram.Unit(wave.Mode));
                    graphics.DrawString(label, Font, ink, area.Right - graphics.MeasureString(label, Font).Width, area.Top - 24);
                    break;
                }
                start += wave.Duration;
            }
        }
    }

    internal sealed class ChartExtremum
    {
        public readonly double Time;
        public readonly double Value;
        public readonly bool IsMax;
        public ChartExtremum(double time, double value, bool isMax) { Time = time; Value = value; IsMax = isMax; }
    }

    internal static class ChartScale
    {
        public static double[] NiceTicks(double low, double high, int targetCount = 5)
        {
            double span = high - low;
            if (span <= 0 || double.IsNaN(span) || double.IsInfinity(span)) return new[] { low };
            double rawStep = span / Math.Max(1, targetCount - 1);
            double mag = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
            double norm = rawStep / mag;
            double niceNorm = norm <= 1.0 ? 1.0 : norm <= 2.0 ? 2.0 : norm <= 2.5 ? 2.5 : norm <= 5.0 ? 5.0 : 10.0;
            double step = niceNorm * mag;
            var ticks = CollectTicks(low, high, step);
            if (ticks.Length < 3)
            {
                var denser = CollectTicks(low, high, step / 2);
                if (denser.Length <= 7) ticks = denser;
            }
            return ticks.Length >= 2 ? ticks : new[] { low, (low + high) / 2, high };
        }

        private static double[] CollectTicks(double low, double high, double step)
        {
            double first = Math.Ceiling(low / step - 1e-9) * step;
            var list = new List<double>();
            for (double v = first; v <= high + step * 1e-9 && list.Count < 12; v += step)
                list.Add(Math.Abs(v) < step * 1e-9 ? 0 : Math.Round(v, 10));
            return list.ToArray();
        }

        public static void DrawVerticalAxisTitle(Graphics g, Font font, Brush brush, RectangleF area, string title, float maxLeftWidth = 0)
        {
            float centerX = maxLeftWidth > 0 ? Math.Max(12, area.Left - maxLeftWidth - 16) : 13;
            GraphicsState state = g.Save();
            g.TranslateTransform(centerX, area.Top + area.Height / 2);
            g.RotateTransform(-90);
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(title, font, brush, 0, 0, fmt);
            g.Restore(state);
        }

        public static void DrawAxisBadges(Graphics g, Font font, Color color, RectangleF area, ChartExtremum[] extrema, Func<double, float> y)
        {
            float lastBadgeY = float.NegativeInfinity;
            using (var bg = new SolidBrush(Color.FromArgb(240, 246, 255)))
            using (var border = new Pen(Color.FromArgb(160, color), 1))
            using (var ink = new SolidBrush(color))
            {
                foreach (var pt in extrema.OrderBy(e => y(e.Value)))
                {
                    float py = y(pt.Value);
                    if (py < area.Top - 2 || py > area.Bottom + 2) continue;
                    string label = pt.Value.ToString("0.###");
                    SizeF sz = g.MeasureString(label, font);
                    float boxW = sz.Width + 6, boxH = sz.Height + 1;
                    float by = Math.Max(area.Top - 4, Math.Min(area.Bottom - boxH + 4, py - boxH / 2));
                    if (by < lastBadgeY + boxH + 2) by = lastBadgeY + boxH + 2;
                    if (by + boxH > area.Bottom + 10) continue;
                    float bx = Math.Max(24, area.Left - boxW - 5);
                    g.FillRectangle(bg, bx, by, boxW, boxH);
                    g.DrawRectangle(border, bx, by, boxW, boxH);
                    g.DrawString(label, font, ink, bx + 3, by + 1);
                    lastBadgeY = by;
                }
            }
        }
    }
}
