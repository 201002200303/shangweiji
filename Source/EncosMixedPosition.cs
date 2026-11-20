using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    // ENCOS §9.1.1 and §10.5. Read the selected driver's ranges before encoding motion.
    internal sealed class EncosMixedPosition
    {
        private const double DegreesPerRadian = 180 / Math.PI;
        private readonly Range kp, kd, position, speed, torque, current;

        private EncosMixedPosition(Range kp, Range kd, Range position, Range speed, Range torque, Range current)
        {
            this.kp = kp; this.kd = kd; this.position = position;
            this.speed = speed; this.torque = torque; this.current = current;
        }

        public static EncosMixedPosition Read(ICanLink link, int id, Action<string> trace, int timeout, CancellationToken token)
        {
            return new EncosMixedPosition(
                ReadRange(link, id, 23, false, 1, trace, timeout, token),
                ReadRange(link, id, 24, false, 1, trace, timeout, token),
                ReadRange(link, id, 25, true, 100, trace, timeout, token),
                ReadRange(link, id, 26, true, 100, trace, timeout, token),
                ReadRange(link, id, 27, true, 10, trace, timeout, token),
                ReadCurrentRange(link, id, trace, timeout, token));
        }

        internal static Range ReadCurrentRange(ICanLink link, int id, Action<string> trace, int timeout, CancellationToken token)
        {
            return ReadRange(link, id, 28, true, 10, trace, timeout, token);
        }

        internal Range CurrentRange { get { return current; } }

        private static Range ReadRange(ICanLink link, int id, byte code, bool signed, double scale,
            Action<string> trace, int timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CanFrame reply;
            try
            {
                reply = link.Query(Encos.ReadValue(id, code), frame => frame.Id == id &&
                    frame.Data.Length >= 2 && frame.Data[0] >> 5 == 5 && frame.Data[1] == code, trace, timeout);
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException("驱动器量程查询超时，查询码 0x" + code.ToString("X2") + "。", error);
            }
            byte[] data = reply.Data;
            if ((data[0] & 31) != 0) throw new IOException(Encos.FaultName(data[0] & 31));
            if (data.Length != 6) throw new InvalidDataException("驱动器量程回包长度无效。");
            int a = (data[2] << 8) | data[3], b = (data[4] << 8) | data[5];
            if (signed) { a = unchecked((short)a); b = unchecked((short)b); }
            if (a >= b) throw new InvalidDataException("驱动器量程无效，查询码 0x" + code.ToString("X2") + "。");
            return new Range(a / scale, b / scale);
        }

        public void ValidateParameters(Segment step)
        {
            kp.Check(step.MixedKp, "KP", "", 1);
            kd.Check(step.MixedKd, "KD", "", 1);
            torque.Check(step.MixedTorque, "前馈扭矩", " N·m", 1);
        }

        public void ValidatePosition(double degrees, string label)
        {
            position.Check(degrees / DegreesPerRadian, label, "°", DegreesPerRadian);
        }

        public void ValidateTravel(Segment step, double origin, int cycle)
        {
            double low, high;
            if (step.IsPositionPair)
            {
                double net = step.Offset + step.Amplitude;
                double remaining = (step.PositionCycles - cycle) * net;
                low = Math.Min(0, Math.Min(step.Offset, net)) + Math.Min(0, remaining);
                high = Math.Max(0, Math.Max(step.Offset, net)) + Math.Max(0, remaining);
            }
            else step.GetRange(out low, out high);
            ValidatePosition(origin + low, step.Name + " 的累计目标");
            ValidatePosition(origin + high, step.Name + " 的累计目标");
        }

        public void ValidateTrajectorySpeed(Segment step)
        {
            if (TrialMotion.LegDuration(step, 0) <= 0) return;
            double factor = step.MotionCurve == "平滑正弦" ? Math.PI / 2 : 1;
            var slopes = new[] { step.Offset / step.FirstLegSeconds, step.Amplitude / (step.Duration - step.FirstLegSeconds) };
            for (int i = 0; i < slopes.Length; i++)
            {
                speed.Check(slopes[i] * factor / DegreesPerRadian, step.Name + (i == 0 ? " 的首段峰值转速" : " 的次段峰值转速"),
                    " rpm", DegreesPerRadian / 6);
            }
            ValidateVelocity(0);
        }

        private void ValidateVelocity(double degreesPerSecond)
        {
            speed.Check(degreesPerSecond / DegreesPerRadian, "轨迹目标转速", " rpm", DegreesPerRadian / 6);
        }

        public CanFrame Command(int id, Segment step, double degrees, double degreesPerSecond,
            out double encodedDegrees, out double encodedRpm)
        {
            ValidatePosition(degrees, "累计目标");
            ValidateVelocity(degreesPerSecond);
            ulong p = position.Encode(degrees / DegreesPerRadian, 65535);
            ulong v = speed.Encode(degreesPerSecond / DegreesPerRadian, 4095);
            // The vendor example encodes using truncation, including the midpoint of signed ranges.
            ulong bits = (kp.Encode(step.MixedKp, 4095) << 49) | (kd.Encode(step.MixedKd, 511) << 40) |
                (p << 24) | (v << 12) | torque.Encode(step.MixedTorque, 4095);
            byte[] data = new byte[8];
            for (int i = 7; i >= 0; i--) { data[i] = (byte)bits; bits >>= 8; }
            encodedDegrees = position.Decode((int)p, 65535) * DegreesPerRadian;
            encodedRpm = speed.Decode((int)v, 4095) * DegreesPerRadian / 6;
            return new CanFrame(id, data);
        }

        public MotorFeedback DecodeFeedback(CanFrame reply)
        {
            byte[] data = reply.Data;
            return new MotorFeedback
            {
                Position = position.Decode((data[1] << 8) | data[2], 65535) * DegreesPerRadian,
                Speed = speed.Decode((data[3] << 4) | (data[4] >> 4), 4095) * DegreesPerRadian / 6,
                PhaseCurrent = Encos.DecodePhaseCurrent(data, current),
                MotorTemperature = (data[6] - 50) / 2.0,
                DriverTemperature = (data[7] - 50) / 2.0
            };
        }

        internal sealed class Range
        {
            private readonly double low, high;

            public Range(double low, double high) { this.low = low; this.high = high; }

            public void Check(double value, string label, string unit, double scale)
            {
                if (!TrialDocument.Finite(value) || value < low - 1e-10 || value > high + 1e-10)
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        "{0} {1:0.###}{2} 超出力位混控量程 [{3:0.###}, {4:0.###}]{2}。",
                        label, value * scale, unit, low * scale, high * scale));
            }

            public ulong Encode(double value, int counts)
            {
                return (ulong)(Math.Max(0, Math.Min(1, (value - low) / (high - low))) * counts);
            }

            public double Decode(int value, int counts) { return low + (high - low) * value / counts; }
        }
    }
}
