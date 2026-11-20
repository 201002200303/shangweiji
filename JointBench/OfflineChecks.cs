using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MotorWorkbench;

namespace JointBench
{
    internal static class OfflineChecks
    {
        public static TrialRecord Continuous()
        {
            return Execute(TrialPlan.AcceptanceCurve(), new SimulatedBench(true), CancellationToken.None);
        }

        private static TrialRecord Execute(TrialPlan plan, SimulatedBench board, CancellationToken stop)
        {
            using (board)
            {
                var profile = ApprovalProfile.Simulation();
                var record = new TrialRecord(plan, profile, true, board.Firmware);
                TrialRunner.Run(board, record, profile, stop);
                return record;
            }
        }

        private static void Require(bool condition, string failure)
        {
            if (!condition) throw new InvalidOperationException(failure);
        }

        private static void CheckLiveCalibration()
        {
            using (var link = new CalibrationLink(includeBriefSpeedDip: true))
            using (var board = new SerialBench(link))
            {
                WaitForCalibrationTelemetry(board);
                ushort bias;
                var table = WaveQueueRunner.RunAutoCalibration(board, 30, 1, 1500, 3, 2.0, null,
                    CancellationToken.None, out bias);
                Require(link.ActiveFrames > 512, "Calibration fixture did not exceed the board telemetry queue capacity.");
                Require(link.ZeroOutputSpinFrames > 0 && link.FirstLoadAfterStableSpeed,
                    "Calibration applied load before the unloaded motor reached its measured target speed.");
                Require(link.BriefSpeedDipFrames > 0, "Calibration fixture did not emit out-of-band samples in the measurement window.");
                Require(board.Failure == null && link.ActiveMode == BoardLiveMode.Idle, "Calibration did not leave the session usable and idle.");
                Require(table.Select(point => point.MilliV).SequenceEqual(new ushort[] { 500, 1000, 1500 }) &&
                    table.Select(point => point.TorqueMilliNm).SequenceEqual(new uint[] { 1517, 3017, 4517 }),
                    "Each calibration point must come from its own measured DYN-200 samples.");
            }

            using (var link = new CalibrationLink(1000))
            using (var board = new SerialBench(link))
            {
                WaitForCalibrationTelemetry(board);
                ushort bias;
                int completedPoints = 0;
                IOException error = null;
                try
                {
                    WaveQueueRunner.RunAutoCalibration(board, 30, 1, 1500, 3, 1.0, (label, millivolts, torque) => completedPoints++,
                        CancellationToken.None, out bias);
                }
                catch (IOException failure) { error = failure; }
                Require(error != null && error.Message.Contains("DYN-200") && completedPoints == 1 &&
                    link.ActiveMode == BoardLiveMode.Idle, "Stale DYN-200 feedback did not stop calibration without a fallback point.");
            }

            CheckCalibrationSpeedLoss(24000);
            CheckCalibrationSpeedLoss(0);
        }

        private static void CheckCalibrationSpeedLoss(int underLoadMilliRpm)
        {
            using (var link = new CalibrationLink(speedLossFromMilliV: 1000, underLoadMilliRpm: underLoadMilliRpm))
            using (var board = new SerialBench(link))
            {
                WaitForCalibrationTelemetry(board);
                ushort bias;
                int completedPoints = 0;
                FeedforwardPoint[] table = null;
                IOException error = null;
                try
                {
                    table = WaveQueueRunner.RunAutoCalibration(board, 30, 1, 1500, 3, 2.0,
                        (label, millivolts, torque) => completedPoints++, CancellationToken.None, out bias);
                }
                catch (IOException failure) { error = failure; }
                Require(error != null && error.Message.Contains("转速") && table == null && completedPoints == 1 &&
                    link.ActiveMode == BoardLiveMode.Idle && link.OutputMilliV == 0 && link.MaxCommandedMilliV == 1000,
                    "Sustained speed loss must discard the whole calibration, stop, and zero OUT1 before the next point.");
            }
        }

