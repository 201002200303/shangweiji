using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace MotorWorkbench
{
    internal struct BoardChartPoint
    {
        public double Time;
        public double? Target;
        public double? Actual { get; set; }
    }

    internal static class BoardChart
    {
        private static readonly Color Goal = Color.FromArgb(36, 100, 218);
        private static readonly Color Measured = Color.FromArgb(6, 128, 110);

        public static void Draw(Graphics g, Font font, RectangleF area, double left, double span,
            string axisTitle, IList<BoardChartPoint> points, bool showExtrema, bool actualExtrema)
        {
            if (area.Height < 20 || span <= 0) return;
            double low = 0, high = 0;
            ChartExtremum min = null, max = null;
            foreach (var point in points)
            {
                if (point.Time < left || point.Time > left + span) continue;
                if (point.Target.HasValue) { low = Math.Min(low, point.Target.Value); high = Math.Max(high, point.Target.Value); }
                if (point.Actual.HasValue) { low = Math.Min(low, point.Actual.Value); high = Math.Max(high, point.Actual.Value); }
                double? value = actualExtrema ? point.Actual : point.Target;
                if (!value.HasValue) continue;
                if (min == null || value.Value < min.Value) min = new ChartExtremum(point.Time, value.Value, false);
                if (max == null || value.Value > max.Value) max = new ChartExtremum(point.Time, value.Value, true);
            }

            double pad = Math.Max(.05, (high - low) * .12);
            low -= pad;
            high += pad;
            Func<double, float> x = t => area.Left + (float)((t - left) / span * area.Width);
            Func<double, float> y = v => area.Bottom - (float)((v - low) / (high - low) * area.Height);
            var extrema = !showExtrema || max == null ? new ChartExtremum[0] :
                max.Value == min.Value || Math.Abs(y(max.Value) - y(min.Value)) < font.Height + 3 ? new[] { max } : new[] { max, min };
            Color color = actualExtrema ? Measured : Goal;

            using (var grid = new Pen(Color.FromArgb(227, 234, 244)))
            using (var muted = new SolidBrush(UiKit.Muted))
            using (var target = new Pen(Goal, 1.6f))
            using (var actual = new Pen(Measured, 1.8f))
            using (var guide = new Pen(color) { DashStyle = DashStyle.Dash })
            {
                float maxTick = 0;
                foreach (double v in ChartScale.NiceTicks(low, high, 4))
                {
                    float yy = y(v);
                    if (yy < area.Top || yy > area.Bottom) continue;
                    g.DrawLine(grid, area.Left, yy, area.Right, yy);
                    if (extrema.Any(pt => Math.Abs(y(pt.Value) - yy) < font.Height)) continue;
                    string label = v.ToString("0.###");
                    SizeF size = g.MeasureString(label, font);
                    maxTick = Math.Max(maxTick, size.Width);
                    g.DrawString(label, font, muted, area.Left - size.Width - 4, yy - size.Height / 2);
                }
                foreach (double t in ChartScale.NiceTicks(left, left + span, 5))
                {
                    float xx = x(t);
                    if (xx < area.Left || xx > area.Right) continue;
                    g.DrawLine(grid, xx, area.Top, xx, area.Bottom);
                    string label = t.ToString("0.###");
                    g.DrawString(label, font, muted, xx - g.MeasureString(label, font).Width / 2, area.Bottom + 2);
                }
                g.DrawRectangle(grid, area.X, area.Y, area.Width, area.Height);
                maxTick = Math.Max(maxTick, extrema.Select(pt => g.MeasureString(pt.Value.ToString("0.###"), font).Width).DefaultIfEmpty(0).Max());
                ChartScale.DrawVerticalAxisTitle(g, font, muted, area, axisTitle, maxTick);
                const string time = "时间 (s)";
                g.DrawString(time, font, muted, area.Left + (area.Width - g.MeasureString(time, font).Width) / 2, area.Bottom + 19);

                var clip = g.Save();
                g.SetClip(area);
                DrawSeries(g, target, points, x, y, false);
                DrawSeries(g, actual, points, x, y, true);
                foreach (var pt in extrema)
                {
                    float yy = y(pt.Value), xx = x(pt.Time);
                    g.DrawLine(guide, area.Left, yy, xx, yy);
                    g.FillEllipse(Brushes.White, xx - 3, yy - 3, 6, 6);
                    g.DrawEllipse(actualExtrema ? actual : target, xx - 3, yy - 3, 6, 6);
                }
                g.Restore(clip);
                if (extrema.Length > 0)
                {
                    ChartScale.DrawAxisBadges(g, font, color, area, extrema, y);
                    string summary = extrema.Length == 1 ? "极值 " + max.Value.ToString("0.###") :
                        string.Format("最大 {0:0.###} · 最小 {1:0.###}", max.Value, min.Value);
                    using (var format = new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(summary, font, muted, new RectangleF(area.Left, area.Top - font.Height - 2, area.Width, font.Height + 2), format);
                }
            }
        }

        private static void DrawSeries(Graphics g, Pen pen, IList<BoardChartPoint> points,
            Func<double, float> x, Func<double, float> y, bool measured)
        {
            PointF? previous = null;
            foreach (var point in points)
            {
                double? value = measured ? point.Actual : point.Target;
                if (!value.HasValue) { previous = null; continue; }
                var next = new PointF(x(point.Time), y(value.Value));
                if (previous.HasValue) g.DrawLine(pen, previous.Value, next);
                else g.DrawEllipse(pen, next.X, next.Y, 1, 1);
                previous = next;
            }
        }
    }
}
