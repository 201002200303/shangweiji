using System;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    // Deterministic, manually clocked stand-in for the board. No PC runtime calls this to advance a real run.
    internal sealed partial class VirtualBoard
    {
        private readonly BoardFrameReader reader = new BoardFrameReader();
        private BoardConfig? config;
        private BoardStepPlan? plan;
        private BoardFrame lastControl;
        private BoardFrame lastReply;
        private ushort? heartbeatSequence;
        private ushort publishSequence;
        private ulong now, phaseAt, acquireAt, lastHeartbeat, motorAt, torqueAt, lastByteAt;
        private ulong? stableAt;
        private uint runCounter;
        private int measuredSpeed, measuredTorque;
        private double plantSpeed, plantTorque, torqueDemand;
        private bool motorSeen, torqueSeen;
        private uint accumulatorMs;

        public event Action<byte[]> Transmitted;
        public uint BootId { get; private set; }
        public uint RunId { get; private set; }
        public BoardStage Stage { get; private set; }
        public BoardFault Fault { get; private set; }
        public int SpeedCommandMilliRpm { get; private set; }
        public uint CurrentLimitMilliA { get; private set; }
        public ushort PwmPermille { get; private set; }
        public bool Connected { get; private set; }
        public bool MotorFeedbackEnabled = true, TorqueFeedbackEnabled = true;
        public bool PowerOk = true;
        public bool Overtemperature { get; set; }
        public bool DacMismatch { get; set; }
        public int? InjectedTorqueMilliNm { get; set; }
        public uint TorqueSamplePeriodMs = 40;

        public VirtualBoard(uint bootId, int streamPeriodMs = 0)
        {
            if (streamPeriodMs != 0 && streamPeriodMs != 2 && streamPeriodMs != 5) throw new ArgumentOutOfRangeException("streamPeriodMs");
            livePeriod = streamPeriodMs;
            Reboot(bootId);
            Connected = true;
        }

        public void Reboot(uint newBootId)
        {
            if (newBootId == 0 || newBootId == BootId) throw new ArgumentException("A new, nonzero BOOT_ID is required.");
            BootId = newBootId;
            RunId = runCounter = 0;
            config = null;
            plan = null;
            lastControl = lastReply = null;
            heartbeatSequence = null;
            publishSequence = 0;
            Fault = BoardFault.None;
            now = phaseAt = acquireAt = lastHeartbeat = motorAt = torqueAt = lastByteAt = 0;
            accumulatorMs = 0;
            motorSeen = torqueSeen = false;
            measuredSpeed = measuredTorque = 0;
            stableAt = null;
            ZeroOutputs();
            Stage = BoardStage.Idle;
            reader.Reset();
            ResetLive();
        }

        public void SetConnected(bool connected)
        {
            if (Connected != connected) reader.Reset();
            Connected = connected;
        }

        public void Receive(byte[] bytes)
        {
            if (!Connected || bytes.Length == 0) return;
            if (now - lastByteAt >= BoardProtocol.FrameGapMs) reader.Reset();
            lastByteAt = now;
            reader.Feed(bytes, 0, bytes.Length, Dispatch);
        }

        public void Advance(uint milliseconds)
        {
            // Clock every control cycle even if the emulated cable is disconnected.
            ulong total = (ulong)accumulatorMs + milliseconds;
            uint period = (uint)(livePeriod == 0 ? BoardProtocol.ControlPeriodMs : livePeriod);
            accumulatorMs = (uint)(total % period);
            for (ulong steps = total / period; steps > 0; steps--)
            {
                now += period;
                if (livePeriod > 0 && !Active) LiveCycle(); else Cycle();
                if (now % 20 == 0) Publish(false);
            }
        }

        private bool Active { get { return Stage >= BoardStage.SpinUp && Stage <= BoardStage.Stopping; } }

        private void Dispatch(BoardFrame frame)
        {
            if (livePeriod != 0 && LiveDispatch(frame)) return;
            switch (frame.Message)
            {
                case BoardMessage.GetCaps:
                    if (frame.Payload.Length == 0)
                        Send(new BoardCaps { BootId = BootId, RunId = RunId, Stage = Stage, Fault = Fault,
                            HasControlSequence = lastControl != null, LastControlSequence = lastControl == null ? (ushort)0 : lastControl.Sequence
                        }.Encode(frame.Sequence));
                    break;
                case BoardMessage.Heartbeat:
                    if (frame.Payload.Length != 8 || !Active) break;
                    var heartbeat = BoardHeartbeat.Decode(frame);
                    if (heartbeat.BootId != BootId || heartbeat.RunId != RunId ||
                        heartbeatSequence.HasValue && !BoardProtocol.IsNewer(frame.Sequence, heartbeatSequence.Value)) break;
                    heartbeatSequence = frame.Sequence;
                    lastHeartbeat = now;
                    break;
                case BoardMessage.SetConfig:
                case BoardMessage.StepPlan:
                case BoardMessage.RuntimeControl:
                    Control(frame);
                    break;
            }
        }

        private void Control(BoardFrame frame)
        {
            if (frame.Payload.Length < 4)
            {
                Send(Reply(frame, BoardStatus.InvalidPayload));
                return;
            }

            uint addressedBoot = (uint)frame.Payload[0] | (uint)frame.Payload[1] << 8 |
                (uint)frame.Payload[2] << 16 | (uint)frame.Payload[3] << 24;
            if (addressedBoot != BootId)
            {
                Send(Reply(frame, BoardStatus.WrongBoot));
                return;
            }
            if (lastControl != null && !BoardProtocol.IsNewer(frame.Sequence, lastControl.Sequence))
            {
                Send(frame.Sequence == lastControl.Sequence && frame.Message == lastControl.Message &&
                    frame.Payload.SequenceEqual(lastControl.Payload) ? lastReply : Reply(frame, BoardStatus.SequenceRejected));
                return;
            }

            BoardStatus status;
            try { status = Apply(frame); }
            catch (InvalidDataException) { status = BoardStatus.InvalidPayload; }
            lastControl = frame;
            lastReply = Reply(frame, status);
            Send(lastReply);
        }

        private BoardFrame Reply(BoardFrame frame, BoardStatus status)
        {
            return new BoardReply { BootId = BootId, RunId = RunId, Request = frame.Message, Status = status }.Encode(frame.Sequence);
        }

        private BoardStatus Apply(BoardFrame frame)
        {
            switch (frame.Message)
            {
                case BoardMessage.SetConfig:
                    var nextConfig = BoardConfig.Decode(frame);
                    if (Active || Stage == BoardStage.FaultLatched) return BoardStatus.WrongState;
                    if (!nextConfig.IsSafe) return BoardStatus.UnsafeConfig;
                    config = nextConfig;
                    plan = null;
                    return BoardStatus.Ok;
                case BoardMessage.StepPlan:
                    var nextPlan = BoardStepPlan.Decode(frame);
                    if (Active || Stage == BoardStage.FaultLatched) return BoardStatus.WrongState;
                    if (!config.HasValue) return BoardStatus.UnsafeConfig;
                    if (!nextPlan.IsSafe(config.Value)) return BoardStatus.UnsafePlan;
                    plan = nextPlan;
                    return BoardStatus.Ok;
                default:
                    return Apply(BoardControl.Decode(frame));
            }
        }

        private BoardStatus Apply(BoardControl command)
        {
            switch (command.Action)
            {
                case BoardAction.Start:
                    if (Active || Stage == BoardStage.FaultLatched) return BoardStatus.WrongState;
                    if (!config.HasValue) return BoardStatus.UnsafeConfig;
                    if (!plan.HasValue || command.Reference != plan.Value.PlanId) return BoardStatus.WrongReference;
                    if (Interlock() != BoardFault.None) return BoardStatus.InterlockActive;
                    RunId = ++runCounter;
                    if (RunId == 0) RunId = ++runCounter;
                    lastHeartbeat = acquireAt = now;
                    heartbeatSequence = null;
                    Enter(BoardStage.SpinUp);
                    return BoardStatus.Ok;
                case BoardAction.Stop:
                case BoardAction.EmergencyStop:
                    if (!Active) return BoardStatus.WrongState;
                    if (command.Reference != RunId) return BoardStatus.WrongReference;
                    if (command.Action == BoardAction.EmergencyStop) Latch(BoardFault.EmergencyStop);
                    else if (Stage < BoardStage.Unloading) BeginUnload();
                    return BoardStatus.Ok;
                case BoardAction.ClearFault:
                    if (command.Reference != 0) return BoardStatus.WrongReference;
                    if (Stage != BoardStage.FaultLatched) return BoardStatus.WrongState;
                    if (Interlock() != BoardFault.None || !plan.HasValue ||
                        Math.Abs((long)measuredSpeed) > plan.Value.SpeedToleranceMilliRpm ||
                        Math.Abs((long)measuredTorque) > plan.Value.UnloadToleranceMilliNm)
                        return BoardStatus.InterlockActive;
                    Fault = BoardFault.None;
                    plan = null;
                    RunId = 0;
                    Enter(BoardStage.Idle);
                    return BoardStatus.Ok;
                default:
                    return BoardStatus.InvalidPayload;
            }
        }

        private BoardFault Interlock()
        {
            if (!PowerOk) return BoardFault.Power;
            if (Overtemperature) return BoardFault.Overtemperature;
            if (DacMismatch) return BoardFault.DacMismatch;
            if (Age(torqueSeen, torqueAt) > config.Value.TorqueMaxAgeMs) return BoardFault.TorqueStale;
            if (Age(motorSeen, motorAt) > config.Value.MotorMaxAgeMs) return BoardFault.MotorStale;
            if (Math.Abs((long)measuredTorque) >= config.Value.TripMilliNm) return BoardFault.Overload;
            return BoardFault.None;
        }

        private void Enter(BoardStage stage)
        {
            Stage = stage;
            phaseAt = now;
            stableAt = null;
        }

        private void ZeroOutputs()
        {
            PwmPermille = 0;
            torqueDemand = 0;
            SpeedCommandMilliRpm = 0;
            CurrentLimitMilliA = 0;
            liveCurrent = directMv = 0;
            slewMv = 0;
            ResetLivePid();
        }

        private void Latch(BoardFault cause)
        {
            ZeroOutputs();
            Fault = cause;
            Enter(BoardStage.FaultLatched);
            Publish(true);
        }

        private void BeginUnload()
        {
            PwmPermille = 0;
            torqueDemand = 0;
            Enter(BoardStage.Unloading);
        }

        private bool StableFor(bool inBand, uint duration)
        {
            if (!inBand) stableAt = null;
            else if (!stableAt.HasValue) stableAt = now;
            return stableAt.HasValue && now - stableAt.Value >= duration;
        }

        private void Cycle()
        {
            UpdateFeedback();
            if (!Active) return;
            BoardFault fault = now - lastHeartbeat >= BoardProtocol.HeartbeatTimeoutMs ? BoardFault.HeartbeatLost : Interlock();
            if (fault != BoardFault.None)
            {
                Latch(fault);
                return;
            }

            var target = plan.Value;
            ulong elapsed = now - phaseAt;
            bool atSpeed = Near(measuredSpeed, target.SpeedMilliRpm, target.SpeedToleranceMilliRpm);
            bool atLoad = Near(Math.Abs((long)measuredTorque), target.TorqueMilliNm, target.TorqueToleranceMilliNm);
            if (Stage <= BoardStage.Loading && now - acquireAt >= target.AcquireTimeoutMs)
            {
                Latch(BoardFault.AcquireTimeout);
                return;
            }

            switch (Stage)
            {
                case BoardStage.SpinUp:
                    SpeedCommandMilliRpm = target.SpeedMilliRpm;
                    CurrentLimitMilliA = target.CurrentLimitMilliA;
                    Enter(BoardStage.Stabilizing);
                    break;
                case BoardStage.Stabilizing:
                    if (StableFor(atSpeed, target.StableMs)) Enter(BoardStage.Loading);
                    break;
                case BoardStage.Loading:
                    torqueDemand = Math.Min(target.TorqueMilliNm, torqueDemand + target.RampMilliNmPerSecond * 0.005);
                    PwmPermille = (ushort)Math.Round(1000 * torqueDemand / config.Value.CoupledMaxMilliNm);
                    if (StableFor(atSpeed && atLoad, target.StableMs)) Enter(BoardStage.Holding);
                    break;
                case BoardStage.Holding:
                    if (!atSpeed || !atLoad)
                    {
                        acquireAt = now;
                        Enter(BoardStage.Loading);
                    }
                    else if (elapsed >= target.HoldMs) BeginUnload();
                    break;
                case BoardStage.Unloading:
                    if (Math.Abs((long)measuredTorque) <= target.UnloadToleranceMilliNm)
                    {
                        ZeroOutputs();
                        Enter(BoardStage.Stopping);
                    }
                    else if (elapsed >= target.UnloadTimeoutMs) Latch(BoardFault.UnloadTimeout);
                    break;
                case BoardStage.Stopping:
                    if (StableFor(Math.Abs((long)measuredSpeed) <= target.SpeedToleranceMilliRpm, target.StableMs))
                        Enter(BoardStage.Complete);
                    else if (elapsed >= target.StopTimeoutMs) Latch(BoardFault.StopTimeout);
                    break;
            }
        }

        private static bool Near(long value, long target, uint tolerance) { return Math.Abs(value - target) <= tolerance; }

        private void UpdateFeedback()
        {
            plantSpeed += (SpeedCommandMilliRpm - plantSpeed) * 0.2;
            double demand = config.HasValue ? PwmPermille * (config.Value.CoupledMaxMilliNm / 1000.0) : 0;
            plantTorque += (demand * Math.Sign(plantSpeed) - plantTorque) * 0.15;

            if (MotorFeedbackEnabled)
            {
                motorAt = now;
                motorSeen = true;
                measuredSpeed = (int)Math.Round(plantSpeed);
            }
            if (TorqueFeedbackEnabled && (!torqueSeen || now - torqueAt >= Math.Max(5u, TorqueSamplePeriodMs)))
            {
                torqueAt = now;
                torqueSeen = true;
                measuredTorque = InjectedTorqueMilliNm ?? (int)Math.Round(plantTorque);
            }
        }

        private ushort Age(bool seen, ulong tick)
        {
            return seen ? (ushort)Math.Min(ushort.MaxValue - 1UL, now - tick) : BoardSample.UnknownAge;
        }

        private void Publish(bool alarm)
        {
            if (!Connected) return;
            ushort dac = livePeriod == 0 || Active ? (ushort)(PwmPermille * 5) : directMv;
            var sample = new BoardSample {
                TickMs = unchecked((uint)now), Stage = Stage, Fault = Fault,
                MotorAgeMs = Age(motorSeen, motorAt), TorqueAgeMs = Age(torqueSeen, torqueAt),
                DacAgeMs = 0, PowerAgeMs = 0, NtcAgeMs = 0, SpeedMilliRpm = measuredSpeed, TorqueMilliNm = measuredTorque,
                DacCommandMilliV = dac, DacMeasuredMilliV = DacMismatch ? (ushort)5000 : dac,
                BusMilliV = PowerOk ? 48000u : 0u, MotorCentiC = 2500, NtcCentiC = Overtemperature ? (short)9500 : (short)2500
            };
            sample.AngleAgeMs = Age(motorSeen, motorAt);
            sample.AngleMilliDegrees = (int)Math.Round(liveAngle);
            sample.MotorCurrentMilliA = InjectedCurrentMilliA ?? liveCurrent;
            sample.BusCurrentMilliA = Math.Abs(sample.MotorCurrentMilliA) / 2;
            Send(new BoardTelemetry { BootId = BootId, RunId = RunId, IsPosition = livePeriod != 0,
                Samples = new[] { sample } }.Encode(publishSequence++, alarm));
        }

        private void Send(BoardFrame frame)
        {
            var send = Transmitted;
            if (Connected && send != null) send(BoardProtocol.Encode(frame));
        }
    }

    internal sealed class VirtualCanLink : ICanLink, IDisposable
    {
        private float angleDeg;
        private float speedRpm;
        private float currentA;

        public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> log, int timeout = 800)
        {
            if (request.Id == 0x7ff && request.Data.Length >= 4 && request.Data[3] == 0x82)
            {
                return new CanFrame(0x7ff, new byte[] { 0xff, 0xff, 0x01, 0x00, 0x01 });
            }
            if (request.Data.Length >= 2 && request.Data[0] == 0xe0)
            {
                byte sub = request.Data[1];
                float val = sub == 1 ? angleDeg : (sub == 2 ? speedRpm : currentA);
                if (sub == 1 || sub == 2 || sub == 3)
                {
                    byte[] fb = BitConverter.GetBytes(val);
                    Array.Reverse(fb);
                    return new CanFrame(1, new byte[] { 0xa0, sub, fb[0], fb[1], fb[2], fb[3] });
                }
                if (sub >= 0x17 && sub <= 0x1c)
                {
                    short lo = sub == 0x1c ? (short)-300 : (short)0;
                    short hi = sub == 0x1c ? (short)300 : (short)500;
                    return new CanFrame(1, new byte[] { 0xa0, sub, (byte)(lo >> 8), (byte)lo, (byte)(hi >> 8), (byte)hi });
                }
            }
            if (request.Data.Length >= 1)
            {
                byte mode = (byte)(request.Data[0] >> 5);
                if (mode == 3) // 0x61 zero current
                {
                    speedRpm = 0f;
                    currentA = 0f;
                    return new CanFrame(1, new byte[] { 0x20, 0x80, 0x00, 0x7f, 0xff, 0x7f, 0x4b, 0x4b });
                }
                if (mode == 2 && request.Data.Length >= 7) // 0x41/0x43 velocity
                {
                    byte[] rb = { request.Data[4], request.Data[3], request.Data[2], request.Data[1] };
                    speedRpm = BitConverter.ToSingle(rb, 0);
                    angleDeg += speedRpm * 6f * 0.005f;
                    currentA = Math.Abs(speedRpm) > 0.1f ? 0.8f : 0f;
                    return new CanFrame(1, new byte[] { 0x20, 0x80, 0x00, 0x85, 0x08, 0x00, 0x4b, 0x4b });
                }
                if (mode == 1 && request.Data.Length == 8) // position
                {
                    ulong packed = 0;
                    for (int i = 0; i < 8; i++) packed = (packed << 8) | request.Data[i];
                    uint ab = (uint)((packed >> 29) & 0xffffffffu);
                    float target = BitConverter.ToSingle(BitConverter.GetBytes(ab), 0);
                    angleDeg += (target - angleDeg) * 0.25f;
                    speedRpm = Math.Abs(target - angleDeg) > 0.5f ? 15f : 0f;
                    return new CanFrame(1, new byte[] { 0x20, 0x80, 0x00, 0x82, 0x08, 0x00, 0x4b, 0x4b });
                }
            }
            return new CanFrame(1, new byte[] { 0x20, 0x80, 0x00, 0x7f, 0xff, 0x7f, 0x4b, 0x4b });
        }

        public void Dispose() { }
    }
}