        private static void CheckManualTelemetry()
        {
            using (var link = new CalibrationLink())
            using (var board = new SerialBench(link))
            {
                WaitForCalibrationTelemetry(board);
                try
                {
                    board.SendLiveCommand(new BoardLiveCommand { RunId = 88, Mode = BoardLiveMode.Debug, DirectDacMilliV = 500 }, false);
                    Require(SpinWait.SpinUntil(() => link.ActiveFrames >= 600 || board.Failure != null, 10000),
                        "Manual debug fixture did not exceed the board telemetry queue capacity.");
                    var latest = board.Latest;
                    Require(board.Failure == null && latest.HasValue && latest.Value.Stage == BoardStage.DebugOpen &&
                        latest.Value.TorqueMilliNm == 1517, "Manual debug did not preserve the latest sample without filling the queue.");
                }
                finally { board.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
            }
        }

        private static void WaitForCalibrationTelemetry(SerialBench board)
        {
            Require(SpinWait.SpinUntil(() => board.Latest.HasValue, 3000), "The virtual V1 board did not send idle telemetry.");
        }

        private static void CheckPositionCycle(string directory)
        {
            using (var link = new PositionLink())
            using (var board = new SerialBench(link))
            using (var stop = new CancellationTokenSource(6000))
            {
                WaitForCalibrationTelemetry(board);
                Require(board.SupportsPosition &&
                    board.ReadAngle().AngleMilliDegrees == PositionLink.OriginMilliDegrees,
                    "Position features and signed idle angle must pass through the real USB session.");
                var result = PositionCycle.Run(board, 30000, 1000, 10000, stop.Token, _ => { });
                var commands = link.CommandedPositions;
                Require(commands.Length == 2 &&
                    commands[0].AngleMilliDegrees == PositionLink.OriginMilliDegrees + 360000 &&
                    commands[1].AngleMilliDegrees == PositionLink.OriginMilliDegrees &&
                    commands[0].RunId == commands[1].RunId &&
                    commands.All(command => command.SpeedLimitMilliRpm == 30000 &&
                        command.MotorLimitMilliA == 1000 && command.TargetTorqueMilliNm == 10000),
                    "The position trial must command one full revolution and return to its signed origin using finite limits.");
                Require(link.ReverseAfterSettled && link.IdleCommanded && result.LoadTracked &&
                    result.PeriodSeconds > 0 && result.Samples.Any(sample => sample.AngleMilliDegrees == 360000) &&
                    result.Samples.Last().AngleMilliDegrees == 0,
                    "The return leg requires a full measured turn, endpoint settling, and a verified return to the origin.");
                string reportPath = Path.Combine(directory, "position-cycle-simulated.html");
                PositionCycleReport.Export(reportPath, result, true);
                string report = File.ReadAllText(reportPath);
                Require(report.Contains("<h1>输出轴位置往返报告</h1>") &&
                    report.Contains("模拟") &&
                    report.Contains("src=\"data:image/png;base64,iVBORw0KGgo") &&
                    report.Contains("<td>360.000</td>") && report.Contains("<td>-10.000</td>"),
                    "The position report must contain its title, an embedded PNG, and raw angle and torque samples.");
            }

            using (var link = new PositionLink(staleAngle: true))
            using (var board = new SerialBench(link))
            using (var stop = new CancellationTokenSource(4000))
            {
                WaitForCalibrationTelemetry(board);
                IOException failure = null;
                try { PositionCycle.Run(board, 30000, 1000, 0, stop.Token, _ => { }); }
                catch (IOException error) { failure = error; }
                Require(failure != null && failure.Message.Contains("角度") &&
                    link.IdleCommanded && link.CommandedPositions.Length == 1,
                    "Stale angle feedback must abort the first leg, command idle, and prevent reversal.");
            }

            using (var link = new PositionLink())
            using (var board = new SerialBench(link))
            {
                WaitForCalibrationTelemetry(board);
                bool rejected = false;
                try { PositionCycle.Run(board, 30000, 1000, 20000, CancellationToken.None, _ => { }); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && link.CommandedPositions.Length == 0,
                    "Uncalibrated load must be rejected before any position command.");
            }

            using (var link = new PositionLink(suppressPositionAck: true))
            using (var board = new SerialBench(link))
            {
                var command = new BoardPositionCommand
                {
                    RunId = 31, AngleMilliDegrees = PositionLink.OriginMilliDegrees + 360000,
                    SpeedLimitMilliRpm = 30000, MotorLimitMilliA = 1000
                };
                bool canceled = false;
                try { board.SendPosition(command, new CancellationToken(true)); }
                catch (OperationCanceledException) { canceled = true; }
                Require(canceled && link.CommandedPositions.Length == 0,
                    "A canceled position request must produce no motion command.");
                Exception pendingError = null;
                var requester = new Thread(() =>
                {
                    try { board.SendPosition(command); }
                    catch (Exception error) { pendingError = error; }
                }) { IsBackground = true };
                requester.Start();
                Require(SpinWait.SpinUntil(() => link.CommandedPositions.Length > 0, 1000),
                    "The virtual board did not receive the position request.");
                board.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle });
                Require(requester.Join(1000) && pendingError is OperationCanceledException &&
                    link.IdleCommanded && link.CommandedPositions.Length == 1 && board.Failure == null,
                    "Stop must cancel a pending position request and prevent retries after idle.");
                bool restarted = true;
                try { board.SendPosition(command); }
                catch (OperationCanceledException) { restarted = false; }
                Require(!restarted && link.CommandedPositions.Length == 1,
                    "A late position setpoint from a stopped run must not restart the motor.");
            }
        }

