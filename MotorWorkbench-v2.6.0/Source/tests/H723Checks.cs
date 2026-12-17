using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;


namespace MotorWorkbench
{
    internal static class H723Checks
    {
        static void Assert(bool ok,string reason) { if(!ok)throw new Exception("H723 · "+reason); }
        public static void Run()
        {
            var board=new VirtualBoard(723,5);
            FeedforwardPoint[] fit;
            using(var c=H723Connection.OpenVirtual(board,true))
            {
                Assert(c.PeriodMs==5 && c.Features.ModeMask==127,"200 Hz handshake");
                var defaults=c.ReadParams();
                Assert(defaults.ProtectMask==0 && defaults.DynDecimals==1 && defaults.DacMismatchMilliV==1500,"factory defaults");
                var range=c.PhaseRange();
                Assert(range.MinMilliA==-30000 && range.MaxMilliA==30000,"E0 1C readback");
                var calibration=new H723Calibration {MaxTorqueNm=16.5,MaxMv=4000,StepMv=400,SettleMs=250,SampleMs=100};
                int plus=0,minus=0;
                fit=calibration.Measure(c,s=>{if(s.StartsWith("-"))minus++;else plus++;},CancellationToken.None);
                Assert(plus>=8 && plus==minus && fit.Length==11 && fit[10].TorqueMilliNm==16500 &&
                    Math.Abs(fit[10].MilliV-3000)<100,"bidirectional calibration span");
                for(int i=1;i<fit.Length;i++)Assert(fit[i].TorqueMilliNm>fit[i-1].TorqueMilliNm && fit[i].MilliV>fit[i-1].MilliV,"monotone fit");
                defaults.Feedforward=fit;
                c.ApplyParams(defaults,true);
                Console.WriteLine("PASS H723 USB frames: 5 ms, mode mask 0x{0:X2}, E0 1C [{1},{2}] mA; calibration +{3}/-{4} plateaus, 11 FF points, 16.5 Nm={5} mV",
                    c.Features.ModeMask,range.MinMilliA,range.MaxMilliA,plus,minus,fit[10].MilliV);
            }
            board.Reboot(724);
            using(var c=H723Connection.OpenVirtual(board,true))
            {
                var stored=c.ReadParams();Assert(stored.LoadedFromFlash && stored.Feedforward.SequenceEqual(fit),"Flash reboot readback");
                c.BeginRun();
                var speed=new H723Setpoint {Mode=H723Mode.Speed,SpeedRpm=30,CurrentA=2,BrakeNm=16.5};
                for(int i=0;i<6000;i++)c.Send(speed);
                var pos=c.Latest.Value;
                speed.SpeedRpm=-30;speed.BrakeNm=10;
                for(int i=0;i<6000;i++)c.Send(speed);
                var neg=c.Latest.Value;
                Assert(neg.TickMs-pos.TickMs==30000 && pos.SpeedMilliRpm>29000 && neg.SpeedMilliRpm< -29000 &&
                    Math.Abs(pos.TorqueMilliNm-16500)<500 && Math.Abs(neg.TorqueMilliNm+10000)<500,"60 s multi segment signed feedback");
                c.Send(new H723Setpoint{Mode=H723Mode.Rest});
                Assert(board.SpeedCommandMilliRpm==0 && board.CurrentLimitMilliA==0,"Rest zero");
                c.Simulate(b=>{b.InjectedSpeedMilliRpm=120000;b.InjectedCurrentMilliA=20000;b.DacMismatch=true;});
                for(int i=0;i<20;i++)c.Send(speed);
                Assert(c.Latest.Value.Stage==BoardStage.LiveTrack && c.Latest.Value.SpeedMilliRpm==120000 &&
                    c.Latest.Value.MotorCurrentMilliA==20000,"ProtectMask None transient");
                c.Simulate(b=>{b.InjectedSpeedMilliRpm=null;b.InjectedCurrentMilliA=null;b.DacMismatch=false;b.PressK2();});
                Assert(board.Stage==BoardStage.Complete && c.Latest.Value.DacCommandMilliV==0 && board.SpeedCommandMilliRpm==0,"K2 zero");
                c.Stop();
                c.BeginRun();
                for(int i=0;i<20;i++)c.Send(new H723Setpoint{Mode=H723Mode.Current,CurrentA=-2.25});
                Assert(c.Latest.Value.MotorCurrentMilliA==-2250 && c.Latest.Value.DacCommandMilliV==0,"signed current");
                for(int i=0;i<20;i++)c.Send(new H723Setpoint{Mode=H723Mode.Torque,FeedTorqueNm=1.5});
                Assert(c.Latest.Value.DacCommandMilliV==0,"pure torque brake zero");
                c.Stop();
                Assert(c.Latest.Value.Stage==BoardStage.Idle && c.Latest.Value.MotorCurrentMilliA==0,"emergency Idle zero");
                c.BeginRun();c.Send(speed);c.Simulate(b=>b.Advance(590));
                Assert(board.Stage==BoardStage.LiveTrack,"watchdog early");
                c.Simulate(b=>b.Advance(5));
                Assert(board.Fault==BoardFault.HeartbeatLost && c.Latest.Value.DacCommandMilliV==0 && board.CurrentLimitMilliA==0,"watchdog at 600 ms");
                Console.WriteLine("PASS H723 virtual Flash reboot; 12000 commands / 60 s, measured {0:F3} -> {1:F3} Nm; K2/Idle/watchdog 600 ms zero, overshoot accepted, current=-2.250 A",
                    pos.TorqueMilliNm/1000.0,neg.TorqueMilliNm/1000.0);
            }
            using (var c=H723Connection.OpenVirtual(5,true))
            {
                long cursor=c.Cursor, now;
                var rows=new System.Collections.Generic.List<BoardSession.Observation>();
                var journal=new ModernRunJournal();
                int drained=0;
                uint? prior=null;
                for (int n=0;n<200;n++)
                {
                    c.Simulate(v=>v.Advance(40));
                    c.ReadSince(ref cursor,rows,out now);
                    Assert(rows.Count==8,"USB burst must retain all eight 5 ms frames");
                    foreach(var row in rows)
                    {
                        var sample=row.Sample;
                        Assert(!prior.HasValue || sample.TickMs-prior.Value==5,"5 ms board clock");
                        prior=sample.TickMs;
                        journal.Publish(ModernRunJournal.ToSample(sample,sample.TickMs*.001,0,0,-1,0),false,true);
                    }
                    drained+=journal.Drain().Count;
                }
                Assert(drained==1600 && journal.Drain()==null && c.Failure==null,"scope drain without loss");
                Console.WriteLine("PASS 1600 consecutive 5 ms samples through 40 ms bursts and scope drain");
            }
            VirtualBrakeSlew();
            using(var c=H723Connection.OpenVirtual(5,true))
            {
                var prm=c.ReadParams();
                prm.MotorLimitMilliA=450000;
                prm.DacLimitMilliV=750;
                c.ApplyParams(prm,false);
                var lease=new BoardActivityCoordinator().Acquire(c);
                var scan=new BrakeCalibrationRunner();
                try
                {
                    scan.Scan(lease,new System.Collections.Generic.Dictionary<string,object>{
                        {"currentA",410},{"speedRpm",550},{"maxMv",700},{"stepMv",100},
                        {"maxTorqueNm",10},{"settleMs",100},{"sampleMs",150}},new ModernRunJournal());
                    Assert(scan.Snapshot().Points.Length>0,"board-bounded high current / low voltage scan");
                }
                finally {lease.Complete();}
                var owner=c.BeginRun();
                c.Send(owner,new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=1,CurrentA=2,BrakeNm=1});
                for(int i=0;i<60;i++) c.Send(owner,new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=1,CurrentA=2,BrakeNm=1});
                Assert(c.Latest.Value.LowSlip,"low slip indication negotiated");
                var window=new AutoLoadController(1,100);
                window.Observe(c.Latest.Value,.3,false);
                Assert(window.Diagnosis().Contains("欠滑移") && window.Diagnosis().Contains("实测峰值"),"low slip diagnosis");
                c.StopAndConfirm(owner);
            }
            Trajectories();

        }

        internal static void VirtualBrakeSlew()
        {
            using (var connection = H723Connection.OpenVirtual(5, true))
            {
                var settings = connection.ReadParams();
                settings.DacSlewMilliVPerS = 50;
                connection.ApplyParams(settings, false);
                uint owner = connection.BeginRun();
                var command = new H723Setpoint
                {
                    Mode = H723Mode.Speed, SpeedRpm = 20, CurrentA = 1,
                    BrakeDirect = true, BrakeDirectMv = 5
                };
                // Four 0.25 mV control ticks must accumulate into the 1 mV reported output.
                for (int i = 0; i < 12; i++) connection.Send(owner, command);
                Assert(connection.Latest.Value.DacCommandMilliV == 3, "5 ms virtual ramp accumulates 0.25 mV ticks");

                command.Mode = H723Mode.Current;
                command.CurrentA = .5;
                command.SpeedRpm = 0;
                for (int i = 0; i < 4; i++) connection.Send(owner, command);
                Assert(connection.Latest.Value.DacCommandMilliV == 4, "active mode handoff retains the slew origin");

                connection.Send(owner, new H723Setpoint { Mode = H723Mode.Rest });
                connection.Simulate(board => board.Advance(20));
                Assert(connection.Latest.Value.DacCommandMilliV == 0 && connection.Latest.Value.MotorCurrentMilliA == 0,
                    "Rest clears OUT1 without waiting for the slew time");

                connection.IdleBetweenProtocols(owner);
                connection.SendDebug(owner, 20, 1, 5);
                connection.ConfirmManualMode(owner,true);
                connection.Simulate(board => board.Advance(60));
                Assert(connection.Latest.Value.Stage == BoardStage.DebugOpen && connection.Latest.Value.DacCommandMilliV == 3,
                    "open-loop debug uses the same fractional slew");
                connection.IdleBetweenProtocols(owner);
                connection.Send(owner,command);
                connection.ConfirmManualMode(owner,false);
                connection.Stop();
                connection.ConfirmIdle();
            }
            Console.WriteLine("PASS virtual H723 OUT1: 5 ms fractional slew, active mode handoff, Rest zero and debug ramp");
        }

        static void Trajectories()
        {
            foreach(int ms in new[]{5,2})
            using(var c=H723Connection.OpenVirtual(ms,true))
            {
                Assert(c.PeriodMs==ms,"negotiated period");
                c.BeginRun();
                foreach(int sec in new[]{4,5,6})
                {
                    double sum=0,peakStep=0,prev=0;
                    int count=0;
                    for(int t=0;t<=sec*1000;t+=ms)
                    {
                        double phase=2*Math.PI*t/(sec*1000), target=180*(1-Math.Cos(phase));
                        c.Send(new H723Setpoint{Mode=H723Mode.Position,AngleDegrees=target,SpeedLimitRpm=120,CurrentA=2});
                        peakStep=Math.Max(peakStep,Math.Abs(target-prev));prev=target;
                        var s=c.Latest;
                        if(s.HasValue && t%20==0){double error=s.Value.AngleMilliDegrees/1000.0-target;sum+=error*error;count++;}
                    }
                    double rms=Math.Sqrt(sum/count);
                    Assert(peakStep<1.5 && rms<12 && Math.Abs(c.ReadAngleMilliDegrees())<7000,"smooth trajectory error");
                    Console.WriteLine("PASS virtual position {0}s/{1}ms: RMS {2:F3} deg, peak command step {3:F3} deg",sec,ms,rms,peakStep);
                }
                for(int i=0;i<100;i++)c.Send(new H723Setpoint{Mode=H723Mode.Mit,AngleDegrees=12,SpeedRpm=1,Kp=20,Kd=1,FeedTorqueNm=.5,BrakeNm=.1});
                Assert(c.ReadAngleMilliDegrees()>10000,"MIT follows target");
                bool rejected=false;
                try{c.Send(new H723Setpoint{Mode=H723Mode.Mit,Kp=501});}catch(IOException){rejected=true;}
                Assert(rejected,"MIT driver range rejection");
                Console.WriteLine("PASS MIT at {0} ms, Kp=501 rejected",ms);
            }
        }
    }
}
