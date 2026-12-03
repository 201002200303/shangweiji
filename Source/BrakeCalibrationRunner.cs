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
        double calProgress;

        internal sealed class CalibrationStatus
        {
            public string Message;
            public double Progress;
            public Dictionary<string, object>[] Points;
            public Dictionary<string, object> Verification;
        }

        public CalibrationStatus Snapshot()
        {
            lock (gate) return new CalibrationStatus
            {
                Message = calMessage, Progress = calProgress, Points = calPoints.ToArray(), Verification = calVerifyResult
            };
        }

        public void Finish(string message)
        {
            lock (gate) calMessage = message;
        }

        public string Scan(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req, ModernRunJournal journal)
        {
            var b = lease.Board;
            var token = lease.Token;
            double maxTorqueNm = Math.Max(0.2, Math.Min(500.0, Request.Dbl(req, "maxTorqueNm", 2.8)));
            double currentA = Math.Max(0.2, Math.Min(400.0, Request.Dbl(req, "currentA", 1.0)));
            double speedRpm = Math.Max(1.0, Math.Min(300.0, Request.Dbl(req, "speedRpm", 20.0)));
            int maxMv = Math.Max(1000, Math.Min(10000, Request.Int(req, "maxMv", 6000)));
            int stepMv = Math.Max(200, Math.Min(2000, Request.Int(req, "stepMv", 500)));
            int settleMs = Math.Max(200, Math.Min(3000, Request.Int(req, "settleMs", 500)));
            int sampleMs = Math.Max(150, Math.Min(2000, Request.Int(req, "sampleMs", 350)));
            bool bidirectional = Request.Bool(req, "bidirectional", false);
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
            var prm = b.ReadParams().Clone();
            prm.Feedforward = ff.ToArray();
            token.ThrowIfCancellationRequested();
            b.ApplyParams(prm, true);

            lock (gate)
            {
                calProgress = 1.0;
                calMessage = string.Format("标定完成！已采集 {0} 个单调有效点并写入 Flash（最大 {1:0.###} N·m @ {2:0.##} V）",
                    ff.Count, ff[ff.Count - 1].TorqueMilliNm / 1000.0, ff[ff.Count - 1].MilliV / 1000.0);
                return calMessage;
            }
        }

        public object Verify(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req)
        {
            var b = lease.Board;
            double targetNm = Math.Max(0.2, Math.Min(500.0, Request.Dbl(req, "targetNm", 1.5)));
            double currentA = Math.Max(0.3, Math.Min(400.0, Request.Dbl(req, "currentA", 1.0)));
            double speedRpm = Math.Max(1.0, Math.Min(200.0, Request.Dbl(req, "speedRpm", 20.0)));
            var settings = b.ReadParams();
            double boardLimitA = settings.MotorLimitMilliA / 1000.0;
            if (currentA > boardLimitA + 1e-6)
                throw new InvalidOperationException(string.Format(
                    "自检相电流上限 ({0:0.##} A) 超过当前板卡 Flash 保护上限 ({1:0.##} A)，请先在「标定向导」或「设备与安全」提高相电流上限并写入 Flash。",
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

        public static ushort AcquireLoad(H723Connection b, uint owner, TrialAutoLoadPlan plan, double currentA,
            Stopwatch clock, double startTime, double baseTime, double timeout, int maxTorqueAgeMs,
            int stepIndex, int round, CancellationToken token, Action<double> progress, Action<ModernSampleDto> publish)
        {
            var setpoint = new H723Setpoint {
                Mode = H723Mode.Speed, SpeedRpm = plan.SpeedRpm, CurrentA = currentA, BrakeNm = plan.TargetNm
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
                progress(elapsed);

                var received = b.Latest;
                if (received.HasValue && received.Value.TickMs != previousTick)
                {
                    var sample = received.Value;
                    bool gap = previousTick.HasValue && unchecked(sample.TickMs - previousTick.Value) > 100;
                    previousTick = sample.TickMs;
                    if (sample.Stage == BoardStage.LiveTrack)
                    {
                        var dto = ModernRunJournal.ToSample(sample, baseTime + elapsed, plan.TargetNm, plan.SpeedRpm, stepIndex, round);
                        dto.stage = "AutoLoad";
                        publish(dto);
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
                token.WaitHandle.WaitOne(b.PeriodMs);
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

    }
}
