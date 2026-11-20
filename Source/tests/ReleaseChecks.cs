using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
namespace MotorWorkbench {
internal static class ReleaseChecks {
 static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
 static T Field<T>(object o,string n){return (T)o.GetType().GetField(n,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(o);}
 public static void Run(string dir){
 var saved=SettingsStore.Current;try{
 SettingsStore.Current=new WorkbenchSettings();
 var s=SettingsStore.Current.Copy();s.MaxCurrent=12;s.SpeedAction=MonitorAction.告警;s.ControlTimeout=220;SettingsStore.Save(Path.Combine(dir,"profile.xml"),s);var loaded=SettingsStore.Read(Path.Combine(dir,"profile.xml"));Check(loaded.MaxCurrent==12&&loaded.ControlTimeout==220&&loaded.SpeedAction==MonitorAction.告警,"profile roundtrip");
 var longWave=new Segment{Name="long",Mode=ControlMode.Current,Shape="恒值",Duration=86400,Offset=5};
 var start=System.Diagnostics.Stopwatch.StartNew();var points=QueueProgram.Prepare(new[]{longWave},false,true).Take(3).ToArray();Check(points.Length==3&&start.ElapsedMilliseconds<1000,"long plans must remain lazy");
 SettingsStore.Current.MaxCurrent=2;bool blocked=false;try{QueueProgram.Prepare(new[]{longWave},false,true);}catch(InvalidOperationException){blocked=true;}Check(blocked,"configured current range");SettingsStore.Current.MaxCurrent=0;
 bool warning=false;SettingsStore.Check(MonitorAction.告警,true,"test",t=>warning=true);Check(warning,"monitor warning");blocked=false;try{SettingsStore.Check(MonitorAction.停止,true,"test",t=>{});}catch(InvalidOperationException){blocked=true;}Check(blocked,"monitor stop");
 using(var editor=new WaveEditor(new Segment{Name="linked",Mode=ControlMode.Position,Shape="正弦",Frequency=.5,Duration=10,Amplitude=180})){
 editor.Show();Application.DoEvents();Field<NumericUpDown>(editor,"frequency").Value=.25m;Check(Field<NumericUpDown>(editor,"period").Value==4,"frequency drives period");Field<ComboBox>(editor,"timing").SelectedIndex=2;Field<NumericUpDown>(editor,"cycles").Value=5;
 var w=(Segment)editor.GetType().GetMethod("Build",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(editor,null);Check(w.Duration==20&&w.Cycles==5,"cycles drives duration");QueueProgram.Save(Path.Combine(dir,"linked.xml"),new[]{w},false);bool repeat;var r=QueueProgram.Load(Path.Combine(dir,"linked.xml"),out repeat)[0];Check(r.TimingMode=="按周期数"&&r.Cycles==5&&r.ServoCurrent==w.ServoCurrent,"new recipe metadata");editor.Close();}
 var p=new Segment{Name="precision",Mode=ControlMode.Position,Shape="恒值",Duration=.1,Offset=.00123};Check(Math.Abs(WaveRunner.Plan(new[]{p}).First().Target-.00123)<1e-10,"position precision");
 Check(SettingsStore.Time(90061.25).StartsWith("25:01:01"),"elapsed over 24 hours");
 // Atomic overwrite must preserve the new complete profile.
s.MaxCurrent=9;SettingsStore.Save(Path.Combine(dir,"profile.xml"),s);Check(SettingsStore.Read(Path.Combine(dir,"profile.xml")).MaxCurrent==9,"profile atomic overwrite");
SettingsStore.Current.LogDirectory="relative-logs";Check(SettingsStore.Logs==Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"relative-logs"),"portable relative log directory");SettingsStore.Current.LogDirectory="";
var log=new StringWriter();var slow=new DelayedLink();SettingsStore.Current.LateAction=MonitorAction.告警;SettingsStore.Current.LateMilliseconds=30;
var wlate=new Segment{Name="late",Mode=ControlMode.Current,Shape="恒值",Duration=.3,Offset=.1};
string outcome=QueueProgram.Execute(new[]{wlate},QueueProgram.Prepare(new[]{wlate},false,true),false,slow,1,System.Threading.CancellationToken.None,System.Diagnostics.Stopwatch.StartNew(),log,t=>{});
var skipped=log.ToString().Split('\n').Where(l=>l.Contains(",skipped_late,")).ToArray();Check(skipped.Length>0&&skipped.All(l=>l.Split(',')[11]==""),"skipped samples cannot inherit dispatch time");Check(outcome.StartsWith("完成"),"late warning policy completes");
// 5 ms trial mode skips >10 ms stale samples without stopping until LateMilliseconds is exceeded.
SettingsStore.Current.LateAction=MonitorAction.停止;SettingsStore.Current.LateMilliseconds=250;SettingsStore.Current.LateCount=3;
var fastDoc=new TrialDocument();var fastBlk=new TrialBlock();fastBlk.Steps.Add(new Segment{Name="5ms",Mode=ControlMode.Current,Shape="恒值",Duration=.06,Offset=.1});fastDoc.Blocks.Add(fastBlk);
var fastSched=fastDoc.Compile(true);var fastLog=new StringWriter();
var fastOutcome=QueueProgram.Execute(fastSched.Waves,fastSched.Plan(),false,new DelayedLink(25,2),1,System.Threading.CancellationToken.None,System.Diagnostics.Stopwatch.StartNew(),fastLog,t=>{},null,fastSched);
Check(fastOutcome.StartsWith("完成")&&fastLog.ToString().Contains(",skipped_late,"),"5 ms skips >10 ms without stopping under 250 ms stop threshold");
Console.WriteLine("PASS: profile persistence, configurable limits, monitor policies, lazy 24-hour plan, frequency/cycles linkage, v3 recipe, position precision and long timer");
 }finally{SettingsStore.Current=saved;}
 }
 private sealed class DelayedLink:ICanLink {
  int calls;readonly int delayMs,delayAt;
  public DelayedLink(int delayMs=130,int delayAt=1){this.delayMs=delayMs;this.delayAt=delayAt;}
  public CanFrame Query(CanFrame request,Func<CanFrame,bool> matches,Action<string> trace,int timeout){trace("TX simulated");if(request.Data[0]==0xe0){var q=request.Data[1]==28?new CanFrame(1,0xa0,28,0xfe,0xd4,1,0x2c):new CanFrame(1,0xa0,request.Data[1],0,0,0,0);if(!matches(q))throw new Exception("bad fake query");return q;}if(++calls==delayAt)System.Threading.Thread.Sleep(delayMs);var r=new CanFrame(request.Id,0x20,0,0,0x80,0,0,100,100);if(!matches(r))throw new Exception("bad fake reply");return r;}
 }
}
}
