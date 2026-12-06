using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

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
            Check(r.negativeSpreadPct.Value,0,.00001);
            if (StiffnessAnalysis.Compute(points.Where(p=>p.cycle==2).ToList(),12,120).positiveSpreadPct.HasValue) throw new Exception("Single cycle cannot establish repeatability");
            string root = Environment.GetEnvironmentVariable("MWB_STIFFNESS_FIXTURES");
            if (!string.IsNullOrEmpty(root))
            {
                foreach (string motor in new[] { "4310", "4315" })
                using (var input = File.OpenText(Path.Combine(root,"stiffness_ec_a"+motor+"_12nm_full.csv")))
                {
                    var a = StiffnessAnalysis.Compute(StiffnessAnalysis.Read(input),12,120);
                    Check(a.positive, motor=="4310" ? 3.893 : 1.104, .001);
                    Check(a.negative, motor=="4310" ? 1.100 : 1.368, .001);
                    if (motor=="4315") { Check(a.positiveSpreadPct.Value,12.45,.02); Check(a.negativeSpreadPct.Value,11.40,.02); }
                    Console.WriteLine("PASS A{0} rows={1} K={2:F4}/{3:F4} spread={4:F2}/{5:F2}%",motor,a.samples,
                        a.positive,a.negative,a.positiveSpreadPct,a.negativeSpreadPct);
                }
            }
            Console.WriteLine("PASS signed stiffness fits, formal cycle selection and spread");
            ExercisePackage();
            ExercisePackage("load-sweep");
            // A third package is discovered from disk with a different ID and a different load sequence.
            var copy=ExperimentCatalog.List().Single(d=>d.id=="load-sweep");
            copy.id="regression-"+Guid.NewGuid().ToString("N");
            copy.name="三点反序扫点";
            copy.parameters.Single(p=>(string)p[0]=="loads")[3]="1.5,1,0.5";
            string dir=Path.Combine(ExperimentCatalog.Folder,copy.id);
            string file=Path.Combine(dir,"manifest.json");
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(file,new JavaScriptSerializer().Serialize(copy));
                ExercisePackage(copy.id);
            }
            finally { File.Delete(file); Directory.Delete(dir); }
        }
        static void ExercisePackage(string id="stiffness")
        {
            var d=ExperimentCatalog.List().Single(x=>x.id==id);
            var values=d.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);
            if(id=="stiffness") { values["period"]=6; values["warm"]=1; values["slew"]=20; }
            else { values["hold"]=.4; values["window"]=.2; if(id=="load-sweep") values["loads"]="0.5,1"; }
            var req=new Dictionary<string,object>{{"values",values},{"id",d.id},{"digest",d.digest},{"simulate",true}};
            var json=new JavaScriptSerializer();
            using(var session=new ModernWorkbenchSession("test"))
            {
                session.Experiment(req,true);
                session.Experiment(req,false);
                for(int i=0;i<400;i++)
                {
                    var state=json.Deserialize<Dictionary<string,object>>(json.Serialize(session.Snapshot()));
                    if(!(bool)state["running"])
                    {
                        if(!(bool)state["hasReport"] || !(bool)state["stopConfirmed"] || session.ReadReport().Length<1000)
                            throw new Exception("package failed "+json.Serialize(state));
                        if(d.operation=="plan" && !(state["analysisStatus"]+"").Contains(id=="load-sweep"?"共 2 点":"共 3 点"))
                            throw new Exception("missing sweep statistics");
                        Console.WriteLine("PASS virtual "+id+", confirmed stop and report");
                        return;
                    }
                    Thread.Sleep(50);
                }
                throw new Exception("package did not finish");
            }
        }
        static void Check(double actual, double expected, double tolerance)
        {
            if (!(Math.Abs(actual-expected) <= tolerance)) throw new Exception("stiffness " + actual + " expected " + expected);
        }
    }
}
