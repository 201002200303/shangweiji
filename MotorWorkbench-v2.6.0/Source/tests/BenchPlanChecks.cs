using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    internal static class BenchPlanChecks
    {
        static void Check(bool pass,string msg){if (!pass) throw new Exception("Bench: "+msg);}
        static void CheckSessionOwnership()
        {
            using (var session=new ModernWorkbenchSession("test"))
            {
                session.HandleConnect(new Map {{"transport","h723-virtual"}});
                var json=JointModuleProfile.Json;
                Func<Map> state=()=>json.Deserialize<Map>(json.Serialize(session.Snapshot()));
                var identity=state();
                Action<int,bool,bool,int> jog=(press,active,heartbeat,speed)=>session.HandleDebug(new Map {
                    {"active",active},{"holdMode",true},{"pressId",press},{"heartbeat",heartbeat},{"speedRpm",speed},
                    {"connectionId",identity["connectionId"]},{"bootId",identity["bootId"]}});
                jog(1,true,false,15);
                jog(2,true,false,-15);
                jog(1,true,true,15);
                jog(1,false,false,0);
                jog(2,true,true,15);
                Check((bool)state()["debugging"] && Convert.ToDouble(state()["debugSpeedRpm"])==-15,"late pulse or release changed direction");
                jog(2,false,false,0);
                jog(3,false,false,0);
                jog(3,true,false,15);
                Check(!(bool)state()["debugging"],"released press restarted");
                session.HandleCalibrateVerify(new Map {{"targetNm",1.5},{"currentA",2},{"speedRpm",20}});
                Check((bool)((Map)state()["calVerify"])["passed"],"virtual verification");
                var board=(H723Connection)typeof(ModernWorkbenchSession).GetField("board",
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(session);
                var sync=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var sessionGate=typeof(ModernWorkbenchSession).GetField("gate",sync).GetValue(session);
                var connectionGate=typeof(ModernWorkbenchSession).GetField("connectionGate",sync).GetValue(session);
                var sendGate=typeof(H723Connection).GetField("sendGate",sync).GetValue(board);
                var wire=typeof(H723Connection).GetField("session",sync).GetValue(board);
                var requests=typeof(BoardSession).GetField("requestGate",sync).GetValue(wire);
                Action<Map> debug=x=>{x["active"]=true;session.HandleDebug(x);};
                Func<BoardStage,bool> reached=stage=>System.Threading.SpinWait.SpinUntil(
                    ()=>board.Latest.HasValue && board.Latest.Value.Stage==stage,2000);
                debug(new Map{{"speedRpm",700}});
                Check(reached(BoardStage.DebugOpen),"manual speed protocol");
                debug(new Map{{"mode","current"},{"currentA",.4}});
                Check(reached(BoardStage.LiveTrack),"manual speed to stream");
                debug(new Map{{"speedRpm",-600}});
                Check(reached(BoardStage.DebugOpen),"manual stream to speed");
                System.Threading.Tasks.Task<object> emergency;
                lock(sessionGate) lock(connectionGate) lock(sendGate) lock(requests)
                {
                    emergency=System.Threading.Tasks.Task.Run(()=>session.HandleEstop());
                    Check(reached(BoardStage.FaultLatched) && board.Latest.Value.Fault==BoardFault.EmergencyStop,
                        "ESTOP must precede all application, send and request locks");
                }
                Check(emergency.Wait(5000) && (bool)state()["stopConfirmed"] && !(bool)state()["debugging"],"latch confirmation");
                try {session.HandleConnect(new Map()); throw new Exception("unconfirmed Idle allowed replacement");}
                catch(IOException){}
                Check(state()["connectionId"].Equals(identity["connectionId"]) && ((string)state()["motionBlock"]).Contains("急停已锁存"),
                    "blocked swap must retain identity and latch");
                session.HandleClearFault();
                Check((string)state()["motionBlock"]=="" && reached(BoardStage.Idle),"clear latch then confirm Idle");
                session.Grant(identity);
                session.HandleConnect(new Map());
                Check(!(bool)state()["authorized"],"grant must not cross a connection");
                try {session.Grant(identity);throw new Exception("stale grant");}catch(InvalidOperationException){}
                try {session.Grant(new Map());throw new Exception("unbound grant");}catch(InvalidOperationException){}
                var unbound=new Map{{"steps",new[]{new Map{{"motorMode","rest"}}}}};
                try {session.HandleRunStart(unbound);throw new Exception("unbound run");}catch(InvalidOperationException){}
                board=(H723Connection)typeof(ModernWorkbenchSession).GetField("board",sync).GetValue(session);
                session.HandleCalibrateVerify(new Map {{"targetNm",1.5},{"currentA",2},{"speedRpm",20}});
                board.Simulate(v=>v.Reboot(v.BootId+1));
                try { board.ReadParams(); } catch (IOException) {}
                try {session.HandleDisconnect();throw new Exception("unconfirmed disconnect");}catch(IOException){}
                Check(ReferenceEquals(board,typeof(ModernWorkbenchSession).GetField("board",sync).GetValue(session)),
                    "transport failure must keep old connection");
                var lost=state();
                Check(!(bool)lost["connected"] && lost["calVerify"]==null && lost["bootId"]==null,"reboot retained verification");
            }
            Console.WriteLine("PASS jog ownership, release-before-press, reboot clears verification");
        }

        static void CorruptStore()
        {
            string path=Path.Combine(JointModuleProfile.Root,"bench_presets.xml");
            var original=File.ReadAllBytes(path);
            try
            {
                foreach(var malformed in new[]{"<unknown/>","<presets><other/></presets>",
                    "<presets><preset name='a'><pt mv='0'/></preset></presets>",
                    "<presets><preset name='a'><pt t='1'/></preset></presets>",
                    "<presets><preset name='a'><setup>null</setup></preset></presets>"})
                {
                    File.WriteAllText(path,malformed);
                    bool refused=false;
                    try { WorkbenchPresets.SaveOrUpdate(new BenchPreset{Name="never"}); }
                    catch(IOException) { refused=true; }
                    Check(refused && File.ReadAllText(path)==malformed,"damaged preset was overwritten");
                }
            }
            finally { File.WriteAllBytes(path,original); }
        }

        static void TestSamples()
        {
            var settings=new BoardV2Params();
            var sample=new BoardSample{TickMs=44,Stage=BoardStage.LiveTrack,SpeedMilliRpm=20000,TorqueAgeMs=4,MotorAgeMs=1};
            uint? tick=null;
            Check(BrakeCalibrationRunner.AcceptVerifySample(sample,true,1,settings,20,ref tick),"first sample");
            sample.TickMs+=10;sample.TorqueAgeMs+=10;
            Check(!BrakeCalibrationRunner.AcceptVerifySample(sample,true,1,settings,20,ref tick),"same sensor timestamp");
            sample.TickMs++;
            Check(!BrakeCalibrationRunner.AcceptVerifySample(sample,false,1,settings,20,ref tick),"wrong run");
            Check(!BrakeCalibrationRunner.AcceptVerifySample(sample,true,301,settings,20,ref tick),"stale host");
            sample.TorqueAgeMs=BoardSample.UnknownAge;
            Check(!BrakeCalibrationRunner.AcceptVerifySample(sample,true,0,settings,20,ref tick),"missing torque");
            sample.TickMs=2;sample.TorqueAgeMs=1;tick=uint.MaxValue-1;
            Check(BrakeCalibrationRunner.AcceptVerifySample(sample,true,0,settings,20,ref tick),"wrap");
        }
        static BrakeCalibrationRunner Scan(double kt,double brake,double target,double limit, bool both, Transmission fixture=null)
        {
            using (var b=H723Connection.OpenVirtual(5,true))
            {
                b.Simulate(v=>v.ConfigureCalibrationFixture(kt,.08,brake));
                var p=b.ReadParams().Clone();
                p.DacLimitMilliV=7800;p.MotorLimitMilliA=80000;p.DynDecimals=3;
                b.ApplyParams(p,false);
                var runner=new BrakeCalibrationRunner {Fixture=fixture??new Transmission()};
                var lease=new BoardActivityCoordinator().Acquire(b);
                try {
                    runner.Scan(lease,new Map{{"speedRpm",20},{"currentA",limit},{"maxTorqueNm",target},
                        {"bidirectional",both},{"maxMv",7500},{"stepMv",1000},{"sampleMs",200},{"settleMs",350}}, new ModernRunJournal());
                } finally { Check(lease.Complete().Confirmed,"scan did not stop"); }
                return runner;
            }
        }
        static void TestStore(BrakeCalibrationRunner runner)
        {
            var plans=new BenchPlans();
            var a=plans.Current;
            a.Resolve(120,1,null);
            Check(a.moduleId=="custom" && a.totalRatio==null && a.effectiveKt==null && a.effectiveRatedTorqueNm==null,
                "empty equipment must not get a model");
            var blankB=new Transmission{mode="series_gearbox"};
            blankB.Resolve(120,1,null);
            Check(!blankB.suggestedMotorAngleScale.HasValue && !blankB.totalRatio.HasValue &&
                !blankB.effectiveKt.HasValue && !blankB.ff.HasValue,"blank B guessed gain or ratio");
            blankB.SetCalibration(new CalibrationFit{ktNmPerA=27});
            blankB.Resolve(120,1,null);
            Check(!blankB.effectiveRatedTorqueNm.HasValue && Math.Abs(blankB.ff.Value-1d/27)<1e-9,
                "measured plan must work without ratings or ratios");
            runner.Fixture=a;
            var scan=runner.Snapshot();
            plans.Save(new Map{{"source","scan"},{"name","A"},{"scanId",scan.ScanId},{"speedRpm",25},{"bidirectional",true}},runner,null);
            var stored=WorkbenchPresets.LoadAll().Single(p=>p.Name=="A");
            Check(stored.setup.measuredPoints.Length==scan.Points.Length && stored.setup.calFit.@virtual &&
                stored.DacLimitMilliV==7800 && stored.KpX100==runner.ScanSettings.KpX100,"scan metadata");
            // The simulator knows the true gain, the workbench is given no catalogue information.
            var unknownB=new Transmission{mode="series_gearbox"};
            plans.Edit(unknownB);
            var gearboxScan=Scan(54,5.5,22,1,true,unknownB);
            plans.Save(new Map{{"source","scan"},{"name","空白串联"},{"scanId",gearboxScan.Snapshot().ScanId}},gearboxScan,null);
            plans=new BenchPlans();
            var recalled=plans.Select("空白串联");
            Check(!plans.Current.externalRatio.HasValue && !plans.Current.totalRatio.HasValue &&
                recalled.setup.calFit.conditions.Contains("22 N·m") && Math.Abs(recalled.setup.calFit.ktNmPerA.Value/54-1)<.01 &&
                !plans.Current.calibratedKtNmPerA.HasValue,"blank B scan, restart, and simulation isolation");
            CorruptStore();
            plans.Delete("空白串联");
            var noSpan=CalibrationFit.Estimate(new[]{0d,1d,2d}.Select(t=>new Map{
                {"dir","+"},{"valid",true},{"torqueNm",t},{"phaseA",.08}}),false,false);
            Check(!noSpan.ktNmPerA.HasValue && noSpan.reason.Contains("电流"),"invented gain for a constant current");
            Console.WriteLine("PASS blank series gearbox scan + save + restart, and zero current span rejection");
            var series=new Transmission{mode="series_gearbox",externalRatio=30,brakeName="B",sensorRangeNm=500};
            plans.Edit(series);
            Check(plans.Name=="","changed fixture must detach");
            bool rejected=false;
            try {plans.Save(new Map{{"source","scan"},{"name","bad"},{"scanId",scan.ScanId}},runner,null);}
            catch(ArgumentException){rejected=true;}
            Check(rejected,"stale scan bound to new fixture");
            plans.Save(new Map{{"source","empty"},{"name","B"},{"maxCurrentA",35}},runner,null);
            var b=plans.Select("B");
            Check(b.setup.calFit==null && b.Feedforward.Length==0 && b.setup.context.externalRatio==30,"empty B inherited table");
            plans.Select("A");
            plans=new BenchPlans();
            Check(plans.Name=="A" && plans.Current.SameFixture(a) && !plans.Current.calibratedKtNmPerA.HasValue,
                "startup and simulation isolation · "+plans.LoadError+" selected="+plans.Name+
                " fixture="+plans.Current.Identity()+" expected="+a.Identity()+" K="+plans.Current.calibratedKtNmPerA);
            plans.Delete("B");Check(plans.Name=="A","deleting other plan");
            plans.Delete("A");Check(plans.Name=="","delete active plan");
            var fit=new CalibrationFit{ktNmPerA=67.5};
            series.SetCalibration(fit);
            series.Resolve(120,1,null);
            Check(series.effectiveKt==67.5 && Math.Abs(series.ff.Value-1.0/67.5)<1e-9,"double multiplication");
            var frozen=JointModuleProfile.Json.Deserialize<Transmission.Imported>(JointModuleProfile.Json.Serialize(series.Resolve(120,1,null)));
            series.SetCalibration(null);
            series.Resolve(60,1,null,frozen);
            Check(series.effectiveKt==67.5,"frozen bench lost measured gain");
            var one=new Transmission{moduleId="custom",customRated=28,customKtNmPerA=6};
            var two=new Transmission{moduleId="custom",customRated=280,customKtNmPerA=60};
            one.Resolve(120,1,null);two.Resolve(120,1,null);
            Check(one.effectiveKt==6 && two.effectiveKt==60,"different custom modules");
        }
        static void TestReport()
        {
            var log=new ModernRunJournal();
            log.Begin("A<&","virtual");
            log.RecordBoardCurve(true,new BoardV2Params{Feedforward=new[]{new FeedforwardPoint(0,0),new FeedforwardPoint(4000,1200)}});
            double?[] values={0,null,4,null,null};
            for (int i=0;i<values.Length;i++) log.Publish(new ModernSampleDto{stepIndex=i==4?1:0,t=i,torque=values[i]},true);
            string html=Encoding.UTF8.GetString(log.Html());
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(JointModuleProfile.Root),"report-gaps.html"),html);
            Check(html.Contains("2 / 4") && System.Net.WebUtility.HtmlDecode(html).Contains("4.000 N·m") && html.Contains(">2.000</td>") && html.Contains("0 / 1") &&
                html.Contains("1200:4000") && html.Contains("A&lt;&amp;") && !html.Contains("polyline fill='none' stroke='#ea580c'"),"report missing data & snapshot");
        }
        internal static void Run()
        {
            string root=JointModuleProfile.Root;
            Environment.SetEnvironmentVariable("MWB_TEST_DATA",Path.Combine(root,"plan-check"));
            try {
                TestSamples();TestReport();CheckSessionOwnership();
                var csv=new List<string>{"fixture_K_Nm_per_A,brake_Nm_per_V,target_Nm,observed_max_Nm,delta_A,identified_K_Nm_per_A,abs_error_pct,forward_R2,reverse_R2,FF_points"};
                double worst=0;int count=0;
                foreach(double k in new[]{.4,1.4,10,54,120})
                foreach(double brake in new[]{.1,1,5.5,50})
                {
                    double target=Math.Min(k*10,brake*5);
                    var run=Scan(k,brake,target,14,true);
                    var fit=run.Snapshot().Fit;
                    Check(fit.ktNmPerA.HasValue && fit.forward!=null && fit.reverse!=null,"fit missing");
                    double error=Math.Abs(fit.ktNmPerA.Value/k-1);
                    csv.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3:F3},{4:F5},{5:F6},{6:F4},{7:F6},{8:F6},{9}",k,brake,target,run.Table.Last().TorqueMilliNm*.001,
                        fit.forward.currentSpanA,fit.ktNmPerA.Value,100*error,fit.forward.r2,fit.reverse.r2,run.Table.Length));
                    Check(error<.04,"fit error "+error+" for K="+k+" brake="+brake);
                    worst=Math.Max(worst,error);
                    Check(run.Table.Last().TorqueMilliNm>=target*980 && run.Table.Length<=11,"scan coverage");
                    count++;
                }
                File.WriteAllLines(Path.Combine(root,"calibration-matrix.csv"),csv);
                var partial=Scan(.4,50,300,3,false);
                Check(partial.Table.Last().TorqueMilliNm<1200 && partial.Snapshot().Message.Contains("未覆盖"),"partial scan");
                TestStore(Scan(2,1,4,4,true));
                Console.WriteLine("PASS 20 bidirectional full wizard scans, {0} resolved fixtures worst K error {1:P3}, plus partial coverage, snapshot, persistence, freshness, report gaps",count,worst);
            } finally {Environment.SetEnvironmentVariable("MWB_TEST_DATA",root);}
        }
    }
}
