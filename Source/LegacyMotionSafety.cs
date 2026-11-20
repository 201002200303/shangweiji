using System;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class LegacyMotionSafety
    {
        private readonly WorkbenchSettings settings;
        private double? previousGiven, previousGivenTime;
        private ControlMode? previousGivenMode;

        public LegacyMotionSafety(WorkbenchSettings settings)
        {
            this.settings = settings;
        }

        public void CheckEntrySpeed(double rpm, Action<string> trace)
        {
            SettingsStore.Check(settings.EntryAction, Math.Abs(rpm) > settings.EntrySpeed,
                "启动实测 " + rpm.ToString("0.00") + " rpm 超过档案阈值 " + settings.EntrySpeed, trace);
        }

        public void CheckPositionEntry(double angle, double firstTarget, Action<string> trace)
        {
            SettingsStore.Check(settings.PositionEntryAction, Math.Abs(firstTarget - angle) > settings.PositionEntryError,
                "角度接管失败：当前位置 " + angle + "°，首目标 " + firstTarget + "°，配置误差 " + settings.PositionEntryError + "°", trace);
        }

        public void CheckTravel(Segment segment, double displacement)
        {
            if (settings.MaxTravel > 0 && Math.Abs(displacement) > settings.MaxTravel + 1e-9)
                throw new InvalidOperationException(segment.Name + " 的累计目标超出配置的相对行程。");
        }

        public void CheckTarget(Segment segment, RunSample sample, double? samplePositionOrigin, double? positionOrigin,
            double completedTime, Action<string> trace)
        {
            ControlMode mode = segment.Mode;
            double rateLimit = mode == ControlMode.Current ? settings.CurrentRate : mode == ControlMode.Torque ?
                settings.TorqueRate : mode == ControlMode.Position ? settings.PositionRate : settings.SpeedRate;
            double rateTarget = samplePositionOrigin.HasValue
                ? samplePositionOrigin.Value - positionOrigin.Value + sample.Target : sample.Target;
            if (mode == ControlMode.Position) CheckTravel(segment, rateTarget);
            double delta=Math.Abs(rateTarget-(previousGivenMode==mode?previousGiven.Value:0));
            double rateInterval = previousGivenMode == mode && previousGivenTime.HasValue
                ? Math.Max(sample.PeriodSeconds / 2, completedTime + sample.PlannedTime - previousGivenTime.Value)
                : sample.PeriodSeconds;
            SettingsStore.Check(settings.RateAction,delta/rateInterval>rateLimit+1e-9,
                "第 "+(sample.Segment+1)+" 段「"+segment.Name+"」t="+sample.PlannedTime.ToString("0.000")+"s 给定变化 "+delta.ToString("0.###")+" "+QueueProgram.Unit(mode)+" 超过变化率配置 "+rateLimit+"/s",trace);
            previousGiven=rateTarget;previousGivenMode=mode;
            previousGivenTime=completedTime+sample.PlannedTime;
        }

        public void InspectFeedback(MotorFeedback feedback, Action<string> trace)
        {
            if (feedback == null) return;
            SettingsStore.Check(settings.SpeedAction, Math.Abs(feedback.Speed) > settings.FeedbackSpeed,
                "反馈转速 " + feedback.Speed.ToString("0.###") + " rpm 超过配置阈值 " + settings.FeedbackSpeed, trace);
            SettingsStore.Check(settings.TemperatureAction,
                Math.Max(feedback.MotorTemperature, feedback.DriverTemperature ?? feedback.MotorTemperature) > settings.Temperature,
                "电机/驱动温度超过配置阈值 " + settings.Temperature, trace);
        }

        public string Stop(IMotionRunChannel channel, bool confirmRest, Action<string> trace, StringBuilder frames)
        {
            if (channel == null) return "离线演练，无停稳检查";
            if (!channel.HasDispatched) return "未下发运动指令";
            frames.Clear();
            try
            {
                double rpm = channel.SendZeroCurrent(trace);
                string ack = string.Format("零电流已回包，回包转速 {0:0.00} rpm", rpm);
                return ack + (confirmRest ? " · " + CheckRest(channel, trace) : " · 轴停稳未确认");
            }
            catch (Exception error) { return "零电流未确认，请使用台架停机 · " + error.Message; }
        }

        private string CheckRest(IMotionRunChannel channel, Action<string> trace)
        {
            const int windowMs = 1500, intervalMs = 80;
            var wait = Stopwatch.StartNew();
            int steady = 0;
            double low = 0, high = 0, rpm = 0;
            try
            {
                while (wait.ElapsedMilliseconds + intervalMs < windowMs)
                {
                    Thread.Sleep(intervalMs);
                    int budget = Math.Min(settings.ControlTimeout, windowMs - (int)wait.ElapsedMilliseconds);
                    if (budget <= 0) break;
                    rpm = channel.ReadParameter(2, trace, budget);
                    budget = Math.Min(settings.ControlTimeout, windowMs - (int)wait.ElapsedMilliseconds);
                    if (budget <= 0) break;
                    double angle = channel.ReadParameter(1, trace, budget);
                    if (Math.Abs(rpm) > settings.ArrivalRpm) { steady = 0; continue; }
                    if (steady == 0 || Math.Max(high, angle) - Math.Min(low, angle) > settings.ArrivalDegrees)
                    {
                        low = high = angle;
                        steady = 1;
                    }
                    else
                    {
                        low = Math.Min(low, angle);
                        high = Math.Max(high, angle);
                        if (++steady >= 3)
                            return string.Format("轴已确认停稳（只读 3 次，末次 {0:0.###} rpm，角度跨度 {1:0.###}°）", rpm, high-low);
                    }
                }
                return string.Format("轴停稳未确认（1.5 s 内未连续达标，末次转速 {0:0.###} rpm）", rpm);
            }
            catch (Exception error)
            {
                return "轴停稳未确认（只读反馈失败：" + error.Message + "）";
            }
        }

    }
}
