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
            string paired=Path.Combine(JointModuleProfile.Root,"paired");
            Directory.CreateDirectory(paired);
            for(int i=0;i<points.Count;i++){
                points[i].dual=true;
                points[i].angleSource="dual";
                points[i].pair=i%4-2;
                points[i].torqueAge=5;points[i].angleAge=7;points[i].flangeAge=3;
            }
            StiffnessAnalysis stats;
            string html=StiffnessReport.Save(paired,"回放",points,12,120,out stats);
            if(!html.Contains("双端直接测角")||!html.Contains("中位数 -0.5 ms · P95 1 ms"))throw new Exception("signed pair statistics");
            using(var input=File.OpenText(Path.Combine(paired,"measurement.csv"))){
                var first=StiffnessAnalysis.Read(input).First();
                if(first.pair!=-2||first.torqueAge!=5||first.angleAge!=7||first.flangeAge!=3||first.dual!=true)
                    throw new Exception("paired CSV round trip");
            }
            string oldCsv=string.Join("\n",File.ReadLines(Path.Combine(paired,"measurement.csv"))
                .Select(line=>line.Substring(0,line.LastIndexOf(','))));
            var legacyRows=StiffnessAnalysis.Read(new StringReader(oldCsv));
            if (legacyRows.Any(row=>row.angleSource!="unknown" || row.dual.HasValue))
                throw new Exception("legacy CSV claimed verified angle source");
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
            PlatformChecks.Run();
            ExercisePackage();
            ExercisePackage("backlash");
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
                string script=Path.Combine(dir,"analyze.py");
                try
                {
                    copy.analysis="script:analyze.py";
                    File.WriteAllText(file,new JavaScriptSerializer().Serialize(copy));
                    File.WriteAllText(script,@"import sys,json,pathlib
p=lambda key:pathlib.Path(sys.argv[sys.argv.index(key)+1])
assert p('--csv').stat().st_size and json.loads(p('--meta').read_text(encoding='utf-8-sig'))
out=p('--out')
(out/'metrics.json').write_text(json.dumps(dict(summary='fresh external analysis')))
(out/'report.html').write_text('<body>fresh external report</body>')");
                    ExercisePackage(copy.id);
                    File.WriteAllText(script,"import sys;sys.exit('intentional failure')");
                    ExercisePackage(copy.id,"intentional failure");
                    copy.analysisTimeoutSeconds=1;
                    File.WriteAllText(file,new JavaScriptSerializer().Serialize(copy));
                    File.WriteAllText(script,"import time;time.sleep(30)");
                    ExercisePackage(copy.id,"超时");
                    string python=Environment.GetEnvironmentVariable("MWB_PYTHON");
                    try
                    {
                        Environment.SetEnvironmentVariable("MWB_PYTHON",Path.Combine(dir,"missing.exe"));
                        ExercisePackage(copy.id,"Win32Exception");
                    }
                    finally { Environment.SetEnvironmentVariable("MWB_PYTHON",python); }
                    copy.analysis="none";
                    File.WriteAllText(file,new JavaScriptSerializer().Serialize(copy));
                    ExercisePackage(copy.id);
                    copy.analysis="script:../escape.py";
                    File.WriteAllText(file,new JavaScriptSerializer().Serialize(copy));
                    try { ExercisePackage(copy.id); throw new Exception("path escape accepted"); }
                    catch(InvalidDataException) {}
                }
                finally { File.Delete(script); }
            }
            finally { File.Delete(file); Directory.Delete(dir); }
        }
        static void ExercisePackage(string id="stiffness",string failure=null)
        {
            var d=ExperimentCatalog.List().Single(x=>x.id==id);
            var values=d.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);
            if(id=="stiffness") { values["period"]=6; values["warm"]=1; values["slew"]=20; }
            else if(d.operation=="plan") { values["hold"]=.4; values["window"]=.2; if(id=="load-sweep") values["loads"]="0.5,1"; }
            var req=new Dictionary<string,object>{{"values",values},{"id",d.id},{"digest",d.digest},{"simulate",true}};
            var json=new JavaScriptSerializer();
            using(var session=new ModernWorkbenchSession("test"))
            {
                req["bench"]=json.DeserializeObject(json.Serialize(new Transmission().Resolve(120,1,null)));
                session.Experiment(req,true);
                session.Experiment(req,false);
                for(int i=0;i<400;i++)
                {
                    var state=json.Deserialize<Dictionary<string,object>>(json.Serialize(session.Snapshot()));
                    if(!(bool)state["running"])
                    {
                        if(d.analysis=="none" || ExternalScriptAnalyzer.IsScript(d.analysis))
                        {
                            string folder=(string)state["archivePath"];
                            if(id=="backlash"&&(!File.ReadLines(Path.Combine(folder,"measurement.csv")).First().Contains("pair_delta_ms,torque_age_ms,angle_age_ms,flange_age_ms")||
                                !File.ReadAllText(Path.Combine(folder,"manifest.json")).Contains("\"transmission\":{")))throw new Exception("archive metadata");
                            if(!(bool)state["stopConfirmed"] || !File.Exists(Path.Combine(folder,"measurement.csv"))) throw new Exception(json.Serialize(state));
                            if(failure!=null)
                            {
                                if((bool)state["hasReport"] || !File.ReadAllText(Path.Combine(folder,"analysis-error.txt")).Contains(failure)) throw new Exception("stderr");
                            }
                            else if(d.analysis!="none")
                            {
                                string expected=id=="backlash"?"10 圈平均峰间角差":"fresh external";
                                if(!File.Exists(Path.Combine(folder,"analysis","metrics.json")) || !(bool)state["hasReport"] ||
                                    !System.Text.Encoding.UTF8.GetString(session.ReadReport()).Contains(expected) ||
                                    !state["analysisStatus"].ToString().Contains(expected)) throw new Exception(json.Serialize(state));
                            }
                            else if((bool)state["hasReport"]) throw new Exception("none generated report");
                            Console.WriteLine("PASS "+id+" "+d.analysis+" failure="+failure);
                            return;
                        }
                        if(!(bool)state["hasReport"] || !(bool)state["stopConfirmed"] || session.ReadReport().Length<1000)
                            throw new Exception("package failed "+json.Serialize(state));
                        if(d.operation=="plan" && !(state["analysisStatus"]+"").Contains(id=="load-sweep"?"共 2 点":"共 3 点"))
                            throw new Exception("missing sweep statistics");
                        string currentId=(string)state["runId"];
                        string report=System.Text.Encoding.UTF8.GetString(session.ReadReport(currentId));
                        if(!report.Contains(currentId)) throw new Exception("missing report id");
                        if(id=="stiffness" && (!report.Contains("仿真测角") || report.Contains("双端直接测角")))
                            throw new Exception("simulated angles mislabeled");
                        try { session.ReadReport("stale"); throw new Exception("stale report id accepted"); }
                        catch(InvalidOperationException) {}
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
