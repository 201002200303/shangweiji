using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class H723TrialChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static TrialDocument Document(params Segment[] steps)
        {
            var doc = new TrialDocument();
            var group = new TrialBlock { Name = "流式台架" };
            group.Steps.AddRange(steps);
            doc.Blocks.Add(group);
            return doc;
        }

        private static Segment Speed(double rpm, double load)
        {
            return new Segment { Name = "转速 " + rpm, Mode = ControlMode.Velocity, Shape = "恒值",
                Offset = rpm, BrakeTorque = load, Duration = 30, ServoCurrent = 2 };
        }

        private static Segment Cycle(int period, bool mit)
        {
            return new Segment { Name = mit ? "MIT" : "位置", Mode = ControlMode.Position, MixedPosition = mit,
                Shape = "恒值", MotionCurve = "平滑正弦", Offset = 360, Amplitude = -360, SpeedLimitRpm = 100,
                Action = StepAction.PositionTimed, Duration = period, FirstLegSeconds = period*.5, ServoCurrent = 2,
                MixedTorque = 1, MixedKp = 20, MixedKd = .3, BrakeTorque = 1 };
        }

        private static List<RunProgress> Execute(TrialDocument doc, int ms, TextWriter writer)
        {
            var progress = new List<RunProgress>();
            using (var board = H723Connection.OpenVirtual(ms, true))
            {
                var result = H723TrialRunner.Run(board, doc.CompileStream(), CancellationToken.None,
                    Stopwatch.StartNew(), writer, progress.Add);
                Check(result.StartsWith("完成"), "H723 run · " + result);
            }
            return progress;
        }

        internal static void Run(string dir, bool classic = true)
        {
            var rest = new Segment { Name="休息", Rest=true, Mode=ControlMode.Current, Shape="恒值", Duration=.1 };
            var forward = Speed(30,16.5);
            var reverse = Speed(-30,10);
            var doc = Document(forward, reverse);
            var path=Path.Combine(dir,"h723-reversal.csv");
            doc.Save(path+".trial.xml");
            var restored=TrialDocument.Load(path+".trial.xml");
            Check(restored.Blocks[0].Steps[1].BrakeTorque==10, "v7 brake load round trip");
            List<RunProgress> points;
            using (var writer = new StreamWriter(path)) points=Execute(restored,5,writer);
            Check(points.Count==12001 && points[5999].Segment==1 && points[6000].Segment==2 &&
                points[6000].Planned==30 && points[6000].Target==-30 && points.Last().Planned==60 &&
                points[5999].Board.TargetTorqueNm==16.5 && points[6000].Board.TargetTorqueNm==10 &&
                points[5999].Board.SpeedRpm>29 && points.Last().Board.SpeedRpm< -29, "direct signed load reversal");
            Console.WriteLine("PASS H723 30s +30rpm/16.5Nm -> 30s -30rpm/10Nm, {0} dispatched, boundary at {1:F3}s",points.Count,points[6000].Planned);
            TrialReport.Export(path,Path.Combine(dir,"h723-reversal.html"));
            foreach(int duration in new[]{4,5,6})
            {
                var cycle=Cycle(duration,false);
                points=Execute(Document(cycle),5,TextWriter.Null);
                var measured=points.Where(p=>p.Measured.HasValue && p.TrackingError.HasValue).ToArray();
                Check(measured.Length>duration*180 && points[0].Target==0 && points.Last().Target==0 &&
                    Math.Abs(points[1].Target)<.02 && points.Max(p=>p.Target)<=360.00001 &&
                    points.Zip(points.Skip(1),(a,b)=>Math.Abs(a.Target-b.Target)).Max()<1.5 &&
                    measured.Max(p=>p.Measured.Value)<361 && measured.Min(p=>p.Measured.Value)>-1,"smooth roundtrip");
                Console.WriteLine("PASS H723 smooth {0}s: n={1}, measured range=[{2:F3},{3:F3}] deg, RMS={4:F3} deg, max abs error={5:F3} deg",
                    duration,measured.Length,measured.Min(p=>p.Measured.Value),measured.Max(p=>p.Measured.Value),
                    Math.Sqrt(measured.Average(p=>p.TrackingError.Value*p.TrackingError.Value)),measured.Max(p=>Math.Abs(p.TrackingError.Value)));
            }
            var mixed = Cycle(4,true);
            var current = new Segment { Name="纯电流", Mode=ControlMode.Current, Shape="恒值", Offset=-2, Duration=.1 };
            var torque = new Segment { Name="纯力矩", Mode=ControlMode.Torque, Shape="恒值", Offset=.5, Duration=.1 };
            foreach(int ms in new[]{2,5})
            {
                points=Execute(Document(mixed,rest,current,torque),ms,TextWriter.Null);
                var mit=points.Where(p=>p.Segment==1).ToArray();
                Check(mit.Length==4000/ms+1 && mit.Skip(1).Zip(mit,(b,a)=>b.Planned-a.Planned)
                    .All(dt=>Math.Abs(dt-ms*.001)<1e-7), "MIT negotiated dispatch");
                Check(points.Any(p=>p.Segment==2 && p.Board.Point.DacCommandMilliV==0) &&
                    points.Any(p=>p.Segment==3 && p.Measured == -2) &&
                    points.Any(p=>p.Segment==4 && p.Board.TargetTorqueNm==0), "Rest, signed current and pure torque");
                Console.WriteLine("PASS H723 MIT period={0}ms, {1} setpoints; Rest, -2A, +0.5Nm",ms,mit.Length);
            }
            using(var board=H723Connection.OpenVirtual(5,true))
            {
                var old=Speed(30,0);
                old.CoupledLoad=new CoupledLoadPlan(10,60);
                old.Duration=.25;
                var legacy=Document(old);
                legacy.CoupledSafety=new CoupledSafetyLimits(50,20,25);
                var p=board.ReadParams();
                p.Feedforward=new[]{new FeedforwardPoint(0,0),new FeedforwardPoint(11000,2000)};
                board.ApplyParams(p,false);
                var trace=new List<RunProgress>();
                string outcome=H723TrialRunner.Run(board,legacy.CompileStream(),CancellationToken.None,Stopwatch.StartNew(),TextWriter.Null,trace.Add);
                var holding=trace.Where(point=>point.MotionState==BoardStageText.Name(BoardStage.Holding)).ToArray();
                Check(outcome.StartsWith("完成") && holding.Length>=50 && holding[0].Board.TorqueNm>=9.5 &&
                    holding[0].Board.SpeedRpm>=29 && Math.Abs(trace.Last().Board.SpeedRpm.Value)<1,
                    "v6 BothStable hold, unload and stopped speed: "+outcome);
                Console.WriteLine("PASS v6 BothStable at {0:F3}s, {1} hold points, unload and standstill confirmed",holding[0].Planned,holding.Length);
            }
            var arrival = Cycle(4,false);
            arrival.Action=StepAction.PositionArrival; arrival.ArrivalTimeout=6;
            points=Execute(Document(arrival),5,TextWriter.Null);
            Check(points.Last().Planned > 4 && Math.Abs(points.Last().Measured.Value)<1 && Math.Abs(points.Last().Board.SpeedRpm.Value)<=.5,
                "arrival waits for settled angle and speed");
            Console.WriteLine("PASS feedback-gated arrival planned 4s, observed finish={0:F3}s, final angle={1:F3} deg",points.Last().Planned,points.Last().Measured.Value);
            var bad = new Segment { Name="尾点越界", Mode=ControlMode.Position, MixedPosition=true, Shape="CSV",
                Duration=.1, Times=new[]{0,.099,.1}, Values=new[]{0.0,0.0,800.0} };
            using (var board = H723Connection.OpenVirtual(5,true))
            {
                var output = new StringWriter();
                string outcome = H723TrialRunner.Run(board,Document(bad).CompileStream(),CancellationToken.None,Stopwatch.StartNew(),output,null);
                Check(outcome.StartsWith("中止") && output.ToString().Contains("已确认 Idle") && output.ToString().Contains(",stop_result,"),"terminal MIT NACK must abort");
                Console.WriteLine("PASS final MIT setpoint rejected: " + outcome);
            }
            var impossible = new Segment { Name="短窗", Mode=ControlMode.Position, Shape="恒值", Offset=360, Duration=.1, SpeedLimitRpm=60 };
            using (var board = H723Connection.OpenVirtual(5,true))
            {
                var trace=new List<RunProgress>();
                string outcome=H723TrialRunner.Run(board,Document(impossible).CompileStream(),CancellationToken.None,Stopwatch.StartNew(),TextWriter.Null,trace.Add);
                Check(outcome.StartsWith("中止") && trace.First().Target==0 && trace.Last().Target<36,"short-window position command must not step or falsely complete");
            }
            if (!classic) return;
            using (var form = new TrialComposer(null,0))
            {
                form.SetBoardConnection(null,false,false);
                form.Show(); Application.DoEvents();
                form.editor.LoadWave(rest);
                Check(form.editor.Build().Rest && form.editor.Build().Offset==0,"Rest editor");
                form.editor.LoadWave(forward);
                Check(form.editor.Build().BrakeTorque==16.5,"speed load editor");
                form.editor.LoadWave(mixed);
                Check(form.editor.Build().MixedPosition && form.editor.Build().BrakeTorque==1,"MIT editor");
                form.Close();
            }
            Console.WriteLine("PASS H723 TrialComposer WinForms, XML v7, CSV and HTML");
        }
    }
}
