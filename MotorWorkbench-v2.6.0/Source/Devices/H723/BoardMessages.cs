using System;
using System.IO;

namespace MotorWorkbench
{
    // Integer engineering units on the wire avoid float and struct layout differences between the hosts.
    internal struct BoardConfig
    {
        public const int Size = 21;
        public uint BootId, SensorRangeMilliNm, CoupledMaxMilliNm, TripMilliNm;
        public ushort MotorMaxAgeMs, TorqueMaxAgeMs;
        public byte HoldTrigger;

        public bool IsSafe
        {
            get
            {
                return BootId != 0 && CoupledMaxMilliNm > 0 && CoupledMaxMilliNm < TripMilliNm &&
                    TripMilliNm <= SensorRangeMilliNm && SensorRangeMilliNm <= int.MaxValue &&
                    MotorMaxAgeMs > 0 && MotorMaxAgeMs < ushort.MaxValue &&
                    TorqueMaxAgeMs > 0 && TorqueMaxAgeMs < ushort.MaxValue && HoldTrigger == 1;
            }
        }

        private void Write(BinaryWriter w)
        {
            w.Write(BootId); w.Write(SensorRangeMilliNm); w.Write(CoupledMaxMilliNm); w.Write(TripMilliNm);
            w.Write(MotorMaxAgeMs); w.Write(TorqueMaxAgeMs); w.Write(HoldTrigger);
        }

