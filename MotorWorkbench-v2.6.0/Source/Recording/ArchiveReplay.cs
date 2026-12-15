using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    // Reuse the production wire decoder. Replay never opens a device.
    internal static class ArchiveReplay
    {
        internal static IEnumerable<BoardTelemetry> Telemetry(string directory)
        {
            var json = new JavaScriptSerializer();
            int line = 0;
            foreach (var text in File.ReadLines(Path.Combine(directory, "events.jsonl")))
            {
                line++;
                BoardTelemetry batch = null;
                try
                {
                    var row = json.Deserialize<Dictionary<string, object>>(text);
                    if ((string)row["kind"] != "rx") continue;
                    byte[] raw = Convert.FromBase64String((string)row["value"]);
                    BoardFrame frame = null;
                    new BoardFrameReader().Feed(raw, 0, raw.Length, f => frame = f);
                    if (frame == null || frame.Payload.Length + BoardProtocol.FrameOverhead != raw.Length)
                        throw new InvalidDataException("帧长度或 CRC 错误");
                    if (frame.Message == BoardMessage.TelemetryBatch || frame.Message == BoardMessage.EventAlarm ||
                        frame.Message == BoardMessage.PositionTelemetry || frame.Message == BoardMessage.CurveTelemetry)
                        batch = BoardTelemetry.Decode(frame);
                }
                catch (Exception ex) { throw new InvalidDataException("回放第 " + line + " 行失败 · " + ex.Message, ex); }
                if (batch != null) yield return batch;
            }
        }
    }
}
