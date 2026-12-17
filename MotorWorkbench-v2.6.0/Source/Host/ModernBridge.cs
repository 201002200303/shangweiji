using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class ModernBridge : IDisposable
    {
        readonly HttpListener listener = new HttpListener();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        readonly List<StreamWriter> sseClients = new List<StreamWriter>();
        readonly ModernWorkbenchSession workbench;
        volatile bool disposed;

        public int Port { get; private set; }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port + "/"; } }

        readonly bool headless;
        readonly SessionEnvelope startup;
        public ModernBridge(int preferredPort = 0,bool headless = false,SessionEnvelope startup=null)
        {
            this.headless = headless;
            this.startup=startup;
            Port = preferredPort > 0 ? preferredPort : FindFreePort();
            listener.Prefixes.Add(BaseUrl);
            listener.Start();
            workbench = new ModernWorkbenchSession(BaseUrl);
            Task.Run((Func<Task>)AcceptLoop);
            new Thread(SseBroadcastLoop) { IsBackground = true, Name = "MWB-SSE" }.Start();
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
                var origin = ctx.Request.Headers["Origin"];
                if (!string.IsNullOrEmpty(origin) && !string.Equals(origin,BaseUrl.TrimEnd('/'),StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(ctx,403,new {ok=false,error="请从本机 MotorWorkbench 界面访问"});
                    return;
                }
                ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET,POST,DELETE,OPTIONS";
                ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
                if (ctx.Request.HttpMethod == "OPTIONS")
                {
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                string path = ctx.Request.Url.AbsolutePath;
                string agentSession = ctx.Request.Headers["X-MWB-Agent-Session"];
                if (headless && !(ctx.Request.HttpMethod=="GET"&&(path=="/api/modules"||path=="/api/bench"||path=="/api/capabilities"||path=="/api/samples")) && path!="/api/state" && path!="/api/experiments" && path!="/api/experiments/report" &&
                    path!="/api/experiments/analyze" && path!="/api/automation/simulate" && path!="/api/automation/stop" &&
                    path!="/api/experiments/review" && !(startup!=null && (path=="/api/automation/connect" || path=="/api/automation/start" || path=="/api/estop" || path=="/api/disconnect")))
                    throw new InvalidOperationException("无窗口宿主未开放此接口。实机需 --allow-physical 授权，数值上限可选，通过 automation 接口执行。");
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
                    WriteAttachment(ctx, workbench.Journal.Csv(ctx.Request.QueryString["runId"]), "text/csv",
                        "MotorWorkbench-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                    return;
                }
                if (path == "/api/export/html")
                {
                    WriteAttachment(ctx, workbench.Journal.Html(ctx.Request.QueryString["runId"]), "text/html",
                        "MotorWorkbench-Report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".html");
                    return;
                }

                object result;
                if (path == "/api/experiments" && ctx.Request.HttpMethod == "GET")
                    result = new {ok=true,packages=ExperimentCatalog.List(),folder=ExperimentCatalog.Folder,
                        parameterColumns=new[]{"key","label","unit","defaultValue"},
                        planFields=new[]{"id","digest","values","simulate","checkOnly"}};
                else if(path=="/api/capabilities" && ctx.Request.HttpMethod=="GET")
                    result=workbench.Capabilities();
                else if (path == "/api/experiments/setup" && ctx.Request.HttpMethod == "POST")
                {
                    var body=ReadBody(ctx);
                    string key=ModernRequest.Str(body,"digest","");
                    if (!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A[0-9a-fA-F]{64}\z"))
                        throw new ArgumentException("请重新加载试验包");
                    string file="bench-"+key+".json";
                    if (body.ContainsKey("values")) ModernUiPreferences.Write((Dictionary<string,object>)body["values"],file);
                    result=new {ok=true,values=ModernUiPreferences.Read(file)};
                }
                else if (path == "/api/experiments/grant" && ctx.Request.HttpMethod == "POST")
                    result = workbench.Grant(ReadBody(ctx));
                else if(path=="/api/automation/connect" && ctx.Request.HttpMethod=="POST")
                    result=workbench.ConnectAutomation(ReadBody(ctx),startup);
                else if (path == "/api/automation/start" && ctx.Request.HttpMethod == "POST")
                    result = workbench.StartAutomation(ReadBody(ctx), agentSession);
                else if (path == "/api/automation/simulate" && ctx.Request.HttpMethod == "POST")
                {
                    var request=ReadBody(ctx);
                    request["simulate"]=true;
                    result=workbench.Experiment(request,false);
                }
                else if (path == "/api/automation/stop" && ctx.Request.HttpMethod == "POST")
                    result=workbench.StopRunById(ModernRequest.Str(ReadBody(ctx),"runId",""));
                else if (path == "/api/experiments/review" && ctx.Request.HttpMethod == "POST")
                    result = workbench.Experiment(ReadBody(ctx),true);
                else if (path == "/api/experiments/start" && ctx.Request.HttpMethod == "POST")
                    result = workbench.Experiment(ReadBody(ctx),false);
                else if (path == "/api/experiments/analyze" && ctx.Request.HttpMethod == "POST")
                    result = StiffnessReport.Reanalyze(ReadBody(ctx));
                else if (path == "/api/experiments/report" && ctx.Request.HttpMethod == "GET")
                {
                    WriteAttachment(ctx,workbench.ReadReport(ctx.Request.QueryString["runId"]),"text/html","MotorWorkbench-report.html");
                    return;
                }
                else if(path=="/api/modules"&&ctx.Request.HttpMethod=="GET")result=new {ok=true,modules=JointModuleProfile.Load()};
                else if(path=="/api/modules"&&ctx.Request.HttpMethod=="POST")result=workbench.ImportProducts(ReadBody(ctx));
                else if(path=="/api/revisions"&&ctx.Request.HttpMethod=="GET")result=new {ok=true,revisions=PlanRevisions.List()};
                else if(path=="/api/revisions"&&ctx.Request.HttpMethod=="POST")result=workbench.RestorePreset(ReadBody(ctx));
                else if(path=="/api/bench"&&ctx.Request.HttpMethod=="GET")result=workbench.Bench(null);
                else if(path=="/api/bench"&&ctx.Request.HttpMethod=="POST")result=workbench.Bench(ReadBody(ctx));
                else if(path=="/api/monitor" && ctx.Request.HttpMethod=="GET"){workbench.Monitor();result=new {ok=true};}
                else if(path.StartsWith("/api/aux-encoder/") && ctx.Request.HttpMethod=="POST")result=workbench.Auxiliary(path.Substring("/api/aux-encoder/".Length),ReadBody(ctx));
                else if (path == "/api/state" && ctx.Request.HttpMethod == "GET")
                    result = workbench.Snapshot();
                else if (path=="/api/workspace" && ctx.Request.HttpMethod=="GET")
                    result=new {ok=true,values=ModernUiPreferences.Read("workspace-v1.json")};
                else if (path=="/api/workspace" && ctx.Request.HttpMethod=="POST")
                {
                    ModernUiPreferences.Write(ReadBody(ctx),"workspace-v1.json");
                    result=new {ok=true};
                }
                else if (path == "/api/prefs" && ctx.Request.HttpMethod == "GET")
                    result = new { ok = true, prefs = ModernUiPreferences.Read() };
                else if (path == "/api/prefs" && ctx.Request.HttpMethod == "POST")
                {
                    var prefs = ReadBody(ctx);
                    ModernUiPreferences.Write(prefs);
                    result = new { ok = true, prefs };
                }
                else if (path == "/api/samples" && ctx.Request.HttpMethod == "GET" && ctx.Request.QueryString["full"] == "1")
                {
                    WriteFullSamples(ctx);
                    return;
                }
                else if ((path == "/api/history" || path == "/api/samples") && ctx.Request.HttpMethod == "GET")
                    result = workbench.Journal.HistorySnapshot();
                else if (path == "/api/ports" && ctx.Request.HttpMethod == "GET")
                    result = new { ports = ModernWorkbenchSession.AvailablePorts() };
                else if (path == "/api/connect" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleConnect(ReadBody(ctx));
                else if (path == "/api/disconnect" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleDisconnect();
                else if (path == "/api/estop" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleEstop();
                else if (path == "/api/clear-fault" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleClearFault();
                else if (path == "/api/zero-torque" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleZeroTorque();
                else if (path == "/api/phase-range" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandlePhaseRange();
                else if (path == "/api/params" && ctx.Request.HttpMethod == "GET")
                    result = workbench.HandleGetParams();
                else if (path == "/api/params" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleSetParams(ReadBody(ctx));
                else if (path == "/api/debug" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleDebug(ReadBody(ctx));
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "GET")
                    result = workbench.GetPresets();
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleSavePreset(ReadBody(ctx));
                else if (path == "/api/presets/apply" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleApplyPreset(ReadBody(ctx));
                else if (path == "/api/presets" && ctx.Request.HttpMethod == "DELETE")
                    result = workbench.HandleDeletePreset(ctx.Request.HasEntityBody
                        ? ModernRequest.Str(ReadBody(ctx),"name","")
                        : ctx.Request.QueryString["name"]);
                else if(path=="/api/axis" && ctx.Request.HttpMethod=="POST")
                    result=workbench.Identification(ReadBody(ctx));
                else if (path == "/api/calibrate/start" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleCalibrateStart(ReadBody(ctx), agentSession);
                else if (path == "/api/calibrate/stop" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleCalibrateStop();
                else if (path == "/api/calibrate/verify" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleCalibrateVerify(ReadBody(ctx), agentSession);
                else if (path == "/api/plan/limits" && ctx.Request.HttpMethod == "POST")
                    result = workbench.ReviewPlan(ReadBody(ctx));
                else if (path == "/api/plan/preview" && ctx.Request.HttpMethod == "POST")
                {
                    var req = ReadBody(ctx);
                    result = workbench.PreviewPlan(req);
                }
                else if (path == "/api/run/start" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleRunStart(ReadBody(ctx), agentSession);
                else if (path == "/api/run/stop" && ctx.Request.HttpMethod == "POST")
                    result = workbench.HandleRunStop();
                else if (path == "/api/archive/config" && ctx.Request.HttpMethod == "GET")
                {
                    var cfg = ArchiveSettings.Load();
                    result = new { rootDir = ArchiveSettings.ResolveRoot(), defaultRoot = ArchiveSettings.DefaultRoot(), lastExportDir = cfg.lastExportDir ?? "" };
                }
                else if (path == "/api/archive/config" && ctx.Request.HttpMethod == "POST")
                {
                    var body = ReadBody(ctx);
                    var cfg = ArchiveSettings.Load();
                    bool browse = ModernRequest.Bool(body, "browse", false);
                    bool reset = ModernRequest.Bool(body, "reset", false);
                    if (reset)
                    {
                        cfg.rootDir = "";
                        cfg.Save();
                        result = new { ok = true, cancelled = false, rootDir = ArchiveSettings.ResolveRoot(), defaultRoot = ArchiveSettings.DefaultRoot(), lastExportDir = cfg.lastExportDir ?? "" };
                    }
                    else if (browse)
                    {
                        string picked = ArchiveSettings.BrowseFolder("选择试验原始数据默认保存根目录", ArchiveSettings.ResolveRoot());
                        if (string.IsNullOrWhiteSpace(picked))
                            result = new { ok = true, cancelled = true, rootDir = ArchiveSettings.ResolveRoot(), defaultRoot = ArchiveSettings.DefaultRoot(), lastExportDir = cfg.lastExportDir ?? "" };
                        else
                        {
                            if (!ArchiveSettings.CanWriteDirectory(picked))
                                throw new UnauthorizedAccessException("所选目录无写入权限：" + picked);
                            cfg.rootDir = picked;
                            cfg.Save();
                            result = new { ok = true, cancelled = false, rootDir = ArchiveSettings.ResolveRoot(), defaultRoot = ArchiveSettings.DefaultRoot(), lastExportDir = cfg.lastExportDir ?? "" };
                        }
                    }
                    else
                    {
                        string nextDir = ModernRequest.Str(body, "rootDir", "").Trim();
                        if (!string.IsNullOrEmpty(nextDir) && !ArchiveSettings.CanWriteDirectory(nextDir))
                            throw new UnauthorizedAccessException("目标目录无写入权限：" + nextDir);
                        cfg.rootDir = nextDir;
                        cfg.Save();
                        result = new { ok = true, cancelled = false, rootDir = ArchiveSettings.ResolveRoot(), defaultRoot = ArchiveSettings.DefaultRoot(), lastExportDir = cfg.lastExportDir ?? "" };
                    }
                }
                else if (path == "/api/archive/open" && ctx.Request.HttpMethod == "POST")
                {
                    var body = ReadBody(ctx);
                    string target = ModernRequest.Str(body, "path", "").Trim();
                    if (string.IsNullOrEmpty(target) || !Directory.Exists(target)) target = ArchiveSettings.ResolveRoot();
                    ArchiveSettings.OpenInExplorer(target);
                    result = new { ok = true, path = target };
                }
                else if (path == "/api/archive/save-as" && ctx.Request.HttpMethod == "POST")
                {
                    var body = ReadBody(ctx);
                    string src = ModernRequest.Str(body, "path", "").Trim();
                    var cfg = ArchiveSettings.Load();
                    string initial = !string.IsNullOrWhiteSpace(cfg.lastExportDir) && Directory.Exists(cfg.lastExportDir)
                        ? cfg.lastExportDir : ArchiveSettings.ResolveRoot();
                    string destParent = ArchiveSettings.BrowseFolder("选择另存试验原始数据的目标目录", initial);
                    if (string.IsNullOrWhiteSpace(destParent))
                        result = new { ok = true, cancelled = true };
                    else
                        result = new { ok = true, cancelled = false, savedPath = ArchiveSettings.CopyRunTo(src, destParent) };
                }
                else if (path == "/api/archive/rename" && ctx.Request.HttpMethod == "POST")
                {
                    var body = ReadBody(ctx);
                    string src = ModernRequest.Str(body, "path", "").Trim();
                    string newName = ModernRequest.Str(body, "name", "").Trim();
                    string renamed = ArchiveSettings.RenameRunFolder(src, newName);
                    workbench.UpdateArchivePath(src, renamed);
                    result = new { ok = true, path = renamed };
                }
                else if (path == "/api/archive/discard" && ctx.Request.HttpMethod == "POST")
                {
                    var body = ReadBody(ctx);
                    string src = ModernRequest.Str(body, "path", "").Trim();
                    ArchiveSettings.DiscardRunFolder(src);
                    workbench.UpdateArchivePath(src, "");
                    result = new { ok = true };
                }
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
            try
            {
                writer.Write("event: state\ndata: " + json.Serialize(workbench.Snapshot()) + "\n\n");
                lock (sseClients) sseClients.Add(writer);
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
                var batch = workbench.Journal.Drain();
                if (batch != null)
                    BroadcastEvent("samples", batch);

                if (++stateTicks >= 10)
                {
                    stateTicks = 0;
                    BroadcastEvent("state", workbench.Snapshot());
                }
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

        void WriteFullSamples(HttpListenerContext ctx)
        {
            string id;
            var rows = workbench.Journal.FullSamples(out id);
            // Long runs exceed the normal JSON response limit. Stream one DTO at a time.
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.SendChunked = true;
            using (var writer = new StreamWriter(ctx.Response.OutputStream, new UTF8Encoding(false), 65536))
            {
                writer.Write("{\"ok\":true,\"full\":true,\"runId\":" + json.Serialize(id) + ",\"samples\":[");
                for (int i = 0; i < rows.Length; i++)
                {
                    if (i != 0) writer.Write(',');
                    writer.Write(json.Serialize(rows[i]));
                }
                writer.Write("]}");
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

        static void WriteAttachment(HttpListenerContext ctx, byte[] bytes, string type, string name)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = type + "; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers["Pragma"] = "no-cache";
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"" + name + "\"";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { listener.Close(); }
            finally { workbench.Dispose(); }
        }
    }
}
