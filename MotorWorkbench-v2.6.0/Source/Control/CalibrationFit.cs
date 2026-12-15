using System;
using System.Collections.Generic;
using System.Linq;

namespace MotorWorkbench
{
    // One observation per settled voltage. Fit |I| = I0(direction) + |T| / K,
    // so motor friction and no-load current do not get folded into the gain.
    internal sealed class CalibrationFit
    {
        public sealed class Side
        {
            public double ktNmPerA, idleA, r2, maxNm, currentSpanA;
            public int points;
            internal double covariance, torqueVariance;
        }
        public Side forward, reverse;
        public double? ktNmPerA;
        public bool @virtual;
        public string reason, conditions;

        static Side Fit(IEnumerable<Dictionary<string,object>> rows, string direction)
        {
            var a = rows.Where(p => (string)p["dir"] == direction && (bool)p["valid"])
                .Select(p => new { t = (double)p["torqueNm"], i = (double)p["phaseA"] }).ToList();
            if (a.Count < 2) return null;
            double mt = a.Average(p => p.t), mi = a.Average(p => p.i);
            double tt = a.Sum(p => (p.t-mt)*(p.t-mt));
            double ii = a.Sum(p => (p.i-mi)*(p.i-mi));
            double ti = a.Sum(p => (p.t-mt)*(p.i-mi));
            if (!(tt > 0 && ii > 0 && ti > 0)) return null;
            return new Side {
                points = a.Count, ktNmPerA = tt/ti, idleA = mi-mt*ti/tt,
                r2 = Math.Min(1,ti*ti/(tt*ii)), maxNm = a.Max(p => p.t),
                currentSpanA = a.Max(p=>p.i)-a.Min(p=>p.i), covariance = ti, torqueVariance = tt
            };
        }

        internal static CalibrationFit Estimate(IEnumerable<Dictionary<string,object>> rows, bool simulation, bool both)
        {
            var fit = new CalibrationFit { @virtual = simulation, forward = Fit(rows,"+"), reverse = Fit(rows,"-") };
            var sides = new[] {fit.forward, fit.reverse}.Where(s => s != null).ToArray();
            if (sides.Length == 0)
                fit.reason = "有效档位不足，或相电流未随扭矩上升。仅保留制动器曲线。";
            else
            {
                fit.ktNmPerA = sides.Sum(s => s.torqueVariance) / sides.Sum(s => s.covariance);
                fit.reason = both && sides.Length < 2 ? "仅一侧可辨识" : both ? "双向分别拟合空载电流" : "仅正向";
                if (sides.Any(s => s.points == 2)) fit.reason += " · 仅两点的方向无法检验线性";
                fit.reason += " · 相电流跨度 "+sides.Min(s=>s.currentSpanA).ToString("0.###")+" A（跨度越小越受量化影响） · 仅代表本次稳速实测区间";
            }
            return fit;
        }
    }
}
