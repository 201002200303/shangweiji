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
    internal sealed partial class ModernWorkbenchSession : IDisposable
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

        H723Connection board;
        long connectionId;
        string transport = "none", portName = "", activePreset = "小电机+小磁粉制动器";
        string status = "就绪 · 请选择串口或虚拟 H723 板卡连接", lastError = "";
        BoardStopResult lastStop = BoardStopResult.NotStarted;
        string motionBlock = "";
        string archivePath = "";
        string runId = "";
        BoardActivityCoordinator.Lease active;
        Activity activity;
        ModernTrialExecutor trial;
        BrakeCalibrationRunner calibration = new BrakeCalibrationRunner();

        double debugSpeedRpm, debugCurrentA = 1, debugTargetAngleDeg;
        ushort debugDacMv;
        string debugMode = "speed";
        bool debugHoldMode;
        long debugLastBeatTicks;

        public readonly ModernRunJournal Journal = new ModernRunJournal();

        public ModernWorkbenchSession(string url)
        {
            this.url = url;
            telemetryThread = new Thread(PollTelemetry) { IsBackground = true, Name = "MWB-Telemetry" };
            telemetryThread.Start();
        }

        public static string[] AvailablePorts()
        {
            try { return SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch { return new string[0]; }
        }

        public object Snapshot()
        {
            var ports = AvailablePorts();
            lock (gate)
            {
                var p = trial == null ? packageProgress ?? new ModernTrialExecutor.Progress() : trial.Snapshot();
                var c = calibration.Snapshot();
                bool running = activity == Activity.Trial;
                return new
                {
                    ok = true, version = "1.2.0", url, connected = board != null, transport, port = portName, ports,
                    connectionId = board == null ? (long?)null : connectionId,
                    bootId = board == null ? (uint?)null : board.Features.BootId,
                    firmware = board == null ? "" : board.Features.Version,
                    modeMask = board == null ? 0 : (int)board.Features.ModeMask,
                    periodMs = board == null ? 5 : board.PeriodMs,
                    supportsStall = board != null && board.Supports(H723Mode.StallTorque),
                    activePreset, running, previewMode = trial != null ? trial.Preview : packageSimulation,
                    analysisStatus, hasReport = reportFile.Length != 0,
                    calibrating = activity == Activity.Calibration, debugging = activity == Activity.Debug,
                    debugSpeedRpm, debugCurrentA, debugDacMv = (int)debugDacMv,
                    status = running && lastStop.State != BoardStopState.Unconfirmed ? p.Message : status,
                    runId, lastError, motionBlock, archivePath, latest = Journal.Latest, historyCount = Journal.Count,
                    stopResult = lastStop.State.ToString(), stopConfirmed = lastStop.Confirmed, stopMessage = lastStop.Message,
                    runElapsedS = Math.Round(p.ElapsedS, 2), runTotalS = Math.Round(p.TotalS, 2),
                    runStepIndex = p.StepIndex, runRound = p.Round, globalRound = p.GlobalRound, groupRound = p.GroupRound, runGroupName = p.GroupName, runStepName = p.StepName,
                    lockStage = running ? p.LockStage : null, lockedBrakeV = running ? p.LockedV : null,
                    lockedTargetNm = running ? p.TargetNm : null, lockElapsedS = running ? Math.Round(p.LockElapsedS, 2) : 0,
                    lockTimeoutS = running ? p.LockTimeoutS : null,
                    calMessage = c.Message, calProgress = c.Progress, calPoints = c.Points, calVerify = c.Verification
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
                try { if (next.IsVirtual) ConfigureVirtualBrake(next, true); }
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
                lock (gate) { transitioning = true; previous = board; grant = null; verifiedSetup = null; }
                try
                {
                    var result = coordinator.StopAndWait(previous);
                    if (coordinator.Current != null)
                        throw new IOException("旧板卡活动尚未收尾，稍后重试连接操作。");
                    lock (gate)
                    {
                        board = null;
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
                        board = next;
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
            lock (connectionGate)
            {
                H723Connection current;
                lock (gate) { transitioning = true; current = board; grant = null; verifiedSetup = null; }
                try
                {
                    var result = coordinator.StopAndWait(current);
                    lock (gate)
                    {
                        if (result.Confirmed) motionBlock = "";
                        SetStatus("已请求急停", result, lastError);
                    }
                }
                finally { lock (gate) transitioning = false; }
            }
            return Snapshot();
        }

        BoardActivityCoordinator.Lease Acquire(bool required = true, bool useBoard = true)
        {
            if (disposed || transitioning)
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
            grant = null;
            if (kind == Activity.Trial) runId = Guid.NewGuid().ToString("N");
            else verifiedSetup = null;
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
                if (result.Confirmed && ReferenceEquals(lease.Board, board)) motionBlock = "";
                if (activity == Activity.Calibration && (error != null || lease.Token.IsCancellationRequested))
                    calibration.Finish(error == null ? message : message + " · " + error);
                active = null;
                activity = Activity.None;
                SetStatus(message, result, error);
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
            return WithBoard((b, id) =>
            {
                b.ClearFault();
                lock (gate) { lastError = ""; status = "故障已清除"; }
                return Snapshot();
            });
        }

        public object HandleZeroTorque()
        {
            return WithBoard((b, id) =>
            {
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
                var saved = deviceSettings.Write(b, id, req);
                lock (gate) status = Request.Bool(req, "persist", true) ? "设备参数已写入 Flash 并校验通过" : "设备参数已应用到 RAM";
                return saved;
            });
        }

        public object HandleDebug(Dictionary<string, object> req)
        {
            if (!Request.Bool(req, "active", false))
            {
                Stop(Activity.Debug, "手动调试已停止");
                return Snapshot();
            }
            string mode = Request.Str(req, "mode", "speed").Trim().ToLowerInvariant();
            if (mode != "speed" && mode != "current" && mode != "position") throw new ArgumentException("未知调试模式 · " + mode);
            bool holdMode = Request.Bool(req, "holdMode", false);
            bool isHeartbeat = Request.Bool(req, "heartbeat", false);
            double deltaDeg = Request.Dbl(req, "positionDeltaDeg", 0);
            double? posTarget = null;
            if (mode == "position" && !isHeartbeat)
            {
                H723Connection currentBoard;
                lock (gate) currentBoard = board;
                if (currentBoard == null) throw new InvalidOperationException("请先连接 H723 串口或虚拟板卡。");
                var latest = currentBoard.Latest;
                double baseDeg = (latest.HasValue && latest.Value.AngleAgeMs <= 250)
                    ? latest.Value.AngleMilliDegrees / 1000.0
                    : currentBoard.ReadAngleMilliDegrees() / 1000.0;
                posTarget = baseDeg + DebugRange(deltaDeg,-3600,3600,"位置增量 °");
            }
            double requestedSpeed = DebugRange(Request.Dbl(req,"speedRpm",0),-500,500,"转速 rpm");
            double requestedCurrent = Request.Dbl(req,"currentA",1);
            if (Math.Abs(requestedCurrent)>100 && !Request.Bool(req,"allowAboveLegacyLimit",false))
                throw new ArgumentException("手动调试请求 "+requestedCurrent+" A。旧版会截到 100 A。请在设备与安全页核对后明确允许超过旧值，或修改请求。");
            requestedCurrent = mode == "current" ? DebugRange(requestedCurrent,-327.684,327.674,"ENCOS 直接电流 A") :
                DebugRange(requestedCurrent,mode == "position" ? .2 : .1,mode == "position" ? 409.5 : 6553.5,"限流 A");
            double requestedVoltage = DebugRange(Request.Dbl(req,"dacV",0),0,10,"OUT1 V");
            lock (gate)
            {
                var lease = activity == Activity.Debug ? active : null;
                bool start = lease == null;
                if (start && isHeartbeat) throw new InvalidOperationException("点动已结束，心跳不能重新启动，请重新操作");
                if (start) lease = Start(Activity.Debug, "正在启动手动调试");
                lease.Token.ThrowIfCancellationRequested();
                debugMode = mode;
                debugHoldMode = holdMode;
                debugLastBeatTicks = Stopwatch.GetTimestamp();
                debugSpeedRpm = requestedSpeed;
                debugCurrentA = requestedCurrent;
                debugDacMv = (ushort)Math.Round(requestedVoltage * 1000);
                if (posTarget.HasValue)
                    debugTargetAngleDeg = posTarget.Value;
                if (mode == "position")
                    status = string.Format("位置微调中 · Δ{0:+0.##;-0.##;0}° ({1:0.#} rpm · {2:0.##} A · OUT1 {3:0.##} V)",
                        deltaDeg, Math.Abs(debugSpeedRpm), debugCurrentA, debugDacMv / 1000.0);
                else if (mode == "current")
                    status = string.Format("{0} · 恒流 {1:+0.##;-0.##;0} A · OUT1 {2:0.##} V",
                        holdMode ? "长按恒流点动中" : "手动恒流调试中", debugCurrentA, debugDacMv / 1000.0);
                else
                    status = string.Format("{0} · {1:+0.#;-0.#;0} rpm · {2:0.##} A · OUT1 {3:0.##} V",
                        holdMode ? "长按点动中" : "手动调试中", debugSpeedRpm, debugCurrentA, debugDacMv / 1000.0);
                if (start) Task.Run(() => RunWorker(lease, () => DebugLoop(lease), "手动调试已停止", "手动调试异常停止"));
            }
            return Snapshot();
        }

        static double DebugRange(double value, double min, double max, string field)
        {
            if (!(value >= min && value <= max))
                throw new ArgumentException(string.Format("手动调试 · {0} 输入 {1}，范围 {2} 至 {3}，请修改调试参数。",field,value,min,max));
            return value;
        }

        string DebugLoop(BoardActivityCoordinator.Lease lease)
        {
            var limits = lease.Board.ReadParams();
            uint owner = lease.BeginRun();
            long holdTimeoutTicks = (long)(Stopwatch.Frequency * 0.45);
            while (!lease.Token.IsCancellationRequested)
            {
                double speed, current, targetAngle;
                ushort mv;
                string mode;
                bool hold;
                long lastBeat;
                lock (gate)
                {
                    speed = debugSpeedRpm;
                    current = debugCurrentA;
                    targetAngle = debugTargetAngleDeg;
                    mv = debugDacMv;
                    mode = debugMode;
                    hold = debugHoldMode;
                    lastBeat = debugLastBeatTicks;
                }
                if (hold && (Stopwatch.GetTimestamp() - lastBeat) > holdTimeoutTicks)
                    return "点动松开已自动停止";

                DebugRange(Math.Abs(current),0,limits.MotorLimitMilliA/1000.0,"板卡读回相电流幅值 A");
                DebugRange(mv/1000.0,0,LimitReview.VoltageLimit(limits)/1000.0,"板卡读回 OUT1 V");
                if (mode == "current")
                {
                    lease.Board.Send(owner, new H723Setpoint
                    {
                        Mode = H723Mode.Current,
                        CurrentA = current,
                        BrakeDirect = true,
                        BrakeDirectMv = mv
                    });
                }
                else if (mode == "position")
                {
                    lease.Board.Send(owner, new H723Setpoint
                    {
                        Mode = H723Mode.Position,
                        AngleDegrees = targetAngle,
                        SpeedLimitRpm = Math.Max(1.0, Math.Abs(speed)),
                        CurrentA = Math.Max(0.2, Math.Abs(current)),
                        BrakeDirect = true,
                        BrakeDirectMv = mv
                    });
                }
                else
                {
                    lease.Board.SendDebug(owner, speed, Math.Max(0.1, Math.Abs(current)), mv);
                }
                lease.Token.WaitHandle.WaitOne(25);
            }
            return "手动调试已停止";
        }

        void PollTelemetry()
        {
            var clock = Stopwatch.StartNew();
            while (!disposed)
            {
                Thread.Sleep(40);
                lock (gate)
                {
                    if (board == null || activity == Activity.Trial || activity == Activity.Calibration) continue;
                    var sample = board.Latest;
                    if (sample.HasValue)
                        Journal.Publish(ModernRunJournal.ToSample(sample.Value, clock.Elapsed.TotalSeconds, 0,
                            activity == Activity.Debug ? debugSpeedRpm : 0, -1, 0), false, activity == Activity.Debug);
                }
            }
        }

        public object ReviewPlan(Dictionary<string, object> req)
        {
            var plan = TrialPlanCompiler.Compile(req);
            return WithBoard((b, id) => {
                var review = LimitReview.Inspect(plan, b, b.ReadParams());
                lock (gate) if (motionBlock.Length != 0) review.errors.Add(motionBlock);
                return new { ok = true, connectionId = id, review };
            });
        }

        public object HandleRunStart(Dictionary<string, object> req, bool package = false)
        {
            var plan = TrialPlanCompiler.Compile(req);
            BoardActivityCoordinator.Lease lease;
            var executor = new ModernTrialExecutor(plan, Journal);
            string id;
            lock (gate)
            {
                lease = Start(Activity.Trial, "试验准备中", plan.PreviewOnly);
                id=runId;
                trial = executor;
                packageProgress = null;
                reportFile = analysisStatus = "";
                verifiedSetup = null;
                archivePath = "";
                Journal.Begin(activePreset, plan.PreviewOnly ? "离线演练 · 虚拟 H723" : portName);
            }
            Task.Run(() =>
            {
                H723Connection simulation = null;
                H723Connection source = null;
                RunArchive archive = null;
                RunWorker(lease, () =>
                {
                    if (plan.PreviewOnly)
                    {
                        lease.Token.ThrowIfCancellationRequested();
                        simulation = H723Connection.OpenVirtual(5, false);
                        ConfigureVirtualBrake(simulation, false);
                    }
                    source = simulation ?? lease.Board;
                    archive = new RunArchive(RunArchive.Root, req, source);
                    lock (gate) archivePath = archive.Folder;
                    source.Capture = archive;
                    archive.Event("run",new {runId=id});
                    VerifyGrantedSettings(req,source);
                    return executor.Execute(lease, source);
                }, "试验已停止", "试验异常停止", () => {
                    if (source != null) source.Capture = null;
                    if (simulation != null) simulation.Dispose();
                }, (stop, message, error) => {
                    if (archive != null) archive.Finish(stop, message, error);
                    if (package && archive != null && stop.Confirmed && error == null && !lease.Token.IsCancellationRequested)
                    {
                        string folder=Path.Combine(archive.Folder,"results","segments");
                        try
                        {
                            object criteria;
                            req.TryGetValue("stability",out criteria);
                            string summary=SegmentAnalysis.Save(folder,Journal,plan,criteria as Dictionary<string,object>);
                            lock(gate) { reportFile=Path.Combine(folder,"report.html"); analysisStatus=summary; }
                        }
                        catch(Exception ex)
                        {
                            lock(gate) analysisStatus="分段分析失败 · "+ex.Message;
                            File.WriteAllText(Path.Combine(archive.Folder,"analysis-error.txt"),ex.ToString());
                        }
                    }
                });
            });
            return new { ok = true, runId=id, totalS = Math.Round(plan.TotalS, 2) };
        }

        public object HandleRunStop() { return Stop(Activity.Trial, "试验已停止"); }

        public object HandleCalibrateStart(Dictionary<string, object> req)
        {
            BoardActivityCoordinator.Lease lease;
            var runner = new BrakeCalibrationRunner();
            runner.Finish("正在初始化自动扫点...");
            lock (gate)
            {
                lease = Start(Activity.Calibration, "标定扫描进行中");
                calibration = runner;
            }
            Task.Run(() => RunWorker(lease, () => runner.Scan(lease, req, Journal), "标定已取消", "标定失败"));
            return new { ok = true };
        }

        public object HandleCalibrateStop() { return Stop(Activity.Calibration, "标定已取消"); }

        public object HandleCalibrateVerify(Dictionary<string, object> req)
        {
            BoardActivityCoordinator.Lease lease;
            BrakeCalibrationRunner runner;
            lock (gate)
            {
                lease = Start(Activity.Calibration, "正在校验闭环");
                runner = calibration;
            }
            string error = null;
            BoardStopResult stop = BoardStopResult.NotStarted;
            object result;
            try { result = runner.Verify(lease, req); }
            catch (Exception ex) { error = ex.Message; throw; }
            finally
            {
                stop = RunSupervisor.Finish(gate, lease, error, null, (resultStop, failure) =>
                    EndActivity(lease, resultStop, failure == null ? runner.Snapshot().Message : "闭环验证失败", failure));
            }
            if (!stop.Confirmed) throw new IOException(stop.Message);
            return result;
        }

        public object GetPresets()
        {
            var presets = SerializePresets(WorkbenchPresets.LoadAll());
            lock (gate) return new { presets, activePreset };
        }

        public object HandleSavePreset(Dictionary<string, object> req)
        {
            var preset = new BenchPreset
            {
                Name = Request.Str(req, "name", "未命名台架"), Note = Request.Str(req, "note", ""),
                DynDecimals = (byte)Math.Max(0, Math.Min(3, Request.Int(req, "dynDecimals", 3))),
                MaxTorqueNm = Request.Dbl(req, "maxTorqueNm", 2.8), MaxCurrentA = Request.Dbl(req, "maxCurrentA", 1),
                DacLimitMilliV = (ushort)Math.Max(0, Math.Min(10000, Request.Int(req, "dacLimitMv", 0))),
                KpX100 = (uint)Math.Max(0, Request.Int(req, "kpX100", 4000)),
                KiX100 = (uint)Math.Max(0, Request.Int(req, "kiX100", 20000)),
                KdX100 = (uint)Math.Max(0, Request.Int(req, "kdX100", 50)),
                Feedforward = Request.ParseFeedforward(req.ContainsKey("feedforward") ? req["feedforward"] : null) ?? new FeedforwardPoint[0]
            };
            return WithBoard((b, id) =>
            {
                if (b != null && Request.Bool(req, "applyToBoard", false)) ApplyPresetToBoard(b, preset);
                var all = WorkbenchPresets.SaveOrUpdate(preset);
                lock (gate) { activePreset = preset.Name; return new { ok = true, presets = SerializePresets(all), activePreset }; }
            }, false);
        }

        public object HandleApplyPreset(Dictionary<string, object> req)
        {
            string name = Request.Str(req, "name", "");
            var preset = WorkbenchPresets.LoadAll().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (preset == null) throw new ArgumentException("未找到台架预设：" + name);
            return WithBoard((b, id) =>
            {
                if (b != null) ApplyPresetToBoard(b, preset);
                lock (gate)
                {
                    activePreset = preset.Name;
                    status = b != null ? "已切换预设并写入 Flash · " + preset.Name : "已选中预设 · " + preset.Name;
                    return new { ok = true, activePreset, preset = SerializePreset(preset) };
                }
            }, false);
        }

        public object HandleDeletePreset(string name)
        {
            lock (gate)
            {
                var all = WorkbenchPresets.Delete(name);
                activePreset = all.First().Name;
                return new { ok = true, presets = SerializePresets(all), activePreset };
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { TransitionBoard(null, "none", ""); }
            catch (IOException) { }
            telemetryThread.Join(250);
        }

        static void ConfigureVirtualBrake(H723Connection connection, bool persist)
        {
            var settings = connection.ReadParams().Clone();
            settings.DynDecimals = 3;
            // The real small-brake preset is calibrated for a different torque/voltage curve.
            ushort fullScale = settings.DacRangeMilliV;
            settings.Feedforward = new[] {
                new FeedforwardPoint(0, 0),
                new FeedforwardPoint((uint)(fullScale * VirtualBoard.BrakeMilliNmPerMilliV), fullScale)
            };
            connection.ApplyParams(settings, persist);
        }

        static void ApplyPresetToBoard(H723Connection b, BenchPreset preset)
        {
            var p = b.ReadParams().Clone();
            p.DynDecimals = preset.DynDecimals;
            p.DacLimitMilliV = preset.DacLimitMilliV;
            p.KpX100 = preset.KpX100;
            p.KiX100 = preset.KiX100;
            p.KdX100 = preset.KdX100;
            p.Feedforward = preset.Feedforward ?? new FeedforwardPoint[0];
            if (preset.MaxCurrentA > 0)
            {
                uint presetLimitMa = (uint)Math.Max(100, Math.Round(preset.MaxCurrentA * 1000.0));
                if (presetLimitMa > p.MotorLimitMilliA)
                    p.MotorLimitMilliA = presetLimitMa;
            }
            b.ApplyParams(p, true);
        }

        static object[] SerializePresets(List<BenchPreset> list) { return list.Select(SerializePreset).ToArray(); }

        static Dictionary<string, object> SerializePreset(BenchPreset p)
        {
            return new Dictionary<string, object>
            {
                { "name", p.Name },
                { "note", p.Note },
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
