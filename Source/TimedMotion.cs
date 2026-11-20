using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class MotionTest
    {
        public ControlMode Mode;
        public bool RelativePosition;
        public double PositionTravel = QueueProgram.PositionCommandLimit;
        public double Target;
        public double CurrentLimit;
        public double Seconds;
        public bool Infinite;
    }

    internal sealed class MotionTestResult
    {
        public string Message;
        public bool ZeroUnconfirmed;
    }

    internal static class TimedMotion
    {
        public static MotionTestResult Run(ICanLink link, int id, MotionTest settings,
            CancellationToken token, Action<string> log, Action<string> report)
        {
            var result = new MotionTestResult();
            var settingsProfile=SettingsStore.Current.Copy();var monitor=new ReplyMonitor(settingsProfile);
            bool release = false;
            var positionContinuity = new PositionContinuity();
            int positionTimeouts = 0;
            try
            {
                Validate(settings);
                double angle;
                if (settings.Mode == ControlMode.Position)
                {
                    token.ThrowIfCancellationRequested();
                    positionContinuity.Read(link, id, log, settingsProfile.ReadTimeout);
                    token.ThrowIfCancellationRequested();
                    angle = positionContinuity.Read(link, id, log, settingsProfile.ReadTimeout);
                }
                else angle = Read(link, id, 1, token, log);
                double speed = Read(link, id, 2, token, log);
                release = true;
                SettingsStore.Check(settingsProfile.EntryAction,Math.Abs(speed)>settingsProfile.EntrySpeed,"启动速度超过配置阈值。",log);
                double absolute = settings.RelativePosition ? angle + settings.Target : settings.Target;
                if (settings.Mode == ControlMode.Position) ValidatePosition(settings, angle, absolute);
                CanFrame command;
                switch (settings.Mode)
                {
                    case ControlMode.Position:
                        command = Encos.Position(id, (float)absolute, Encos.PositionCommandRpm, settings.CurrentLimit);
                        break;
                    case ControlMode.Velocity:
                        command = Encos.Velocity(id, (float)settings.Target, settings.CurrentLimit);
                        break;
                    case ControlMode.Current:
                        command = Encos.Current(id, settings.Target);
                        break;
                    default:
                        command = Encos.Torque(id, settings.Target);
                        break;
                }
                var clock = Stopwatch.StartNew();
                while (settings.Infinite || clock.Elapsed.TotalSeconds < settings.Seconds)
                {
                    token.ThrowIfCancellationRequested();
                    MotorFeedback observed = monitor.Send(link,command,log);
                    if(observed==null){if(token.WaitHandle.WaitOne(50))token.ThrowIfCancellationRequested();continue;}
                    monitor.Inspect(observed,log);
                    if (settings.Mode == ControlMode.Position)
                    {
                        try
                        {
                            positionContinuity.Read(link, id, log, settingsProfile.ControlTimeout);
                            positionTimeouts = 0;
                        }
                        catch (TimeoutException)
                        {
                            if (++positionTimeouts >= settingsProfile.LostReplyCount)
                                throw new IOException("累计角度反馈连续超时。");
                        }
                    }
                    string text = string.Format("用时 {0:0.0}/{1:0.0} s · 反馈 {2:0.00} rpm · 电机 {3:0.0}°C · 驱动 {4:0.0}°C",
                        clock.Elapsed.TotalSeconds, settings.Seconds, observed.Speed, observed.MotorTemperature, observed.DriverTemperature);
                    text = "实际 "+SettingsStore.Time(clock.Elapsed.TotalSeconds)+" · 剩余 "+(settings.Infinite?"持续运行":SettingsStore.Time(settings.Seconds-clock.Elapsed.TotalSeconds))+" · "+text;
                    if (settings.Mode == ControlMode.Position) text += string.Format(" · 绝对目标 {0:0.00}°", absolute);
                    report(text);

                    if (token.WaitHandle.WaitOne(50)) token.ThrowIfCancellationRequested();
                }
                token.ThrowIfCancellationRequested();
                result.Message = "定时测试完成。";
            }
            catch (OperationCanceledException) { result.Message = "测试已停止。"; }
            catch (Exception error) { result.Message = "测试中止 · " + error.Message; log(result.Message); }
            finally
            {
                if (release)
                {
                    try
                    {
                        double rpm = Encos.ControlSpeed(link.Query(Encos.Current(id, 0),
                            frame => frame.Id == id && frame.Data.Length == 8 && frame.Data[0] >> 5 == 1, log, settingsProfile.ControlTimeout));
                        result.Message += string.Format(" 零电流已回包，转速 {0:0.00} rpm · 轴停稳未确认。", rpm);
                    }
                    catch (Exception error)
                    {
                        result.ZeroUnconfirmed = true;
                        result.Message += " 零电流回包未确认，请使用台架停机。";
                        log("停止确认失败 · " + error.Message);
                    }
                }
            }
            return result;
        }

        private static void ValidatePosition(MotionTest settings, double angle, double absolute)
        {
            double travel = Math.Abs(absolute - angle);
            if (SettingsStore.Current.MaxTravel>0 && travel > SettingsStore.Current.MaxTravel + 1e-9)
                throw new InvalidOperationException(string.Format("当前位置 {0:0.###}°，绝对目标 {1:0.###}°，需移动 {2:0.###}°，超过本次相对角度上限 {3:0.##}°。",
                    angle, absolute, travel, SettingsStore.Current.MaxTravel));
        }

        private static void Validate(MotionTest settings) {
            if(!Enum.IsDefined(typeof(ControlMode),settings.Mode)||double.IsNaN(settings.Target)||double.IsInfinity(settings.Target)||Math.Abs(settings.Target)>(settings.Mode==ControlMode.Position&&!settings.RelativePosition?QueueProgram.EncodingPeak(settings.Mode):QueueProgram.LivePeak(settings.Mode)))throw new ArgumentException("目标超过设备档案或编码范围。");
            if(!settings.Infinite&&(double.IsNaN(settings.Seconds)||double.IsInfinity(settings.Seconds)||settings.Seconds<.05||settings.Seconds>QueueProgram.MaxDuration))throw new ArgumentException("运行时长至少50ms。");
            if(settings.Mode==ControlMode.Position||settings.Mode==ControlMode.Velocity) {
                if(double.IsNaN(settings.CurrentLimit)||settings.CurrentLimit<.1||settings.CurrentLimit>409.5)throw new ArgumentException("伺服电流阈值超出编码范围。");
            }
        }

        private static double Read(ICanLink link, int id, byte code, CancellationToken token, Action<string> log)
        {
            token.ThrowIfCancellationRequested();
            double result = Encos.Value(link.Query(Encos.ReadValue(id, code),
                frame => frame.Id == id && frame.Data.Length == 6 && frame.Data[0] >> 5 == 5 && frame.Data[1] == code, log));
            token.ThrowIfCancellationRequested();
            return result;
        }
    }
}
