using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
namespace MotorWorkbench {
internal static class RevisionChecks {
static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
static bool Near(double a,double b){return Math.Abs(a-b)<1e-5;}
public static void Run(string dir){
    // Manual 9.1.2 / 9.1.3 examples, independent of our decoder.
    Check(BitConverter.ToString(Encos.Position(1,0,50,10).Data)=="20-00-00-00-00-7D-01-91","manual position fixture");
    Check(BitConverter.ToString(Encos.Velocity(1,50,10).Data)=="41-42-48-00-00-00-64","manual speed fixture");
    Check(BitConverter.ToString(Encos.Velocity(1,50,10,true).Data)=="43-42-48-00-00-00-64","velocity type 3 command fixture");
    var reader=new PacketReader();foreach(byte b in new byte[]{0xAA,0,1,0x0B,0xA3,1,0x46,0x6D,0x8D,0xE3,0x7D})reader.Add(b);
    CanFrame frame;Check(reader.TryRead(out frame,s=>{})&&frame.Id==1,"captured fault checksum");
    bool fault=false;try{Encos.Value(frame);}catch(IOException e){fault=e.Message.Contains("母线过压 (3)")&&e.Message.Contains("A3-01");}Check(fault,"captured query fault is not a UI limit");
    using(var editor=new TrialSegmentEditor()){
        editor.LoadWave(new Segment{Name="test",Mode=ControlMode.Current,Shape="正弦",Offset=0,Amplitude=.2,Frequency=.5,Duration=2});
        editor.mode.SelectedIndex=2;var w=editor.Build();Check(w.Offset==360&&w.Amplitude==-360&&w.MotionCurve=="直接给定","signed defaults");
        Check(editor.positionAction.Items.Count==2,"two position constraints");
        editor.first.Value=720;editor.second.Value=-360;editor.positionAction.SelectedIndex=1;editor.trajectory.SelectedValue="正弦往返";editor.current.Value=1.3m;
        w=editor.Build();var doc=new TrialDocument();var group=new TrialBlock();group.Steps.Add(w);doc.Blocks.Add(group);
        Check(w.Action==StepAction.PositionTimed&&w.Offset==720&&w.Amplitude==-360,"changing the trajectory shape preserves the travel and constraint");
        Check(doc.Compile(true).Waves[0].ServoCurrent==1.3,"timed current not overwritten");
        editor.noCurrent.Checked=true;w=editor.Build();group.Steps[0]=w;
        bool blocked=false;try{doc.Compile(true);}catch(InvalidOperationException e){blocked=e.Message.Contains("电机允许电流");}Check(blocked,"no imaginary unlimited default");
        editor.motorCurrent.Value=3;w=editor.Build();group.Steps[0]=w;
        var planned=doc.Compile(true).Waves[0];Check(planned.EffectiveCurrent==3,"explicit motor current ceiling");
        string path=Path.Combine(dir,"v130.xml");doc.Save(path);var loaded=TrialDocument.Load(path).Blocks[0].Steps[0];
        Check(loaded.UseMotorCurrentLimit&&loaded.EffectiveCurrent==3&&loaded.MotionCurve=="平滑正弦","new options round trip");
        editor.LoadWave(loaded);
        Check(Convert.ToString(editor.trajectory.SelectedValue)=="正弦往返"&&
            Convert.ToString(editor.positionAction.SelectedValue)=="到时换向"&&editor.Build().Action==StepAction.PositionTimed,
            "existing timed recipe opens with the matching trajectory and constraint");
        var transport=new FaultLink();var trace=new StringWriter();var hw=doc.Compile(true);
        string outcome=QueueProgram.Execute(hw.Waves,hw.Plan(),false,transport,1,CancellationToken.None,Stopwatch.StartNew(),trace,t=>{},null,hw);
        Check(transport.Current==3&&transport.Speed==Encos.PositionCommandRpm&&outcome.Contains("母线过压")&&trace.ToString().Contains(",fault,")&&trace.ToString().Contains("RX fixture fault"),"current ceiling and uncapped position speed reach transport");
        var samples=doc.Compile(false).Plan(true).ToArray();
        Check(Near(samples[0].Target,0)&&Near(samples.First(s=>s.Leg==0&&Near(s.LocalTime,1)).Target,360)&&Near(samples.Last().Target,360),"smooth pair endpoints and midpoint");
        Check(samples.Any(s=>s.Leg==1&&s.Target>360&&s.Target<720),"reverse interpolates not jumps");
        var preview=TrialMotion.Preview(w);Check(Near(preview[0].At(1),360)&&Near(preview[1].At(2),360),"preview agrees with transmitted interpolation");
        editor.positionAction.SelectedIndex=0;
        var adaptive=editor.Build();adaptive.Offset=36;adaptive.Amplitude=-18;adaptive.ArrivalTimeout=10;
        Check(adaptive.MotionCurve=="平滑正弦" && Near(adaptive.Duration,4) &&
            Near(TrialMotion.LegDuration(adaptive,0),2),"arrival editor preserves the selected trajectory and leg times");
        double firstEnd=0;bool passedMidpoint=false;
        foreach(var point in TrialMotion.Plan(adaptive,0,0,1,"test",SettingsStore.Current,false)) {
            if(point.Leg==1){Check(Near(point.Target,36),"reverse starts from the confirmed endpoint");break;}
            firstEnd=point.LocalTime;
            if(Near(firstEnd,1))passedMidpoint=Near(point.Target,18);
            if(firstEnd>=2)Check(Near(point.Target,36),"hold the endpoint while waiting");
            point.Measured=firstEnd>=2&&firstEnd<2.3?32:point.Target;point.Speed=0;point.FeedbackTime=point.PlannedTime;
        }
        Check(passedMidpoint&&firstEnd>=2.3+SettingsStore.Current.StableSeconds-.005,"follow the curve and wait for stable endpoint feedback");
        editor.firstLeg.Value=1.25m;editor.secondLeg.Value=3.5m;
        editor.positionAction.SelectedIndex=1;
        w=editor.Build();
        Check(w.Action==StepAction.PositionTimed&&Near(w.Duration,4.75)&&Near(w.FirstLegSeconds,1.25),
            "changing the reversing condition keeps the explicitly entered leg durations");
        editor.trajectory.SelectedValue="直接给定往返";
        Check(Near(editor.Build().Duration,4.75),"legacy direct timed pairs keep their two leg durations");
        editor.positionAction.SelectedIndex=0;
        Check(!editor.firstLeg.Visible&&!editor.secondLeg.Visible,"direct arrival does not ask for curve duration");
        editor.trajectory.SelectedValue="线性往返";
        Check(editor.firstLeg.Visible&&editor.secondLeg.Visible&&Near(editor.Build().Duration,4.75),
            "shaped arrival restores both leg durations");
        editor.trajectory.SelectedValue="单段波形";editor.shape.SelectedValue="三角";w=editor.Build();
        Check(w.Action==StepAction.Wave&&w.Shape=="三角"&&!editor.positionAction.Visible,"custom angle wave has no separate reversing condition");
        var editPtsBtn=(WorkbenchButton)typeof(TrialSegmentEditor).GetField("editPointsButton",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(editor);
        Check(editPtsBtn.Enabled,"edit points button enables immediately on draft Wave switch");
        editor.mode.SelectedIndex=3;w=editor.Build();Check(w.Shape=="正弦"&&w.At(.5)==10&&w.At(1.5)==-10,"signed speed defaults and shapes");
        editor.speedAction.SelectedIndex=1;
        editor.holdSpeed.Value=35;editor.holdSeconds.Value=2.5m;
        Check(editor.Build().Action==StepAction.SpeedHold&&editor.Build().Offset==35&&editor.Build().Duration==2.5&&!editor.shape.Visible,
            "speed hold uses its own target and time");
        editor.speedAction.SelectedIndex=0;
        Check(editor.Build().Shape=="正弦"&&editor.Build().At(.5)==10,"returning to timed speed keeps the waveform");
        editor.speedAction.SelectedIndex=1;
        Check(editor.Build().Offset==35&&editor.Build().Duration==2.5,"returning to hold keeps the hold inputs");
        editor.LoadWave(new Segment{Name="电流",Mode=ControlMode.Current,Shape="正弦",Amplitude=.2,Frequency=.5,Duration=2});
        Check(!editor.trajectory.Visible&&!editor.positionAction.Visible&&editor.Build().Mode==ControlMode.Current&&
            Near(editor.Build().At(.5),.2),"current wave keeps its controls and setpoints");
        Check(!editor.phase.Visible&&!editor.advanced.Checked,"ordinary phase is collapsed");
        editor.LoadWave(new Segment{Mode=ControlMode.Position,Shape="正弦",Amplitude=30,Frequency=.5,Duration=2,PhaseDegrees=90,PositionCycles=3});
        Check(Convert.ToString(editor.trajectory.SelectedValue)=="单段波形"&&editor.Build().At(0)==30,
            "original phased position sine remains a timed custom waveform");
        Check(editor.advanced.Checked&&editor.phase.Visible&&editor.angleCycles.Visible&&!editor.Dirty,"nondefault advanced values are visible on load");
        editor.advanced.Checked=false;
        Check(editor.Build().PhaseDegrees==90&&editor.Build().PositionCycles==3&&!editor.Dirty,"collapsing advanced settings preserves recipe and clean state");
        editor.trajectory.SelectedValue="正弦往返";
        editor.trajectory.SelectedValue="单段波形";
        Check(editor.Build().Shape=="正弦"&&editor.Build().PhaseDegrees==90&&editor.Build().At(0)==30,
            "switching to a pair and back preserves the custom wave");
        editor.mode.SelectedIndex=(int)ControlMode.Current;
        Check(Convert.ToString(editor.shape.SelectedValue)=="恒值"&&!editor.advanced.Checked&&!editor.phase.Visible,
            "switching mode to current resets shape and advanced toggle cleanly");
        editor.LoadWave(new Segment{Mode=ControlMode.Position,Shape="CSV",Times=new[]{0.0,1.0},Values=new[]{2.0,5.0},Duration=1});
        Check(editor.Build().Shape=="CSV"&&editor.Build().At(.5)==3.5&&editor.trajectory.Visible&&editor.mode.Enabled,
            "imported position points retain their data, custom trajectory label, and allow mode switching");
        editor.mode.SelectedIndex=(int)ControlMode.Current;
        Check(editor.Build().Shape=="CSV"&&editor.Build().Mode==ControlMode.Current&&editor.Build().At(.5)==3.5,
            "CSV wave preserves points when switching control mode");
        editor.LoadWave(new Segment{Mode=ControlMode.Current,Shape="恒值",Duration=1});
        Check(editor.shape.Items.Count==6&&!editor.trajectory.Visible,"analytic waveforms no longer offer an empty CSV shape");
        QueueProgram.ValidateQueue(new[]{new Segment{Name="5ms",Mode=ControlMode.Current,Shape="恒值",Duration=.005,Offset=0}},false,trial:true);
        var prevProfile=SettingsStore.Current.Copy();
        try{
            SettingsStore.Current.UseType3CurrentFeedback=true;SettingsStore.Current.TemperatureAction=MonitorAction.告警;
            var warnDoc=new TrialDocument();var warnBlk=new TrialBlock();warnBlk.Steps.Add(new Segment{Name="c",Mode=ControlMode.Current,Shape="恒值",Duration=1});warnDoc.Blocks.Add(warnBlk);
            Check(warnDoc.Compile(true).Warnings.Any(m=>m.Contains("类型 1")),"type 3 fallback warns when temperature monitor is enabled");
        }finally{SettingsStore.Current=prevProfile;}
    }
    var d=new TrialDocument();var b1=new TrialBlock();var sine=new Segment{Name="长正弦",Mode=ControlMode.Current,Shape="正弦",Frequency=.5,Duration=120,Amplitude=2};b1.Steps.Add(sine);d.Blocks.Add(b1);
    var trend = new CurrentTrend();
    trend.Add(0, 1);
    trend.Add(.005, -6);
    trend.Add(.010, 2);
    trend.Add(.015, null);
    trend.Add(.020, 1);
    Check(trend.Buckets.Count==2 && Near(trend.Buckets[0].Average,-1) &&
        Near(trend.Buckets[0].Low,-6) && Near(trend.Buckets[0].High,2) && trend.Buckets[1].GapBefore,
        "current trend preserves raw peaks and splits at missing feedback");
    using(var f=new Form{Size=new Size(1100,700),Font=new Font("Microsoft YaHei UI",10)})using(var chart=new TrialRunView()){
        f.Controls.Add(chart);chart.Start(d.Compile(false),true);chart.view.SelectedIndex=1;f.Show();Application.DoEvents();
        for(int i=0;i<=1200;i++)chart.Add(new RunProgress{Segment=1,Round=1,SegmentTime=i*.05,Target=sine.At(i*.05),Measured=sine.At(i*.05-.03)*.9,Leg=-1});
        Check(chart.ViewStart==0&&chart.ViewSpan==120&&chart.HistoryCount==1201,"overview retains many cycles");
        using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"runtime-overview-v130.png"));}
        chart.view.SelectedIndex=2;chart.window.SelectedIndex=2;Check(chart.ViewSpan==60&&chart.ViewStart>0,"continuous scrolling window");
        using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(dir,"runtime-follow-v130.png"));}
        var bar=chart.Controls.OfType<FlowLayoutPanel>().Single();var buttons=bar.Controls.OfType<WorkbenchButton>().ToArray();
        var follow=buttons[0];var currentDisplay=buttons[1];
        Check(currentDisplay.Visible&&currentDisplay.Text=="查看原始点","live current defaults to trend");
        currentDisplay.PerformClick();
        Check(currentDisplay.Text=="查看趋势"&&chart.HistoryCount==1201,"raw-current switch keeps all history");
        currentDisplay.PerformClick();
        follow.PerformClick();double frozen=chart.ViewStart;
        chart.Add(new RunProgress{Segment=1,Round=1,SegmentTime=80,Target=1,Leg=-1});Check(chart.Paused&&chart.ViewStart==frozen,"pause freezes viewport only");
        follow.PerformClick();Check(!chart.Paused&&chart.ViewStart>frozen,"resume follows newest sample");
        // Changing leg must not remove first leg history.
        chart.Add(new RunProgress{Segment=1,Round=1,Leg=1,SegmentTime=80.05,Target=0});Check(chart.HistoryCount==1203,"reversal retains prior trace");
        var velDoc=new TrialDocument();var velBlk=new TrialBlock();velBlk.Steps.Add(new Segment{Name="稳速",Mode=ControlMode.Velocity,Shape="恒值",Offset=30,Duration=1});velDoc.Blocks.Add(velBlk);
        chart.Start(velDoc.Compile(false),true);
        chart.Add(new RunProgress{Segment=1,Round=1,SegmentTime=0,Target=30,Measured=29.5,Leg=-1,CurrentReplyType=3});
        Check(currentDisplay.Visible&&currentDisplay.Text=="查看原始点"&&buttons[2].Text=="隐藏极值","live velocity defaults to 50 ms trend and shows extrema toggle");
        Check(new WorkbenchSettings().UseType3VelocityFeedback && !new WorkbenchSettings().UseType3CurrentFeedback,"velocity defaults to type 3 while current keeps type 1");
        using(var ed=new TrialSegmentEditor()){
            ed.LoadWave(new Segment{Name="hold0",Mode=ControlMode.Velocity,Action=StepAction.SpeedHold,Shape="恒值",Offset=30,Duration=5,ArrivalTimeout=0});
            Check(ed.Build().ArrivalTimeout==0,"speed hold supports 0 arrival timeout for unlimited wait");
        }
        f.Close();
    }
    Console.WriteLine("PASS: manual protocol fixtures, captured fault, shape controls, signed defaults, effective ceilings, XML, shaped reversal and broad runtime viewport");
}
sealed class FaultLink:ICanLink {
    public double Current,Speed;
    public CanFrame Query(CanFrame request,Func<CanFrame,bool> matches,Action<string> trace,int timeout){
        trace("TX fixture");CanFrame reply;
        if(request.Data[0]==0xE0)reply=new CanFrame(1,0xA0,request.Data[1],0x41,0xF0,0,0);
        else {if(request.Data.Length==8){ulong bits=0;foreach(byte v in request.Data)bits=(bits<<8)|v;Current=((bits>>2)&4095)/10.0;Speed=((bits>>14)&32767)/10.0;}reply=new CanFrame(1,0x23,0,0,0,0,0,100,100);trace("RX fixture fault");}
        Check(matches(reply),"fault fixture matches request");return reply;
    }
}
}
}
