using System;
using System.IO;
using System.Collections.Generic;

namespace MotorWorkbench
{
    internal static class StiffnessChecks
    {
        public static void Run()
        {
            var points = new List<StiffnessPoint>();
            for (int c = 1; c <= 4; c++)
                for (int i = 0; i < 120; i++)
                {
                    double t = .4 * (i < 30 ? i : i < 90 ? 60-i : i-120);
                    points.Add(new StiffnessPoint { cycle = c, formal = c > 1, phase = i, time = c*120+i,
                        measured = t, target = t, twist = c == 1 ? 0 : t/(t > 0 ? 2 : 3) + c });
                }
            var r = StiffnessAnalysis.Compute(points,12,120);
            Check(r.positive,2,.00001);
            Check(r.negative,3,.00001);
            Check(r.negativeSpreadPct,0,.00001);
            string root = Environment.GetEnvironmentVariable("MWB_STIFFNESS_FIXTURES");
            if (!string.IsNullOrEmpty(root))
            {
                foreach (string motor in new[] { "4310", "4315" })
                using (var input = File.OpenText(Path.Combine(root,"stiffness_ec_a"+motor+"_12nm_full.csv")))
                {
                    var a = StiffnessAnalysis.Compute(StiffnessAnalysis.Read(input),12,120);
                    Check(a.positive, motor=="4310" ? 3.893 : 1.104, .001);
                    Check(a.negative, motor=="4310" ? 1.100 : 1.368, .001);
                    if (motor=="4315") { Check(a.positiveSpreadPct,12.45,.02); Check(a.negativeSpreadPct,11.40,.02); }
                    Console.WriteLine("PASS A{0} rows={1} K={2:F4}/{3:F4} spread={4:F2}/{5:F2}%",motor,a.samples,
                        a.positive,a.negative,a.positiveSpreadPct,a.negativeSpreadPct);
                }
            }
            Console.WriteLine("PASS signed stiffness fits, formal cycle selection and spread");
        }
        static void Check(double actual, double expected, double tolerance)
        {
            if (!(Math.Abs(actual-expected) <= tolerance)) throw new Exception("stiffness " + actual + " expected " + expected);
        }
    }
}
