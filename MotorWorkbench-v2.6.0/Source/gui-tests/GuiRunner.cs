using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class GuiRunner
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
    static readonly List<string> Results = new List<string>();
    static readonly List<string> Shots = new List<string>();
    const string Version = "3.0.0";
    const string FirmwareVersion = "2.4.3";
    const int Port = 18921;
    const string ThermalPlot = "document.querySelector('[data-experiment-scope] [data-scope-pane][data-channels~=motorC] .uplot')";
    const string ThermalFitResult = "document.querySelector('[data-thermal-fit-result]')";
    const string ThermalTelemetry = "document.querySelector('dl[aria-label=实时遥测]')";
    static readonly string[] ThermalChannels = { "motorC", "mosC", "phaseA", "motorCmd", "torque" };
    static string BaseUrl { get { return "http://127.0.0.1:" + Port; } }

    static int Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch { }
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length < 2) { Console.WriteLine("Usage: GuiRunner <exe> <outDir>"); return 2; }
        string exe = args[0], outDir = args[1];
        Directory.CreateDirectory(outDir);

        Process proc = null;
        BrowserPage page = null;
        string originalPrefs = null;
        string profile = Path.Combine(Path.GetTempPath(), "MotorWorkbench-GuiAcceptance-" + Guid.NewGuid().ToString("N"));
        try
        {
            int debugPort = GetLoopbackPort();
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--port=" + Port,
                UseShellExecute = false
            };
            startInfo.EnvironmentVariables.Remove("MWB_UI_DEV_FILE");
            startInfo.EnvironmentVariables["WEBVIEW2_USER_DATA_FOLDER"] = profile;
            startInfo.EnvironmentVariables["MWB_TEST_PREFS"] = profile;
            startInfo.EnvironmentVariables["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion --remote-debugging-port=" + debugPort;
            proc = Process.Start(startInfo);

            // 1. Wait for WebView2 window and local bridge
            WaitForWindow(proc, 15000);
            Assert(proc.MainWindowTitle.Contains("v" + Version), "desktop window title version");
            var st0 = WaitForApiReady(15000);
            Assert((string)st0["version"] == Version, "bridge version " + Version);
            Assert(FileVersionInfo.GetVersionInfo(exe).ProductVersion == Version, "desktop product version " + Version);
            page = BrowserPage.Attach(debugPort);
            page.WaitFor("document.querySelector('header .mw-brand')?.title === " + Json.Serialize("MotorWorkbench v"+Version) +
                " && Array.from(document.querySelectorAll('footer span')).some(e=>e.getClientRects().length && e.innerText.trim()===" + Json.Serialize("v"+Version) + ")", "React brand and visible footer version");
            Assert(page.Evaluate("document.title").ToString().Contains("v" + Version), "WebView2 document title version");
            // Verify oscilloscope preference persistence API round-trip
            originalPrefs = Json.Serialize(GetJson("/api/prefs")["prefs"]);
            PostJson("/api/prefs", "{\"dark\":true,\"scope\":{\"layout\":\"dual\",\"windowS\":30,\"enabled\":{\"targetTorque\":true,\"torque\":true,\"phaseA\":true}}}");
            var pf = (Dictionary<string, object>)GetJson("/api/prefs")["prefs"];
            var pfScope = (Dictionary<string, object>)pf["scope"];
            Assert((string)pfScope["layout"] == "dual" && Convert.ToInt32(pfScope["windowS"]) == 30, "scope prefs persisted");
            // Use the default triple layout for the acceptance screenshots.
            PostJson("/api/prefs", "{\"dark\":true,\"scope\":{\"layout\":\"triple\",\"windowS\":10}}");
            page.Command("Page.reload", null);
            page.WaitFor("Array.from(document.querySelectorAll('.uplot canvas')).some(canvas=>canvas.getClientRects().length)", "plan preview chart rendered");
            page.AssertLayout();
            page.Capture(outDir, "01_workbench_preview.png", "主工作区 · 组合与段编排和计划预览");
            Pass("T1 桌面窗口启动、WebView2 渲染、版本 v" + Version + " 一致性、布局和示波器配置持久化");

            // 2. Connect the virtual H723.
            var conn = PostJson("/api/connect", "{\"transport\":\"h723-virtual\",\"port\":\"\"}");
            Assert((bool)conn["connected"], "connected");
            page.WaitFor("document.querySelector('[data-params-ready=true]')!=null","initial board read before starting controls");
            Assert((string)conn["firmware"] == FirmwareVersion, "firmware " + FirmwareVersion);
            Assert((bool)conn["supportsStall"], "supportsStall");
            Pass("T2 虚拟 H723 v" + FirmwareVersion + " 连接握手（200 Hz 阻尼抖振堵转闭环）");

            // 3. Zero Torque + Preset check + 2s Closed-Loop Self-Test
            var z = PostJson("/api/zero-torque", "{}");
            Assert((bool)z["ok"], "zero torque ok");
            var verify = PostJson("/api/calibrate/verify", "{\"targetNm\":1.5,\"currentA\":2.0,\"speedRpm\":20}");
            var vObj = (Dictionary<string, object>)verify["verify"];
            double avgErr = Convert.ToDouble(vObj["avgErrorNm"]);
            Assert((bool)vObj["passed"] && Convert.ToInt32(vObj["samples"])>=10,"distinct self-test samples");
            Assert(avgErr <= 0.08, "verify closed-loop error <= 0.08 Nm, got " + avgErr);
            Pass(string.Format("T3 DYN-200 调零 + 稳态独立采样自检（目标 1.5 N·m，实测均值 {0} N·m，误差 ±{1} N·m）",
                vObj["avgMeasuredNm"], vObj["avgErrorNm"]));

            // 4. Group + Segment test: duration-limited group with ramp 1.0 -> 2.5 Nm
            string dualPayload = "{\"previewOnly\":false,\"groups\":[{\"name\":\"耐久组合\",\"enabled\":true,\"repeatPolicy\":\"duration\",\"repeatDurationS\":2.0,\"steps\":[{" +
                "\"name\":\"斜坡加载\",\"enabled\":true,\"mode\":\"dual\",\"durationS\":2.0," +
                "\"motorMode\":\"speed\",\"motorShape\":\"const\",\"motorStart\":20,\"motorEnd\":20,\"motorCurrentA\":2.0," +
                "\"brakeMode\":\"closed_nm\",\"brakeShape\":\"ramp\",\"brakeStart\":1.0,\"brakeEnd\":2.5}]}]}";
            PostJson("/api/run/start", dualPayload);
            page.WaitFor("Array.from(document.querySelectorAll('.uplot canvas')).filter(canvas=>canvas.getClientRects().length).length >= 3", "live oscilloscope rendered");
            page.Capture(outDir, "02_live_uplot_scope.png", "运行中 · 三联同步 uPlot 实时示波器");
            WaitRunFinished(10000);
            var hist = GetJson("/api/history");
            var samples = ToList(hist["samples"]);
            Assert(samples.Count >= 50, "recorded samples >= 50, got " + samples.Count);
            string csv = GetText("/api/export/csv");
            string html = GetText("/api/export/html");
            Assert(csv.Contains("target_torque_nm,dyn200_torque_nm"), "CSV header");
            Assert(html.Contains("MotorWorkbench v" + Version), "HTML report");
            File.WriteAllText(Path.Combine(outDir, "acceptance_run.csv"), csv, Encoding.UTF8);
            Pass(string.Format("T4 组合按时长循环（1.0→2.5 N·m）+ 实时示波器 + CSV/HTML 导出（{0} 帧）", samples.Count));

            // 5. Orthogonal Fixed Brake Voltage (5V) + Sine Motor Current (±0.8 A)
            string sinePayload = "{\"previewOnly\":false,\"groups\":[{\"name\":\"正反转组合\",\"enabled\":true,\"repeatPolicy\":\"once\",\"steps\":[{" +
                "\"name\":\"定压锁载正弦电流\",\"enabled\":true,\"mode\":\"dual\",\"durationS\":1.5," +
                "\"motorMode\":\"current\",\"motorShape\":\"sine\",\"motorStart\":0,\"motorEnd\":0,\"motorAmp\":0.8,\"motorFreqHz\":1.0," +
                "\"brakeMode\":\"direct_v\",\"brakeShape\":\"const\",\"brakeStart\":5.0,\"brakeEnd\":5.0}]}]}";
            PostJson("/api/run/start", sinePayload);
            WaitRunFinished(8000);
            var hSine = ToList(GetJson("/api/history")["samples"]);
            Assert(hSine.Count >= 30, "sine samples >= 30");
            double maxOutV = 0, minCur = 0, maxCur = 0;
            foreach (Dictionary<string, object> s in hSine)
            {
                if (s["outCmdV"] != null) maxOutV = Math.Max(maxOutV, Convert.ToDouble(s["outCmdV"]));
                if (s["phaseA"] != null)
                {
                    double c = Convert.ToDouble(s["phaseA"]);
                    if (c < minCur) minCur = c;
                    if (c > maxCur) maxCur = c;
                }
            }
            Assert(maxOutV >= 4.8 && minCur < -0.3 && maxCur > 0.3,
                string.Format("direct brake 5V + sine current check failed: outV={0}, cur=[{1},{2}]", maxOutV, minCur, maxCur));
            Pass(string.Format("T5 转动带载固定电压 (OUT1={0:F2} V) + 正弦电流正反转 ({1:F2}A ~ +{2:F2}A)", maxOutV, minCur, maxCur));

            // 6. Adaptive Kt Stall Closed-Loop Ramp (0.2 -> 2.0 Nm, lock 6V, ZERO reversal!)
            string stallPayload = "{\"previewOnly\":false,\"groups\":[{\"name\":\"堵转组合\",\"enabled\":true,\"repeatPolicy\":\"once\",\"steps\":[{" +
                "\"name\":\"堵转升矩\",\"enabled\":true,\"mode\":\"stall\",\"durationS\":2.0," +
                "\"stallLockV\":6.0,\"stallMaxCurrentA\":2.0,\"stallShape\":\"ramp\",\"stallStartNm\":0.2,\"stallEndNm\":2.0}]}]}";
            PostJson("/api/run/start", stallPayload);
            WaitRunFinished(8000);
            var hStall = ToList(GetJson("/api/history")["samples"]);
            Assert(hStall.Count >= 30, "stall samples >= 30");
            double minStallCur = 999;
            foreach (Dictionary<string, object> s in hStall)
                if (s["phaseA"] != null) minStallCur = Math.Min(minStallCur, Convert.ToDouble(s["phaseA"]));
            var lastStall = (Dictionary<string, object>)hStall[hStall.Count - 1];
            double stallMeas = Convert.ToDouble(lastStall["torque"]);
            double stallOut = Convert.ToDouble(lastStall["outCmdV"]);
            Assert(stallOut >= 5.8 && stallMeas >= 1.5 && minStallCur >= -0.02,
                string.Format("stall check failed: out={0}, meas={1}, minCur={2}", stallOut, stallMeas, minStallCur));
            Pass(string.Format("T6 虚拟板堵转闭环（抱死 {0:F1} V，终点 {1:F3} N·m，最低电流 {2:F3} A 无反转）", stallOut, stallMeas, minStallCur));

            page.ClickButton("试验台",false);
            VerifyAutoLoad(page, outDir);
            page.ClickButton("试验台",false);
            page.WaitFor("document.querySelector('nav[aria-label=主导航] [aria-current=page]')?.textContent==='试验台'","trial editor selected");
            page.ClickButton("三曲线对照",false);
            page.WaitFor("document.querySelector('.mw-trace canvas') && !!document.querySelector('input[aria-label=时间游标]')","live history and command trace");
            page.Capture(outDir,"34_trace.png","实测与下发 · 时间游标");
            page.ClickButton("计划预览",false);
            SetExperimentField(page,"select[aria-label=制动模式]","closed_nm");
            SetExperimentField(page,"select[aria-label=电机模式]","position");
            SetExperimentField(page,"select[aria-label=电机波形]","sine");
            page.SetNumber("幅值","180");
            page.WaitFor("document.querySelector('.mw-advice')?.innerText.includes('94.25') && document.querySelector('select[aria-label=制动模式]').value==='closed_nm'","speed conflict and independent brake");
            page.Capture(outDir,"35_speed.png","位置给定 · 期望速度核对");
            page.ClickButton("匹配 95 rpm",false);
            page.WaitFor("document.querySelector('.mw-advice')?.innerText.includes('期望 95')","opt-in speed matching");
            SetExperimentField(page,"select[aria-label=电机模式]","current");
            Assert(page.InputValue("幅值")=="2","restore motor-specific amplitude");
            Pass("V3 溯源条、三曲线游标、独立制动、95 rpm 显式匹配和按模式恢复");
            VerifyNumericInput(page, outDir);
            VerifySafetyReadback(page, outDir);
            VerifyCompiledPlan(page);
            VerifyConfirmedStops();
            page.ClickButton("试验台", false);
            page.ClickButton("检查限值", false);
            page.WaitFor("document.body.innerText.includes('板卡读回 · 相电流上限')", "effective current and voltage limits");
            page.Capture(outDir,"07_limits.png","试验台 · 限值预检");
            Pass("T12 新版界面显示生效限制");
            page.ClickButton("标准试验库",false);
            SelectPackage(page, "stiffness");
            page.WaitFor("document.querySelectorAll('[data-primary] input').length===3 && document.querySelector('[data-param=ff]').closest('details').open===false","three routine fields, tuning collapsed");
            page.Evaluate("document.querySelector('button[title=切换浅色外观]')?.click();Array.from(document.querySelectorAll('button')).find(b=>b.textContent.trim()==='知道了')?.click();true");
            Thread.Sleep(450);
            page.Capture(outDir,"10_routine.png","日常试验 · 三项输入与保护摘要");
            VerifyExperimentScope(page, outDir);
            SetExperimentField(page, "select[aria-label=运行设备]", "board");
            page.WaitFor("document.querySelector('[data-param=port]')?.closest('details').open===true","output encoder setup");
            page.Evaluate("(()=>{const e=document.querySelector('[data-param=port]');Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(e,'COM_TEST');e.dispatchEvent(new Event('input',{bubbles:true}));return true})()");
            page.ClickButton("保存台架设置",false);
            page.WaitFor("document.body.innerText.includes('已保存到本机')","saved fixture");
            page.ClickButton("恢复示例",false);
            page.WaitFor("document.querySelector('[data-param=port]').value===''","defaults restored");
            page.ClickButton("按当前装夹填入建议值",false);
            page.WaitFor("document.body.innerText.includes('已按装夹填入')","fixture bound before local load");
            page.ClickButton("载入已存设置",false);
            page.WaitFor("document.body.innerText.includes('装夹待重新导入')","local load detaches prior fixture");
            page.WaitFor("document.querySelector('[data-param=port]').value==='COM_TEST'","restored fixture");
            SetExperimentField(page, "select[aria-label=运行设备]", "demo");
            page.WaitFor("!document.querySelector('[data-param=port]')","no physical port in simulation");
            Pass("T13 日常三项输入、接线设置保存与恢复，演练免填串口");
            page.ClickButton("分析报告", false);
            AssertExperimentTab(page, "分析报告");
            StartLivePreview(page, "stiffness", "低载预检");
            AssertExperimentTab(page, "实时波形");
            page.WaitFor("Array.from(document.querySelectorAll('button')).some(b=>b.textContent.trim()==='停止试验'&&b.getClientRects().length)",
                "stop button during low-load precheck");
            page.Capture(outDir,"08_stiffness.png","试验库 · 低载演练实时波形");
            page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes('单圈无法评价') === true","single-cycle report with no repeatability claim",30000);
            AssertExperimentTab(page, "分析报告");
            page.WaitFor("(() => {const r=document.querySelector('iframe[title=运行报告]')?.getBoundingClientRect();" +
                "return !!r&&r.height>innerHeight/2&&r.bottom<=innerHeight+1;})()", "report fills its viewport");
            page.WaitFor("document.querySelector('a[download][href^=\"/api/experiments/report?runId=\"]')?.textContent.trim()==='下载报告'", "report download");
            Thread.Sleep(350);
            page.Capture(outDir,"09_stiffness_report.png","合成演练 · 刚度报告与曲线");
            page.ClickButton("实时波形", false);
            AssertExperimentTab(page, "实时波形");
            page.ClickButton("分析报告", false);
            AssertExperimentTab(page, "分析报告");
            Pass("T14 双向刚度演练切换实时波形，完成后自动显示分析报告");
            page.ClickButton("按当前装夹填入建议值",false);
            page.WaitFor("Math.abs(Number(document.querySelector('[data-param=ff]').value)-1/1.4)<1e-8","import direct");
            page.ClickButton("按草稿峰值与周期重算增益",false);
            page.WaitFor("!Array.from(document.querySelectorAll('button')).find(b=>b.textContent.includes('按当前装夹填入')).disabled && !document.querySelector('[role=alert]')","recompute draft");
            SelectPackage(page, "backlash");
            page.WaitFor("document.querySelector('[data-param=rated]')!=null && !document.querySelector('[aria-label=试验参数] input[type=checkbox]')", "direct start without confirmation");
            page.ClickButton("开始演练",false);
            page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes('10 圈平均峰间角差')===true","Python backlash report",40000);
            page.Evaluate("document.querySelector('iframe[title=运行报告]').scrollIntoView();true");
            Thread.Sleep(450);
            page.Capture(outDir,"11_backlash.png","背隙 · Python 逐圈报告");
            page.ClickButton("准备复测",false);
            page.WaitFor("!document.querySelector('[data-param=sample]').value && document.body.innerText.includes('复测草稿')","fresh repeat with no specimen");
            Assert(!(bool)GetJson("/api/state")["running"],"preparing repeat must not start motion");
            SetExperimentField(page,"[data-param=rated]","17");
            page.ClickButton("按当前装夹填入建议值",false);
            page.WaitFor("document.querySelector('[data-param=rated]').value==='17' && document.body.innerText.includes('保留 1 项手填')","manual value retained");
            page.ClickButton("撤销填入",false);
            Pass("准备复测清空样品号、手填值优先、可撤销且不启动");
            SelectPackage(page, "stiffness");
            page.WaitFor("document.querySelector('[data-param=peak]')?.value==='10' && document.body.innerText.includes('已按装夹填入')","draft retained");
            Pass("外部脚本十圈报告、显式导入、按草稿重算及跨包保留");
            VerifyThermalEquilibrium(page, outDir);
            PostJson("/api/run/start", Json.Serialize(new {previewOnly=true,steps=new[]{
                new {mode="sine_stall",stallServo="position",durationS=4,sineStallPeakNm=20,sineStallPeriodS=4,stallLockV=6,stallMaxCurrentA=5}
            }}));
            WaitRunFinished(30000);
            var sineState=GetJson("/api/state");
            Assert((bool)sineState["stopConfirmed"] && string.IsNullOrEmpty((string)sineState["lastError"]),
                "sine identification and tracking: "+sineState["status"]+" "+sineState["lastError"]);
            Pass("T15 虚拟台架正负寻峰、保持、正弦跟踪及停止");

            PostJson("/api/disconnect", "{}");
            WriteReport(Path.Combine(outDir, "report.html"), true, null);
            Console.WriteLine("GUI_ACCEPTANCE_PASS (" + Results.Count + "/" + Results.Count + ")");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("GUI_ACCEPTANCE_FAIL: " + ex);
            WriteReport(Path.Combine(outDir, "report.html"), false, ex.Message);
            return 1;
        }
        finally
        {
            if (originalPrefs != null)
            {
                try { PostJson("/api/prefs", originalPrefs); }
                catch (Exception ex) { Console.WriteLine("Failed to restore GUI preferences: " + ex.Message); }
            }
            if (page != null) page.Dispose();
            if (proc != null && !proc.HasExited)
            {
                try { proc.CloseMainWindow(); if (!proc.WaitForExit(3000)) proc.Kill(); } catch { }
            }
            RemoveTemporaryProfile(profile);
        }
    }

    static void VerifyExperimentScope(BrowserPage page, string outDir)
    {
        const string scopeBounds = "document.querySelector('[data-experiment-scope]').getBoundingClientRect()";
        const string paramsBounds = "document.querySelector('[aria-label=试验参数]')?.getBoundingClientRect()";
        const string globalScopeKey = "localStorage.getItem('mwb_scope_prefs_v2')";
        string browserPrefs = (string)page.Evaluate(globalScopeKey);
        string savedPrefs = Json.Serialize(((Dictionary<string, object>)GetJson("/api/prefs")["prefs"])["scope"]);
        string[] stiffness = { "targetTorque", "torque", "angle", "phaseA" };
        page.ClickButton("实时波形", false);
        AssertExperimentScope(page, "双联", "全部", 2, stiffness);
        Assert(object.Equals(page.Evaluate("Array.from(document.querySelectorAll('[data-experiment-scope] button')).every(b=>b.textContent.trim()!=='拟合预测')"), true),
            "thermal fitting control is scoped to the heat-balance experiment");
        SelectPackage(page, "thermal-equilibrium");
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        page.ClickButton("拟合预测", false);
        page.WaitFor("Array.from(document.querySelectorAll('[data-experiment-scope] [role=status]')).some(el=>" +
            "el.textContent.trim()==='当前温升数据太少，请稍后再试')", "friendly fit message before any heating data");
        page.WaitFor("(() => {const panes=Array.from(document.querySelectorAll('[data-experiment-scope] [data-scope-pane]'));" +
            "return panes.map(p=>p.dataset.channels.split(/\\s+/).sort().join(' ')).join('|')==='motorCmd phaseA torque|mosC motorC';})()",
            "thermal scope keeps temperature and load in separate panes");
        page.ClickButton("板载 NTC", false);
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels.Concat(new[] { "ntcC" }).ToArray());
        page.ClickButton("板载 NTC", false);
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        double splitWidth = Convert.ToDouble(page.Evaluate(scopeBounds + ".width"));
        page.WaitFor("(() => {const s=" + scopeBounds + ";const p=" + paramsBounds + ";" +
            "return p?.width>=300&&p.width<=421&&Math.abs(p.left-document.querySelector('.package-shelf').getBoundingClientRect().right)<=1&&Math.abs(p.right-s.left)<=1&&Math.abs(s.right-innerWidth)<=1;})()",
            "full-width experiment workspace with side-by-side parameters and scope");

        page.WaitFor("(() => {const b=document.querySelector('[data-experiment-scope] button[data-channel=motorC]');" +
            "if(!b)return false;b.click();return true;})()", "toggle motor temperature channel");
        page.ClickButton("单图", false);
        page.ClickButton("5s", false);
        AssertExperimentScope(page, "单图", "5s", 1, ThermalChannels.Where(ch => ch != "motorC").ToArray());
        page.Capture(outDir, "19_experiment_scope_override.png", "试验库 · 参数双栏与手动波形设置");

        page.ClickButton("收起参数", false);
        page.WaitFor("(() => {const s=" + scopeBounds + ";const p=" + paramsBounds + ";" +
            "return (!p||p.width===0)&&Math.abs(s.left-document.querySelector('.package-shelf').getBoundingClientRect().right)<=1&&Math.abs(s.right-innerWidth)<=1&&s.width>" +
            splitWidth.ToString(CultureInfo.InvariantCulture) + ";})()", "collapsed parameters give all the width to the scope");
        page.ClickButton("恢复包默认通道", false);
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        page.Capture(outDir, "20_experiment_scope_restored.png", "试验库 · 收起参数并恢复热平衡默认双轨");

        page.ClickButton("全屏", false);
        page.WaitFor("(() => {const s=" + scopeBounds + ";" +
            "return Math.abs(s.left)<=1&&Math.abs(s.top-document.querySelector('header').getBoundingClientRect().bottom)<=1&&Math.abs(s.right-innerWidth)<=1&&Math.abs(s.bottom-innerHeight)<=1;})()",
            "experiment scope overlays the viewport in fullscreen");
        page.Capture(outDir, "21_experiment_scope_fullscreen.png", "试验库 · 波形全屏并保留急停");
        try {
            foreach(int width in new[]{640,800,1024,1200,1280,1440,1920}) {
                page.Command("Emulation.setDeviceMetricsOverride",new {width,height=800,deviceScaleFactor=1,mobile=false});
                page.WaitFor("(()=>{const stop=Array.from(document.querySelectorAll('header button')).find(b=>b.innerText.trim()==='急停');"+
                    "if(!stop)return false;const r=stop.getBoundingClientRect(),h=document.querySelector('header').getBoundingClientRect();"+
                    "return r.left>=0&&r.right<=innerWidth&&r.top>=0&&r.bottom<=innerHeight&&r.width>0&&"+
                    "stop.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2))&&"+
                    "Math.abs(document.querySelector('[data-experiment-scope]').getBoundingClientRect().top-h.bottom)<=1})()",
                    "fullscreen ESTOP hit target at "+width);
            }
        } finally {page.Command("Emulation.clearDeviceMetricsOverride",null);}
        Pass("全屏急停可点击 · 640、800、1024、1200、1280、1440、1920 像素");
        page.ClickButton("分屏", false);
        page.ClickButton("展开参数", false);
        page.WaitFor("(" + paramsBounds + ")?.width>0", "parameters drawer expands again");

        page.ClickButton("单图", false);
        SelectPackage(page, "load-sweep");
        AssertExperimentScope(page, "三联", "全部", 3, "targetTorque", "torque", "speed", "phaseA", "outCmdV", "outMeasV");
        SelectPackage(page, "backlash");
        AssertExperimentScope(page, "双联", "全部", 2, stiffness);
        SelectPackage(page, "stiffness");
        AssertExperimentScope(page, "双联", "全部", 2, stiffness);
        Assert((string)page.Evaluate(globalScopeKey) == browserPrefs, "experiment scope leaves global browser preferences untouched");
        Assert(Json.Serialize(((Dictionary<string, object>)GetJson("/api/prefs")["prefs"])["scope"]) == savedPrefs,
            "experiment scope leaves saved workbench preferences untouched");
        Pass("试验库四包默认波形、独立手调与恢复、参数收起展开和全屏");
    }

    static void AssertExperimentScope(BrowserPage page, string layout, string window, int paneCount, params string[] channels)
    {
        AssertExperimentTab(page, "实时波形");
        string expected = Json.Serialize(string.Join(" ", channels.OrderBy(ch => ch, StringComparer.Ordinal)));
        page.WaitFor("(() => {const scope=document.querySelector('[data-experiment-scope]');if(!scope)return false;" +
            "const toggles=Array.from(scope.querySelectorAll('button[data-channel]'));" +
            "const enabled=toggles.filter(b=>b.getAttribute('aria-pressed')==='true').map(b=>b.dataset.channel).sort().join(' ');" +
            "const selected=Array.from(scope.querySelectorAll('button[aria-pressed=true]:not([data-channel])')).map(b=>b.textContent.trim());" +
            "const panes=Array.from(scope.querySelectorAll('[data-scope-pane]'));" +
            "return toggles.length===14&&enabled===" + expected +
            "&&selected.includes(" + Json.Serialize(layout) + ")&&selected.includes(" + Json.Serialize(window) +
            ")&&panes.length===" + paneCount + "&&panes.every(p=>{const r=p.querySelector('.uplot canvas')?.getBoundingClientRect();" +
            "return r?.width>0&&r.height>0;});})()", layout + " / " + window + " / " + expected);
    }

    static void AssertExperimentTab(BrowserPage page, string caption)
    {
        page.WaitFor("Array.from(document.querySelectorAll('[role=tab][aria-selected=true]')).some(" +
            "tab=>tab.textContent.trim()===" + Json.Serialize(caption) + "&&tab.getClientRects().length)", caption + " tab selected");
    }

    static void VerifyThermalEquilibrium(BrowserPage page, string outDir)
    {
        SelectPackage(page, "thermal-equilibrium");
        page.WaitFor("document.querySelector('[data-param=mode]')?.value==='fixed-current' && " +
            "Array.from(document.querySelectorAll('details summary > strong')).filter(s=>!s.closest('details').open&&" +
            "['热平衡判定','台架与室温','安全保护','高级整定（一般不用改）'].includes(s.textContent.trim())).length===4",
            "thermal experiment and collapsed settings");
        page.WaitFor("document.querySelector('[data-param=ntcRole]')?.value==='ignore' && " +
            "document.querySelector('[data-param=slipDeg]')?.value==='0' && document.querySelector('[data-param=slipRpm]')?.value==='0' && " +
            "document.querySelector('[data-param=mosTripC]')?.value==='93' && " +
            "document.querySelector('[data-param=currentA][aria-label=目标相电流]')?.value==='4' && " +
            "!document.querySelector('[data-param=targetTorqueNm],[data-param=ktNmPerA],[data-param=minRunS]," +
            "[data-param=fastPredict],[data-param=minFitS],[data-param=ntcTripC],[data-param=targetTempC],[data-param=mosLimitC]')",
            "fixed-current defaults and only the applicable inputs");
        page.Evaluate("document.querySelector('[data-param=ntcRole]').closest('details').querySelector('summary').click();true");
        SetExperimentField(page, "[data-param=ntcRole]", "monitor");
        page.WaitFor("document.querySelector('[data-param=ntcTripC][aria-label=\"板载 NTC 保护温度\"]')?.value==='85'",
            "NTC protection temperature appears for external monitoring");
        SetExperimentField(page, "[data-param=ntcTripC]", "");
        SetExperimentField(page, "[data-param=ntcRole]", "ambient");
        page.WaitFor("!document.querySelector('[data-param=ntcTripC]')", "ambient sensing hides the NTC protection temperature");
        SetExperimentField(page, "[data-param=ntcRole]", "ignore");
        page.Evaluate("document.querySelector('[data-param=ntcRole]').closest('details').querySelector('summary').click();true");
        page.ClickButton("按当前装夹填入建议值", false);
        page.WaitFor("document.querySelector('[data-param=currentA]')?.value==='8.8'", "rated stall phase-current suggestion");
        SetExperimentField(page, "[data-param=sample]", "GUI-Thermal");
        SetExperimentField(page, "[data-param=currentA]", "4");
        page.ClickButton("预检参数", false);
        page.WaitFor("document.body.innerText.includes('预检通过')", "thermal preflight against virtual board readback");
        page.WaitFor("Array.from(document.querySelectorAll('[data-primary] [data-param]')).every(e=>{const r=e.getBoundingClientRect();" +
            "const s=e.closest('section').getBoundingClientRect();return r.left>=s.left && r.right<=s.right && r.right<=innerWidth;})",
            "thermal form controls fit the panel");
        page.Evaluate("document.querySelector('.package-shelf [aria-pressed=true]').scrollIntoView({block:'start'});true");
        page.AssertLayout();
        page.Capture(outDir, "15_thermal_setup.png", "堵转热平衡 · 额定参数导入、恒流设定与预检");
        VerifyThermalLive(page, outDir);
        VerifyThermalReport(page, outDir, "国标热平衡达标", "16_thermal_fixed.png", "恒流测定 · 国标热平衡报告",
            new[] { "FixedCurrent" });
        VerifyThermalFitAfterStop(page, outDir);
        Pass("堵转热平衡模式 A · 试验包、额定参数建议、可编辑设置、恒流闭环、停止确认和报告导出");

        SetExperimentField(page, "[data-param=currentA]", "");
        SetExperimentField(page, "[data-param=mode]", "target-temp");
        page.WaitFor("document.querySelector('[data-param=startCurrentA]')?.value==='8.8' && " +
            "document.querySelector('[data-param=maxCurrentA]')?.value==='8.8' && " +
            "document.querySelector('[data-param=mosLimitC]')?.value==='90' && document.querySelector('[data-param=verifyS]')?.value==='1800' && " +
            "document.querySelector('[data-param=approachMarginC][aria-label=\"提前切入控温温差\"]')?.value==='12' && " +
            "!document.querySelector('[data-param=currentA],[data-param=settleProbeS],[data-param=probeFitS]')",
            "target-temperature defaults and the fixture's rated current suggestions");
        SetExperimentField(page, "[data-param=startCurrentA]", "5");
        SetExperimentField(page, "[data-param=maxCurrentA]", "8");
        // The virtual motor settles below 95 °C when its MOS regulates at 85 °C.
        SetExperimentField(page, "[data-param=mosLimitC]", "85");
        page.ClickButton("预检参数", false);
        page.WaitFor("document.body.innerText.includes('预检通过')", "target-temperature thermal preflight");
        VerifyThermalTargetLive(page, outDir);
        string report = VerifyThermalReport(page, outDir, "目标温度热平衡达标", "17_thermal_target.png", "目标温度寻优 · 恒流复核报告",
            new[] { "PreHeat", "SeekCurrent", "VerifyHold" });
        Assert(report.Contains("驱动 MOS 限温主导热平衡"),
            "target-temperature report identifies MOS as the limiting channel");
        Assert(report.Contains("阶段分界 · 快速预热") &&
            new[] { "控温寻流", "开环恒流复核" }.All(label => report.Contains("<title>" + label + " · ")),
            "target-temperature report plots control phase boundaries");
        var insideReport = (Dictionary<string, object>)page.Evaluate("(() => {const r=document.querySelector('iframe[title=运行报告]').getBoundingClientRect();" +
            "return {x:r.left+r.width/2,y:(Math.max(r.top,0)+Math.min(r.bottom,innerHeight))/2};})()");
        page.Command("Input.dispatchMouseEvent", new {
            type = "mouseWheel", x = insideReport["x"], y = insideReport["y"], deltaX = 0, deltaY = 540
        });
        Thread.Sleep(300);
        page.Capture(outDir, "18_thermal_chart.png", "目标温度寻优 · 温度、电流、扭矩与复核窗口曲线");
        Pass("堵转热平衡模式 B · 预测 PI 控温寻流、MOS 主导开环恒流复核和报告导出");
        VerifyRotaryThermal(page, outDir);
    }

    static void VerifyRotaryThermal(BrowserPage page, string outDir)
    {
        page.ClickButton("实时波形", false);
        SetExperimentField(page, "[data-param=mode]", "fixed-current");
        SetExperimentField(page, "[data-param=workMode]", "rotary");
        string[] rotaryChannels = ThermalChannels.Concat(new[] { "speed" }).ToArray();
        AssertExperimentScope(page, "双联", "全部", 2, rotaryChannels);
        page.WaitFor("document.querySelector('[data-param=speedRpm]')?.value==='50' && " +
            "document.querySelector('[data-param=loadTorqueNm]')?.value==='0' && " +
            "document.querySelector('[data-param=rotaryCurrentLimitA]')?.value==='20' && " +
            "!document.querySelector('[data-param=currentA],[data-param=volts],[data-param=slipRpm],[data-param=slipDeg]," +
            "[data-param=startTorqueNm],[data-param=maxTorqueNm]')", "rotary mode A only shows applicable inputs");
        page.Evaluate("document.querySelector('[data-experiment-scope] button[data-channel=speed]').click();true");
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        page.ClickButton("恢复包默认通道", false);
        AssertExperimentScope(page, "双联", "全部", 2, rotaryChannels);
        SetExperimentField(page, "[data-param=speedRpm]", "-73.5");
        SetExperimentField(page, "[data-param=loadTorqueNm]", "5");
        page.ClickButton("预检参数", false);
        page.WaitFor("document.body.innerText.includes('预检通过')", "negative rotary speed and closed-loop load pass preflight");
        page.AssertLayout();
        page.Capture(outDir, "28_thermal_rotary_setup.png", "恒速转动带载 · 反转、闭环扭矩及默认转速波形");
        string fixedReport = VerifyThermalReport(page, outDir, "国标热平衡达标", "29_thermal_rotary_fixed.png",
            "恒速转动模式 A · 反转恒载热平衡报告", new[] { "FixedCurrent" });
        Assert(fixedReport.Contains("<title>恒速 -73.5 rpm 带载") && fixedReport.Contains("<title>给定负载</title>"),
            "mode A rotary report carries signed speed and torque trace");

        SetExperimentField(page, "[data-param=mode]", "target-temp");
        SetExperimentField(page, "[data-param=speedRpm]", "50");
        SetExperimentField(page, "[data-param=mosLimitC]", "90");
        page.WaitFor("document.querySelector('[data-param=startTorqueNm]')?.value==='5' && " +
            "document.querySelector('[data-param=maxTorqueNm]')?.value==='15' && " +
            "!document.querySelector('[data-param=loadTorqueNm],[data-param=startCurrentA],[data-param=maxCurrentA]')",
            "rotary mode B shows torque-seeking inputs");
        page.ClickButton("预检参数", false);
        page.WaitFor("document.body.innerText.includes('预检通过')", "rotary torque seeking passes preflight");
        string targetReport = VerifyThermalReport(page, outDir, "目标温度热平衡达标", "30_thermal_rotary_target.png",
            "恒速转动模式 B · 50 rpm 最大持续转动扭矩与恒载复核", new[] { "PreHeat", "SeekCurrent", "VerifyHold" });
        Assert(targetReport.Contains("<title>恒速 50 rpm 带载") && targetReport.Contains("最大持续转动扭矩") &&
            targetReport.Contains("对应实测相电流") && targetReport.Contains("恒载复核"), "rotary mode B report labels the sustained load");

        page.ClickButton("实时波形", false);
        SetExperimentField(page, "[data-param=workMode]", "stall");
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        page.WaitFor("document.querySelector('[data-param=startCurrentA]')?.value==='5' && " +
            "document.querySelector('[data-param=volts]') && " +
            "!document.querySelector('[data-param=speedRpm],[data-param=startTorqueNm],[data-param=maxTorqueNm]," +
            "[data-param=rotaryCurrentLimitA]')", "switching back restores the minimal stalled-motor form");
        Pass("恒速转动带载模式 A/B · 工况参数切换、转速通道联动、反转负载、50 rpm 寻优及报告导出");
    }

    static void SelectPackage(BrowserPage page, string id)
    {
        var labels = new Dictionary<string,string> {{"stiffness","双向准静态刚度"},{"backlash","低扭矩背隙"},
            {"thermal-equilibrium","电机热平衡"},{"load-sweep","恒速负载扫点"}};
        page.ClickButton(labels[id],true);
        page.WaitFor("document.querySelector('.package-shelf [aria-pressed=true] strong')?.innerText==="+Json.Serialize(labels[id])+
            " && document.querySelector('.experiment-actions strong')?.innerText==="+Json.Serialize(labels[id]),"selected package "+id);
    }

    static void SetExperimentField(BrowserPage page, string selector, string value)
    {
        string find = "document.querySelector(" + Json.Serialize(selector) + ")";
        string encoded = Json.Serialize(value);
        page.WaitFor("(() => {const e=" + find + "; if(!e||e.matches(':disabled')||" +
            "(e.tagName==='SELECT'&&!Array.from(e.options).some(o=>o.value===" + encoded + ")))return false;" +
            "Object.getOwnPropertyDescriptor(Object.getPrototypeOf(e),'value').set.call(e," + encoded + ");" +
            "e.dispatchEvent(new Event(e.tagName==='SELECT'?'change':'input',{bubbles:true})); return true;})()", "editable " + selector);
        page.WaitFor(find + "?.value===" + encoded, selector + " retains edited value");
    }

    static void StartLivePreview(BrowserPage page, string packageId, string caption, string timing = "guiRealtime")
    {
        // Pace selected previews so the WebView can observe the run before it finishes.
        page.Evaluate("window.mwbPreviewFetch = window.fetch; window.fetch = (url, init) => {" +
            " if(url==='/api/experiments/start' && init?.method==='POST') {" +
            "   const body=JSON.parse(init.body);" +
            "   if (body.id===" + Json.Serialize(packageId) + " && body.simulate===true) {" +
            "     init={...init,body:JSON.stringify({...body,[" + Json.Serialize(timing) + "]:true})};" +
            "   }" +
            " }" +
            " return window.mwbPreviewFetch(url,init);" +
            "};true");
        try { page.ClickButton(caption, false); }
        finally { page.Evaluate("window.fetch=window.mwbPreviewFetch; delete window.mwbPreviewFetch; true"); }
    }

    static void VerifyThermalLive(BrowserPage page, string outDir)
    {
        SetExperimentField(page, "[data-param=currentA]", "8");
        page.ClickButton("预检参数", false);
        page.WaitFor("document.body.innerText.includes('预检通过')", "thermal live preflight on the virtual board");
        StartLivePreview(page, "thermal-equilibrium", "开始演练");
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        page.WaitFor("document.querySelector('dl[aria-label=实时遥测]')?.innerText.includes('恒流升温与判稳') && " +
            "Array.from(document.querySelectorAll('button')).some(b=>b.getClientRects().length&&b.textContent.trim()==='停止试验')",
            "thermal live readings in the fixed-current phase", 15000);
        page.WaitFor("/^-?[0-9]+\\.[0-9]+ °C$/.test(document.querySelector('[data-thermal-mos]')?.textContent.trim()) && " +
            "/^-?[0-9]+\\.[0-9]+ °C\\/h$/.test(document.querySelector('[data-thermal-slope]')?.textContent.trim())",
            "numeric MOS temperature and live coil temperature slope", 15000);
        page.Capture(outDir, "22_experiment_thermal_live.png", "堵转热平衡 · 恒流运行中的负载与温度波形");
        page.WaitFor("Number(" + ThermalPlot + "?.dataset.xMax)>=45", "both heating curves past the startup ramp", 55000);
        double liveEnd = Convert.ToDouble(page.Evaluate("Number(" + ThermalPlot + ".dataset.xMax)"));
        AssertThermalFit(page, liveEnd);
        page.Capture(outDir, "23_experiment_thermal_fit.png", "运行中拟合预测 · 线圈与驱动 MOS 温升外推和预计达标时刻");
        page.ClickButton("停止试验", false);
        WaitRunFinished(15000);
        Assert((bool)GetJson("/api/state")["stopConfirmed"], "operator stop confirmed for the virtual H723");
        SetExperimentField(page, "[data-param=currentA]", "4");
    }

    static void VerifyThermalTargetLive(BrowserPage page, string outDir)
    {
        StartLivePreview(page, "thermal-equilibrium", "开始演练", "guiPaced");
        string stage = ThermalTelemetry + "?.firstElementChild?.querySelector('dd')?.textContent.trim()";
        page.WaitFor(stage + "==='快速预热' && !" + ThermalFitResult,
            "mode B preheat without a prediction overlay", 15000);
        AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
        string seeking = stage + "==='控温寻流'";
        page.WaitFor(seeking + " && " + DualThermalForecast("SeekCurrent"),
            "mode B automatically displays coil and MOS projections and targets during current seeking", 45000);

        string anchor = "Number(" + ThermalFitResult + "?.dataset.thermalFitAnchor)";
        double firstAnchor = Convert.ToDouble(page.Evaluate(anchor));
        double unzoomedEnd = ZoomThermalPlot(page, .2);
        page.WaitFor("Number(" + ThermalPlot + "?.dataset.xMax)<" + unzoomedEnd.ToString(CultureInfo.InvariantCulture),
            "manual zoom during mode B live fitting");
        string viewport = "(() => {const p=" + ThermalPlot + "?.dataset;" +
            "return p && [p.xMin,p.xMax,p.yMin,p.yMax].join(' / ');})()";
        string zoomed = (string)page.Evaluate(viewport);
        double previousAnchor = firstAnchor;
        for (int update = 0; update < 2; update++)
        {
            page.WaitFor(seeking + " && " + DualThermalForecast("SeekCurrent") + " && " + anchor + ">" +
                previousAnchor.ToString(CultureInfo.InvariantCulture), "next fit of new current-seeking samples", 12000);
            previousAnchor = Convert.ToDouble(page.Evaluate(anchor));
        }
        Assert(object.Equals(page.Evaluate(viewport), zoomed), "mode B fit refresh preserves the manually zoomed axes");

        page.AssertLayout();
        page.Capture(outDir, "27_thermal_seek_live_fit.png", "模式 B · 控温寻流期间刷新双路拟合并保留手动缩放");

        page.ClickButton("取消拟合", false);
        string elapsed = "Number.parseFloat(" + ThermalTelemetry + "?.children[1]?.querySelector('dd')?.textContent)";
        double cancelledAt = Convert.ToDouble(page.Evaluate(elapsed));
        page.WaitFor(seeking + " && " + elapsed + ">=" +
            (cancelledAt + 12).ToString(CultureInfo.InvariantCulture) + " && !" + ThermalFitResult +
            " && !" + ThermalPlot + "?.hasAttribute('data-thermal-fit')",
            "mode B stays cancelled as more samples arrive", 8000);
        page.ClickButton("拟合预测", false);
        page.WaitFor(DualThermalForecast("SeekCurrent"), "mode B resumes the prediction when requested");
        page.ClickButton("停止试验", false);
        WaitRunFinished(15000);
        Assert((bool)GetJson("/api/state")["stopConfirmed"], "mode B live preview confirms operator stop");
        page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes('aborted_cancelled') && " +
            "document.querySelector('a[download][href^=\"/api/experiments/report?runId=\"]')!=null", "operator stop opens the downloadable partial report");
        Pass("堵转热平衡模式 B 实时波形 · 控温时自动打开并刷新双路拟合、目标参考线、缩放保持和手动取消");
    }

    static string VerifyThermalReport(BrowserPage page, string outDir, string conclusion, string screenshot, string caption,
        string[] stages)
    {
        page.ClickButton("开始演练", false);
        page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes(" + Json.Serialize(conclusion) +
            ")===true", conclusion, 40000);
        var state = GetJson("/api/state");
        Assert((bool)state["stopConfirmed"] && string.IsNullOrEmpty((string)state["lastError"]), "thermal run confirms stop");
        string folder = (string)state["archivePath"];
        var rows = File.ReadLines(Path.Combine(folder, "measurement.csv")).Select(row => row.Split(',')).ToArray();
        var actualStages = rows.Skip(1).Select(row => row[1]).Distinct().ToArray();
        Assert(stages.SequenceEqual(actualStages.Where(s => s != "Lock")),
            "thermal stages " + string.Join(", ", actualStages));
        int coil = Array.IndexOf(rows[0], "coil_c"), mos = Array.IndexOf(rows[0], "mos_c");
        Assert(coil >= 0 && mos >= 0 && rows.Skip(1).Any(row => row[mos].Length > 0 && row[mos] != row[coil]),
            "thermal measurement CSV records independent coil and MOS readings");
        page.WaitFor("document.querySelector('a[download][href^=\"/api/experiments/report?runId=\"]')!=null", "thermal report download link");
        string report = GetText("/api/experiments/report");
        Assert(report.Contains(conclusion) && report.Contains("<svg") && report.Contains("<title>驱动 MOS</title>") &&
            report.Contains("实测平衡 MOS 温度"), "thermal HTML download contains independent MOS trace and equilibrium reading");
        File.WriteAllText(Path.Combine(outDir, Path.ChangeExtension(screenshot, ".html")), report, Encoding.UTF8);
        page.Evaluate("document.querySelector('iframe[title=运行报告]').scrollIntoView({block:'start'});true");
        Thread.Sleep(250);
        page.AssertLayout();
        page.Capture(outDir, screenshot, caption);
        return report;
    }

    static void AssertThermalFit(BrowserPage page, double measuredEnd)
    {
        page.ClickButton("拟合预测", false);
        page.WaitFor(DualThermalForecast() + " && Number(" + ThermalPlot + "?.dataset.xMax)>" +
            measuredEnd.ToString(CultureInfo.InvariantCulture),
            "coil and MOS forecasts share the extended uPlot X axis and fit in the summary strip");
    }

    static string DualThermalForecast(string phase = null)
    {
        string stageFit = phase == null ? "" : " && r.dataset.thermalFitPhase===" + Json.Serialize(phase) +
            " && p.closest('[data-scope-pane]').dataset.thermalTargets==='motorC mosC'";
        return "(() => {const p=" + ThermalPlot + ",r=" + ThermalFitResult + ";" +
            "return Boolean(p?.dataset.thermalFit==='motorC mosC'" +
            " && /线圈预计 [0-9.]+ °C \\(R² -?[0-9.]+\\)/.test(r?.textContent) && " +
            "/MOS 预计 [0-9.]+ °C \\(R² -?[0-9.]+\\)/.test(r.textContent) && " +
            "r.textContent.includes('预计达标') && r.scrollWidth<=r.clientWidth" + stageFit + ");})()";
    }

    static double ZoomThermalPlot(BrowserPage page, double anchorFraction = .5)
    {
        return Convert.ToDouble(page.Evaluate("(() => {const plot=" + ThermalPlot +
            ",target=plot.querySelector('.u-over'),r=target.getBoundingClientRect(),xMax=Number(plot.dataset.xMax);" +
            "target.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,deltaY:-120," +
            "clientX:r.left+r.width*" + anchorFraction.ToString(CultureInfo.InvariantCulture) +
            ",clientY:r.top+r.height/2}));return xMax;})()"));
    }

    static void VerifyThermalFitAfterStop(BrowserPage page, string outDir)
    {
        page.ClickButton("实时波形", false);
        page.Command("Emulation.setDeviceMetricsOverride", new { width = 1280, height = 800, deviceScaleFactor = 1, mobile = false });
        try
        {
            page.WaitFor("innerWidth===1280 && (() => {const dl=document.querySelector('dl[aria-label=实时遥测]');" +
                "const fields=Array.from(dl?.children||[]);return fields.length>=6 && " +
                "fields.every(el=>el.offsetTop===fields[0].offsetTop && Array.from(el.children).every(cell=>cell.scrollWidth<=cell.clientWidth+1));})()",
                "one row of unclipped thermal telemetry at 1280 px");
            page.WaitFor("Array.from(document.querySelectorAll('header button')).some(b=>b.textContent.trim()==='急停' && " +
                "b.getBoundingClientRect().right<=innerWidth && b.getBoundingClientRect().width>0)", "emergency stop visible at 1280 px");
            AssertExperimentScope(page, "双联", "全部", 2, ThermalChannels);
            if (object.Equals(page.Evaluate("!!document.querySelector('[data-thermal-fit-result]')"), true))
                page.ClickButton("取消拟合", false);
            page.WaitFor("Number(" + ThermalPlot + "?.dataset.xMax)>=1800 && !" + ThermalPlot + "?.hasAttribute('data-thermal-fit')",
                "stopped thermal run retains the measured trace");
            double measuredStart = Convert.ToDouble(page.Evaluate("Number(" + ThermalPlot + ".dataset.xMin)"));
            double measuredEnd = Convert.ToDouble(page.Evaluate("Number(" + ThermalPlot + ".dataset.xMax)"));
            AssertThermalFit(page, measuredEnd);
            page.Capture(outDir, "25_experiment_thermal_fit_after_stop.png", "停机后拟合预测 · 全部实测温升及平衡参考线");
            double predictedEnd = ZoomThermalPlot(page);
            page.WaitFor("Number(" + ThermalPlot + "?.dataset.xMax)<" + predictedEnd.ToString(CultureInfo.InvariantCulture),
                "manual zoom of the fitted temperature pane");
            page.ClickButton("取消拟合", false);
            page.WaitFor("!document.querySelector('[data-thermal-fit-result]') && !" + ThermalPlot + "?.hasAttribute('data-thermal-fit') && " +
                "Math.abs(Number(" + ThermalPlot + "?.dataset.xMin)-" +
                measuredStart.ToString(CultureInfo.InvariantCulture) + ")<0.01 && " +
                "Math.abs(Number(" + ThermalPlot + "?.dataset.xMax)-" +
                measuredEnd.ToString(CultureInfo.InvariantCulture) + ")<0.01",
                "cancel removes the fit overlay and restores the measured uPlot X axis");
            page.Capture(outDir, "24_experiment_thermal_fit_cleared.png", "取消拟合 · 恢复实测时间轴");
        }
        finally { page.Command("Emulation.clearDeviceMetricsOverride", null); }
        Pass("热平衡实时遥测 · 驱动 MOS、温升斜率、NTC 默认关闭、运行中和停机后拟合、取消后恢复时间轴");
    }

    static void VerifyAutoLoad(BrowserPage page, string outDir)
    {
        page.LoadTemplate("自动定载 1.5 N·m + 正弦电流正反转");
        page.WaitFor("Array.from(document.querySelectorAll('select')).some(el => el.value === 'lock_nm')", "automatic-load template selected");
        Assert(page.InputValue("幅值") == "2", "template current amplitude is 2 A");
        page.SetNumber("频率", "1");
        page.ClickButton("运行勾选", false);
        page.WaitFor("document.body.innerText.includes('自动定载中')", "automatic-load stage shown in WebView2");
        page.Capture(outDir, "03_auto_load.png", "自动定载 · 恒速寻压与 DYN-200 反馈");
        page.WaitFor("document.body.innerText.includes('已锁定') && document.body.innerText.includes('正弦电流')", "locked-voltage stage shown in WebView2");
        var lockedState = GetJson("/api/state");
        Assert((string)lockedState["lockStage"] == "Executing", "Executing state after lock");
        double lockedBrakeV = SampleNumber(lockedState, "lockedBrakeV");
        Assert(lockedBrakeV > 0 && lockedBrakeV <= 10, "acquired brake voltage: " + lockedBrakeV);
        Assert(SampleNumber(lockedState, "lockedTargetNm") == 1.5, "acquired brake torque target: 1.5 Nm");
        page.AssertLayout();
        Thread.Sleep(1200); // Capture at least one current cycle alongside the calibration curve.
        page.Capture(outDir, "04_locked_sine_current.png", "锁压执行 · 正弦电流正反转与扭矩参考");
        WaitRunFinished(15000);
        string csv = GetText("/api/export/csv");
        File.WriteAllText(Path.Combine(outDir, "acceptance_auto_load.csv"), csv, Encoding.UTF8);
        Assert((string)GetJson("/api/state")["lastError"] == "", "automatic-load trial completed without error");

        var samples = RunSamples();
        var calibration = samples.TakeWhile(s => Stage(s) == "AutoLoad").ToArray();
        var executing = samples.Skip(calibration.Length).ToArray();
        Assert(calibration.Length >= 30 && executing.Length >= 100, "history contains both calibration and execution stages");
        Assert(executing.All(s => Stage(s) == "Executing"), "lock reused in consecutive rounds without another calibration or a brake release");
        Assert(executing.Select(s => s["round"]).Distinct().Count() >= 2, "template executed consecutive rounds");
        double calibrationS = SampleNumber(executing[0], "t") - SampleNumber(calibration[0], "t");
        Assert(calibrationS >= 0.79 && calibrationS <= 1.5, "virtual calibration duration is 0.8–1.5 s, got " + calibrationS);
        var voltageMismatch = executing.FirstOrDefault(s => Math.Abs(SampleNumber(s, "outCmdV") - lockedBrakeV) >= 0.0005);
        if (voltageMismatch != null)
            throw new Exception(string.Format("OUT1 deviated from the {0:F3} V lock at {1:F3} s: {2:F3} V", lockedBrakeV,
                SampleNumber(voltageMismatch, "t"), SampleNumber(voltageMismatch, "outCmdV")));
        Assert(executing.All(s => Math.Abs(SampleNumber(s, "lockedBrakeV") - lockedBrakeV) < 0.0005), "locked voltage recorded in history");
        Assert(executing.All(s => Math.Abs(SampleNumber(s, "targetTorque") - 1.5) < 0.0005), "1.5 Nm reference retained through execution");

        double torqueMin = executing.Min(s => SampleNumber(s, "torque"));
        double torqueMax = executing.Max(s => SampleNumber(s, "torque"));
        Assert(Math.Abs(torqueMin + 1.5) <= 0.08 && Math.Abs(torqueMax - 1.5) <= 0.08,
            string.Format("virtual DYN-200 signed peaks within ±0.08 Nm of ±1.5 Nm, got [{0:F3}, {1:F3}]", torqueMin, torqueMax));
        Assert(executing.Min(s => SampleNumber(s, "phaseA")) < -1.8 && executing.Max(s => SampleNumber(s, "phaseA")) > 1.8,
            "motor phase current follows the commanded ±2 A sine wave");

        Assert(csv.Contains(",AutoLoad,") && csv.Contains(",Executing,"), "export contains both automatic-load stages");

        string previewSteps = String.Join(",", new[] {
            LoadStep(1.5,1.2), LoadStep(1.5), LoadStep(1.504), "{\"mode\":\"dual\",\"motorMode\":\"speed\",\"motorCurrentA\":2,\"motorStart\":20,\"brakeMode\":\"off\",\"durationS\":0.2}",
            LoadStep(1.5), LoadStep(1.6)
        });
        PostJson("/api/run/start", "{\"previewOnly\":true,\"steps\":[" + previewSteps + "]}");
        WaitRunFinished(12000);
        Assert((string)GetJson("/api/state")["lastError"] == "", "automatic-load preview completed without error");
        var preview = RunSamples();
        int[] calibratingSteps = preview.Where(s => Stage(s) == "AutoLoad").Select(s => Convert.ToInt32(s["stepIndex"])).Distinct().ToArray();
        Assert(calibratingSteps.SequenceEqual(new[] { 0, 2, 4, 5 }), "preview reuses identical targets and recalibrates after off or a 0.004 Nm change");
        var previewFirst = preview.First(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 0);
        var previewReused = preview.First(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 1);
        Assert(SampleNumber(previewFirst, "outCmdV") == SampleNumber(previewReused, "outCmdV"), "preview holds the same voltage across adjacent lock-mode segments");
        var previewTorque = preview.Where(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 0)
            .Select(s => SampleNumber(s, "torque")).ToArray();
        Assert(Math.Abs(previewTorque.Min() + 1.5) <= 0.08 && Math.Abs(previewTorque.Max() - 1.5) <= 0.08,
            "offline preview reproduces both signed 1.5 Nm peaks: "+previewTorque.Min()+" .. "+previewTorque.Max());

        PostJson("/api/run/start", "{\"previewOnly\":true,\"steps\":[" + LoadStep(80) + "]}");
        WaitRunFinished(5000);
        string lockError = (string)GetJson("/api/state")["lastError"];
        Assert(lockError.Contains("超时") && lockError.Contains("实测峰值"), "unreachable target reports a calibration timeout and peak torque: " + lockError);
        var timeout = RunSamples();
        Assert(timeout.Length > 0 && timeout.Any(s => Stage(s) == "AutoLoad") && timeout.All(s => (Stage(s) == "AutoLoad" || Stage(s) == "LowSlip") && s["lockedBrakeV"]==null), "timeout ends after calibration without executing the motor waveform");
        Pass(string.Format("T7 自动定载与正弦电流（{0:F3} s 锁压 {1:F3} V，DYN-200 峰值 {2:F3} 至 +{3:F3} N·m，离线演练复用、重新寻压与超时保护）",
            calibrationS, lockedBrakeV, torqueMin, torqueMax));
    }

    static string LoadStep(double target,double duration=.6)
    {
        return "{\"mode\":\"dual\",\"durationS\":"+duration.ToString(CultureInfo.InvariantCulture)+",\"motorMode\":\"current\",\"motorShape\":\"sine\",\"motorStart\":0,\"motorAmp\":2,\"motorFreqHz\":2," +
            "\"brakeMode\":\"lock_nm\",\"lockSpeedRpm\":20,\"lockCurrentA\":2,\"lockTimeoutS\":1.5,\"brakeStart\":" + target.ToString(CultureInfo.InvariantCulture) + "}";
    }

    static Dictionary<string, object>[] RunSamples()
    {
        return ToList(GetJson("/api/history")["samples"]).Cast<Dictionary<string, object>>().ToArray();
    }

    static double SampleNumber(Dictionary<string, object> data, string key)
    {
        object value;
        Assert(data.TryGetValue(key, out value) && value != null, "missing value: " + key);
        return Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    static string Stage(Dictionary<string, object> sample) { return (string)sample["stage"]; }

    static void VerifyNumericInput(BrowserPage page, string outDir)
    {
        page.LoadTemplate("堵转斜坡验证");
        const string torque = "起始扭矩";
        const string duration = "本段时长";
        page.SetNumber(torque, "3");
        page.FocusNumber(torque);
        page.Key("Backspace", 8);
        Assert(page.InputValue(torque) == "", "last digit deleted without echoing 0 or 1");
        page.Capture(outDir, "05_numeric_input_clear.png", "数字输入 · Backspace 删除最后一位后保持空白");
        page.InsertText("5");
        Assert(page.InputValue(torque) == "5", "direct re-entry is 5, with no prepended digit");
        page.FocusNumber(torque);
        page.Key("Backspace", 8);
        page.Blur();
        Assert(page.InputValue(torque) == "0", "an empty zero-allowed input becomes 0 on blur");

        page.FocusNumber(torque);
        page.InsertText("-");
        Assert(page.InputValue(torque) == "-", "sign remains editable");
        page.InsertText(".");
        Assert(page.InputValue(torque) == "-.", "incomplete signed decimal remains editable");
        page.InsertText("5");
        page.Key("Enter", 13);
        Assert(page.InputValue(torque) == "-0.5", "Enter normalizes signed decimal");

        Assert(page.InputValue(duration) == "3", "positive-minimum test starts with a single digit");
        page.FocusNumber(duration);
        page.Key("Backspace", 8);
        Assert(page.InputValue(duration) == "", "positive-minimum input remains empty while editing");
        page.InsertText("5");
        Assert(page.InputValue(duration) == "5", "positive-minimum input re-entry is 5");
        page.FocusNumber(duration);
        page.Key("Backspace", 8);
        page.Blur();
        Assert(page.InputValue(duration) == "5", "empty non-zero input retains previous committed value");
        page.FocusNumber(duration);
        page.InsertText("0.05");
        Assert(page.InputValue(duration) == "0.05", "minimum is applied after editing");
        page.Key("Enter", 13);
        Assert(page.InputValue(duration) == "0.05", "Enter preserves the entered number without clamping");
        Pass("T8 WebView2 数字输入（Backspace 清空无回弹、重输 5、空值回退与保留越界输入、负数小数和 Enter 落定）");
    }

    static void CheckSavedFit(string name,string scan)
    {
        var data=GetJson("/api/presets");
        var row=ToList(data["presets"]).Cast<Dictionary<string,object>>().Single(p=>Equals(p["name"],name));
        var fit=(Dictionary<string,object>)row["calFit"];
        Assert(Equals(data["activePreset"],name) && (bool)fit["virtual"] && Math.Abs(SampleNumber(fit,"ktNmPerA")-1.4)<.04 &&
            string.Join(",",ToList(row["feedforward"]).Cast<Dictionary<string,object>>().Select(p=>p["mv"]+"/"+p["torqueMnm"]))==scan,"selected scheme retains measured fit and table: "+name);
    }

    static void OpenScheme(BrowserPage page)
    {
        page.WaitFor("(()=>{const b=document.querySelector('.scheme-pill[data-params-ready=true]');if(!b)return false;if(b.getAttribute('aria-expanded')==='false')b.click();return true})()","scheme button");
        page.WaitFor("!!document.querySelector('aside[aria-label=当前方案]')","scheme panel");
    }

    static void SearchModule(BrowserPage page,int index)
    {
        string field=".search-select:nth-of-type("+index+") input[role=combobox]";
        page.Evaluate("document.querySelector('"+field+"').focus();true");
        SetExperimentField(page,field,"5020 17H B款");
        page.WaitFor("document.querySelectorAll('[role=listbox] [role=option]').length===1 && document.querySelector('[role=listbox] [role=option]').innerText.includes('5020')","unique module search by model and variant");
        page.Key("Enter",13);
        page.WaitFor("document.querySelector('"+field+"').getAttribute('aria-expanded')==='false' && document.querySelector('"+field+"').value.includes('5020')","module selection committed");
    }

    static void SaveScheme(BrowserPage page,string name)
    {
        page.ClickButton("下一步：保存并启用",true);
        SetExperimentField(page,".setup-save label:first-child input",name);
        page.Evaluate("document.querySelector('.setup-save input[type=checkbox]:checked').click();true");
        page.WaitFor("!document.querySelector('.setup-save input[type=checkbox]').checked","local save only");
        page.ClickButton("完成并进入试验台",false);
        page.WaitFor("document.querySelector('.scheme-pill span')?.textContent==="+Json.Serialize(name)+" && !document.querySelector('.setup-page')","saved local scheme "+name);
    }

    static void VerifySafetyReadback(BrowserPage page, string outDir)
    {
        var previous = GetJson("/api/params");
        page.ClickButton("设备与管理",false);
        page.ClickButton("产品库",false);
        page.WaitFor("document.querySelector('[data-products] tbody')?.innerText.includes('EC-A5020')","offline catalog loaded");
        page.WaitFor("document.querySelectorAll('[data-products] tbody tr').length===68","complete ENCOS catalog");
        SetExperimentField(page,"select[aria-label=筛选系列]","二代行星");
        page.WaitFor("document.querySelectorAll('[data-products] tbody tr').length===39","11 families plus 28 installations");
        page.ClickButton("EC-A5016-P2-17H",false);
        page.ClickButton("C 款",false);
        page.WaitFor("document.querySelector('[data-catalog-item]')?.dataset.catalogItem==='ec-a5016-p2-17h-c'","installation switch");
        page.Evaluate("document.querySelector('[data-reference] details').open=true;true");
        page.WaitFor("document.querySelector('[data-reference]').innerText.includes('472 g（估算）')","estimated mass labelled");
        page.Capture(outDir,"34_encos.png","因克斯产品库 · 二代行星安装款及估算质量");
        SetExperimentField(page,"select[aria-label=筛选系列]","");
        SetExperimentField(page,"input[aria-label=查找产品]","4315");
        page.WaitFor("document.querySelector('[data-catalog-item]')?.dataset.catalogItem==='ec-a4315-p2-36' && document.querySelector('[data-catalog-item]').innerText.includes('11.8') && document.querySelector('[data-products] tbody tr').cells[3].innerText==='15'","4315 stall and rotation ratings");
        SetExperimentField(page,"input[aria-label=查找产品]","");
        Pass("ENCOS catalog, series, installation, estimate and stall/rotating ratings");
        page.ClickButton("登记产品",false);
        SetExperimentField(page,"[data-products] input[name=model]","测试齿轮箱");
        SetExperimentField(page,"[data-products] input[name=id]","box-qa");
        SetExperimentField(page,"[data-products] input[name=dataSource]","虚拟验收");
        SetExperimentField(page,"[data-products] select","gearbox");
        SetExperimentField(page,"[data-products] input[name=gearRatio]","12");
        page.ClickButton("核对规格",false);
        page.WaitFor("document.body.innerText.includes('待登记 1 项')","catalog preview");
        Assert(!Json.Serialize(GetJson("/api/modules")).Contains("box-qa"),"preview stays local");
        page.ClickButton("确认登记",false);
        page.WaitFor("document.querySelector('[data-products] tbody')?.innerText.includes('测试齿轮箱')","catalog saved");
        page.Evaluate("document.querySelector('[data-products] tbody tr:last-child button').click();true");
        page.ClickButton("常用",false);
        page.WaitFor("document.querySelectorAll('[data-products] tbody tr').length===1","favorites filter");
        page.ClickButton("全部",false);
        page.WaitFor("document.querySelectorAll('[data-products] tbody tr').length>1","catalog rows");
        page.WaitFor("(() => {const r=document.querySelector('[data-products] tr[aria-selected=true]');return r?.innerText.includes('测试齿轮箱') && r.getBoundingClientRect().bottom <= r.closest('table').parentElement.getBoundingClientRect().bottom + 1})()","selected product visible after clearing filter");
        page.Capture(outDir,"32_catalog.png","产品库 · 关节模组与独立齿轮箱");
        page.Evaluate("window.dispatchEvent(new KeyboardEvent('keydown',{key:'F1'}));true");
        page.WaitFor("document.querySelector('aside[aria-label=帮助]')?.innerText.includes('产品资料')","product help");
        page.ClickButton("关闭",false);
        page.ClickButton("带入装夹草稿",false);
        page.WaitFor("document.querySelectorAll('.search-select input')[1]?.value.includes('测试齿轮箱')","draft from product");
        page.ClickButton("返回试验台",false);
        Assert(!Json.Serialize(GetJson("/api/bench")).Contains("box-qa"),"discarded gearbox stays out of active fixture");
        page.ClickButton("设备与管理", false);
        page.ClickButton("设备与保护", false);
        Pass("产品预览、规格登记和草稿带入，取消不改台架");
        page.WaitFor("document.body.innerText.includes('测量通道') && document.body.innerText.includes('回采 · OUT1')","five channel monitor");
        page.Capture(outDir,"12_channels.png","五路测量通道 · 虚拟板");
        OpenScheme(page);
        page.ClickButton("+ 新建装夹",false);
        page.ClickButton("未知新产品",true);
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 未知')","blank A has no model estimate");
        SetExperimentField(page,"select[aria-label=传动方式]","series_gearbox");
        page.ClickButton("下一步：校准与验证",true);
        page.WaitFor("document.querySelector('.setup-page h1')?.innerText==='校准与验证'","blank B saved");
        page.ClickButton("← 上一步",false);
        page.WaitFor("document.querySelector('select[aria-label=传动方式]')?.value==='series_gearbox' && document.querySelector('[data-bench-preview]')?.innerText.includes('总速比 未知')","blank B restored");
        SetExperimentField(page,"select[aria-label=传动方式]","direct");
        page.ClickButton("从产品库选择模组",true);
        SearchModule(page,1);
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.714286')","direct FF");
        SetExperimentField(page,"select[aria-label=传动方式]","series_gearbox");
        SetExperimentField(page,"input[aria-label=外接减速比]","1");
        SetExperimentField(page,"input[aria-label^=估计效率]","0.9");
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.793651')","series efficiency");
        SearchModule(page,2);
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.0466853')","series ratio");
        page.Capture(outDir,"13_fixture.png","串联模组与传感器端换算");
        SetExperimentField(page,"select[aria-label=传动方式]","direct");
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.714286')","restore direct fixture");
        page.ClickButton("下一步：校准与验证",true);
        page.WaitFor("document.querySelector('.setup-page h1')?.innerText==='校准与验证' && document.body.innerText.includes('有效 Kt 1.4')","direct bench saved");
        page.ClickButton("设备与管理",false);
        page.Evaluate("window.mwbTestFetch = window.fetch; window.fetch = (url, init) => {" +
            " if (url === '/api/params' && init.method === 'POST') { window.mwbWrites=(window.mwbWrites||0)+1; window.mwbSafetyPatch = JSON.parse(init.body); }" +
            " if (url === '/api/params' && init.method !== 'POST' && window.mwbFailParamRead)" +
            " return Promise.resolve(new Response(JSON.stringify({ok:false,error:'验收模拟读回失败'}),{status:503}));" +
            " return window.mwbTestFetch(url, init); }; window.mwbFailParamRead = true;");
        try
        {
            PostJson("/api/disconnect", "{}");
            var connected = PostJson("/api/connect", "{\"transport\":\"h723-virtual\"}");
            string flashDisabled = "Array.from(document.querySelectorAll('button')).some(b => b.textContent.trim() === '临时应用保护设置' && b.disabled)";
            page.WaitFor("document.body.innerText.includes('验收模拟读回失败') && " + flashDisabled, "Flash disabled without board readback");
            page.Capture(outDir, "06_safety_readback_gate.png", "设备保护 · 读回失败时禁止写入");
            RejectPost("/api/params", SafetyWrite(connected, new { ntcTripC = 70 }), "请读取当前板卡");

            page.Evaluate("window.mwbFailParamRead = false");
            page.ClickButton("刷新", false);
            page.WaitFor("!document.body.innerText.includes('验收模拟读回失败') && " +
                "Array.from(document.querySelectorAll('label')).some(el => el.textContent.includes('NTC 过温') && el.querySelector('input:not(:disabled)'))",
                "current board safety values loaded");
            var baseline = GetJson("/api/params");
            var parameters = (Dictionary<string, object>)baseline["params"];
            double oldThreshold = SampleNumber(parameters, "ntcTripC");
            double updated = oldThreshold == 80 ? 75 : 80;
            RejectPost("/api/params", SafetyWrite(previous, new { ntcTripC = updated }), "板卡连接已变化");
            RejectPost("/api/params",SafetyWrite(baseline,new {motorLimitMa=99}),"motorLimitMa 请求 99");
            RejectPost("/api/params",SafetyWrite(baseline,new {dacLimitMv=10001}),"dacLimitMv 请求 10001");
            RejectPost("/api/params",SafetyWrite(baseline,new {feedforward=Enumerable.Repeat(new {torqueMnm=1,mv=1},12).ToArray()}),"最多支持 11 点");
            var unchanged=(Dictionary<string,object>)GetJson("/api/params")["params"];
            Assert(SampleNumber(unchanged,"motorLimitMa")==SampleNumber(parameters,"motorLimitMa") &&
                   SampleNumber(unchanged,"dacLimitMv")==SampleNumber(parameters,"dacLimitMv"),"rejected settings unchanged");
            var wrongBoot = new Dictionary<string, object>(baseline);
            wrongBoot["bootId"] = Convert.ToInt64(baseline["bootId"]) + 1;
            RejectPost("/api/params", SafetyWrite(wrongBoot, new { ntcTripC = updated }), "板卡连接已变化");
            Assert(object.Equals(page.Evaluate(flashDisabled), true), "clean readback should have no changes to submit");
            page.SetNumber("NTC 过温 (°C)", updated.ToString(CultureInfo.InvariantCulture));
            page.ClickButton("临时应用保护设置", false);
            page.WaitFor("document.body.innerText.includes('临时应用成功')", "safety patch written and verified");
            string[] fields = (page.Evaluate("Object.keys(window.mwbSafetyPatch).sort().join(',')") as string).Split(',');
            Assert(fields.SequenceEqual(new[] { "bootId", "connectionId", "expectedDigest", "ntcTripC", "persist" }) &&
                object.Equals(page.Evaluate("window.mwbSafetyPatch.persist===false"),true),"only edited NTC, compare token and identities posted to RAM");
            var saved = (Dictionary<string, object>)GetJson("/api/params")["params"];
            Assert(SampleNumber(saved, "ntcTripC") == updated &&
                   SampleNumber(saved, "protectMask") == SampleNumber(parameters, "protectMask") &&
                   SampleNumber(saved, "motorLimitMa") == SampleNumber(parameters, "motorLimitMa"), "other protection fields retained");
            page.Evaluate("document.querySelector('[data-params-ready=true]').click();true");
            page.ClickButton("撤销上次载入",false);
            page.WaitFor("document.body.innerText.includes('已撤销上次应用')","undo applied RAM");
            Assert(SampleNumber((Dictionary<string,object>)GetJson("/api/params")["params"],"ntcTripC")==oldThreshold,"undo readback");
            page.ClickButton("校准 / 维护当前装夹",false);
            const string digits=".setup-columns section:first-child details:has(select) label:first-child select";
            const string sign=".setup-columns section:first-child details:has(select) label:nth-child(2) select";
            const string source=".setup-columns section:nth-child(2) select";
            page.WaitFor("(()=>{const el=Array.from(document.querySelectorAll('.setup-page summary')).find(x=>x.innerText.includes('重新标定'));if(!el)return false;if(!el.parentElement.open)el.click();return true})()","expand recalibration");
            page.WaitFor("document.querySelector('"+digits+"')?.value==='"+parameters["dynDecimals"]+"'","initial calibration precision matches readback");
            SetExperimentField(page,sign,"-1");
            page.WaitFor("document.body.innerText.includes('采用读值') && Array.from(document.querySelectorAll('button')).some(b=>b.innerText.includes('传感器归零') && b.disabled)","sensor conflict shown before zeroing");
            page.ClickButton("采用读值",true);
            page.WaitFor("!document.body.innerText.includes('采用读值') && document.querySelector('"+sign+"').value==='1'","sensor draft follows board");
            SetExperimentField(page,source,"board");
            PostJson("/api/params", SafetyWrite(baseline, new { dynDecimals=2 }));
            page.ClickButton("刷新读取",false);
            page.WaitFor("document.querySelector('"+source+"').value==='board' && document.querySelector('"+digits+"').value==='2'","refresh preserves source and reflects precision");
            SetExperimentField(page,digits,"3");
            page.ClickButton("应用表头设置到台架",false);
            page.WaitFor("window.mwbSafetyPatch.dynDecimals===3 && window.mwbSafetyPatch.persist===false && !document.querySelector('"+digits+"').disabled && !Array.from(document.querySelectorAll('.setup-page button')).some(b=>b.textContent.includes('采用读值'))", "virtual torque decimals restored");
            Assert(SampleNumber((Dictionary<string,object>)GetJson("/api/params")["params"],"dynDecimals")==3,"decimal restore readback");
            var codec=new JavaScriptSerializer();
            string oldCurve=codec.Serialize(((Dictionary<string,object>)GetJson("/api/params")["params"])["feedforward"]);
            PostJson("/api/calibrate/start",codec.Serialize(new {maxMv=4000,stepMv=1000,settleMs=350,sampleMs=200,currentA=2}));
            page.WaitFor("document.querySelector('"+source+"').value==='scan' && !!document.querySelector('.curve-plot canvas') && document.body.innerText.includes('虚拟扫描')","fresh scan",25000);
            page.Evaluate("document.querySelector('.curve-plot').parentElement.querySelector('details summary').click();true");
            page.WaitFor("document.body.innerText.includes('扫描 Kt') && document.body.innerText.includes('N·m/A')","identified current slope");
            page.Capture(outDir,"14_calibration.png","本次扫描、原始点表和实测斜率");
            var scanState=GetJson("/api/state");
            var fit=(Dictionary<string,object>)scanState["calFit"];
            Assert((bool)fit["virtual"] && Math.Abs(SampleNumber(fit,"ktNmPerA")-1.4)<.04,"virtual measured Kt");
            SaveScheme(page,"5020 直连验收");
            Func<object,string> points=table=>string.Join(",",((System.Collections.IEnumerable)table).Cast<Dictionary<string,object>>()
                .Select(p=>p["mv"]+"/"+p["torqueMnm"]));
            string scan=points(scanState["scanCurve"]);
            var savedTables=GetJson("/api/presets");
            var local=((System.Collections.IEnumerable)savedTables["presets"]).Cast<Dictionary<string,object>>().Single(p=>Equals(p["name"],savedTables["activePreset"]));
            Assert(scan!=points(codec.DeserializeObject(oldCurve))&&points(local["feedforward"])==scan,"saved fresh scan");
            Assert(oldCurve==codec.Serialize(((Dictionary<string,object>)GetJson("/api/params")["params"])["feedforward"]),"board curve unchanged");
            string original=(string)local["name"];
            const string selected="document.querySelector('.scheme-pill span')?.textContent";
            page.WaitFor(selected+"==="+Json.Serialize(original),"saved selection");
            OpenScheme(page);
            page.ClickButton("+ 新建装夹",false);
            page.ClickButton("未知新产品",true);
            page.ClickButton("下一步：校准与验证",true);
            SetExperimentField(page,source,"empty");
            page.WaitFor("document.body.innerText.includes('暂无制动曲线')","empty source has no inherited curve");
            SaveScheme(page,"空白台架 B");
            OpenScheme(page);
            page.WaitFor(selected+"==='空白台架 B' && document.body.innerText.includes('该方案尚未标定制动器曲线')","empty plan remains empty");
            page.Capture(outDir,"31_blank_bench.png","新建空白台架 · 不继承曲线");
            page.ClickButton(original,true);
            page.WaitFor(selected+"==="+Json.Serialize(original),"home select restores fixture");
            CheckSavedFit(original,scan);
            page.ClickButton("设备与管理",false);
            page.ClickButton("方案管理",false);
            page.ClickButton("另存为",false);
            SetExperimentField(page,"input[aria-label=副本名称]","原台架副本");
            page.ClickButton("保存副本",false);
            page.WaitFor(selected+"==='原台架副本'","copy restores slope");
            CheckSavedFit("原台架副本",scan);
            page.ClickButton("删除",false);
            page.ClickButton("确认删除",false);
            page.WaitFor("document.body.innerText.includes('方案已删除')","deleted copy");
            OpenScheme(page);
            page.WaitFor("!document.querySelector('.scheme-list').innerText.includes('原台架副本')","removed from picker");
            if(!Equals(page.Evaluate(selected),original)) page.ClickButton(original,true);
            else page.ClickButton("关闭",false);
            page.WaitFor(selected+"==="+Json.Serialize(original),"original survives deletion");
            CheckSavedFit(original,scan);
            Assert(oldCurve==codec.Serialize(((Dictionary<string,object>)GetJson("/api/params")["params"])["feedforward"]),"CRUD did not alter board");
            Pass("台架方案 · 三步装夹、模组搜索、新建空表、实测斜率、另存、删除及板卡隔离");
            page.Evaluate("window.mwbWrites=0");
            OpenScheme(page);
            page.WaitFor("document.body.innerText.includes('虚拟标定结果')","simulated curve identified");
            page.ClickButton("载入此方案曲线到台架",false);
            page.WaitFor("window.mwbWrites===1 && window.mwbSafetyPatch.persist===false && document.body.innerText.includes('已载入台架并生效')","one RAM submission, readback");
            var combined=(Dictionary<string,object>)GetJson("/api/params")["params"];
            Assert(points(combined["feedforward"])==scan &&
                SampleNumber(combined,"motorLimitMa")==SampleNumber(parameters,"motorLimitMa") &&
                SampleNumber(combined,"dacLimitMv")==SampleNumber(parameters,"dacLimitMv") &&
                SampleNumber(combined,"protectMask")==SampleNumber(parameters,"protectMask") &&
                Equals(page.Evaluate("Object.keys(window.mwbSafetyPatch).sort().join(',')"),"bootId,connectionId,expectedDigest,feedforward,persist"),"curve-only patch preserves both safety limits and protection");
            page.ClickButton("关闭",false);
            page.ClickButton("设备与保护",false);
            page.ClickButton("核对上电默认值",false);
            page.WaitFor("document.body.innerText.includes('将整套运行参数写入 Flash')","full Flash preview");
            page.Evaluate("Array.from(document.querySelectorAll('button')).find(b=>b.textContent==='确认整套写入 Flash').scrollIntoView({block:'center'});true");
            // Complete WebView2's cross-fade before capturing the settings table.
            page.Command("Runtime.evaluate",new {expression="document.activeViewTransition?.finished ?? new Promise(done=>setTimeout(done,400))",awaitPromise=true});
            page.Capture(outDir,"33_defaults.png","上电默认值 · 零偏、曲线、保护及协议参数复核");
            page.ClickButton("确认整套写入 Flash",false);
            page.WaitFor("window.mwbWrites===2 && window.mwbSafetyPatch.persist===true && window.mwbSafetyPatch.saveDefaults===true && document.body.innerText.includes('上电默认值已提交')","explicit persistence");
            PostJson("/api/params",SafetyWrite(baseline,new {feedforward=codec.DeserializeObject(oldCurve),
                motorLimitMa=parameters["motorLimitMa"],dacLimitMv=parameters["dacLimitMv"]}));
            page.ClickButton("方案管理",false);
            page.ClickButton("历史版本",false);
            page.WaitFor("document.querySelector('select[aria-label=历史方案]')?.innerText.includes('原台架副本')","archived copy");
            page.ClickButton("恢复为新方案",false);
            page.WaitFor(selected+"?.includes('恢复')","restore as new plan");
            CheckSavedFit((string)page.Evaluate(selected),scan);
            OpenScheme(page);
            page.ClickButton(original,true);
            page.WaitFor(selected+"==="+Json.Serialize(original),"restore selected plan");
            OpenScheme(page);
            page.ClickButton("校准 / 维护当前装夹",false);
            page.WaitFor("document.querySelector('.setup-page h1')?.innerText==='校准与验证' && document.body.innerText.includes('有效 Kt 1.4')","maintenance resumes calibration for selected fixture");
            page.ClickButton("返回试验台",false);
            Pass("台架历史恢复、维护入口保留装夹和运行设置撤销");
            Pass("方案临时应用与设备页显式整套保存分离，虚拟标识及读回一致");
            Pass("T9 五通道、直连及串联前馈、保存新扫描且板卡未变，电流、电压、标定点越界拒绝且读回不变，保护参数读回门控、只提交改动字段、旧连接和旧 BOOT_ID 拦截、标定参数写回");
        }
        finally { page.Evaluate("window.fetch = window.mwbTestFetch"); }
    }

    static string SafetyWrite(Dictionary<string, object> identity, object patch)
    {
        var payload = Json.Deserialize<Dictionary<string, object>>(Json.Serialize(patch));
        payload["bootId"] = identity["bootId"];
        payload["connectionId"] = identity["connectionId"];
        payload["persist"] = false;
        return Json.Serialize(payload);
    }

    static void VerifyCompiledPlan(BrowserPage page)
    {
        const string invalid = "{\"groups\":[{\"repeatPolicy\":\"unknown\",\"steps\":[{\"durationS\":0.3,\"motorMode\":\"speed\",\"motorCurrentA\":2}]}]}";
        RejectPost("/api/run/start", invalid, "未知的重复策略");
        RejectPost("/api/plan/preview", invalid, "未知的重复策略");
        Assert(!(bool)GetJson("/api/state")["running"], "invalid plan rejected before starting");
        const string rest = "{\"steps\":[{\"durationS\":0.3,\"motorMode\":\"rest\",\"motorStart\":200,\"brakeMode\":\"direct_v\",\"brakeStart\":8}]}";
        var preview = PostJson("/api/plan/preview", rest);
        Assert(SampleNumber(preview, "totalS") == .3 &&
            ToList(preview["motor"]).All(v => v != null && Convert.ToDouble(v) == 0) &&
            ToList(preview["brakeV"]).All(v => v != null && Convert.ToDouble(v) == 0), "Rest preview contains zero points");
        PostJson("/api/run/start", rest);
        WaitRunFinished(5000);
        var samples = RunSamples();
        Assert(samples.Length > 0 && samples.All(s => SampleNumber(s, "motorCmd") == 0 && SampleNumber(s, "outCmdV") == 0),
            "Rest execution uses the same compiled zeros");
        page.ClickButton("试验台", false);
        page.ClickButton("计划预览", false);
        page.WaitFor("document.body.innerText.includes('预计总时长')", "frontend displaying compiled plan");
        // Verify single-cycle preview & global multi-round execution (v2.4.0)
        const string multiPlan = "{\"globalRepeatPolicy\":\"count\",\"globalRepeatCount\":2,\"groups\":[" +
            "{\"id\":\"g1\",\"name\":\"准备\",\"repeatPolicy\":\"once\",\"steps\":[{\"durationS\":0.4,\"motorMode\":\"speed\",\"motorCurrentA\":2,\"motorStart\":10,\"brakeMode\":\"off\"}]}," +
            "{\"id\":\"g2\",\"name\":\"耐久\",\"repeatPolicy\":\"count\",\"repeatCount\":3,\"steps\":[{\"durationS\":0.3,\"motorMode\":\"speed\",\"motorCurrentA\":2,\"motorStart\":20,\"brakeMode\":\"direct_v\",\"brakeStart\":2.0}]}" +
            "]}";
        var allPrev = PostJson("/api/plan/preview", multiPlan);
        Assert(Math.Abs(SampleNumber(allPrev, "totalS") - 2.6) < 0.05 && Math.Abs(SampleNumber(allPrev, "cycleTotalS") - 1.3) < 0.05,
            "global count=2 doubles cycleTotalS (1.3s -> 2.6s)");
        var allTimes = ToList(allPrev["time"]);
        Assert(Math.Abs(Convert.ToDouble(allTimes[allTimes.Count - 1]) - 0.7) < 0.05,
            "all-groups preview draws 1 cycle per group (0.4 + 0.3 = 0.7s)");
        var g2Prev = PostJson("/api/plan/preview", multiPlan.TrimEnd('}') + ",\"focusGroupId\":\"g2\"}");
        var g2Times = ToList(g2Prev["time"]);
        Assert(Math.Abs(Convert.ToDouble(g2Times[g2Times.Count - 1]) - 0.3) < 0.05 && (string)g2Prev["focusGroupName"] == "耐久",
            "focused-group preview draws 1 cycle of selected group (0.3s)");
        Pass("T10 预览与执行共用编排结果，未知重复策略拒绝启动，Rest 归零，单周期双视角与全局循环校验通过");
    }

    static void VerifyConfirmedStops()
    {
        const string run = "{\"steps\":[{\"durationS\":8,\"motorMode\":\"speed\",\"motorCurrentA\":2,\"motorStart\":20,\"brakeMode\":\"direct_v\",\"brakeStart\":0.5}]}";
        PostJson("/api/run/start", run);
        for (int i = 0; i < 80 && !RunSamples().Any(s => SampleNumber(s, "outCmdV") > 0); i++) Thread.Sleep(30);
        Assert(RunSamples().Any(s => SampleNumber(s, "outCmdV") > 0), "a nonzero output was produced before stopping");
        RejectPost("/api/debug", "{\"active\":true}", "板卡活动进行中");
        Assert(GetText("/api/export/csv").Contains("out_cmd_v") && (bool)GetJson("/api/state")["running"],
            "live export can read a snapshot while the run keeps its lease");
        var stopped = PostJson("/api/run/stop", "{}");
        Assert((bool)stopped["stopConfirmed"] && (string)stopped["stopResult"] == "Confirmed" && !(bool)GetJson("/api/state")["running"],
            "stop waits for confirmed Idle and releases its lease");
        PostJson("/api/run/start", run);
        for (int i = 0; i < 80 && !RunSamples().Any(s => SampleNumber(s, "outCmdV") > 0); i++) Thread.Sleep(30);
        Assert(RunSamples().Any(s => SampleNumber(s, "outCmdV") > 0), "restart entered the new run");
        var emergency = PostJson("/api/estop", "{}");
        Assert((bool)emergency["stopConfirmed"] && !(bool)emergency["running"], "estop returns actual board confirmation");
        Assert(((string)emergency["motionBlock"]).Contains("急停已锁存"),"firmware emergency latch confirmed");
        PostJson("/api/clear-fault","{}");
        Pass("T11 停止等待板卡确认，停止后立即重启，急停返回真实确认");
    }

    static void RejectPost(string path, string body, string message)
    {
        try { PostJson(path, body); }
        catch (Exception ex)
        {
            Assert(ex.Message.Contains(message), "expected rejection " + message + ", got " + ex.Message);
            return;
        }
        throw new Exception("Expected rejection: " + path);
    }

    static IntPtr WaitForWindow(Process proc, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            proc.Refresh();
            if (proc.HasExited) throw new Exception("Process exited early: " + proc.ExitCode);
            if (proc.MainWindowHandle != IntPtr.Zero && proc.MainWindowTitle.Contains("v" + Version))
            {
                ShowWindow(proc.MainWindowHandle, 3);
                SetForegroundWindow(proc.MainWindowHandle);
                return proc.MainWindowHandle;
            }
            Thread.Sleep(150);
        }
        throw new TimeoutException("Expected desktop window v" + Version + ", last title: " + proc.MainWindowTitle);
    }

    static Dictionary<string, object> WaitForApiReady(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { return GetJson("/api/state"); }
            catch { Thread.Sleep(150); }
        }
        throw new TimeoutException("Local bridge API did not respond.");
    }

    static void WaitRunFinished(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var s = GetJson("/api/state");
            if (!(bool)s["running"]) return;
            Thread.Sleep(150);
        }
        throw new TimeoutException("Trial run did not finish in time.");
    }

    static Dictionary<string, object> GetJson(string path)
    {
        return Json.Deserialize<Dictionary<string, object>>(GetText(path));
    }

    static string GetText(string path)
    {
        using (var wc = new WebClient { Encoding = Encoding.UTF8 })
        {
            try { return wc.DownloadString(BaseUrl + path); }
            catch (WebException e) {
                if (e.Response==null) throw;
                using (var reader=new StreamReader(e.Response.GetResponseStream()))
                    throw new InvalidOperationException("GET "+path+" · "+reader.ReadToEnd(),e);
            }
        }
    }

    static Dictionary<string, object> PostJson(string path, string body)
    {
        if (path=="/api/run/start")
        {
            var plan=Json.Deserialize<Dictionary<string,object>>(body);
            if (!plan.ContainsKey("connectionId") && (!plan.ContainsKey("previewOnly") || !(bool)plan["previewOnly"]))
            {
                var target=GetJson("/api/state");
                plan["connectionId"]=target["connectionId"];
                plan["bootId"]=target["bootId"];
                body=Json.Serialize(plan);
            }
        }
        using (var wc = new WebClient { Encoding = Encoding.UTF8 })
        {
            wc.Headers[HttpRequestHeader.ContentType] = "application/json";
            try
            {
                string raw = wc.UploadString(BaseUrl + path, "POST", body);
                return Json.Deserialize<Dictionary<string, object>>(raw);
            }
            catch (WebException wex)
            {
                string detail = "";
                if (wex.Response != null)
                    using (var sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8)) detail = sr.ReadToEnd();
                throw new Exception(path + " -> " + wex.Message + " | " + detail);
            }
        }
    }

    static int GetLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    static void RemoveTemporaryProfile(string profile)
    {
        // The WebView2 browser process may still be closing files after the app exits.
        string path = Path.GetFullPath(profile);
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(path).StartsWith("MotorWorkbench-GuiAcceptance-", StringComparison.Ordinal)) return;
        for (int attempt = 0; attempt < 10 && Directory.Exists(path); attempt++)
        {
            try { Directory.Delete(path, true); }
            catch (IOException) { Thread.Sleep(150); }
            catch (UnauthorizedAccessException) { Thread.Sleep(150); }
        }
    }

    sealed class BrowserPage : IDisposable
    {
        readonly ClientWebSocket socket = new ClientWebSocket();
        int nextCommand;

        public static BrowserPage Attach(int port)
        {
            string targetsUrl = "http://127.0.0.1:" + port + "/json/list";
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 15000)
            {
                try
                {
                    using (var client = new WebClient { Encoding = Encoding.UTF8 })
                    {
                        var targets = Json.Deserialize<Dictionary<string, object>[]>(client.DownloadString(targetsUrl));
                        foreach (var target in targets)
                            if (Convert.ToString(target["url"]) == BaseUrl + "/")
                                return new BrowserPage(new Uri((string)target["webSocketDebuggerUrl"]));
                    }
                }
                catch (WebException) { }
                Thread.Sleep(100);
            }
            throw new TimeoutException("Embedded WebView2 did not expose the MotorWorkbench page.");
        }

        BrowserPage(Uri address)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                socket.ConnectAsync(address, timeout.Token).GetAwaiter().GetResult();
        }

        public Dictionary<string, object> Command(string method, object parameters)
        {
            int id = ++nextCommand;
            byte[] request = Encoding.UTF8.GetBytes(Json.Serialize(new { id = id, method = method, @params = parameters ?? new { } }));
            var chunk = new byte[65536];
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(method=="Page.captureScreenshot" ? 30 : 8)))
            {
                socket.SendAsync(new ArraySegment<byte>(request), WebSocketMessageType.Text, true, timeout.Token).GetAwaiter().GetResult();
                for (;;)
                {
                    Dictionary<string, object> response;
                    using (var message = new MemoryStream())
                    {
                        WebSocketReceiveResult result;
                        do
                        {
                            result = socket.ReceiveAsync(new ArraySegment<byte>(chunk), timeout.Token).GetAwaiter().GetResult();
                            if (result.MessageType == WebSocketMessageType.Close) throw new IOException("WebView2 closed the DevTools connection.");
                            message.Write(chunk, 0, result.Count);
                        } while (!result.EndOfMessage);
                        response = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(message.ToArray()));
                    }
                    object responseId;
                    if (!response.TryGetValue("id", out responseId) || Convert.ToInt32(responseId) != id) continue;
                    if (response.ContainsKey("error")) throw new IOException(method + " failed: " + Json.Serialize(response["error"]));
                    return (Dictionary<string, object>)response["result"];
                }
            }
        }

        public object Evaluate(string expression)
        {
            var reply = Command("Runtime.evaluate", new { expression = expression, returnByValue = true });
            if (reply.ContainsKey("exceptionDetails"))
                throw new Exception("Browser evaluation failed: " + Json.Serialize(reply["exceptionDetails"]));
            var result = (Dictionary<string, object>)reply["result"];
            object value;
            return result.TryGetValue("value", out value) ? value : null;
        }

        public void WaitFor(string expression, string description, int timeoutMs=5000)
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < timeoutMs)
            {
                if (object.Equals(Evaluate(expression), true)) return;
                Thread.Sleep(40);
            }
            throw new TimeoutException("WebView2 did not show " + description + ". " + Evaluate("document.body.innerText.slice(-1600)"));
        }

        public void ClickButton(string caption, bool prefix)
        {
            string match = prefix ? ".startsWith(" + Json.Serialize(caption) + ")" : " === " + Json.Serialize(caption);
            WaitFor("(() => { const button = Array.from(document.querySelectorAll('button')).find(el => el.getClientRects().length && el.textContent.trim()" + match +
                "); if (!button || button.matches(':disabled')) return false; button.click(); return true; })()", "enabled button " + caption);
        }

        public void LoadTemplate(string title)
        {
            ClickButton("快捷模板", false);
            ClickButton(title, true);
        }

        static string FindNumber(string label)
        {
            return "Array.from(document.querySelectorAll('label')).find(el => el.querySelector('span')?.textContent.trim() === " +
                Json.Serialize(label) + ")?.querySelector('input[inputmode=decimal]')";
        }

        public string InputValue(string label)
        {
            object value = Evaluate("(" + FindNumber(label) + ")?.value");
            Assert(value is string, "numeric control is present: " + label);
            return (string)value;
        }

        public void FocusNumber(string label)
        {
            WaitFor("(() => { const input = " + FindNumber(label) + "; if (!input || input.disabled) return false; " +
                "input.scrollIntoView({block:'nearest'}); input.focus(); input.select(); return document.activeElement === input; })()", "editable number " + label);
        }

        public void SetNumber(string label, string value)
        {
            FocusNumber(label);
            InsertText(value);
            Key("Enter", 13);
            Assert(InputValue(label) == value, "numeric value committed: " + label);
        }

        public void Blur() { Evaluate("document.activeElement.blur()"); }

        public void InsertText(string value) { Command("Input.insertText", new { text = value }); }

        public void Key(string key, int virtualKey)
        {
            Command("Input.dispatchKeyEvent", new { type = "rawKeyDown", key = key, code = key, windowsVirtualKeyCode = virtualKey });
            Command("Input.dispatchKeyEvent", new { type = "keyUp", key = key, code = key, windowsVirtualKeyCode = virtualKey });
        }

        public void AssertLayout()
        {
            object clipped = Evaluate("Array.from(document.querySelectorAll('header button, footer span, aside button[title^=实机运行], aside button[title^=离线演练]')).filter(el => {" +
                " const r = el.getBoundingClientRect(); return !el.getClientRects().length ? false : " +
                "r.left < -1 || r.right > innerWidth + 1 || r.top < -1 || r.bottom > innerHeight + 1 || el.scrollWidth > el.clientWidth + 1; " +
                "}).map(el => el.textContent.trim()).join(' / ')");
            Assert((string)clipped == "", "no clipped header, status or run controls: " + clipped);
        }

        public void Capture(string directory, string filename, string caption)
        {
            // Wait until the resized canvas has been composited, especially after fullscreen transitions.
            Command("Runtime.evaluate",new { expression="new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve(true))))",awaitPromise=true });
            var screenshot = Command("Page.captureScreenshot", new { format = "png", optimizeForSpeed=true });
            string path=Path.Combine(directory,filename),temp=path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp,Convert.FromBase64String((string)screenshot["data"]));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            Shots.Add(filename + "|" + caption);
        }

        public void Dispose() { socket.Dispose(); }
    }

    static List<object> ToList(object raw)
    {
        var list = new List<object>();
        var en = raw as System.Collections.IEnumerable;
        if (en != null) foreach (var x in en) list.Add(x);
        return list;
    }

    static void Assert(bool cond, string msg) { if (!cond) throw new Exception("Assertion failed: " + msg); }
    static void Pass(string msg) { Results.Add(msg); Console.WriteLine("PASS: " + msg); }

    static void WriteReport(string path, bool ok, string err)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><title>MotorWorkbench v" + Version + " GUI 验收报告</title>");
        sb.AppendLine("<style>body{font-family:'Microsoft YaHei UI',sans-serif;background:#0f172a;color:#e2e8f0;padding:28px;max-width:1100px;margin:0 auto}");
        sb.AppendLine(".badge{display:inline-block;padding:4px 12px;border-radius:99px;font-weight:700}.pass{background:#10b981;color:#fff}.fail{background:#ef4444;color:#fff}");
        sb.AppendLine("li{margin:6px 0}img{max-width:100%;border-radius:10px;border:1px solid #334155;margin:10px 0 24px}</style></head><body>");
        sb.AppendLine("<h1>MotorWorkbench v" + Version + " · 桌面 GUI 自动化验收报告</h1>");
        sb.AppendLine("<p><span class='badge " + (ok ? "pass'>ALL PASS" : "fail'>FAIL") + "</span> · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</p>");
        if (!string.IsNullOrEmpty(err)) sb.AppendLine("<p style='color:#f87171'>错误：" + WebUtility.HtmlEncode(err) + "</p>");
        sb.AppendLine("<ul>");
        foreach (var r in Results) sb.AppendLine("<li>PASS: " + WebUtility.HtmlEncode(r) + "</li>");
        sb.AppendLine("</ul>");
        foreach (var s in Shots)
        {
            var parts = s.Split('|');
            sb.AppendLine("<h3>" + parts[1] + "</h3><img src='" + parts[0] + "'/>");
        }
        sb.AppendLine("</body></html>");
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }
}
