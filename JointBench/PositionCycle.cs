using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MotorWorkbench;

namespace JointBench
{
    internal sealed class PositionCycleResult
    {
        public readonly List<PositionCycleSample> Samples = new List<PositionCycleSample>();
        public double ForwardSeconds, ReverseSeconds;
        public double LoadNm, SpeedLimitRpm, CurrentLimitA;
        public bool LoadTracked;
        public double PeriodSeconds { get { return ForwardSeconds + ReverseSeconds; } }
    }

    internal struct PositionCycleSample
    {
        public uint TickMs;
        public int AngleMilliDegrees, SpeedMilliRpm, TorqueMilliNm, CurrentMilliA;
        public ushort OutputMilliV;
    }

    internal static class PositionCycle
    {
        private const uint ArrivalMs = 150;
        private const long PositionTolerance = 1000, StoppedSpeed = 500;

        public static PositionCycleResult Run(IPositionBench board, uint speed, uint current, uint torque,
            CancellationToken stop, Action<string> progress)
        {
            if (!board.SupportsPosition || speed < 1000 || current < 100)
                throw new InvalidOperationException("需要支持位置控制的板卡和有限的转速、相电流上限。");
            var parameters = board.ReadV2Params();
            if (current > parameters.MotorLimitMilliA)
                throw new InvalidOperationException("相电流上限超过板端配置。");
            if (torque != 0 && (parameters.Feedforward.Length < 2 ||
                parameters.Feedforward[parameters.Feedforward.Length - 1].TorqueMilliNm < torque))
                throw new InvalidOperationException("目标负载超出前馈表已覆盖的实测扭矩范围。");
            if (torque != 0)
            {
                const BoardProtectionMask required = BoardProtectionMask.Overload | BoardProtectionMask.BusPower;
                if ((parameters.ProtectMask & required) != required || parameters.TripMilliNm <= torque ||
                    parameters.BusMinMilliV == 0 || parameters.BusMaxMilliV <= parameters.BusMinMilliV ||
                    parameters.BusMaxMilliV > 85000 || parameters.DacLimitMilliV == 0 ||
                    parameters.DacSlewMilliVPerS == 0)
                    throw new InvalidOperationException("带载前需要在第 3 页设置母线电压窗口、扭矩过载保护、OUT1 上限和输出斜率。");
                if (parameters.DacBiasMilliV > parameters.Feedforward[0].MilliV)
                    throw new InvalidOperationException("死区偏置高于首个前馈点的电压，请核对前馈表。");
            }

            var latest = board.Latest;
            if (!latest.HasValue || latest.Value.Stage != BoardStage.Idle || latest.Value.DacCommandMilliV != 0 ||
                latest.Value.MotorAgeMs > 200 || Math.Abs((long)latest.Value.SpeedMilliRpm) > StoppedSpeed)
                throw new IOException("开始前需要新鲜的待机、停稳及 OUT1 归零遥测。");
            stop.ThrowIfCancellationRequested();
            var angle = board.ReadAngle();
            if (angle.AgeMs > 150 || angle.AngleMilliDegrees > int.MaxValue - 360000)
                throw new IOException("无法取得有效的起始累计角度。");

            var result = new PositionCycleResult
            {
                LoadNm = torque / 1000.0,
                SpeedLimitRpm = speed / 1000.0,
                CurrentLimitA = current / 1000.0
            };
            var command = new BoardPositionCommand
            {
                RunId = unchecked((uint)Environment.TickCount) | 1u,
                AngleMilliDegrees = angle.AngleMilliDegrees + 360000,
                SpeedLimitMilliRpm = speed,
                MotorLimitMilliA = current,
                TargetTorqueMilliNm = torque
            };
            uint? motionAt = null;
            uint observed = angle.TickMs;
            bool stopSent = false;
            try
            {
                if (progress != null) progress("正向 360°");
                stop.ThrowIfCancellationRequested();
                board.SendPosition(command, stop);
                bool forwardLoad;
                uint turn = WaitArrival(board, command, angle.AngleMilliDegrees, stop, result,
                    ref observed, ref motionAt, out forwardLoad);
                if (!motionAt.HasValue) throw new IOException("未观察到有效的正向运动。");

                if (progress != null) progress("反向返回起点");
                stop.ThrowIfCancellationRequested();
                command.AngleMilliDegrees = angle.AngleMilliDegrees;
                board.SendPosition(command, stop);
                bool reverseLoad;
                uint finished = WaitArrival(board, command, angle.AngleMilliDegrees, stop, result,
                    ref observed, ref motionAt, out reverseLoad);
                result.ForwardSeconds = unchecked(turn - motionAt.Value) / 1000.0;
                result.ReverseSeconds = unchecked(finished - turn) / 1000.0;
                result.LoadTracked = forwardLoad && reverseLoad;
                board.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle });
                stopSent = true;
                ConfirmIdle(board, finished, angle.AngleMilliDegrees, stop);
                return result;
            }
            finally
            {
                if (!stopSent)
                {
                    try { board.SendLiveCommand(new BoardLiveCommand { Mode = BoardLiveMode.Idle }); }
                    catch { }
                }
            }
        }

        private static uint WaitArrival(IPositionBench board, BoardPositionCommand command, int origin,
            CancellationToken stop, PositionCycleResult result, ref uint observed, ref uint? motionAt, out bool loadTracked)
        {
            var timer = Stopwatch.StartNew();
            double timeout = 5000 + 90000000.0 / command.SpeedLimitMilliRpm;
            uint? stableSince = null, lastAngle = null, lastMotor = null, lastTorque = null;
            int loadedSamples = 0, loadMatches = 0;
            while (timer.ElapsedMilliseconds < timeout)
            {
                stop.ThrowIfCancellationRequested();
                if (board.Failure != null) throw new IOException(board.Failure);
                var batch = board.TakeTelemetry();
                if (batch == null || batch.RunId != command.RunId) continue;
                foreach (var sample in batch.Samples)
                {
                    if (sample.Fault != BoardFault.None || sample.Stage == BoardStage.Complete)
                        throw new IOException("板端已停止或故障锁存 · " + sample.Fault);
                    if (!batch.IsPosition || sample.Stage != BoardStage.LiveTrack || !Newer(sample.TickMs, observed)) continue;
                    observed = sample.TickMs;
                    if (sample.AngleAgeMs > 150 || sample.MotorAgeMs > 200 || sample.TorqueAgeMs > 300)
                        throw new IOException("角度、转速或扭矩反馈超时。");
                    long offset = (long)sample.AngleMilliDegrees - origin;
                    result.Samples.Add(new PositionCycleSample
                    {
                        TickMs = sample.TickMs,
                        AngleMilliDegrees = checked((int)offset),
                        SpeedMilliRpm = sample.SpeedMilliRpm,
                        TorqueMilliNm = sample.TorqueMilliNm,
                        CurrentMilliA = sample.MotorCurrentMilliA,
                        OutputMilliV = sample.DacCommandMilliV
                    });
                    long speed = Math.Abs((long)sample.SpeedMilliRpm);
                    if (!motionAt.HasValue && (Math.Abs(offset) >= 100 || speed > StoppedSpeed))
                        motionAt = sample.TickMs;
                    uint torqueTick = unchecked(sample.TickMs - sample.TorqueAgeMs);
                    if (speed >= 1000 && command.TargetTorqueMilliNm > 0 &&
                        (!lastTorque.HasValue || Newer(torqueTick, lastTorque.Value)))
                    {
                        lastTorque = torqueTick;
                        loadedSamples++;
                        if (Math.Abs(Math.Abs((long)sample.TorqueMilliNm) - command.TargetTorqueMilliNm) <=
                            Math.Max(100.0, command.TargetTorqueMilliNm * 0.05)) loadMatches++;
                    }
                    uint angleTick = unchecked(sample.TickMs - sample.AngleAgeMs);
                    uint motorTick = unchecked(sample.TickMs - sample.MotorAgeMs);
                    if (Math.Abs((long)sample.AngleMilliDegrees - command.AngleMilliDegrees) > PositionTolerance ||
                        speed > StoppedSpeed)
                    {
                        stableSince = null;
                        continue;
                    }
                    if ((lastAngle.HasValue && !Newer(angleTick, lastAngle.Value)) ||
                        (lastMotor.HasValue && !Newer(motorTick, lastMotor.Value))) continue;
                    lastAngle = angleTick;
                    lastMotor = motorTick;
                    uint bothFreshAt = sample.AngleAgeMs > sample.MotorAgeMs ? angleTick : motorTick;
                    if (!stableSince.HasValue) stableSince = bothFreshAt;
                    if (unchecked(bothFreshAt - stableSince.Value) >= ArrivalMs)
                    {
                        loadTracked = command.TargetTorqueMilliNm == 0 ||
                            (loadedSamples >= 3 && loadMatches * 10 >= loadedSamples * 9);
                        return sample.TickMs;
                    }
                }
            }
            throw new IOException("到位超时，已结束本轮。");
        }

        private static void ConfirmIdle(IPositionBench board, uint afterTick, int origin, CancellationToken stop)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < BoardProtocol.HeartbeatTimeoutMs)
            {
                stop.ThrowIfCancellationRequested();
                if (board.Failure != null) throw new IOException(board.Failure);
                var latest = board.Latest;
                if (latest.HasValue && Newer(latest.Value.TickMs, afterTick))
                {
                    var sample = latest.Value;
                    if (sample.Fault != BoardFault.None) throw new IOException("停止后收到板端故障 · " + sample.Fault);
                    if (sample.Stage == BoardStage.Idle && sample.DacCommandMilliV == 0 &&
                        sample.MotorAgeMs <= 200 && Math.Abs((long)sample.SpeedMilliRpm) <= StoppedSpeed)
                    {
                        var angle = board.ReadAngle();
                        if (angle.AgeMs <= 150 && Math.Abs((long)angle.AngleMilliDegrees - origin) <= PositionTolerance)
                            return;
                    }
                }
                stop.WaitHandle.WaitOne(15);
            }
            throw new IOException("未确认停稳、OUT1 归零并返回起点。");
        }

        private static bool Newer(uint now, uint prior)
        {
            uint delta = unchecked(now - prior);
            return delta > 0 && delta <= int.MaxValue;
        }
    }

    internal static class PositionCycleReport
    {
        public static void Export(string path, PositionCycleResult result, bool virtualBoard = false)
        {
            var plot = new ScottPlot.Plot(1150, 470);
            var time = result.Samples.Select(p => unchecked(p.TickMs - result.Samples[0].TickMs) / 1000.0).ToArray();
            var trace = plot.AddScatter(time, result.Samples.Select(p => p.AngleMilliDegrees / 1000.0).ToArray(),
                label: "Relative angle (deg)", markerSize: 0);
            var torque = plot.AddScatter(time, result.Samples.Select(p => p.TorqueMilliNm / 1000.0).ToArray(),
                label: "Measured torque (N·m)", markerSize: 0);
            torque.YAxisIndex = 1;
            plot.YAxis2.Ticks(true);
            plot.YAxis2.Label("Torque (N·m)");
            plot.YAxis.Label("Relative angle (deg)");
            plot.XAxis.Label("Board telemetry time (s)");
            plot.Legend();
            var format = CultureInfo.InvariantCulture;
            var text = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>JointBench 位置往返报告</title>");
            text.Append("<style>body{font:16px system-ui,sans-serif;max-width:1150px;margin:32px auto;padding:0 24px;color:#182b3d}img{max-width:100%}th,td{padding:6px 14px;text-align:right;border-bottom:1px solid #d5e0e7}</style>");
            text.Append("<h1>输出轴位置往返报告</h1>");
            if (virtualBoard) text.Append("<p>模拟数据来自虚拟板卡，仅用于离线验证。</p>");
            text.AppendFormat(format, "<p>负载设定 {0:F3} N·m · 正向 {1:F3} s · 返回 {2:F3} s · 往返 {3:F3} s</p>",
                result.LoadNm, result.ForwardSeconds, result.ReverseSeconds, result.PeriodSeconds);
            text.AppendFormat(format, "<p>速度上限 {0:F1} rpm · 相电流上限 {1:F1} A · 到位容差 1° · 稳定时间 150 ms</p>",
                result.SpeedLimitRpm, result.CurrentLimitA);
            text.Append(result.LoadTracked ? "<p>本轮到位条件满足。</p>" :
                "<p>实际负载未满足本轮跟踪条件。周期仅供诊断。</p>");
            using (var bitmap = plot.GetBitmap())
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                text.Append("<img alt=\"实测角度与扭矩随时间变化\" src=\"data:image/png;base64,")
                    .Append(Convert.ToBase64String(stream.ToArray())).Append("\">");
            }
            text.Append("<h2>实测样本</h2><table><tr><th>时间 (s)</th><th>相对角度 (°)</th><th>转速 (rpm)</th><th>扭矩 (N·m)</th><th>相电流 (A)</th><th>OUT1 (mV)</th></tr>");
            for (int i = 0; i < time.Length; i++)
            {
                var p = result.Samples[i];
                text.AppendFormat(format, "<tr><td>{0:F3}</td><td>{1:F3}</td><td>{2:F3}</td><td>{3:F3}</td><td>{4:F3}</td><td>{5}</td></tr>",
                    time[i], p.AngleMilliDegrees / 1000.0, p.SpeedMilliRpm / 1000.0, p.TorqueMilliNm / 1000.0,
                    p.CurrentMilliA / 1000.0, p.OutputMilliV);
            }
            text.Append("</table>");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }
    }
}
