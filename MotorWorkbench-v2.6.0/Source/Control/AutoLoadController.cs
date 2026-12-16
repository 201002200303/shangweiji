using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // One stability window per load search. No transport, timer, report or UI state.
    internal sealed class AutoLoadController
    {
        readonly double target, toleranceNm,rpm,speedTolerance;
        readonly int maxTorqueAgeMs;
        double peakTorqueNm, peakSpeedRpm;
        bool hasTorqueFeedback, hasSpeedFeedback;
        uint? steadySince, lastTorqueStamp;
        long voltageSum;
        readonly Queue<KeyValuePair<uint,ushort>> settledVoltages=new Queue<KeyValuePair<uint,ushort>>();

        internal AutoLoadController(double target,int maxTorqueAgeMs,double rpm=0,double speedTolerance=0)
        {
            this.target=target;this.rpm=rpm;this.speedTolerance=speedTolerance;
            this.maxTorqueAgeMs=maxTorqueAgeMs;
            toleranceNm=Math.Max(.03,target*.03);
        }

        internal static int MaxTorqueAge(BoardV2Params settings)
        {
            return Math.Min(300, Math.Max(60, settings.DynPollMs * 2));
        }

        internal ushort? Observe(BoardSample sample,double elapsed,bool gap,long receptionAgeMs=0)
        {
            bool torqueFresh = sample.TorqueAgeMs <= maxTorqueAgeMs - receptionAgeMs;
            bool motorFresh = sample.MotorAgeMs <= 200 - receptionAgeMs;
            double torqueNm = Math.Abs(sample.TorqueMilliNm / 1000.0);
            double speedRpm = Math.Abs(sample.SpeedMilliRpm / 1000.0);
            if (torqueFresh) { hasTorqueFeedback = true; peakTorqueNm = Math.Max(peakTorqueNm, torqueNm); }
            if (motorFresh) { hasSpeedFeedback = true; peakSpeedRpm = Math.Max(peakSpeedRpm, speedRpm); }
            bool inBand = torqueFresh && motorFresh && Math.Abs(torqueNm - target) <= toleranceNm &&
                          speedRpm >= 3 && sample.DacCommandMilliV > 0 &&
                (speedTolerance==0||Math.Abs(sample.SpeedMilliRpm*.001-rpm)<=rpm*speedTolerance/100);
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
            // stability test but freeze the mean of the last 150 ms of fresh samples.
            while (settledVoltages.Count>0 && unchecked(stamp-settledVoltages.Peek().Key)>150)
                voltageSum-=settledVoltages.Dequeue().Value;
            settledVoltages.Enqueue(new KeyValuePair<uint,ushort>(stamp,sample.DacCommandMilliV));
            voltageSum+=sample.DacCommandMilliV;
            if (elapsed >= .8 && unchecked(stamp - steadySince.Value) >= 500)
                return (ushort)Math.Round((double)voltageSum / settledVoltages.Count);
            return null;
        }

        internal void ResetWindow(){steadySince=null;voltageSum=0;settledVoltages.Clear();}

        internal string Diagnosis()
        {
            string diagnostics;
            if (!hasTorqueFeedback) diagnostics = "未收到新鲜的 DYN-200 扭矩反馈，请检查测功仪接线和通信。";
            else if (!hasSpeedFeedback) diagnostics = "未收到新鲜的电机转速反馈，请检查电机连接。";
            else if (peakSpeedRpm < 3)
                diagnostics = string.Format("实测峰值 {0:F3} N·m，转速峰值仅 {1:F2} rpm，未达到 3 rpm 滑移门槛，请检查限流和制动负载。",
                    peakTorqueNm, peakSpeedRpm);
            else diagnostics = string.Format("目标 {0:F3} N·m，实测峰值 {1:F3} N·m，未能持续稳定 500 ms，请检查电机限流、转速或制动器供电。",
                target, peakTorqueNm);
            return diagnostics+(speedTolerance>0 ? " 同时要求 "+rpm+" rpm ±"+speedTolerance+"%。":"");
        }
    }
}
