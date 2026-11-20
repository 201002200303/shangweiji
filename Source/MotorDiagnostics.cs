using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class DiagnosticItem
    {
        public readonly byte Code;
        public readonly string Name;
        public DiagnosticItem(byte code, string name) { Code = code; Name = name; }
    }

    internal static class MotorDiagnostics
    {
        public static readonly DiagnosticItem[] Items =
        {
            new DiagnosticItem(1, "输出轴位置"), new DiagnosticItem(2, "转速"),
            new DiagnosticItem(3, "相电流"), new DiagnosticItem(4, "功率"),
            new DiagnosticItem(5, "加速度"), new DiagnosticItem(22, "扭矩常数 Kt"),
            new DiagnosticItem(23, "混控 KP 范围"), new DiagnosticItem(24, "混控 KD 范围"),
            new DiagnosticItem(25, "混控位置范围"), new DiagnosticItem(26, "混控速度范围"),
            new DiagnosticItem(27, "混控扭矩范围"), new DiagnosticItem(28, "混控电流范围"),
            new DiagnosticItem(29, "MCU UUID"), new DiagnosticItem(30, "硬件 / 软件版本"),
            new DiagnosticItem(31, "CAN 超时"), new DiagnosticItem(32, "电流环 KP / KI"),
            new DiagnosticItem(33, "速度环 KP / KI"), new DiagnosticItem(34, "位置环 KP / KD"),
            new DiagnosticItem(35, "Kt 校准状态"), new DiagnosticItem(37, "抱闸状态"),
            new DiagnosticItem(38, "零位偏置"), new DiagnosticItem(39, "编码器角度")
        };

        public static string Read(ICanLink link, int id, byte code, Action<string> log)
        {
            var parts = new Dictionary<byte, byte[]>();
            int timeout = SettingsStore.Current.ReadTimeout;
            CanFrame reply;
            try
            {
                reply = link.Query(Encos.ReadValue(id, code), frame =>
                {
                    byte[] data = frame.Data;
                    if (frame.Id != id || data.Length < 2 || data[0] >> 5 != 5 || data[1] != code) return false;
                    if (code != 29 || (data[0] & 31) != 0) return true;
                    if (data.Length != 7 || data[2] < 1 || data[2] > 3) return false;
                    parts[data[2]] = data.Skip(3).ToArray();
                    return parts.Count == 3;
                }, log, timeout);
            }
            catch (TimeoutException error)
            {
                string message = string.Format(CultureInfo.InvariantCulture,
                    "节点 {0} 查询 0x{1:X2}：{2} ms 内未收到完整匹配回包。", id, code, timeout);
                if (code == 29)
                {
                    var missing = Enumerable.Range(1, 3).Where(n => !parts.ContainsKey((byte)n));
                    message += " UUID 已收 " + parts.Count + "/3，缺少分片 " + string.Join("、", missing) + "。";
                }
                throw new TimeoutException(message, error);
            }
            if ((reply.Data[0] & 31) != 0) throw new IOException(Encos.FaultName(reply.Data[0] & 31));
            if (code == 29) return string.Concat(Enumerable.Range(1, 3).Select(n => BitConverter.ToString(parts[(byte)n]).Replace("-", "")));
            return Format(reply);
        }

        public static string Format(CanFrame frame)
        {
            byte[] data = frame.Data;
            if (data.Length < 2 || data[0] >> 5 != 5) throw new IOException("参数回复格式不符。");
            if ((data[0] & 31) != 0) throw new IOException(Encos.FaultName(data[0] & 31));
            byte code = data[1];
            if (code >= 1 && code <= 4)
            {
                string[] units = { "", "°", "rpm", "A", "W" };
                return Number(Encos.Value(frame)) + " " + units[code];
            }
            int length;
            switch (code)
            {
                case 5: case 22: case 31: case 38: length = 4; break;
                case 23: case 24: case 25: case 26: case 27: case 28: case 32: case 33: case 34: length = 6; break;
                case 30: length = 8; break;
                case 35: case 37: length = 3; break;
                case 39: length = 7; break;
                default: throw new IOException("未实现的参数代码 " + code);
            }
            if (data.Length != length) throw new IOException("参数 " + code + " 的回复长度应为 " + length + "，实际为 " + data.Length + "。");
            switch (code)
            {
                case 5: return U16(data, 2).ToString(CultureInfo.InvariantCulture);
                case 22: return Number(U16(data, 2) / 100.0) + " N·m/A";
                case 23: case 24: return U16(data, 2) + " … " + U16(data, 4);
                case 25: return Pair(data, 100, "rad");
                case 26: return Pair(data, 100, "rad/s");
                case 27: return Pair(data, 10, "N·m");
                case 28: return Pair(data, 10, "A");
                case 30:
                    return "硬件 " + string.Join(".", data.Skip(2).Take(3)) + " / 软件 " + string.Join(".", data.Skip(5).Take(3));
                case 31: return U16(data, 2) + " ms";
                case 32: return "KP " + Number(U16(data, 2) / 10000.0) + " / KI " + Number(U16(data, 4) / 10.0);
                case 33: case 34: return "KP " + Number(U16(data, 2) / 100000.0) + " / " + (code == 33 ? "KI " : "KD ") + Number(U16(data, 4) / 100000.0);
                case 35:
                    return data[2] == 1 ? "关闭" : data[2] == 2 ? "单表补偿" : data[2] == 3 ? "双表补偿" : "未知状态 " + data[2];
                case 37: return data[2] == 0 ? "抱闸吸合" : data[2] == 1 ? "抱闸释放" : "未知状态 " + data[2];
                case 38: return Number(I16(data, 2) / 100.0) + "°";
                case 39: return "校准状态 " + data[2] + " / 原始 " + Number(I16(data, 3) / 100.0) + "° / 校准 " + Number(I16(data, 5) / 100.0) + "°";
                default: throw new IOException("无法解析参数。");
            }
        }

        private static int U16(byte[] data, int offset) { return (data[offset] << 8) | data[offset + 1]; }
        private static int I16(byte[] data, int offset) { return unchecked((short)U16(data, offset)); }
        private static string Pair(byte[] data, double scale, string unit)
        {
            return Number(I16(data, 2) / scale) + " … " + Number(I16(data, 4) / scale) + " " + unit;
        }
        private static string Number(double value) { return value.ToString("0.######", CultureInfo.InvariantCulture); }
    }

}
