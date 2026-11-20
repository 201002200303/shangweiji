using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace MotorWorkbench
{
    internal static class ThermalRunner
    {
        internal static string Number(double n) { return n.ToString("0.#####", CultureInfo.InvariantCulture); }
        static MotorFeedback Command(ICanLink link, int id, double amps, EncosMixedPosition.Range range, int timeout)
        {
            var reply = link.Query(Encos.Current(id, amps), r => r.Id == id && r.Data.Length == 8 && (r.Data[0] >> 5) == 1,
                delegate { }, timeout);
            return Encos.Feedback(reply, null, range);
        }
        static MotorFeedback Zero(ICanLink link, int id, EncosMixedPosition.Range range, int timeout, double tolerance)
        {
            for (int i = 0; i < 3; i++)
            {
                var feedback = Command(link, id, 0, range, timeout);
                if (Math.Abs(feedback.PhaseCurrent.Value) <= tolerance) return feedback;
                if (i < 2) Thread.Sleep(20);
            }
            throw new IOException("实测电流仍超出零电流容差");
        }
        public static string Run(ThermalPlan plan, ICanLink link, int id, string path, CancellationToken token, Action<string> display)
        {
            if (link == null || id <= 0) throw new InvalidOperationException("请连接电机");
            var settings = SettingsStore.Current.Copy();
            var levels = plan.Validate(settings);
            var search = new ThermalSearch(plan, levels);
            var report = new ThermalReport(plan, search, id);
            var clock = Stopwatch.StartNew();
            var monitor = new ReplyMonitor(settings);
            string outcome = "";
            using (var log = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                log.WriteLine("elapsed_s,target_a,feedback_phase_current_a,motor_temp_c,driver_temp_c,rpm,position_deg,event");
                EncosMixedPosition.Range range = null;
                double zeroTolerance = 0;
                Action<double, double, MotorFeedback, string> record = (t, sent, f, state) =>
                {
                    log.WriteLine(string.Join(",", Number(t), Number(sent), Number(f.PhaseCurrent.Value), Number(f.MotorTemperature),
                        Number(f.DriverTemperature.Value), Number(f.Speed), Number(f.Position.Value), state));
                    report.Add(new ThermalPoint { Seconds = t, Target = sent, Current = f.PhaseCurrent.Value,
                        Motor = f.MotorTemperature, Driver = f.DriverTemperature.Value, State = state });
                };
                try
                {
                    range = EncosMixedPosition.ReadCurrentRange(link, id, delegate { }, settings.ControlTimeout, token);
                    zeroTolerance = Math.Max(.01, (range.Decode(1,4095) - range.Decode(0,4095)) * 1.5);
                    range.Check(0, "零电流", " A", 1);
                    foreach (int level in levels) range.Check(level / 100.0, "电流档位", " A", 1);
                    if (levels[0] / 100.0 <= 2 * zeroTolerance) throw new InvalidOperationException("首档太低，反馈分辨率无法区分给定与零电流");
                    token.ThrowIfCancellationRequested();
                    var initial = Zero(link, id, range, settings.ControlTimeout, zeroTolerance);
                    record(clock.Elapsed.TotalSeconds, 0, initial, "启动检查");
                    if (initial.MotorTemperature >= ThermalSearch.Limit) throw new InvalidOperationException("启动温度已到限");
                    if (Math.Abs(initial.Speed) > settings.ArrivalRpm) throw new InvalidOperationException("启动时轴未静止");
                    monitor.Inspect(initial, delegate(string msg) { report.Note(clock.Elapsed.TotalSeconds, msg); });
                    double origin = initial.Position.Value, sent = 0, lastStatus = -1, lastTick = clock.Elapsed.TotalSeconds;
                    while (search.Outcome == null)
                    {
                        token.ThrowIfCancellationRequested();
                        double now = clock.Elapsed.TotalSeconds;
                        double dt = now - lastTick;
                        if (dt > Math.Max(.5, settings.ControlTimeout / 1000.0 + .15))
                            throw new IOException("控制循环中断");
                        lastTick = now;
                        double target = search.Target / 100.0;
                        if (settings.RateAction != MonitorAction.关闭 && target > sent)
                        {
                            if (settings.CurrentRate <= 0) throw new InvalidOperationException("设备档案电流变化率为零");
                            sent = Math.Min(target, sent + settings.CurrentRate * dt);
                        }
                        else sent = target;
                        double command = Math.Round(sent, 2, MidpointRounding.AwayFromZero);
                        var f = Command(link, id, command, range, settings.ControlTimeout);
                        double elapsed = clock.Elapsed.TotalSeconds;
                        if (Math.Abs(f.Speed) > settings.ArrivalRpm || Math.Abs(f.Position.Value - origin) > settings.ArrivalDegrees)
                        {
                            record(elapsed, command, f, "堵转位置或速度超差");
                            throw new InvalidOperationException("堵转位置或转速超出设备档案到位容差");
                        }
                        string state = search.Update(elapsed, f, zeroTolerance);
                        if (state == "到限撤流")
                        {
                            MotorFeedback zero;
                            try { zero = Zero(link, id, range, settings.ControlTimeout, zeroTolerance); }
                            finally { record(elapsed, command, f, state); }
                            sent = 0;
                            record(clock.Elapsed.TotalSeconds, 0, zero, "已确认撤流");
                            monitor.Inspect(zero, delegate(string msg) { report.Note(elapsed, msg); });
                        }
                        else record(elapsed, command, f, state);
                        monitor.Inspect(f, delegate(string msg) { report.Note(elapsed, msg); });
                        if (elapsed - lastStatus >= .25 || state == "到限撤流" || state == "已达平衡")
                        {
                            display(string.Format("{0}　{1}　给定 {2:0.00} A　实测 {3:0.00} A　电机 {4:0.0} °C　驱动 {5:0.0} °C",
                                SettingsStore.Time(elapsed), state, command, f.PhaseCurrent, f.MotorTemperature, f.DriverTemperature));
                            log.Flush();
                            lastStatus = elapsed;
                        }
                        if (search.Outcome == null) token.WaitHandle.WaitOne(50);
                    }
                    outcome = search.Outcome;
                }
                catch (OperationCanceledException) { outcome = "手动停止"; }
                catch (Exception error) { outcome = "中止 · " + error.Message; }
                finally
                {
                    if (range != null)
                    {
                        try
                        {
                            var zero = Zero(link, id, range, settings.ControlTimeout, zeroTolerance);
                            record(clock.Elapsed.TotalSeconds, 0, zero, "结束撤流已确认");
                        }
                        catch (Exception error) { outcome += " · 零电流未确认：" + error.Message; }
                    }
                }
            }
            report.Save(path, outcome);
            return outcome;
        }
    }
}
