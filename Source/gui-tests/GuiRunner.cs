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
    const string Version = "2.2.0";
    const string FirmwareVersion = "2.4.3";
    const int Port = 18921;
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
            startInfo.EnvironmentVariables["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = "--remote-debugging-port=" + debugPort;
            proc = Process.Start(startInfo);

            // 1. Wait for WebView2 window and local bridge
            WaitForWindow(proc, 15000);
            Assert(proc.MainWindowTitle.Contains("v" + Version), "desktop window title version");
            var st0 = WaitForApiReady(15000);
            Assert((string)st0["version"] == Version, "bridge version " + Version);
            Assert(FileVersionInfo.GetVersionInfo(exe).ProductVersion == Version, "desktop product version " + Version);
            page = BrowserPage.Attach(debugPort);
            page.WaitFor("document.querySelector('header')?.innerText.includes(" + Json.Serialize(Version) + ") === true", "React header version");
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
            page.WaitFor("document.querySelectorAll('.uplot canvas').length > 0", "plan preview chart rendered");
            page.AssertLayout();
            page.Capture(outDir, "01_workbench_preview.png", "主工作区 · 组合与段编排和计划预览");
            Pass("T1 桌面窗口启动、WebView2 渲染、版本 v" + Version + " 一致性、布局和示波器配置持久化");

            // 2. Connect the virtual H723.
            var conn = PostJson("/api/connect", "{\"transport\":\"h723-virtual\",\"port\":\"\"}");
            Assert((bool)conn["connected"], "connected");
            Assert((string)conn["firmware"] == FirmwareVersion, "firmware " + FirmwareVersion);
            Assert((bool)conn["supportsStall"], "supportsStall");
            Pass("T2 虚拟 H723 v" + FirmwareVersion + " 连接握手（200 Hz 阻尼抖振堵转闭环）");

            // 3. Zero Torque + Preset check + 2s Closed-Loop Self-Test
            var z = PostJson("/api/zero-torque", "{}");
            Assert((bool)z["ok"], "zero torque ok");
            var verify = PostJson("/api/calibrate/verify", "{\"targetNm\":1.5,\"currentA\":2.0,\"speedRpm\":20}");
            var vObj = (Dictionary<string, object>)verify["verify"];
            double avgErr = Convert.ToDouble(vObj["avgErrorNm"]);
            Assert(avgErr <= 0.08, "verify closed-loop error <= 0.08 Nm, got " + avgErr);
            Pass(string.Format("T3 DYN-200 调零 + 2 秒闭环自检（目标 1.5 N·m，实测均值 {0} N·m，误差 ±{1} N·m）",
                vObj["avgMeasuredNm"], vObj["avgErrorNm"]));

            // 4. Group + Segment test: duration-limited group with ramp 1.0 -> 2.5 Nm
            string dualPayload = "{\"previewOnly\":false,\"groups\":[{\"name\":\"耐久组合\",\"enabled\":true,\"repeatPolicy\":\"duration\",\"repeatDurationS\":2.0,\"steps\":[{" +
                "\"name\":\"斜坡加载\",\"enabled\":true,\"mode\":\"dual\",\"durationS\":2.0," +
                "\"motorMode\":\"speed\",\"motorShape\":\"const\",\"motorStart\":20,\"motorEnd\":20,\"motorCurrentA\":2.0," +
                "\"brakeMode\":\"closed_nm\",\"brakeShape\":\"ramp\",\"brakeStart\":1.0,\"brakeEnd\":2.5}]}]}";
            PostJson("/api/run/start", dualPayload);
            page.WaitFor("document.querySelectorAll('.uplot canvas').length >= 3", "live oscilloscope rendered");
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
            Pass(string.Format("T6 自适应 Kt 堵转闭环（抱死 {0:F1} V，终点 {1:F3} N·m，最低电流 {2:F3} A 无反转）", stallOut, stallMeas, minStallCur));

            VerifyAutoLoad(page, outDir);
            VerifyNumericInput(page, outDir);
            VerifySafetyReadback(page, outDir);
            VerifyCompiledPlan(page);
            VerifyConfirmedStops();
            page.ClickButton("限制与预检", false);
            page.ClickButton("检查全部段", false);
            page.WaitFor("document.body.innerText.includes('板卡读回 · 相电流上限')", "effective current and voltage limits");
            page.Capture(outDir,"07_limits.png","限制与预检 · 虚拟板读回");
            Pass("T12 新版界面显示生效限制");
            page.ClickButton("试验库",false);
            page.WaitFor("(() => {const s=document.querySelector('select[aria-label=试验包]');if(!s||s.disabled||!s.querySelector('option[value=stiffness]'))return false;s.value='stiffness';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()","stiffness package");
            page.WaitFor("document.querySelectorAll('[data-primary] input').length===3 && document.querySelector('[data-param=ff]').closest('details').open===false","three routine fields, tuning collapsed");
            page.Evaluate("document.querySelector('button[title=切换浅色外观]')?.click();Array.from(document.querySelectorAll('button')).find(b=>b.textContent.trim()==='知道了')?.click();true");
            Thread.Sleep(450);
            page.Capture(outDir,"10_routine.png","日常试验 · 三项输入与保护摘要");
            page.Evaluate("(()=>{const s=document.querySelector('select[aria-label=运行设备]');s.value='board';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            page.WaitFor("document.querySelector('[data-param=port]')?.closest('details').open===true","output encoder setup");
            page.Evaluate("(()=>{const e=document.querySelector('[data-param=port]');Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(e,'COM_TEST');e.dispatchEvent(new Event('input',{bubbles:true}));return true})()");
            page.ClickButton("保存台架设置",false);
            page.WaitFor("document.body.innerText.includes('已保存到本机')","saved fixture");
            page.ClickButton("恢复示例",false);
            page.WaitFor("document.querySelector('[data-param=port]').value===''","defaults restored");
            page.ClickButton("载入本机设置",false);
            page.WaitFor("document.querySelector('[data-param=port]').value==='COM_TEST'","restored fixture");
            page.Evaluate("(()=>{const s=document.querySelector('select[aria-label=运行设备]');s.value='demo';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            page.WaitFor("!document.querySelector('[data-param=port]')","no physical port in simulation");
            Pass("T13 日常三项输入、接线设置保存与恢复，演练免填串口");
            page.ClickButton("先跑低载预检",false);
            page.WaitFor("document.body.innerText.includes('保存最近一次运行报告')", "virtual stiffness report",30000);
            Thread.Sleep(300);
            page.Capture(outDir,"08_stiffness.png","试验库 · 低载合成演练");
            page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes('单圈无法评价') === true","single-cycle report with no repeatability claim");

            page.Evaluate("document.querySelector('iframe[title=运行报告]').scrollIntoView();true");
            Thread.Sleep(350);
            page.Capture(outDir,"09_stiffness_report.png","合成演练 · 刚度报告与曲线");
            Pass("T14 双向刚度演练生成报告");
            page.ClickButton("按当前台架填入建议参数",false);
            page.WaitFor("Math.abs(Number(document.querySelector('[data-param=ff]').value)-1/1.4)<1e-8","import direct");
            page.ClickButton("按草稿峰值与周期重算增益",false);
            page.WaitFor("!Array.from(document.querySelectorAll('button')).find(b=>b.textContent.includes('按当前台架填入')).disabled && !document.querySelector('[role=alert]')","recompute draft");
            page.Evaluate("(()=>{const s=document.querySelector('select[aria-label=试验包]');s.value='backlash';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            page.WaitFor("document.querySelector('[data-param=rated]')!=null && !document.querySelector('[data-param=rated]').closest('section').parentElement.querySelector('input[type=checkbox]')","direct start without confirmation");
            page.ClickButton("启动演练",false);
            page.WaitFor("document.querySelector('iframe[title=运行报告]')?.srcdoc.includes('10 圈平均峰间角差')===true","Python backlash report",40000);
            page.Evaluate("document.querySelector('iframe[title=运行报告]').scrollIntoView();true");
            Thread.Sleep(450);
            page.Capture(outDir,"11_backlash.png","背隙 · Python 逐圈报告");
            page.Evaluate("(()=>{const s=document.querySelector('select[aria-label=试验包]');s.value='stiffness';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            page.WaitFor("document.querySelector('[data-param=peak]')?.value==='10' && document.body.innerText.includes('导入自')","draft retained");
            Pass("外部脚本十圈报告、显式导入、按草稿重算及跨包保留");
            PostJson("/api/run/start", Json.Serialize(new {previewOnly=true,steps=new[]{
                new {mode="sine_stall",durationS=4,sineStallPeakNm=20,sineStallPeriodS=4,stallLockV=6,stallMaxCurrentA=5}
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
            LoadStep(1.5), LoadStep(1.504), "{\"mode\":\"dual\",\"motorMode\":\"speed\",\"motorStart\":20,\"brakeMode\":\"off\",\"durationS\":0.2}",
            LoadStep(1.5), LoadStep(1.6)
        });
        PostJson("/api/run/start", "{\"previewOnly\":true,\"steps\":[" + previewSteps + "]}");
        WaitRunFinished(10000);
        Assert((string)GetJson("/api/state")["lastError"] == "", "automatic-load preview completed without error");
        var preview = RunSamples();
        int[] calibratingSteps = preview.Where(s => Stage(s) == "AutoLoad").Select(s => Convert.ToInt32(s["stepIndex"])).Distinct().ToArray();
        Assert(calibratingSteps.SequenceEqual(new[] { 0, 3, 4 }), "preview reuses nearby targets and recalibrates after off and after target changes");
        var previewFirst = preview.First(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 0);
        var previewReused = preview.First(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 1);
        Assert(SampleNumber(previewFirst, "outCmdV") == SampleNumber(previewReused, "outCmdV"), "preview holds the same voltage across adjacent lock-mode segments");
        var previewTorque = preview.Where(s => Stage(s) == "Executing" && Convert.ToInt32(s["stepIndex"]) == 0)
            .Select(s => SampleNumber(s, "torque")).ToArray();
        Assert(Math.Abs(previewTorque.Min() + 1.5) <= 0.08 && Math.Abs(previewTorque.Max() - 1.5) <= 0.08,
            "offline preview reproduces both signed 1.5 Nm peaks");

        PostJson("/api/run/start", "{\"previewOnly\":true,\"steps\":[" + LoadStep(80) + "]}");
        WaitRunFinished(5000);
        string lockError = (string)GetJson("/api/state")["lastError"];
        Assert(lockError.Contains("超时") && lockError.Contains("实测峰值"), "unreachable target reports a calibration timeout and peak torque: " + lockError);
        var timeout = RunSamples();
        Assert(timeout.Length > 0 && timeout.All(s => Stage(s) == "AutoLoad"), "timeout ends after calibration without executing the motor waveform");
        Pass(string.Format("T7 自动定载与正弦电流（{0:F3} s 锁压 {1:F3} V，DYN-200 峰值 {2:F3} 至 +{3:F3} N·m，离线演练复用、重新寻压与超时保护）",
            calibrationS, lockedBrakeV, torqueMin, torqueMax));
    }

    static string LoadStep(double target)
    {
        return "{\"mode\":\"dual\",\"durationS\":0.6,\"motorMode\":\"current\",\"motorShape\":\"sine\",\"motorStart\":0,\"motorAmp\":2,\"motorFreqHz\":2," +
            "\"brakeMode\":\"lock_nm\",\"lockTimeoutS\":1.5,\"brakeStart\":" + target.ToString(CultureInfo.InvariantCulture) + "}";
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
        Assert(page.InputValue(duration) == "0.1", "positive-minimum input normalizes to 0.1 on blur");
        page.FocusNumber(duration);
        page.InsertText("0.05");
        Assert(page.InputValue(duration) == "0.05", "minimum is applied after editing");
        page.Key("Enter", 13);
        Assert(page.InputValue(duration) == "0.1", "Enter clamps to the minimum");
        Pass("T8 WebView2 数字输入（Backspace 清空无回弹、重输 5、失焦归零与正下限、负数小数和 Enter 落定）");
    }

    static void VerifySafetyReadback(BrowserPage page, string outDir)
    {
        var previous = GetJson("/api/params");
        page.ClickButton("设备与安全", false);
        page.WaitFor("document.body.innerText.includes('测量通道') && document.body.innerText.includes('回采 · OUT1')","five channel monitor");
        page.Capture(outDir,"12_channels.png","五路测量通道 · 虚拟板");
        page.ClickButton("台架装夹",true);
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.714286')","direct FF");
        page.Evaluate("(()=>{const s=document.querySelectorAll('aside select')[1];s.value='series_gearbox';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.793651')","series efficiency");
        page.Evaluate("(()=>{const s=document.querySelectorAll('aside select')[2];s.value='ec-a5020-p2-17h-b';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
        page.WaitFor("document.querySelector('[data-bench-preview]')?.innerText.includes('前馈 0.0466853')","series ratio");
        page.Capture(outDir,"13_fixture.png","串联模组与传感器端换算");
        page.ClickButton("关闭",false);
        page.Evaluate("window.mwbTestFetch = window.fetch; window.fetch = (url, init) => {" +
            " if (url === '/api/params' && init.method === 'POST') window.mwbSafetyPatch = JSON.parse(init.body);" +
            " if (url === '/api/params' && init.method !== 'POST' && window.mwbFailParamRead)" +
            " return Promise.resolve(new Response(JSON.stringify({ok:false,error:'验收模拟读回失败'}),{status:503}));" +
            " return window.mwbTestFetch(url, init); }; window.mwbFailParamRead = true;");
        try
        {
            PostJson("/api/disconnect", "{}");
            var connected = PostJson("/api/connect", "{\"transport\":\"h723-virtual\"}");
            string flashDisabled = "Array.from(document.querySelectorAll('button')).some(b => b.textContent.trim() === '写入板卡 Flash' && b.disabled)";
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
            page.ClickButton("写入板卡 Flash", false);
            page.WaitFor("document.body.innerText.includes('安全参数已写入 Flash 并校验通过')", "safety patch written and verified");
            string[] fields = (page.Evaluate("Object.keys(window.mwbSafetyPatch).sort().join(',')") as string).Split(',');
            Assert(fields.SequenceEqual(new[] { "bootId", "connectionId", "ntcTripC", "persist" }), "only edited NTC value and identities posted");
            var saved = (Dictionary<string, object>)GetJson("/api/params")["params"];
            Assert(SampleNumber(saved, "ntcTripC") == updated &&
                   SampleNumber(saved, "protectMask") == SampleNumber(parameters, "protectMask") &&
                   SampleNumber(saved, "motorLimitMa") == SampleNumber(parameters, "motorLimitMa"), "other protection fields retained");
            PostJson("/api/params", SafetyWrite(baseline, new { ntcTripC = oldThreshold }));
            page.ClickButton("标定向导", false);
            page.ClickButton("2 位 (0.01)", false);
            page.ClickButton("将小数位与方向写入板卡 Flash",false);
            page.WaitFor("document.body.innerText.includes('DYN-200 小数位已设为 2 位并写入 Flash')", "calibration parameter uses the same board identity guard");
            var calibrationParams = (Dictionary<string, object>)GetJson("/api/params")["params"];
            Assert(SampleNumber(calibrationParams, "dynDecimals") == 2, "calibration wizard retained parameter write");
            page.ClickButton("3 位 (0.001)", false);
            page.ClickButton("将小数位与方向写入板卡 Flash",false);
            page.WaitFor("document.body.innerText.includes('DYN-200 小数位已设为 3 位并写入 Flash')", "virtual torque decimals restored");
            var codec=new JavaScriptSerializer();
            string oldCurve=codec.Serialize(((Dictionary<string,object>)GetJson("/api/params")["params"])["feedforward"]);
            PostJson("/api/calibrate/start",codec.Serialize(new {maxMv=4000,stepMv=1000,settleMs=350,sampleMs=200,currentA=2}));
            page.WaitFor("document.body.innerText.includes('标定完成')","fresh scan",15000);
            page.ClickButton("3 · 自检保存",true);
            page.ClickButton("保存到本机",true);
            page.WaitFor("document.body.innerText.includes('已保存到本机')","local save");
            Func<object,string> points=table=>string.Join(",",((System.Collections.IEnumerable)table).Cast<Dictionary<string,object>>()
                .Select(p=>p["mv"]+"/"+p["torqueMnm"]));
            string scan=points(GetJson("/api/state")["scanCurve"]);
            var savedTables=GetJson("/api/presets");
            var local=((System.Collections.IEnumerable)savedTables["presets"]).Cast<Dictionary<string,object>>().Single(p=>Equals(p["name"],savedTables["activePreset"]));
            Assert(scan!=points(codec.DeserializeObject(oldCurve))&&points(local["feedforward"])==scan,"saved fresh scan");
            page.Capture(outDir,"14_calibration.png","本次扫描、本机存档和板卡实读");
            Assert(oldCurve==codec.Serialize(((Dictionary<string,object>)GetJson("/api/params")["params"])["feedforward"]),"board curve unchanged");
            Pass("T9 五通道、直连及串联前馈、保存新扫描且板卡未变，电流、电压、标定点越界拒绝且读回不变，保护参数读回门控、只提交改动字段、旧连接和旧 BOOT_ID 拦截、标定参数写回");
        }
        finally { page.Evaluate("window.fetch = window.mwbTestFetch"); }
    }

    static string SafetyWrite(Dictionary<string, object> identity, object patch)
    {
        var payload = Json.Deserialize<Dictionary<string, object>>(Json.Serialize(patch));
        payload["bootId"] = identity["bootId"];
        payload["connectionId"] = identity["connectionId"];
        payload["persist"] = true;
        return Json.Serialize(payload);
    }

    static void VerifyCompiledPlan(BrowserPage page)
    {
        const string invalid = "{\"groups\":[{\"repeatPolicy\":\"unknown\",\"steps\":[{\"durationS\":0.3}]}]}";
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
        page.ClickButton("试验示波台", false);
        page.ClickButton("计划预览", false);
        page.WaitFor("document.body.innerText.includes('预计总时长')", "frontend displaying compiled plan");
        // Verify single-cycle preview & global multi-round execution (v2.4.0)
        const string multiPlan = "{\"globalRepeatPolicy\":\"count\",\"globalRepeatCount\":2,\"groups\":[" +
            "{\"id\":\"g1\",\"name\":\"准备\",\"repeatPolicy\":\"once\",\"steps\":[{\"durationS\":0.4,\"motorMode\":\"speed\",\"motorStart\":10,\"brakeMode\":\"off\"}]}," +
            "{\"id\":\"g2\",\"name\":\"耐久\",\"repeatPolicy\":\"count\",\"repeatCount\":3,\"steps\":[{\"durationS\":0.3,\"motorMode\":\"speed\",\"motorStart\":20,\"brakeMode\":\"direct_v\",\"brakeStart\":2.0}]}" +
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
        const string run = "{\"steps\":[{\"durationS\":8,\"motorMode\":\"speed\",\"motorStart\":20,\"brakeMode\":\"direct_v\",\"brakeStart\":0.5}]}";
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
            if (proc.MainWindowHandle != IntPtr.Zero)
            {
                ShowWindow(proc.MainWindowHandle, 3);
                SetForegroundWindow(proc.MainWindowHandle);
                return proc.MainWindowHandle;
            }
            Thread.Sleep(150);
        }
        throw new TimeoutException("Main window did not appear.");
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
            return wc.DownloadString(BaseUrl + path);
    }

    static Dictionary<string, object> PostJson(string path, string body)
    {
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
            var chunk = new byte[16384];
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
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
            WaitFor("(() => { const button = Array.from(document.querySelectorAll('button')).find(el => el.textContent.trim()" + match +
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
            var screenshot = Command("Page.captureScreenshot", new { format = "png" });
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