        private sealed class PositionLink : IBoardStreamLink
        {
            public const int OriginMilliDegrees = -12345;
            private const uint BootId = 17;
            private readonly bool staleAngle, suppressPositionAck;
            private readonly object gate = new object();
            private readonly Queue<BoardFrame> replies = new Queue<BoardFrame>();
            private readonly List<BoardPositionCommand> commands = new List<BoardPositionCommand>();
            private int angleMilliDegrees = OriginMilliDegrees;
            private uint tick = 100, reachedAt;
            private ushort sequence;
            private BoardPositionCommand active;
            private bool disposed, moving, reversedAfterSettling, idleCommanded;

            public PositionLink(bool staleAngle = false, bool suppressPositionAck = false)
            {
                this.staleAngle = staleAngle;
                this.suppressPositionAck = suppressPositionAck;
            }
            public BoardPositionCommand[] CommandedPositions { get { lock (gate) return commands.ToArray(); } }
            public bool IdleCommanded { get { lock (gate) return idleCommanded; } }
            public bool ReverseAfterSettled { get { lock (gate) return reversedAfterSettling; } }

            public int Read(byte[] bytes)
            {
                Thread.Sleep(5);
                lock (gate)
                {
                    if (disposed) return 0;
                    BoardFrame frame = replies.Count == 0 ? Telemetry() : replies.Dequeue();
                    byte[] packet = BoardProtocol.Encode(frame);
                    Buffer.BlockCopy(packet, 0, bytes, 0, packet.Length);
                    return packet.Length;
                }
            }

            private BoardFrame Telemetry()
            {
                tick += 50;
                int speed = 0;
                if (moving && !staleAngle && angleMilliDegrees != active.AngleMilliDegrees)
                {
                    int remaining = active.AngleMilliDegrees - angleMilliDegrees;
                    angleMilliDegrees += Math.Sign(remaining) * Math.Min(9000, Math.Abs(remaining));
                    if (angleMilliDegrees == active.AngleMilliDegrees) reachedAt = tick;
                    else speed = Math.Sign(remaining) * (int)active.SpeedLimitMilliRpm;
                }
                return new BoardTelemetry
                {
                    BootId = BootId, RunId = moving ? active.RunId : 0u, IsPosition = moving,
                    Samples = new[] { new BoardSample
                    {
                        Stage = moving ? BoardStage.LiveTrack : BoardStage.Idle, TickMs = tick,
                        AngleAgeMs = moving && staleAngle ? BoardSample.UnknownAge : (ushort)1,
                        AngleMilliDegrees = angleMilliDegrees, SpeedMilliRpm = speed,
                        MotorAgeMs = 1, TorqueAgeMs = 1, DacAgeMs = 1, PowerAgeMs = 1, NtcAgeMs = 1,
                        TorqueMilliNm = moving ? (commands.Count == 2 ? -1 : 1) * (int)active.TargetTorqueMilliNm : 0,
                        MotorCurrentMilliA = moving && speed != 0 ? 500 : 0, BusMilliV = 48000,
                        DacCommandMilliV = speed != 0 && active.TargetTorqueMilliNm != 0 ? (ushort)500 : (ushort)0,
                        DacMeasuredMilliV = speed != 0 && active.TargetTorqueMilliNm != 0 ? (ushort)500 : (ushort)0
                    } }
                }.Encode(sequence++);
            }

