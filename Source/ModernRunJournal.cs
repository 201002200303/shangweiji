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
        public double motorCmd;
        public string stage;
        public double? lockedBrakeV;
        public string fault;
        public int stepIndex;
        public int round;
    }

    internal sealed class ModernRunJournal
    {
        readonly object gate = new object();
        readonly List<ModernSampleDto> history = new List<ModernSampleDto>(20000);
        readonly Queue<ModernSampleDto> live = new Queue<ModernSampleDto>(2048);
        ModernSampleDto latest;
        string preset = "", port = "";

        public ModernSampleDto Latest { get { lock (gate) return latest; } }
        public int Count { get { lock (gate) return history.Count; } }

        public void Begin(string runPreset, string runPort)
        {
            lock (gate)
            {
                preset = runPreset;
                port = runPort;
                history.Clear();
                live.Clear();
            }
        }

        public void Publish(ModernSampleDto sample, bool record = false, bool stream = false)
        {
            lock (gate)
            {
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
            public string Preset, Port;
        }

        RunSnapshot Capture()
        {
            lock (gate) return new RunSnapshot { Samples = history.ToArray(), Preset = preset, Port = port };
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
                motorCmd = Math.Round(motorCmd, 3),
                stage = s.Stage.ToString(),
                fault = s.Fault.ToString(),
                stepIndex = stepIndex,
                round = round
            };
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

        public byte[] Csv()
        {
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            sb.AppendLine("time_s,round,step,motor_cmd,target_torque_nm,dyn200_torque_nm,torque_err_nm,speed_rpm,angle_deg,phase_a,out_cmd_v,out_meas_v,bus_v,bus_a,bus_w,ntc_c,motor_c,stage,fault,locked_brake_v");
            foreach (var s in Capture().Samples)
            {
                string err = Fmt(TrackingError(s));
                sb.AppendFormat(inv, "{0:0.0000},{1},{2},{3:0.###},{4:0.####},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16},{17},{18},{19}\r\n",
                    s.t, s.round, s.stepIndex + 1, s.motorCmd, s.targetTorque,
                    Fmt(s.torque), err, Fmt(s.speed), Fmt(s.angle), Fmt(s.phaseA),
                    Fmt(s.outCmdV), Fmt(s.outMeasV), Fmt(s.busV), Fmt(s.busA), Fmt(s.busW),
                    Fmt(s.ntcC), Fmt(s.motorC), s.stage, s.fault, Fmt(s.lockedBrakeV));
            }
            return new UTF8Encoding(true).GetBytes(sb.ToString());
        }

        public byte[] Html()
        {
            var inv = CultureInfo.InvariantCulture;
            var view = Capture();
            var samples = view.Samples;
            int count = samples.Length;
            double maxT = 0, maxErr = 0, sumErr = 0, duration = 0;
            int errCnt = 0;
            if (count > 0) duration = samples[count - 1].t;
            foreach (var s in samples)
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
            double avgErr = errCnt > 0 ? sumErr / errCnt : 0;
            string html = string.Format(inv,
                "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><title>MotorWorkbench v2.3.1 试验报告</title>" +
                "<style>body{{font-family:'Microsoft YaHei UI',sans-serif;background:#0f172a;color:#e2e8f0;padding:32px;max-width:960px;margin:0 auto}}" +
                ".grid{{display:grid;grid-template-columns:repeat(4,1fr);gap:16px;margin:24px 0}}.card{{background:#1e293b;padding:18px;border-radius:12px;border:1px solid #334155}}" +
                ".val{{font-size:24px;font-weight:700;color:#38bdf8;margin-top:6px}}</style></head><body>" +
                "<h1>MotorWorkbench v2.3.1 · 台架试验报告</h1><p>生成时间：{0} · 预设：{1} · 连接：{2}</p>" +
                "<div class='grid'><div class='card'><div>采样点数</div><div class='val'>{3}</div></div>" +
                "<div class='card'><div>总时长</div><div class='val'>{4:0.2} s</div></div>" +
                "<div class='card'><div>峰值实测扭矩</div><div class='val'>{5:0.3} N·m</div></div>" +
                "<div class='card'><div>平均闭环误差</div><div class='val'>±{6:0.3} N·m</div></div></div>" +
                "<p>最大闭环误差：±{7:0.3} N·m。完整逐帧数据请点击 CSV 导出。</p></body></html>",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv), WebUtility.HtmlEncode(view.Preset), WebUtility.HtmlEncode(view.Port), count, duration, maxT, avgErr, maxErr);
            return Encoding.UTF8.GetBytes(html);
        }

        static string Fmt(double? v) { return v.HasValue ? v.Value.ToString("0.####", CultureInfo.InvariantCulture) : ""; }

        static double? TrackingError(ModernSampleDto s)
        {
            if (!s.torque.HasValue || s.lockedBrakeV.HasValue) return null;
            double torque = s.stage == "AutoLoad" ? Math.Abs(s.torque.Value) : s.torque.Value;
            return torque - s.targetTorque;
        }

    }
}
