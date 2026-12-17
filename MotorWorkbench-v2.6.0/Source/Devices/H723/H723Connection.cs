using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal enum H723Mode : byte { Rest, Speed, Position, Mit, Current, Torque, StallTorque }

    // Wire units are milli-rpm / mA. ENCOS speed and position limits use 0.1 A steps.
    internal static class DriveEncoding
    {
        internal const double MinRpm=int.MinValue/1000d, MaxRpm=int.MaxValue/1000d;
        internal const double SpeedLimitA=ushort.MaxValue/10d, PositionLimitA=4095/10d;
        internal const double PositionRpm=32767/10d, LimitStepA=.1;
    }

    internal struct H723Setpoint
    {
        public const uint BrakeDirectMvFlag = 0x80000000u;
        public H723Mode Mode;
        public double AngleDegrees, SpeedRpm, SpeedLimitRpm, CurrentA, FeedTorqueNm, Kp, Kd, BrakeNm;
        public bool BrakeDirect;
        public ushort BrakeDirectMv;

        internal static int Milli(double value) { return checked((int)Math.Round(value * 1000)); }
        private static uint PositiveMilli(double value)
        {
            if (!(value >= 0)) throw new ArgumentOutOfRangeException("value");
            return checked((uint)Math.Round(value * 1000));
        }
        internal BoardFrame Encode(ushort seq, uint boot, uint run)
        {
            var p = this;
            if (run == 0 || (byte)p.Mode > 6 || (p.Mode == H723Mode.Position && !(p.SpeedLimitRpm > 0)))
                throw new ArgumentException("流式给定模式、运行编号或位置速度上限无效。");
            if ((p.Mode == H723Mode.Speed || p.Mode == H723Mode.Position || p.Mode == H723Mode.StallTorque) && p.CurrentA < 0)
                throw new ArgumentOutOfRangeException("CurrentA");
            uint brakeWord = p.BrakeDirect ? (BrakeDirectMvFlag | p.BrakeDirectMv) : PositiveMilli(p.BrakeNm);
            return new BoardFrame(seq, BoardMessage.StreamSetpoint, BoardProtocol.Payload(w => {
                w.Write(boot); w.Write(run); w.Write((byte)p.Mode);
                w.Write(Milli(p.AngleDegrees)); w.Write(Milli(p.Mode == H723Mode.Position ? p.SpeedLimitRpm : p.SpeedRpm));
                w.Write(Milli(p.CurrentA)); w.Write(Milli(p.FeedTorqueNm));
                w.Write(PositiveMilli(p.Kp)); w.Write(PositiveMilli(p.Kd)); w.Write(brakeWord);
            }));
        }
    }

    internal struct H723PhaseRange
    {
        public uint BootId, Tick;
        public ushort AgeMs;
        public int MinMilliA, MaxMilliA;
        public static H723PhaseRange Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.PhaseRange, 18, r => new H723PhaseRange {
                BootId = r.ReadUInt32(), Tick = r.ReadUInt32(), AgeMs = r.ReadUInt16(),
                MinMilliA = r.ReadInt32(), MaxMilliA = r.ReadInt32()
            });
        }
    }

    internal sealed class H723Connection : IDisposable
    {
        readonly BoardSession session;
        readonly VirtualBoardStreamLink virtualLink;
        readonly object sendGate = new object();
        bool active, disposed;
        uint runId;
        public readonly BoardFeatures Features;
        internal string Failure { get { return session.Failure; } }
        internal string StreamRejection { get { return session.StreamRejection; } }
        public int PeriodMs { get { return Features.PeriodMs; } }
        public bool IsVirtual { get { return virtualLink != null; } }
        public bool FastForward { get { return virtualLink != null && virtualLink.ManualClock; } }
        public BoardSample? Latest { get { return session.Latest; } }
        internal BoardSample? Snapshot(uint owner,out bool matches,out long age) { return session.Snapshot(owner,out matches,out age); }
        internal object Channels(){return session.Channels();}
        internal void PollAngle(){session.PollAngle();}
        internal BoardSample? Snapshot(uint owner,out bool matches,out long age,out long stamp){return session.Snapshot(owner,out matches,out age,out stamp);}
        internal long Cursor { get { return session.Cursor; } }
        internal void ReadSince(ref long cursor, System.Collections.Generic.List<BoardSession.Observation> rows, out long now)
        {
            session.ReadSince(ref cursor,rows,out now);
        }
        internal long ReceptionAgeMs { get { return session.LatestSampleAgeMs; } }
        internal H723Setpoint? LastSent { get; private set; }
        internal Action<H723Setpoint,BoardSample?> ValidateCommand;
        internal void OnControlLost(Action notify)
        {
            session.ControlLost=notify;
            if(notify!=null && session.Failure!=null) notify();
        }
        internal ICapture Capture { get { return session.Capture; } set { session.Capture = value; } }

        private H723Connection(IBoardStreamLink link)
        {
            session = new BoardSession(link);
            virtualLink = link as VirtualBoardStreamLink;
            try
            {
                var legacy = session.QueryFeatures();
                if ((legacy.Capabilities & 32) == 0) throw new IOException("板卡未声明流式模式，主通道需要 H723 v2.3 或更高版本。");
                Features = session.QueryFeatures(legacy.SupportsBrakeStatus ? BoardFeatures.BrakeStatusRequest : legacy.SupportsDriveTemp ? BoardFeatures.DriveTempRequest : BoardFeatures.ExtendedRequest);
                if (PeriodMs < 1 || PeriodMs >= BoardProtocol.HeartbeatTimeoutMs || Features.ModeMask == 0)
                    throw new IOException("板卡报告的指令周期或控制模式无效。");
            }
            catch { session.Dispose(); throw; }
        }

        public static H723Connection Open(string port)
        {
            if (string.Equals(port, "virtual", StringComparison.OrdinalIgnoreCase)) return OpenDevice(false);
            if (string.Equals(port, "virtual:2", StringComparison.OrdinalIgnoreCase)) return OpenDevice(true);
            return new H723Connection(new BoardSerialLink(port));
        }
        // A named virtual port retains its Flash across disconnect/reconnect for this application session.
        static readonly VirtualBoard[] devices = {new VirtualBoard(723,5),new VirtualBoard(724,2)};
        static readonly bool[] open = new bool[2];
        int virtualDevice = -1;
        static H723Connection OpenDevice(bool fast)
        {
            int index=fast?1:0;
            lock(devices)
            {
                if(open[index]) throw new IOException("此虚拟串口已被占用。");
                var device=devices[index];
                device.Reboot(unchecked(device.BootId+1));
                var connection=OpenVirtual(device,false);
                connection.virtualDevice=index;
                open[index]=true;
                return connection;
            }
        }
        public static H723Connection OpenVirtual(int periodMs, bool fastForward)
        {
            return OpenVirtual(new VirtualBoard(723, periodMs),fastForward);
        }
        internal static H723Connection OpenVirtual(VirtualBoard board, bool fastForward)
        {
            return new H723Connection(new VirtualBoardStreamLink(board,fastForward));
        }
        public bool Supports(H723Mode mode) { return (Features.ModeMask & (1 << (int)mode)) != 0; }
        public uint BeginRun()
        {
            lock (sendGate)
            {
                if (disposed || active || session.Inhibited) throw new InvalidOperationException("板卡已关闭或正在运行。");
                var caps = session.QueryCaps();
                if (caps.Stage != BoardStage.Idle && caps.Stage != BoardStage.Complete)
                    throw new IOException("板卡未处于空闲状态 · " + caps.Stage + " " + caps.Fault);
                session.ResetStreamRejection();
                if (++runId == 0) runId++;
                active = true;
                return runId;
            }
        }
        private void Check()
        {
            if (!active || disposed || session.Inhibited) throw new OperationCanceledException("板卡已停止。");
            if (session.Failure != null) throw new IOException(session.Failure);
            if (session.StreamRejection != null) throw new IOException(session.StreamRejection);
            if (session.StoppedByBoard(runId)) throw new OperationCanceledException("板卡已执行 K2 停止。");
            var sample = Latest;
            if (sample.HasValue && sample.Value.Fault != BoardFault.None)
                throw new IOException("板卡故障 · " + sample.Value.Fault);
        }
        internal double InitialAngleDegrees()
        {
            var value = Latest;
            return (value.HasValue && value.Value.AngleAgeMs <= 250 ? value.Value.AngleMilliDegrees : ReadAngleMilliDegrees()) / 1000.0;
        }

        public int ReadAngleMilliDegrees()
        {
            var result = session.ReadAngle();
            if (result.AgeMs > 250) throw new IOException("累计轴角反馈过期。");
            return result.AngleMilliDegrees;
        }
        public void Send(H723Setpoint point)
        {
            Send(null, point);
        }
        internal void Send(uint? owner, H723Setpoint point)
        {
            lock (sendGate)
            {
                if (owner.HasValue && owner.Value != runId) throw new OperationCanceledException("试验会话已结束。");
                Check();
                if (!Supports(point.Mode)) throw new ArgumentException("板卡未声明此模式 · " + point.Mode);
                var validate=ValidateCommand;
                if(validate!=null) validate(point,Latest);
                session.SendStream(runId, point);
                LastSent=point;
                AdvanceVirtual();
                Check();
            }
        }
        internal void SendDebug(uint owner, double rpm, double currentA, ushort mv)
        {
            lock (sendGate)
            {
                if (owner != runId) throw new OperationCanceledException("调试会话已结束。");
                Check();
                // Managed calibration uses debug frames, which do not pass through Send().
                var validate=ValidateCommand;
                if (validate!=null) validate(new H723Setpoint { Mode=H723Mode.Speed, SpeedRpm=rpm,
                    CurrentA=currentA, BrakeDirect=true, BrakeDirectMv=mv }, Latest);
                session.SendLive(new BoardLiveCommand { RunId = runId, Mode = BoardLiveMode.Debug,
                    MotorMilliRpm = H723Setpoint.Milli(rpm), MotorLimitMilliA = checked((uint)H723Setpoint.Milli(currentA)),
                    DirectDacMilliV = mv }, false);
                AdvanceVirtual();
                Check();
            }
        }
        private void AdvanceVirtual() { if (FastForward) virtualLink.Change(b => b.Advance((uint)PeriodMs)); }
        internal void Simulate(Action<VirtualBoard> action) { virtualLink.Change(action); }
        internal void SendEmergencyStop() { session.EmergencyStop(); }
        internal bool Inhibited { get { return session.Inhibited; } }
        internal void ConfirmEmergencyStop()
        {
            var state=session.QueryCaps();
            if (state.Stage!=BoardStage.FaultLatched || state.Fault!=BoardFault.EmergencyStop)
                throw new IOException("未读回急停锁存 · "+state.Stage+" "+state.Fault);
        }

        internal void IdleBetweenProtocols(uint owner)
        {
            lock (sendGate)
            {
                if (owner!=runId) throw new OperationCanceledException("调试会话已结束");
                Check();
                session.SendLive(new BoardLiveCommand { Mode=BoardLiveMode.Idle },false);
                ConfirmIdle();
                Check();
            }
        }

        internal void ConfirmManualMode(uint owner, bool debug)
        {
            var state=session.QueryCaps();
            if (state.RunId!=owner || state.Stage!=(debug?BoardStage.DebugOpen:BoardStage.LiveTrack) || state.Fault!=BoardFault.None)
                throw new IOException("板卡未确认手动模式 · "+state.Stage+" "+state.Fault);
        }

        public void Stop()
        {
            lock (sendGate)
            {
                active = false;
                if (!disposed && !session.Inhibited) session.SendLive(new BoardLiveCommand { Mode = BoardLiveMode.Idle }, false);
            }
        }
        internal void StopIfOwned(uint owner)
        {
            lock (sendGate)
                if (owner == runId && active) Stop();
        }
        internal void StopAndConfirm(uint? owner)
        {
            lock (sendGate)
            {
                if (disposed || (owner.HasValue && owner.Value != runId))
                    throw new IOException("板卡连接或运行编号已变更，无法确认停机。");
                Stop();
                ConfirmIdle();
            }
        }
        // The synchronous identity request is ordered after Idle on the same USB stream.
        public void ConfirmIdle()
        {
            var caps = session.QueryCaps();
            if (caps.Stage != BoardStage.Idle || caps.Fault != BoardFault.None)
                throw new IOException("停机状态 · " + caps.Stage + " " + caps.Fault);
        }
        public BoardV2Params ReadParams() { return session.QueryParams(); }
        public BoardV2Params ApplyParams(BoardV2Params p, bool persist)
        {
            var result = session.ApplyParams(p, persist);
            if (!p.Encode(0, 0, false).Payload.SequenceEqual(result.Encode(0, 0, false).Payload))
                throw new IOException("板卡参数读回与写入内容不一致。");
            return result;
        }
        public H723PhaseRange PhaseRange() { return session.ReadPhaseRange(); }
        public void ClearFault(Func<bool> stillRequested=null) { session.ClearFault(stillRequested); }
        public void ZeroTorque() { session.ZeroTorque(); }
        public void Dispose()
        {
            lock (sendGate)
            {
                if (disposed) return;
                try { Stop(); }
                finally
                {
                    disposed=true;
                    try { session.Dispose(); }
                    finally { if(virtualDevice>=0) lock(devices) open[virtualDevice]=false; }
                }
            }
        }
    }
}