            public void Write(byte[] bytes)
            {
                lock (gate)
                {
                    if (disposed) throw new IOException("Virtual board is disconnected.");
                    new BoardFrameReader().Feed(bytes, 0, bytes.Length, Receive);
                }
            }

            private void Receive(BoardFrame frame)
            {
                switch (frame.Message)
                {
                    case BoardMessage.GetCaps:
                        replies.Enqueue(new BoardCaps { BootId = BootId, Stage = BoardStage.Idle }.Encode(frame.Sequence));
                        break;
                    case BoardMessage.GetFeatures:
                        replies.Enqueue(new BoardFrame(frame.Sequence, BoardMessage.Features, BoardProtocol.Payload(w =>
                        {
                            w.Write(BootId); w.Write(12u); w.Write((byte)1); w.Write((byte)1);
                            w.Write((byte)2); w.Write((byte)1); w.Write((byte)0);
                        })));
                        break;
                    case BoardMessage.GetParams:
                        var parameters = new BoardV2Params
                        {
                            DacLimitMilliV = 1000, DacSlewMilliVPerS = 10000, TripMilliNm = 16000,
                            BusMinMilliV = 44000, BusMaxMilliV = 52000, BusMaxMilliA = 10000,
                            ProtectMask = BoardProtectionMask.Overload | BoardProtectionMask.BusPower,
                            Feedforward = new[] { new FeedforwardPoint(1000, 50), new FeedforwardPoint(15000, 750) }
                        };
                        replies.Enqueue(new BoardFrame(frame.Sequence, BoardMessage.Params,
                            parameters.Encode(frame.Sequence, BootId, false).Payload));
                        break;
                    case BoardMessage.GetAngle:
                        Require(frame.Payload.Length == 0, "The angle request must have an empty payload.");
                        replies.Enqueue(new BoardAngle
                        {
                            BootId = BootId, TickMs = tick, AgeMs = 1, AngleMilliDegrees = angleMilliDegrees
                        }.Encode(frame.Sequence));
                        break;
                    case BoardMessage.PositionCommand:
                        var command = BoardPositionCommand.Decode(frame);
                        Require(command.BootId == BootId && command.RunId != 0, "Position command identity is missing.");
                        if (commands.Count == 1)
                            reversedAfterSettling = reachedAt != 0 && tick - reachedAt >= 150 &&
                                angleMilliDegrees == OriginMilliDegrees + 360000;
                        commands.Add(command);
                        active = command;
                        moving = true;
                        reachedAt = 0;
                        // An asynchronous telemetry frame can reach the host before the command acknowledgement.
                        replies.Enqueue(Telemetry());
                        if (!suppressPositionAck)
                            replies.Enqueue(new BoardReply { BootId = BootId, RunId = command.RunId,
                                Request = BoardMessage.PositionCommand, Status = BoardStatus.Ok }.Encode(frame.Sequence));
                        break;
                    case BoardMessage.LiveCommand:
                        if (frame.Payload[8] != (byte)BoardLiveMode.Idle) throw new IOException("Unexpected virtual-board movement mode.");
                        moving = false;
                        idleCommanded = true;
                        break;
                    case BoardMessage.Heartbeat:
                        var heartbeat = BoardHeartbeat.Decode(frame);
                        Require(heartbeat.BootId == BootId && heartbeat.RunId == active.RunId,
                            "Position heartbeat must match the active run identity.");
                        break;
                    default:
                        throw new IOException("Unexpected virtual board command: " + frame.Message);
                }
            }

            public void Dispose() { lock (gate) disposed = true; }
        }

