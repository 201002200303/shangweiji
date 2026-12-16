using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class BoardSession : IDisposable
    {
        private readonly IBoardStreamLink link;
        private readonly Thread reader, writer;
        private readonly object gate = new object(), requestGate = new object(), trialGate = new object(), writeGate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Queue<BoardTelemetry> telemetry = new Queue<BoardTelemetry>();
        private byte[] outbound;
        private BoardFrame pending, response;
        private BoardCaps caps;
        // The USB driver can deliver several 5 ms frames in a single read. Retain them
        // independently of the latest-value control loop and of legacy request queues.
        internal struct Observation
        {
            internal BoardSample Sample;
            internal uint Owner;
            internal long ReceivedMs;
        }
        readonly Observation[] recent = new Observation[512];
        long acquired;
        internal long Cursor { get { lock (gate) return acquired; } }
        internal void ReadSince(ref long cursor, List<Observation> rows, out long now)
        {
            rows.Clear();
            lock (gate)
            {
                now=clock.ElapsedMilliseconds;
                if (acquired-cursor>recent.Length) throw new IOException("板卡采样积压，无法保证逐帧记录。");
                while (cursor<acquired) rows.Add(recent[cursor++ % recent.Length]);
            }
        }

        private BoardSample? latest;
        private uint latestRunId;
        public bool StoppedByBoard(uint run)
        {
            lock (gate) return latestRunId == run && latest.HasValue && latest.Value.Stage == BoardStage.Complete;
        }
        private long lastTelemetry, nextHeartbeat, latestSampleAt;
        private ushort controlSequence, heartbeatSequence, capsSequence;
        private int emergencyEpoch;
        private volatile bool inhibited;
        internal bool Inhibited { get { return inhibited; } }
        private uint runId, positionRequestRunId, stoppedPositionRunId;
        private bool starting, queueRunTelemetry, positionRun, positionRequestAborted, disposed;
        private bool driveTelemetry;
        private CancellationToken positionCancellation;
        internal volatile Action ControlLost;
        private string failure;
        private string streamRejection;
        public string StreamRejection { get { lock (gate) return streamRejection; } }
        public void ResetStreamRejection() { lock (gate) streamRejection = null; }

        public BoardSession(IBoardStreamLink link)
        {
            this.link = link;
            var simulation = link as VirtualBoardStreamLink;
            if (simulation != null && simulation.ManualClock)
            {
                var parser = new BoardFrameReader();
                simulation.ManualFrame += bytes => parser.Feed(bytes, 0, bytes.Length, Received);
            }
            reader = new Thread(ReadLoop) { IsBackground = true, Name = "Board USB reader" };
            writer = new Thread(WriteLoop) { IsBackground = true, Name = "Board USB writer" };
            reader.Start();
            writer.Start();
            try { Handshake(); }
            catch { Dispose(); throw; }
        }

        public BoardCaps Identity { get { lock (gate) return caps; } }
        public string Failure { get { lock (gate) return failure; } }
        public BoardSample? Latest { get { lock (gate) return latest; } }
        // Read the sample, its owner and receive time under one lock.
        long received;
        readonly ChannelReading angle=new ChannelReading(),torque=new ChannelReading(),current=new ChannelReading(),voltage=new ChannelReading();
        internal object Channels(){lock(gate)return new {angle=angle.View(),torque=torque.View(),current=current.View(),voltage=voltage.View()};}
        internal void PollAngle(){
            var p=ReadAngle();
            lock(gate)angle.Add(Stopwatch.GetTimestamp(),unchecked(p.TickMs-p.AgeMs),p.AngleMilliDegrees/1000d,p.AgeMs);
        }
        internal BoardSample? Snapshot(uint owner,out bool matches,out long age){long t;return Snapshot(owner,out matches,out age,out t);}
        internal BoardSample? Snapshot(uint owner, out bool matches, out long age,out long stamp)
        {
            lock (gate)
            {
                stamp=received; matches = latestRunId == owner && latest.HasValue;
                age = latest.HasValue ? clock.ElapsedMilliseconds - latestSampleAt : long.MaxValue;
                return latest;
            }
        }
        public long LatestSampleAgeMs { get { lock (gate) return latest.HasValue ? clock.ElapsedMilliseconds - latestSampleAt : long.MaxValue; } }
        public bool Running { get { lock (gate) return runId != 0 || starting; } }
        public object TrialGate { get { return trialGate; } }

        private void Handshake()
        {
            lock (requestGate)
            {
                BoardCaps found = BoardCaps.Decode(Request(BoardCaps.Request(capsSequence++)));
                lock (gate)
                {
                    if (found.BootId == 0 || !Enum.IsDefined(typeof(BoardStage), found.Stage))
                        throw new IOException("无效的板卡身份。");
                    caps = found;
                    controlSequence = found.HasControlSequence ? unchecked((ushort)(found.LastControlSequence + 1)) : (ushort)0;
                }
            }
        }

        public BoardCaps QueryCaps()
        {
            lock (requestGate)
            {
                BoardCaps found = BoardCaps.Decode(Request(BoardCaps.Request(capsSequence++, driveTelemetry)));
                lock (gate)
                {
                    if (found.BootId == 0 || found.BootId != caps.BootId)
                    {
                        Fail("主控板已重启（BOOT_ID 变化）。");
                        Check();
                    }
                    caps = found;
                    return found;
                }
            }
        }

        // Bypass the ordinary request queue. Only an in-flight wire frame may finish first.
        // Sequence allocation is shared with Execute so queued older controls cannot undo ESTOP.
        internal void EmergencyStop()
        {
            lock (writeGate)
            {
                BoardFrame frame;
                lock (gate)
                {
                    if (disposed || caps.BootId == 0) throw new IOException("急停目标不可用");
                    inhibited = true;
                    emergencyEpoch++;
                    runId = 0;
                    positionRun = queueRunTelemetry = false;
                    positionRequestAborted = true;
                    telemetry.Clear();
                    frame = new BoardControl { BootId=caps.BootId, Action=BoardAction.EmergencyStop }.Encode(controlSequence++);
                    Monitor.PulseAll(gate);
                }
                link.Write(BoardProtocol.Encode(frame));
            }
        }

        public void ClearFault(Func<bool> stillRequested=null)
        {
            int epoch;
            lock (gate) epoch=emergencyEpoch;
            lock (trialGate)
            lock (requestGate)
            {
                BoardFrame frame;
                lock (gate)
                {
                    if (epoch!=emergencyEpoch || (stillRequested!=null && !stillRequested()))
                        throw new IOException("新的急停已取消本次复位");
                    frame = new BoardControl { BootId=caps.BootId, Action=BoardAction.ClearFault }.Encode(controlSequence++);
                }
                var reply=BoardReply.Decode(Request(frame));
                if (reply.Status!=BoardStatus.Ok) throw new IOException("板卡拒绝清故障 · "+reply.Status);
                var state=QueryCaps();
                lock (gate)
                {
                    if (epoch!=emergencyEpoch || state.Stage!=BoardStage.Idle || state.Fault!=BoardFault.None)
                        throw new IOException("复位未确认，板卡尚未恢复 Idle");
                    inhibited=false;
                    if (latest.HasValue && latest.Value.Fault!=BoardFault.None) latest=null;
                }
            }
        }
        public void Configure(BoardConfig config) { Execute(seq => config.Encode(seq)); }
        public void Plan(BoardStepPlan plan) { Execute(seq => plan.Encode(seq)); }

        public BoardFeatures QueryFeatures(byte requestFormat = 0)
        {
            lock (requestGate)
            {
                var request = new BoardFrame(capsSequence++, BoardMessage.GetFeatures, requestFormat == 0 ? new byte[0] : new[] { requestFormat });
                var features = BoardFeatures.Decode(Request(request));
                if (features.BootId != Identity.BootId)
                {
                    Fail("主控板已重启（BOOT_ID 变化）。");
                    throw new IOException(Failure);
                }
                driveTelemetry = (requestFormat == BoardFeatures.DriveTempRequest || requestFormat == BoardFeatures.BrakeStatusRequest) && features.SupportsDriveTemp;
                return features;
            }
        }

        public H723PhaseRange ReadPhaseRange()
        {
            lock (requestGate)
            {
                var range = H723PhaseRange.Decode(Request(new BoardFrame(capsSequence++, BoardMessage.GetPhaseRange, new byte[0])));
                if (range.BootId != Identity.BootId) throw new IOException("主控板身份变化，请重连。");
                if (range.AgeMs > 2500 || range.MinMilliA >= 0 || range.MaxMilliA <= 0)
                    throw new IOException("E0 1C 量程暂不可用，请在空闲状态等待驱动反馈。");
                return range;
            }
        }

        internal volatile ICapture Capture;

        public void SendStream(uint run, H723Setpoint point)
        {
            var capture = Capture;
            if (capture != null) capture.Check();
            BoardFrame frame;
            lock (writeGate)
            {
                lock (gate)
                {
                    Check();
                    if (inhibited) throw new OperationCanceledException("急停锁存中");
                    frame = point.Encode(heartbeatSequence++, caps.BootId, run);
                    if (runId != run) lastTelemetry = clock.ElapsedMilliseconds;
                    runId = run;
                    queueRunTelemetry = false;
                    // Streaming setpoints refresh the device watchdog. A stalled sender must time out.
                    nextHeartbeat = long.MaxValue;
                }
                link.Write(BoardProtocol.Encode(frame));
            }
            if (capture != null) capture.Frame("tx-setpoint", frame);
        }

        public BoardV2Params QueryParams()
        {
            lock (requestGate)
            {
                var reply = BoardV2Params.Decode(Request(new BoardFrame(capsSequence++, BoardMessage.GetParams, new byte[0])));
                if (reply.BootId != Identity.BootId)
                {
                    Fail("主控板已重启（BOOT_ID 变化）。");
                    throw new IOException(Failure);
                }
                return reply;
            }
        }

        public BoardV2Params ApplyParams(BoardV2Params parameters, bool saveToFlash)
        {
            lock (requestGate)
            {
                uint boot = Identity.BootId;
                Execute(seq => parameters.Encode(seq, boot, saveToFlash));
                return QueryParams();
            }
        }

        public void ZeroTorque()
        {
            lock (requestGate)
            {
                uint boot = Identity.BootId;
                Execute(seq => new BoardFrame(seq, BoardMessage.ZeroTorque, BoardProtocol.Payload(w => w.Write(boot))));
            }
        }

        public BoardAngle ReadAngle()
        {
            lock (requestGate)
            {
                var reply = BoardAngle.Decode(Request(new BoardFrame(capsSequence++, BoardMessage.GetAngle, new byte[0])));
                if (reply.BootId != Identity.BootId)
                {
                    Fail("主控板已重启（BOOT_ID 变化）。");
                    throw new IOException(Failure);
                }
                return reply;
            }
        }

        public void SendPosition(BoardPositionCommand command, CancellationToken cancellation)
        {
            if (command.RunId == 0) throw new ArgumentException("位置运行需要非零 RUN_ID。", "command");
            lock (requestGate)
            {
                lock (gate)
                {
                    Check();
                    cancellation.ThrowIfCancellationRequested();
                    if (command.RunId == stoppedPositionRunId)
                        throw new OperationCanceledException("该位置试验已停止。");
                    if (runId != 0 && (!positionRun || runId != command.RunId))
                        throw new InvalidOperationException("主控板会话已有运行中的试验。");
                    command.BootId = caps.BootId;
                    positionRequestRunId = command.RunId;
                    positionRequestAborted = false;
                    positionCancellation = cancellation;
                    if (runId == 0) telemetry.Clear();
                }
                try
                {
                    using (cancellation.Register(() => { lock (gate) Monitor.PulseAll(gate); }))
                        Execute(seq => command.Encode(seq));
                }
                finally
                {
                    lock (gate)
                    {
                        positionRequestRunId = 0;
                        positionRequestAborted = false;
                        positionCancellation = default(CancellationToken);
                        if (runId == 0) telemetry.Clear();
                    }
                }
            }
        }

        public void SendLive(BoardLiveCommand command, bool queueTelemetry = true)
        {
            bool stopping = command.Mode == BoardLiveMode.Idle || command.Mode == BoardLiveMode.Unload;
            lock (writeGate)
            {
                byte[] bytes;
                lock (gate)
                {
                    // A session failure disables new motion, but an identified board can still receive a best-effort stop.
                    if (!stopping || disposed || caps.BootId == 0) Check();
                    if (!stopping && inhibited) throw new OperationCanceledException("急停锁存中");
                    if (!stopping && (positionRun || positionRequestRunId != 0))
                        throw new InvalidOperationException("位置试验进行中。");
                    command.BootId = caps.BootId;
                    bytes = BoardProtocol.Encode(command.Encode(heartbeatSequence++));
                    if (stopping)
                    {
                        if (positionRequestRunId != 0)
                        {
                            stoppedPositionRunId = positionRequestRunId;
                            positionRequestAborted = true;
                            if (pending != null && pending.Message == BoardMessage.PositionCommand) outbound = null;
                            Monitor.PulseAll(gate);
                        }
                        else if (positionRun) stoppedPositionRunId = runId;
                        runId = 0;
                        positionRun = false;
                        queueRunTelemetry = false;
                        telemetry.Clear();
                    }
                    else
                    {
                        uint liveRunId = command.RunId == 0 ? 1u : command.RunId;
                        long now = clock.ElapsedMilliseconds;
                        if (runId != liveRunId) lastTelemetry = now;
                        if (runId != liveRunId || queueRunTelemetry != queueTelemetry) telemetry.Clear();
                        runId = liveRunId;
                        queueRunTelemetry = queueTelemetry;
                        nextHeartbeat = long.MaxValue;
                    }
                }
                link.Write(bytes);
            }
        }

        public uint Control(BoardAction action, uint reference)
        {
            lock (requestGate)
            {
                bool start = action == BoardAction.Start;
                if (start)
                {
                    lock (gate)
                    {
                        if (positionRun) throw new InvalidOperationException("位置试验进行中。");
                        starting = true;
                        telemetry.Clear();
                    }
                }
                try
                {
                    uint boot = Identity.BootId;
                    return Execute(seq => new BoardControl { BootId = boot, Action = action, Reference = reference }.Encode(seq)).RunId;
                }
                finally { if (start) lock (gate) starting = false; }
            }
        }

        private BoardReply Execute(Func<ushort, BoardFrame> makeFrame)
        {
            lock (requestGate)
            {
                BoardFrame frame;
                lock (gate) frame = makeFrame(controlSequence++);
                var reply = BoardReply.Decode(Request(frame));
                if (reply.Status != BoardStatus.Ok) throw new IOException("板卡拒绝 " + reply.Request + " · " + reply.Status);
                return reply;
            }
        }

        private BoardFrame Request(BoardFrame frame)
        {
            byte[] bytes = BoardProtocol.Encode(frame);
            lock (gate)
            {
                CheckRequest(frame);
                pending = frame;
                response = null;
                try
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        outbound = bytes;
                        Monitor.PulseAll(gate);
                        long deadline = clock.ElapsedMilliseconds + 120;
                        while (response == null && clock.ElapsedMilliseconds < deadline)
                        {
                            CheckRequest(frame);
                            Monitor.Wait(gate, Math.Max(1, (int)(deadline - clock.ElapsedMilliseconds)));
                        }
                        CheckRequest(frame);
                        if (response != null) return response;
                    }
                    Fail("板卡指令确认超时，请重连并核查停机状态。");
                    Check();
                    throw new IOException(failure);
                }
                finally { pending = null; outbound = null; }
            }
        }

        public BoardTelemetry Take()
        {
            lock (gate)
            {
                Check();
                if (telemetry.Count == 0)
                {
                    Monitor.Wait(gate, 20);
                    Check();
                }
                return telemetry.Count == 0 ? null : telemetry.Dequeue();
            }
        }

        public void FinishRun(uint finishedRun)
        {
            lock (gate)
            {
                if (runId == finishedRun)
                {
                    if (positionRun) stoppedPositionRunId = runId;
                    runId = 0;
                    positionRun = false;
                    queueRunTelemetry = false;
                }
                telemetry.Clear();
            }
        }

        private void Check()
        {
            if (disposed || failure != null) throw new IOException(failure ?? "板卡会话已关闭。");
        }

        private void CheckRequest(BoardFrame frame)
        {
            Check();
            if (frame.Message == BoardMessage.PositionCommand && PositionRequestCanceled)
                throw new OperationCanceledException("位置指令已取消。");
        }

        private bool PositionRequestCanceled { get { return positionRequestAborted || positionCancellation.IsCancellationRequested; } }

        private void Fail(string message)
        {
            lock (gate)
            {
                var notify=ControlLost;
                if(notify!=null) notify();
                if (failure == null && !disposed) failure = message;
                Monitor.PulseAll(gate);
            }
        }

        private void ReadLoop()
        {
            var parser = new BoardFrameReader();
            byte[] bytes = new byte[1024];
            long lastByte = 0;
            try
            {
                while (true)
                {
                    lock (gate) if (disposed || failure != null) return;
                    int count = link.Read(bytes);
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastByte >= BoardProtocol.FrameGapMs) parser.Reset();
                    if (count > 0)
                    {
                        lastByte = now;
                        parser.Feed(bytes, 0, count, Received);
                    }
                }
            }
            catch (Exception error) { Fail("板卡读取中断 · " + error.Message); }
        }

        private void Received(BoardFrame frame)
        {
            lock (gate)
            {
                if (disposed || failure != null) return;
                var capture = Capture;
                if (capture != null) capture.Frame("rx", frame);
                if (frame.Message == BoardMessage.TelemetryBatch || frame.Message == BoardMessage.EventAlarm ||
                    frame.Message == BoardMessage.CurveTelemetry || frame.Message == BoardMessage.PositionTelemetry)
                {
                    var batch = BoardTelemetry.Decode(frame);
                    if (caps.BootId == 0) return;
                    if (batch.BootId != caps.BootId) { Fail("主控板已重启（BOOT_ID 变化）。"); return; }
                    foreach (var point in batch.Samples)
                        if (!Enum.IsDefined(typeof(BoardStage), point.Stage) || !Enum.IsDefined(typeof(BoardFault), point.Fault) ||
                            (point.Stage == BoardStage.FaultLatched) != (point.Fault != BoardFault.None))
                            throw new IOException("板卡状态或故障码无效。");
                    var notify=ControlLost;
                    if(notify!=null)
                        foreach(var point in batch.Samples)
                            if(point.Stage==BoardStage.Complete || point.Fault!=BoardFault.None) notify();
                    received=Stopwatch.GetTimestamp();
                    latestSampleAt=clock.ElapsedMilliseconds;
                    foreach(var s in batch.Samples){
                        recent[acquired++ % recent.Length]=new Observation{Sample=s,Owner=batch.RunId,ReceivedMs=latestSampleAt};
                        angle.Add(received,unchecked(s.TickMs-s.AngleAgeMs),s.AngleMilliDegrees/1000d,s.AngleAgeMs);
                        torque.Add(received,unchecked(s.TickMs-s.TorqueAgeMs),s.TorqueMilliNm/1000d,s.TorqueAgeMs);
                        current.Add(received,unchecked(s.TickMs-s.MotorAgeMs),s.MotorCurrentMilliA/1000d,s.MotorAgeMs);
                        voltage.Add(received,unchecked(s.TickMs-s.DacAgeMs),s.DacMeasuredMilliV/1000d,s.DacAgeMs);
                    }
                    latest = batch.Samples[batch.Samples.Length - 1];
                    latestRunId = batch.RunId;
                    bool positionStatus = batch.IsPosition || frame.Message == BoardMessage.EventAlarm ||
                        latest.Value.Stage == BoardStage.Complete || latest.Value.Stage == BoardStage.FaultLatched;
                    bool matchesRun = runId != 0 && batch.RunId == runId && (!positionRun || positionStatus);
                    bool pendingPosition = positionRequestRunId != 0 && !PositionRequestCanceled &&
                        batch.RunId == positionRequestRunId && positionStatus;
                    if (matchesRun) lastTelemetry = latestSampleAt;
                    if (starting || pendingPosition || (matchesRun && queueRunTelemetry))
                    {
                        if (telemetry.Count == 512) { Fail("板卡遥测消费积压，运行观察中止。"); return; }
                        telemetry.Enqueue(batch);
                        Monitor.PulseAll(gate);
                    }
                    return;
                }
                if (frame.Message == BoardMessage.Ack || frame.Message == BoardMessage.Nack)
                {
                    BoardReply reply = BoardReply.Decode(frame);
                    if (reply.BootId != caps.BootId) { Fail("主控板已重启（BOOT_ID 变化）。"); return; }
                    if ((reply.Request == BoardMessage.StreamSetpoint || reply.Request == BoardMessage.LiveCommand) && reply.Status != BoardStatus.Ok)
                    {
                        streamRejection = reply.Request + " 给定被板卡拒绝 · " + reply.Status;
                        Monitor.PulseAll(gate);
                        return;
                    }
                    if (pending == null || response != null || pending.Sequence != frame.Sequence || reply.Request != pending.Message) return;
                    if (reply.Request == BoardMessage.PositionCommand)
                    {
                        if (PositionRequestCanceled) return;
                        if (reply.Status == BoardStatus.Ok)
                        {
                            if (reply.RunId == 0 || reply.RunId != positionRequestRunId)
                                throw new IOException("位置指令确认的 RUN_ID 与请求不一致。");
                            if (!positionRun)
                            {
                                runId = reply.RunId;
                                positionRun = queueRunTelemetry = true;
                                heartbeatSequence = 0;
                                nextHeartbeat = lastTelemetry = clock.ElapsedMilliseconds;
                            }
                        }
                    }
                    if (starting && reply.Status == BoardStatus.Ok)
                    {
                        if (reply.RunId == 0) throw new IOException("启动确认缺少 RUN_ID。");
                        runId = reply.RunId;
                        queueRunTelemetry = true;
                        heartbeatSequence = 0;
                        nextHeartbeat = lastTelemetry = clock.ElapsedMilliseconds;
                    }
                }
                else
                {
                    if (pending == null || pending.Sequence != frame.Sequence) return;
                    bool expectedCaps = frame.Message == BoardMessage.Caps && pending.Message == BoardMessage.GetCaps;
                    bool expectedFeatures = frame.Message == BoardMessage.Features && pending.Message == BoardMessage.GetFeatures;
                    bool expectedRecipe = frame.Message == BoardMessage.SavedRecipe && pending.Message == BoardMessage.GetSavedRecipe;
                    bool expectedParams = frame.Message == BoardMessage.Params && pending.Message == BoardMessage.GetParams;
                    bool expectedAngle = frame.Message == BoardMessage.Angle && pending.Message == BoardMessage.GetAngle;
                    bool expectedRange = frame.Message == BoardMessage.PhaseRange && pending.Message == BoardMessage.GetPhaseRange;
                    if (!expectedCaps && !expectedFeatures && !expectedRecipe && !expectedParams && !expectedAngle && !expectedRange) return;
                }
                response = frame;
                outbound = null;
                Monitor.PulseAll(gate);
            }
        }

        private void WriteLoop()
        {
            try
            {
                while (true)
                {
                    byte[] bytes;
                    BoardFrame queuedPosition = null;
                    lock (gate)
                    {
                        if (disposed || failure != null) return;
                        long now = clock.ElapsedMilliseconds;
                        if (runId != 0 && now - lastTelemetry >= BoardProtocol.HeartbeatTimeoutMs)
                        {
                            Fail("板卡运行遥测超时。");
                            return;
                        }
                        if (runId != 0 && now >= nextHeartbeat)
                        {
                            bytes = BoardProtocol.Encode(new BoardHeartbeat { BootId = caps.BootId, RunId = runId }.Encode(heartbeatSequence++));
                            nextHeartbeat = now + BoardProtocol.HeartbeatMs;
                        }
                        else if (outbound != null)
                        {
                            bytes = outbound;
                            outbound = null;
                            if (pending != null && pending.Message == BoardMessage.PositionCommand) queuedPosition = pending;
                        }
                        else { Monitor.Wait(gate, 10); continue; }
                    }
                    lock (writeGate)
                    {
                        if (queuedPosition != null)
                        {
                            lock (gate)
                                if (disposed || failure != null || pending != queuedPosition || PositionRequestCanceled || response != null)
                                    continue;
                        }
                        link.Write(bytes);
                    }
                }
            }
            catch (Exception error) { Fail("板卡写入中断 · " + error.Message); }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                Monitor.PulseAll(gate);
            }
            try { link.Dispose(); }
            finally { reader.Join(500); writer.Join(500); }
        }
    }
}
