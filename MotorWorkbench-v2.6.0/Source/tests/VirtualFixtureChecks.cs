using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // A manually clocked wire-level harness. Every result below comes from
    // encoded board telemetry or an ACK/NACK, never the simulated plant fields.
    internal static class VirtualFixtureChecks
    {
        static void Require(bool value, string what)
        {
            if (!value) throw new Exception("Virtual H723: " + what);
        }

        sealed class Rig
        {
            public readonly VirtualBoard Board;
            public BoardSample Sample;
            BoardFrame last;
            ushort sequence;

            public Rig(int period = 5)
            {
                Board = new VirtualBoard(723, period);
                var reader = new BoardFrameReader();
                Board.Transmitted += bytes => reader.Feed(bytes, 0, bytes.Length, frame => {
                    last = frame;
                    if (frame.Message == BoardMessage.PositionTelemetry || frame.Message == BoardMessage.EventAlarm)
                        Sample = BoardTelemetry.Decode(frame).Samples[0];
                });
            }

            public void Send(BoardFrame frame)
            {
                last = null;
                Board.Receive(BoardProtocol.Encode(frame));
            }

            public void Expect(BoardFrame frame, BoardStatus status)
            {
                Send(frame);
                Require(last != null && last.Sequence == frame.Sequence && BoardReply.Decode(last).Status == status,
                    frame.Message + " #" + frame.Sequence + " expected " + status);
            }

            public void Configure(BoardV2Params p, bool persist = false)
            {
                Expect(p.Encode(++sequence, Board.BootId, persist), BoardStatus.Ok);
            }

            public BoardV2Params Read()
            {
                Send(new BoardFrame(++sequence, BoardMessage.GetParams, new byte[0]));
                return BoardV2Params.Decode(last);
            }

            public void Control(BoardAction action, uint reference, BoardStatus expected)
            {
                Expect(new BoardControl { BootId = Board.BootId, Action = action, Reference = reference }.Encode(++sequence), expected);
            }

            public void Speed(double rpm, double target)
            {
                Send(new H723Setpoint { Mode = H723Mode.Speed, SpeedRpm = rpm, CurrentA = 12, BrakeNm = target }
                     .Encode(++sequence, Board.BootId, 17));
                Require(last == null, "valid setpoint was rejected");
            }

            public void Debug(int rpm, ushort mv, int durationMs)
            {
                for (int t = 0; t < durationMs; t += 100)
                {
                    Send(new BoardLiveCommand { BootId = Board.BootId, RunId = 17, Mode = BoardLiveMode.Debug,
                        MotorMilliRpm = rpm * 1000, MotorLimitMilliA = 12000, DirectDacMilliV = mv }.Encode(++sequence));
                    Board.Advance(100);
                }
            }
        }

        public static void Run()
        {
            int fixtures = 0;
            foreach (int period in new[] { 2, 5 })
            foreach (double brake in new[] { .45, 5.5, 18, 65 })
            foreach (double kt in new[] { .3, 1.25, 1.25 * 24 * .91, 3.5 * 15 * .9 })
            {
                Fixture(period, brake, kt);
                fixtures++;
            }
            Regulators();
            HighCurrent();
            Sensor();
            Faults();
            Controls();
            Storage();
            Console.WriteLine("PASS virtual H723: {0} bidirectional speed fixtures (2/5 ms, direct and geared), idle current, saturation, normalized PID, unload, first fault, STOP/ESTOP/clear and RAM/Flash", fixtures);
        }

        static void Fixture(int period, double brake, double kt)
        {
            var rig = new Rig(period);
            const double idle = .14;
            rig.Configure(new BoardV2Params { DynDecimals = 3 });
            rig.Board.ConfigureCalibrationFixture(kt, idle, brake);
            var rows = new List<Dictionary<string,object>>();
            int topMv = (int)Math.Min(8000, 10000 * kt / brake);
            foreach (int direction in new[] { 1, -1 })
            for (int i = 0; i <= 4; i++)
            {
                ushort mv = (ushort)(i * topMv / 4);
                rig.Debug(direction * 20, mv, 1000);
                var s = rig.Sample;
                Require(s.Stage == BoardStage.DebugOpen && s.SpeedMilliRpm == direction * 20000 && s.DacCommandMilliV == mv,
                    "steady signed speed " + kt + " Nm/A, brake " + brake);
                Require(Math.Abs(s.TorqueMilliNm - direction * mv * brake) <= 1, "brake generated torque");
                Require(Math.Abs(s.MotorCurrentMilliA - direction * (idle * 1000 + mv * brake / kt)) <= 1, "signed phase current");
                rows.Add(new Dictionary<string,object> { { "dir", direction > 0 ? "+" : "-" }, { "valid", true },
                    { "torqueNm", Math.Abs(s.TorqueMilliNm * .001) }, { "phaseA", Math.Abs(s.MotorCurrentMilliA * .001) } });
            }
            var fit = CalibrationFit.Estimate(rows, true, true);
            Require(fit.@virtual && fit.ktNmPerA.HasValue && Math.Abs(fit.ktNmPerA.Value / kt - 1) < .015 &&
                    Math.Abs(fit.forward.idleA - idle) < .002 && Math.Abs(fit.reverse.idleA - idle) < .002,
                "recover sensor gain and both idle currents from quantized data: " + kt + " Nm/A, brake " + brake);

            rig.Send(new BoardLiveCommand { BootId = rig.Board.BootId, Mode = BoardLiveMode.Idle }.Encode(0));
            rig.Configure(new BoardV2Params { DynDecimals = 3, Feedforward = new[] {
                new FeedforwardPoint(0, 0), new FeedforwardPoint((uint)Math.Round(brake * 10000), 10000) } });
            double target = Math.Round(topMv * brake * .0005, 3);
            foreach (int direction in new[] { 1, -1 })
            {
                double errors = 0;
                int samples = 0;
                uint? last = null;
                for (int ms = 0; ms < 2500; ms += 20)
                {
                    rig.Speed(20 * direction, target);
                    rig.Board.Advance(20);
                    var s = rig.Sample;
                    uint stamp = unchecked(s.TickMs - s.TorqueAgeMs);
                    if (ms < 1000 || stamp == last) continue;
                    last = stamp;
                    Require(s.Stage == BoardStage.LiveTrack && s.SpeedMilliRpm == 20000 * direction, "steady closed-loop speed");
                    errors += Math.Abs(s.TorqueMilliNm * .001 * direction - target);
                    samples++;
                }
                Require(samples >= 10 && errors / samples <= Math.Max(.05, target * .04),
                    "closed-loop tracking error " + errors / samples + " Nm at " + target + " Nm, " + kt + " Nm/A, " + brake + " Nm/V");
            }
            rig.Send(new BoardLiveCommand { BootId = rig.Board.BootId, Mode = BoardLiveMode.Idle }.Encode(0));
            rig.Board.ConfigureCalibrationFixture(.3, idle, 65);
            rig.Debug(-20, 8000, 1000);
            Require(rig.Sample.SpeedMilliRpm == 0 && rig.Sample.MotorCurrentMilliA == -12000 &&
                    rig.Sample.TorqueMilliNm == -3558, "insufficient current must drop speed instead of reporting 520 Nm");
            rig.Debug(-20, 0, 1000);
            Require(rig.Sample.SpeedMilliRpm == -20000 && rig.Sample.MotorCurrentMilliA == -140 &&
                    rig.Sample.TorqueMilliNm == 0, "unload recovers speed and idle current");
        }

        static BoardV2Params Linear(uint kp)
        {
            return new BoardV2Params { DacSlewMilliVPerS = 0, KpX100 = kp, KiX100 = 0, KdX100 = 0,
                Feedforward = new[] { new FeedforwardPoint(0, 0), new FeedforwardPoint(20000, 2000) } };
        }

        static void HighCurrent()
        {
            var rig = new Rig();
            rig.Configure(new BoardV2Params { MotorLimitMilliA = 150000 });
            ushort seq = 0;
            foreach (double amps in new[] { 120.0, -120.0 })
            {
                rig.Send(new H723Setpoint { Mode = H723Mode.Current, CurrentA = amps }.Encode(++seq, rig.Board.BootId, 17));
                rig.Board.Advance(20);
                Require(rig.Sample.MotorCurrentMilliA == amps * 1000, "current mode does not inherit the MIT range");
            }
            rig.Expect(new H723Setpoint { Mode = H723Mode.Current, CurrentA = 151 }.Encode(++seq, rig.Board.BootId, 17),
                BoardStatus.UnsafePlan);
            Require(rig.Board.Stage == BoardStage.Complete, "configured board limit remains in force");
        }

        static void Sensor()
        {
            var rig = new Rig();
            rig.Board.ConfigureCalibrationFixture(2, .1, 1.2348);
            var expected = new[] { 1000, 1200, 1230, 1235, 1234, 1234, 1234 };
            for (byte decimals = 0; decimals < expected.Length; decimals++)
            {
                rig.Configure(new BoardV2Params { DynDecimals = decimals, DynSign = -1 });
                rig.Debug(20, 1000, 1000);
                Require(rig.Sample.TorqueMilliNm == -expected[decimals], "DYN-200 sign and resolution " + decimals);
            }
            var zero = new BoardFrame(100, BoardMessage.ZeroTorque, BitConverter.GetBytes(rig.Board.BootId));
            rig.Expect(zero, BoardStatus.Ok);
            rig.Board.Advance(40);
            Require(rig.Sample.TorqueMilliNm == 0 && rig.Read().DynZeroMilliNm == 1234, "zero uses raw value before sign correction");
            rig.Debug(20, 0, 1000);
            rig.Expect(zero, BoardStatus.Ok);
            rig.Board.Advance(40);
            Require(rig.Sample.TorqueMilliNm == 1234, "repeated sequenced zero keeps its original snapshot");
        }

        static void Regulators()
        {
            // bench.c regulate_v2: 100 mV/Nm slope, 2 Nm error -> +90 mV when Kp is enabled.
            foreach (uint kp in new uint[] { 0, 10000, 20000 })
            {
                var rig = new Rig();
                rig.Configure(Linear(kp));
                rig.Board.InjectedTorqueMilliNm = 8000;
                rig.Board.InjectedSpeedMilliRpm = 20000;
                rig.Board.Advance(20);
                rig.Speed(20, 10);
                rig.Board.Advance(40);
                Require(rig.Sample.DacCommandMilliV == (kp > 0 ? 1090 : 1000), "normalized proportional gain " + kp);
            }
            foreach (int sign in new[] { 1, -1 })
            {
                var rig = new Rig();
                rig.Configure(Linear(10000));
                rig.Board.InjectedTorqueMilliNm = sign * 12000;
                rig.Board.InjectedSpeedMilliRpm = sign * 20000;
                rig.Board.Advance(20);
                rig.Speed(20*sign,12);
                rig.Board.Advance(40);
                Require(rig.Sample.DacCommandMilliV==1200,"establish held voltage");
                rig.Board.InjectedSpeedMilliRpm = sign * 1000;
                rig.Board.InjectedTorqueMilliNm = sign * 8000;
                rig.Board.Advance(20);
                rig.Speed(sign, 15);
                rig.Board.Advance(40);
                Require(rig.Sample.DacCommandMilliV == 1200, "low slip must not increase output");
                rig.Board.InjectedTorqueMilliNm = sign * 19740;
                rig.Board.Advance(40);
                Require(rig.Sample.DacCommandMilliV < 1200, "low-slip unloading compensation " + sign);
            }
        }

        static void Faults()
        {
            var cases = new[] { BoardFault.Power, BoardFault.TorqueStale, BoardFault.MotorStale, BoardFault.Overload,
                BoardFault.Overtemperature, BoardFault.DacMismatch, BoardFault.None };
            for (int i = 0; i < cases.Length; i++)
            {
                var rig = new Rig();
                var p = Linear(10000);
                p.ProtectMask = BoardProtectionMask.BusPower | BoardProtectionMask.TorqueStale | BoardProtectionMask.MotorStale |
                    BoardProtectionMask.Overload | BoardProtectionMask.Overtemp | BoardProtectionMask.DacMismatch;
                p.TripMilliNm = 10000;
                p.NtcTripCentiC = 8000;
                rig.Configure(p);
                rig.Board.PowerOk = i > 0;
                rig.Board.TorqueFeedbackEnabled = i > 1;
                rig.Board.MotorFeedbackEnabled = i > 2;
                rig.Board.InjectedTorqueMilliNm = i <= 3 ? 10000 : 0;
                rig.Board.Overtemperature = i <= 4;
                rig.Board.DacMismatch = i <= 5;
                rig.Speed(20, 10);
                rig.Board.Advance(20);
                Require(rig.Sample.Fault == cases[i], "first fault " + cases[i]);
                if (cases[i] != BoardFault.None)
                    Require(rig.Sample.Stage == BoardStage.FaultLatched && rig.Sample.DacCommandMilliV == 0 &&
                            rig.Sample.MotorCurrentMilliA == 0, "same-cycle zero for " + cases[i]);
            }
            var stale = new Rig();
            var settings = Linear(10000);
            settings.ProtectMask = BoardProtectionMask.TorqueStale;
            settings.TorqueMaxAgeMs = 100;
            stale.Configure(settings);
            stale.Speed(20, 10);
            stale.Board.Advance(5);
            stale.Board.TorqueFeedbackEnabled = false;
            stale.Board.Advance(100);
            Require(stale.Board.Fault == BoardFault.None, "torque age equal to limit");
            stale.Board.Advance(5);
            Require(stale.Sample.Fault == BoardFault.TorqueStale && stale.Sample.DacCommandMilliV == 0, "torque expired");
        }

        static void Controls()
        {
            foreach (bool debug in new[] { true, false })
            {
                var rig = new Rig();
                rig.Configure(Linear(10000));
                rig.Control(BoardAction.Stop, 0, BoardStatus.WrongState);
                rig.Control(BoardAction.ClearFault, 0, BoardStatus.WrongState);
                if (debug) rig.Debug(20, 1000, 100);
                else { rig.Speed(20, 10); rig.Board.Advance(100); }
                rig.Control(BoardAction.ClearFault, 0, BoardStatus.WrongState);
                rig.Control(BoardAction.Stop, 1, BoardStatus.WrongReference);
                Require(rig.Board.RunId == 17 && rig.Board.SpeedCommandMilliRpm == 20000, "invalid control cannot interrupt drive");
                rig.Control(BoardAction.Stop, 17, BoardStatus.Ok);
                Require(rig.Sample.Stage == BoardStage.Complete && rig.Sample.DacCommandMilliV == 0, "STOP completes with zero output");
                rig.Control(BoardAction.EmergencyStop, 999, BoardStatus.Ok);
                rig.Control(BoardAction.ClearFault, 1, BoardStatus.WrongReference);
                Require(rig.Sample.Fault == BoardFault.EmergencyStop && rig.Board.Stage == BoardStage.FaultLatched, "fault preserved");
                rig.Control(BoardAction.ClearFault, 0, BoardStatus.Ok);
                rig.Board.Advance(100);
                Require(rig.Sample.Stage == BoardStage.Idle && rig.Board.RunId == 0 && rig.Sample.DacCommandMilliV == 0 &&
                        rig.Sample.MotorCurrentMilliA == 0, "no restart upon clear");
                rig.Speed(20, 10);
                rig.Board.Advance(40);
                rig.Control(BoardAction.EmergencyStop, 0, BoardStatus.Ok);
                Require(rig.Sample.Stage == BoardStage.FaultLatched && rig.Sample.DacCommandMilliV == 0, "active ESTOP");
            }
            var idle = new Rig();
            var cmd = new BoardControl { BootId = idle.Board.BootId, Action = BoardAction.EmergencyStop };
            idle.Expect(cmd.Encode(1), BoardStatus.Ok);
            idle.Expect(cmd.Encode(1), BoardStatus.Ok);
            cmd.Action = BoardAction.ClearFault;
            idle.Expect(cmd.Encode(1), BoardStatus.SequenceRejected);
            cmd.BootId++;
            idle.Expect(cmd.Encode(2), BoardStatus.WrongBoot);
            Require(idle.Board.Stage == BoardStage.FaultLatched, "sequence and boot checks precede CLEAR");
        }

        static void Storage()
        {
            var rig = new Rig();
            rig.Configure(Linear(10000), true);
            var ram = Linear(20000);
            ram.Feedforward = new FeedforwardPoint[0];
            rig.Configure(ram);
            Require(rig.Read().Feedforward.Length == 0, "current table is the RAM version");
            rig.Board.Reboot(724);
            var saved = rig.Read();
            Require(saved.LoadedFromFlash && saved.Feedforward.Length == 2 && saved.KpX100 == 10000, "reboot restores Flash version");
        }
    }
}