        private sealed class CalibrationLink : IBoardStreamLink
        {
            private const uint BootId = 7;
            private readonly object gate = new object();
            private readonly Queue<byte[]> replies = new Queue<byte[]>();
            private readonly ushort staleTorqueFromMilliV;
            private readonly ushort speedLossFromMilliV;
            private readonly int underLoadMilliRpm;
            private readonly bool includeBriefSpeedDip;
            private bool disposed;
            private bool firstLoadAfterStableSpeed;
            private uint tick, runId, spinStartedAt, firstStableSpinTick, loadStepStartedAt;
            private ushort sequence, outputMilliV, maxCommandedMilliV;
            private int activeFrames, zeroOutputSpinFrames, targetMilliRpm, measuredMilliRpm, briefSpeedDipFrames;
            private BoardLiveMode mode;

            public CalibrationLink(ushort staleTorqueFromMilliV = ushort.MaxValue,
                ushort speedLossFromMilliV = ushort.MaxValue, int underLoadMilliRpm = 0, bool includeBriefSpeedDip = false)
            {
                this.staleTorqueFromMilliV = staleTorqueFromMilliV;
                this.speedLossFromMilliV = speedLossFromMilliV;
                this.underLoadMilliRpm = underLoadMilliRpm;
                this.includeBriefSpeedDip = includeBriefSpeedDip;
            }

            public int ActiveFrames { get { lock (gate) return activeFrames; } }
            public int ZeroOutputSpinFrames { get { lock (gate) return zeroOutputSpinFrames; } }
            public bool FirstLoadAfterStableSpeed { get { lock (gate) return firstLoadAfterStableSpeed; } }
            public int BriefSpeedDipFrames { get { lock (gate) return briefSpeedDipFrames; } }
            public BoardLiveMode ActiveMode { get { lock (gate) return mode; } }
            public ushort OutputMilliV { get { lock (gate) return outputMilliV; } }
            public ushort MaxCommandedMilliV { get { lock (gate) return maxCommandedMilliV; } }

            public int Read(byte[] bytes)
            {
                Thread.Sleep(12);
                lock (gate)
                {
                    if (disposed) return 0;
                    if (replies.Count > 0) return CopyTo(replies.Dequeue(), bytes, 0);

                    // Emit several wire frames per read to exercise queue pressure without a long wall-clock sweep.
                    int count = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        tick += 5;
                        bool active = mode == BoardLiveMode.Debug;
                        uint loadElapsed = tick - loadStepStartedAt;
                        bool briefSpeedDip = active && includeBriefSpeedDip && outputMilliV == 500 &&
                            loadElapsed >= 1150 && loadElapsed < 1250;
                        measuredMilliRpm = 0;
                        if (active && tick - spinStartedAt >= 200)
                            measuredMilliRpm = briefSpeedDip ? 24000 :
                                outputMilliV >= speedLossFromMilliV ? underLoadMilliRpm : targetMilliRpm;
                        if (briefSpeedDip) briefSpeedDipFrames++;
                        if (active && targetMilliRpm != 0 && outputMilliV == 0)
                        {
                            zeroOutputSpinFrames++;
                            if (firstStableSpinTick == 0 && measuredMilliRpm == targetMilliRpm)
                                firstStableSpinTick = tick;
                        }
                        var telemetry = new BoardTelemetry
                        {
                            BootId = BootId,
                            RunId = runId,
                            Samples = new[] { new BoardSample
                            {
                                TickMs = tick,
                                Stage = active ? BoardStage.DebugOpen : BoardStage.Idle,
                                SpeedMilliRpm = measuredMilliRpm,
                                MotorAgeMs = 1,
                                TorqueAgeMs = active && outputMilliV >= staleTorqueFromMilliV ? BoardSample.UnknownAge : (ushort)1,
                                TorqueMilliNm = briefSpeedDip ? 50000 : active ? 3 * outputMilliV + 17 : 0,
                                DacCommandMilliV = outputMilliV,
                                DacMeasuredMilliV = outputMilliV
                            } }
                        };
                        count += CopyTo(BoardProtocol.Encode(telemetry.Encode(sequence++)), bytes, count);
                        if (active) activeFrames++;
                    }
                    return count;
                }
            }

            private static int CopyTo(byte[] frame, byte[] destination, int offset)
            {
                Buffer.BlockCopy(frame, 0, destination, offset, frame.Length);
                return frame.Length;
            }

