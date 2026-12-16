using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal static class ControlTransitionChecks
    {
        static void Check(bool valid,string message)
        {
            if (!valid) throw new Exception("Control transitions: "+message);
        }

        internal static void Run()
        {
            Reuse();
            Measurements();
            LoadWindow();
            Phase();
            CenterTrip();
            foreach (string channel in new[]{"coilTripC","mosTripC","ntcTripC"})
                foreach (double settle in new[]{0d,1.0}) ThermalStop(channel,settle);
            foreach (string mode in new[]{"stall","rotary"})
                foreach (bool warmingMos in new[]{false,true}) ThermalLock(mode,warmingMos);
            Console.WriteLine("PASS search reuse, measured-only peaks, feedback ages and wrap, return trip, rotary thermal stop during starting and tracking");
        }

        static void Phase()
        {
            foreach(double period in new[]{.5,2,6,12})
            {
                double init=Math.Min(.16,.10*period), lag=init*.4;
                var tracker=new SinePhaseTracker();
                var gap=new SinePhaseTracker();
                for(int i=0;i<=2000;i++)
                {
                    double t=i*period/1000;
                    double signal=.2+4*Math.Sin(2*Math.PI*(t-.01+lag)/period);
                    tracker.Advance(t,period,signal,.01);
                    if(i%1000<500)gap.Advance(t,period,signal,.01);
                }
                Check(Math.Abs(tracker.Lead-(init-lag))<.001,"age-aligned sine lead");
                Check(gap.Lead==init,"partial cycles must not adjust lead");
                Check(tracker.Advance(0,period,null,0)==init,"new execution resets phase");
            }
        }

        static void Reuse()
        {
            var settings=new BoardV2Params {MotorLimitMilliA=35000};
            var load=new TrialAutoLoadPlan(1.5,20,2,5);
            Check(load.CanReuse(new TrialAutoLoadPlan(1.5,20,2,7),settings),"timeout-only change");
            Check(!load.CanReuse(null,settings),"load without history");
            Check(!load.CanReuse(new TrialAutoLoadPlan(1.5,45,2,5),settings),"changed search speed");
            Check(!load.CanReuse(new TrialAutoLoadPlan(1.5,20,3,5),settings),"changed search current");
            Check(!load.CanReuse(new TrialAutoLoadPlan(1.501,20,2,5),settings),"changed load target");
            var sine=new TrialSineStallPlan(8,4,5000,7,1.5);
            Check(sine.CanReuse(new TrialSineStallPlan(8,8,5000,7,1.5),settings),"period-only change");
            Check(!sine.CanReuse(null,settings),"sine without history");
            Check(!sine.CanReuse(new TrialSineStallPlan(8,4,5000,8,1.5),settings),"changed sine current");
            Check(!sine.CanReuse(new TrialSineStallPlan(8,4,5000,7,3),settings),"changed sine gain");
            Check(!sine.CanReuse(new TrialSineStallPlan(8,4,5100,7,1.5),settings),"changed hold voltage");
            Check(!sine.CanReuse(new TrialSineStallPlan(8.001,4,5000,7,1.5),settings),"changed peak");
            Check(new TrialSineStallPlan(8,4,5000,7,6).CanReuse(
                new TrialSineStallPlan(8,4,5000,7,7),settings),"identical effective gain");
        }

        static void Measurements()
        {
            var updates=new SineStallRun.Measurements();
            var s=new BoardSample {TickMs=uint.MaxValue-1};
            Check(updates.Accept(s,0),"first pair");
            s.TickMs=3;
            s.TorqueAgeMs=5;
            Check(!updates.Accept(s,0),"duplicate torque across tick wrap");
            s.TorqueAgeMs=0;
            Check(updates.Accept(s,0),"fresh pair across tick wrap");
            s.TickMs=4;
            s.AngleAgeMs=1;
            Check(!updates.Accept(s,0),"duplicate angle");
            s.TickMs=5;
            s.AngleAgeMs=BoardSample.UnknownAge;
            Check(!updates.Accept(s,0),"unknown angle");
            s.TickMs=6;
            s.TorqueAgeMs=1;
            s.AngleAgeMs=0;
            Check(!updates.Accept(s,0),"reused torque after missing angle");
            s.TickMs=500;
            s.TorqueAgeMs=240;
            Check(!updates.Accept(s,11) && updates.Accept(s,10),"host delay and inclusive age boundary");
            var plan=new TrialSineStallPlan(10,5,5000,3,1.5,new StallLimits(trip:12));
            var positive=new PeakSearch(plan,0,3,null);
            foreach (var search in new[]{positive,new PeakSearch(plan,0,3,positive)})
            {
                double sign=Math.Sign(search.Target);
                Check(!search.Observe(0,100,0,10*sign,0,0,false),"stale torque cannot identify a peak");
                Check(!search.Observe(.1,100,null,10*sign,0,0),"commanded angle cannot identify a peak");
                Check(!search.Observe(.2,100,sign,3*sign,0,0),"new low point");
                Check(search.Observe(.3,100,3*sign,10*sign,0,0),"fresh peak");
                Check(search.PeakAngle==3*sign && Math.Abs(search.Stiffness-3.5)<1e-9,"unpolluted signed stiffness");
                bool tripped=false;
                try { search.Observe(.4,0,null,sign*(plan.SeekTripNm+.1),0,0,false); }
                catch (InvalidOperationException) { tripped=true; }
                Check(tripped,"discarding an observation must not suppress the existing trip");
            }
        }

        static void LoadWindow()
        {
            var window=new AutoLoadController(1,100);
            var s=new BoardSample {TickMs=1000,TorqueMilliNm=1000,SpeedMilliRpm=20000,DacCommandMilliV=600};
            Check(window.Observe(s,0,false)==null,"new load window");
            for (ushort i=1;i<=90;i++)
            {
                s.TickMs++;
                s.TorqueAgeMs=i;
                s.DacCommandMilliV=900;
                Check(!window.Observe(s,.9,false).HasValue,"duplicate feedback");
            }
            s.TorqueAgeMs=0;
            s.DacCommandMilliV=600;
            for(uint t=1100;t<=1500;t+=100)
            {
                s.TickMs=t;
                ushort? result=window.Observe(s,1,false);
                Check(t==1500 ? result==600 : result==null,"one vote per measured torque");
            }
            s.TickMs=1550;
            Check(!window.Observe(s,1.1,false,101).HasValue,"old host sample resets stability");
            s.TickMs=1600;
            Check(!window.Observe(s,1.2,false).HasValue,"window must recover after stale feedback");
        }

        static void CenterTrip()
        {
            var plan=TrialPlanCompiler.Compile(new Dictionary<string,object> {
                {"steps",new[]{new Dictionary<string,object>{{"mode","sine_stall"},{"sineStallPeakNm",2},{"tripNm",5.6},{"stallMaxCurrentA",2},{"stallLockV",5}}}}
            },false);
            var group=plan.Groups[0];
            var sp=group.Steps[0].SineStall;
            var state=new RunProgress();
            var run=new SineStallRun(new object(),state,new ModernRunJournal(),new StageBudget(plan,group,0));
            using (var board=H723Connection.OpenVirtual(5,true))
            using (var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                var settings=board.ReadParams();
                uint owner=board.BeginRun();
                bool injected=false,stopped=false;
                board.ValidateCommand=(command,feedback)=>{
                    // Feed a deterministic pair of measured peaks. The return pulse lies
                    // above the explicitly configured 5.6 Nm threshold.
                    injected=state.Message.Contains("回中");
                    int torque=injected ? 6000 : state.Message.Contains("(1/2)") ? 2000 :
                        state.Message.Contains("(2/2)") ? -2000 : 0;
                    board.Simulate(v=>v.InjectedTorqueMilliNm=torque);
                };
                try
                {
                    run.AcquireSineStallStiffness(board,owner,sp,settings,Stopwatch.StartNew(),0,0,false,0,1,cancel.Token);
                }
                catch (InvalidOperationException ex) { stopped=ex.Message.Contains("准备阶段实测扭矩"); }
                finally { board.StopAndConfirm(owner); }
                Check(injected && stopped,"return-to-center overtorque must not enter playback");
            }
        }

        static void ThermalStop(string channel,double settle)
        {
            var d=ExperimentCatalog.List().Single(x=>x.id=="thermal-equilibrium");
            var values=d.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);
            values["workMode"]="rotary";
            values["speedRpm"]=-50;
            values["rotaryCurrentLimitA"]=2;
            values["settle"]=settle;
            values["ambientC"]=25;
            values[channel]=25;
            if (channel=="ntcTripC") values["ntcRole"]="monitor";
            var input=new ExperimentInput(new Dictionary<string,object>{{"id",d.id},{"digest",d.digest},{"values",values}});
            var run=new ThermalEquilibriumRun(input,false);
            using (var board=H723Connection.OpenVirtual(5,true))
            {
                int commands=0;
                board.ValidateCommand=(cmd,feedback)=>{
                    Check(!feedback.HasValue,"command after hot "+channel+" feedback");
                    Check(cmd.Mode==H723Mode.Speed && cmd.SpeedRpm==-50,"initial rotary command");
                    commands++;
                };
                var lease=new BoardActivityCoordinator().Acquire(board);
                string message=null;
                try { message=run.Run(lease,new ModernRunJournal(),"rotary-stop"); }
                finally
                {
                    var stopped=lease.Complete();
                    run.Release();
                    run.Finish(stopped,message,null,CancellationToken.None);
                }
                Check(commands>0 && message.Contains("中止阈值"),"missing thermal stop "+channel);
            }
        }

        static void ThermalLock(string mode,bool warmingMos)
        {
            var config=new ThermalEquilibriumSettings {
                WorkMode=mode,Mode="target-temp",TargetTempC=80,WindowS=20,
                HoldStableS=3,VerifyS=60,FreezeS=0,MaxRateCPerMin=100
            };
            var controller=new ThermalEquilibriumController(config);
            var d=new ThermalDecision();
            for (int t=0;t<250 && !d.Finished;t++)
            {
                // 0.04 K in 20 s looks flat by range alone, but is 7.2 K/h.
                double drift=Math.Min(100,t)*.002;
                d=controller.Update(new ThermalObservation {
                    TimeS=t, CoilC=t<2 ? 60 : warmingMos ? 80 : 79.8+drift,
                    MosC=warmingMos ? 70+drift : 70, ActualCurrentA=d.CommandA
                });
                if (t>30 && t<=100)
                    Check(d.Phase=="SeekCurrent" && !d.Finished,"early thermal lock "+mode+" / MOS="+warmingMos);
            }
            Check(d.Conclusion=="target_temp_equilibrium","never recovered after stable temperatures "+mode);
        }
    }
}
