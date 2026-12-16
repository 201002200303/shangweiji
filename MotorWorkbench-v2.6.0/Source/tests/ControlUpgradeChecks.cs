using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    internal static class ControlUpgradeChecks
    {
        static void Check(bool ok,string why) {if(!ok) throw new Exception("Control upgrade: "+why);}
        static void Reject(Action action,string field)
        {
            try {action();}
            catch(ArgumentException ex) {Check(ex.Message.Contains(field),ex.Message);return;}
            catch(InvalidOperationException ex) {Check(ex.Message.Contains(field),ex.Message);return;}
            throw new Exception("Expected rejection: "+field);
        }

        static void Control()
        {
            var fixture=new Map{{"transmission",new Map{{"effectiveKt",2},{"measurement",new Map{{"frictionNm",.4}}}}}};
            var step=new Map{{"mode","sine_stall"},{"sineStallPeriodS",4},{"sineStallPeakNm",2},
                {"stallMaxCurrentA",4},{"stallLockV",5},{"servoSlew",1000},{"stallServo","auto"},
                {"slipRpm",null},{"tripNm",-1},{"slipDeg",0},{"stopCurrentRatio",null}};
            var req=new Map{{"steps",new[]{step}}};
            Func<TrialStepPlan> compile=()=>TrialPlanCompiler.Compile(req,false,fixture).Groups[0].Steps[0];
            step["stallOptionsMode"]="stall";
            Reject(()=>compile(),"另一模式");
            step["stallOptionsMode"]="sine_stall";
            step.Remove("slipRpm");
            step["servoSlipRpm"]=13;
            var plan=compile();
            Check(plan.Limits.slipRpm==0,"legacy ordinary slip leaked into sine");
            step.Remove("servoSlipRpm");
            step["slipRpm"]=null;
            var seek=new Map{{"motorMode","current"},{"brakeMode","lock_nm"},{"brakeStart",1},{"lockCurrentA",2},{"lockSpeedRpm",1}};
            var slow=new Map{{"steps",new[]{seek}}};
            Check(TrialPlanCompiler.Compile(slow).Groups[0].Steps[0].AutoLoad.MinRpm==0,"default low speed");
            seek["lockMinRpm"]=3;
            Reject(()=>TrialPlanCompiler.Compile(slow),"lockMinRpm");
            seek["lockMinRpm"]=0;
            TrialPlanCompiler.Compile(slow);
            Check(plan.Servo.kt==2 && plan.Servo.frictionA==.2 && plan.ResolutionNm==.02,"fixture gain + friction");
            Check(plan.Evaluate(1,4,0).TargetTorqueNm==2 && plan.Evaluate(3,4,0).TargetTorqueNm==-2,"signed sine reference");
            step["servoResolutionNm"]=.01;
            Check(compile().SineStall!=null && compile().Servo==null,"coarse resolution must select cascade");
            step["stallServo"]="current";
            double previous=0;
            foreach(string gain in new[]{"smooth","balanced","fast"})
            {
                step["sensitivity"]=gain;
                var servo=compile().Servo;
                var loop=new CurrentStallLoop(servo,new BoardV2Params());
                var s=new BoardSample{Stage=BoardStage.LiveTrack,DacCommandMilliV=5000,DacMeasuredMilliV=5000,
                    SpeedMilliRpm=200000,MotorCurrentMilliA=4000,TickMs=uint.MaxValue-10};
                loop.Demand(2,s,0);
                s.TickMs=14;
                double command=loop.Demand(2,s,0).CurrentA;
                Check(command>previous && Math.Abs(command-(1.2+(.35+1.5*.025)*servo.gain))<1e-9,"normalized PI + wrap");
                previous=command;
                for(int i=1;i<=4;i++)
                {
                    s.TickMs+=5;s.TorqueAgeMs+=5;s.TorqueMilliNm=9000;
                    Check(loop.Demand(2,s,0).CurrentA==command,"PI reused DYN frame");
                }
                s.TickMs+=5;s.TorqueAgeMs=0;
                Check(loop.Demand(-2,s,0).CurrentA<0,"fresh reversal");
            }
            var disabled=StallLimits.Parse(step);
            disabled.Check(-100,200,40,1,2000);
            Reject(()=>new StallLimits(rpm:1).Check(0,-1,0,1,null),"转速");
            Reject(()=>new StallLimits(trip:3).Check(-3,0,0,1,null),"扭矩");
            Reject(()=>new StallLimits(degrees:1).Check(0,0,0,1,-1),"角度");
            Reject(()=>new StallLimits(ratio:.9).Check(0,0,-9,10,null),"电流");
            var window=new VerificationWindow(1,20,new Map{{"settleMs",null},{"sampleMs",0},{"speedTolerancePct",-1},
                {"tolerancePct",0},{"toleranceNm",0},{"minSamples",0}});
            window.Observe(100,8,0,0);window.Observe(101,8,0,1);
            Check(window.passed && window.samples==1,"disabled criteria");
            var unlimited=SessionEnvelope.Parse(new[]{"--allow-physical"});
            unlimited.Check(new H723Setpoint{CurrentA=100,FeedTorqueNm=200,BrakeDirectMv=10000},null);
            Check(!unlimited.maxCurrentA.HasValue && unlimited.expiresUtc==null,"empty grant");
            var partial=new SessionEnvelope(new Map{{"maxTorqueNm",null},{"maxCurrentA",2}});
            Reject(()=>partial.Check(new H723Setpoint{CurrentA=-3},null),"电流");
            partial.Check(new H723Setpoint{FeedTorqueNm=200},null);
            var speed=new Map{{"motorMode","speed"},{"motorStart",0}};
            var request=new Map{{"steps",new[]{speed}}};
            Reject(()=>TrialPlanCompiler.Compile(request),"motorCurrentA");
            speed["motorCurrentA"]=2;speed["motorMode"]="position";
            Reject(()=>TrialPlanCompiler.Compile(request),"motorSpeedLimitRpm");
            speed["motorMode"]="speed";speed["motorShape"]="pulse";speed["motorEnd"]=10;
            foreach(int duty in new[]{0,1})
            {
                speed["motorDuty"]=duty;
                var preview=TrialPlanCompiler.Compile(request).BuildPreview();
                Check(preview.motor.All(x=>x==10*duty),"pulse endpoints");
            }
            speed["motorDuty"]=1.1;
            Reject(()=>TrialPlanCompiler.Compile(request),"motorDuty");
        }

        static void Playback()
        {
            using(var b=H723Connection.OpenVirtual(5,true))
            {
                TrialRun.ConfigureVirtualBrake(b,false);
                var steps=new[]{
                    new Map{{"motorMode","speed"},{"motorCurrentA",2},{"motorStart",0},{"durationS",.1}},
                    new Map{{"motorMode","speed"},{"motorCurrentA",2},{"motorStart",12},{"brakeMode","direct_v"},
                        {"brakeStart",.2},{"waitForOut1",true},{"out1StableMs",50},{"durationS",.1}},
                    new Map{{"motorMode","speed"},{"motorCurrentA",2},{"motorStart",14},{"brakeMode","direct_v"},
                        {"brakeStart",.2},{"waitForOut1",true},{"out1StableMs",50},{"durationS",.1}},
                    new Map{{"motorMode","current"},{"motorStart",.25},{"brakeMode","lock_nm"},{"brakeStart",1},
                        {"lockCurrentA",3},{"lockSpeedRpm",20},{"durationS",.1}},
                    new Map{{"motorMode","current"},{"motorStart",.3},{"brakeMode","lock_nm"},{"brakeStart",1},
                        {"lockCurrentA",3},{"lockSpeedRpm",20},{"waitForOut1",true},{"out1StableMs",50},{"durationS",.1}},
                    new Map{{"mode","sine_stall"},{"stallServo","current"},{"servoKt",1},{"servoSlew",20},
                        {"sineStallPeakNm",1},{"sineStallPeriodS",.2},{"stallLockV",5},{"stallMaxCurrentA",3},{"durationS",.25}}
                };
                var run=new ModernTrialExecutor(new Map{{"steps",steps}},false);
                var lease=new BoardActivityCoordinator().Acquire(b);
                var log=new ModernRunJournal();
                log.Begin("handoff","virtual");
                int preparation=0, reuseSamples=0; bool firstWave=false;
                bool auto=false,playingFixed=false;
                b.ValidateCommand=(cmd,s)=>{
                    if(cmd.Mode==H723Mode.Current && cmd.CurrentA==.25) firstWave=true;
                    if(firstWave && cmd.Mode==H723Mode.Speed && cmd.SpeedRpm==20)
                    {
                        Check(cmd.BrakeDirect && cmd.BrakeDirectMv>0,"reuse must not seek again");
                        reuseSamples++;
                    }
                    if(cmd.Mode==H723Mode.Speed && cmd.SpeedRpm==12) playingFixed=true;
                    if(cmd.Mode==H723Mode.Current && cmd.BrakeDirectMv==200 && cmd.CurrentA==0)
                    {
                        Check(!playingFixed,"adjacent fixed steps must not reset motor effort");
                        preparation++;
                    }
                    if(cmd.Mode==H723Mode.Speed && cmd.SpeedRpm==20 && cmd.BrakeDirect && cmd.BrakeDirectMv>0) auto=true;
                };
                string result="";
                try {result=run.Run(lease,log,Guid.NewGuid().ToString("N"));}
                finally
                {
                    var stop=lease.Complete();
                    run.Release();run.Finish(stop,result,null,lease.Token);
                    Check(stop.Confirmed,"stop");
                }
                var rows=log.Recorded();
                Check(rows.Any(s=>s.stepIndex==0 && s.sentMode=="Speed" && s.sentMotor==0 && !s.sentZeroCurrent &&
                    s.sentLimitA==2 && s.outCmdV==0),"speed zero hold");
                Check(preparation>=10 && rows.Any(s=>s.stepIndex==1 && s.sentMotor==12 && s.outCmdV==.2),"fixed OUT1");
                Check(rows.Any(s=>s.stepIndex==2 && s.sentMotor==14 && s.outCmdV==.2),"continued OUT1");
                Check(auto && rows.Any(s=>s.stepIndex==3 && s.sentMode=="Current" && s.lockedBrakeV>0 && s.sentBrakeV==s.lockedBrakeV),"auto lock");
                Check(reuseSamples>=10 && rows.Any(s=>s.stepIndex==4 && s.sentMotor==.3),"reuse must confirm OUT1 before playback");
                Check(rows.Any(s=>s.stepIndex==5 && s.sentMotor>0) && rows.Any(s=>s.stepIndex==5 && s.sentMotor<0),"current sine playback");
                Check(File.Exists(Path.Combine(run.Folder,"report.html")),"report");
                var sw=Stopwatch.StartNew();
                double[] ticks=TrialScheduler.Ticks(b,sw,CancellationToken.None).Take(61).ToArray();
                Console.WriteLine("Scheduler 60 x 5 ms wall time {0:F2} ms",(ticks.Last()-ticks.First())*1000);
            }
        }

        internal static void Run()
        {
            Control();
            Playback();
            Console.WriteLine("PASS optional limits, fixture gain, PI timestamp, open-loop / fixed / auto handoff, sine current and report");
        }
    }
}