            public void Write(byte[] bytes)
            {
                lock (gate)
                {
                    if (disposed) throw new IOException("Virtual board is disconnected.");
                    new BoardFrameReader().Feed(bytes, 0, bytes.Length, Receive);
                }
            }

            private void Receive(BoardFrame frame)
            {
                switch (frame.Message)
                {
                    case BoardMessage.GetCaps:
                        Reply(new BoardCaps { BootId = BootId, Stage = BoardStage.Idle }.Encode(frame.Sequence));
                        break;
                    case BoardMessage.GetFeatures:
                        Reply(new BoardFrame(frame.Sequence, BoardMessage.Features, BoardProtocol.Payload(w =>
                        {
                            w.Write(BootId);
                            w.Write(4u); // Live streaming
                            w.Write((byte)1); // V1
                            w.Write((byte)0);
                            w.Write((byte)2); // Firmware version
                            w.Write((byte)0);
                            w.Write((byte)0);
                        })));
                        break;
                    case BoardMessage.GetParams:
                        var encoded = new BoardV2Params().Encode(frame.Sequence, BootId, false);
                        Reply(new BoardFrame(frame.Sequence, BoardMessage.Params, encoded.Payload));
                        break;
                    case BoardMessage.LiveCommand:
                        BoardProtocol.Read(frame, BoardMessage.LiveCommand, 24, r =>
                        {
                            if (r.ReadUInt32() != BootId) throw new IOException("Unexpected boot identity in the live command.");
                            uint nextRun = r.ReadUInt32();
                            var nextMode = (BoardLiveMode)r.ReadByte();
                            int nextSpeed = r.ReadInt32();
                            r.ReadUInt32();
                            r.ReadUInt32();
                            ushort nextOutput = r.ReadUInt16();
                            if (nextMode == BoardLiveMode.Debug && (mode != nextMode || nextRun != runId))
                                spinStartedAt = tick;
                            if (nextOutput > 0 && maxCommandedMilliV == 0)
                                firstLoadAfterStableSpeed = measuredMilliRpm == nextSpeed && firstStableSpinTick != 0 &&
                                    tick - firstStableSpinTick >= 300;
                            if (nextOutput != outputMilliV) loadStepStartedAt = tick;
                            maxCommandedMilliV = Math.Max(maxCommandedMilliV, nextOutput);
                            runId = nextRun;
                            mode = nextMode;
                            targetMilliRpm = nextSpeed;
                            outputMilliV = nextOutput;
                            return r.ReadByte();
                        });
                        break;
                    case BoardMessage.Heartbeat:
                        break;
                    default:
                        throw new IOException("Unexpected virtual board command: " + frame.Message);
                }
            }

