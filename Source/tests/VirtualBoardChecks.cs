using System;
using System.Collections.Generic;
using System.Linq;

namespace MotorWorkbench
{
    internal static class VirtualBoardChecks
    {
        private static void Check(bool ok, string message) { BoardProtocolChecks.Check(ok, message); }

        private sealed class Rig
        {
            public readonly VirtualBoard Board = new VirtualBoard(10);
            public readonly List<BoardFrame> Received = new List<BoardFrame>();
            public BoardConfig Config = new BoardConfig { BootId = 10, SensorRangeMilliNm = 50000,
                CoupledMaxMilliNm = 30000, TripMilliNm = 40000, MotorMaxAgeMs = 50, TorqueMaxAgeMs = 160, HoldTrigger = 1 };
            public BoardStepPlan Plan = new BoardStepPlan { BootId = 10, PlanId = 7, SpeedMilliRpm = 30000,
                CurrentLimitMilliA = 2200, TorqueMilliNm = 16500, RampMilliNmPerSecond = 60000, SpeedToleranceMilliRpm = 1000,
                TorqueToleranceMilliNm = 500, StableMs = 50, HoldMs = 250, AcquireTimeoutMs = 2000,
                UnloadToleranceMilliNm = 125, UnloadTimeoutMs = 500, StopTimeoutMs = 500 };
            private ushort heartbeat;
            private int elapsed;

            public Rig()
            {
                var reader = new BoardFrameReader();
                Board.Transmitted += bytes => reader.Feed(bytes, 0, bytes.Length, Received.Add);
                Board.Advance(5);
            }

            public BoardReply Send(BoardFrame frame)
            {
                Board.Receive(BoardProtocol.Encode(frame));
                var reply = Received.Last();
                Check(reply.Sequence == frame.Sequence, "reply sequence");
                return BoardReply.Decode(reply);
            }

            public BoardFrame Command(ushort seq, BoardAction action, uint reference)
            {
                return new BoardControl { BootId = Board.BootId, Action = action, Reference = reference }.Encode(seq);
            }

            public void Start()
            {
                Check(Send(Config.Encode(65534)).Status == BoardStatus.Ok, "set config");
                Check(Send(Plan.Encode(65535)).Status == BoardStatus.Ok, "set plan");
                Check(Send(Command(0, BoardAction.Start, Plan.PlanId)).Status == BoardStatus.Ok, "start");
            }

            public void Advance(int ms, bool pulse = true)
            {
                for (int t = 0; t < ms; t += 5)
                {
                    if (pulse && elapsed % BoardProtocol.HeartbeatMs == 0)
                    {
                        Board.Receive(BoardProtocol.Encode(new BoardHeartbeat { BootId = Board.BootId,
                            RunId = Board.RunId }.Encode(heartbeat++)));
                    }
                    Board.Advance(5);
                    elapsed += 5;
                }
            }

            public void WaitFor(BoardStage stage)
            {
                for (int i = 0; i < 600 && Board.Stage != stage; i++)
                {
                    Check(Board.Stage != BoardStage.FaultLatched, "unexpected fault " + Board.Fault);
                    Advance(5);
                }
                Check(Board.Stage == stage, "expected stage " + stage);
            }
        }

        public static void Run()
        {
            NormalCycle();
            ReacquireHold();
            BadConfig();
            LostHeartbeat();
            StaleTorque();
            OverloadAndAbort();
            Reboot();
            Console.WriteLine("PASS: virtual board dual-stable timing, unload, sequence deduplication, watchdog, stale feedback, fault latch and reboot");
        }

        private static void NormalCycle()
        {
            var rig = new Rig();
            rig.Start();
            var board = rig.Board;
            uint run = board.RunId;
            rig.WaitFor(BoardStage.Stabilizing);
            Check(board.PwmPermille == 0 && board.SpeedCommandMilliRpm == 30000, "load remains off until stable speed");
            rig.WaitFor(BoardStage.Loading);
            rig.Advance(25);
            Check(board.Stage == BoardStage.Loading && board.PwmPermille > 0 && board.PwmPermille < 550, "ramp before hold");
            Check(rig.Send(rig.Command(0, BoardAction.Start, rig.Plan.PlanId)).RunId == run &&
                board.Stage == BoardStage.Loading, "exact retry cannot restart loading");
            Check(rig.Send(rig.Command(0, BoardAction.Stop, run)).Status == BoardStatus.SequenceRejected &&
                rig.Send(rig.Plan.Encode(65535)).Status == BoardStatus.SequenceRejected, "changed or older sequence is rejected");
            rig.WaitFor(BoardStage.Holding);
            rig.Advance(245);
            Check(board.Stage == BoardStage.Holding, "full hold starts at dual stability");
            rig.Advance(5);
            Check(board.Stage == BoardStage.Unloading && board.PwmPermille == 0 && board.SpeedCommandMilliRpm != 0,
                "normal unload precedes motor stop");
            rig.WaitFor(BoardStage.Stopping);
            Check(board.CurrentLimitMilliA == 0, "after torque release, request zero current");
            rig.WaitFor(BoardStage.Complete);
        }

        private static void ReacquireHold()
        {
            var rig = new Rig();
            rig.Start();
            rig.WaitFor(BoardStage.Holding);
            rig.Board.InjectedTorqueMilliNm = 2000;
            rig.Advance(40);
            Check(rig.Board.Stage == BoardStage.Loading, "lost torque band resets hold");
            rig.Board.InjectedTorqueMilliNm = null;
            rig.WaitFor(BoardStage.Holding);
            rig.Advance(245);
            Check(rig.Board.Stage == BoardStage.Holding, "hold restarts from dual stability");
        }

