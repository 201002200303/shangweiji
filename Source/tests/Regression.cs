using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
namespace MotorWorkbench {
internal class Regression {
static object Field(object o,string n){return o.GetType().GetField(n,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(o);}
static object Call(object o,string n){return o.GetType().GetMethod(n,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(o,null);}
static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
[STAThread]static void Main(string[] args){Bootstrap.Initialize(); if(args.Length==2&&args[1]=="--board-ui")RunBoardUi(args[0]);else Run(args);}
[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void RunBoardUi(string dir)
{
    try { BoardUiChecks.Run(dir); }
    catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); Console.Error.WriteLine(error.StackTrace); Environment.Exit(1); }
}
[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void Run(string[] args){string dir=args[0];Directory.CreateDirectory(dir);
var head=new Segment{Name="先运行",Shape="恒值",Mode=ControlMode.Current,Duration=.1,Offset=.01};
var tail=new Segment{Name="末段",Shape="正弦",Mode=ControlMode.Current,Duration=.2,Frequency=5,Amplitude=.01,Infinite=true,DurationUnit="分钟",PeriodUnit="毫秒"};
var queue=new[]{head,tail};var plan=QueueProgram.Prepare(queue,false,false);
QueueProgram.Save(Path.Combine(dir,"recipe.xml"),queue,false);bool repeat;var restored=QueueProgram.Load(Path.Combine(dir,"recipe.xml"),out repeat);Check(restored[1].Infinite&&restored[1].PeriodUnit=="毫秒","XML metadata");
using(var stop=new CancellationTokenSource()){stop.CancelAfter(750);var log=new StringWriter();var result=QueueProgram.Execute(queue,plan,false,null,1,stop.Token,Stopwatch.StartNew(),log,s=>{});Check(result.Contains("手动停止"),"infinite cancellation");var rows=log.ToString().Split('\n');int heads=0,tails=0;foreach(var line in rows)if(line.Contains(",sample,")){if(line.Contains("先运行"))heads++;if(line.Contains("末段"))tails++;}Check(heads==2&&tails>4,"only infinite tail repeats");}
bool invalid=false;try{QueueProgram.Prepare(new[]{tail,head},false,false);}catch(InvalidOperationException){invalid=true;}Check(invalid,"unreachable tail validation");
using(var editor=new WaveEditor(new Segment{Name="正弦电流",Shape="正弦",Mode=ControlMode.Current,Duration=120,Frequency=.5,Amplitude=.2})){
editor.Show();Application.DoEvents();var units=(ComboBox)Field(editor,"timeUnit");units.SelectedItem="分钟";var built=(Segment)Call(editor,"Build");Check(Math.Abs(built.Duration-120)<.001,"time conversion");var unit=(ComboBox)Field(editor,"periodUnit");unit.SelectedItem="毫秒";built=(Segment)Call(editor,"Build");Check(Math.Abs(built.Frequency-.5)<1e-9,"period conversion");
using(var bmp=new Bitmap(editor.Width,editor.Height)){editor.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"editor.png"));}editor.Close();}
using(var window=new WaveQueue(null,1)){window.Show();Application.DoEvents();using(var bmp=new Bitmap(window.Width,window.Height)){window.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"queue.png"));}window.Close();}
using(var chart=new Form{Size=new Size(900,800)}){var canvas=new WaveCanvas{Dock=DockStyle.Fill};canvas.SetWaves(new[]{head,new Segment{Name="角度",Shape="正弦",Mode=ControlMode.Position,Duration=2,Frequency=.5,Amplitude=8},new Segment{Name="转速",Shape="正弦",Mode=ControlMode.Velocity,Duration=2,Frequency=.5,Amplitude=2}},false);chart.Controls.Add(canvas);chart.Show();Application.DoEvents();using(var bmp=new Bitmap(chart.Width,chart.Height)){chart.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"mixed.png"));}chart.Close();}
var halfTurn=new Segment{Name="半圈",Shape="正弦",Mode=ControlMode.Position,Duration=120,Frequency=1.0/120,Amplitude=180};
QueueProgram.Prepare(new[]{halfTurn},false,true);
QueueProgram.Prepare(new[]{new Segment{Name="过快",Shape="正弦",Mode=ControlMode.Position,Duration=4,Frequency=.5,Amplitude=180}},false,true);
Check(Math.Abs(QueueProgram.FoldDegrees(1014.340)-294.340)<.001,"cumulative angle folds into one turn");
using(var editor180=new WaveEditor(new Segment{Name="半圈",Shape="正弦",Mode=ControlMode.Position,Duration=120,Frequency=1.0/120,Amplitude=1})){
editor180.Show();Application.DoEvents();var upper=(NumericUpDown)Field(editor180,"upper");var lower=(NumericUpDown)Field(editor180,"lower");upper.Value=180;lower.Value=-180;var built=(Segment)Call(editor180,"Build");Check(Math.Abs(built.Peak()-180)<.001,"180 degree angle is editable");Check(((WaveCanvas)Field(editor180,"preview")).LaneCount==1,"180 degree preview");editor180.Close();}
using(var longChart=new Form{Size=new Size(900,320)}){var canvas=new WaveCanvas{Dock=DockStyle.Fill};canvas.SetWaves(new[]{new Segment{Name="长轴",Shape="正弦",Mode=ControlMode.Position,Duration=3600,Frequency=.5,Amplitude=180}},false);longChart.Controls.Add(canvas);longChart.Show();Application.DoEvents();using(var bmp=new Bitmap(canvas.Width,canvas.Height)){canvas.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"long-angle.png"));int hits=0;for(int y=24;y<bmp.Height-8;y+=3)for(int x=96;x<bmp.Width-16;x+=3){var c=bmp.GetPixel(x,y);if(c.B>150&&c.B>c.R&&c.G<140)hits++;}Check(hits>20,"long angle wave must stay visible");}longChart.Close();}
try {
    ThermalChecks.Run(dir); ReleaseChecks.Run(dir); InteractionChecks.Run(dir); DiagnosticChecks.Run(dir); MotionChecks.Run(); G474Checks.Run(dir); TrialChecks.Run(dir); RevisionChecks.Run(dir); MixedPositionChecks.Run(dir); TimelineChecks.Run(dir);
    ExecutionRefactorChecks.Run(dir);
    BoardProtocolChecks.Run(args[1]);
    VirtualBoardChecks.Run();
    BoardIntegrationChecks.Run(dir);
    ThreeInOneChecks.Run();
    H723Checks.Run(); BoardActivityChecks.Run(); H723TrialChecks.Run(dir); TrialPlanChecks.Run();
}
catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); Console.Error.WriteLine(error.StackTrace); Environment.Exit(1); }
Console.WriteLine("PASS: infinite-tail execution, cancellation, XML, unreachable segment, unit conversion, UI render");
}
}
}
