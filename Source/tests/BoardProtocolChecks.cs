using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    internal static class BoardProtocolChecks
    {
        public static void Run(string vectorPath)
        {
            var vectors = File.ReadLines(vectorPath).Select(line => line.Split(' ')).ToDictionary(
                parts => parts[0], parts => Enumerable.Range(0, parts[1].Length / 2)
                    .Select(i => Convert.ToByte(parts[1].Substring(i * 2, 2), 16)).ToArray());
            var reader = new BoardFrameReader();
            var frames = new List<BoardFrame>();
            var names = new[] { "get_caps", "caps", "heartbeat", "set_config", "step_plan", "start", "ack", "nack", "telemetry", "alarm" };

            var first = vectors[names[0]];
            reader.Feed(first, 0, 5, frames.Add);
            Check(frames.Count == 0, "partial frame must not emit");
            byte[] joined = first.Skip(5).Concat(vectors["bad_crc"]).Concat(vectors["bad_version"])
                .Concat(vectors["bad_length"]).Concat(names.Skip(1).SelectMany(name => vectors[name])).ToArray();
            reader.Feed(joined, 0, joined.Length, frames.Add);
            Check(frames.Count == names.Length, "bad frames must be skipped in joined stream");
            for (int i = 0; i < names.Length; i++)
                Check(BoardProtocol.Encode(frames[i]).SequenceEqual(vectors[names[i]]), "wire round trip " + names[i]);

            var caps = BoardCaps.Decode(frames[1]);
            var pulse = BoardHeartbeat.Decode(frames[2]);
            var config = BoardConfig.Decode(frames[3]);
            var plan = BoardStepPlan.Decode(frames[4]);
            var start = BoardControl.Decode(frames[5]);
            var ack = BoardReply.Decode(frames[6]);
            var nack = BoardReply.Decode(frames[7]);
            var batch = BoardTelemetry.Decode(frames[8]);
            var alarm = BoardTelemetry.Decode(frames[9]);
            Check(caps.BootId == 0x12345678 && caps.HasControlSequence && caps.LastControlSequence == 65535 &&
                caps.RunId == 9 && caps.Stage == BoardStage.FaultLatched && caps.Fault == BoardFault.TorqueStale, "caps identity and sequence");
            Check(pulse.BootId == caps.BootId && pulse.RunId == 9, "heartbeat");
            Check(config.IsSafe && config.SensorRangeMilliNm == 50000 && config.CoupledMaxMilliNm == 30000 &&
                config.TripMilliNm == 40000 && config.TorqueMaxAgeMs == 160 && config.MotorMaxAgeMs == 50, "config units");
            Check(plan.IsSafe(config) && plan.SpeedMilliRpm == -30000 && plan.TorqueMilliNm == 16500 &&
                plan.StableMs == 50 && plan.HoldMs == 250 && plan.UnloadToleranceMilliNm == 125, "plan units");
            Check(start.Action == BoardAction.Start && start.Reference == 7 && frames[5].Sequence == 0, "START");
            Check(ack.Status == BoardStatus.Ok && ack.RunId == 9 && nack.Status == BoardStatus.WrongBoot, "ACK and NACK");
            var point = batch.Samples[0];
            Check(batch.Samples.Length == 2 && point.TickMs == 0xfffffff0 && batch.Samples[1].TickMs == 4 &&
                point.MotorAgeMs == 7 && point.TorqueAgeMs == 180 && point.DacAgeMs == 1 && point.PowerAgeMs == 2 && point.NtcAgeMs == 3 &&
                point.SpeedMilliRpm == -30000 && point.TorqueMilliNm == -16500 && point.MotorCurrentMilliA == 1500 &&
                point.DacMeasuredMilliV == 110 && point.BusMilliV == 48000 && point.BusCurrentMilliA == -210 &&
                point.MotorCentiC == 4025 && point.NtcCentiC == -150 && !point.HasDriveTemp &&
                alarm.Samples[0].Fault == BoardFault.TorqueStale, "telemetry field layout");

            BoardFrame[] reencoded = { BoardCaps.Request(frames[0].Sequence), caps.Encode(frames[1].Sequence),
                pulse.Encode(frames[2].Sequence), config.Encode(frames[3].Sequence), plan.Encode(frames[4].Sequence),
                start.Encode(frames[5].Sequence), ack.Encode(frames[6].Sequence), nack.Encode(frames[7].Sequence),
                batch.Encode(frames[8].Sequence), alarm.Encode(frames[9].Sequence, true) };
            for (int i = 0; i < names.Length; i++)
                Check(BoardProtocol.Encode(reencoded[i]).SequenceEqual(vectors[names[i]]), "typed wire encoding " + names[i]);

            point.AngleAgeMs = 12;
            point.AngleMilliDegrees = -125500;
            var position = new BoardTelemetry { BootId = batch.BootId, RunId = batch.RunId, IsPosition = true, Samples = new[] { point } };
            var oldPosition = position.Encode(42);
            var oldSample = BoardTelemetry.Decode(oldPosition).Samples[0];
            Check(oldPosition.Payload.Length == 59 && !oldSample.HasDriveTemp && oldSample.AngleMilliDegrees == -125500 &&
                !ModernRunJournal.ToSample(oldSample, 0, 0, 0, 0, 0).mosC.HasValue, "legacy position telemetry has no MOS reading");
            point.HasDriveTemp = true;
            point.DriveCentiC = -1250;
            position.Samples[0] = point;
            var extended = position.Encode(42);
            byte[] wire = BoardProtocol.Encode(extended);
            var received = new List<BoardFrame>();
            reader.Feed(wire, 0, wire.Length, received.Add);
            var mosSample = BoardTelemetry.Decode(received.Single()).Samples[0];
            Check(extended.Payload.Length == 61 && extended.Payload.Take(59).SequenceEqual(oldPosition.Payload) &&
                extended.Payload[59] == 0x1e && extended.Payload[60] == 0xfb && mosSample.HasDriveTemp &&
                mosSample.DriveCentiC == -1250 && mosSample.AngleAgeMs == 12 && mosSample.AngleMilliDegrees == -125500 &&
                ModernRunJournal.ToSample(mosSample, 0, 0, 0, 0, 0).mosC == -12.5, "position telemetry carries signed MOS centi-degrees after angle");

            var virtualBoard = new VirtualBoard(723, 5);
            BoardFrame lastVirtualFrame = null;
            var virtualReader = new BoardFrameReader();
            virtualBoard.Transmitted += bytes => virtualReader.Feed(bytes, 0, bytes.Length, f => lastVirtualFrame = f);
            virtualBoard.Advance(20);
            Check(lastVirtualFrame.Payload.Length == 59, "virtual board starts with legacy position telemetry");
            virtualBoard.Receive(BoardProtocol.Encode(new BoardFrame(7, BoardMessage.GetFeatures, new byte[] { BoardFeatures.DriveTempRequest })));
            Check(BoardFeatures.Decode(lastVirtualFrame).SupportsDriveTemp, "virtual board advertises and negotiates MOS telemetry");
            virtualBoard.Receive(BoardProtocol.Encode(BoardCaps.Request(8, true)));
            virtualBoard.Advance(20);
            Check(BoardTelemetry.Decode(lastVirtualFrame).Samples[0].DriveCentiC == 2500 && lastVirtualFrame.Payload.Length == 61,
                "extended GetCaps preserves virtual MOS telemetry");
            virtualBoard.Receive(BoardProtocol.Encode(BoardCaps.Request(9)));
            virtualBoard.Advance(20);
            Check(lastVirtualFrame.Payload.Length == 59, "legacy GetCaps restores the virtual position payload size");

            frames.Clear();
            byte[] maxFrame = BoardProtocol.Encode(new BoardFrame(42, (BoardMessage)0x99, Enumerable.Repeat((byte)0xaa, 240).ToArray()));
            foreach (var value in maxFrame) reader.Feed(new[] { value }, 0, 1, frames.Add);
            Check(frames.Count == 1 && frames[0].Payload.Length == 240, "maximum-size frame");
            reader.Feed(maxFrame, 0, 25, frames.Add);
            reader.Reset();
            reader.Feed(first, 0, first.Length, frames.Add);
            Check(frames.Count == 2 && frames[1].Message == BoardMessage.GetCaps, "partial frame reset");
            Check(BoardProtocol.IsNewer(0, 65535) && !BoardProtocol.IsNewer(65535, 0) &&
                !BoardProtocol.IsNewer(32768, 0) && !BoardProtocol.IsNewer(0, 0), "serial number arithmetic");

            Console.WriteLine("PASS: board protocol C/C# vectors, payload fields, split/joined streams, CRC, length and sequence wrap");
        }

        internal static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
