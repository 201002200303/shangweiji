using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class ThermalPlan
    {
        [DisplayName("电流档位 (A)"), Description("用逗号分隔，从小到大，精确到 0.01 A。")] public string Levels { get; set; }
        [DisplayName("最短保持 (min)")] public double Hold { get; set; }
        [DisplayName("最长保持 / 冷却 (min)")] public double Timeout { get; set; }
        [DisplayName("最小电流步长 (A)")] public decimal Resolution { get; set; }
        [DisplayName("单个判稳窗口 (min)")] public double Window { get; set; }
        [DisplayName("最大温度斜率 (°C/min)")] public double Slope { get; set; }
        [DisplayName("窗口温差上限 (°C)")] public double Band { get; set; }
        [DisplayName("环境温度 (°C)")] public double? Ambient { get; set; }
        [DisplayName("样机 / 堵转位置 / 散热条件")] public string Conditions { get; set; }
        public ThermalPlan() { Levels = ""; Hold = 10; Timeout = 120; Resolution = .1m; Window = 5; Slope = .1; Band = 1; }
        public int[] Validate(WorkbenchSettings settings)
        {
            settings.Validate();
            if (!new[]{Hold,Timeout,Window,Slope,Band}.All(v => TrialDocument.Finite(v) && v > 0)
                || Timeout <= Math.Max(Hold, 2 * Window) || Window < .1 || Timeout > 1440
                || Resolution < .01m || Resolution > 327.67m || Resolution * 100 != decimal.Truncate(Resolution * 100)
                || (Ambient.HasValue && !TrialDocument.Finite(Ambient.Value)))
                throw new ArgumentException("检查时间、温度与步长。最长时间须超过最短保持和两个观察窗口，最长为 1440 min。最短窗口 0.1 min，电流分辨率 0.01 A。");
            var levels = new List<int>();
            foreach (string value in (Levels ?? "").Split(',', '，', ';', '；'))
            {
                decimal a;
                if (!decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out a)
                    || a <= 0 || a > 327.67m || decimal.Truncate(a * 100) != a * 100
                    || (settings.MaxCurrent > 0 && (double)a > settings.MaxCurrent)
                    || (levels.Count > 0 && a * 100 <= levels.Last()))
                    throw new ArgumentException("请填写递增的正电流档位，并检查设备档案电流上限和小数位。");
                levels.Add((int)(a * 100));
            }
            return levels.ToArray();
        }
    }

    internal sealed class ThermalWindow
    {
        public int Count;
        public double Start, End, MeanT, MeanI, Min = double.PositiveInfinity, Max = double.NegativeInfinity;
        double meanTime, covariance, variance;
        public void Add(double t, double temp, double amps)
        {
            if (Count == 0) Start = t;
            End = t;
            Count++;
            double dt = t - meanTime;
            meanTime += dt / Count;
            MeanT += (temp - MeanT) / Count;
            MeanI += (amps - MeanI) / Count;
            covariance += dt * (temp - MeanT);
            variance += dt * (t - meanTime);
            Min = Math.Min(Min, temp);
            Max = Math.Max(Max, temp);
        }
        public bool Stable(ThermalPlan plan)
        {
            return variance > 0 && Math.Abs(60 * covariance / variance) <= plan.Slope && Max - Min <= plan.Band;
        }
    }

    internal sealed class ThermalPoint
    {
        public double Seconds, Target, Current, Motor, Driver;
        public string State;
    }

    internal sealed class ThermalSearch
    {
        public const double Limit = 102;
        readonly ThermalPlan plan;
        readonly int[] levels;
        int index, lower, upper;
        public int Target { get; private set; }
        public string Outcome { get; private set; }
        public bool Cooling { get; private set; }
        public readonly List<ThermalPoint> StablePoints = new List<ThermalPoint>();
        ThermalWindow window = new ThermalWindow(), previous;
        double started, trackingSince = -1, coolSince = -1, coolingMin;
        public ThermalSearch(ThermalPlan plan, int[] levels) { this.plan = plan; this.levels = levels; Target = levels[0]; }
        void Reset(double time)
        {
            started = time;
            trackingSince = -1;
            previous = null;
            window = new ThermalWindow();
            coolSince = -1;
        }
        void Midpoint()
        {
            if (upper - lower <= (int)(plan.Resolution * 100)) Outcome = "已达到设定的电流区间精度";
            else Target = lower + (upper - lower) / 2;
        }
        public string Update(double time, MotorFeedback f, double zeroTolerance)
        {
            double temp = f.MotorTemperature, amps = f.PhaseCurrent.Value;
            if (!Cooling && temp >= Limit)
            {
                upper = Target;
                Target = 0;
                Cooling = true;
                Reset(time);
                if (lower == 0) Outcome = "首档到达温度上限";
                else if (upper - lower <= (int)(plan.Resolution * 100)) Outcome = "已达到设定的电流区间精度";
                return "到限撤流";
            }
            if (time - started >= plan.Timeout * 60)
            {
                Outcome = Cooling ? "冷却超时" : "本档超时，未达平衡";
                return Outcome;
            }
            if (Cooling)
            {
                if (Math.Abs(amps) > zeroTolerance) throw new IOException("冷却中零电流未确认");
                if (temp > StablePoints.Last().Motor || temp >= Limit) coolSince = -1;
                else if (coolSince < 0 || temp > coolingMin)
                {
                    coolSince = time;
                    coolingMin = temp;
                }
                else coolingMin = temp;
                if (coolSince < 0 || time - coolSince < plan.Window * 60) return "冷却";
                Cooling = false;
                Midpoint();
                Reset(time);
                return "冷却完成";
            }
            double target = Target / 100.0;
            if (Math.Abs(amps - target) > Math.Min(target * .45, Math.Max(target * .05, zeroTolerance)))
            {
                previous = null;
                trackingSince = -1;
                window = new ThermalWindow();
                return "等待电流到位";
            }
            if (trackingSince < 0) trackingSince = time;
            window.Add(time, temp, amps);
            if (time - window.Start < plan.Window * 60) return "保持";
            bool stable = previous != null && previous.Stable(plan) && window.Stable(plan)
                && Math.Max(previous.Max, window.Max) - Math.Min(previous.Min, window.Min) <= plan.Band
                && Math.Abs(previous.MeanT - window.MeanT) <= plan.Slope * (window.End - previous.End) / 60;
            var first = previous;
            previous = window;
            window = new ThermalWindow();
            if (!stable || time - trackingSince < plan.Hold * 60) return "观察温升";
            int count = first.Count + previous.Count;
            StablePoints.Add(new ThermalPoint { Seconds = time, Target = target,
                Current = (first.MeanI * first.Count + previous.MeanI * previous.Count) / count,
                Motor = (first.MeanT * first.Count + previous.MeanT * previous.Count) / count });
            lower = Target;
            if (upper != 0) Midpoint();
            else if (++index < levels.Length) Target = levels[index];
            else Outcome = "全部设定档位已达平衡";
            Reset(time);
            return "已达平衡";
        }
    }
}
