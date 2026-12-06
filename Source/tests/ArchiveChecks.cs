using System;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    internal static class ArchiveChecks
    {
        internal static void Run(string root)
        {
            using (var board = H723Connection.OpenVirtual(5, true))
            using (var archive = new RunArchive(root, new { test = true }, board))
            {
                board.Capture = archive;
                var owner = board.BeginRun();
                for (int i = 0; i < 40; i++) board.Send(owner, new H723Setpoint { Mode = H723Mode.Rest });
                board.StopAndConfirm(owner);
                board.Capture = null;
                archive.Finish(BoardStopResult.Idle, "test", null);
                if (!ArchiveReplay.Telemetry(archive.Folder).Any(b => b.RunId == owner) ||
                    !File.Exists(Path.Combine(archive.Folder, "result.json"))) throw new Exception("archive replay");
                File.AppendAllText(Path.Combine(archive.Folder, "events.jsonl"), "{");
                try { ArchiveReplay.Telemetry(archive.Folder).Count(); throw new Exception("accepted damaged tail"); }
                catch (InvalidDataException) { }
            }
            var decoder = new FlangeDecoder();
            int n = 0;
            double angle = 0;
            Action<int,double> emit = (raw, value) => { n++; angle = value; };
            var bad = FlangeDecoder.Packet(22, 0, 0, 0, 0);
            bad[7] ^= 1;
            decoder.Feed(bad, bad.Length, emit);
            foreach (int raw in new[] { 35900000, 100000 })
                foreach (byte b in FlangeDecoder.Packet(22, (byte)(raw >> 24), (byte)(raw >> 16), (byte)(raw >> 8), (byte)raw))
                    decoder.Feed(new[] { b }, 1, emit);
            if (n != 2 || angle != 361 || decoder.BadFrames != 1) throw new Exception("flange decode");
            Console.WriteLine("PASS raw archive, replay, damaged tail, flange CRC, split packets and wrap");
        }
    }
}
