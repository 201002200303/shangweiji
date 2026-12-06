using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class H723Checks
    {
        static void Assert(bool ok,string reason) { if(!ok)throw new Exception("H723 · "+reason); }
        public static void Run(bool classic = true)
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
            VirtualBrakeSlew();
            Trajectories();
            if (classic) DeviceWindow();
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

                connection.SendDebug(owner, 20, 1, 5);
                connection.Simulate(board => board.Advance(60));
                Assert(connection.Latest.Value.Stage == BoardStage.DebugOpen && connection.Latest.Value.DacCommandMilliV == 3,
                    "open-loop debug uses the same fractional slew");
                connection.Stop();
                connection.ConfirmIdle();
            }
            Console.WriteLine("PASS virtual H723 OUT1: 5 ms fractional slew, active mode handoff, Rest zero and debug ramp");
        }

        static IEnumerable<Control> Controls(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var nested in Controls(child)) yield return nested;
            }
        }
        static void DeviceWindow()
        {
            var emulator = new VirtualBoard(970,5);
            using (var c=H723Connection.OpenVirtual(emulator,true))
            using (var form=new H723DeviceForm(c))
            {
                form.Show();
                Application.DoEvents();
                var controls=Controls(form).ToList();
                var status=(Label)controls.Single(x=>x.Name=="deviceStatus");
                controls.OfType<Button>().Single(x=>x.Text=="E0 1C 相电流量程").PerformClick();
                Assert(status.Text.Contains("-30") && status.Text.Contains("30 A"),"device window live phase range");
                var tabs=controls.OfType<TabControl>().Single();
                tabs.SelectedIndex=1;
                var mask=(CheckedListBox)controls.Single(x=>x.Name=="protectionMask");
                mask.SetItemChecked(mask.Items.IndexOf(BoardProtectionMask.Overload),true);
                var parameters=(DataGridView)controls.Single(x=>x.Name=="deviceParameters");
                var trip=parameters.Rows.Cast<DataGridViewRow>().Single(row=>Equals(row.Cells[0].Value,"TripMilliNm"));
                trip.Cells[1].Value="5000";
                controls.OfType<Button>().Single(x=>x.Text=="写入 Flash").PerformClick();
                Assert(status.Text.Contains("已写入 Flash"),"parameter page write");
                c.BeginRun();
                c.Send(new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=30,CurrentA=2});
                form.Close();
                Assert(emulator.Stage==BoardStage.LiveTrack && emulator.SpeedCommandMilliRpm==30000,
                    "closing read-only device window must preserve a Composer-owned run");
                c.Stop();
            }
            emulator.Reboot(971);
            using(var c=H723Connection.OpenVirtual(emulator,true))
            {
                var p=c.ReadParams();
                Assert(p.LoadedFromFlash && p.ProtectMask==BoardProtectionMask.Overload && p.TripMilliNm==5000,"UI Flash mask reboot readback");
                c.BeginRun();
                c.Simulate(b=>b.InjectedTorqueMilliNm=5100);
                try {c.Send(new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=30,CurrentA=2});}catch(IOException){}
                Assert(emulator.Fault==BoardFault.Overload && emulator.CurrentLimitMilliA==0,"enabled overload actual trip");
            }
            Console.WriteLine("PASS device WinForms: E0 1C readback; Overload checkbox + 5000 mNm written to Flash, reboot and 5100 mNm trip");
            using (var c=H723Connection.OpenVirtual(5,false))
            using (var form=new H723DeviceForm(c))
            {
                form.Show(); Application.DoEvents();
                Controls(form).OfType<Button>().Single(x=>x.Text=="开始正反转标定").PerformClick();
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while ((!c.Latest.HasValue || c.Latest.Value.Stage!=BoardStage.DebugOpen) && clock.ElapsedMilliseconds<2500)
                    { Application.DoEvents();Thread.Sleep(5); }
                Assert(c.Latest.HasValue && c.Latest.Value.Stage==BoardStage.DebugOpen,"owned sweep started");
                form.Close();
                clock.Restart();
                while(form.Visible && clock.ElapsedMilliseconds<2500){Application.DoEvents();Thread.Sleep(5);}
                Assert(!form.Visible,"closing during a sweep awaits its cancellation");
                c.ConfirmIdle();
            }
            Console.WriteLine("PASS closing device window preserves Composer run; closing during calibration cancels worker and confirms Idle");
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
