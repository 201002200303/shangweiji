using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;

namespace MotorWorkbench
{
    internal sealed class StiffnessPoint
    {
        public double torque0,raw;
        public int cycle;
        public bool formal;
        public double? pair,torqueAge,angleAge,flangeAge; public bool? dual;
        public string angleSource="unknown";
        public double time, phase, target, measured, twist, rotor, flange;
    }

    internal sealed class StiffnessFit
    {
        public int cycle, sign, count;
        public double slope, intercept, stiffness, r2, minTorque, maxTorque;
    }

    internal sealed class StiffnessAnalysis
    {
        public string method = "torsion-ols-v1";
        public double ratedNm, periodS, positive, negative, rmsNm;
        public double? positiveSpreadPct, negativeSpreadPct;
        public int samples;
        public StiffnessFit[] fits;
        public string product = "未判定。须核对装夹、同步、测角精度和产品检验限值。";
        public string repeatability = "极差 / 均值。5% 为原方案研发建议，不能替代产品限值。";

        public static List<StiffnessPoint> Read(TextReader input)
        {
            using (var csv = new TextFieldParser(input))
            {
                csv.SetDelimiters(",");
                var names = csv.ReadFields();
                if (names == null) throw new InvalidDataException("测量 CSV 为空");
                var index = names.Select((n,i) => new { n,i }).ToDictionary(x => x.n, x => x.i);
                var rows = new List<StiffnessPoint>();
                while (!csv.EndOfData)
                {
                    var fields = csv.ReadFields();
                    Func<string,double> number = key => {
                        int i;
                        double value;
                        if (!index.TryGetValue(key, out i) || i >= fields.Length ||
                            !double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                            double.IsInfinity(value) || double.IsNaN(value))
                            throw new InvalidDataException("测量 CSV 第 " + (rows.Count+2) + " 行缺失或无效 · " + key);
                        return value;
                    };
                    if (index.ContainsKey("fault") && fields[index["fault"]] != "None" && fields[index["fault"]] != "0")
                        throw new InvalidDataException("测量含故障，需核对第 " + (rows.Count+2) + " 行");
                    double cycle = number("cycle"), formal = number("is_formal");
                    if (cycle < 1 || cycle != Math.Truncate(cycle) || (formal != 0 && formal != 1))
                        throw new InvalidDataException("周期号或正式标记无效");
                    Func<string,double?> opt=k=>index.ContainsKey(k)&&index[k]<fields.Length&&fields[index[k]]!=""?(double?)number(k):null;
                    string source=index.ContainsKey("angle_source") && index["angle_source"]<fields.Length
                        ? fields[index["angle_source"]] : "unknown";
                    double? dual=opt("dual_angle");
                    if (source!="simulated" && !(source=="dual" && dual==1) && !(source=="single" && dual==0))
                        source="unknown";
                    rows.Add(new StiffnessPoint {
                        angleSource=source,
                        pair=opt("pair_delta_ms"),torqueAge=opt("torque_age_ms"),angleAge=opt("angle_age_ms"),flangeAge=opt("flange_age_ms"),
                        dual=source=="dual" ? (bool?)true : source=="single" ? (bool?)false : null,
                        cycle = checked((int)cycle), formal = formal == 1, time = number("time_s"),
                        phase = number("phase_s"), target = number("target_nm"), measured = number(index.ContainsKey("corrected_nm")?"corrected_nm":"dyn200_nm"),
                        raw=number("dyn200_nm"), torque0=index.ContainsKey("torque0")?number("torque0"):0,
                        twist = number("theta_g_arcmin"), rotor = number("theta_i_deg"), flange = number("theta_o_deg")
                    });
                }
                return rows;
            }
        }

        static StiffnessFit Fit(IEnumerable<StiffnessPoint> rows, int cycle, int sign, double rated, double period)
        {
            double start = sign > 0 ? 0 : period / 2;
            var points = rows.Where(p => p.phase >= start && p.phase <= start + period / 4 &&
                sign * p.measured >= rated / 2 && sign * p.measured <= rated).ToArray();
            string id = "周期 " + cycle + (sign > 0 ? " 正向" : " 负向");
            if (points.Length < 2) throw new InvalidDataException(id + " · 实测 50%–100% 额定扭矩加载区间不足两个点");
            double x = points.Average(p => p.measured), y = points.Average(p => p.twist);
            double xx = 0, yy = 0, xy = 0;
            foreach (var p in points)
            {
                double dx = p.measured - x, dy = p.twist - y;
                xx += dx * dx;
                yy += dy * dy;
                xy += dx * dy;
            }
            if (!(xx > 0 && yy > 0 && xy > 0))
                throw new InvalidDataException(id + " · 无有效正斜率，请检查方向、分辨率和加载区间");
            return new StiffnessFit {
                cycle = cycle, sign = sign, count = points.Length, slope = xy / xx,
                intercept = y - x * xy / xx, stiffness = xx / xy, r2 = xy * xy / (xx * yy),
                minTorque = points.Min(p => p.measured), maxTorque = points.Max(p => p.measured)
            };
        }

        public static StiffnessAnalysis Compute(IList<StiffnessPoint> rows, double rated, double period)
        {
            if (!(rated > 0 && period > 0) || double.IsInfinity(rated + period))
                throw new ArgumentException("额定扭矩和周期必须为有限正数");
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].phase < 0 || rows[i].phase > period || (i > 0 &&
                    (rows[i].time <= rows[i-1].time || rows[i].cycle < rows[i-1].cycle ||
                     (rows[i].cycle == rows[i-1].cycle && rows[i].phase < rows[i-1].phase))))
                    throw new InvalidDataException("第 " + (i+2) + " 行时间、周期或相位不连续，请核对输入周期");
            var formal = rows.Where(p => p.formal).ToArray();
            var cycles = formal.GroupBy(p => p.cycle).ToArray();
            if (cycles.Length == 0) throw new InvalidDataException("没有正式周期");
            var fits = new List<StiffnessFit>();
            foreach (var cycle in cycles)
            {
                if (cycle.First().phase >= period / 4 || cycle.Last().phase < period * .75)
                    throw new InvalidDataException("正式周期 " + cycle.Key + " 缺少加载或回程");
                foreach (int sign in new[] { 1, -1 }) fits.Add(Fit(cycle, cycle.Key, sign, rated, period));
            }
            var pos = fits.Where(f => f.sign > 0).Select(f => f.stiffness).ToArray();
            var neg = fits.Where(f => f.sign < 0).Select(f => f.stiffness).ToArray();
            Func<double[],double?> spread = a => a.Length < 2 ? (double?)null : 100 * (a.Max() - a.Min()) / a.Average();
            var result = new StiffnessAnalysis {
                ratedNm = rated, periodS = period, samples = rows.Count, fits = fits.ToArray(),
                positive = pos.Average(), negative = neg.Average(),
                positiveSpreadPct = spread(pos), negativeSpreadPct = spread(neg),
                rmsNm = Math.Sqrt(formal.Average(p => Math.Pow(p.measured - p.target, 2)))
            };
            if (cycles.Length != 3) result.repeatability += " 当前正式周期数为 " + cycles.Length + "，不满足原方案三圈比较要求。";
            return result;
        }
    }
}
