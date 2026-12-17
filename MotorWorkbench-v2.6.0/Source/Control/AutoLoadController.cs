using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // One stability window per load search. No transport, timer, report or UI state.
    internal sealed class AutoLoadController
    {
        readonly double target, toleranceNm,rpm,speedTolerance;
        readonly int maxTorqueAgeMs,stableMs,averageMs;
        readonly double minimumS,minRpm;
        double peakTorqueNm, peakSpeedRpm;
        internal const string LowSlipReason="欠滑移 · 实测转速低于 1.5 rpm，板卡禁止继续增加 OUT1，仍可卸载。";
        bool hasTorqueFeedback, hasSpeedFeedback, lowSlip;
        uint? steadySince, lastTorqueStamp;
        long voltageSum;
        readonly Queue<KeyValuePair<uint,ushort>> settledVoltages=new Queue<KeyValuePair<uint,ushort>>();

        internal AutoLoadController(double target,int maxTorqueAgeMs,double rpm=0,double speedTolerance=0)
            :this(new TrialAutoLoadPlan(target,rpm,0,0,speedTolerance),maxTorqueAgeMs) {}

        internal AutoLoadController(TrialAutoLoadPlan plan,int maxTorqueAgeMs)
        {
            target=plan.TargetNm;rpm=plan.SpeedRpm;speedTolerance=plan.SpeedTolerancePct;
            this.maxTorqueAgeMs=maxTorqueAgeMs;
            toleranceNm=plan.ToleranceNm; stableMs=plan.StableMs; averageMs=plan.AverageMs;
            minimumS=plan.MinimumS; minRpm=plan.MinRpm;
        }

        internal static int MaxTorqueAge(BoardV2Params settings)
        {
            return Math.Min(300, Math.Max(60, settings.DynPollMs * 2));
        }

        internal ushort? Observe(BoardSample sample,double elapsed,bool gap,long receptionAgeMs=0)
        {
            lowSlip=sample.LowSlip;
            bool torqueFresh = sample.TorqueAgeMs <= maxTorqueAgeMs - receptionAgeMs;
            bool motorFresh = sample.MotorAgeMs <= 200 - receptionAgeMs;
            double torqueNm = Math.Abs(sample.TorqueMilliNm / 1000.0);
            double speedRpm = Math.Abs(sample.SpeedMilliRpm / 1000.0);
            if (torqueFresh) { hasTorqueFeedback = true; peakTorqueNm = Math.Max(peakTorqueNm, torqueNm); }
            if (motorFresh) { hasSpeedFeedback = true; peakSpeedRpm = Math.Max(peakSpeedRpm, speedRpm); }
            bool inBand = torqueFresh && motorFresh && (toleranceNm<=0 || Math.Abs(torqueNm - target) <= toleranceNm) &&
                          speedRpm >= minRpm && sample.DacCommandMilliV > 0 &&
                (speedTolerance==0||Math.Abs(sample.SpeedMilliRpm*.001-rpm)<=Math.Abs(rpm)*speedTolerance/100);
            if (gap || !inBand)
            {
                ResetWindow();
            }
            if (!torqueFresh) return null;
            // Board telemetry may repeat the same DYN-200 value on multiple stream cycles.
            uint stamp = unchecked(sample.TickMs - sample.TorqueAgeMs);
            if (lastTorqueStamp.HasValue && unchecked((int)(stamp - lastTorqueStamp.Value)) <= 0) return null;
            lastTorqueStamp = stamp;
            if (!inBand) return null;
            if (!steadySince.HasValue) steadySince = stamp;
            // Early voltages still contain the settling transient. Keep the full
            // stability test but freeze the mean of the configured window of fresh samples.
            while (settledVoltages.Count>0 && unchecked(stamp-settledVoltages.Peek().Key)>averageMs)
                voltageSum-=settledVoltages.Dequeue().Value;
            settledVoltages.Enqueue(new KeyValuePair<uint,ushort>(stamp,sample.DacCommandMilliV));
            voltageSum+=sample.DacCommandMilliV;
            if (elapsed >= minimumS && unchecked(stamp - steadySince.Value) >= stableMs)
                return (ushort)Math.Round((double)voltageSum / settledVoltages.Count);
            return null;
        }

        internal void ResetWindow(){steadySince=null;voltageSum=0;settledVoltages.Clear();}

        internal string Diagnosis()
        {
            string diagnostics;
            if (lowSlip) diagnostics=LowSlipReason + (hasTorqueFeedback
                ? string.Format("目标 {0:F3} N·m，实测峰值 {1:F3} N·m。",target,peakTorqueNm)
                : "未收到新鲜的 DYN-200 扭矩反馈。");
            else if (!hasTorqueFeedback) diagnostics = "未收到新鲜的 DYN-200 扭矩反馈，请检查测功仪接线和通信。";
            else if (!hasSpeedFeedback) diagnostics = "未收到新鲜的电机转速反馈，请检查电机连接。";
            else if (peakSpeedRpm < minRpm)
                diagnostics = string.Format("实测峰值 {0:F3} N·m，转速峰值仅 {1:F2} rpm，未达到 "+minRpm+" rpm 滑移门槛，请检查限流和制动负载。",
                    peakTorqueNm, peakSpeedRpm);
            else diagnostics = string.Format("目标 {0:F3} N·m，实测峰值 {1:F3} N·m，未能持续稳定 "+stableMs+" ms，请检查电机限流、转速或制动器供电。",
                target, peakTorqueNm);
            return diagnostics+(speedTolerance>0 ? " 同时要求 "+rpm+" rpm ±"+speedTolerance+"%。":"");
        }
    }
}
