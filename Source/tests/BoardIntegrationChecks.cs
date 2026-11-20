using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualBasic.FileIO;

namespace MotorWorkbench
{
    internal static class BoardIntegrationChecks
    {
        internal static TrialSchedule Recipe(double seconds = .15)
        {
            var recipe = new TrialDocument { CoupledSafety = new CoupledSafetyLimits(50, 30, 40) };
            var block = new TrialBlock();
            block.Steps.Add(new Segment { Name = "空载", Shape = "恒值", Mode = ControlMode.Velocity, Offset = 30, Duration = seconds });
            var loaded = block.Steps[0].Copy();
            loaded.Name = "联合加载";
            loaded.CoupledLoad = new CoupledLoadPlan(16.5, 60);
            block.Steps.Add(loaded);
            recipe.Blocks.Add(block);
            return recipe.Compile(false);
        }

        internal static string Execute(BoardSession session, TextWriter csv, Action<RunProgress> progress, double seconds = .15)
        {
            var settings = new WorkbenchSettings { StableSeconds = .05 };
            return new BoardTrialCoordinator(session, Recipe(seconds), settings, Stopwatch.StartNew(), csv, progress).Run(CancellationToken.None);
        }

        public static void Run(string dir)
        {
            var board = new VirtualBoard(123);
            var link = new VirtualBoardStreamLink(board);
            using (var session = new BoardSession(link))
            using (var csv = new StringWriter())
            {
                Check(session.Identity.BootId == 123, "GET_CAPS binds identity");
                var points = new List<RunProgress>();
                link.DropNextReply = true;
                Check(Execute(session, csv, points.Add).StartsWith("完成"), "both steps complete with retried ACK");
                Check(points.Any(p => p.Segment == 1 && p.Board.TargetTorqueNm == 0 && p.Board.Point.Stage == BoardStage.Holding) &&
                    points.Any(p => p.Segment == 2 && p.Board.TorqueNm > 16 && p.Board.Point.Stage == BoardStage.Holding) &&
                    points.Count(p => p.Board.Point.Stage == BoardStage.Complete) == 2, "telemetry follows board stages for both steps");
                using (var parser = new TextFieldParser(new StringReader(csv.ToString())))
                {
                    parser.SetDelimiters(",");
                    var header = parser.ReadFields();
                    Check(header.Length == 55 && header[54] == "ntc_c" && header[43] == "current_query_elapsed_s" &&
                        header[44] == "external_torque_nm" && header[49] == "board_fault", "append-only expanded CSV");
                    while (!parser.EndOfData) Check(parser.ReadFields().Length == header.Length, "all rows have expanded width");
                }
                File.WriteAllText(Path.Combine(dir, "board-integration.csv"), csv.ToString());
            }

            Interrupted(true);
            Interrupted(false);
            FaultAndClear();
            RunAndDwellCycle();
            Console.WriteLine("PASS: board session handshake, ACK retry, empty and loaded steps, disconnect, BOOT_ID restart, CLEAR_FAULT and append-only CSV");
        }

        private static void RunAndDwellCycle()
        {
            var doc = new TrialDocument { CoupledSafety = new CoupledSafetyLimits(50, 30, 40) };
            var block = new TrialBlock { Repeat = TrialRepeat.Count, Count = 2 };
            block.Steps.Add(new Segment {
                Name = "加载", Shape = "恒值", Mode = ControlMode.Velocity, Offset = 30, Duration = .12,
                CoupledLoad = new CoupledLoadPlan(16.5, 60)
            });
            block.Steps.Add(new Segment {
                Name = "停留", Shape = "恒值", Mode = ControlMode.Current, Offset = 0, Duration = .08
            });
            doc.Blocks.Add(block);
            var schedule = doc.Compile(false);
            var settings = new WorkbenchSettings { StableSeconds = .05, CoupledTorqueTolerance = 1.0 };
            using (var session = new BoardSession(new VirtualBoardStreamLink(new VirtualBoard(77))))
            using (var csv = new StringWriter())
            {
                var points = new List<RunProgress>();
                var outcome = new BoardTrialCoordinator(session, schedule, settings, Stopwatch.StartNew(), csv, points.Add).Run(CancellationToken.None);
                Check(outcome.StartsWith("完成"), "run plus dwell cycle completes");
                Check(points.Count(p => p.Segment == 1 && p.Round == 2 && p.Board.Point.Stage == BoardStage.Holding) > 0, "second round reaches holding");
                Check(points.Any(p => p.Segment == 2 && p.MotionState == "Dwell" && p.Notice == "停留"), "dwell step records idle progress");
            }
        }

        private static void Interrupted(bool reboot)
        {
            var virtualBoard = new VirtualBoard(1);
            var link = new VirtualBoardStreamLink(virtualBoard);
            bool injected = false;
            using (var session = new BoardSession(link))
            {
                var result = Execute(session, new StringWriter(), p => {
                    if (injected || p.Board.Point.Stage != BoardStage.Holding) return;
                    injected = true;
                    link.Change(b => { if (reboot) b.Reboot(2); else b.SetConnected(false); });
                }, 1);
                Check(injected && result.StartsWith("中止") && !session.Running &&
                    result.Contains(reboot ? "BOOT_ID" : "断开"), "interruption terminates selected board run");
                if (!reboot) link.Change(b => b.Advance(600));
                Check(virtualBoard.PwmPermille == 0 && virtualBoard.CurrentLimitMilliA == 0 &&
                    (reboot || virtualBoard.Fault == BoardFault.HeartbeatLost), "board outputs zero independently");
            }
        }

        private static void FaultAndClear()
        {
            var board = new VirtualBoard(5);
            var link = new VirtualBoardStreamLink(board);
            using (var session = new BoardSession(link))
            {
                bool injected = false;
                var result = Execute(session, new StringWriter(), p => {
                    if (injected || p.Board.Point.Stage != BoardStage.Holding) return;
                    injected = true;
                    link.Change(b => b.InjectedTorqueMilliNm = -40000);
                });
                Check(result.Contains("Overload") && session.Latest.Value.Stage == BoardStage.FaultLatched, "fault reaches PC");
                try { session.ClearFault(); throw new InvalidOperationException("persistent fault should prevent clear"); }
                catch (IOException) { }
                link.Change(b => { b.InjectedTorqueMilliNm = null; b.Advance(500); });
                session.ClearFault();
                Check(Execute(session, new StringWriter(), null).StartsWith("完成"), "clear permits new explicit run");
            }
        }

        private static void Check(bool ok, string message) { BoardProtocolChecks.Check(ok, message); }
    }
}
