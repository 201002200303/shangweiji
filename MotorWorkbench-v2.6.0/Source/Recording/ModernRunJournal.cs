using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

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
        public double? mosC;
        public double? slopeCPerH;
        public double motorCmd;
        public string sentMode;
        public double? controlTarget;
        public double? sentMotor, sentBrakeV, sentBrakeNm, angleOrigin, sentLimitA;
        public bool sentZeroCurrent;
        internal void Attach(H723Setpoint p)
        {
            // A completed USB write is not a CAN acknowledgement.
            sentMode=p.Mode.ToString();
            if(p.Mode==H723Mode.StallTorque || (!p.BrakeDirect && p.Mode!=H723Mode.Rest)
                || stage=="CurrentStall" || stage=="AutoLoad" || stage=="LowSlip" || (p.Mode==H723Mode.Position && lockedBrakeV.HasValue)
                || (p.Mode==H723Mode.Current && targetTorque!=0 && !lockedBrakeV.HasValue))
                controlTarget=targetTorque;
            double? value=null;
            switch(p.Mode)
            {
                case H723Mode.Speed:
                    value=p.SpeedRpm;
                    sentZeroCurrent=H723Setpoint.Milli(p.CurrentA)==0;
                    break;
                case H723Mode.Position:
                case H723Mode.Mit: value=p.AngleDegrees;break;
                case H723Mode.Current: value=p.CurrentA;break;
                case H723Mode.Torque:
                case H723Mode.StallTorque: value=p.FeedTorqueNm;break;
            }
            if(value.HasValue)sentMotor=H723Setpoint.Milli(value.Value)*.001;
            if(p.Mode==H723Mode.Speed||p.Mode==H723Mode.Position||p.Mode==H723Mode.StallTorque)
                sentLimitA=H723Setpoint.Milli(p.CurrentA)*.001;
            if(p.BrakeDirect)sentBrakeV=p.BrakeDirectMv*.001;
            else if(p.Mode!=H723Mode.Rest)sentBrakeNm=Math.Round(p.BrakeNm*1000)*.001;
        }
        public string stage;
        public string thermalPhase;
        public double? fitSinceS;
        public double? lockedBrakeV;
        public string fault;
        public int stepIndex;
        public int round, globalRound;
    }

    internal sealed class ModernRunJournal
    {
        readonly object gate = new object();
        readonly List<ModernSampleDto> history = new List<ModernSampleDto>(20000);
        readonly Queue<ModernSampleDto> live = new Queue<ModernSampleDto>(2048);
        ModernSampleDto latest;
        string preset = "", port = "", boardCurve = "", runId = "", angleSource = "";
        H723Connection streaming;
        internal void Bind(H723Connection source, Dictionary<string,object> bench)
        {
            lock(gate)
            {
                streaming=source;
                if(source==null||bench==null)return;
                object motor,drive;
                bench.TryGetValue("jointModule",out motor);
                bench.TryGetValue("transmission",out drive);
                var m=motor as Dictionary<string,object>;
                var t=drive as Dictionary<string,object>;
                if(m!=null && t!=null)
                    preset+=" · "+ModernRequest.Str(m,"model","")+" / "+ModernRequest.Str(t,"mode","")+
                        " · Kt "+ModernRequest.Str(t,"effectiveKt","未知")+" N·m/A · "+ModernRequest.Str(t,"origin","");
            }
        }

        public ModernSampleDto Latest { get { lock (gate) return latest; } }
        public int Count { get { lock (gate) return history.Count; } }
        internal ModernSampleDto[] Recorded() { return Capture().Samples; }

        int globalRound = 1;
        public void SetGlobalRound(int value) { lock (gate) globalRound = value; }

        public void Begin(string runPreset, string runPort, string id="")
        {
            lock (gate)
            {
                runId=id; angleSource="";
                preset = runPreset;
                boardCurve = "未读取";
                port = runPort;
                globalRound = 1;
                history.Clear();
                live.Clear();
            }
        }

        internal void RecordAngleSource(string source) { lock(gate) angleSource=source; }

        internal void RecordBoardCurve(bool simulation, BoardV2Params settings)
        {
            var table=settings.Feedforward;
            string key=BrakeCalibrationRunner.FeedforwardKey(table);
            lock(gate) boardCurve=(simulation?"虚拟板":"H723")+" · "+table.Length+" 点"+
                (key.Length==0 ? " · 空表" : " · mV : mN·m · "+key.Replace(";","，"));
        }

        public void Publish(ModernSampleDto sample, bool record = false, bool stream = false)
        {
            lock (gate)
            {
                if(record && sample!=null && streaming!=null && streaming.LastSent.HasValue)
                    sample.Attach(streaming.LastSent.Value);
                if (sample != null) sample.globalRound = globalRound;
                latest = sample;
                if (record) history.Add(sample);
                if ((record || stream) && live.Count < 4000) live.Enqueue(sample);
            }
        }

        public List<ModernSampleDto> Drain()
        {
            lock (gate)
            {
                if (live.Count == 0) return null;
                var batch = new List<ModernSampleDto>(Math.Min(live.Count, 200));
                while (live.Count > 0 && batch.Count < 200) batch.Add(live.Dequeue());
                return batch;
            }
        }

        sealed class RunSnapshot
        {
            public ModernSampleDto[] Samples;
            public string Preset, Port, BoardCurve, RunId, AngleSource;
        }

        RunSnapshot Capture(string expectedId=null)
        {
            lock (gate)
            {
                if (expectedId!=null && expectedId!=runId) throw new InvalidOperationException("试验编号已变化，请重新导出");
                return new RunSnapshot { Samples=history.ToArray(), Preset=preset, Port=port, BoardCurve=boardCurve,
                    RunId=runId, AngleSource=angleSource };
            }
        }

        public static ModernSampleDto ToSample(BoardSample s, double t, double targetTorqueNm, double motorCmd, int stepIndex, int round)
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
                mosC = s.HasDriveTemp && s.MotorAgeMs <= 250 ? s.DriveCentiC / 100.0 : (double?)null,
                motorCmd = Math.Round(motorCmd, 3),
                stage = s.Stage.ToString(),
                fault = s.Fault.ToString(),
                stepIndex = stepIndex,
                round = round
            };
        }

        // Snapshot the run identity and every recorded row together. Serialize off the journal lock.
        internal ModernSampleDto[] FullSamples(out string id)
        {
            var view = Capture();
            id = view.RunId;
            return view.Samples;
        }

        public object HistorySnapshot()
        {
            lock (gate)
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

        public byte[] Csv(string expectedId=null)
        {
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            sb.AppendLine("time_s,round,step,motor_cmd,target_torque_nm,dyn200_torque_nm,torque_err_nm,speed_rpm,angle_deg,phase_a,out_cmd_v,out_meas_v,bus_v,bus_a,bus_w,ntc_c,motor_c,stage,fault,locked_brake_v,global_round,group_round,mos_c,run_id,angle_source,sent_mode,sent_motor,sent_brake_v,sent_brake_nm,angle_origin_deg,sent_limit_a,zero_speed_release,control_target_nm");
            var view=Capture(expectedId);
            foreach (var s in view.Samples)
            {
                string err = Fmt(TrackingError(s));
                sb.AppendFormat(inv, "{0:0.0000},{1},{2},{3:0.###},{4:0.####},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16},{17},{18},{19},{20},{1},{21},{22},{23},{24},{25},{26},{27},{28},{29},{30},{31}\r\n",
                    s.t, s.round, s.stepIndex + 1, s.motorCmd, s.targetTorque,
                    Fmt(s.torque), err, Fmt(s.speed), Fmt(s.angle), Fmt(s.phaseA),
                    Fmt(s.outCmdV), Fmt(s.outMeasV), Fmt(s.busV), Fmt(s.busA), Fmt(s.busW),
                    Fmt(s.ntcC), Fmt(s.motorC), s.stage, s.fault, Fmt(s.lockedBrakeV), s.globalRound, Fmt(s.mosC),view.RunId,view.AngleSource,s.sentMode,Fmt(s.sentMotor),Fmt(s.sentBrakeV),Fmt(s.sentBrakeNm),Fmt(s.angleOrigin),Fmt(s.sentLimitA),s.sentZeroCurrent?1:0,Fmt(s.controlTarget));
            }
            return new UTF8Encoding(true).GetBytes(sb.ToString());
        }

        public byte[] Html(string expectedId=null)
        {
            var inv = CultureInfo.InvariantCulture;
            var view = Capture(expectedId);
            var samples = view.Samples;
            int count = samples.Length;
            double maxT = 0, minSignedT = double.MaxValue, maxSignedT = double.MinValue;
            double maxErr = 0, maxErrAt = 0, sumErr = 0, duration = count > 0 ? samples[count - 1].t : 0;
            double maxSpd = 0, maxCur = 0, maxPower = 0;
            double? maxNtc = null, maxMotorC = null, maxMosC = null;
            int errCnt = 0, autoLoadCnt = 0;

            var segments = new List<SegmentStat>();
            SegmentStat curSeg = null;

            foreach (var s in samples)
            {
                if (s.stage == "AutoLoad") autoLoadCnt++;
                if (s.torque.HasValue)
                {
                    double tv = s.torque.Value;
                    double absT = Math.Abs(tv);
                    if (absT > maxT) maxT = absT;
                    if (tv < minSignedT) minSignedT = tv;
                    if (tv > maxSignedT) maxSignedT = tv;
                    var error = TrackingError(s);
                    if (s.targetTorque != 0 && error.HasValue)
                    {
                        double e = Math.Abs(error.Value);
                        sumErr += e; errCnt++;
                        if (e > maxErr) { maxErr = e; maxErrAt = s.t; }
                    }
                }
                if (s.speed.HasValue && Math.Abs(s.speed.Value) > maxSpd) maxSpd = Math.Abs(s.speed.Value);
                if (s.phaseA.HasValue && Math.Abs(s.phaseA.Value) > maxCur) maxCur = Math.Abs(s.phaseA.Value);
                if (s.busW.HasValue && Math.Abs(s.busW.Value) > maxPower) maxPower = Math.Abs(s.busW.Value);
                if (s.ntcC.HasValue && (!maxNtc.HasValue || s.ntcC.Value > maxNtc.Value)) maxNtc = s.ntcC;
                if (s.motorC.HasValue && (!maxMotorC.HasValue || s.motorC.Value > maxMotorC.Value)) maxMotorC = s.motorC;
                if (s.mosC.HasValue && (!maxMosC.HasValue || s.mosC.Value > maxMosC.Value)) maxMosC = s.mosC;

                if (curSeg == null || curSeg.GlobalRound!=s.globalRound || curSeg.Round != s.round || curSeg.StepIndex != s.stepIndex)
                {
                    curSeg = new SegmentStat { GlobalRound = s.globalRound, Round = s.round, StepIndex = s.stepIndex, StartT = s.t, EndT = s.t };
                    segments.Add(curSeg);
                }
                curSeg.EndT = s.t;
                curSeg.Count++;
                if (s.torque.HasValue)
                {
                    curSeg.TorqueSum += s.torque.Value;
                    curSeg.TorqueCount++;
                    if (Math.Abs(s.torque.Value) > curSeg.MaxAbsTorque) curSeg.MaxAbsTorque = Math.Abs(s.torque.Value);
                    var err = TrackingError(s);
                    if (s.targetTorque != 0 && err.HasValue)
                    {
                        curSeg.ErrSum += Math.Abs(err.Value);
                        curSeg.ErrCount++;
                    }
                }
                curSeg.MaxTarget=Math.Max(curSeg.MaxTarget,Math.Abs(s.targetTorque));
            }
            double avgErr = errCnt > 0 ? sumErr / errCnt : 0;
            string torqueRangeSub = minSignedT <= maxSignedT
                ? string.Format(inv, "实测范围 [{0:0.000}, {1:0.000}] N·m", minSignedT, maxSignedT)
                : "DYN-200 绝对峰值";
            string errLabel = errCnt > 0 ? string.Format(inv, "±{0:0.000} N·m", avgErr) : (autoLoadCnt > 0 ? "锁压正反转" : "开环运行");
            string errSub = errCnt > 0
                ? string.Format(inv, "最大 ±{0:0.000} N·m @ {1:0.00}s", maxErr, maxErrAt)
                : (autoLoadCnt > 0 ? "自动寻压后锁压执行" : "无闭环扭矩参考");

            var sb = new StringBuilder(32768);
            sb.AppendLine("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'>");
            sb.AppendLine("<title>MotorWorkbench v3.0.0 台架试验报告</title>");
            sb.AppendLine("<style>");
            sb.AppendLine(":root{--bg:#f8fafc;--card:#ffffff;--ink:#0f172a;--muted:#64748b;--line:#e2e8f0;--accent:#0284c7}");
            sb.AppendLine("*{box-sizing:border-box}body{font-family:'Microsoft YaHei UI','PingFang SC',sans-serif;background:var(--bg);color:var(--ink);margin:0;padding:28px 24px;line-height:1.5}");
            sb.AppendLine(".wrap{max-width:1120px;margin:0 auto}.head{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:20px 24px;display:flex;justify-content:space-between;align-items:flex-end;gap:16px;flex-wrap:wrap}");
            sb.AppendLine("h1{margin:0;font-size:20px;font-weight:700;letter-spacing:-.01em}.meta{font-size:12.5px;color:var(--muted);margin-top:6px}");
            sb.AppendLine(".badge{font-size:12px;font-weight:600;color:#0369a1;background:#e0f2fe;padding:4px 10px;border-radius:999px}");
            sb.AppendLine(".kpis{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;margin:16px 0}");
            sb.AppendLine(".kpi{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:14px 16px}");
            sb.AppendLine(".kpi-label{font-size:12px;color:var(--muted)}.kpi-val{font-size:22px;font-weight:700;margin-top:4px;font-variant-numeric:tabular-nums}");
            sb.AppendLine(".kpi-sub{font-size:11.5px;color:var(--muted);margin-top:2px;font-variant-numeric:tabular-nums}");
            sb.AppendLine(".panel{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:18px 20px;margin:16px 0}");
            sb.AppendLine(".panel-title{font-size:14px;font-weight:600;margin:0 0 12px 0;display:flex;justify-content:space-between;align-items:center}");
            sb.AppendLine(".legend{display:flex;gap:14px;font-size:12px;color:var(--muted);font-weight:400}.dot{display:inline-block;width:9px;height:9px;border-radius:50%;margin-right:5px;vertical-align:middle}");
            sb.AppendLine("svg.chart{width:100%;height:auto;display:block}table{width:100%;border-collapse:collapse;font-size:12.5px;font-variant-numeric:tabular-nums}");
            sb.AppendLine("th,td{padding:8px 10px;border-bottom:1px solid var(--line);text-align:left}th{color:var(--muted);font-weight:600;background:#f1f5f9}");
            sb.AppendLine("@media print{body{background:#fff;padding:0}.panel,.head,.kpi{break-inside:avoid;box-shadow:none}}");
            sb.AppendLine("</style></head><body><div class='wrap'>");

            sb.AppendFormat(inv,
                "<div class='head'><div><h1>MotorWorkbench v3.0.0 · 台架试验分析报告</h1>" +
                "<div class='meta'>生成时间：{0} &nbsp;|&nbsp; 本机台架方案 {1} &nbsp;|&nbsp; 连接通道：{2}</div></div>" +
                "<div class='badge'>采样 {3} 帧 · {4:0.00} s</div></div>",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv),
                WebUtility.HtmlEncode(string.IsNullOrEmpty(view.Preset)?"未选择":view.Preset),
                WebUtility.HtmlEncode(string.IsNullOrEmpty(view.Port) ? "离线演练" : view.Port),
                count, duration);

            sb.Append("<div class='meta'>试验编号 "+WebUtility.HtmlEncode(view.RunId)+" · 测角来源 "+WebUtility.HtmlEncode(view.AngleSource)+"</div>");
            sb.Append("<div class='meta'>启动时读到的运行前馈表 · "+WebUtility.HtmlEncode(view.BoardCurve)+"</div>");
            sb.Append("<div class='kpis'>");
            AppendKpi(sb, inv, "峰值实测扭矩", minSignedT<=maxSignedT ? string.Format(inv, "{0:0.000} N·m", maxT) : "—", torqueRangeSub);
            AppendKpi(sb, inv, "闭环跟踪误差", errLabel, errSub);
            AppendKpi(sb, inv, "峰值转速 / 电流", string.Format(inv, "{0:0.0} rpm", maxSpd), string.Format(inv, "相电流峰值 {0:0.00} A", maxCur));
            AppendKpi(sb, inv, "峰值功率 / 温度", string.Format(inv, "{0:0.0} W", maxPower),
                string.Format(inv, "线圈 {0} · 驱动 MOS {1} · NTC {2}", Temperature(maxMotorC, inv), Temperature(maxMosC, inv), Temperature(maxNtc, inv)));
            sb.Append("</div>");

            if (count >= 2)
            {
                sb.Append("<div class='panel'><div class='panel-title'><span>CH1 · 扭矩目标、下发与反馈</span>" +
                    "<span class='legend'><span><i class='dot' style='background:#0284c7'></i>目标扭矩 (N·m)</span><span><i class='dot' style='background:#805ad5'></i>主机扭矩下发 (N·m)</span>" +
                    "<span><i class='dot' style='background:#ea580c'></i>DYN-200 实测 (N·m)</span></span></div>");
                sb.Append(BuildSvgChart(samples, duration, "扭矩 (N·m)",
                    new[] {
                        new SvgSeries { Color = "#0284c7", Dashed = true, Selector = s => s.sentMode==null?(double?)s.targetTorque:s.controlTarget },
                        new SvgSeries { Color = "#805ad5", Command=true, Selector=s=>s.sentMode=="StallTorque"?s.sentMotor:s.sentBrakeNm },
                        new SvgSeries { Color = "#ea580c", Dashed = false, Selector = s => s.torque }
                    }));
                sb.Append("</div>");

                sb.Append("<div class='panel'><div class='panel-title'><span>CH2 · 电机相电流与转速</span>" +
                    "<span class='legend'><span><i class='dot' style='background:#9333ea'></i>相电流 (A)</span>" +
                    "<span><i class='dot' style='background:#059669'></i>转速 (rpm)</span></span></div>");
                sb.Append(BuildSvgChart(samples, duration, "电流 (A) / 转速",
                    new[] {
                        new SvgSeries { Color = "#9333ea", Dashed = false, Selector = s => s.phaseA },
                        new SvgSeries { Color = "#059669", Dashed = false, Selector = s => s.speed }
                    }, dualAxis: true));
                sb.Append("</div>");

                sb.Append("<div class='panel'><div class='panel-title'><span>CH3 · OUT1 制动励磁电压与母线功率</span>" +
                    "<span class='legend'><span><i class='dot' style='background:#2563eb'></i>OUT1 指令 (V)</span>" +
                    "<span><i class='dot' style='background:#e11d48'></i>OUT1 回采 (V)</span>" +
                    "<span><i class='dot' style='background:#d97706'></i>母线功率 (W)</span></span></div>");
                sb.Append(BuildSvgChart(samples, duration, "电压 (V) / 功率",
                    new[] {
                        new SvgSeries { Color = "#2563eb", Dashed = true, Selector = s => s.outCmdV },
                        new SvgSeries { Color = "#e11d48", Dashed = false, Selector = s => s.outMeasV },
                        new SvgSeries { Color = "#d97706", Dashed = false, Selector = s => s.busW }
                    }, dualAxis: true));
                sb.Append("</div>");
            }

            if (segments.Count > 0)
            {
                sb.Append("<div class='panel'><div class='panel-title'><span>分段执行统计明细</span><span class='legend'>共 " + segments.Count + " 段记录</span></div>");
                sb.Append("<table><thead><tr><th>轮次</th><th>段序号</th><th>时间区间 (s)</th><th>持续 (s)</th><th>有效扭矩帧 / 总帧</th><th>目标峰值 (N·m)</th><th>实测峰值 (N·m)</th><th>实测均值 (N·m)</th><th>平均误差 (N·m)</th></tr></thead><tbody>");
                foreach (var seg in segments)
                {
                    double meanT = seg.TorqueCount > 0 ? seg.TorqueSum / seg.TorqueCount : 0;
                    string errText = seg.ErrCount > 0 ? string.Format(inv, "±{0:0.000}", seg.ErrSum / seg.ErrCount) : "—";
                    sb.AppendFormat(inv,
                        "<tr><td>全局 {10} · 组内 {0}</td><td>段 {1}</td><td>{2:0.00} ~ {3:0.00}</td><td>{4:0.00}</td><td>{5}</td><td>{6:0.000}</td><td>{7:0.000}</td><td>{8:0.000}</td><td>{9}</td></tr>",
                        seg.Round, seg.StepIndex + 1, seg.StartT, seg.EndT, Math.Max(0, seg.EndT - seg.StartT), seg.TorqueCount+" / "+seg.Count,
                        seg.MaxTarget, seg.TorqueCount>0 ? seg.MaxAbsTorque.ToString("F3",inv) : "—", seg.TorqueCount>0 ? meanT.ToString("F3",inv) : "—", errText, seg.GlobalRound);
                }
                sb.Append("</tbody></table></div>");
            }

            sb.Append("</div></body></html>");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        sealed class SegmentStat
        {
            public int GlobalRound, Round, StepIndex, Count, TorqueCount, ErrCount;
            public double StartT, EndT, MaxTarget, MaxAbsTorque, TorqueSum, ErrSum;
        }

        sealed class SvgSeries
        {
            public string Color;
            public bool Dashed,Command;
            public Func<ModernSampleDto, double?> Selector;
        }

        static void AppendKpi(StringBuilder sb, CultureInfo inv, string label, string val, string sub)
        {
            sb.AppendFormat(inv, "<div class='kpi'><div class='kpi-label'>{0}</div><div class='kpi-val'>{1}</div><div class='kpi-sub'>{2}</div></div>",
                WebUtility.HtmlEncode(label), WebUtility.HtmlEncode(val), WebUtility.HtmlEncode(sub));
        }

        static string BuildSvgChart(ModernSampleDto[] samples, double totalS, string leftLabel, SvgSeries[] seriesList, bool dualAxis = false)
        {
            var inv = CultureInfo.InvariantCulture;
            const double W = 1040, H = 220, L = 68, R = 56, T = 14, B = 32;
            double pw = W - L - R, ph = H - T - B;
            double tMax = Math.Max(0.1, totalS);

            // Compute axis ranges (left Y for first group / all if !dualAxis; right Y for last series if dualAxis)
            double lMin = double.MaxValue, lMax = double.MinValue;
            double rMin = double.MaxValue, rMax = double.MinValue;
            for (int si = 0; si < seriesList.Length; si++)
            {
                bool right = dualAxis && si == seriesList.Length - 1;
                foreach (var s in samples)
                {
                    var v = seriesList[si].Selector(s);
                    if (!v.HasValue || double.IsNaN(v.Value) || double.IsInfinity(v.Value)) continue;
                    if (right) { if (v.Value < rMin) rMin = v.Value; if (v.Value > rMax) rMax = v.Value; }
                    else { if (v.Value < lMin) lMin = v.Value; if (v.Value > lMax) lMax = v.Value; }
                }
            }
            PadRange(ref lMin, ref lMax);
            if (dualAxis) PadRange(ref rMin, ref rMax);

            var sb = new StringBuilder(8192);
            sb.AppendFormat(inv, "<svg class='chart' viewBox='0 0 {0} {1}' xmlns='http://www.w3.org/2000/svg'>", W, H);
            sb.AppendFormat(inv, "<rect x='{0}' y='{1}' width='{2}' height='{3}' fill='#ffffff' stroke='#cbd5e1' stroke-width='1'/>", L, T, pw, ph);

            // Grid lines & tick labels
            for (int g = 0; g <= 4; g++)
            {
                double frac = g / 4.0;
                double y = T + ph * (1 - frac);
                double lv = lMin + (lMax - lMin) * frac;
                sb.AppendFormat(inv, "<line x1='{0}' y1='{1:0.#}' x2='{2}' y2='{1:0.#}' stroke='#e2e8f0' stroke-dasharray='3,3'/>", L, y, L + pw);
                sb.AppendFormat(inv, "<text x='{0}' y='{1:0.#}' text-anchor='end' font-size='11' fill='#475569' font-family='Consolas,monospace'>{2:0.##}</text>", L - 7, y + 4, lv);
                if (dualAxis)
                {
                    double rv = rMin + (rMax - rMin) * frac;
                    sb.AppendFormat(inv, "<text x='{0}' y='{1:0.#}' text-anchor='start' font-size='11' fill='#64748b' font-family='Consolas,monospace'>{2:0.#}</text>", L + pw + 7, y + 4, rv);
                }
            }
            for (int gx = 0; gx <= 5; gx++)
            {
                double frac = gx / 5.0;
                double x = L + pw * frac;
                double tv = tMax * frac;
                sb.AppendFormat(inv, "<line x1='{0:0.#}' y1='{1}' x2='{0:0.#}' y2='{2}' stroke='#e2e8f0' stroke-dasharray='3,3'/>", x, T, T + ph);
                sb.AppendFormat(inv, "<text x='{0:0.#}' y='{1}' text-anchor='middle' font-size='11' fill='#475569' font-family='Consolas,monospace'>{2:0.##}s</text>", x, H - 10, tv);
            }
            sb.AppendFormat(inv, "<text x='16' y='{0:0.#}' transform='rotate(-90 16,{0:0.#})' text-anchor='middle' font-size='11.5' font-weight='600' fill='#334155'>{1}</text>",
                T + ph / 2, WebUtility.HtmlEncode(leftLabel));

            // Break series on every known gap, including gaps inside a decimation bucket.
            int width = Math.Max(1,(samples.Length+479)/480);
            for (int si=0; si<seriesList.Length; si++)
            {
                var sr=seriesList[si];
                bool right=dualAxis && si==seriesList.Length-1;
                double lo=right?rMin:lMin, hi=right?rMax:lMax;
                var pts=new StringBuilder();
                int i=0;
                while (i<samples.Length)
                {
                    var first=sr.Selector(samples[i]);
                    if (!first.HasValue || double.IsNaN(first.Value)) { i++; continue; }
                    int start=i;
                    pts.Clear();
                    while (i<samples.Length)
                    {
                        int end=Math.Min(samples.Length,i+width), min=i, max=i;
                        double low=double.PositiveInfinity, high=double.NegativeInfinity;
                        for (;i<end;i++)
                        {
                            var value=sr.Selector(samples[i]);
                            if (!value.HasValue || double.IsNaN(value.Value)) break;
                            if (value.Value<low) {low=value.Value;min=i;}
                            if (value.Value>=high) {high=value.Value;max=i;}
                        }
                        if (low<=high)
                        {
                            int a=Math.Min(min,max), z=Math.Max(min,max);
                            AppendSvgPt(pts,inv,L,T,pw,ph,tMax,lo,hi,samples[a].t,sr.Selector(samples[a]).Value);
                            if (a!=z) AppendSvgPt(pts,inv,L,T,pw,ph,tMax,lo,hi,samples[z].t,sr.Selector(samples[z]).Value);
                        }
                        if (i<end) break;
                    }
                    if (i==start+1)
                        sb.AppendFormat(inv,"<circle fill='{0}' r='1.8' cx='{1:0.#}' cy='{2:0.#}'/>",sr.Color,
                            L+samples[start].t/tMax*pw,T+(1-(first.Value-lo)/Math.Max(1e-9,hi-lo))*ph);
                    else sb.AppendFormat(inv,"<polyline fill='none' stroke='{0}' stroke-width='1.8'{1} points='{2}'/>",
                            sr.Color,sr.Command?" stroke-dasharray='8,3,2,3'":sr.Dashed?" stroke-dasharray='5,4'":"",pts);
                }
            }
            sb.Append("</svg>");
            return sb.ToString();
        }

        static void PadRange(ref double min, ref double max)
        {
            if (min > max) { min = 0; max = 1; return; }
            double span = max - min;
            double pad = span > 1e-6 ? span * 0.1 : Math.Max(0.2, Math.Abs(max) * 0.2);
            min -= pad; max += pad;
        }

        static void AppendSvgPt(StringBuilder pts, CultureInfo inv, double L, double T, double pw, double ph,
            double tMax, double yMin, double yMax, double t, double v)
        {
            double x = L + (t / tMax) * pw;
            double y = T + (1 - (v - yMin) / Math.Max(1e-9, yMax - yMin)) * ph;
            pts.AppendFormat(inv, "{0:0.#},{1:0.#} ", x, y);
        }

        static string Fmt(double? v) { return v.HasValue ? v.Value.ToString("0.####", CultureInfo.InvariantCulture) : ""; }
        static string Temperature(double? v, CultureInfo culture) { return v.HasValue ? v.Value.ToString("0.0", culture) + " °C" : "—"; }

        static double? TrackingError(ModernSampleDto s)
        {
            if (!s.torque.HasValue || s.stage=="AutoLoad" || s.stage=="LowSlip" || (s.sentMode!=null && !s.controlTarget.HasValue) || (s.lockedBrakeV.HasValue && s.sentMode!="Position")) return null;
            return (s.sentBrakeNm.HasValue ? Math.Abs(s.torque.Value) : s.torque.Value) - s.targetTorque;
        }

    }
}
