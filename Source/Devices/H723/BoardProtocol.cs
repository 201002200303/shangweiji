using System;
using System.IO;

namespace MotorWorkbench
{
    internal enum BoardMessage : byte
    {
        Heartbeat = 0x01, GetCaps = 0x02, GetFeatures = 0x03, GetSavedRecipe = 0x04, GetParams = 0x05, GetAngle = 0x06,
        GetPhaseRange = 0x07, SetConfig = 0x10, SetParams = 0x11, ZeroTorque = 0x12,
        StepPlan = 0x20, RuntimeControl = 0x21, CurvePlan = 0x22, SaveRecipe = 0x23, LiveCommand = 0x24, PositionCommand = 0x25,
        TelemetryBatch = 0x80, EventAlarm = 0x81, Caps = 0x82,
        Features = 0x83, CurveTelemetry = 0x84, SavedRecipe = 0x85, Params = 0x86, Angle = 0x87, PositionTelemetry = 0x88,
        StreamSetpoint = 0x26, PhaseRange = 0x89, Ack = 0xF0, Nack = 0xF1
    }

    internal enum BoardAction : byte { Start = 1, Stop = 2, EmergencyStop = 3, ClearFault = 4 }
    internal enum BoardStage : byte
    {
        Idle, SpinUp, Stabilizing, Loading, Holding, Unloading, Stopping, Complete, FaultLatched,
        DebugOpen, LiveTrack
    }
    internal enum BoardLiveMode : byte { Idle = 0, Debug = 1, Torque = 2, Unload = 3 }
    [Flags]
    internal enum BoardProtectionMask : ushort
    {
        None = 0,
        MotorStale = 1,
        TorqueStale = 2,
        BusPower = 4,
        Overtemp = 8,
        DacMismatch = 16,
        Overload = 32
    }
    internal enum BoardFault : byte
    {
        None, HeartbeatLost, TorqueStale, MotorStale, Overload, Power, Overtemperature,
        DacMismatch, AcquireTimeout, UnloadTimeout, StopTimeout, EmergencyStop
    }
    internal enum BoardStatus : byte
    {
        Ok, InvalidPayload, WrongBoot, SequenceRejected, WrongState, UnsafeConfig, UnsafePlan, InterlockActive, WrongReference,
        StorageUnavailable, StorageFull
    }

    internal sealed class BoardFrame
    {
        public readonly ushort Sequence;
        public readonly BoardMessage Message;
        public readonly byte[] Payload;

        public BoardFrame(ushort sequence, BoardMessage message, byte[] payload)
        {
            if (payload == null || payload.Length > BoardProtocol.MaxPayload) throw new ArgumentException("Invalid board payload length.");
            Sequence = sequence;
            Message = message;
            Payload = payload;
        }
    }

    internal static class BoardProtocol
    {
        public const int MaxPayload = 240;
        public const int FrameOverhead = 9;
        public const byte Version = 1;
        public const int HeartbeatMs = 200, HeartbeatTimeoutMs = 600, ControlPeriodMs = 5, FrameGapMs = 30;

        public static bool IsNewer(ushort next, ushort previous)
        {
            ushort delta = unchecked((ushort)(next - previous));
            return delta > 0 && delta < 32768;
        }

        public static ushort Crc(byte[] data, int offset, int length)
        {
            int crc = 0xffff;
            for (int i = offset; i < offset + length; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xa001 : crc >> 1;
            }
            return (ushort)crc;
        }

        public static byte[] Encode(BoardFrame frame)
        {
            byte[] bytes = new byte[FrameOverhead + frame.Payload.Length];
            bytes[0] = 0xaa;
            bytes[1] = 0x55;
            bytes[2] = Version;
            bytes[3] = (byte)frame.Sequence;
            bytes[4] = (byte)(frame.Sequence >> 8);
            bytes[5] = (byte)frame.Message;
            bytes[6] = (byte)frame.Payload.Length;
            Buffer.BlockCopy(frame.Payload, 0, bytes, 7, frame.Payload.Length);
            ushort crc = Crc(bytes, 2, bytes.Length - 4);
            bytes[bytes.Length - 2] = (byte)crc;
            bytes[bytes.Length - 1] = (byte)(crc >> 8);
            return bytes;
        }

        internal static byte[] Payload(Action<BinaryWriter> write)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                write(writer);
                return stream.ToArray();
            }
        }

        internal static T Read<T>(BoardFrame frame, BoardMessage message, int length, Func<BinaryReader, T> read)
        {
            if (frame.Message != message || frame.Payload.Length != length) throw new InvalidDataException("Invalid board message or length.");
            using (var reader = new BinaryReader(new MemoryStream(frame.Payload, false))) return read(reader);
        }
    }

    internal sealed class BoardFrameReader
    {
        private readonly byte[] bytes = new byte[BoardProtocol.MaxPayload + BoardProtocol.FrameOverhead];
        private int count;

        public void Reset() { count = 0; }

        private void Consume(int length)
        {
            count -= length;
            if (count > 0) Buffer.BlockCopy(bytes, length, bytes, 0, count);
        }

        public void Feed(byte[] source, int offset, int length, Action<BoardFrame> emit)
        {
            if (source == null || offset < 0 || length < 0 || offset > source.Length - length)
                throw new ArgumentOutOfRangeException("length");
            for (int i = offset; i < offset + length; i++)
            {
                bytes[count++] = source[i];
                while (count != 0)
                {
                    if (bytes[0] != 0xaa || count >= 2 && bytes[1] != 0x55 ||
                        count >= 3 && bytes[2] != BoardProtocol.Version)
                    {
                        Consume(1);
                        continue;
                    }
                    if (count < 7) break;
                    int payloadLength = bytes[6];
                    if (payloadLength > BoardProtocol.MaxPayload)
                    {
                        Consume(1);
                        continue;
                    }
                    int size = payloadLength + BoardProtocol.FrameOverhead;
                    if (count < size) break;
                    ushort crc = BoardProtocol.Crc(bytes, 2, size - 4);
                    if (crc != (bytes[size - 2] | bytes[size - 1] << 8))
                    {
                        Consume(1);
                        continue;
                    }
                    byte[] payload = new byte[payloadLength];
                    Buffer.BlockCopy(bytes, 7, payload, 0, payloadLength);
                    var frame = new BoardFrame((ushort)(bytes[3] | bytes[4] << 8), (BoardMessage)bytes[5], payload);
                    Consume(size);
                    emit(frame);
                }
            }
        }
    }
}
