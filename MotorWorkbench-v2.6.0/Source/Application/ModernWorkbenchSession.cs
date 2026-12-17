using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    internal sealed class ModernWorkbenchSession : IDisposable
    {
        enum Activity { None, Trial, Calibration, Debug }

        readonly object gate = new object();
        readonly object connectionGate = new object();
        readonly BoardActivityCoordinator coordinator = new BoardActivityCoordinator();
        readonly ModernDeviceSettings deviceSettings = new ModernDeviceSettings();
        readonly string url;
        readonly Thread telemetryThread;
        volatile bool disposed;
        bool transitioning;

        // This lock only publishes the current target. Never perform I/O or wait for a lease under it.
        readonly object routeGate = new object();
        volatile int emergencyEpoch;
        volatile int emergencyRequests;
        H723Connection board;
        const string Latched = "急停已锁存 · 请核对机械静止和残余载荷，排除危险后在「设备与安全」点击「清故障」复位。";
        void RequireConnection(Dictionary<string,object> request)
        {
            if (board==null || board.Failure!=null || transitioning ||
                Request.Str(request,"connectionId","")!=connectionId.ToString() ||
                Request.Str(request,"bootId","")!=board.Features.BootId.ToString())
                throw new InvalidOperationException("缺少连接编号或板卡连接已变更，请重新读取 connectionId 和 bootId。");
        }
        long connectionId;
        string transport = "none", portName = "";
        readonly BenchPlans plans=new BenchPlans();
        string activePreset { get { return plans.Name; } }
        string completedTrialId="";
        string status = "就绪 · 请选择串口或虚拟 H723 板卡连接", lastError = "";
        BoardStopResult lastStop = BoardStopResult.NotStarted;
        string motionBlock = "";
        SessionEnvelope envelope;
        void Revoke()
        {
            if(envelope!=null) envelope.Revoke();
            if(board!=null) board.OnControlLost(null);
            envelope=null;
        }
        void RefreshEnvelope()
        {
            if(envelope!=null && (!envelope.Valid || board==null)) Revoke();
        }

        // Called under gate at submission. A revoked grant must never become an unrestricted run.
        SessionEnvelope AgentGrant(string token)
        {
            if (token == null) return null;
            RefreshEnvelope();
            if (envelope == null || token != envelope.Token)
                throw new InvalidOperationException("自动化托管已变更、到期或撤销，请重新核对授权。");
            return envelope;
        }
        string runId = "";
        BoardActivityCoordinator.Lease active;
        Activity activity;
        TrialRun trial;
        BrakeCalibrationRunner calibration = new BrakeCalibrationRunner();

        volatile ManualDrive manual = new ManualDrive();

        public readonly ModernRunJournal Journal = new ModernRunJournal();

        public ModernWorkbenchSession(string url)
        {
            this.url = url;
            if (plans.LoadError!=null) lastError=plans.LoadError;
            try { ProfileBackup.Capture(); }
            catch (Exception error) { lastError+=" 升级前配置快照未完成 · "+error.Message; }
            telemetryThread = new Thread(PollTelemetry) { IsBackground = true, Name = "MWB-Telemetry" };
            telemetryThread.Start();
        }

        public static string[] AvailablePorts()
        {
            try { return SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch { return new string[0]; }
        }

        internal object ImportProducts(Dictionary<string,object> request)
        {
            lock(gate)
            {
                if (activity!=Activity.None) throw new InvalidOperationException("活动进行中，请结束后更新产品库。");
                return ProductCatalog.Import(request);
            }
        }
        internal object RestorePreset(Dictionary<string,object> request)
        {
            lock(gate)
            {
                if (activity!=Activity.None) throw new InvalidOperationException("活动进行中，请结束后恢复方案。");
                var old=PlanRevisions.Load(Request.Str(request,"revision",""));
                old.Name=Request.Str(request,"name","").Trim();
                if(WorkbenchPresets.LoadAll().Any(p=>string.Equals(p.Name,old.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("请使用新的方案名称，原方案将保留。");
                if(old.setup.context!=null) old.setup.context.Resolve(120,1,null);
                WorkbenchPresets.SaveOrUpdate(old);
                plans.Select(old.Name);
                calibration=new BrakeCalibrationRunner();
                return new {ok=true,activePreset};
            }
        }

        internal object Bench(Dictionary<string,object> req){
            lock(gate){
                if(req!=null && (Request.Bool(req,"save",false)||Request.Bool(req,"measure",false)) && activity!=Activity.None)
                    throw new InvalidOperationException("活动进行中，请结束后修改装夹。");
                var t=plans.Current;
                if(req!=null&&req.ContainsKey("context"))t=JointModuleProfile.Json.ConvertToType<Transmission>(req["context"]);
                if(req!=null&&Request.Bool(req,"measure",false)){
                    var value=req["measured"];
                    JointModuleProfile.Measure(Request.Str(req,"measureId",t.moduleId),value==null?(double?)null:Convert.ToDouble(value));
                }
                bool same=t.SameFixture(plans.Current) && (req==null||!Request.Bool(req,"newFixture",false));
                t.calibratedKtNmPerA=same?plans.Current.calibratedKtNmPerA:null;
                t.presetName=same?plans.Name:"";
                if(req!=null && Request.Bool(req,"newFixture",false) && Request.Bool(req,"save",false) && t.moduleId=="custom")
                    t.fixtureId=Guid.NewGuid().ToString("N");
                var result=t.Resolve(req==null?120:Request.Dbl(req,"period",120),req==null?1:Request.Dbl(req,"fraction",1),
                    req!=null&&req.ContainsKey("peak")?(double?)Request.Dbl(req,"peak",0):null,
                    req!=null&&req.ContainsKey("frozen")?JointModuleProfile.Json.ConvertToType<Transmission.Imported>(req["frozen"]):null);
                if(req!=null&&Request.Bool(req,"save",false) && (Request.Bool(req,"newFixture",false)||!t.SameFixture(plans.Current))){
                    plans.Edit(t,Request.Bool(req,"newFixture",false));
                    calibration=new BrakeCalibrationRunner();
                }
                return new {ok=true,bench=result,auxEncoder=aux==null?null:aux.View()};
            }
        }
        FlangeEncoder aux;
        internal Func<string,byte,FlangeEncoder> OpenEncoder=(name,mode)=>new FlangeEncoder(name,mode,null);
        DateTime monitorUntil, nextAngle;
        public void Monitor(){lock(gate)monitorUntil=DateTime.UtcNow.AddSeconds(3);}
        public object Auxiliary(string action,Dictionary<string,object> req){
            lock(gate){
                if(action=="zero"){if(aux==null)throw new IOException("辅助编码器未连接");aux.Zero();}
                else if(action=="connect"||action=="disconnect"){
                    string name=Request.Str(req,"port","").Trim();
                    int mode=action!="connect"?1:(int)Request.Encoded(req,"vescMode",1,4);
                    if(action=="connect"&&(name==""||name.Equals(portName,StringComparison.OrdinalIgnoreCase)||!(mode==1||mode==2||mode==4)))throw new ArgumentException("请选择独立串口及模式 1、2 或 4");
                    var old=aux;aux=null;if(old!=null)old.Dispose();
                    if(action=="connect")aux=OpenEncoder(name,(byte)mode);
                }else throw new ArgumentException("未知辅助通道操作");
                return new {ok=true};
            }
        }
        internal object Capabilities()
        {
            lock(gate)
            {
                RefreshEnvelope();
                bool connected=board!=null && board.Failure==null;
                BoardV2Params settings=null;
                if(connected && !transitioning && activity==Activity.None)
                    settings=WithBoard((b,id)=>b.ReadParams());
                return new {
                    ok=true,connected,connectionId=connected?(long?)connectionId:null,
                    bootId=connected?(uint?)board.Features.BootId:null,
                    firmware=connected?board.Features.Version:null,
                    simulated=connected?(bool?)board.IsVirtual:null,
                    periodMs=connected?(int?)board.PeriodMs:null,
                    modes=Enum.GetValues(typeof(H723Mode)).Cast<H723Mode>().Where(m=>connected && board.Supports(m))
                        .Select(m=>m.ToString()).ToArray(),
                    settings=settings==null?null:ModernDeviceSettings.SerializeParams(settings),
                    settingsStatus=!connected?"disconnected":settings==null?"busy":"readback",
                    effectiveVoltageV=settings==null?(double?)null:LimitReview.VoltageLimit(settings)*.001,
                    currentStepA=.01, speedLimitStepA=.1, positionLimitStepA=.1,
                    envelope, authorized=envelope!=null, agentSessionToken=envelope==null?null:envelope.Token, fixture=PlanFixture(null),
                    packageEndpoint="/api/experiments", stateEndpoint="/api/state",
                    requestFields=new[]{"id","digest","values","simulate","checkOnly","connectionId","bootId"},
                    optionalLimits=new[]{"maxTorqueNm","maxCurrentA","maxVoltageV","ttlMinutes"}
                };
            }
        }

        public object Snapshot()
        {
            var ports = AvailablePorts();
            lock (gate)
            {
                RefreshEnvelope();
                var p = trial == null ? new RunProgress() : trial.Snapshot();
                string failure = board == null ? null : board.Failure;
                bool connected = board != null && failure == null;
                if (failure != null) calibration.InvalidateVerification();
                var c = calibration.Snapshot();
                bool running = activity == Activity.Trial;
                return new
                {
                    ok = true, envelope, authorized=envelope!=null, activity=activity.ToString(), version = "3.0.0", url, connected, transport, port = portName, ports,
                    connectionId = !connected ? (long?)null : connectionId,
                    bootId = !connected ? (uint?)null : board.Features.BootId,
                    firmware = board == null ? "" : board.Features.Version,
                    modeMask = board == null ? 0 : (int)board.Features.ModeMask,
                    periodMs = board == null ? 5 : board.PeriodMs,
                    supportsStall = board != null && board.Supports(H723Mode.StallTorque),
                    auxEncoder=aux==null?null:aux.View(),channels=board==null?null:board.Channels(),activePreset, running, previewMode = trial != null && trial.Preview,
                    analysisStatus = trial == null ? "" : trial.Summary, hasReport = trial != null && trial.Report.Length != 0,
                    calibrating = activity == Activity.Calibration, debugging = activity == Activity.Debug,
                    debugSpeedRpm=manual.Speed, debugCurrentA=manual.Current, debugDacMv=(int)manual.Voltage,
                    status = failure ?? (running && lastStop.State != BoardStopState.Unconfirmed ? p.Message : status),
                    runId, completedTrialId, lastError = failure ?? lastError, motionBlock, archivePath = trial == null ? "" : trial.Folder, latest = Journal.Latest, historyCount = Journal.Count,
                    stopResult = lastStop.State.ToString(), stopConfirmed = lastStop.Confirmed, stopMessage = lastStop.Message,
                    runElapsedS = Math.Round(p.ElapsedS, 2), runTotalS = Math.Round(p.TotalS, 2),
                    runStepIndex = p.StepIndex, runRound = p.Round, globalRound = p.GlobalRound, groupRound = p.GroupRound, runGroupName = p.GroupName, runStepName = p.StepName,
                    lockStage = running ? p.LockStage : null, lockedBrakeV = running ? p.LockedV : null,
                    lockedTargetNm = running ? p.TargetNm : null, lockElapsedS = running ? Math.Round(p.LockElapsedS, 2) : 0,
                    lockTimeoutS = running ? p.LockTimeoutS : null,
                    calFit=c.Fit,scannedAt=c.ScannedAt, scanId=c.ScanId, calStopReason=c.StopReason, scanCurve=c.Curve, calMessage = failure ?? c.Message, calProgress = c.Progress, calPoints = c.Points, calVerify = c.Verification
                };
            }
        }

        public object HandleConnect(Dictionary<string, object> req)
        {
            string kind = Request.Str(req, "transport", "h723-virtual");
            string port = Request.Str(req, "port", "COM13");
            TransitionBoard(() =>
            {
                var next = H723Connection.Open(kind == "h723-virtual" ? "virtual" : port);
                try { if (next.IsVirtual && !next.ReadParams().LoadedFromFlash) TrialRun.ConfigureVirtualBrake(next, true); }
                catch { next.Dispose(); throw; }
                return next;
            }, kind, port);
            return Snapshot();
        }

        public object HandleDisconnect()
        {
            TransitionBoard(null, "none", "");
            return Snapshot();
        }

        void TransitionBoard(Func<H723Connection> open, string kind, string port)
        {
            lock (connectionGate)
            {
                H723Connection previous;
                int epoch;
                lock (gate)
                {
                    lock (routeGate)
                    {
                        if (emergencyRequests!=0) throw new IOException("急停正在确认，暂不能切换板卡。");
                        epoch=emergencyEpoch;
                        previous=board;
                    }
                    transitioning = true;
                    Revoke();
                }
                try
                {
                    var result = coordinator.StopAndWait(previous);
                    if (coordinator.Current != null || result.State==BoardStopState.Unconfirmed ||
                        (previous!=null && (!result.Confirmed || previous.Inhibited)))
                    {
                        lock (gate) if (previous!=null && !previous.Inhibited) motionBlock=RecoveryMessage(result.Message);
                        throw new IOException("旧板卡停机或活动收尾未确认，已保留原连接和运行结果。"+result.Message);
                    }
                    lock (gate)
                    {
                        lock (routeGate)
                        {
                            if (epoch!=emergencyEpoch) throw new IOException("急停已打断换板。");
                            board = null;
                        }
                        calibration=new BrakeCalibrationRunner();
                        transport = "none";
                        portName = "";
                        Journal.Publish(null);
                        SetStatus("已断开连接", result, lastError);
                    }
                    if (previous != null)
                    {
                        try { previous.Dispose(); }
                        catch (Exception ex)
                        {
                            lock (gate) SetStatus("已断开连接 · 关闭链路异常", result, ex.Message);
                        }
                    }
                    if (open == null) return;

                    var next = open();
                    string blocked = "";
                    try { next.ConfirmIdle(); }
                    catch (Exception ex) { blocked = RecoveryMessage(ex.Message); }
                    lock (gate)
                    {
                        bool interrupted;
                        lock (routeGate)
                        {
                            interrupted=epoch!=emergencyEpoch;
                            if (!interrupted) board=next;
                        }
                        if (interrupted) { next.Dispose(); throw new IOException("急停已打断新连接。"); }
                        motionBlock = blocked;
                        connectionId++;
                        transport = kind;
                        portName = next.IsVirtual ? "虚拟 H723 (v" + next.Features.Version + ")" : port;
                        status = string.Format("已连接 {0} · 固件 v{1} · {2} ms", portName, next.Features.Version, next.PeriodMs);
                        lastError = "";
                        lastStop = BoardStopResult.NotStarted;
                        var sample = next.Latest;
                        if (sample.HasValue) Journal.Publish(ModernRunJournal.ToSample(sample.Value, 0, 0, 0, -1, 0));
                    }
                }
                finally { lock (gate) transitioning = false; }
            }
        }

        public object HandleEstop()
        {
            H723Connection target;
            lock (routeGate)
            {
                emergencyEpoch++;
                emergencyRequests++;
                target=board;
            }
            try
            {
                string failure=null;
                // Dispatch before taking the application lock, revoking grants or waiting for workers.
                try { if (target!=null) target.SendEmergencyStop(); }
                catch (Exception ex) { failure=ex.Message; }
                lock (gate) Revoke();
                var lease=coordinator.Current;
                if (lease!=null) lease.Cancel();
                if (target!=null)
                {
                    try { target.ConfirmEmergencyStop(); failure=null; }
                    catch (Exception ex)
                    {
                        try { target.SendEmergencyStop(); target.ConfirmEmergencyStop(); failure=null; }
                        catch (Exception retry) { failure=(failure??ex.Message)+" · "+retry.Message; }
                    }
                }
                var finished=lease==null ? BoardStopResult.NotStarted : lease.CancelAndWait();
                lock (gate)
                {
                    if (target!=null)
                    {
                        lastStop=failure==null ? new BoardStopResult(BoardStopState.Confirmed,Latched)
                            : BoardStopResult.Unconfirmed("急停锁存未确认 · "+failure);
                        status=motionBlock=lastStop.Message;
                        lastError=failure??(lease!=null&&!lease.IsComplete ? finished.Message : "");
                    }
                    else SetStatus("未连接板卡 · 已请求取消本地活动",finished,null);
                }
            }
            finally { lock (routeGate) emergencyRequests--; }
            return Snapshot();
        }

        BoardActivityCoordinator.Lease Acquire(bool required = true, bool useBoard = true)
        {
            if (disposed || transitioning || emergencyRequests!=0)
                throw new InvalidOperationException("正在切换连接或停机，请等待收尾完成。");
            if (active != null)
                throw new InvalidOperationException("板卡活动进行中，请等待收尾完成。");
            if (required && board == null) throw new InvalidOperationException("请先连接 H723 串口或虚拟板卡。");
            return coordinator.Acquire(useBoard ? board : null);
        }

        BoardActivityCoordinator.Lease Start(Activity kind, string message, bool preview = false)
        {
            if (!preview && motionBlock.Length != 0) throw new InvalidOperationException(motionBlock);
            var lease = Acquire(!preview, !preview);
            active = lease;
            if (kind == Activity.Trial) runId = Guid.NewGuid().ToString("N");
            activity = kind;
            lastError = "";
            lastStop = BoardStopResult.NotStarted;
            status = message;
            return lease;
        }

        static string RecoveryMessage(string reason)
        {
            return "实机启动受限 · 板卡未确认 Idle 且无故障。请核对现场与连接，排除故障后按需清故障，再用停止确认或重新连接核验。原因 · " + reason;
        }

        void SetStatus(string message, BoardStopResult result, string error)
        {
            lastStop = result;
            if (result.State == BoardStopState.Unconfirmed) motionBlock = RecoveryMessage(result.Message);
            lastError = error ?? "";
            status = result.State == BoardStopState.NotStarted ? message : message + " · " + result.Message;
        }

        void EndActivity(BoardActivityCoordinator.Lease lease, BoardStopResult result, string message, string error)
        {
            lock (gate)
            {
                if (!ReferenceEquals(active, lease)) return;
                if (result.Confirmed && ReferenceEquals(lease.Board, board) && board!=null && !board.Inhibited) motionBlock = "";
                if (activity == Activity.Calibration && (error != null || lease.Token.IsCancellationRequested))
                    calibration.Finish(error == null ? message : message + " · " + error);
                if(result.State==BoardStopState.Unconfirmed) Revoke();
                active = null;
                activity = Activity.None;
                if (board==null || !board.Inhibited) SetStatus(message, result, error);
            }
        }

        internal object StopRunById(string id)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("停止需要当前运行编号");
            return Stop(Activity.Trial,"试验已停止",id);
        }

        object Stop(Activity kind, string message, string expectedId = null)
        {
            BoardActivityCoordinator.Lease lease;
            lock (gate)
            {
                if (expectedId != null && (activity != kind || expectedId != runId))
                    throw new InvalidOperationException("运行编号已变化或活动已结束，未停止其他试验");
                lease = activity == kind ? active : null;
            }
            var result = lease == null ? BoardStopResult.NotStarted : lease.CancelAndWait();
            if (lease != null && !lease.IsComplete)
                lock (gate) { if (ReferenceEquals(active, lease)) SetStatus("正在停止", result, null); }
            return new { ok = true, stopResult = result.State.ToString(), stopConfirmed = result.Confirmed, stopMessage = result.Message };
        }

        void RunWorker(BoardActivityCoordinator.Lease lease, Func<string> run, string cancelled, string failed, Action release = null,
            Action<BoardStopResult, string, string> archive = null)
        {
            string message = failed, error = null;
            try { message = run(); }
            catch (OperationCanceledException ex)
            {
                message = cancelled;
                if (!lease.Token.IsCancellationRequested) error = ex.Message;
            }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                RunSupervisor.Finish(gate, lease, error, release, (result, failure) =>
                    EndActivity(lease, result, failure == null ? message : message + " · " + failure, failure),
                    (result, failure) => { if (archive != null) archive(result, message, failure); });
            }
        }

        T WithBoard<T>(Func<H723Connection, long, T> use, bool required = true)
        {
            BoardActivityCoordinator.Lease lease;
            long id;
            lock (gate) { lease = Acquire(required); id = connectionId; }
            try
            {
                lease.Token.ThrowIfCancellationRequested();
                return use(lease.Board, id);
            }
            finally { lease.Complete(); }
        }

        public object HandleClearFault()
        {
            int requestedAt=emergencyEpoch;
            return WithBoard((b, id) =>
            {
                b.ClearFault(()=>emergencyRequests==0 && requestedAt==emergencyEpoch);
                lock (gate)
                {
                    if (b.Inhibited || emergencyRequests!=0) throw new IOException("急停已打断复位");
                    lastError=motionBlock="";
                    SetStatus("故障已清除",BoardStopResult.Idle,null);
                }
                return Snapshot();
            });
        }

        public object HandleZeroTorque()
        {
            return WithBoard((b, id) =>
            {
                lock(gate) calibration.InvalidateVerification();
                b.ZeroTorque();
                var p = b.ReadParams();
                lock (gate) status = string.Format("DYN-200 调零完成 · 零偏 {0} mN·m", p.DynZeroMilliNm);
                return new { ok = true, dynZeroMilliNm = p.DynZeroMilliNm, dynDecimals = (int)p.DynDecimals, state = Snapshot() };
            });
        }

        public object HandlePhaseRange()
        {
            return WithBoard((b, id) =>
            {
                var r = b.PhaseRange();
                return new { ok = true, minA = Math.Round(r.MinMilliA / 1000.0, 3), maxA = Math.Round(r.MaxMilliA / 1000.0, 3), ageMs = (int)r.AgeMs };
            });
        }

        public object HandleGetParams() { return WithBoard(deviceSettings.Read); }

        public object HandleSetParams(Dictionary<string, object> req)
        {
            return WithBoard((b, id) =>
            {
                var saved = deviceSettings.Write(b, id, req, () => {
                    lock(gate) {
                        if(req.ContainsKey("dynSign")||req.ContainsKey("dynDecimals")||Request.Bool(req,"restore",false)) calibration=new BrakeCalibrationRunner();
                        else calibration.InvalidateVerification();
                    }
                });
                lock (gate) status = Request.Bool(req, "persist", false) ? "上电默认值已提交 · 运行值已核对" : "临时应用 · 运行值已核对";
                return saved;
            });
        }

        readonly object debugGate = new object();
        long lastPress, heldPress, debugCursor;
        uint? debugFirstTick;

        public object HandleDebug(Dictionary<string, object> req)
        {
            // Serialize press/release through completion. A release can arrive before its own press.
            lock (debugGate)
            {
                bool hold = Request.Bool(req,"holdMode",false);
                bool heartbeat = Request.Bool(req,"heartbeat",false);
                bool enabled = Request.Bool(req,"active",false);
                long press = hold ? Request.Encoded(req,"pressId",1,9007199254740991L) : 0;
                if (hold)
                {
                    lock (gate)
                    {
                        if (board==null || Request.Str(req,"connectionId","")!=connectionId.ToString() ||
                            Request.Str(req,"bootId","")!=board.Features.BootId.ToString()) return Snapshot();
                        if (heartbeat)
                        {
                            if (enabled && press==heldPress && activity==Activity.Debug && !active.Token.IsCancellationRequested)
                                manual=manual.Renew();
                            return Snapshot();
                        }
                        if (enabled && press<=lastPress) return Snapshot();
                        lastPress=Math.Max(lastPress,press);
                        if (!enabled && press!=heldPress) return Snapshot();
                    }
                }
                else if (heartbeat) throw new ArgumentException("点动续期需要按下编号");
                var result=ApplyDebug(req);
                heldPress=enabled ? press : 0;
                return result;
            }
        }

        object ApplyDebug(Dictionary<string,object> req)
        {
            if (!Request.Bool(req, "active", false))
            {
                Stop(Activity.Debug, "手动调试已停止");
                return Snapshot();
            }
            H723Connection current;
            ManualDrive prior;
            lock (gate)
            {
                current=board; prior=manual;
                if (req.ContainsKey("connectionId") || req.ContainsKey("bootId")) RequireConnection(req);
                if (Request.Bool(req,"holdMode",false) && Request.Str(req,"connectionId","")!=connectionId.ToString())
                    return Snapshot();
            }
            var next=prior.Update(req,current);
            lock (gate)
            {
                if (current!=board || prior!=manual) throw new InvalidOperationException("连接或调试指令已变化，请重新操作");
                bool start=activity!=Activity.Debug;
                if (start && Request.Bool(req,"heartbeat",false)) throw new InvalidOperationException("点动已结束，心跳不能重新启动，请重新操作");
                var lease=start ? Start(Activity.Debug,"正在启动手动调试") : active;
                lease.Token.ThrowIfCancellationRequested();
                if (start) { debugCursor=current.Cursor; debugFirstTick=null; }
                manual=next;
                status=next.Message;
                if (start) Task.Run(()=>RunWorker(lease,()=>ManualDrive.Run(lease,()=>manual),"手动调试已停止","手动调试异常停止"));
            }
            return Snapshot();
        }

        void PollTelemetry()
        {
            var clock = Stopwatch.StartNew();
            var rows=new List<BoardSession.Observation>();
            while (!disposed)
            {
                Thread.Sleep(40);
                lock (gate)
                {
                    RefreshEnvelope();
                    if (board == null || activity == Activity.Trial || activity == Activity.Calibration) continue;
                    if(activity==Activity.None && board.Supports(H723Mode.Position) && DateTime.UtcNow<monitorUntil && DateTime.UtcNow>=nextAngle){
                        nextAngle=DateTime.UtcNow.AddMilliseconds(200);
                        try{WithBoard((b,id)=>{b.PollAngle();return true;});}catch(Exception ex){status="空闲测角 · "+ex.Message;}
                    }
                    if (activity==Activity.Debug)
                    {
                        long now;
                        try { board.ReadSince(ref debugCursor,rows,out now); }
                        catch (IOException ex) { lastError=ex.Message; debugCursor=board.Cursor; continue; }
                        foreach (var row in rows)
                        {
                            if (!debugFirstTick.HasValue) debugFirstTick=row.Sample.TickMs;
                            double elapsed=unchecked(row.Sample.TickMs-debugFirstTick.Value)*.001;
                            Journal.Publish(ModernRunJournal.ToSample(row.Sample,elapsed,0,manual.Speed,-1,0),false,true);
                        }
                    }
                    else
                    {
                        var sample=board.Latest;
                        if (sample.HasValue) Journal.Publish(ModernRunJournal.ToSample(sample.Value,clock.Elapsed.TotalSeconds,0,0,-1,0));
                    }
                }
            }
        }

        internal byte[] ReadReport(string expectedId=null)
        {
            string path;
            lock (gate)
            {
                if (expectedId!=null && expectedId!=runId)
                    throw new InvalidOperationException("试验编号已变化，请刷新报告");
                path = trial == null ? "" : trial.Report;
            }
            if (path.Length == 0) throw new InvalidOperationException("暂无报告");
            return File.ReadAllBytes(path);
        }

        internal object Grant(Dictionary<string,object> request)
        {
            lock(gate)
            {
                if(Request.Bool(request,"revoke",false)) Revoke();
                else
                {
                    RequireConnection(request);
                    if (board.Inhibited || emergencyRequests!=0 || motionBlock.Length!=0) throw new InvalidOperationException("请先确认板卡安全状态");
                    var next=new SessionEnvelope(request);
                    Revoke();
                    board.OnControlLost(next.Revoke);
                    envelope=next;
                }
                return new {ok=true,envelope};
            }
        }

        internal object ConnectAutomation(Dictionary<string,object> request,SessionEnvelope startup)
        {
            string port=Request.Str(request,"port","").Trim();
            if(port=="") throw new ArgumentException("请指定板卡串口或 virtual");
            lock(connectionGate)
            {
                lock(gate) if(board!=null && board.Failure==null && (board.IsVirtual?port=="virtual":portName==port)) return Snapshot();
                if(startup!=null) startup.Require();
                request["transport"]=port=="virtual"?"h723-virtual":"h723";
                HandleConnect(request);
                lock(gate)
                {
                    if(startup!=null) { startup.Require(); board.OnControlLost(startup.Revoke); envelope=startup; }
                    return Snapshot();
                }
            }
        }

        internal TrialRun CompileExperiment(Dictionary<string,object> request)
        {
            var run=ExperimentCommands.Compile(request,()=>PlanFixture(request));
            object snapshot;
            if(run.Bench==null && request.TryGetValue("bench",out snapshot))run.Bench=snapshot as Dictionary<string,object>;
            lock(gate){
                var cycle=run as TorqueCycleRun;
                if(cycle!=null&&!run.Preview&&board!=null&&!board.IsVirtual&&aux!=null)cycle.Use(aux);
            }
            return run;
        }

        internal object StartAutomation(Dictionary<string,object> request, string agentSession=null)
        {
            lock(gate)
            {
                RefreshEnvelope();
                if(envelope==null) throw new InvalidOperationException("自动化托管未开启、已到期或已撤销");
                RequireConnection(request);
                request["simulate"]=false;
                var run=CompileExperiment(request);
                run.Envelope=AgentGrant(agentSession) ?? envelope;
                return Submit(run);
            }
        }

        public object ReviewPlan(Dictionary<string,object> request)
        {
            return Inspect(FreePlan(request),false);
        }

        object Inspect(TrialRun run, bool package)
        {
            if (package && run.Preview)
            {
                using (var demo=run.OpenPreviewBoard(true))
                {
                    return new {ok=true,review=run.Review(demo,demo.ReadParams())};
                }
            }
            return WithBoard((b,id)=>{
                var settings=b.ReadParams();
                lock (gate)
                {
                    var review=run.Review(b,settings);
                    if (motionBlock.Length!=0) review.errors.Add(motionBlock);
                    return new {ok=true,connectionId=id,bootId=b.Features.BootId,review};
                }
            });
        }

        internal object Experiment(Dictionary<string,object> request,bool inspect)
        {
            var run=CompileExperiment(request);
            if (inspect)
            {
                if(!run.Preview && Request.Bool(request,"automation",false))
                {
                    lock(gate)
                    {
                        RefreshEnvelope();
                        run.Envelope=envelope;
                    }
                }
                return Inspect(run,true);
            }
            lock (gate)
            {
                if (!run.Preview) RequireConnection(request);
                if(!run.Preview && board.IsVirtual)
                    throw new InvalidOperationException("请连接所选实机板卡，或切换到离线演练");
                return Submit(run);
            }
        }

        internal Dictionary<string,object> ActiveFixture()
        {
            var t=plans.Current;
            t.presetName=plans.Name;
            var json=JointModuleProfile.Json;
            return json.Deserialize<Dictionary<string,object>>(json.Serialize(t.Resolve(120,1,null)));
        }

        Dictionary<string,object> PlanFixture(Dictionary<string,object> request)
        {
            lock(gate)
            {
                var snapshot=ActiveFixture();
                string key=(string)snapshot["fixtureKey"];
                if(request!=null && request.ContainsKey("fixtureKey") && Request.Str(request,"fixtureKey","")!=key)
                    throw new InvalidOperationException("装夹已经改变，请刷新后重新核对本次计划。");
                var drive=(Dictionary<string,object>)snapshot["transmission"];
                if(board!=null && board.IsVirtual)
                {
                    var selected=AxisEvidence.Active(key,"motor",true);
                    if(selected!=null)
                    {
                        drive["measurement"]=selected;
                        drive["effectiveKt"]=selected["kt"];
                        drive["origin"]="虚拟板双向堵转实测";
                    }
                }
                return snapshot;
            }
        }

        internal object PreviewPlan(Dictionary<string,object> request)
        {
            return TrialPlanCompiler.Compile(request,true,PlanFixture(request)).BuildPreview(Request.Str(request,"focusGroupId",""));
        }

        ModernTrialExecutor FreePlan(Dictionary<string,object> request)
        {
            return new ModernTrialExecutor(request,false,PlanFixture(request));
        }

        public object HandleRunStart(Dictionary<string,object> request, string agentSession=null)
        {
            lock(gate)
            {
                var run=FreePlan(request);
                if (!run.Preview) RequireConnection(request);
                if (!run.Preview) run.Envelope=AgentGrant(agentSession);
                return Submit(run);
            }
        }

        object Submit(TrialRun run)
        {
            lock (gate)
            {
                if(!run.Preview && run.Package!=null)
                    WithBoard((b,key)=>{run.Review(b,b.ReadParams()).Require(); return true;});
                if (run.Bench!=null)
                    run.Bench=JointModuleProfile.Json.Deserialize<Dictionary<string,object>>(JointModuleProfile.Json.Serialize(run.Bench));
                var fixture=run.Preview ? null : VirtualFixture();
                var lease=Start(Activity.Trial,"试验准备中",run.Preview);
                string id=runId;
                trial=run;
                string sourcePlan=run.Bench!=null && run.Bench.ContainsKey("presetName")
                    ? Request.Str(run.Bench,"presetName","") : activePreset;
                Journal.Begin(sourcePlan,run.Preview ? "离线演练 · 虚拟 H723" : portName,id);
                Task.Run(()=>RunWorker(lease,()=>{
                    if (fixture!=null) lease.Board.Simulate(fixture);
                    return run.Run(lease,Journal,id);
                },
                    "试验已停止","试验异常停止",run.Release,
                    (stop,message,error)=>{
                        run.Finish(stop,message,error,lease.Token);
                        if(stop.Confirmed && error==null && !lease.Token.IsCancellationRequested && run.Report.Length!=0)
                            lock(gate) completedTrialId=id;
                    }));
                return new {ok=true,runId=id,totalS=Math.Round(run.Snapshot().TotalS,2)};
            }
        }

        internal void UpdateArchivePath(string oldPath, string newPath)
        {
            lock (gate)
            {
                if (trial != null && !string.IsNullOrEmpty(trial.Folder) &&
                    string.Equals(trial.Folder.TrimEnd('\\', '/'), (oldPath ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(newPath))
                    {
                        trial.Folder = "";
                        trial.Report = "";
                    }
                    else
                    {
                        string prev = trial.Folder.TrimEnd('\\', '/');
                        string next = newPath.TrimEnd('\\', '/');
                        trial.Folder = next;
                        if (!string.IsNullOrEmpty(trial.Report) && trial.Report.StartsWith(prev, StringComparison.OrdinalIgnoreCase))
                            trial.Report = next + trial.Report.Substring(prev.Length);
                    }
                }
            }
        }

        public object HandleRunStop() { return Stop(Activity.Trial, "试验已停止"); }

        // Freeze a virtual plant at launch. Loading a local plan never issues a board command.
        Action<VirtualBoard> VirtualFixture()
        {
            if (board==null || !board.IsVirtual) return null;
            var t=JointModuleProfile.Json.Deserialize<Transmission>(plans.Current.Identity());
            t.Resolve(120,1,null);
            double gain=t.effectiveKt??VirtualBoard.DefaultCalibrationKtNmPerA;
            double brake=t.brakeRatedNm>0 ? t.brakeRatedNm.Value/10.0 : VirtualBoard.BrakeMilliNmPerMilliV;
            return v=>v.ConfigureCalibrationFixture(gain,VirtualBoard.DefaultCalibrationIdleA,brake);
        }

        public object HandleCalibrateStart(Dictionary<string, object> req, string agentSession=null)
        {
            BoardActivityCoordinator.Lease lease;
            Action<VirtualBoard> fixture;
            var runner = new BrakeCalibrationRunner();
            runner.Finish("正在初始化自动扫点...");
            lock (gate)
            {
                fixture=VirtualFixture();
                runner.Fixture=JointModuleProfile.Json.Deserialize<Transmission>(plans.Current.Identity());
                runner.ConnectionId=connectionId;
                var grant=AgentGrant(agentSession);
                if (grant!=null) RequireConnection(req);
                lease = Start(Activity.Calibration, "标定扫描进行中");
                if (grant!=null) lease.Board.ValidateCommand=grant.Check;
                calibration = runner;
            }
            Task.Run(() => RunWorker(lease, () => {
                if (fixture!=null) lease.Board.Simulate(fixture);
                return runner.Scan(lease,req,Journal);
            }, "标定已取消", "标定失败", () => lease.Board.ValidateCommand=null));
            return new { ok = true };
        }

        public object HandleCalibrateStop() { return Stop(Activity.Calibration, "标定已取消"); }

        internal object Identification(Dictionary<string,object> req)
        {
            lock(gate)
            {
                var identity=plans.Current.Identity();
                bool simulated=board!=null && board.IsVirtual;
                if(Request.Bool(req,"select",false))
                {
                    if(activity!=Activity.None || Request.Str(req,"fixtureKey","")!=identity ||
                        simulated!=Request.Bool(req,"simulation",false))throw new InvalidOperationException("装夹、连接或活动已变更。");
                    AxisEvidence.Select(identity,Request.Str(req,"kind",""),simulated,Request.Str(req,"at",""),Request.Bool(req,"clear",false));
                    calibration.InvalidateVerification();
                }
                return new {ok=true,fixtureKey=identity,records=AxisEvidence.View(identity,simulated)};
            }
        }

        public object HandleCalibrateVerify(Dictionary<string, object> req, string agentSession=null)
        {
            BoardActivityCoordinator.Lease lease;
            BrakeCalibrationRunner runner;
            Action<VirtualBoard> fixture;
            lock (gate)
            {
                fixture=VirtualFixture();
                if(req.ContainsKey("identify") && (Request.Str(req,"connectionId","")!=connectionId.ToString() ||
                    Request.Str(req,"fixtureKey","")!=plans.Current.Identity() ||
                    !new[]{"motor","dynamic"}.Contains(Request.Str(req,"identify",""))))
                    throw new InvalidOperationException("辨识类型、板卡连接或装夹已变化。");
                var grant=AgentGrant(agentSession);
                if (grant!=null) RequireConnection(req);
                lease = Start(Activity.Calibration,req.ContainsKey("identify")?"抱闸双向辨识":"正在校验闭环");
                if (grant!=null) lease.Board.ValidateCommand=grant.Check;
                runner = calibration;
                runner.ConnectionId=connectionId;
                runner.InvalidateVerification();
            }
            string error = null;
            BoardStopResult stop = BoardStopResult.NotStarted;
            object result;
            try {
                if (fixture!=null) lease.Board.Simulate(fixture);
                result = req.ContainsKey("identify") ? LockedAxis.Run(lease,req,Journal,Request.Str(req,"fixtureKey","")) : runner.Verify(lease, req);
            }
            catch (Exception ex) { error = ex.Message; throw; }
            finally
            {
                stop = RunSupervisor.Finish(gate, lease, error, () => lease.Board.ValidateCommand=null, (resultStop, failure) => {
                    if (!resultStop.Confirmed || failure!=null) runner.InvalidateVerification();
                    EndActivity(lease, resultStop, failure == null ? runner.Snapshot().Message : "闭环验证失败", failure);
                });
            }
            if (!stop.Confirmed) throw new IOException(stop.Message);
            if(req.ContainsKey("identify"))
            {
                lock(gate)AxisEvidence.Record(Request.Str(req,"fixtureKey",""),Request.Str(req,"identify",""),lease.Board.IsVirtual,result,req);
                return new {ok=true,measurement=result};
            }
            return result;
        }

        public object GetPresets()
        {
            lock (gate) return new { presets=SerializePresets(WorkbenchPresets.LoadAll()), activePreset };
        }

        public object HandleSavePreset(Dictionary<string, object> req)
        {
            if (Request.Str(req,"source","")=="board")
                return WithBoard((b,id)=>{
                    if (Request.Str(req,"connectionId","")!=id.ToString() || Request.Str(req,"bootId","")!=b.Features.BootId.ToString())
                        throw new ArgumentException("板卡连接已变化，请重新读取运行表。");
                    return SaveLocal(req,b.ReadParams());
                });
            return SaveLocal(req,null);
        }

        object SaveLocal(Dictionary<string,object> req,BoardV2Params running)
        {
            lock(gate){
                var all=plans.Save(req,calibration,running);
                calibration=new BrakeCalibrationRunner();
                return new {ok=true,presets=SerializePresets(all),activePreset};
            }
        }

        public object HandleApplyPreset(Dictionary<string, object> req)
        {
            lock(gate){
                var preset=plans.Select(Request.Str(req,"name",""));
                calibration=new BrakeCalibrationRunner();
                status="本机台架方案 · "+activePreset+" · 板卡未改变";
                return new {ok=true,activePreset,preset=SerializePreset(preset)};
            }
        }

        public object HandleDeletePreset(string name)
        {
            lock (gate)
            {
                string previous=activePreset;
                var all = plans.Delete(name);
                if (previous!=activePreset) calibration=new BrakeCalibrationRunner();
                return new { ok = true, presets = SerializePresets(all), activePreset };
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { TransitionBoard(null, "none", ""); }
            catch (IOException)
            {
                // Process teardown cannot transfer ownership to another board.
                var current=board;
                if (current!=null) try { current.Dispose(); } catch (IOException) { }
            }
            telemetryThread.Join(250); if(aux!=null)aux.Dispose();
        }

        static object[] SerializePresets(List<BenchPreset> list) { return list.Select(SerializePreset).ToArray(); }

        static Dictionary<string, object> SerializePreset(BenchPreset p)
        {
            return new Dictionary<string, object>
            {
                { "calibratedAt", p.CalibratedAt }, { "calibrationSource", p.CalibrationSource }, { "name", p.Name },
                { "note", p.Note }, { "context",p.setup.context }, { "dynSign",p.setup.dynSign },
                { "calFit",p.setup.calFit },{ "speedRpm",p.setup.speedRpm },{ "bidirectional",p.setup.bidirectional },
                { "maxMv",p.setup.maxMv },{ "stepMv",p.setup.stepMv },{ "verifyTargetNm",p.setup.verifyTargetNm },
                { "dynDecimals", (int)p.DynDecimals },
                { "maxTorqueNm", p.MaxTorqueNm },
                { "maxCurrentA", p.MaxCurrentA },
                { "dacLimitMv", (int)p.DacLimitMilliV },
                { "kpX100", (int)p.KpX100 },
                { "kiX100", (int)p.KiX100 },
                { "kdX100", (int)p.KdX100 },
                { "updatedAt", p.UpdatedAt },
                { "feedforward", (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt => new Dictionary<string, object> {
                    { "torqueMnm", (int)pt.TorqueMilliNm }, { "mv", (int)pt.MilliV }
                }).ToArray() }
            };
        }

    }
}
