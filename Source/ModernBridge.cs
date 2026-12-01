using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class ModernSampleDto
    {
        public double t;
        public double? angle;
        public double? speed;
        public double targetTorque;
        public double? torque;
        public double? phaseA;
        public double? outCmdV;
        public double? outMeasV;
        public double? busV;
        public double? busA;
        public double? busW;
        public double? ntcC;
        public double? motorC;
        public double motorCmd;
        public string stage;
        public double? lockedBrakeV;
        public string fault;
        public int stepIndex;
        public int round;
    }

    internal sealed class ModernBridge : IDisposable
    {
        readonly HttpListener listener = new HttpListener();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        readonly object gate = new object();
        readonly object historyGate = new object();
        readonly List<ModernSampleDto> history = new List<ModernSampleDto>(20000);
        readonly Queue<ModernSampleDto> liveQueue = new Queue<ModernSampleDto>(2048);
        readonly List<StreamWriter> sseClients = new List<StreamWriter>();

        H723Connection board;
        string transport = "none";
        string portName = "";
        string activePreset = "小电机+小磁粉制动器";
        string statusMessage = "就绪 · 请选择串口或虚拟 H723 板卡连接";
        string lastError = "";
        bool running;
        bool previewMode;
        bool calibrating;
        bool debugging;
        uint debugOwner;
        double debugSpeedRpm;
        double debugCurrentA = 1.0;
        ushort debugDacMv;

        CancellationTokenSource runCts;
        CancellationTokenSource calCts;
        Thread pollThread;
        Thread sseThread;
        volatile bool disposed;

        // Live calibration state
        string calMessage = "";
        double calProgress;
        readonly List<Dictionary<string, object>> calPoints = new List<Dictionary<string, object>>();
        Dictionary<string, object> calVerifyResult;

        // Latest snapshot for KPI strip
        ModernSampleDto latestSample;
        double runElapsedS;
        double runTotalS;
        int runStepIndex;
        int runRound;
        string runGroupName = "";
        string runStepName = "";
        string lockStage;
        double? lockedBrakeV, lockedTargetNm, lockTimeoutS;
        double lockElapsedS;

        public int Port { get; private set; }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port + "/"; } }

        public ModernBridge(int preferredPort = 0)
        {
            Port = preferredPort > 0 ? preferredPort : FindFreePort();
            listener.Prefixes.Add(BaseUrl);
            listener.Start();
            Task.Run((Func<Task>)AcceptLoop);
            pollThread = new Thread(TelemetryLoop) { IsBackground = true, Name = "MWB-Telemetry" };
            pollThread.Start();
            sseThread = new Thread(SseBroadcastLoop) { IsBackground = true, Name = "MWB-SSE" };
            sseThread.Start();
        }

        static int FindFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        async Task AcceptLoop()
        {
            while (!disposed && listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
                catch { break; }
                var _ = Task.Run(() => HandleRequest(ctx));
            }
        }

        void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
                ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET,POST,DELETE,OPTIONS";
                ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
                if (ctx.Request.HttpMethod == "OPTIONS")
                {
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                string path = ctx.Request.Url.AbsolutePath;
                if (path == "/" || path == "/index.html")
                {
                    ServeUiHtml(ctx);
                    return;
                }
                if (path == "/api/stream")
                {
                    ServeSse(ctx);
                    return;
                }
                if (path == "/api/export/csv")
                {
                    ServeCsv(ctx);
                    return;
                }
                if (path == "/api/export/html")
                {
                    ServeHtmlReport(ctx);
                    return;
                }

                object result;
                if (path == "/api/state" && ctx.Request.HttpMethod == "GET")
                    result = BuildStateSnapshot();
                else if (path == "/api/prefs" && ctx.Request.HttpMethod == "GET")
                    result = HandleGetPrefs();
                else if (path == "/api/prefs" && ctx.Request.HttpMethod == "POST")
                    result = HandleSetPrefs(ReadBody(ctx));
                else if (path == "/api/history" && ctx.Request.HttpMethod == "GET")
                    result = GetHistorySnapshot();
                else if (path == "/api/ports" && ctx.Request.HttpMethod == "GET")
                    result = new { ports = GetAvailablePorts() };
                else if (path == "/api/connect" && ctx.Request.HttpMethod == "POST")
                    result = HandleConnect(ReadBody(ctx));
                else if (path == "/api/disconnect" && ctx.Request.HttpMethod == "POST")
                    result = HandleDisconnect();
                else if (path == "/api/estop" && ctx.Request.HttpMethod == "POST")
                    result = HandleEstop();
                else if (path == "/api/clear-fault" && ctx.Request.HttpMethod == "POST")
                    result = HandleClearFault();
                else if (path == "/api/zero-torque" && ctx.Request.HttpMethod == "POST")
                    result = HandleZeroTorque();
                else if (path == "/api/phase-range" && ctx.Request.HttpMethod == "POST")
                    result = HandlePhaseRange();
                else if (path == "/api/params" && ctx.Request.HttpMethod == "GET")
                    result = HandleGetParams();
                else if (path == "/api/params" && ctx.Request.HttpMethod == "POST")
                    result = HandleSetParams(ReadBody(ctx));
                else if (path == "/api/debug" && ctx.Request.HttpMethod == "POST")
                    result = HandleDebug(ReadBody(ctx));
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "GET")
                    result = new { presets = SerializePresets(WorkbenchPresets.LoadAll()), activePreset };
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "POST")
                    result = HandleSavePreset(ReadBody(ctx));
                else if (path == "/api/presets/apply" && ctx.Request.HttpMethod == "POST")
                    result = HandleApplyPreset(ReadBody(ctx));
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "DELETE")
                    result = HandleDeletePreset(ctx.Request.QueryString["name"]);
                else if (path == "/api/calibrate/start" && ctx.Request.HttpMethod == "POST")
                    result = HandleCalibrateStart(ReadBody(ctx));
                else if (path == "/api/calibrate/stop" && ctx.Request.HttpMethod == "POST")
                    result = HandleCalibrateStop();
                else if (path == "/api/calibrate/verify" && ctx.Request.HttpMethod == "POST")
                    result = HandleCalibrateVerify(ReadBody(ctx));
                else if (path == "/api/run/start" && ctx.Request.HttpMethod == "POST")
                    result = HandleRunStart(ReadBody(ctx));
                else if (path == "/api/run/stop" && ctx.Request.HttpMethod == "POST")
                    result = HandleRunStop();
                else
                {
                    WriteJson(ctx, 404, new { ok = false, error = "Not Found: " + path });
                    return;
                }
                WriteJson(ctx, 200, result);
            }
            catch (Exception ex)
            {
                try { WriteJson(ctx, 400, new { ok = false, error = ex.Message }); } catch { }
            }
        }

        static string PrefsFilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MotorWorkbench");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "ui-prefs.json");
        }

        object HandleGetPrefs()
        {
            lock (gate)
            {
                try
                {
                    string path = PrefsFilePath();
                    if (File.Exists(path))
                    {
                        var parsed = json.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                        return new { ok = true, prefs = parsed };
                    }
                }
                catch { }
                return new { ok = true, prefs = new Dictionary<string, object>() };
            }
        }

        object HandleSetPrefs(Dictionary<string, object> req)
        {
            lock (gate)
            {
                string path = PrefsFilePath();
                File.WriteAllText(path, json.Serialize(req ?? new Dictionary<string, object>()), Encoding.UTF8);
                return new { ok = true, prefs = req };
            }
        }

        void ServeUiHtml(HttpListenerContext ctx)
        {
            byte[] bytes = LoadUiHtmlBytes();
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        static byte[] LoadUiHtmlBytes()
        {
            string devFile = Environment.GetEnvironmentVariable("MWB_UI_DEV_FILE");
            if (!string.IsNullOrEmpty(devFile) && File.Exists(devFile))
                return File.ReadAllBytes(devFile);
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream("MotorWorkbench.ui.html"))
            {
                if (s != null)
                {
                    using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
                }
            }
            string localDist = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web-ui", "dist", "index.html");
            if (File.Exists(localDist)) return File.ReadAllBytes(localDist);
            return Encoding.UTF8.GetBytes("<html><body style='background:#0b0f17;color:#e2e8f0;font-family:sans-serif;padding:32px'><h2>MotorWorkbench UI 资源未嵌入</h2><p>请运行 Source/build.ps1 重新构建。</p></body></html>");
        }

        void ServeSse(HttpListenerContext ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-cache";
            ctx.Response.SendChunked = true;
            var writer = new StreamWriter(ctx.Response.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
            lock (sseClients) sseClients.Add(writer);
            try
            {
                writer.Write("event: state\ndata: " + json.Serialize(BuildStateSnapshot()) + "\n\n");
                while (!disposed)
                {
                    Thread.Sleep(500);
                    lock (sseClients)
                    {
                        if (!sseClients.Contains(writer)) break;
                    }
                }
            }
            catch { }
            finally
            {
                lock (sseClients) sseClients.Remove(writer);
                try { writer.Dispose(); } catch { }
                try { ctx.Response.Close(); } catch { }
            }
        }

        void BroadcastEvent(string eventName, object payload)
        {
            string msg = "event: " + eventName + "\ndata: " + json.Serialize(payload) + "\n\n";
            List<StreamWriter> dead = null;
            lock (sseClients)
            {
                foreach (var w in sseClients)
                {
                    try { w.Write(msg); }
                    catch
                    {
                        if (dead == null) dead = new List<StreamWriter>();
                        dead.Add(w);
                    }
                }
                if (dead != null) foreach (var d in dead) sseClients.Remove(d);
            }
        }

        void SseBroadcastLoop()
        {
            int stateTicks = 0;
            while (!disposed)
            {
                Thread.Sleep(33); // ~30 Hz smooth UI updates carrying every 5 ms sample
                List<ModernSampleDto> batch = null;
                lock (historyGate)
                {
                    if (liveQueue.Count > 0)
                    {
                        batch = new List<ModernSampleDto>(Math.Min(liveQueue.Count, 200));
                        while (liveQueue.Count > 0 && batch.Count < 200)
                            batch.Add(liveQueue.Dequeue());
                    }
                }
                if (batch != null && batch.Count > 0)
                    BroadcastEvent("samples", batch);

                if (++stateTicks >= 10)
                {
                    stateTicks = 0;
                    BroadcastEvent("state", BuildStateSnapshot());
                }
            }
        }

        void TelemetryLoop()
        {
            var idleClock = Stopwatch.StartNew();
            while (!disposed)
            {
                Thread.Sleep(40);
                H723Connection b;
                bool isDebug;
                uint dOwner;
                double dRpm, dCur;
                ushort dMv;
                bool isRunning, isCal;
                lock (gate)
                {
                    b = board;
                    isDebug = debugging;
                    dOwner = debugOwner;
                    dRpm = debugSpeedRpm;
                    dCur = debugCurrentA;
                    dMv = debugDacMv;
                    isRunning = running;
                    isCal = calibrating;
                }
                if (b == null) continue;
                try
                {
                    if (isDebug && !isRunning && !isCal)
                    {
                        b.SendDebug(dOwner, dRpm, dCur, dMv);
                    }
                    if (!isRunning && b.Latest.HasValue)
                    {
                        var dto = ToDto(b.Latest.Value, idleClock.Elapsed.TotalSeconds, 0, isDebug ? dRpm : 0, -1, 0);
                        lock (gate) latestSample = dto;
                        if (isDebug)
                        {
                            lock (historyGate)
                            {
                                if (liveQueue.Count < 1000) liveQueue.Enqueue(dto);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        if (debugging) { debugging = false; lastError = ex.Message; }
                    }
                }
            }
        }

        static ModernSampleDto ToDto(BoardSample s, double t, double targetTorqueNm, double motorCmd, int stepIndex, int round)
        {
            bool hasBus = s.PowerAgeMs <= 200;
            double? busV = hasBus ? s.BusMilliV / 1000.0 : (double?)null;
            double? busA = hasBus ? s.BusCurrentMilliA / 1000.0 : (double?)null;
            double? busW = (busV.HasValue && busA.HasValue) ? Math.Round(busV.Value * busA.Value, 2) : (double?)null;
            return new ModernSampleDto
            {
                t = Math.Round(t, 4),
                angle = s.AngleAgeMs <= 250 ? Math.Round(s.AngleMilliDegrees / 1000.0, 3) : (double?)null,
                speed = s.MotorAgeMs <= 250 ? Math.Round(s.SpeedMilliRpm / 1000.0, 2) : (double?)null,
                targetTorque = Math.Round(targetTorqueNm, 4),
                torque = s.TorqueAgeMs <= 300 ? Math.Round(s.TorqueMilliNm / 1000.0, 4) : (double?)null,
                phaseA = s.MotorAgeMs <= 250 ? Math.Round(s.MotorCurrentMilliA / 1000.0, 3) : (double?)null,
                outCmdV = Math.Round(s.DacCommandMilliV / 1000.0, 3),
                outMeasV = s.DacAgeMs <= 250 ? Math.Round(s.DacMeasuredMilliV / 1000.0, 3) : (double?)null,
                busV = busV.HasValue ? Math.Round(busV.Value, 3) : (double?)null,
                busA = busA.HasValue ? Math.Round(busA.Value, 3) : (double?)null,
                busW = busW,
                ntcC = s.NtcAgeMs <= 300 ? Math.Round(s.NtcCentiC / 100.0, 2) : (double?)null,
                motorC = s.MotorAgeMs <= 250 ? Math.Round(s.MotorCentiC / 100.0, 2) : (double?)null,
                motorCmd = Math.Round(motorCmd, 3),
                stage = s.Stage.ToString(),
                fault = s.Fault.ToString(),
                stepIndex = stepIndex,
                round = round
            };
        }

        static string[] GetAvailablePorts()
        {
            try
            {
                return SerialPort.GetPortNames()
                    .OrderBy(p => p.Length)
                    .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch { return new string[0]; }
        }

        Dictionary<string, object> BuildStateSnapshot()
        {
            lock (gate)
            {
                int histCount;
                lock (historyGate) histCount = history.Count;
                var d = new Dictionary<string, object>
                {
                    { "ok", true },
                    { "version", "2.3.0" },
                    { "url", BaseUrl },
                    { "connected", board != null },
                    { "transport", transport },
                    { "port", portName },
                    { "ports", GetAvailablePorts() },
                    { "firmware", board != null ? board.Features.Version.ToString() : "" },
                    { "modeMask", board != null ? (int)board.Features.ModeMask : 0 },
                    { "periodMs", board != null ? board.PeriodMs : 5 },
                    { "supportsStall", board != null && board.Supports(H723Mode.StallTorque) },
                    { "activePreset", activePreset },
                    { "running", running },
                    { "previewMode", previewMode },
                    { "calibrating", calibrating },
                    { "debugging", debugging },
                    { "debugSpeedRpm", debugSpeedRpm },
                    { "debugCurrentA", debugCurrentA },
                    { "debugDacMv", (int)debugDacMv },
                    { "status", statusMessage },
                    { "lastError", lastError },
                    { "latest", latestSample },
                    { "runElapsedS", Math.Round(runElapsedS, 2) },
                    { "runTotalS", Math.Round(runTotalS, 2) },
                    { "runStepIndex", runStepIndex },
                    { "runRound", runRound },
                    { "runGroupName", runGroupName },
                    { "runStepName", runStepName },
                    { "lockStage", lockStage },
                    { "lockedBrakeV", lockedBrakeV },
                    { "lockedTargetNm", lockedTargetNm },
                    { "lockElapsedS", Math.Round(lockElapsedS, 2) },
                    { "lockTimeoutS", lockTimeoutS },
                    { "historyCount", histCount },
                    { "calMessage", calMessage },
                    { "calProgress", calProgress },
                    { "calPoints", calPoints.ToArray() },
                    { "calVerify", calVerifyResult }
                };
                return d;
            }
        }

        object GetHistorySnapshot()
        {
            lock (historyGate)
            {
                // Downsample cleanly if huge, else send all
                int n = history.Count;
                if (n <= 6000) return new { ok = true, samples = history.ToArray() };
                int stride = (n + 5999) / 6000;
                var list = new List<ModernSampleDto>(6000);
                for (int i = 0; i < n; i += stride) list.Add(history[i]);
                if (n > 0 && (n - 1) % stride != 0) list.Add(history[n - 1]);
                return new { ok = true, samples = list.ToArray() };
            }
        }

        object HandleConnect(Dictionary<string, object> req)
        {
            string kind = Str(req, "transport", "h723-virtual");
            string port = Str(req, "port", "COM13");
            HandleDisconnect();
            H723Connection next;
            if (kind == "h723-virtual")
            {
                next = H723Connection.Open("virtual");
                try { ConfigureVirtualBrake(next, true); }
                catch { next.Dispose(); throw; }
                port = "虚拟 H723 (v" + next.Features.Version + ")";
            }
            else
            {
                next = H723Connection.Open(port);
            }
            lock (gate)
            {
                board = next;
                transport = kind;
                portName = port;
                lastError = "";
                statusMessage = string.Format("已连接 {0} · 固件 v{1} · {2} ms", port, next.Features.Version, next.PeriodMs);
                if (next.Latest.HasValue)
                    latestSample = ToDto(next.Latest.Value, 0, 0, 0, -1, 0);
            }
            BroadcastEvent("state", BuildStateSnapshot());
            return BuildStateSnapshot();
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

        object HandleDisconnect()
        {
            StopAllActivity();
            H723Connection old;
            lock (gate)
            {
                old = board;
                board = null;
                transport = "none";
                portName = "";
                latestSample = null;
                statusMessage = "已断开连接";
            }
            if (old != null) { try { old.Dispose(); } catch { } }
            BroadcastEvent("state", BuildStateSnapshot());
            return BuildStateSnapshot();
        }

        void StopAllActivity()
        {
            CancellationTokenSource rCts, cCts;
            H723Connection b;
            uint dOwner;
            bool wasDebug;
            lock (gate)
            {
                rCts = runCts; runCts = null;
                cCts = calCts; calCts = null;
                wasDebug = debugging; debugging = false;
                dOwner = debugOwner;
                running = false; calibrating = false;
                ClearLockState();
                b = board;
            }
            try { if (rCts != null) rCts.Cancel(); } catch { }
            try { if (cCts != null) cCts.Cancel(); } catch { }
            if (b != null)
            {
                try { if (wasDebug) b.StopIfOwned(dOwner); else b.Stop(); } catch { }
            }
        }

        object HandleEstop()
        {
            StopAllActivity();
            lock (gate) statusMessage = "已执行急停 · 输出已归零";
            BroadcastEvent("state", BuildStateSnapshot());
            return BuildStateSnapshot();
        }

        object HandleClearFault()
        {
            var b = RequireBoard();
            b.ClearFault();
            Thread.Sleep(80);
            lock (gate)
            {
                lastError = "";
                statusMessage = "故障已清除";
            }
            BroadcastEvent("state", BuildStateSnapshot());
            return BuildStateSnapshot();
        }

        object HandleZeroTorque()
        {
            var b = RequireBoard();
            RequireIdle();
            b.ZeroTorque();
            Thread.Sleep(60);
            var p = b.ReadParams();
            lock (gate)
            {
                statusMessage = string.Format("DYN-200 调零完成 · 零偏 {0} mN·m", p.DynZeroMilliNm);
                if (b.Latest.HasValue) latestSample = ToDto(b.Latest.Value, 0, 0, 0, -1, 0);
            }
            BroadcastEvent("state", BuildStateSnapshot());
            return new { ok = true, dynZeroMilliNm = p.DynZeroMilliNm, dynDecimals = (int)p.DynDecimals, state = BuildStateSnapshot() };
        }

        object HandlePhaseRange()
        {
            var b = RequireBoard();
            RequireIdle();
            var r = b.PhaseRange();
            return new
            {
                ok = true,
                minA = Math.Round(r.MinMilliA / 1000.0, 3),
                maxA = Math.Round(r.MaxMilliA / 1000.0, 3),
                ageMs = (int)r.AgeMs
            };
        }

        object HandleGetParams()
        {
            var b = RequireBoard();
            var p = b.ReadParams();
            return new { ok = true, @params = SerializeParams(p) };
        }

        object HandleSetParams(Dictionary<string, object> req)
        {
            var b = RequireBoard();
            RequireIdle();
            bool persist = Bool(req, "persist", true);
            var p = b.ReadParams().Clone();
            if (req.ContainsKey("dynDecimals")) p.DynDecimals = (byte)Math.Max(0, Math.Min(3, Int(req, "dynDecimals", p.DynDecimals)));
            if (req.ContainsKey("dynSign")) p.DynSign = (sbyte)(Int(req, "dynSign", p.DynSign) < 0 ? -1 : 1);
            if (req.ContainsKey("motorLimitMa")) p.MotorLimitMilliA = (uint)Math.Max(100, Int(req, "motorLimitMa", (int)p.MotorLimitMilliA));
            if (req.ContainsKey("dacRangeMv")) p.DacRangeMilliV = (ushort)Math.Max(5000, Math.Min(10000, Int(req, "dacRangeMv", p.DacRangeMilliV)));
            if (req.ContainsKey("dacLimitMv")) p.DacLimitMilliV = (ushort)Math.Max(0, Math.Min(10000, Int(req, "dacLimitMv", p.DacLimitMilliV)));
            if (req.ContainsKey("dacMismatchMv")) p.DacMismatchMilliV = (ushort)Math.Max(0, Math.Min(10000, Int(req, "dacMismatchMv", p.DacMismatchMilliV)));
            if (req.ContainsKey("kpX100")) p.KpX100 = (uint)Math.Max(0, Int(req, "kpX100", (int)p.KpX100));
            if (req.ContainsKey("kiX100")) p.KiX100 = (uint)Math.Max(0, Int(req, "kiX100", (int)p.KiX100));
            if (req.ContainsKey("kdX100")) p.KdX100 = (uint)Math.Max(0, Int(req, "kdX100", (int)p.KdX100));
            if (req.ContainsKey("protectMask")) p.ProtectMask = (BoardProtectionMask)Int(req, "protectMask", (int)p.ProtectMask);
            if (req.ContainsKey("tripNm")) p.TripMilliNm = (uint)Math.Max(0, Math.Round(Dbl(req, "tripNm", p.TripMilliNm / 1000.0) * 1000));
            if (req.ContainsKey("motorTripC")) p.MotorTripCentiC = (short)Math.Round(Dbl(req, "motorTripC", p.MotorTripCentiC / 100.0) * 100);
            if (req.ContainsKey("ntcTripC")) p.NtcTripCentiC = (short)Math.Round(Dbl(req, "ntcTripC", p.NtcTripCentiC / 100.0) * 100);
            if (req.ContainsKey("busMinV")) p.BusMinMilliV = (uint)Math.Max(0, Math.Round(Dbl(req, "busMinV", p.BusMinMilliV / 1000.0) * 1000));
            if (req.ContainsKey("busMaxV")) p.BusMaxMilliV = (uint)Math.Max(0, Math.Round(Dbl(req, "busMaxV", p.BusMaxMilliV / 1000.0) * 1000));
            if (req.ContainsKey("busMaxA")) p.BusMaxMilliA = (uint)Math.Max(0, Math.Round(Dbl(req, "busMaxA", p.BusMaxMilliA / 1000.0) * 1000));
            if (req.ContainsKey("feedforward"))
            {
                var pts = ParseFeedforward(req["feedforward"]);
                if (pts != null) p.Feedforward = pts;
            }
            var saved = b.ApplyParams(p, persist);
            lock (gate) statusMessage = persist ? "设备参数已写入 Flash 并校验通过" : "设备参数已应用到 RAM";
            BroadcastEvent("state", BuildStateSnapshot());
            return new { ok = true, @params = SerializeParams(saved) };
        }

        object HandleDebug(Dictionary<string, object> req)
        {
            var b = RequireBoard();
            bool active = Bool(req, "active", false);
            lock (gate)
            {
                if (running || calibrating) throw new InvalidOperationException("试验或标定运行中，无法切换手动调试。");
                if (!active)
                {
                    if (debugging)
                    {
                        debugging = false;
                        b.StopIfOwned(debugOwner);
                        statusMessage = "手动调试已停止";
                    }
                }
                else
                {
                    debugSpeedRpm = Dbl(req, "speedRpm", 0);
                    debugCurrentA = Math.Max(0.1, Math.Min(30.0, Dbl(req, "currentA", 1.0)));
                    debugDacMv = (ushort)Math.Max(0, Math.Min(10000, Math.Round(Dbl(req, "dacV", 0) * 1000.0)));
                    if (!debugging)
                    {
                        debugOwner = b.BeginRun();
                        debugging = true;
                    }
                    b.SendDebug(debugOwner, debugSpeedRpm, debugCurrentA, debugDacMv);
                    statusMessage = string.Format("手动调试中 · {0:0.#} rpm · {1:0.##} A · OUT1 {2:0.##} V",
                        debugSpeedRpm, debugCurrentA, debugDacMv / 1000.0);
                }
            }
            BroadcastEvent("state", BuildStateSnapshot());
            return BuildStateSnapshot();
        }

        object HandleSavePreset(Dictionary<string, object> req)
        {
            var preset = new BenchPreset
            {
                Name = Str(req, "name", "未命名台架"),
                Note = Str(req, "note", ""),
                DynDecimals = (byte)Math.Max(0, Math.Min(3, Int(req, "dynDecimals", 3))),
                MaxTorqueNm = Dbl(req, "maxTorqueNm", 2.8),
                MaxCurrentA = Dbl(req, "maxCurrentA", 1.0),
                DacLimitMilliV = (ushort)Math.Max(0, Math.Min(10000, Int(req, "dacLimitMv", 0))),
                KpX100 = (uint)Math.Max(0, Int(req, "kpX100", 4000)),
                KiX100 = (uint)Math.Max(0, Int(req, "kiX100", 20000)),
                KdX100 = (uint)Math.Max(0, Int(req, "kdX100", 50)),
                Feedforward = ParseFeedforward(req.ContainsKey("feedforward") ? req["feedforward"] : null) ?? new FeedforwardPoint[0]
            };
            var all = WorkbenchPresets.SaveOrUpdate(preset);
            bool applyToBoard = Bool(req, "applyToBoard", false);
            if (applyToBoard)
            {
                H723Connection b;
                lock (gate) b = board;
                if (b != null) ApplyPresetToBoard(b, preset);
            }
            lock (gate) activePreset = preset.Name;
            BroadcastEvent("state", BuildStateSnapshot());
            return new { ok = true, presets = SerializePresets(all), activePreset };
        }

        object HandleApplyPreset(Dictionary<string, object> req)
        {
            string name = Str(req, "name", "");
            var preset = WorkbenchPresets.LoadAll().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (preset == null) throw new ArgumentException("未找到台架预设：" + name);
            H723Connection b;
            lock (gate) b = board;
            if (b != null)
            {
                RequireIdle();
                ApplyPresetToBoard(b, preset);
            }
            lock (gate)
            {
                activePreset = preset.Name;
                statusMessage = b != null
                    ? string.Format("已切换预设「{0}」并写入 Flash（{1} 个前馈点）", preset.Name, preset.Feedforward.Length)
                    : string.Format("已选中预设「{0}」（连接板卡后可写入 Flash）", preset.Name);
            }
            BroadcastEvent("state", BuildStateSnapshot());
            return new { ok = true, activePreset, preset = SerializePreset(preset) };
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
            b.ApplyParams(p, true);
        }

        object HandleDeletePreset(string name)
        {
            var all = WorkbenchPresets.Delete(name);
            lock (gate) activePreset = all.First().Name;
            BroadcastEvent("state", BuildStateSnapshot());
            return new { ok = true, presets = SerializePresets(all), activePreset };
        }

        object HandleCalibrateStart(Dictionary<string, object> req)
        {
            var b = RequireBoard();
            RequireIdle();
            double maxTorqueNm = Math.Max(0.2, Math.Min(100.0, Dbl(req, "maxTorqueNm", 2.8)));
            double currentA = Math.Max(0.2, Math.Min(30.0, Dbl(req, "currentA", 1.0)));
            double speedRpm = Math.Max(1.0, Math.Min(300.0, Dbl(req, "speedRpm", 20.0)));
            int maxMv = Math.Max(1000, Math.Min(10000, Int(req, "maxMv", 6000)));
            int stepMv = Math.Max(200, Math.Min(2000, Int(req, "stepMv", 500)));
            int settleMs = Math.Max(200, Math.Min(3000, Int(req, "settleMs", 500)));
            int sampleMs = Math.Max(150, Math.Min(2000, Int(req, "sampleMs", 350)));
            bool bidirectional = Bool(req, "bidirectional", false);

            var cts = new CancellationTokenSource();
            lock (gate)
            {
                calibrating = true;
                calCts = cts;
                calPoints.Clear();
                calVerifyResult = null;
                calProgress = 0;
                calMessage = "正在初始化自动扫点...";
                statusMessage = "标定扫描进行中...";
            }
            BroadcastEvent("state", BuildStateSnapshot());

            Task.Run(() => RunGuidedCalibration(b, maxTorqueNm, currentA, speedRpm, maxMv, stepMv, settleMs, sampleMs, bidirectional, cts.Token));
            return new { ok = true };
        }

        void RunGuidedCalibration(H723Connection b, double maxTorqueNm, double currentA, double speedRpm,
            int maxMv, int stepMv, int settleMs, int sampleMs, bool bidirectional, CancellationToken token)
        {
            uint owner = 0;
            try
            {
                owner = b.BeginRun();
                int totalSteps = (maxMv / stepMv) + 1;
                if (bidirectional) totalSteps *= 2;
                int doneSteps = 0;

                var measuredByMv = new SortedDictionary<ushort, List<uint>>();
                int dirCount = bidirectional ? 2 : 1;
                for (int dir = 0; dir < dirCount; dir++)
                {
                    double rpm = dir == 0 ? speedRpm : -speedRpm;
                    for (int mv = 0; mv <= maxMv; mv = (mv == maxMv ? maxMv + 1 : Math.Min(mv + stepMv, maxMv)))
                    {
                        token.ThrowIfCancellationRequested();
                        lock (gate)
                        {
                            calMessage = string.Format("扫点 {0} · OUT1 = {1:0.00} V", dir == 0 ? "正向" : "反向", mv / 1000.0);
                            calProgress = Math.Min(0.95, (double)doneSteps / Math.Max(1, totalSteps));
                        }
                        BroadcastEvent("state", BuildStateSnapshot());

                        var sw = Stopwatch.StartNew();
                        double sumT = 0, sumSpd = 0, sumCur = 0;
                        int cnt = 0;
                        int waitTotal = settleMs + sampleMs;
                        while (sw.ElapsedMilliseconds < waitTotal)
                        {
                            token.ThrowIfCancellationRequested();
                            b.SendDebug(owner, rpm, currentA, (ushort)mv);
                            if (b.Latest.HasValue)
                            {
                                var s = b.Latest.Value;
                                var dto = ToDto(s, sw.Elapsed.TotalSeconds, 0, rpm, -1, 0);
                                lock (gate) latestSample = dto;
                                if (sw.ElapsedMilliseconds >= settleMs && s.TorqueAgeMs <= 300)
                                {
                                    sumT += Math.Abs(s.TorqueMilliNm);
                                    sumSpd += s.SpeedMilliRpm / 1000.0;
                                    sumCur += Math.Abs(s.MotorCurrentMilliA) / 1000.0;
                                    cnt++;
                                }
                            }
                            Thread.Sleep(15);
                        }
                        if (cnt == 0) throw new TimeoutException("未收到有效的 DYN-200 扭矩采样。");
                        uint avgMnm = (uint)Math.Round(sumT / cnt);
                        double avgNm = avgMnm / 1000.0;
                        double avgSpd = sumSpd / cnt;
                        double avgCur = sumCur / cnt;

                        if (!measuredByMv.ContainsKey((ushort)mv)) measuredByMv[(ushort)mv] = new List<uint>();
                        measuredByMv[(ushort)mv].Add(avgMnm);

                        lock (gate)
                        {
                            calPoints.Add(new Dictionary<string, object>
                            {
                                { "dir", dir == 0 ? "+" : "-" },
                                { "mv", mv },
                                { "v", Math.Round(mv / 1000.0, 2) },
                                { "torqueNm", Math.Round(avgNm, 3) },
                                { "torqueMnm", (int)avgMnm },
                                { "speedRpm", Math.Round(avgSpd, 1) },
                                { "phaseA", Math.Round(avgCur, 3) }
                            });
                        }
                        doneSteps++;
                        BroadcastEvent("state", BuildStateSnapshot());

                        if (avgNm >= maxTorqueNm || avgCur >= currentA * 0.95) break;
                    }
                }

                // Build strictly monotonic feedforward curve (up to 11 points)
                var ff = new List<FeedforwardPoint> { new FeedforwardPoint(0, 0) };
                foreach (var kv in measuredByMv)
                {
                    if (kv.Key == 0) continue;
                    uint tMnm = (uint)Math.Round(kv.Value.Average(x => (double)x));
                    if (tMnm > ff[ff.Count - 1].TorqueMilliNm + 5)
                    {
                        ff.Add(new FeedforwardPoint(tMnm, kv.Key));
                        if (ff.Count >= 11) break;
                    }
                }
                if (ff.Count < 2) throw new IOException("扫描未检测到明显上升的制动扭矩，请检查 OUT1 接线和磁粉制动器供电。");

                b.StopIfOwned(owner);
                owner = 0;
                Thread.Sleep(80);
                var prm = b.ReadParams().Clone();
                prm.Feedforward = ff.ToArray();
                b.ApplyParams(prm, true);

                lock (gate)
                {
                    calProgress = 1.0;
                    calMessage = string.Format("标定完成！已采集 {0} 个单调有效点并写入 Flash（最大 {1:0.###} N·m @ {2:0.##} V）",
                        ff.Count, ff[ff.Count - 1].TorqueMilliNm / 1000.0, ff[ff.Count - 1].MilliV / 1000.0);
                    statusMessage = calMessage;
                }
            }
            catch (OperationCanceledException)
            {
                lock (gate) { calMessage = "标定已取消"; statusMessage = "标定已取消"; }
            }
            catch (Exception ex)
            {
                lock (gate) { lastError = ex.Message; calMessage = "标定失败：" + ex.Message; statusMessage = calMessage; }
            }
            finally
            {
                if (owner != 0) { try { b.StopIfOwned(owner); } catch { } }
                lock (gate) { calibrating = false; calCts = null; }
                BroadcastEvent("state", BuildStateSnapshot());
            }
        }

        object HandleCalibrateStop()
        {
            CancellationTokenSource cts;
            lock (gate) cts = calCts;
            if (cts != null) cts.Cancel();
            return new { ok = true };
        }

        object HandleCalibrateVerify(Dictionary<string, object> req)
        {
            var b = RequireBoard();
            RequireIdle();
            double targetNm = Math.Max(0.2, Math.Min(50.0, Dbl(req, "targetNm", 1.5)));
            double currentA = Math.Max(0.3, Math.Min(30.0, Dbl(req, "currentA", 1.0)));
            double speedRpm = Math.Max(1.0, Math.Min(200.0, Dbl(req, "speedRpm", 20.0)));
            uint owner = b.BeginRun();
            try
            {
                var sw = Stopwatch.StartNew();
                double sumT = 0, sumAbsErr = 0, maxErr = 0;
                int cnt = 0;
                while (sw.ElapsedMilliseconds < 2500)
                {
                    b.Send(new H723Setpoint
                    {
                        Mode = H723Mode.Speed,
                        SpeedRpm = speedRpm,
                        CurrentA = currentA,
                        BrakeNm = targetNm
                    });
                    if (b.Latest.HasValue && sw.ElapsedMilliseconds >= 1000)
                    {
                        double meas = Math.Abs(b.Latest.Value.TorqueMilliNm) / 1000.0;
                        double err = Math.Abs(meas - targetNm);
                        sumT += meas;
                        sumAbsErr += err;
                        if (err > maxErr) maxErr = err;
                        cnt++;
                    }
                    Thread.Sleep(5);
                }
                double avgMeas = cnt > 0 ? sumT / cnt : 0;
                double avgErr = cnt > 0 ? sumAbsErr / cnt : 999;
                bool passed = cnt >= 10 && avgErr <= Math.Max(0.05, targetNm * 0.04);
                var res = new Dictionary<string, object>
                {
                    { "passed", passed },
                    { "targetNm", Math.Round(targetNm, 3) },
                    { "avgMeasuredNm", Math.Round(avgMeas, 3) },
                    { "avgErrorNm", Math.Round(avgErr, 3) },
                    { "maxErrorNm", Math.Round(maxErr, 3) },
                    { "samples", cnt }
                };
                lock (gate)
                {
                    calVerifyResult = res;
                    statusMessage = string.Format("2 秒闭环自检{0} · 目标 {1:0.##} N·m · 实测 {2:0.###} N·m · 平均误差 ±{3:0.###} N·m",
                        passed ? "通过" : "偏差偏大", targetNm, avgMeas, avgErr);
                }
                BroadcastEvent("state", BuildStateSnapshot());
                return new { ok = true, verify = res };
            }
            finally
            {
                try { b.StopIfOwned(owner); } catch { }
            }
        }

        sealed class RunGroupPlan
        {
            public string Name;
            public string RepeatPolicy; // once, count, duration, infinite
            public int RepeatCount;
            public double RepeatDurationS;
            public Dictionary<string, object>[] Steps;
        }

        sealed class AutoLoadPlan
        {
            public double TargetNm, SpeedRpm, CurrentA, TimeoutS;
        }

        static bool UsesAutoLoad(Dictionary<string, object> step)
        {
            return Str(step, "mode", "dual") == "dual" && Str(step, "brakeMode", "off") == "lock_nm";
        }

        static AutoLoadPlan ReadAutoLoadPlan(Dictionary<string, object> step, BoardV2Params settings)
        {
            double target = Dbl(step, "brakeStart", 0);
            double speed = Dbl(step, "lockSpeedRpm", 20);
            double current = Dbl(step, "lockCurrentA", 1.5);
            double timeout = Dbl(step, "lockTimeoutS", 5);
            if (!(target >= .001 && target <= (H723Setpoint.BrakeDirectMvFlag - 1) / 1000.0))
                throw new ArgumentException("自动定载的目标扭矩必须为正数，最小 0.001 N·m。");
            if (!(speed >= 3 && speed <= 3276.7))
                throw new ArgumentException("自动定载的寻压转速必须在 3–3276.7 rpm 之间。");
            if (!(current >= .1) || double.IsInfinity(current) || settings.MotorLimitMilliA < 100)
                throw new ArgumentException("自动定载需要至少 0.1 A 的有效寻压限流。");
            if (!(timeout >= .8) || double.IsInfinity(timeout))
                throw new ArgumentException("自动定载的超时必须至少为 0.8 s。");
            if (Str(step, "motorMode", "speed") == "rest")
                throw new ArgumentException("休止段会释放制动器，请为自动定载选择转动或换向模式。");
            return new AutoLoadPlan
            {
                TargetNm = target,
                SpeedRpm = speed,
                CurrentA = Math.Min(current, settings.MotorLimitMilliA / 1000.0),
                TimeoutS = timeout
            };
        }

        object HandleRunStart(Dictionary<string, object> req)
        {
            bool preview = Bool(req, "previewOnly", false);
            var groupPlans = new List<RunGroupPlan>();

            if (req.ContainsKey("groups") && req["groups"] is System.Collections.IEnumerable)
            {
                foreach (var obj in (System.Collections.IEnumerable)req["groups"])
                {
                    var g = obj as Dictionary<string, object>;
                    if (g == null || !Bool(g, "enabled", true)) continue;
                    var raw = g.ContainsKey("steps") ? g["steps"] as System.Collections.IEnumerable : null;
                    if (raw == null) continue;
                    var sts = raw.Cast<object>()
                        .Select(o => o as Dictionary<string, object>)
                        .Where(d => d != null && Bool(d, "enabled", true))
                        .ToArray();
                    if (sts.Length == 0) continue;
                    groupPlans.Add(new RunGroupPlan
                    {
                        Name = Str(g, "name", "组合"),
                        RepeatPolicy = Str(g, "repeatPolicy", "once"),
                        RepeatCount = Math.Max(1, Math.Min(999999, Int(g, "repeatCount", 1))),
                        RepeatDurationS = Math.Max(0.1, Dbl(g, "repeatDurationS", 10.0)),
                        Steps = sts
                    });
                }
            }
            else
            {
                int rounds = Math.Max(1, Math.Min(999999, Int(req, "rounds", 1)));
                var rawSteps = req.ContainsKey("steps") ? req["steps"] as System.Collections.IEnumerable : null;
                if (rawSteps != null)
                {
                    var sts = rawSteps.Cast<object>().Select(o => o as Dictionary<string, object>).Where(d => d != null).ToArray();
                    if (sts.Length > 0)
                    {
                        groupPlans.Add(new RunGroupPlan
                        {
                            Name = "默认组合",
                            RepeatPolicy = rounds > 1 ? "count" : "once",
                            RepeatCount = rounds,
                            RepeatDurationS = 0,
                            Steps = sts
                        });
                    }
                }
            }

            if (groupPlans.Count == 0)
                throw new ArgumentException("请至少勾选一个包含有效段的组合。");

            bool hasInfinite = groupPlans.Any(g => g.RepeatPolicy == "infinite");
            double estTotalS = 0;
            if (!hasInfinite)
            {
                foreach (var g in groupPlans)
                {
                    double oneRound = g.Steps.Sum(s => Math.Max(0.01, Dbl(s, "durationS", 2.0)));
                    if (g.RepeatPolicy == "duration") estTotalS += g.RepeatDurationS;
                    else if (g.RepeatPolicy == "count") estTotalS += oneRound * g.RepeatCount;
                    else estTotalS += oneRound;
                }
            }
            else estTotalS = -1;

            H723Connection b;
            CancellationTokenSource cts;
            lock (gate)
            {
                RequireIdle();
                b = preview ? null : RequireBoard();
                cts = new CancellationTokenSource();
                lock (historyGate)
                {
                    history.Clear();
                    liveQueue.Clear();
                }
                running = true;
                previewMode = preview;
                runCts = cts;
                ClearLockState();
                runElapsedS = 0;
                runTotalS = estTotalS;
                runStepIndex = 0;
                runRound = 1;
                runGroupName = groupPlans[0].Name;
                runStepName = Str(groupPlans[0].Steps[0], "name", "段 1");
                lastError = "";
                statusMessage = preview ? "离线演练运行中..." : "实机闭环试验运行中...";
            }
            BroadcastEvent("state", BuildStateSnapshot());

            Task.Run(() => ExecuteTrialLoop(b, preview, groupPlans.ToArray(), cts));
            return new { ok = true, totalS = estTotalS < 0 ? -1 : Math.Round(estTotalS, 2) };
        }

        static double EvalWave(string shape, double t, double dur, double start, double end, double amp, double freqHz, double duty = 0.5)
        {
            double u = dur > 0 ? Math.Max(0, Math.Min(1, t / dur)) : 1;
            double f = Math.Max(0.0001, freqHz);
            double cyc = (t * f) - Math.Floor(t * f);
            switch (shape)
            {
                case "ramp": return start + (end - start) * u;
                case "quarter_sine": return start + (end - start) * Math.Sin(0.5 * Math.PI * u);
                case "sine": return start + amp * Math.Sin(2.0 * Math.PI * f * t);
                case "triangle":
                    double tri = cyc < 0.25 ? (4.0 * cyc) : (cyc < 0.75 ? (2.0 - 4.0 * cyc) : (4.0 * cyc - 4.0));
                    return start + amp * tri;
                case "pulse":
                case "step":
                    double d = Math.Max(0.05, Math.Min(0.95, duty));
                    return cyc < d ? end : start;
                default: return start;
            }
        }

        static H723Mode TrialMotorMode(string mode)
        {
            switch (mode)
            {
                case "rest": return H723Mode.Rest;
                case "position": return H723Mode.Position;
                case "current": return H723Mode.Current;
                case "torque": return H723Mode.Torque;
                case "mit": return H723Mode.Mit;
                default: return H723Mode.Speed;
            }
        }

        void ClearLockState()
        {
            lockStage = null;
            lockedTargetNm = lockedBrakeV = lockTimeoutS = null;
            lockElapsedS = 0;
        }

        void RecordRunSample(CancellationTokenSource run, ModernSampleDto sample)
        {
            lock (gate)
            {
                if (runCts != run) return;
                latestSample = sample;
                runElapsedS = sample.t;
                lock (historyGate)
                {
                    history.Add(sample);
                    if (liveQueue.Count < 4000) liveQueue.Enqueue(sample);
                }
            }
        }

        ushort CalibrateLoad(H723Connection b, uint owner, AutoLoadPlan plan, Stopwatch clock,
            double startTime, double baseTime, double timeout, int maxTorqueAgeMs, bool addToTotal,
            int stepIndex, int round, CancellationTokenSource run)
        {
            var token = run.Token;
            double startingTotalS;
            lock (gate)
            {
                if (runCts != run) throw new OperationCanceledException();
                startingTotalS = runTotalS;
                lockStage = "CalibratingLoad";
                lockedTargetNm = plan.TargetNm;
                lockedBrakeV = null;
                lockTimeoutS = timeout;
                lockElapsedS = 0;
                statusMessage = string.Format("自动定载中（目标 {0:F2} N·m · 正在恒速寻压…）", plan.TargetNm);
            }
            var setpoint = new H723Setpoint {
                Mode = H723Mode.Speed, SpeedRpm = plan.SpeedRpm, CurrentA = plan.CurrentA, BrakeNm = plan.TargetNm
            };
            double toleranceNm = Math.Max(.03, plan.TargetNm * .03);
            double peakTorqueNm = 0, peakSpeedRpm = 0;
            bool hasTorqueFeedback = false, hasSpeedFeedback = false;
            var baseline = b.Latest;
            uint? previousTick = baseline.HasValue ? baseline.Value.TickMs : (uint?)null;
            uint? steadySince = null;
            long voltageSum = 0;
            int voltageCount = 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                double elapsed = clock.Elapsed.TotalSeconds - startTime;
                if (elapsed > timeout) break;
                b.Send(owner, setpoint);
                lock (gate)
                {
                    if (runCts != run) throw new OperationCanceledException();
                    lockElapsedS = elapsed;
                    runElapsedS = baseTime + elapsed;
                    if (addToTotal && startingTotalS >= 0) runTotalS = startingTotalS + elapsed;
                }

                var received = b.Latest;
                if (received.HasValue && received.Value.TickMs != previousTick)
                {
                    var sample = received.Value;
                    bool gap = previousTick.HasValue && unchecked(sample.TickMs - previousTick.Value) > 100;
                    previousTick = sample.TickMs;
                    if (sample.Stage == BoardStage.LiveTrack)
                    {
                        var dto = ToDto(sample, baseTime + elapsed, plan.TargetNm, plan.SpeedRpm, stepIndex, round);
                        dto.stage = "AutoLoad";
                        RecordRunSample(run, dto);
                        bool torqueFresh = sample.TorqueAgeMs <= maxTorqueAgeMs;
                        bool motorFresh = sample.MotorAgeMs <= 200;
                        double torqueNm = Math.Abs(sample.TorqueMilliNm / 1000.0);
                        double speedRpm = Math.Abs(sample.SpeedMilliRpm / 1000.0);
                        if (torqueFresh) { hasTorqueFeedback = true; peakTorqueNm = Math.Max(peakTorqueNm, torqueNm); }
                        if (motorFresh) { hasSpeedFeedback = true; peakSpeedRpm = Math.Max(peakSpeedRpm, speedRpm); }
                        bool inBand = torqueFresh && motorFresh && Math.Abs(torqueNm - plan.TargetNm) <= toleranceNm &&
                                      speedRpm >= 3 && sample.DacCommandMilliV > 0;
                        if (gap || !inBand)
                        {
                            steadySince = null;
                            voltageSum = 0;
                            voltageCount = 0;
                        }
                        if (inBand)
                        {
                            if (!steadySince.HasValue) steadySince = sample.TickMs;
                            voltageSum += sample.DacCommandMilliV;
                            voltageCount++;
                            if (elapsed >= .8 && unchecked(sample.TickMs - steadySince.Value) >= 500)
                                return (ushort)Math.Round((double)voltageSum / voltageCount);
                        }
                    }
                }
                Thread.Sleep(b.PeriodMs);
            }

            string diagnostics;
            if (!hasTorqueFeedback) diagnostics = "未收到新鲜的 DYN-200 扭矩反馈，请检查测功仪接线和通信。";
            else if (!hasSpeedFeedback) diagnostics = "未收到新鲜的电机转速反馈，请检查电机连接。";
            else if (peakSpeedRpm < 3)
                diagnostics = string.Format("实测峰值 {0:F3} N·m，转速峰值仅 {1:F2} rpm，未达到 3 rpm 滑移门槛，请检查限流和制动负载。",
                    peakTorqueNm, peakSpeedRpm);
            else diagnostics = string.Format("目标 {0:F3} N·m，实测峰值 {1:F3} N·m，未能持续稳定 500 ms，请检查电机限流、转速或制动器供电。",
                plan.TargetNm, peakTorqueNm);
            throw new InvalidOperationException(string.Format("自动定载超时（{0:F2} s）。{1}", timeout, diagnostics));
        }

        void ExecuteTrialLoop(H723Connection b, bool preview, RunGroupPlan[] groups, CancellationTokenSource run)
        {
            var token = run.Token;
            uint owner = 0;
            bool ownsPreviewBoard = false;
            string finalStatus, error = null;
            try
            {
                var lockSteps = groups.SelectMany(group => group.Steps).Where(UsesAutoLoad).ToArray();
                var lockPlans = new Dictionary<Dictionary<string, object>, AutoLoadPlan>();
                int maxTorqueAgeMs = 0;
                uint dacSlewMilliVPerS = 0;
                if (lockSteps.Length != 0)
                {
                    if (preview)
                    {
                        b = H723Connection.OpenVirtual(5, false);
                        ownsPreviewBoard = true;
                        ConfigureVirtualBrake(b, false);
                    }
                    var settings = b.ReadParams();
                    dacSlewMilliVPerS = settings.DacSlewMilliVPerS;
                    if (dacSlewMilliVPerS != 0 && new Version(b.Features.Version) < new Version(2, 4, 3))
                        throw new InvalidOperationException("当前固件的 OUT1 斜率限制会在切换电机模式时中断锁压，请使用 H723 v2.4.3 或更新版本。");
                    if (!b.Supports(H723Mode.Speed))
                        throw new InvalidOperationException("当前板卡未声明自动定载所需的转速控制模式。");
                    foreach (var step in lockSteps)
                    {
                        if (!b.Supports(TrialMotorMode(Str(step, "motorMode", "speed"))))
                            throw new InvalidOperationException("当前板卡未声明自动定载段指定的电机模式。");
                        lockPlans[step] = ReadAutoLoadPlan(step, settings);
                    }
                    maxTorqueAgeMs = Math.Min(300, Math.Max(60, settings.DynPollMs * 2));
                }
                if (b != null)
                {
                    lock (gate)
                    {
                        if (runCts != run) throw new OperationCanceledException();
                        token.ThrowIfCancellationRequested();
                        owner = b.BeginRun();
                    }
                }
                var sw = Stopwatch.StartNew();
                double simAngle = 0, simSpeed = 0, simTorque = 0;
                double baseTime = 0;
                int globalStepIdx = 0;

                foreach (var grp in groups)
                {
                    double? lastLockedTargetNm = null;
                    ushort lockedMv = 0;
                    bool awaitingLockedOutput = false;
                    double lockedOutputDeadline = 0;
                    double groupStartTime = sw.Elapsed.TotalSeconds;
                    int round = 0;
                    while (true)
                    {
                        round++;
                        if (grp.RepeatPolicy == "once" && round > 1) break;
                        if (grp.RepeatPolicy == "count" && round > grp.RepeatCount) break;
                        if (grp.RepeatPolicy == "duration" && (sw.Elapsed.TotalSeconds - groupStartTime) >= grp.RepeatDurationS) break;

                        for (int si = 0; si < grp.Steps.Length; si++)
                        {
                            if (grp.RepeatPolicy == "duration" && (sw.Elapsed.TotalSeconds - groupStartTime) >= grp.RepeatDurationS) break;
                            var st = grp.Steps[si];
                            double dur = Math.Max(0.01, Dbl(st, "durationS", 2.0));
                            if (grp.RepeatPolicy == "duration")
                            {
                                double rem = grp.RepeatDurationS - (sw.Elapsed.TotalSeconds - groupStartTime);
                                if (rem <= 0.005) break;
                                dur = Math.Min(dur, rem);
                            }

                            string stepMode = Str(st, "mode", "dual");
                            string motorMode = Str(st, "motorMode", "speed");
                            string motorShape = Str(st, "motorShape", "const");
                            double motorStart = Dbl(st, "motorStart", 20);
                            double motorEnd = Dbl(st, "motorEnd", motorStart);
                            double motorAmp = Dbl(st, "motorAmp", 0);
                            double motorFreq = Dbl(st, "motorFreqHz", 0.5);
                            double motorDuty = Dbl(st, "motorDuty", 0.5);
                            double motorCurrentA = Math.Max(0.1, Dbl(st, "motorCurrentA", 1.0));
                            double motorSpeedLim = Math.Max(1.0, Dbl(st, "motorSpeedLimitRpm", 60.0));
                            double mitKp = Math.Max(0, Dbl(st, "mitKp", 10.0));
                            double mitKd = Math.Max(0, Dbl(st, "mitKd", 0.5));

                            string brakeMode = Str(st, "brakeMode", "off");
                            string brakeShape = Str(st, "brakeShape", "const");
                            double brakeStart = Dbl(st, "brakeStart", 0);
                            double brakeEnd = Dbl(st, "brakeEnd", brakeStart);
                            double brakeAmp = Dbl(st, "brakeAmp", 0);
                            double brakeFreq = Dbl(st, "brakeFreqHz", 0.5);
                            double brakeDuty = Dbl(st, "brakeDuty", 0.5);

                            double stallLockV = Math.Max(0, Math.Min(10.0, Dbl(st, "stallLockV", 6.0)));
                            double stallMaxA = Math.Max(0.1, Dbl(st, "stallMaxCurrentA", 1.0));
                            string stallShape = Str(st, "stallShape", "ramp");
                            double stallStart = Dbl(st, "stallStartNm", 0.5);
                            double stallEnd = Dbl(st, "stallEndNm", 2.0);
                            double stallAmp = Dbl(st, "stallAmpNm", 0.5);
                            double stallFreq = Dbl(st, "stallFreqHz", 0.5);
                            double stallDuty = Dbl(st, "stallDuty", 0.5);

                            string stepName = Str(st, "name", "段 " + (si + 1));
                            lock (gate)
                            {
                                if (runCts != run) throw new OperationCanceledException();
                                runStepIndex = globalStepIdx;
                                runRound = round;
                                runGroupName = grp.Name;
                                runStepName = stepName;
                            }

                            AutoLoadPlan lockPlan;
                            bool automaticLoad = lockPlans.TryGetValue(st, out lockPlan);
                            if (automaticLoad)
                            {
                                if (!lastLockedTargetNm.HasValue || Math.Abs(lastLockedTargetNm.Value - lockPlan.TargetNm) > .005 + 1e-9)
                                {
                                    double startTime = sw.Elapsed.TotalSeconds;
                                    double timeout = lockPlan.TimeoutS;
                                    if (grp.RepeatPolicy == "duration")
                                        timeout = Math.Min(timeout, groupStartTime + grp.RepeatDurationS - startTime - .005);
                                    if (timeout < .8)
                                        throw new InvalidOperationException("组合剩余时长不足以完成自动定载，请增加组合运行时长。");
                                    lockedMv = CalibrateLoad(b, owner, lockPlan, sw, startTime, baseTime, timeout, maxTorqueAgeMs,
                                        grp.RepeatPolicy != "duration", globalStepIdx, round, run);
                                    baseTime += sw.Elapsed.TotalSeconds - startTime;
                                    lastLockedTargetNm = lockPlan.TargetNm;
                                    awaitingLockedOutput = true;
                                    var lastLoadSample = b.Latest;
                                    double slewS = dacSlewMilliVPerS == 0 || !lastLoadSample.HasValue ? 0 :
                                        Math.Abs(lastLoadSample.Value.DacCommandMilliV - lockedMv) / (double)dacSlewMilliVPerS;
                                    lockedOutputDeadline = sw.Elapsed.TotalSeconds + slewS + .3;
                                }
                                if (grp.RepeatPolicy == "duration")
                                {
                                    dur = Math.Min(dur, groupStartTime + grp.RepeatDurationS - sw.Elapsed.TotalSeconds);
                                    if (dur <= .005) throw new InvalidOperationException("自动定载结束时组合剩余时长不足，已停止试验。");
                                }
                                lock (gate)
                                {
                                    if (runCts != run) throw new OperationCanceledException();
                                    lockStage = "Executing";
                                    lockElapsedS = 0;
                                    lockTimeoutS = null;
                                    lockedTargetNm = lockPlan.TargetNm;
                                    lockedBrakeV = lockedMv / 1000.0;
                                    statusMessage = string.Format("已锁定 {0:F2} N·m @ {1:F2} V · 正在运行 {2}",
                                        lockPlan.TargetNm, lockedBrakeV.Value, stepName);
                                }
                            }
                            else
                            {
                                lastLockedTargetNm = null;
                                awaitingLockedOutput = false;
                                lock (gate)
                                {
                                    if (runCts != run) throw new OperationCanceledException();
                                    if (lockStage != null)
                                    {
                                        ClearLockState();
                                        statusMessage = preview ? "离线演练运行中..." : "实机闭环试验运行中...";
                                    }
                                }
                            }

                            double stepStartTime = sw.Elapsed.TotalSeconds;
                            var baseline = automaticLoad ? b.Latest : null;
                            uint? lastExecutingTick = baseline.HasValue ? baseline.Value.TickMs : (uint?)null;
                            while (true)
                            {
                                token.ThrowIfCancellationRequested();
                                double elapsedStep = sw.Elapsed.TotalSeconds - stepStartTime;
                                if (elapsedStep >= dur) break;
                                double tTotal = baseTime + elapsedStep;

                                double targetTorqueNm = 0;
                                double motorCmdVal = 0;
                                var sp = new H723Setpoint();

                                if (stepMode == "stall")
                                {
                                    double tVal = EvalWave(stallShape, elapsedStep, dur, stallStart, stallEnd, stallAmp, stallFreq, stallDuty);
                                    targetTorqueNm = tVal;
                                    motorCmdVal = tVal;
                                    sp.Mode = H723Mode.StallTorque;
                                    sp.FeedTorqueNm = tVal;
                                    sp.CurrentA = stallMaxA;
                                    sp.BrakeDirect = true;
                                    sp.BrakeDirectMv = (ushort)Math.Round(stallLockV * 1000.0);
                                }
                                else
                                {
                                    motorCmdVal = EvalWave(motorShape, elapsedStep, dur, motorStart, motorEnd, motorAmp, motorFreq, motorDuty);
                                    sp.Mode = TrialMotorMode(motorMode);
                                    switch (sp.Mode)
                                    {
                                        case H723Mode.Rest: break;
                                        case H723Mode.Position:
                                            sp.AngleDegrees = motorCmdVal;
                                            sp.SpeedLimitRpm = motorSpeedLim;
                                            sp.CurrentA = motorCurrentA;
                                            break;
                                        case H723Mode.Current:
                                            sp.CurrentA = motorCmdVal;
                                            break;
                                        case H723Mode.Torque:
                                            sp.FeedTorqueNm = motorCmdVal;
                                            break;
                                        case H723Mode.Mit:
                                            sp.AngleDegrees = motorCmdVal;
                                            sp.SpeedRpm = 0;
                                            sp.Kp = mitKp;
                                            sp.Kd = mitKd;
                                            sp.FeedTorqueNm = 0;
                                            break;
                                        default:
                                            sp.SpeedRpm = motorCmdVal;
                                            sp.CurrentA = motorCurrentA;
                                            break;
                                    }

                                    double bVal = EvalWave(brakeShape, elapsedStep, dur, brakeStart, brakeEnd, brakeAmp, brakeFreq, brakeDuty);
                                    if (automaticLoad)
                                    {
                                        sp.BrakeDirect = true;
                                        sp.BrakeDirectMv = lockedMv;
                                        targetTorqueNm = lockPlan.TargetNm;
                                    }
                                    else if (brakeMode == "direct_v")
                                    {
                                        double vClamped = Math.Max(0, Math.Min(10.0, bVal));
                                        sp.BrakeDirect = true;
                                        sp.BrakeDirectMv = (ushort)Math.Round(vClamped * 1000.0);
                                        targetTorqueNm = 0;
                                    }
                                    else if (brakeMode == "closed_nm")
                                    {
                                        double nmClamped = Math.Max(0, bVal);
                                        sp.BrakeDirect = false;
                                        sp.BrakeNm = nmClamped;
                                        targetTorqueNm = nmClamped;
                                    }
                                }

                                ModernSampleDto dto = null;
                                if (b != null)
                                {
                                    b.Send(owner, sp);
                                    var sample = b.Latest;
                                    if (sample.HasValue && (!automaticLoad ||
                                        (sample.Value.Stage == BoardStage.LiveTrack && sample.Value.TickMs != lastExecutingTick)))
                                    {
                                        dto = ToDto(sample.Value, tTotal, targetTorqueNm, motorCmdVal, globalStepIdx, round);
                                        if (automaticLoad)
                                        {
                                            // A telemetry frame in flight may still report the seek output after this send.
                                            if (sample.Value.DacCommandMilliV == lockedMv) awaitingLockedOutput = false;
                                            dto.stage = awaitingLockedOutput ? "AutoLoad" : "Executing";
                                            if (!awaitingLockedOutput) dto.lockedBrakeV = lockedMv / 1000.0;
                                            lastExecutingTick = sample.Value.TickMs;
                                        }
                                    }
                                }
                                else
                                {
                                    double dt = 0.01;
                                    double goalSpd = stepMode == "stall" ? 0 : (motorMode == "speed" ? motorCmdVal : motorMode == "current" ? motorCmdVal * 40 : 0);
                                    simSpeed += (goalSpd - simSpeed) * 0.25;
                                    simAngle += simSpeed * 6 * dt;
                                    double goalT = stepMode == "stall" ? targetTorqueNm : (brakeMode == "closed_nm" ? targetTorqueNm : (brakeMode == "direct_v" ? Math.Max(0, (sp.BrakeDirectMv - 1600) / 1150.0) : 0));
                                    simTorque += (goalT - simTorque) * 0.22;
                                    double outV = sp.BrakeDirect ? sp.BrakeDirectMv / 1000.0 : (goalT > 0 ? Math.Min(10, 1.6 + goalT * 1.15) : 0);
                                    double curA = stepMode == "stall" ? simTorque / 11.0 : (motorMode == "current" ? motorCmdVal : 0.15 + Math.Abs(simTorque) * 0.08);
                                    dto = new ModernSampleDto
                                    {
                                        t = Math.Round(tTotal, 4),
                                        angle = Math.Round(simAngle, 2),
                                        speed = Math.Round(simSpeed, 2),
                                        targetTorque = Math.Round(targetTorqueNm, 4),
                                        torque = Math.Round(simTorque, 4),
                                        phaseA = Math.Round(curA, 3),
                                        outCmdV = Math.Round(outV, 3),
                                        outMeasV = Math.Round(outV, 3),
                                        busV = 48.0,
                                        busA = Math.Round(0.14 + Math.Abs(curA) * 0.25, 3),
                                        busW = Math.Round(48.0 * (0.14 + Math.Abs(curA) * 0.25), 2),
                                        ntcC = 28.5,
                                        motorC = 31.2,
                                        motorCmd = Math.Round(motorCmdVal, 3),
                                        stage = "Preview",
                                        fault = "None",
                                        stepIndex = globalStepIdx,
                                        round = round
                                    };
                                }

                                if (dto != null) RecordRunSample(run, dto);
                                if (automaticLoad)
                                {
                                    if (dto != null && dto.outCmdV == 0)
                                        throw new InvalidOperationException("锁压执行期间 OUT1 意外归零，已停止试验。");
                                    if (awaitingLockedOutput && sw.Elapsed.TotalSeconds >= lockedOutputDeadline)
                                        throw new InvalidOperationException("锁压执行期间未收到与锁定电压一致的 OUT1 指令反馈，已停止试验。");
                                }
                                Thread.Sleep(b == null ? 10 : b.PeriodMs);
                            }
                            baseTime += dur;
                            globalStepIdx++;
                        }
                    }
                }
                finalStatus = preview ? "离线演练完成 · 可导出报告或切换实机运行" : "实机试验完成 · 输出已安全归零";
            }
            catch (OperationCanceledException)
            {
                finalStatus = "试验已停止 · 输出已归零";
            }
            catch (Exception ex)
            {
                error = ex.Message;
                finalStatus = "试验异常停止：" + error;
            }
            try
            {
                try { if (owner != 0) b.StopIfOwned(owner); }
                finally { if (ownsPreviewBoard) b.Dispose(); }
            }
            catch (Exception ex)
            {
                error = error == null ? ex.Message : error + "；" + ex.Message;
                finalStatus = "试验停止命令发送异常：" + error;
            }
            lock (gate)
            {
                if (runCts == run)
                {
                    running = false;
                    runCts = null;
                    ClearLockState();
                    if (error != null) lastError = error;
                    statusMessage = finalStatus;
                }
            }
            BroadcastEvent("state", BuildStateSnapshot());
        }

        object HandleRunStop()
        {
            CancellationTokenSource cts;
            lock (gate) cts = runCts;
            if (cts != null) cts.Cancel();
            return new { ok = true };
        }

        void ServeCsv(HttpListenerContext ctx)
        {
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            sb.AppendLine("time_s,round,step,motor_cmd,target_torque_nm,dyn200_torque_nm,torque_err_nm,speed_rpm,angle_deg,phase_a,out_cmd_v,out_meas_v,bus_v,bus_a,bus_w,ntc_c,motor_c,stage,fault,locked_brake_v");
            lock (historyGate)
            {
                foreach (var s in history)
                {
                    string err = Fmt(TrackingError(s));
                    sb.AppendFormat(inv, "{0:0.0000},{1},{2},{3:0.###},{4:0.####},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16},{17},{18},{19}\r\n",
                        s.t, s.round, s.stepIndex + 1, s.motorCmd, s.targetTorque,
                        Fmt(s.torque), err, Fmt(s.speed), Fmt(s.angle), Fmt(s.phaseA),
                        Fmt(s.outCmdV), Fmt(s.outMeasV), Fmt(s.busV), Fmt(s.busA), Fmt(s.busW),
                        Fmt(s.ntcC), Fmt(s.motorC), s.stage, s.fault, Fmt(s.lockedBrakeV));
                }
            }
            byte[] bytes = new UTF8Encoding(true).GetBytes(sb.ToString());
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/csv; charset=utf-8";
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"MotorWorkbench_run.csv\"";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        void ServeHtmlReport(HttpListenerContext ctx)
        {
            var inv = CultureInfo.InvariantCulture;
            int count;
            double maxT = 0, maxErr = 0, sumErr = 0, duration = 0;
            int errCnt = 0;
            lock (historyGate)
            {
                count = history.Count;
                if (count > 0) duration = history[count - 1].t;
                foreach (var s in history)
                {
                    if (s.torque.HasValue)
                    {
                        double absT = Math.Abs(s.torque.Value);
                        if (absT > maxT) maxT = absT;
                        var error = TrackingError(s);
                        if (s.targetTorque > 0 && error.HasValue)
                        {
                            double e = Math.Abs(error.Value);
                            sumErr += e; errCnt++;
                            if (e > maxErr) maxErr = e;
                        }
                    }
                }
            }
            double avgErr = errCnt > 0 ? sumErr / errCnt : 0;
            string html = string.Format(inv,
                "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><title>MotorWorkbench v2.3.0 试验报告</title>" +
                "<style>body{{font-family:'Microsoft YaHei UI',sans-serif;background:#0f172a;color:#e2e8f0;padding:32px;max-width:960px;margin:0 auto}}" +
                ".grid{{display:grid;grid-template-columns:repeat(4,1fr);gap:16px;margin:24px 0}}.card{{background:#1e293b;padding:18px;border-radius:12px;border:1px solid #334155}}" +
                ".val{{font-size:24px;font-weight:700;color:#38bdf8;margin-top:6px}}</style></head><body>" +
                "<h1>MotorWorkbench v2.3.0 · 台架试验报告</h1><p>生成时间：{0} · 预设：{1} · 连接：{2}</p>" +
                "<div class='grid'><div class='card'><div>采样点数</div><div class='val'>{3}</div></div>" +
                "<div class='card'><div>总时长</div><div class='val'>{4:0.2} s</div></div>" +
                "<div class='card'><div>峰值实测扭矩</div><div class='val'>{5:0.3} N·m</div></div>" +
                "<div class='card'><div>平均闭环误差</div><div class='val'>±{6:0.3} N·m</div></div></div>" +
                "<p>最大闭环误差：±{7:0.3} N·m。完整逐帧数据请点击 CSV 导出。</p></body></html>",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv), activePreset, portName, count, duration, maxT, avgErr, maxErr);
            byte[] bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"MotorWorkbench_report.html\"";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        static string Fmt(double? v) { return v.HasValue ? v.Value.ToString("0.####", CultureInfo.InvariantCulture) : ""; }

        static double? TrackingError(ModernSampleDto s)
        {
            if (!s.torque.HasValue || s.lockedBrakeV.HasValue) return null;
            double torque = s.stage == "AutoLoad" ? Math.Abs(s.torque.Value) : s.torque.Value;
            return torque - s.targetTorque;
        }

        H723Connection RequireBoard()
        {
            lock (gate)
            {
                if (board == null) throw new InvalidOperationException("请先连接 H723 串口或虚拟板卡。");
                return board;
            }
        }

        void RequireIdle()
        {
            lock (gate)
            {
                if (running || calibrating || debugging)
                    throw new InvalidOperationException("请先停止当前运行、标定或手动调试。");
            }
        }

        Dictionary<string, object> ReadBody(HttpListenerContext ctx)
        {
            using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            {
                string raw = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(raw)) return new Dictionary<string, object>();
                return json.Deserialize<Dictionary<string, object>>(raw) ?? new Dictionary<string, object>();
            }
        }

        void WriteJson(HttpListenerContext ctx, int statusCode, object obj)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(obj));
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        static Dictionary<string, object> SerializeParams(BoardV2Params p)
        {
            return new Dictionary<string, object>
            {
                { "loadedFromFlash", p.LoadedFromFlash },
                { "k2StopPressed", p.K2StopPressed },
                { "dynAddress", (int)p.DynAddress },
                { "dynDecimals", (int)p.DynDecimals },
                { "dynSign", (int)p.DynSign },
                { "dynZeroMilliNm", p.DynZeroMilliNm },
                { "motorLimitMa", (int)p.MotorLimitMilliA },
                { "dacRangeMv", (int)p.DacRangeMilliV },
                { "dacLimitMv", (int)p.DacLimitMilliV },
                { "dacMismatchMv", (int)p.DacMismatchMilliV },
                { "kpX100", (int)p.KpX100 },
                { "kiX100", (int)p.KiX100 },
                { "kdX100", (int)p.KdX100 },
                { "protectMask", (int)p.ProtectMask },
                { "tripNm", Math.Round(p.TripMilliNm / 1000.0, 3) },
                { "motorTripC", Math.Round(p.MotorTripCentiC / 100.0, 1) },
                { "ntcTripC", Math.Round(p.NtcTripCentiC / 100.0, 1) },
                { "busMinV", Math.Round(p.BusMinMilliV / 1000.0, 2) },
                { "busMaxV", Math.Round(p.BusMaxMilliV / 1000.0, 2) },
                { "busMaxA", Math.Round(p.BusMaxMilliA / 1000.0, 2) },
                { "feedforward", (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt => new Dictionary<string, object> {
                    { "torqueMnm", (int)pt.TorqueMilliNm }, { "mv", (int)pt.MilliV }
                }).ToArray() }
            };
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

        static FeedforwardPoint[] ParseFeedforward(object raw)
        {
            var arr = raw as System.Collections.IEnumerable;
            if (arr == null || raw is string) return null;
            var list = new List<FeedforwardPoint>();
            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                list.Add(new FeedforwardPoint((uint)Math.Max(0, Int(d, "torqueMnm", 0)), (ushort)Math.Max(0, Math.Min(10000, Int(d, "mv", 0)))));
            }
            return list.Take(11).ToArray();
        }

        static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
        }
        static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        static double Dbl(Dictionary<string, object> d, string k, double def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            HandleDisconnect();
            try { listener.Stop(); listener.Close(); } catch { }
        }
    }
}
