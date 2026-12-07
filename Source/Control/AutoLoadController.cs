using System;

namespace MotorWorkbench
{
    // One stability window per load search. No transport, timer, report or UI state.
    internal sealed class AutoLoadController
    {
        readonly double target, toleranceNm;
        readonly int maxTorqueAgeMs;
        double peakTorqueNm, peakSpeedRpm;
        bool hasTorqueFeedback, hasSpeedFeedback;
        uint? steadySince;
        long voltageSum;
        int voltageCount;

        internal AutoLoadController(double target,int maxTorqueAgeMs)
        {
            this.target=target;
            this.maxTorqueAgeMs=maxTorqueAgeMs;
            toleranceNm=Math.Max(.03,target*.03);
        }

        internal ushort? Observe(BoardSample sample,double elapsed,bool gap)
        {
            bool torqueFresh = sample.TorqueAgeMs <= maxTorqueAgeMs;
            bool motorFresh = sample.MotorAgeMs <= 200;
            double torqueNm = Math.Abs(sample.TorqueMilliNm / 1000.0);
            double speedRpm = Math.Abs(sample.SpeedMilliRpm / 1000.0);
            if (torqueFresh) { hasTorqueFeedback = true; peakTorqueNm = Math.Max(peakTorqueNm, torqueNm); }
            if (motorFresh) { hasSpeedFeedback = true; peakSpeedRpm = Math.Max(peakSpeedRpm, speedRpm); }
            bool inBand = torqueFresh && motorFresh && Math.Abs(torqueNm - target) <= toleranceNm &&
                          speedRpm >= 3 && sample.DacCommandMilliV > 0;
            if (gap || !inBand)
            {
                ResetWindow();
            }
            if (inBand)
            {
                if (!steadySince.HasValue) steadySince = sample.TickMs;
                voltageSum += sample.DacCommandMilliV;
                voltageCount++;
                if (elapsed >= .8 && unchecked(sample.TickMs - steadySince.Value) >= 500)
                    return (ushort)Math.Round((double)voltageSum / voltageCount);
            }
            return null;
        }

        internal void ResetWindow(){steadySince=null;voltageSum=0;voltageCount=0;}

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
            return diagnostics;
        }
    }
}
