using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;

namespace MotorWorkbench
{
    internal sealed class CanFrame
    {
        public readonly int Id;
        public readonly byte[] Data;

        public CanFrame(int id, params byte[] data)
        {
            Id = id;
            Data = data;
        }
    }

    internal static class Encos
    {
        // 位置帧必须带速度字段。电流、扭矩、位置模式不再另加转速上限，这个值是协议能写下的最大转速。
        public const double PositionCommandRpm = 3276.7;

        public static CanFrame Position(int id, float degrees, double rpm, double amps)
        {
            if(float.IsNaN(degrees)||float.IsInfinity(degrees)||double.IsNaN(rpm)||double.IsInfinity(rpm)||rpm<0||rpm>3276.7||double.IsNaN(amps)||double.IsInfinity(amps)||amps<0||amps>409.5)throw new ArgumentException("位置报文参数超出编码范围。");
            uint position = BitConverter.ToUInt32(BitConverter.GetBytes(degrees), 0);
            ulong bits = (1UL << 61) | ((ulong)position << 29)
                | ((ulong)Math.Round(rpm * 10) << 14) | ((ulong)Math.Round(amps * 10) << 2) | 1UL;
            byte[] data = new byte[8];
            for (int i = 7; i >= 0; i--) { data[i] = (byte)bits; bits >>= 8; }
            return new CanFrame(id, data);
        }

        public static CanFrame Velocity(int id, float rpm, double amps, bool type3Feedback = false)
        {
            if(float.IsNaN(rpm)||float.IsInfinity(rpm)||double.IsNaN(amps)||double.IsInfinity(amps)||amps<0||amps>6553.5)throw new ArgumentException("速度报文参数超出编码范围。");
            byte[] value = BitConverter.GetBytes(rpm);
            if (BitConverter.IsLittleEndian) Array.Reverse(value);
            int current = (int)Math.Round(amps * 10);
            return new CanFrame(id, type3Feedback ? (byte)0x43 : (byte)0x41, value[0], value[1], value[2], value[3], (byte)(current >> 8), (byte)current);
        }
        public static CanFrame FindMotor()
        {
            return new CanFrame(0x7ff, 0xff, 0xff, 0, 0x82);
        }

        public static CanFrame ReadValue(int id, byte code)
        {
            return new CanFrame(id, 0xe0, code);
        }

        public static CanFrame Torque(int id, double value)
        {
            return CurrentOrTorque(id, 0x65, value);
        }

        public static CanFrame Current(int id, double value, bool type3Feedback = false)
        {
            return CurrentOrTorque(id, type3Feedback ? (byte)0x63 : (byte)0x61, value);
        }

        private static CanFrame CurrentOrTorque(int id, byte mode, double value)
        {
            short counts = checked((short)Math.Round(value * 100, MidpointRounding.AwayFromZero));
            return new CanFrame(id, mode, (byte)(counts >> 8), (byte)counts);
        }

        public static string FaultName(int fault)
        {
            string[] names = { "无故障", "电机过热", "电机过流", "母线过压", "母线欠压", "编码器错误", "刹车电压过高", "驱动器故障" };
            return fault >= 0 && fault < names.Length ? names[fault] + " (" + fault + ")" : "未知故障 " + fault;
        }

