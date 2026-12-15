using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // No ideal feedforward is installed. Every run starts at zero and uses
    // only the actual table restored through the local preset store.
    internal static class CalibrationPipelineChecks
    {
        static void Require(bool ok,string msg){if(!ok)throw new Exception("Pipeline: "+msg);}
        static void Motion(H723Connection b, Action<BoardActivityCoordinator.Lease> run)
        {
            var lease=new BoardActivityCoordinator().Acquire(b);
            try {run(lease);}
            finally {Require(lease.Complete().Confirmed,"unconfirmed stop");}
        }

        static BoardSample Hold(H723Connection b, uint owner,H723Setpoint command,int ms)
        {
            for(int t=0;t<ms;t+=b.PeriodMs) b.Send(owner,command);
            bool match;long delay;
            var s=b.Snapshot(owner,out match,out delay);
            Require(match && s.HasValue && s.Value.Fault==BoardFault.None,"feedback missing or faulted");
            return s.Value;
        }

        static double Sine(H723Connection b,BoardV2Params p,double peak,out double ratio)
        {
            var step=new Map{{"mode","sine_stall"},{"durationS",12},{"sineStallPeakNm",peak},
                {"sineStallPeriodS",6},{"stallLockV",7.5},{"stallMaxCurrentA",14}};
            var plan=TrialPlanCompiler.Compile(new Map{{"steps",new object[]{step}}});
            var sp=plan.Groups[0].Steps[0].SineStall;
            var journal=new ModernRunJournal();
            var run=new SineStallRun(new object(),new RunProgress(),journal,new StageBudget(plan,plan.Groups[0],0));
            Motion(b,lease=>{
                uint owner=lease.BeginRun();
                var clock=System.Diagnostics.Stopwatch.StartNew();
                // Test harness watchdog only, never used by the product.
                using(var timeout=new System.Threading.CancellationTokenSource(20000))
                {
                    var cal=run.AcquireSineStallStiffness(b,owner,sp,p,clock,0,0,true,0,1,timeout.Token);
                    run.ExecuteSineStallStep(b,owner,sp,cal,p,12,clock,0,0,1,timeout.Token);
                }
            });
            if (peak==16.5 && b.PeriodMs==2 && p.DynDecimals==2)
                File.WriteAllLines(Path.Combine(JointModuleProfile.Root,"tracking.csv"),new[]{"time_s,command_Nm,feedback_Nm"}.Concat(
                    journal.Recorded().Where(x=>x.stage=="Executing" && x.torque.HasValue).Where((x,i)=>i%5==0)
                    .Select(x=>string.Format(CultureInfo.InvariantCulture,"{0:F4},{1:F5},{2:F5}",x.t,x.targetTorque,x.torque))));
            var samples=journal.Recorded().Where(x=>x.stage=="Executing"&&x.t>=6&&x.torque.HasValue).ToArray();
            Require(samples.Length>200 && samples.Min(x=>x.torque.Value)<0 && samples.Max(x=>x.torque.Value)>0,"sine feedback");
            ratio=Math.Max(Math.Abs(samples.Min(x=>x.torque.Value)),samples.Max(x=>x.torque.Value))/peak;
            return 100*Math.Sqrt(samples.Average(x=>Math.Pow(x.torque.Value-x.targetTorque,2)))/peak;
        }

        static double Triangle(H723Connection b,double peak,double estimatedK)
        {
            var def=ExperimentCatalog.List().Single(d=>d.id=="stiffness");
            var values=def.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);
            values["ff"]=1/estimatedK;values["kp"]=.35/estimatedK;values["ki"]=1.5/estimatedK;
            values["slew"]=Math.Max(24*peak/6,2)/estimatedK;
            values["integral"]=Math.Max(.35*peak,1.5)/estimatedK;
            values["dead"]=0;values["current"]=14;
            var ctrl=new SignedTorqueController(new ExperimentInput(new Map{{"id",def.id},{"digest",def.digest},{"values",values}}));
            double sum=0;int count=0;
            Motion(b,lease=>{
                uint owner=lease.BeginRun();
                var cmd=new H723Setpoint{Mode=H723Mode.Current,BrakeDirect=true,BrakeDirectMv=7500};
                var feedback=Hold(b,owner,cmd,1000);
                for(int t=0;t<12000;t+=b.PeriodMs)
                {
                    double target=SignedTorqueController.Triangle(t%6000*.001,6,peak);
                    double measured=feedback.TorqueMilliNm*.001;
                    cmd.CurrentA=Math.Round(ctrl.Next(target,measured,b.PeriodMs*.001),2,MidpointRounding.AwayFromZero);
                    if (t>=6000){sum+=(target-measured)*(target-measured);count++;}
                    feedback=Hold(b,owner,cmd,b.PeriodMs);
                }
            });
            return 100*Math.Sqrt(sum/count)/peak;
        }

        static double RotaryHeat(H723Connection b,double load,double kt)
        {
            // A new heat soak on the same plant and the same persisted table.
            // Accelerate only the thermal state equation and its matching observation clock.
            var p=new ThermalEquilibriumSettings{WorkMode="rotary",LoadTorqueNm=load,FreezeS=0,
                WindowS=600,HoldStableS=120,SlewNmPs=Math.Max(1,load/25)};
            var controller=new ThermalEquilibriumController(p);
            double result=double.NaN;
            b.Simulate(v=>v.UseThermalFixture(25,kt,true));
            Motion(b,lease=>{
                uint owner=lease.BeginRun();
                var drive=new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=20,CurrentA=14};
                Hold(b,owner,drive,100);
                for(int t=0;t<60000;t+=10)
                {
                    var s=Hold(b,owner,drive,10);
                    var d=controller.Update(new ThermalObservation{
                        TimeS=t*.001*VirtualBoard.ThermalFastForward,CoilC=s.MotorCentiC*.01,
                        MosC=s.HasDriveTemp?s.DriveCentiC*.01:double.NaN,MotorAgeMs=s.MotorAgeMs,
                        TorqueNm=s.TorqueMilliNm*.001,ActualCurrentA=s.MotorCurrentMilliA*.001,
                        SpeedRpm=s.SpeedMilliRpm*.001,AngleDeg=s.AngleMilliDegrees*.001,NtcC=25});
                    if(d.Finished)
                    {
                        Require(d.Conclusion=="measured_equilibrium","rotary heat "+d.Conclusion+" "+d.Reason);
                        result=d.EquilibriumCoilC;
                        Require(Math.Abs(s.TorqueMilliNm*.001-load)<=Math.Max(.05,.04*load) &&
                            Math.Abs(s.SpeedMilliRpm-20000)<100,"thermal load did not track");
                        break;
                    }
                    drive.BrakeNm=d.CommandLoad;
                }
            });
            Require(!double.IsNaN(result),"rotary equilibrium missing");
            return result;
        }

        static void Case(StreamWriter csv,double k,double brake,bool curved,int period,int decimals,string rig)
        {
            double scanTarget=Math.Min(10*k,5*brake);
            double verify=Math.Round(.6*scanTarget,3);
            const double limit=14;
            using(var b=H723Connection.OpenVirtual(period,true))
            {
                b.Simulate(v=>{
                    v.ConfigureCalibrationFixture(k,.08,brake);
                    if(curved) v.SimulatedBrakeNm=volts=>{
                        double x=Math.Max(0,volts-.04);
                        return brake*x*(.75+.025*x);
                    };
                    v.Advance(100);
                });
                var settings=b.ReadParams().Clone();
                settings.MotorLimitMilliA=14000;
                settings.DynDecimals=(byte)decimals;
                settings.Feedforward=new FeedforwardPoint[0];
                settings.DacLimitMilliV=7800;
                b.ApplyParams(settings,false);
                b.ZeroTorque();
                var plans=new BenchPlans();
                var context=new Transmission{mode=rig=="A"?"direct":"series_gearbox"};
                plans.Edit(context);
                var runner=new BrakeCalibrationRunner{Fixture=context};
                Motion(b,lease=>runner.Scan(lease,new Map{{"speedRpm",20},{"currentA",limit},
                    {"maxTorqueNm",scanTarget},{"bidirectional",true},{"maxMv",7500},{"stepMv",1000},
                    {"settleMs",500},{"sampleMs",350}},new ModernRunJournal()));
                var scan=runner.Snapshot();
                if(k==120 && brake==5.5 && period==2 && curved)
                    File.WriteAllLines(Path.Combine(JointModuleProfile.Root,"calibration.csv"),
                      new[]{"direction,mV,torque_Nm,current_A,rpm,used"}.Concat(scan.Points.Select(row=>
                      string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F5},{3:F6},{4},{5}",row["dir"],row["mv"],
                          row["torqueNm"],row["phaseA"],row["speedRpm"],row["valid"]))));
                string name=rig+"-"+k+"-"+brake+"-"+curved;
                plans.Save(new Map{{"source","scan"},{"name",name},{"scanId",scan.ScanId},
                    {"maxTorqueNm",scanTarget},{"maxCurrentA",limit},{"bidirectional",true},
                    {"maxMv",7500},{"stepMv",1000},{"verifyTargetNm",verify}},runner,null);
                var reloaded=new BenchPlans().Select(name);
                Require(b.ReadParams().Feedforward.Length==0 && reloaded.setup.context.mode==context.mode &&
                    reloaded.setup.calFit.ktNmPerA.HasValue && reloaded.setup.measuredPoints.Length==scan.Points.Length &&
                    reloaded.Feedforward.Length<=11 && reloaded.Feedforward.Last().TorqueMilliNm>=scanTarget*980,
                    "local table, coverage or fit "+name);
                var selected=reloaded.setup.calFit;
                double err=Math.Abs(selected.ktNmPerA.Value/k-1)*100;
                settings=b.ReadParams().Clone();
                settings.Feedforward=reloaded.Feedforward;
                b.ApplyParams(settings,true);
                var readback=b.ReadParams();
                Require(BrakeCalibrationRunner.FeedforwardKey(readback.Feedforward)==
                    BrakeCalibrationRunner.FeedforwardKey(runner.Table),"Flash table mismatch");
                Motion(b,lease=>runner.Verify(lease,new Map{{"targetNm",verify},{"currentA",limit},{"speedRpm",20}}));
                var check=(Map)runner.Snapshot().Verification;
                double worst=0,lockedError=0,stallError=0,currentError=0,positionError=0;
                int longest=0,locks=0;
                foreach(int sign in new[]{1,-1})
                {
                    Motion(b,lease=>{
                        uint owner=lease.BeginRun();
                        var drive=new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=sign*20,CurrentA=limit,BrakeNm=verify};
                        var load=new TrialAutoLoadPlan(verify,sign*20,limit,5);
                        ushort? mv=null;
                        double elapsed=0;
                        try {
                            mv=ModernTrialExecutor.AcquireLoad(b,owner,load,load.EffectiveCurrent(readback),
                                System.Diagnostics.Stopwatch.StartNew(),0,0,load.TimeoutS,AutoLoadController.MaxTorqueAge(readback),
                                0,1,lease.Token,t=>elapsed=t,dto=>{});
                            longest=Math.Max(longest,(int)Math.Round(elapsed*1000));locks++;
                        } catch(InvalidOperationException ex) {
                            if(!ex.Message.Contains("自动定载超时")) throw;
                            Console.WriteLine("LOCK {0} {1} {2}",name,sign,ex.Message);
                        }
                        if(mv.HasValue)
                        {
                            drive.BrakeDirect=true;
                            drive.BrakeDirectMv=mv.Value;
                            var held=Hold(b,owner,drive,1200);
                            lockedError=Math.Max(lockedError,Math.Abs(held.TorqueMilliNm*.001-sign*verify));
                        }
                        drive.BrakeDirect=false;
                        foreach(double fraction in new[]{.3,.75,.45})
                        {
                            drive.BrakeNm=Math.Round(fraction*scanTarget,3);
                            var result=Hold(b,owner,drive,3000);
                            worst=Math.Max(worst,Math.Abs(result.TorqueMilliNm*.001-sign*drive.BrakeNm));
                        }
                    });
                    // In current mode with a locked brake, command the measured gain.
                    // Use the ENCOS current command increment of 0.01 A.
                    double amps=Math.Round(verify/selected.ktNmPerA.Value,2);
                    Motion(b,lease=>{
                        uint owner=lease.BeginRun();
                        var data=Hold(b,owner,new H723Setpoint{Mode=H723Mode.Current,CurrentA=sign*amps,
                            BrakeDirect=true,BrakeDirectMv=7500},1500);
                        currentError=Math.Max(currentError,Math.Abs(data.TorqueMilliNm*.001-sign*verify));
                    });
                    Motion(b,lease=>{
                        uint owner=lease.BeginRun();
                        var data=Hold(b,owner,new H723Setpoint{Mode=H723Mode.StallTorque,CurrentA=limit,
                            FeedTorqueNm=sign*verify,BrakeDirect=true,BrakeDirectMv=7500},4000);
                        stallError=Math.Max(stallError,Math.Abs(data.TorqueMilliNm*.001-sign*verify));
                    });
                    Motion(b,lease=>{
                        uint owner=lease.BeginRun();
                        double center=b.InitialAngleDegrees();
                        var drive=new H723Setpoint{Mode=H723Mode.Position,AngleDegrees=center,SpeedLimitRpm=20,CurrentA=limit,
                            BrakeDirect=true,BrakeDirectMv=7500};
                        Hold(b,owner,drive,1000);
                        drive.AngleDegrees=center+sign*verify/10;
                        var data=Hold(b,owner,drive,2500);
                        positionError=Math.Max(positionError,Math.Abs(data.TorqueMilliNm*.001-sign*verify));
                    });
                }
                double ratio;
                double sine=Sine(b,readback,verify,out ratio);
                double triangle=Triangle(b,verify,selected.ktNmPerA.Value);
                double coil=RotaryHeat(b,.30*scanTarget,selected.ktNmPerA.Value);
                // These are assertions about the specified simulated plants, never runtime limits.
                Require((bool)check["passed"] && locks==2 && err<4 && worst<=.05 &&
                    lockedError<=Math.Max(.05,.04*verify) && stallError<=Math.Max(.05,.04*verify) &&
                    positionError<=.02 && currentError<=.005*k+verify*err/100+.011 &&
                    sine<8 && ratio>.90 && ratio<1.10 && triangle<60,"trajectory mismatch "+name);
                csv.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7:F3},{8},{9:F6},{10:F4},{11},{12},{13},{14},{15},{16:F4},{17:F4},{18:F4},{19:F4},{20:F4},{21:F5},{22:F4},{23:F4},{24:F4},{25:F2}",
                    rig,k,brake,curved?"curved":"linear",period,decimals,scanTarget,
                    reloaded.Feedforward.Last().TorqueMilliNm*.001,reloaded.Feedforward.Length,
                    selected.ktNmPerA,err,verify,check["passed"],check["avgErrorNm"],locks,longest,
                    lockedError,worst,currentError,stallError,positionError,selected.forward.currentSpanA,sine,ratio,triangle,coil));
                csv.Flush();
                plans.Delete(name);
            }
        }

        static void SensorRange(string root)
        {
            using(var csv=new StreamWriter(Path.Combine(root,"sensor-range.csv")))
            {
                csv.WriteLine("nameplate_Nm,decimals,K_Nm_A,brake_Nm_V,scan_target_Nm,top_Nm,K_fit,verify_target,MAE_Nm");
                for(byte d=0;d<=6;d++)
                using(var b=H723Connection.OpenVirtual(5,true))
                {
                    double range=new[]{500d,100,30,10,5,2,1}[d];
                    double k=range*.1,brake=range*.12,target=range*.5;
                    b.Simulate(v=>{v.ConfigureCalibrationFixture(k,.08,brake);v.Advance(100);});
                    var p=b.ReadParams().Clone();
                    p.DynDecimals=d;p.MotorLimitMilliA=14000;p.Feedforward=new FeedforwardPoint[0];
                    b.ApplyParams(p,false);
                    b.ZeroTorque();
                    var runner=new BrakeCalibrationRunner{Fixture=new Transmission{sensorRangeNm=range}};
                    Motion(b,lease=>runner.Scan(lease,new Map{{"currentA",14},{"maxTorqueNm",target},{"bidirectional",true}},new ModernRunJournal()));
                    p.Feedforward=runner.Table;
                    b.ApplyParams(p,true);
                    Motion(b,lease=>runner.Verify(lease,new Map{{"targetNm",target*.6},{"currentA",14}}));
                    var result=runner.Snapshot();
                    Require((bool)result.Verification["passed"] && result.Fit.ktNmPerA.HasValue &&
                        Math.Abs(result.Fit.ktNmPerA.Value/k-1)<.04,"sensor resolution "+d);
                    csv.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5},{6:F6},{7},{8}",
                        range,d,k,brake,target,runner.Table.Last().TorqueMilliNm*.001,result.Fit.ktNmPerA,
                        target*.6,result.Verification["avgErrorNm"]));
                }
            }
            Console.WriteLine("PASS 7 sensor setups from 1 to 500 Nm, decimals 0..6, zero, scan, program and verify");
        }

        internal static void Run()
        {
            string root=JointModuleProfile.Root;
            Environment.SetEnvironmentVariable("MWB_TEST_DATA",Path.Combine(root,"pipeline"));
            try{
                SensorRange(root);
                int index=0;
                using(var csv=new StreamWriter(Path.Combine(root,"pipeline.csv")))
                {
                    csv.WriteLine("rig,K_Nm_A,brake_Nm_V,model,period_ms,decimals,request_Nm,top_Nm,points,K_fit,K_err_pct,verify_target,verify_pass,verify_MAE_Nm,locks,seek_ms,lock_err_Nm,step_err_Nm,current_err_Nm,stall_err_Nm,position_err_Nm,span_A,sine_nrmse_pct,sine_peak_ratio,triangle_nrmse_pct,rotary_coil_C");
                    foreach(bool alternate in new[]{false,true})
                    foreach(bool curved in new[]{false,true})
                    foreach(double k in new[]{.4,1.4,10,54,120})
                    foreach(double brake in new[]{.1,1,5.5,50})
                    {
                        Case(csv,k,brake,curved,(index++%2==0)!=alternate?2:5,curved?2:3,k<10?"A":"B");
                    }
                }
                Console.WriteLine("PASS {0} zero / sweep / save / reload / program / verify / bidirectional control sequences",index);
            } finally{Environment.SetEnvironmentVariable("MWB_TEST_DATA",root);}
        }
    }
}
