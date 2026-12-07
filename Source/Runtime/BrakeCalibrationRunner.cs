using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    internal sealed class BrakeCalibrationRunner
    {
        readonly object gate = new object();
        readonly List<Dictionary<string, object>> calPoints = new List<Dictionary<string, object>>();
        Dictionary<string, object> calVerifyResult;
        string calMessage = "";
        double calProgress; string scannedAt; object curve;

        internal sealed class CalibrationStatus
        {
            public string Message, ScannedAt; public object Curve;
            public double Progress;
            public Dictionary<string, object>[] Points;
            public Dictionary<string, object> Verification;
        }

        public CalibrationStatus Snapshot()
        {
            lock (gate) return new CalibrationStatus
            {
                ScannedAt=scannedAt, Curve=curve, Message = calMessage, Progress = calProgress, Points = calPoints.ToArray(), Verification = calVerifyResult
            };
        }

        public void Finish(string message)
        {
            lock (gate) calMessage = message;
        }

        static double Range(double value, double min, double max, string field)
        {
            if (!(value >= min && value <= max))
                throw new ArgumentException(string.Format("标定参数 {0} 输入 {1}，允许 {2} 至 {3}。请核对标定向导及板卡设置。",field,value,min,max));
            return value;
        }

        public string Scan(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req, ModernRunJournal journal)
        {
            var b = lease.Board;
            var token = lease.Token;
            double maxTorqueNm = Range(Request.Dbl(req, "maxTorqueNm", 2.8), 0.2, 500.0, "maxTorqueNm");
            double currentA = Range(Request.Dbl(req, "currentA", 1.0), 0.2, 400.0, "currentA");
            double speedRpm = Range(Request.Dbl(req, "speedRpm", 20.0), 1.0, 300.0, "speedRpm");
            int maxMv = (int)Range(Request.Int(req, "maxMv", 6000), 1000, 10000, "maxMv");
            int stepMv = (int)Range(Request.Int(req, "stepMv", 500), 200, 2000, "stepMv");
            int settleMs = (int)Range(Request.Int(req, "settleMs", 500), 200, 3000, "settleMs");
            int sampleMs = (int)Range(Request.Int(req, "sampleMs", 350), 150, 2000, "sampleMs");
            bool bidirectional = Request.Bool(req, "bidirectional", false);
            var boardLimits = b.ReadParams();
            Range(currentA,0,boardLimits.MotorLimitMilliA/1000.0,"板卡相电流 A");
            Range(maxMv,0,LimitReview.VoltageLimit(boardLimits),"板卡 OUT1 mV");
            uint owner = lease.BeginRun();
            int totalSteps = (int)Math.Ceiling((double)maxMv / stepMv) + 1;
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

                    var sw = Stopwatch.StartNew();
                    double sumT = 0, sumSpd = 0, sumCur = 0;
                    int cnt = 0;
                    int waitTotal = settleMs + sampleMs;
                    while (sw.ElapsedMilliseconds < waitTotal)
                    {
                        token.ThrowIfCancellationRequested();
                        b.SendDebug(owner, rpm, currentA, (ushort)mv);
                        var sample = b.Latest;
                        if (sample.HasValue)
                        {
                            var s = sample.Value;
                            var dto = ModernRunJournal.ToSample(s, sw.Elapsed.TotalSeconds, 0, rpm, -1, 0);
                            journal.Publish(dto);
                            if (sw.ElapsedMilliseconds >= settleMs && s.TorqueAgeMs <= 300)
                            {
                                sumT += Math.Abs(s.TorqueMilliNm);
                                sumSpd += s.SpeedMilliRpm / 1000.0;
                                sumCur += Math.Abs(s.MotorCurrentMilliA) / 1000.0;
                                cnt++;
                            }
                        }
                        token.WaitHandle.WaitOne(15);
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

            var stop = lease.StopMotion();
            if (!stop.Confirmed) throw new IOException(stop.Message);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                scannedAt=DateTimeOffset.Now.ToString("o");
                curve=ff.ConvertAll(p=>new {torqueMnm=p.TorqueMilliNm,mv=p.MilliV});
                calProgress = 1.0;
                calMessage = string.Format("标定完成！已采集 {0} 个单调有效点，尚未写板，自检使用板卡当前表（最大 {1:0.###} N·m @ {2:0.##} V）",
                    ff.Count, ff[ff.Count - 1].TorqueMilliNm / 1000.0, ff[ff.Count - 1].MilliV / 1000.0);
                return calMessage;
            }
        }

        public object Verify(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req)
        {
            var b = lease.Board;
            double targetNm = Range(Request.Dbl(req, "targetNm", 1.5), 0.2, 500.0, "targetNm");
            double currentA = Range(Request.Dbl(req, "currentA", 1.0), 0.3, 400.0, "currentA");
            double speedRpm = Range(Request.Dbl(req, "speedRpm", 20.0), 1.0, 200.0, "speedRpm");
            var settings = b.ReadParams();
            double boardLimitA = settings.MotorLimitMilliA / 1000.0;
            if (currentA > boardLimitA + 1e-6)
                throw new InvalidOperationException(string.Format(
                    "自检相电流上限 ({0:0.##} A) 超过当前板卡 Flash 保护上限 ({1:0.##} A)，请先在「标定向导」或「设备与安全」核对相电流上限。",
                    currentA, boardLimitA));
            uint owner = lease.BeginRun();
            var sw = Stopwatch.StartNew();
            double sumT = 0, sumAbsErr = 0, maxErr = 0;
            int cnt = 0;
            while (sw.ElapsedMilliseconds < 2500)
            {
                lease.Token.ThrowIfCancellationRequested();
                b.Send(owner, new H723Setpoint
                {
                    Mode = H723Mode.Speed,
                    SpeedRpm = speedRpm,
                    CurrentA = currentA,
                    BrakeNm = targetNm
                });
                var sample = b.Latest;
                if (sample.HasValue && sw.ElapsedMilliseconds >= 1000)
                {
                    double meas = Math.Abs(sample.Value.TorqueMilliNm) / 1000.0;
                    double err = Math.Abs(meas - targetNm);
                    sumT += meas;
                    sumAbsErr += err;
                    if (err > maxErr) maxErr = err;
                    cnt++;
                }
                lease.Token.WaitHandle.WaitOne(b.PeriodMs);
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
                calMessage = string.Format("2 秒闭环自检{0} · 目标 {1:0.##} N·m · 实测 {2:0.###} N·m · 平均误差 ±{3:0.###} N·m",
                    passed ? "通过" : "偏差偏大", targetNm, avgMeas, avgErr);
            }
            return new { ok = true, verify = res };
        }

    }
}
