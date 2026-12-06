using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    internal static class AutoLoadController
    {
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