            private void Reply(BoardFrame frame) { replies.Enqueue(BoardProtocol.Encode(frame)); }
            public void Dispose() { lock (gate) disposed = true; }
        }

        public static void Run(string directory)
        {
            Directory.CreateDirectory(directory);
            CheckLiveCalibration();
            CheckManualTelemetry();
            CheckPositionCycle(directory);
            TrialRecord continuous = Continuous();
            var curve = continuous.Read().Where(p => p.CurveMs.HasValue).ToArray();
            Require(continuous.Result == "completed" && curve.Length == 411 &&
                curve.First().CurveMs == 0 && curve.Last().CurveMs == 41000, "Continuous curve span/finish");
            double[] endpoints = { 5, 5, 10, 10, 15, 15, 10, 10 };
            uint[] times = { 0, 10000, 12000, 17000, 19000, 29000, 31000, 41000 };
            for (int i = 0; i < times.Length; i++)
            {
                var sample = curve.Single(p => p.CurveMs == times[i]);
                Require(sample.TargetNm == endpoints[i] && sample.TargetRpm == 30, "Incorrect curve endpoint at " + times[i]);
            }

            for (int i = 1; i < curve.Length; i++)
            {
                Require(curve[i].TimeMs - curve[i - 1].TimeMs == 100, "Unexpected gap between curve segments");
                double increment = Math.Abs(curve[i].TargetNm.Value - curve[i - 1].TargetNm.Value);
                Require(increment <= 0.2501, "Discontinuous ramp or hold transition");
            }

            TrialRecord endurance = Execute(TrialPlan.Endurance(2), new SimulatedBench(true), CancellationToken.None);
            Require(endurance.Result == "completed", "Endurance did not complete");
            for (int i = 1; i <= 2; i++)
            {
                var round = endurance.Read().Where(p => p.Round == i).ToArray();
                var firstHold = round.First(p => p.Stage == "Holding");
                var unload = round.First(p => p.Stage == "Unloading");
                var complete = round.Single(p => p.Stage == "Complete");
                var idle = round.Where(p => p.Stage == "Dwell").ToArray();
                Require(firstHold.TargetNm == 16.5 && firstHold.TargetRpm == 30, "Incorrect endurance targets");
                Require(unload.TimeMs - firstHold.TimeMs == 30000, "Endurance hold is not 30 seconds");
                Require(idle.Length == 300 && idle.Last().TimeMs - complete.TimeMs == 30000 &&
                    idle.All(p => p.TargetNm == 0 && p.TargetRpm == 0 && p.OutCommandV == 0), "Endurance zero-output dwell");
            }

            TrialRecord reset = Execute(TrialPlan.Endurance(1), new SimulatedBench(true) { ForceToleranceReset = true }, CancellationToken.None);
            var afterDrift = reset.Read().Last(p => p.Stage == "Loading");
            Require(reset.Result == "completed" && reset.Read().First(p => p.Stage == "Unloading").TimeMs -
                reset.Read().First(p => p.Stage == "Holding" && p.TimeMs > afterDrift.TimeMs).TimeMs == 30000, "Hold timer did not restart after tolerance loss");

            TrialRecord disconnected = Execute(TrialPlan.Endurance(2), new SimulatedBench(true) { DisconnectInDwell = true }, CancellationToken.None);
            Require(disconnected.Result.StartsWith("aborted") && disconnected.Read().All(p => p.Round <= 1), "Disconnect entered the next round");

            TrialRecord stopped;
            using (var token = new CancellationTokenSource())
            {
                var board = new SimulatedBench(true);
                board.AfterPoint = (round, phase, phaseMs) =>
                {
                    if (round == 1 && phase == "Dwell" && phaseMs >= 1000) token.Cancel();
                };
                stopped = Execute(TrialPlan.Endurance(2), board, token.Token);
            }
            Require(stopped.Result == "stopped_confirmed" && stopped.Read().All(p => p.Round <= 1), "Stop entered the next round");

            TrialCsv.Export(Path.Combine(directory, "continuous.csv"), continuous);
            TrialCsv.Export(Path.Combine(directory, "endurance.csv"), endurance);
            TrialCsv.Export(Path.Combine(directory, "endurance-stop.csv"), stopped);
            using (var chart = new TrialChart())
            {
                chart.Observe(continuous);
                string full = Path.Combine(directory, "continuous.png"), zoom = Path.Combine(directory, "continuous-zoom.png");
                chart.Export(full);
                chart.ShowRange(9, 13);
                chart.Export(zoom);
                Require(!File.ReadAllBytes(full).SequenceEqual(File.ReadAllBytes(zoom)), "PNG ignored current viewport");
                chart.Observe(endurance);
                chart.ShowRound(1);
                chart.Export(Path.Combine(directory, "endurance.png"));
                using (var bitmap = new Bitmap(full))
                    Require(bitmap.Width == 2600 && bitmap.Height == 1452, "Incorrect PNG export size");
            }
            File.WriteAllText(Path.Combine(directory, "self-test.txt"),
                "PASS: curve endpoints, timing and continuity; two endurance rounds, tolerance reset; " +
                "dwell stop/disconnect; CSV/PNG and zoom." + Environment.NewLine +
                "PASS: live calibration holds zero output until speed is stable, drains more than 512 telemetry frames, " +
                "uses measured torque, and discards the sweep on speed droop, stall or stale DYN-200; " +
                "manual debug retains latest telemetry without queue backpressure. Virtual board only." + Environment.NewLine +
                "PASS: position cycle tracks two measured endpoints, exports a plotted report, rejects stale angle or uncalibrated load, and cancels pending motion on stop." +
                " Virtual board only." +
                Environment.NewLine, new UTF8Encoding(false));
        }
    }
}