        private static void BadConfig()
        {
            var rig = new Rig();
            var config = rig.Config;
            config.TripMilliNm = config.SensorRangeMilliNm + 1;
            Check(rig.Send(config.Encode(1)).Status == BoardStatus.UnsafeConfig, "range is a hard limit");
            Check(rig.Send(rig.Config.Encode(2)).Status == BoardStatus.Ok, "valid independent caps");
            var plan = rig.Plan;
            plan.TorqueMilliNm = config.CoupledMaxMilliNm + 1;
            Check(rig.Send(plan.Encode(3)).Status == BoardStatus.UnsafePlan, "plan cannot exceed configured ceiling");
        }

        private static void LostHeartbeat()
        {
            var rig = new Rig();
            rig.Start();
            var board = rig.Board;
            // A duplicate valid heartbeat cannot renew the lease.
            var heartbeat = BoardProtocol.Encode(new BoardHeartbeat { BootId = board.BootId, RunId = board.RunId }.Encode(41));
            board.Receive(heartbeat);
            rig.Advance(400, false);
            board.Receive(heartbeat);
            board.SetConnected(false);
            rig.Advance(195, false);
            Check(board.Stage != BoardStage.FaultLatched, "watchdog does not trip early");
            rig.Advance(5, false);
            CheckStopped(board, BoardFault.HeartbeatLost);
            board.SetConnected(true);
            Check(rig.Send(rig.Command(1, BoardAction.Start, rig.Plan.PlanId)).Status == BoardStatus.WrongState,
                "reconnect cannot start a latched run");
            rig.Advance(500);
            Check(rig.Send(rig.Command(2, BoardAction.ClearFault, 0)).Status == BoardStatus.Ok &&
                board.Stage == BoardStage.Idle, "explicit clear once stopped");
            Check(rig.Send(rig.Command(3, BoardAction.Start, rig.Plan.PlanId)).Status == BoardStatus.WrongReference,
                "fault clear requires fresh plan");
        }

        private static void StaleTorque()
        {
            var rig = new Rig();
            rig.Start();
            rig.WaitFor(BoardStage.Loading);
            rig.Advance(100);
            rig.Board.TorqueFeedbackEnabled = false;
            rig.Advance(170);
            CheckStopped(rig.Board, BoardFault.TorqueStale);
            var alarm = BoardTelemetry.Decode(rig.Received.Last(f => f.Message == BoardMessage.EventAlarm)).Samples[0];
            Check(alarm.TorqueAgeMs > rig.Config.TorqueMaxAgeMs && alarm.MotorAgeMs == 0, "stale feedback age remains visible");
            Check(rig.Send(rig.Command(1, BoardAction.ClearFault, 0)).Status == BoardStatus.InterlockActive,
                "clear denied while fault condition persists");
        }

        private static void OverloadAndAbort()
        {
            var rig = new Rig();
            rig.Board.TorqueSamplePeriodMs = 5;
            rig.Start();
            rig.WaitFor(BoardStage.Loading);
            rig.Advance(100);
            rig.Board.InjectedTorqueMilliNm = -40000;
            rig.Advance(5);
            CheckStopped(rig.Board, BoardFault.Overload);

            rig = new Rig();
            rig.Start();
            rig.WaitFor(BoardStage.Holding);
            Check(rig.Send(rig.Command(1, BoardAction.Stop, rig.Board.RunId)).Status == BoardStatus.Ok &&
                rig.Board.Stage == BoardStage.Unloading && rig.Board.SpeedCommandMilliRpm != 0, "manual graceful stop");
            rig.Board.InjectedTorqueMilliNm = 16500;
            rig.Advance(500);
            CheckStopped(rig.Board, BoardFault.UnloadTimeout);

            rig = new Rig();
            rig.Start();
            rig.WaitFor(BoardStage.Holding);
            Check(rig.Send(rig.Command(1, BoardAction.EmergencyStop, rig.Board.RunId)).Status == BoardStatus.Ok, "explicit ESTOP");
            CheckStopped(rig.Board, BoardFault.EmergencyStop);
        }

        private static void Reboot()
        {
            var rig = new Rig();
            rig.Start();
            rig.WaitFor(BoardStage.Loading);
            var oldCommand = rig.Command(1, BoardAction.Start, rig.Plan.PlanId);
            rig.Board.Reboot(11);
            var reply = rig.Send(oldCommand);
            Check(reply.BootId == 11 && reply.Status == BoardStatus.WrongBoot && rig.Board.CurrentLimitMilliA == 0 &&
                rig.Board.PwmPermille == 0 && rig.Board.RunId == 0, "reboot clears outputs and rejects old commands");
            rig.Board.Receive(BoardProtocol.Encode(BoardCaps.Request(27)));
            var caps = BoardCaps.Decode(rig.Received.Last());
            Check(!caps.HasControlSequence && caps.BootId == 11, "caps identify cold boot");
        }

        private static void CheckStopped(VirtualBoard board, BoardFault fault)
        {
            Check(board.Stage == BoardStage.FaultLatched && board.Fault == fault && board.PwmPermille == 0 &&
                board.SpeedCommandMilliRpm == 0 && board.CurrentLimitMilliA == 0, "fault must zero both commands in one cycle: " + fault);
        }
    }
}