        public static MotorFeedback Feedback(CanFrame reply, EncosMixedPosition mixed = null,
            EncosMixedPosition.Range currentRange = null, int replyType = 1)
        {
            byte[] data = reply.Data;
            if (data.Length != 8 || data[0] >> 5 != replyType) throw new IOException("控制反馈格式不符。");
            if ((data[0] & 31) != 0) throw new IOException(FaultName(data[0] & 31));
            if (replyType == 3)
            {
                byte[] speedBytes = { data[1], data[2], data[3], data[4] };
                if (BitConverter.IsLittleEndian) Array.Reverse(speedBytes);
                float rpm = BitConverter.ToSingle(speedBytes, 0);
                if (float.IsNaN(rpm) || float.IsInfinity(rpm)) throw new InvalidDataException("类型 3 转速反馈无效。");
                return new MotorFeedback
                {
                    ReplyType = 3,
                    Speed = rpm,
                    PhaseCurrent = unchecked((short)((data[5] << 8) | data[6])) / 100.0,
                    MotorTemperature = (data[7] - 50) / 2.0
                };
            }
            if (mixed != null) return mixed.DecodeFeedback(reply);
            int speed = (data[3] << 4) | (data[4] >> 4);
            int position = (data[1] << 8) | data[2];
            return new MotorFeedback
            {
                Position = (position * (SettingsStore.Current.PositionFeedbackRange*2) / 65535 - SettingsStore.Current.PositionFeedbackRange) * 180 / Math.PI,
                Speed = (speed * (SettingsStore.Current.SpeedFeedbackRange*2) / 4095 - SettingsStore.Current.SpeedFeedbackRange) * 60 / (2 * Math.PI),
                PhaseCurrent = currentRange == null ? (double?)null : DecodePhaseCurrent(data, currentRange),
                MotorTemperature = (data[6] - 50) / 2.0,
                DriverTemperature = (data[7] - 50) / 2.0
            };
        }

        public static double ControlSpeed(CanFrame reply) { return Feedback(reply).Speed; }

        internal static double DecodePhaseCurrent(byte[] data, EncosMixedPosition.Range range)
        {
            return range.Decode(((data[4] & 15) << 8) | data[5], 4095);
        }

        public static int MotorId(CanFrame frame)
        {
            byte[] data = frame.Data;
            if (data.Length != 5 || data[0] != 0xff || data[1] != 0xff || data[2] != 1)
                throw new IOException("电机 ID 回复格式不符。");
            int id = (data[3] << 8) | data[4];
            if (id < 1 || id >= 0x7ff)
                throw new IOException("电机 ID 超出范围。");
            return id;
        }

        public static float Value(CanFrame frame)
        {
            byte[] data = frame.Data;
            if (data.Length != 6 || data[0] >> 5 != 5)
                throw new IOException("电机参数回复格式不符。");
            if ((data[0] & 31) != 0)
                throw new IOException("电机报告 " + FaultName(data[0] & 31) + "；查询码 0x"+data[1].ToString("X2")+"；原始数据 "+BitConverter.ToString(data));
            byte[] value = new byte[4];
            Array.Copy(data, 2, value, 0, 4);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(value);
            float result = BitConverter.ToSingle(value, 0);
            if (float.IsNaN(result) || float.IsInfinity(result))
                throw new InvalidDataException("电机返回了无效读数。");
            return result;
        }
    }

    internal static class AdapterPacket
    {
        public static byte Checksum(byte[] bytes, int count)
        {
            int sum = 0;
            for (int i = 0; i < count; i++)
                sum += bytes[i];
            return (byte)(sum & 255);
        }

        public static byte[] Encode(CanFrame frame)
        {
            byte[] bytes = new byte[frame.Data.Length + 5];
            bytes[0] = 0xaa;
            bytes[1] = (byte)(frame.Id >> 8);
            bytes[2] = (byte)frame.Id;
            bytes[3] = (byte)bytes.Length;
            frame.Data.CopyTo(bytes, 4);
            bytes[bytes.Length - 1] = Checksum(bytes, bytes.Length - 1);
            return bytes;
        }
    }

    internal sealed class PacketReader
    {
        private readonly List<byte> buffer = new List<byte>();

        public void Add(byte value)
        {
            buffer.Add(value);
        }