        public BoardFrame Encode(ushort seq) { return new BoardFrame(seq, BoardMessage.SetConfig, BoardProtocol.Payload(Write)); }
        public static BoardConfig Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.SetConfig, Size, r => new BoardConfig {
                BootId = r.ReadUInt32(), SensorRangeMilliNm = r.ReadUInt32(), CoupledMaxMilliNm = r.ReadUInt32(),
                TripMilliNm = r.ReadUInt32(), MotorMaxAgeMs = r.ReadUInt16(), TorqueMaxAgeMs = r.ReadUInt16(),
                HoldTrigger = r.ReadByte()
            });
        }
    }

    internal struct BoardStepPlan
    {
        public const int Size = 56;
        public uint BootId, PlanId;
        public int SpeedMilliRpm;
        public uint CurrentLimitMilliA, TorqueMilliNm, RampMilliNmPerSecond, SpeedToleranceMilliRpm, TorqueToleranceMilliNm;
        public uint StableMs, HoldMs, AcquireTimeoutMs, UnloadToleranceMilliNm, UnloadTimeoutMs, StopTimeoutMs;

        public bool IsSafe(BoardConfig config)
        {
            return PlanId != 0 && SpeedMilliRpm != 0 && CurrentLimitMilliA >= 100 && CurrentLimitMilliA <= 6553500 &&
                TorqueMilliNm <= config.CoupledMaxMilliNm && (TorqueMilliNm == 0 || RampMilliNmPerSecond > 0) &&
                SpeedToleranceMilliRpm > 0 && SpeedToleranceMilliRpm < Math.Abs((long)SpeedMilliRpm) &&
                TorqueToleranceMilliNm > 0 && (TorqueMilliNm == 0 || TorqueToleranceMilliNm < TorqueMilliNm) &&
                UnloadToleranceMilliNm > 0 && UnloadToleranceMilliNm <= TorqueToleranceMilliNm &&
                StableMs > 0 && HoldMs > 0 && AcquireTimeoutMs > StableMs && UnloadTimeoutMs > 0 && StopTimeoutMs > 0;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(BootId); w.Write(PlanId); w.Write(SpeedMilliRpm); w.Write(CurrentLimitMilliA);
            w.Write(TorqueMilliNm); w.Write(RampMilliNmPerSecond); w.Write(SpeedToleranceMilliRpm);
            w.Write(TorqueToleranceMilliNm); w.Write(StableMs); w.Write(HoldMs); w.Write(AcquireTimeoutMs);
            w.Write(UnloadToleranceMilliNm); w.Write(UnloadTimeoutMs); w.Write(StopTimeoutMs);
        }

        public BoardFrame Encode(ushort seq) { return new BoardFrame(seq, BoardMessage.StepPlan, BoardProtocol.Payload(Write)); }
        public static BoardStepPlan Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.StepPlan, Size, r => new BoardStepPlan {
                BootId = r.ReadUInt32(), PlanId = r.ReadUInt32(), SpeedMilliRpm = r.ReadInt32(),
                CurrentLimitMilliA = r.ReadUInt32(), TorqueMilliNm = r.ReadUInt32(), RampMilliNmPerSecond = r.ReadUInt32(),
                SpeedToleranceMilliRpm = r.ReadUInt32(), TorqueToleranceMilliNm = r.ReadUInt32(), StableMs = r.ReadUInt32(),
                HoldMs = r.ReadUInt32(), AcquireTimeoutMs = r.ReadUInt32(), UnloadToleranceMilliNm = r.ReadUInt32(),
                UnloadTimeoutMs = r.ReadUInt32(), StopTimeoutMs = r.ReadUInt32()
            });
        }
    }

    internal struct BoardControl
    {
        public uint BootId, Reference;
        public BoardAction Action;
        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, BoardMessage.RuntimeControl, BoardProtocol.Payload(w => {
                w.Write(value.BootId); w.Write((byte)value.Action); w.Write(value.Reference);
            }));
        }

        public static BoardControl Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.RuntimeControl, 9, r => new BoardControl {
                BootId = r.ReadUInt32(), Action = (BoardAction)r.ReadByte(), Reference = r.ReadUInt32()
            });
        }
    }

    internal struct BoardReply
    {
        public uint BootId, RunId;
        public BoardMessage Request;
        public BoardStatus Status;
        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, Status == BoardStatus.Ok ? BoardMessage.Ack : BoardMessage.Nack,
                BoardProtocol.Payload(w => { w.Write(value.BootId); w.Write((byte)value.Request); w.Write((byte)value.Status); w.Write(value.RunId); }));
        }

        public static BoardReply Decode(BoardFrame frame)
        {
            if (frame.Message != BoardMessage.Ack && frame.Message != BoardMessage.Nack) throw new InvalidDataException("Invalid reply ID.");
            var reply = BoardProtocol.Read(frame, frame.Message, 10, r => new BoardReply {
                BootId = r.ReadUInt32(), Request = (BoardMessage)r.ReadByte(), Status = (BoardStatus)r.ReadByte(), RunId = r.ReadUInt32()
            });
            if ((reply.Status == BoardStatus.Ok) != (frame.Message == BoardMessage.Ack)) throw new InvalidDataException("Invalid reply status.");
            return reply;
        }
    }

    internal struct BoardCaps
    {
        public uint BootId, RunId;
        public BoardStage Stage;
        public BoardFault Fault;
        public bool HasControlSequence;
        public ushort LastControlSequence;
        public ushort ModeMask, PeriodMs;

        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, BoardMessage.Caps, BoardProtocol.Payload(w => {
                w.Write(value.BootId); w.Write(value.RunId); w.Write((byte)value.Stage); w.Write((byte)value.Fault);
                w.Write(value.HasControlSequence ? (byte)1 : (byte)0); w.Write(value.LastControlSequence);
                if (value.PeriodMs > 0) { w.Write(value.ModeMask); w.Write(value.PeriodMs); }
            }));
        }
        public static BoardCaps Decode(BoardFrame frame)
        {
            bool extended = frame.Payload.Length == 17;
            return BoardProtocol.Read(frame, BoardMessage.Caps, extended ? 17 : 13, r => new BoardCaps {
                BootId = r.ReadUInt32(), RunId = r.ReadUInt32(), Stage = (BoardStage)r.ReadByte(), Fault = (BoardFault)r.ReadByte(),
                HasControlSequence = r.ReadByte() != 0, LastControlSequence = r.ReadUInt16(),
                ModeMask = extended ? r.ReadUInt16() : (ushort)0, PeriodMs = extended ? r.ReadUInt16() : (ushort)0
            });
        }

        public static BoardFrame Request(ushort seq, bool extended = false)
        {
            return new BoardFrame(seq, BoardMessage.GetCaps, extended ? new byte[] { 1 } : new byte[0]);
        }
    }

    internal struct BoardHeartbeat
    {
        public uint BootId, RunId;
        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, BoardMessage.Heartbeat, BoardProtocol.Payload(w => { w.Write(value.BootId); w.Write(value.RunId); }));
        }

        public static BoardHeartbeat Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.Heartbeat, 8, r => new BoardHeartbeat { BootId = r.ReadUInt32(), RunId = r.ReadUInt32() });
        }
    }

    internal struct BoardSample
    {
        public const int Size = 44;
        public const ushort UnknownAge = ushort.MaxValue;
        public uint TickMs;
        public BoardStage Stage;
        public BoardFault Fault;
        public ushort MotorAgeMs, TorqueAgeMs, DacAgeMs, PowerAgeMs, NtcAgeMs;
        public int SpeedMilliRpm, TorqueMilliNm, MotorCurrentMilliA;
        public ushort DacCommandMilliV, DacMeasuredMilliV;
        public uint BusMilliV;
        public int BusCurrentMilliA;
        public short MotorCentiC, NtcCentiC;
        public byte CurveIndex;
        public uint CurveMs, TargetMilliNm;
        public ushort AngleAgeMs;
        public int AngleMilliDegrees;
        public bool HasDriveTemp, LowSlip;
        public short DriveCentiC;

        public void Write(BinaryWriter w)
        {
            w.Write(TickMs); w.Write((byte)Stage); w.Write((byte)Fault);
            w.Write(MotorAgeMs); w.Write(TorqueAgeMs); w.Write(DacAgeMs); w.Write(PowerAgeMs); w.Write(NtcAgeMs);
            w.Write(SpeedMilliRpm); w.Write(TorqueMilliNm); w.Write(MotorCurrentMilliA);
            w.Write(DacCommandMilliV); w.Write(DacMeasuredMilliV); w.Write(BusMilliV); w.Write(BusCurrentMilliA);
            w.Write(MotorCentiC); w.Write(NtcCentiC);
        }

        public static BoardSample Read(BinaryReader r)
        {
            return new BoardSample {
                TickMs = r.ReadUInt32(), Stage = (BoardStage)r.ReadByte(), Fault = (BoardFault)r.ReadByte(),
                MotorAgeMs = r.ReadUInt16(), TorqueAgeMs = r.ReadUInt16(), DacAgeMs = r.ReadUInt16(),
                PowerAgeMs = r.ReadUInt16(), NtcAgeMs = r.ReadUInt16(), SpeedMilliRpm = r.ReadInt32(),
                TorqueMilliNm = r.ReadInt32(), MotorCurrentMilliA = r.ReadInt32(), DacCommandMilliV = r.ReadUInt16(),
                DacMeasuredMilliV = r.ReadUInt16(), BusMilliV = r.ReadUInt32(), BusCurrentMilliA = r.ReadInt32(),
                MotorCentiC = r.ReadInt16(), NtcCentiC = r.ReadInt16(), AngleAgeMs = UnknownAge
            };
        }
    }

    internal sealed class BoardTelemetry
    {
        public const int MaxSamples = 5;
        public uint BootId, RunId;
        public BoardSample[] Samples;
        public bool IsCurve, IsPosition, HasBrakeStatus;

        public BoardFrame Encode(ushort seq, bool alarm = false)
        {
            if (Samples == null || Samples.Length < 1 || Samples.Length > (alarm || IsPosition ? 1 : MaxSamples))
                throw new ArgumentException("Invalid telemetry sample count.");
            BoardMessage message = alarm ? BoardMessage.EventAlarm :
                IsPosition ? BoardMessage.PositionTelemetry : BoardMessage.TelemetryBatch;
            return new BoardFrame(seq, message, BoardProtocol.Payload(w => {
                w.Write(BootId); w.Write(RunId); w.Write((byte)Samples.Length);
                foreach (var sample in Samples) sample.Write(w);
                if (message == BoardMessage.PositionTelemetry)
                {
                    w.Write(Samples[0].AngleAgeMs);
                    w.Write(Samples[0].AngleMilliDegrees);
                    if (Samples[0].HasDriveTemp) w.Write(Samples[0].DriveCentiC);
                    if (HasBrakeStatus) w.Write((byte)(Samples[0].LowSlip?1:0));
                }
            }));
        }

        public static BoardTelemetry Decode(BoardFrame frame)
        {
            bool curve = frame.Message == BoardMessage.CurveTelemetry;
            bool position = frame.Message == BoardMessage.PositionTelemetry;
            if ((!curve && !position && frame.Message != BoardMessage.TelemetryBatch && frame.Message != BoardMessage.EventAlarm) ||
                frame.Payload.Length < 9)
                throw new InvalidDataException("Invalid telemetry message.");
            int count = frame.Payload[8];
            int maximum = frame.Message == BoardMessage.EventAlarm || position ? 1 : curve ? 4 : MaxSamples;
            if (count < 1 || count > maximum)
                throw new InvalidDataException("Invalid telemetry sample count.");
            int extension = frame.Payload.Length - 9 - BoardSample.Size;
            bool status = position && (extension == 7 || extension == 9);
            bool driveTemp = position && (extension == 8 || extension == 9);
            int sampleSize = BoardSample.Size + (curve ? 9 : position ? (driveTemp ? 8 : 6) + (status ? 1 : 0) : 0);
            return BoardProtocol.Read(frame, frame.Message, 9 + count * sampleSize, r => {
                var batch = new BoardTelemetry
                {
                    BootId = r.ReadUInt32(), RunId = r.ReadUInt32(), Samples = new BoardSample[count],
                    IsCurve = curve, IsPosition = position, HasBrakeStatus = status
                };
                r.ReadByte();
                for (int i = 0; i < count; i++)
                {
                    var sample = BoardSample.Read(r);
                    if (curve)
                    {
                        sample.CurveIndex = r.ReadByte();
                        sample.CurveMs = r.ReadUInt32();
                        sample.TargetMilliNm = r.ReadUInt32();
                        if (sample.CurveIndex != byte.MaxValue && (sample.CurveIndex >= 20 ||
                            (sample.Stage != BoardStage.Holding && sample.Stage != BoardStage.LiveTrack)))
                            throw new InvalidDataException("Invalid curve telemetry segment.");
                    }
                    if (position)
                    {
                        sample.AngleAgeMs = r.ReadUInt16();
                        sample.AngleMilliDegrees = r.ReadInt32();
                        sample.HasDriveTemp = driveTemp;
                        if (driveTemp) sample.DriveCentiC = r.ReadInt16();
                        if (status) sample.LowSlip = (r.ReadByte() & 1) != 0;
                    }
                    batch.Samples[i] = sample;
                }
                return batch;
            });
        }
    }

    internal struct BoardFeatures
    {
        public const uint DriveTempCapability = 64;
        public const byte ExtendedRequest = 1, DriveTempRequest = 2, BrakeStatusRequest = 3;
        public bool SupportsBrakeStatus { get { return (Capabilities & 128) != 0; } }
        public uint BootId, Capabilities;
        public byte BoardType, Flags, Major, Minor, Patch;
        public ushort ModeMask, PeriodMs;
        public bool SupportsDriveTemp { get { return (Capabilities & DriveTempCapability) != 0; } }
        public bool SupportsCurve { get { return (Capabilities & 1) != 0; } }
        public bool SupportsOfflineRecipe { get { return (Capabilities & 2) != 0; } }
        public bool SupportsLiveStream { get { return (Capabilities & 4) != 0; } }
        public bool SupportsPosition { get { return (Capabilities & 8) != 0; } }
        public bool Authorized { get { return (Flags & 1) != 0 || SupportsLiveStream; } }
        public bool Configured { get { return (Flags & 2) != 0; } }
        public bool IsV1 { get { return BoardType == 1; } }
        public string Version { get { return Major + "." + Minor + "." + Patch; } }

        public static BoardFeatures Decode(BoardFrame frame)
        {
            bool extended = frame.Payload.Length == 17;
            return BoardProtocol.Read(frame, BoardMessage.Features, extended ? 17 : 13, r => new BoardFeatures {
                BootId = r.ReadUInt32(), Capabilities = r.ReadUInt32(), BoardType = r.ReadByte(), Flags = r.ReadByte(),
                Major = r.ReadByte(), Minor = r.ReadByte(), Patch = r.ReadByte(),
                ModeMask = extended ? r.ReadUInt16() : (ushort)0, PeriodMs = extended ? r.ReadUInt16() : (ushort)0
            });
        }
    }

    internal struct FeedforwardPoint
    {
        public uint TorqueMilliNm;
        public ushort MilliV;

        public FeedforwardPoint(uint torqueMilliNm, ushort milliV)
        {
            TorqueMilliNm = torqueMilliNm;
            MilliV = milliV;
        }
    }

    internal sealed class BoardV2Params
    {
        public const int Size = 148;
        public const int MaxFeedforwardPoints = 11;

        public uint BootId;
        public byte Flags;
        public byte DynAddress = 1;
        public byte DynDecimals = 1;
        public sbyte DynSign = 1;
        public byte DynStopBits = 2;
        public byte CanReplyType = 3;
        public ushort CanId = 1;
        public uint DynBaud = 19200;
        public ushort DynPollMs = 25;
        public int DynZeroMilliNm = 0;
        public ushort Type1SpeedRangeMradS = 18000;
        public ushort Type1PhaseRangeMilliA = 30000;
        public uint MotorLimitMilliA = 15000;
        public ushort DacRangeMilliV = 10000;
        public ushort DacLimitMilliV = 0;
        public uint DacSlewMilliVPerS = 50000;
        public ushort DacBiasMilliV = 0;
        public uint KpX100 = 1500;
        public uint KiX100 = 4000;
        public uint KdX100 = 50;
        public BoardProtectionMask ProtectMask = BoardProtectionMask.None;
        public uint TripMilliNm = 0;
        public short MotorTripCentiC = 0;
        public short NtcTripCentiC = 0;
        public uint BusMinMilliV = 0;
        public uint BusMaxMilliV = 0;
        public uint BusMaxMilliA = 0;
        public ushort MotorMaxAgeMs = 200;
        public ushort TorqueMaxAgeMs = 300;
        public ushort DacMismatchMilliV = 1500;
        public FeedforwardPoint[] Feedforward = new FeedforwardPoint[0];

        public bool LoadedFromFlash { get { return (Flags & 1) != 0; } }
        public bool K2StopPressed { get { return (Flags & 2) != 0; } }

        public void Validate()
        {
            if (DynAddress == 0 || DynAddress > 247 || DynDecimals > 6 || (DynSign != -1 && DynSign != 1) ||
                (DynStopBits != 1 && DynStopBits != 2) || (CanReplyType != 1 && CanReplyType != 3) ||
                CanId == 0 || CanId >= 0x7ff || DynBaud < 9600 || DynBaud > 115200 ||
                DynPollMs < 10 || DynPollMs > 500 || MotorLimitMilliA > 6553500 ||
                (DacRangeMilliV != 5000 && DacRangeMilliV != 10000) || DacLimitMilliV > DacRangeMilliV ||
                DacBiasMilliV > DacRangeMilliV)
                throw new ArgumentException("DYN-200、CAN 或 OUT1 参数超出协议范围。");
            if (Feedforward == null || Feedforward.Length > MaxFeedforwardPoints)
                throw new ArgumentException("前馈点数超限。");
            for (int i=0;i<Feedforward.Length;i++)
                if (Feedforward[i].MilliV > DacRangeMilliV || (i>0 && Feedforward[i].TorqueMilliNm <= Feedforward[i-1].TorqueMilliNm))
                    throw new ArgumentException("前馈扭矩需递增，电压需在 OUT1 量程内。");
        }

        public BoardV2Params Clone()
        {
            var copy = (BoardV2Params)MemberwiseClone();
            copy.Feedforward = Feedforward == null ? new FeedforwardPoint[0] : (FeedforwardPoint[])Feedforward.Clone();
            return copy;
        }

        public BoardFrame Encode(ushort seq, uint bootId, bool saveToFlash)
        {
            Validate();
            return new BoardFrame(seq, BoardMessage.SetParams, BoardProtocol.Payload(w =>
            {
                w.Write(bootId);
                w.Write((byte)(saveToFlash ? 1 : 0));
                w.Write(DynAddress);
                w.Write(DynDecimals);
                w.Write((byte)(DynSign < 0 ? 255 : 1));
                w.Write(DynStopBits);
                w.Write(CanReplyType);
                w.Write(CanId);
                w.Write(DynBaud);
                w.Write(DynPollMs);
                w.Write(DynZeroMilliNm);
                w.Write(Type1SpeedRangeMradS);
                w.Write(Type1PhaseRangeMilliA);
                w.Write(MotorLimitMilliA);
                w.Write(DacRangeMilliV);
                w.Write(DacLimitMilliV);
                w.Write(DacSlewMilliVPerS);
                w.Write(DacBiasMilliV);
                w.Write(KpX100);
                w.Write(KiX100);
                w.Write(KdX100);
                w.Write((ushort)ProtectMask);
                w.Write(TripMilliNm);
                w.Write(MotorTripCentiC);
                w.Write(NtcTripCentiC);
                w.Write(BusMinMilliV);
                w.Write(BusMaxMilliV);
                w.Write(BusMaxMilliA);
                w.Write(MotorMaxAgeMs);
                w.Write(TorqueMaxAgeMs);
                int count = Feedforward == null ? 0 : Math.Min(MaxFeedforwardPoints, Feedforward.Length);
                w.Write((byte)count);
                w.Write((byte)0);
                for (int i = 0; i < MaxFeedforwardPoints; i++)
                {
                    if (i < count)
                    {
                        w.Write(Feedforward[i].TorqueMilliNm);
                        w.Write(Feedforward[i].MilliV);
                    }
                    else
                    {
                        w.Write(0u);
                        w.Write((ushort)0);
                    }
                }
                w.Write(DacMismatchMilliV);
            }));
        }

        public static BoardV2Params Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.Params, Size, r =>
            {
                var p = new BoardV2Params
                {
                    BootId = r.ReadUInt32(),
                    Flags = r.ReadByte(),
                    DynAddress = r.ReadByte(),
                    DynDecimals = r.ReadByte(),
                    DynSign = r.ReadByte() == 255 ? (sbyte)-1 : (sbyte)1,
                    DynStopBits = r.ReadByte(),
                    CanReplyType = r.ReadByte(),
                    CanId = r.ReadUInt16(),
                    DynBaud = r.ReadUInt32(),
                    DynPollMs = r.ReadUInt16(),
                    DynZeroMilliNm = r.ReadInt32(),
                    Type1SpeedRangeMradS = r.ReadUInt16(),
                    Type1PhaseRangeMilliA = r.ReadUInt16(),
                    MotorLimitMilliA = r.ReadUInt32(),
                    DacRangeMilliV = r.ReadUInt16(),
                    DacLimitMilliV = r.ReadUInt16(),
                    DacSlewMilliVPerS = r.ReadUInt32(),
                    DacBiasMilliV = r.ReadUInt16(),
                    KpX100 = r.ReadUInt32(),
                    KiX100 = r.ReadUInt32(),
                    KdX100 = r.ReadUInt32(),
                    ProtectMask = (BoardProtectionMask)r.ReadUInt16(),
                    TripMilliNm = r.ReadUInt32(),
                    MotorTripCentiC = r.ReadInt16(),
                    NtcTripCentiC = r.ReadInt16(),
                    BusMinMilliV = r.ReadUInt32(),
                    BusMaxMilliV = r.ReadUInt32(),
                    BusMaxMilliA = r.ReadUInt32(),
                    MotorMaxAgeMs = r.ReadUInt16(),
                    TorqueMaxAgeMs = r.ReadUInt16()
                };
                int count = Math.Min(MaxFeedforwardPoints, (int)r.ReadByte());
                r.ReadByte();
                var ff = new FeedforwardPoint[count];
                for (int i = 0; i < MaxFeedforwardPoints; i++)
                {
                    uint tq = r.ReadUInt32();
                    ushort mv = r.ReadUInt16();
                    if (i < count) ff[i] = new FeedforwardPoint(tq, mv);
                }
                p.Feedforward = ff;
                p.DacMismatchMilliV = r.ReadUInt16();
                return p;
            });
        }
    }

    internal struct BoardLiveCommand
    {
        public uint BootId, RunId;
        public BoardLiveMode Mode;
        public int MotorMilliRpm;
        public uint MotorLimitMilliA;
        public uint TargetTorqueMilliNm { get; set; }
        public ushort DirectDacMilliV;
        public byte Flags { get; set; }

        public BoardFrame Encode(ushort seq)
        {
            var cmd = this;
            return new BoardFrame(seq, BoardMessage.LiveCommand, BoardProtocol.Payload(w =>
            {
                w.Write(cmd.BootId);
                w.Write(cmd.RunId);
                w.Write((byte)cmd.Mode);
                w.Write(cmd.MotorMilliRpm);
                w.Write(cmd.MotorLimitMilliA);
                w.Write(cmd.TargetTorqueMilliNm);
                w.Write(cmd.DirectDacMilliV);
                w.Write(cmd.Flags);
            }));
        }
    }

    internal struct BoardAngle
    {
        public uint BootId, TickMs;
        public ushort AgeMs;
        public int AngleMilliDegrees;

        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, BoardMessage.Angle, BoardProtocol.Payload(w =>
            {
                w.Write(value.BootId);
                w.Write(value.TickMs);
                w.Write(value.AgeMs);
                w.Write(value.AngleMilliDegrees);
            }));
        }

        public static BoardAngle Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.Angle, 14, r => new BoardAngle
            {
                BootId = r.ReadUInt32(), TickMs = r.ReadUInt32(), AgeMs = r.ReadUInt16(), AngleMilliDegrees = r.ReadInt32()
            });
        }
    }

    internal struct BoardPositionCommand
    {
        public uint BootId, RunId;
        public int AngleMilliDegrees;
        public uint SpeedLimitMilliRpm, MotorLimitMilliA, TargetTorqueMilliNm;

        public BoardFrame Encode(ushort seq)
        {
            var value = this;
            return new BoardFrame(seq, BoardMessage.PositionCommand, BoardProtocol.Payload(w =>
            {
                w.Write(value.BootId);
                w.Write(value.RunId);
                w.Write(value.AngleMilliDegrees);
                w.Write(value.SpeedLimitMilliRpm);
                w.Write(value.MotorLimitMilliA);
                w.Write(value.TargetTorqueMilliNm);
            }));
        }

        public static BoardPositionCommand Decode(BoardFrame frame)
        {
            return BoardProtocol.Read(frame, BoardMessage.PositionCommand, 24, r => new BoardPositionCommand
            {
                BootId = r.ReadUInt32(), RunId = r.ReadUInt32(), AngleMilliDegrees = r.ReadInt32(),
                SpeedLimitMilliRpm = r.ReadUInt32(), MotorLimitMilliA = r.ReadUInt32(), TargetTorqueMilliNm = r.ReadUInt32()
            });
        }
    }
}
