using System;
using System.IO;
using System.Linq;
using MotorWorkbench;

namespace JointBench
{
    internal sealed class OfflineRecipe
    {
        public const int HeaderSize = 72;
        private const uint LinearFlag = 0x80000000u;
        private readonly byte[] payload;
        public readonly TrialPlan Plan;

        private OfflineRecipe(byte[] payload, TrialPlan plan)
        {
            this.payload = payload;
            Plan = plan;
        }

        public static OfflineRecipe Create(TrialPlan plan, ApprovalProfile profile)
        {
            profile.Validate(plan);
            var step = profile.Step(plan, 1, 1);
            var config = profile.Config(1);
            if (config.MotorMaxAgeMs > 50 || config.TorqueMaxAgeMs > 160 || plan.Rounds > 999999)
                throw new ArgumentException("反馈新鲜度或轮数超出板端离线配方范围。");
            bool curve = plan.Kind == TrialKind.Continuous;
            byte[] data = BoardProtocol.Payload(w =>
            {
                w.Write(1u);
                w.Write((byte)(curve ? 1 : 2)); w.Write((byte)plan.Segments.Length); w.Write((uint)plan.Rounds);
                w.Write(step.SpeedMilliRpm); w.Write(step.CurrentLimitMilliA); w.Write(step.TorqueMilliNm);
                w.Write(step.RampMilliNmPerSecond); w.Write(step.SpeedToleranceMilliRpm); w.Write(step.TorqueToleranceMilliNm);
                w.Write(step.StableMs); w.Write(curve ? 0u : TrialPlan.EnduranceHoldMs); w.Write(step.AcquireTimeoutMs);
                w.Write(step.UnloadToleranceMilliNm); w.Write(step.UnloadTimeoutMs); w.Write(step.StopTimeoutMs);
                w.Write(config.SensorRangeMilliNm); w.Write(config.CoupledMaxMilliNm); w.Write(config.TripMilliNm);
                w.Write(checked((byte)config.MotorMaxAgeMs)); w.Write(checked((byte)config.TorqueMaxAgeMs));
                foreach (var segment in plan.Segments)
                {
                    w.Write(segment.DurationMs | (segment.Kind == SegmentKind.Ramp ? LinearFlag : 0));
                    w.Write(segment.EndMilliNm);
                }
            });
            return new OfflineRecipe(data, plan);
        }

        public BoardFrame Encode(ushort sequence, uint bootId)
        {
            var data = (byte[])payload.Clone();
            for (int i = 0; i < 4; ++i) data[i] = (byte)(bootId >> (8 * i));
            return new BoardFrame(sequence, BoardMessage.SaveRecipe, data);
        }

        public bool Matches(OfflineRecipe other)
        {
            return other != null && payload.Skip(4).SequenceEqual(other.payload.Skip(4));
        }

        public static OfflineRecipe Decode(byte[] data)
        {
            if (data.Length < HeaderSize) throw new InvalidDataException("板端离线配方头不完整。");
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                uint boot = reader.ReadUInt32();
                byte kind = reader.ReadByte(), count = reader.ReadByte();
                uint rounds = reader.ReadUInt32();
                int speed = reader.ReadInt32();
                reader.ReadUInt32();
                uint initial = reader.ReadUInt32();
                reader.BaseStream.Position = 38;
                uint hold = reader.ReadUInt32();
                if (boot == 0 || data.Length != HeaderSize + count * 8 || count > TrialPlan.MaxSegments)
                    throw new InvalidDataException("板端离线配方长度或身份无效。");
                if (kind == 1 && count > 0 && rounds == 1 && hold == 0)
                {
                    reader.BaseStream.Position = HeaderSize;
                    var segments = new TorqueSegment[count];
                    for (int i = 0; i < count; i++)
                    {
                        uint duration = reader.ReadUInt32();
                        segments[i] = new TorqueSegment((duration & LinearFlag) == 0 ? SegmentKind.Hold : SegmentKind.Ramp,
                            duration & ~LinearFlag, reader.ReadUInt32());
                    }
                    return new OfflineRecipe(data, new TrialPlan(speed, initial, segments));
                }
                if (kind == 2 && count == 0 && rounds > 0 && rounds <= 999999 && speed == TrialPlan.EnduranceSpeed &&
                    initial == TrialPlan.EnduranceTorque && hold == TrialPlan.EnduranceHoldMs)
                    return new OfflineRecipe(data, TrialPlan.Endurance((int)rounds));
                throw new InvalidDataException("板端离线配方类型或试验参数无效。");
            }
        }
    }

    internal sealed class OfflineRecipeState
    {
        public readonly uint BootId;
        public readonly OfflineRecipe Saved;
        public readonly bool Ready, Active, ButtonMapped;

        public OfflineRecipeState(uint bootId, OfflineRecipe saved, byte flags)
        {
            BootId = bootId; Saved = saved; Ready = (flags & 2) != 0;
            Active = (flags & 4) != 0; ButtonMapped = (flags & 8) != 0;
        }

        public static OfflineRecipeState Decode(BoardFrame frame)
        {
            if (frame.Message != BoardMessage.SavedRecipe || frame.Payload.Length < 5)
                throw new InvalidDataException("板端离线配方应答不完整。");
            byte[] payload = frame.Payload;
            uint boot = (uint)payload[0] | (uint)payload[1] << 8 | (uint)payload[2] << 16 | (uint)payload[3] << 24;
            byte flags = payload[4];
            if ((flags & 1) == 0)
            {
                if (payload.Length != 5) throw new InvalidDataException("空配方应答长度无效。");
                return new OfflineRecipeState(boot, null, flags);
            }
            var stored = new byte[payload.Length - 1];
            Buffer.BlockCopy(payload, 0, stored, 0, 4);
            Buffer.BlockCopy(payload, 5, stored, 4, payload.Length - 5);
            return new OfflineRecipeState(boot, OfflineRecipe.Decode(stored), flags);
        }
    }

    internal sealed class SimulatedRecipeSlot
    {
        private volatile OfflineRecipe saved;
        public OfflineRecipeState Read()
        {
            return new OfflineRecipeState(1, saved, 0);
        }

        public OfflineRecipeState Save(OfflineRecipe recipe)
        {
            saved = OfflineRecipe.Decode(recipe.Encode(0, 1).Payload);
            var read = Read();
            if (!recipe.Matches(read.Saved)) throw new IOException("模拟板配方读回不一致。");
            return read;
        }
    }
}
