using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
namespace MotorWorkbench {
internal static class TimelineChecks {
static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
static void Page(double now,double duration,double start,double width){double a,b;TrialRunView.PageRange(now,duration,out a,out b);Check(Math.Abs(a-start)<1e-7&&Math.Abs(b-width)<1e-7,"page at "+now+" / "+duration);}
static Segment Wave(string name,double duration){return new Segment{Name=name,Mode=ControlMode.Current,Shape="正弦",Amplitude=1,Frequency=.125,Duration=duration};}
public static void Run(string dir){
    Page(0,30,0,30);Page(30,30,0,30);Page(39.95,95,0,40);Page(40,95,40,40);Page(79.95,95,40,40);Page(80,95,80,15);Page(95,95,80,15);
    Page(40.01,40.01,40,.01);Page(40,40,0,40);Page(80,80,40,40);Page(40,double.PositiveInfinity,40,40);Page(120,double.PositiveInfinity,120,40);
    var d=new TrialDocument();var group=new TrialBlock{Repeat=TrialRepeat.Count,Count=2};group.Steps.Add(Wave("A",10));group.Steps.Add(Wave("B",20));d.Blocks.Add(group);
    var last=new TrialBlock();last.Steps.Add(Wave("C",5));d.Blocks.Add(last);
    using(var time=new TrialTimeline()){
        time.Start(d.Compile(false));Check(time.HasKnownDuration,"finite known total");
        Check(time.SegmentAt(0)==0&&time.SegmentAt(10)==1&&time.SegmentAt(30)==0&&time.SegmentAt(40)==1&&time.SegmentAt(60)==2&&time.SegmentAt(65)==2,"timeline order includes repeated groups and exact endpoint");
        time.Add(new RunProgress{Segment=2,Round=1,Planned=20,Elapsed=20.8});time.UpdateClock(21.4);Check(Math.Abs(time.Fraction-20.0/65)<1e-8&&time.ElapsedSeconds==21.4,"planned progress differs from real clock");
        time.Add(new RunProgress{Segment=1,Round=2,Planned=30,Elapsed=31});Check(time.ElapsedSeconds==31,"clock never resets at repeat");
        time.End("手动停止");time.UpdateClock(100);Check(time.ElapsedSeconds==31&&time.Fraction<1,"stop freezes timer without claiming complete");
        group.Repeat=TrialRepeat.Forever;d.Blocks.RemoveAt(1);time.Start(d.Compile(false));Check(!time.HasKnownDuration,"infinite progress has no false percentage");
        group.Repeat=TrialRepeat.Once;group.Steps[0]=new Segment{Name="到位",Mode=ControlMode.Position,Shape="恒值",Action=StepAction.PositionArrival,Offset=360,Amplitude=-360,Duration=60};
        time.Start(d.Compile(false));Check(!time.HasKnownDuration,"arrival timeout is not planned duration");
    }
    var program=new TrialDocument();var block=new TrialBlock();block.Steps.Add(Wave("正弦 95 秒",95));block.Steps.Add(Wave("第二段 25 秒",25));program.Blocks.Add(block);
    using(var f=new Form{Size=new Size(1040,700),Font=new Font("Microsoft YaHei UI",10)})using(var chart=new TrialRunView()){
        f.Controls.Add(chart);chart.Start(program.Compile(false),false);f.Show();Application.DoEvents();
        for(int i=0;i<=1040;i++)chart.Add(new RunProgress{Segment=1,Round=1,SegmentTime=i*.05,Planned=i*.05,Elapsed=i*.05+.2,Target=block.Steps[0].At(i*.05),Leg=-1});
        chart.UpdateClock(52.3);Check(chart.ViewStart==40&&chart.ViewSpan==40&&chart.timeline.ElapsedSeconds==52.3,"default paging and independent timer");
        using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"runtime-pages-v140.png"));}
        chart.Add(new RunProgress{Segment=1,Round=1,SegmentTime=83,Planned=83,Elapsed=83.3,Target=block.Steps[0].At(83),Leg=-1});Check(chart.ViewStart==80&&chart.ViewSpan==15,"short final page");
        chart.Add(new RunProgress{Segment=2,Round=1,SegmentTime=0,Planned=95,Elapsed=95.2,Target=0,Leg=-1});Check(chart.ViewStart==0&&chart.ViewSpan==25&&chart.timeline.ElapsedSeconds==95.2&&chart.timeline.Fraction>.79,"next segment resets chart but not overall timeline");
        using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"runtime-next-segment-v140.png"));}
        chart.End("完成");Check(chart.timeline.Fraction==1,"successful completion fills timeline");f.Close();
    }
    var clippedDocument=new TrialDocument();
    var clippedBlock=new TrialBlock{Repeat=TrialRepeat.Duration,Seconds=.075};
    clippedBlock.Steps.Add(Wave("组合限时",95));
    clippedDocument.Blocks.Add(clippedBlock);
    var clipped=clippedDocument.Compile(false);
    using(var chart=new TrialRunView())using(var log=new StringWriter()){
        chart.Start(clipped,false);
        var result=QueueProgram.Execute(clipped.Waves,clipped.Plan(),false,null,1,
            System.Threading.CancellationToken.None,System.Diagnostics.Stopwatch.StartNew(),log,
            message=>{},chart.Add,clipped);
        Check(result.StartsWith("完成")&&Math.Abs(chart.ViewSpan-.075)<1e-8,
            "terminal chart must use actual group cutoff, including the terminal progress event");
    }
    Check(TrialTimeline.SegmentColor(0)!=TrialTimeline.SegmentColor(1),"segments have stable distinct colors");
    Console.WriteLine("PASS: 40s paging boundaries, partial pages, colored repeated timeline, actual timer and unknown-duration state");
}
}
}
