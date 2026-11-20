using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace MotorWorkbench
{
    internal sealed class ThermalReport
    {
        readonly ThermalPlan plan;
        readonly ThermalSearch search;
        readonly int node;
        readonly List<ThermalPoint> samples = new List<ThermalPoint>();
        readonly List<KeyValuePair<double,string>> events = new List<KeyValuePair<double,string>>();
        readonly HashSet<string> warnings = new HashSet<string>();
        string lastState;
        double stride = 1, peakAfterTrip = double.NaN;
        bool followingTrip;
        double? lowestLimitTarget;
        static string N(double v) { return ThermalRunner.Number(v); }
        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        public ThermalReport(ThermalPlan plan, ThermalSearch search, int node) { this.plan = plan; this.search = search; this.node = node; }
        public void Note(double t, string text)
        {
            if (warnings.Add(text)) events.Add(new KeyValuePair<double,string>(t, text));
        }
        public void Add(ThermalPoint p)
        {
            bool milestone = p.State == "到限撤流" || p.State == "已达平衡" || p.State == "已确认撤流"
                || p.State == "冷却完成" || p.State == "结束撤流已确认";
            if (p.State == "到限撤流")
            {
                followingTrip = true;
                peakAfterTrip = p.Motor;
                lowestLimitTarget = Math.Min(lowestLimitTarget ?? p.Target, p.Target);
            }
            if (followingTrip)
            {
                peakAfterTrip = Math.Max(peakAfterTrip, p.Motor);
                if (p.State == "冷却完成" || p.State == "结束撤流已确认")
                {
                    events.Add(new KeyValuePair<double,string>(p.Seconds, "本次到限至此最高电机读数 " + N(peakAfterTrip) + " °C"));
                    followingTrip = false;
                }
            }
            if (milestone || (lastState != p.State && (p.State == "启动检查" || p.State.Contains("超"))))
                events.Add(new KeyValuePair<double,string>(p.Seconds, p.State + "，给定 " + N(p.Target) + " A，电机 " + N(p.Motor) + " °C"));
            lastState = p.State;
            if (samples.Count == 0 || milestone || p.Seconds - samples.Last().Seconds >= stride)
                samples.Add(p);
            if (samples.Count >= 12000)
            {
                var smaller = samples.Where((item, i) => i % 2 == 0 || i == samples.Count - 1).ToList();
                samples.Clear(); samples.AddRange(smaller); stride *= 2;
            }
        }
        static void Chart(StringBuilder html, List<ThermalPoint> points, bool equilibrium, bool amps)
        {
            if (points.Count == 0) { html.Append("<p>暂无数据</p>"); return; }
            Func<ThermalPoint,double> x = p => equilibrium ? p.Current : p.Seconds / 60;
            Func<ThermalPoint,double> y = p => amps ? p.Current : p.Motor;
            Func<ThermalPoint,double> second = p => amps ? p.Target : p.Driver;
            double xmin = Math.Min(0, points.Min(x)), xmax = Math.Max(xmin + .01, points.Max(x));
            double ymin = Math.Min(0, points.Min(y)), ymax = Math.Max(ymin + 1, points.Max(y));
            if (!equilibrium) { ymin = Math.Min(ymin, points.Min(second)); ymax = Math.Max(ymax, points.Max(second)); }
            Func<double,double> px = n => 68 + 804 * (n - xmin) / (xmax - xmin);
            Func<double,double> py = n => 164 - 140 * (n - ymin) / (ymax - ymin);
            html.Append("<svg viewBox='0 0 920 208' role='img'><title>").Append(equilibrium ? "平衡温度与实测电流" : amps ? "给定和反馈电流" : "电机和驱动温度").Append("</title>");
            for(int i=0;i<=4;i++)
            {
                double v=ymin+(ymax-ymin)*i/4, u=xmin+(xmax-xmin)*i/4;
                html.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                    "<path d='M68 {0:F1}h804' stroke='#dde3e9'/><text x='61' y='{0:F1}' text-anchor='end'>{1:0.##}</text><text x='{2:F1}' y='182' text-anchor='middle'>{3:0.##}</text>",py(v),v,px(u),u);
            }
            html.Append("<text x='68' y='16'>").Append(amps ? "电流 (A)" : "温度 (°C)").Append("</text><text x='460' y='202' text-anchor='middle'>")
                .Append(equilibrium ? "实测电流 (A)" : "时间 (min)").Append("</text>");
            Action<Func<ThermalPoint,double>,string> line=(series,color)=>{
                html.Append("<polyline fill='none' stroke='").Append(color).Append("' stroke-width='2' points='");
                foreach(var p in points) html.Append(N(px(x(p)))).Append(",").Append(N(py(series(p)))).Append(" ");
                html.Append("'/>");
            };
            if (!equilibrium) line(second,"#b55d16");
            line(y,"#176b91");
            foreach(var p in points.Where(p=>equilibrium || p.State=="到限撤流" || p.State=="已达平衡"))
                html.Append("<circle r='4' fill='").Append(p.State=="到限撤流"?"#bd2939":"#176b91").Append("' cx='")
                    .Append(N(px(x(p)))).Append("' cy='").Append(N(py(y(p)))).Append("'><title>").Append(H(p.State)).Append("</title></circle>");
            html.Append("</svg>");
        }
        public void Save(string csv,string outcome)
        {
            var stable = search.StablePoints.OrderBy(p=>p.Current).ToList();
            var rows = new List<string>{"elapsed_s,target_a,mean_feedback_current_a,equilibrium_motor_temp_c"};
            foreach(var p in stable) rows.Add(string.Join(",",N(p.Seconds),N(p.Target),N(p.Current),N(p.Motor)));
            File.WriteAllLines(Path.ChangeExtension(csv,"points.csv"),rows,new UTF8Encoding(true));
            var h=new StringBuilder("<!doctype html><meta charset=utf-8><title>堵转热平衡试验</title><style>body{max-width:960px;margin:30px auto;padding:0 16px;font:16px/1.6 'Microsoft YaHei',sans-serif;color:#173046}svg{width:100%;font-size:12px}table{border-collapse:collapse}td,th{padding:4px 14px;border-bottom:1px solid #ccc}</style><h1>堵转热平衡试验</h1>");
            h.Append("<p>").Append(H(outcome)).Append(" · 节点 ").Append(node).Append(" · 环境 ")
             .Append(plan.Ambient.HasValue ? N(plan.Ambient.Value)+" °C":"未记录").Append(" · ").Append(H(plan.Conditions)).Append("</p>")
             .Append("<p>电流档位 (A) ").Append(H(plan.Levels)).Append("，最小步长 ").Append(plan.Resolution)
             .Append(" A，保持 ").Append(N(plan.Hold)).Append(" min，最长 ").Append(N(plan.Timeout))
             .Append(" min，判稳窗口 2 × ").Append(N(plan.Window)).Append(" min，最大斜率 ").Append(N(plan.Slope))
             .Append(" °C/min，窗口温差 ").Append(N(plan.Band)).Append(" °C，电机反馈上限 102 °C。</p>");
            if (stable.Count > 0)
            {
                var highest = stable.OrderByDescending(p => p.Target).First();
                h.Append("<p>最高已验证稳定档 ").Append(N(highest.Target)).Append(" A，实测均值 ")
                 .Append(N(highest.Current)).Append(" A，平衡温度 ").Append(N(highest.Motor)).Append(" °C。</p>");
            }
            if (lowestLimitTarget.HasValue)
                h.Append("<p>触及温度上限的最低已测给定电流 ").Append(N(lowestLimitTarget.Value)).Append(" A。</p>");
            h.Append("<h2>试验过程</h2><p>蓝色为实测电流，橙色为给定电流。</p>");
            Chart(h,samples,false,true);
            h.Append("<p>蓝色为电机温度，橙色为驱动温度。红点标记到限，蓝点标记判稳。</p>");
            Chart(h,samples,false,false);
            h.Append("<h2>实测电流与平衡温度</h2>");
            Chart(h,stable,true,false);
            h.Append("<table><tr><th>给定 A</th><th>实测 A</th><th>平衡温度 °C</th></tr>");
            foreach(var p in stable) h.Append("<tr><td>").Append(N(p.Target)).Append("</td><td>").Append(N(p.Current)).Append("</td><td>").Append(N(p.Motor)).Append("</td></tr>");
            h.Append("</table><h2>运行记录</h2><ul>");
            foreach(var e in events) h.Append("<li>").Append(N(e.Key)).Append(" s　").Append(H(e.Value)).Append("</li>");
            h.Append("</ul>");
            File.WriteAllText(Path.ChangeExtension(csv,"html"),h.ToString(),new UTF8Encoding(true));
        }
    }
}