        public bool TryRead(out CanFrame frame, Action<string> log)
        {
            frame = null;
            while (buffer.Count > 0)
            {
                if (buffer[0] != 0xaa)
                {
                    buffer.RemoveAt(0);
                    continue;
                }
                if (buffer.Count < 4)
                    return false;
                int size = buffer[3];
                if (size < 5 || size > 69 || buffer[1] > 7)
                {
                    log("WARN  无效串口报头");
                    buffer.RemoveAt(0);
                    continue;
                }
                if (buffer.Count < size)
                    return false;
                byte[] packet = buffer.GetRange(0, size).ToArray();
                if (AdapterPacket.Checksum(packet, size - 1) != packet[size - 1])
                {
                    log("WARN  校验失败  " + BitConverter.ToString(packet));
                    buffer.RemoveAt(0);
                    continue;
                }
                buffer.RemoveRange(0, size);
                byte[] data = new byte[size - 5];
                Array.Copy(packet, 4, data, 0, data.Length);
                log("RX    " + BitConverter.ToString(packet).Replace('-', ' '));
                frame = new CanFrame((packet[1] << 8) | packet[2], data);
                return true;
            }
            return false;
        }
    }

    internal interface ICanLink
    {
        CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> log, int timeout = 800);
    }

    internal sealed class PositionContinuity
    {
        private double previousAngle;
        private double? previousRequest;
        private string previousReply;

        public double Read(ICanLink link, int id, Action<string> trace, int timeout)
        {
            double requested = Now();
            string raw = null;
            double angle = Encos.Value(link.Query(Encos.ReadValue(id, 1), frame =>
                frame.Id == id && frame.Data.Length == 6 && frame.Data[0] >> 5 == 5 && frame.Data[1] == 1,
                line => { if (line.StartsWith("RX ", StringComparison.Ordinal)) raw = line; trace(line); }, timeout));
            if (previousRequest.HasValue)
            {
                double elapsed = Now() - previousRequest.Value;
                // Use the full command range and allow at least one nominal sample interval.
                double possibleTravel = Encos.PositionCommandRpm * 6 * Math.Max(.05, elapsed) + 2;
                if (Math.Abs(angle - previousAngle) > possibleTravel)
                    throw new IOException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "累计角度跳变：{0:0.###}° → {1:0.###}°，间隔 {2:0.###} s。前一帧 {3}；当前帧 {4}。",
                        previousAngle, angle, elapsed, previousReply, raw));
            }
            previousAngle = angle;
            previousRequest = requested;
            previousReply = raw;
            return angle;
        }

        private static double Now()
        {
            return (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
        }
    }

    internal sealed class Adapter : ICanLink, IDisposable
    {
        private readonly SerialPort port;

        public Adapter(string name)
        {
            port = new SerialPort(name, 115200, Parity.None, 8, StopBits.One);
            port.Handshake = Handshake.None;
            port.ReadTimeout = 10;
            port.WriteTimeout = SettingsStore.Current.WriteTimeout;
            try { port.Open(); }
            catch { port.Dispose(); throw; }
        }

        public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> log, int timeout = 800)
        {
            if(timeout==800)timeout=SettingsStore.Current.ReadTimeout;
            port.DiscardInBuffer();
            byte[] bytes = AdapterPacket.Encode(request);
            port.Write(bytes, 0, bytes.Length);
            log("TX    " + BitConverter.ToString(bytes).Replace('-', ' '));
            var reader = new PacketReader();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeout)
            {
                int remaining = (int)Math.Ceiling(timeout - timer.Elapsed.TotalMilliseconds);
                if (remaining <= 0) break;
                int readTimeout = Math.Min(10, remaining);
                if (port.ReadTimeout != readTimeout) port.ReadTimeout = readTimeout;
                try { reader.Add((byte)port.ReadByte()); }
                catch (TimeoutException) { continue; }
                CanFrame frame;
                while (reader.TryRead(out frame, log))
                    if (matches(frame))
                        return frame;
            }
            throw new TimeoutException("未收到匹配的电机回复。");
        }

        public void Dispose()
        {
            port.Dispose();
        }
    }
    internal sealed class MotorFeedback
    {
        public int ReplyType = 1;
        public double? PhaseCurrent;
        public double? Position;
        public double Speed;
        public double MotorTemperature;
        public double? DriverTemperature;
    }
}
