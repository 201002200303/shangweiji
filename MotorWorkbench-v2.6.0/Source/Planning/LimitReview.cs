using System;
using System.Collections.Generic;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class LimitReview
    {
        public readonly List<string> errors = new List<string>();
        public readonly List<string> details = new List<string>();
        public bool allowed { get { return errors.Count == 0; } }
        public void Require()
        {
            if (!allowed) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        internal static ushort VoltageLimit(BoardV2Params p)
        {
            return p.DacLimitMilliV == 0 ? p.DacRangeMilliV : Math.Min(p.DacRangeMilliV, p.DacLimitMilliV);
        }

        public static LimitReview Board(H723Connection board, BoardV2Params p)
        {
            var r = new LimitReview();
            r.details.Add(string.Format("{0} · 固件 {1} · BOOT {2} · {3} · 指令周期 {4} ms",
                board.IsVirtual ? "虚拟板" : "连接板卡", board.Features.Version, board.Features.BootId,
                p.LoadedFromFlash ? "当前 RAM · Flash 来源标志为真，持久值未核实" : "当前运行参数 RAM", board.PeriodMs));
            r.details.Add(string.Format("板卡读回 · 相电流上限 {0:G} A。OUT1 量程 {1:G} V，配置 {2}，有效上限 {3:G} V，变化率 {4}。在设备与安全页核对，预检不会写参数。",
                p.MotorLimitMilliA/1000.0, p.DacRangeMilliV/1000.0, p.DacLimitMilliV == 0 ? "0（沿用量程）" : p.DacLimitMilliV/1000.0+" V",
                VoltageLimit(p)/1000.0, p.DacSlewMilliVPerS == 0 ? "未限制" : p.DacSlewMilliVPerS/1000.0+" V/s"));
            Action<BoardProtectionMask,string> protection = (bit, text) =>
                r.details.Add(((p.ProtectMask & bit) != 0 ? "板卡已启用 · " : "板卡未启用 · ") + text);
            r.details.Add("配套固件按保护开关和阈值共同判断。母线采样超过 200 ms、跟踪时 OUT1 回采超过 100 ms 可触发对应联锁。反馈过期设为 0 时电机采用 200 ms、扭矩采用 300 ms。过载或温度阈值为 0 时对应阈值不触发。");
            protection(BoardProtectionMask.MotorStale,"电机反馈过期 " + p.MotorMaxAgeMs + " ms");
            protection(BoardProtectionMask.TorqueStale,"扭矩反馈过期 " + p.TorqueMaxAgeMs + " ms");
            protection(BoardProtectionMask.BusPower,string.Format("母线 {0}–{1} V，{2} A",p.BusMinMilliV/1000.0,p.BusMaxMilliV/1000.0,p.BusMaxMilliA/1000.0));
            protection(BoardProtectionMask.Overtemp,string.Format("电机 {0} °C，NTC {1} °C",p.MotorTripCentiC/100.0,p.NtcTripCentiC/100.0));
            protection(BoardProtectionMask.DacMismatch,"OUT1 回采偏差 " + p.DacMismatchMilliV + " mV");
            protection(BoardProtectionMask.Overload,"过载 " + p.TripMilliNm/1000.0 + " N·m");
            r.details.Add("通信 · 流式给定刷新板端计时，配套固件失联超时 600 ms。K2 可停止。上位机等待收尾 3 s 后仍未结束会报告未确认。积压达到 8192 条时丢弃原始帧并计数，写盘失败会中止。");
            r.details.Add("ENCOS 编码 · 直接电流或力矩按 0.01 量化，计划范围 −327.684 至 +327.674 A 或 N·m。速度与位置限流按 0.1 A 向下量化，位置上限 409.5 A。MIT 量程由驱动器报告。样品、工装、电源额定值及实际驱动器能力需工程师另行核对。");
            r.details.Add("计时 · 显式全局或组合时长包含准备阶段，剩余不超过 5 ms 不再开始新段。按次数运行不附加总时限。");
            if (p.K2StopPressed) r.errors.Add("板卡报告 K2 停止键按下。请核对现场与按键状态。");
            return r;
        }

        public static LimitReview Inspect(CompiledTrialPlan plan, H723Connection board, BoardV2Params p,SessionEnvelope envelope=null)
        {
            var r = Board(board,p);
            if (plan.HasAutoLoad && p.DacSlewMilliVPerS != 0 && new Version(board.Features.Version) < new Version(2,4,3))
                r.errors.Add("开启 OUT1 斜率限制的自动定载需要 H723 v2.4.3 或更新固件。");
            foreach (var group in plan.Groups)
                foreach (var step in group.Steps)
                    step.Review(r, group.Name, board, p,envelope);
            return r;
        }
    }
}
