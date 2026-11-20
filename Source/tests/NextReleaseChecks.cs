using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal static class NextReleaseChecks
    {
        private static void Check(bool condition,string message)
        {
            if(!condition)throw new InvalidOperationException(message);
        }

        public static void Run(string dir)
        {
            var saved=SettingsStore.Current;
            SettingsStore.Current=new WorkbenchSettings{StableSeconds=.05,ArrivalDegrees=1,SpeedTolerance=.5};
            try {
                Check(SettingsStore.Current.ServoCurrent==2,"new servo current default");
                var document=new TrialDocument();var block=new TrialBlock{Name="组合 A"};document.Blocks.Add(block);
                block.Steps.Add(new Segment{Name="未选",Shape="恒值",Included=false,Duration=.1,Offset=.1,Mode=ControlMode.Current});
                block.Steps.Add(new Segment{Name="两段换向",Shape="恒值",Mode=ControlMode.Position,Action=StepAction.PositionArrival,
                    Offset=720,Amplitude=-360,Duration=2,ServoCurrent=1.7,ArrivalTimeout=1});
                var plan=document.Compile(true,true);
                Check(plan.Waves.Length==1&&document.Compile(false).Waves.Length==2,"selected run leaves entire recipe intact");
                string recipe=Path.Combine(dir,"release-trial.xml");document.Save(recipe);
                var restored=TrialDocument.Load(recipe);
                Check(!restored.Blocks[0].Steps[0].Included&&restored.Blocks[0].Steps[1].Amplitude==-360&&restored.Blocks[0].Steps[1].ServoCurrent==1.7,"XML restores signed turns, selections and current override");
                string workspace=Path.Combine(dir,"release-workspace.xml");
                new TrialWorkspace{Document=document,RecipePath=recipe,Row=2,LogPath="last.csv",Running=true}.Save(workspace);
                var cache=TrialWorkspace.Load(workspace);
                Check(cache.Running&&cache.Row==2&&cache.LogPath=="last.csv"&&cache.Document.Compile(false,true).Waves.Length==1,"workspace restores selection and interruption");
                document.Blocks[0].Steps.Add(new Segment{Name="依赖前段",Shape="恒值",Mode=ControlMode.Position,JoinPrevious=true,Duration=.1});
                block.Steps[1].Included=false;
                bool refused=false;try{document.Compile(false,true);}catch(ArgumentException error){refused=error.Message.Contains("接续未选中");}
                Check(refused,"don't reconnect a selected segment to the wrong predecessor");
                block.Steps.RemoveAt(2);block.Steps[1].Included=true;

                var link=new MotionLink{ReachAngle=true};
                string csv,outcome=Play(plan,link,out csv);
                Check(outcome.StartsWith("完成")&&link.Stopped&&link.Positions.First()==750&&link.Positions.Last()==390,"position pair sends cumulative absolute targets and stops");
                Check(link.Positions.TakeWhile(angle=>angle==750).Count()>=3&&link.SpeedLimits.All(v=>v==Encos.PositionCommandRpm),"switch waits for fresh stable feedback and does not cap position speed");
                var timed=block.Steps[1];timed.Action=StepAction.PositionTimed;timed.Duration=.4;timed.FirstLegSeconds=.2;
                plan=document.Compile(true,true);link=new MotionLink();outcome=Play(plan,link,out csv);
                Check(outcome.Contains("双段角度达标 0")&&csv.Contains("角度未到位")&&link.Positions.Last()==390&&link.Stopped,"timed pair warns and switches even without arrival");
                Check(outcome.Contains("角度未全部达标")&&outcome.Contains("轴已确认停稳")&&
                    csv.Contains(",execution_result,")&&csv.Contains(",tracking_result,")&&csv.Contains(",stop_result,"),
                    "run summary distinguishes the schedule, tracking, zero-current acknowledgment and standstill");
                link = new MotionLink { MissingRestSpeed = true };
                outcome = Play(plan, link, out csv);
                Check(outcome.Contains("零电流已回包")&&outcome.Contains("轴停稳未确认（只读反馈失败"),
                    "a missing rest-speed response preserves the zero-current acknowledgement");

                link = new MotionLink { JumpAtRead = 2 };
                outcome = Play(plan, link, out csv);
                Check(outcome.Contains("累计角度跳变") && link.Positions.Count == 0,
                    "an inconsistent starting angle must prevent the first position command");
                link = new MotionLink { JumpAtRead = 3 };
                outcome = Play(plan, link, out csv);
                Check(outcome.Contains("累计角度跳变") && link.Positions.Count == 1 && link.Stopped
                    && csv.Contains("RX before-jump") && csv.Contains("RX after-jump"),
                    "a jump during movement aborts, logs both frames, and releases with zero current");

                timed.PositionCycles=3;
                timed.MotionCurve="平滑正弦";
                plan=document.Compile(true,true);
                Check(Math.Abs(plan.Duration-1.2)<1e-8,"timed segment duration multiplies by its own cycles");
                var progress=new List<RunProgress>();
                link=new MotionLink{ReachAngle=true};outcome=Play(plan,link,out csv,progress.Add);
                Check(outcome.StartsWith("完成")&&link.Positions.Last()==1110&&link.Stopped,
                    "timed cycles preserve the commanded coordinate: "+outcome);
                var timedPoints=plan.Plan().ToArray();
                Check(timedPoints.Length==241 && timedPoints.Count(point=>point.Checkpoint)==6 &&
                    timedPoints.Zip(timedPoints.Skip(1),(a,b)=>Math.Abs(b.PlannedTime-a.PlannedTime-.005)<1e-8).All(ok=>ok),
                    "shaped 5 ms legs and cycles each send their shared endpoint only once");
                link=new MotionLink();outcome=Play(plan,link,out csv);
                Check(outcome.StartsWith("完成")&&link.Positions.Last()==1110,
                    "the next timed cycle uses the prior planned endpoint even when measured feedback stays at the initial angle");
                Check(progress.All(point=>point.Round==1&&point.Segment==1)
                    &&Math.Abs(progress.Last().SegmentTime-1.2)<1e-8
                    &&Math.Abs(progress.Last().Target-1080)<.01,
                    "runtime clock and cumulative chart stay within one segment");
                var sine = new Segment { Name="连续正弦", Mode=ControlMode.Position, Shape="正弦",
                    Offset=25, Amplitude=90, Frequency=2, Duration=.2 };
                block.Steps.Add(sine);
                link=new MotionLink{ReachAngle=true};progress.Clear();
                outcome=Play(document.Compile(true,true),link,out csv,progress.Add);
                var sineFirst=progress.First(point=>point.Segment==2);
                int boundary=progress.FindIndex(point=>point.Segment==2);
                Check(outcome.StartsWith("完成")&&sineFirst.HasSentTarget&&Math.Abs(sineFirst.Target-25)<.001&&
                    progress.Skip(boundary).Any(point=>point.HasSentTarget&&point.Target>25.1)&&
                    Math.Abs(link.Positions.Last()-(1110+sine.At(sine.Duration)-sine.At(0)))<.001,
                    "the following sine starts at the pair's last sent absolute angle and keeps its local coordinates: "+outcome);
                SettingsStore.Current.MaxTravel=1100;
                timed.PositionCycles=2;
                sine.Amplitude=450;
                link=new MotionLink{ReachAngle=true};
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.Contains("累计目标超出配置的相对行程")&&link.Stopped
                    &&link.Positions.All(angle=>Math.Abs(angle-30)<=1100),
                    "translated position targets still respect travel measured from the trial origin");
                SettingsStore.Current.MaxTravel=0;
                block.Steps.Remove(sine);
                using(var timeline=new TrialTimeline()){
                    timeline.Start(document.Compile(false));
                    Check(timeline.SegmentAt(.6)==1&&timeline.SegmentAt(1.29)==1,
                        "timeline includes all segment cycles");
                }
                timed.PositionCycles=1;

                timed.Action=StepAction.PositionArrival;timed.ArrivalTimeout=.15;timed.MotionCurve="直接给定";
                plan=document.Compile(true,true);link=new MotionLink();outcome=Play(plan,link,out csv);
                Check(outcome.Contains("未到位")&&link.Stopped&&link.Positions.All(value=>value==750),"missed arrival never advances to the reverse target");

                var speed=new Segment{Name="转速保持",Shape="恒值",Mode=ControlMode.Velocity,Action=StepAction.SpeedHold,Offset=10,Duration=.15,ArrivalTimeout=.8};
                block.Steps[1]=speed;link=new MotionLink{ReachSpeed=true};outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&csv.Contains("等待到速")&&csv.Contains("保持中")&&link.Stopped&&link.SpeedCommands>=6,"hold clock starts after stable speed feedback");
                speed.Offset=50;speed.ArrivalTimeout=.35;
                link=new MotionLink{SpeedSequence=new[]{49.4,50.8,50.2,48.5}};
                SettingsStore.Current.SpeedTolerance=1;
                SettingsStore.Current.StableSeconds=.15;
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.Contains("未到速")&&outcome.Contains("最长连续达标")&&outcome.Contains("容差 ±1 rpm")&&link.Stopped,
                    "brief crossings of the tolerance band time out and explain the stability criterion");
                // After speed stabilizes, a brief ripple should not reset the entire hold timer.
                speed.Offset=30;speed.Duration=.2;speed.ArrivalTimeout=.5;
                var holdSeq=new List<double>();
                for(int i=0;i<36;i++)holdSeq.Add(30);
                holdSeq.AddRange(new[]{28.5,28.5});
                for(int i=0;i<30;i++)holdSeq.Add(30);
                link=new MotionLink{SpeedSequence=holdSeq.ToArray()};
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&csv.Contains("保持中")&&csv.Contains("保持中（转速波动）")&&link.Stopped,
                    "speed hold completes without resetting hold timer on transient ripples");
                // Sustained stall after reaching speed must still abort the hold.
                speed.Offset=30;speed.Duration=.5;speed.ArrivalTimeout=.5;
                var stallSeq=new List<double>();
                for(int i=0;i<36;i++)stallSeq.Add(30);
                for(int i=0;i<40;i++)stallSeq.Add(5);
                link=new MotionLink{SpeedSequence=stallSeq.ToArray()};
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.Contains("保持期间持续偏离容差")&&link.Stopped,
                    "sustained stall during hold aborts instead of reporting completion");
                // Velocity segment defaults to Type 3 feedback (0x43) when UseType3VelocityFeedback=true.
                SettingsStore.Current.TemperatureAction=MonitorAction.关闭;
                speed.Action=StepAction.Wave;speed.Shape="恒值";speed.Offset=30;speed.Duration=.1;
                link=new MotionLink{FixedType3Rpm=29.75f};
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&link.Type3SpeedCommands>0&&csv.Contains(",type3,")&&csv.Contains(",29.750000,"),
                    "velocity trial defaults to type 3 float speed feedback");
                File.WriteAllText(Path.Combine(dir,"vel-type3.csv"),csv);
                TrialReport.Export(Path.Combine(dir,"vel-type3.csv"),Path.Combine(dir,"vel-type3.html"));
                var velHtml=File.ReadAllText(Path.Combine(dir,"vel-type3.html"));
                Check(velHtml.Contains("转速曲线与误差使用类型 3控制回包")&&velHtml.Contains("查看原始反馈曲线")&&velHtml.Contains("时间 (s)"),
                    "velocity report shows type 3 source, axis units, and 50 ms trend view");
                // Switching UseType3VelocityFeedback off reverts velocity segments to Type 1 (0x41).
                SettingsStore.Current.UseType3VelocityFeedback=false;
                link=new MotionLink();
                outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&link.Type3SpeedCommands==0&&csv.Contains(",type1,"),
                    "disabling velocity type 3 falls back to type 1");
                SettingsStore.Current.UseType3VelocityFeedback=true;
                speed.Action=StepAction.Wave;speed.Shape="正弦";speed.Frequency=5;speed.Offset=0;speed.Amplitude=10;speed.Duration=.4;
                var speedPlan=document.Compile(true,true);
                Check(speedPlan.Plan().Count()==81 && speedPlan.Plan().All(point=>point.PeriodSeconds==.005),"velocity uses the 5 ms command grid");
                link=new MotionLink();outcome=Play(speedPlan,link,out csv);
                Check(csv.Split('\n').Count(line=>line.Contains("转速未达峰值 · 周期"))==2&&link.Stopped,"each full speed cycle logs measured peak result");
                link=new MotionLink{SpeedSequence=new[]{15.0,-15.0}};
                outcome=Play(speedPlan,link,out csv);
                Check(csv.Split('\n').Count(line=>line.Contains("转速未达峰值 · 周期"))==2&&link.Stopped,"peak check catches speed overshoot");
                block.Steps[1]=new Segment{Name="电流反馈",Mode=ControlMode.Current,Shape="恒值",Offset=1,Duration=.1};
                link=new MotionLink();outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&csv.Contains("tracking_error")&&csv.Contains(",type1,")&&csv.Contains(",0.754579,")&&csv.Contains(",-0.245421,"),
                    "a current trial uses type 1 phase current and signed error from the sent setpoint");
                string reportLog=Path.Combine(dir,"tracking-fixture.csv");
                string reportPath=Path.Combine(dir,"tracking-fixture.html");
                File.WriteAllText(reportLog,csv);
                TrialReport.Export(reportLog,reportPath);
                string html=File.ReadAllText(reportPath);
                Check(html.Contains("平均绝对误差 0.245 A")&&html.Contains("最大绝对误差 0.245 A")
                    &&html.Contains("100%")&&html.Contains("stroke='#187346'"),"HTML reports full-sample current error and draws feedback");
                link=new MotionLink{MissingCurrentRead=1};outcome=Play(document.Compile(true,true),link,out csv);
                File.WriteAllText(reportLog,csv);
                TrialReport.Export(reportLog,reportPath);
                html=File.ReadAllText(reportPath);
                Check(outcome.StartsWith("完成")&&link.Stopped&&link.CurrentReads>0&&link.CurrentReads<=3&&
                    csv.Contains("E0/03 查询超出本拍时间预算")&&html.Contains("E0/03 独立查询")&&
                    html.Contains("100%")&&html.Contains("平均绝对误差 0.245 A"),
                    "optional E0/03 queries are sparse and independent from type 1 coverage and tracking error");
                SettingsStore.Current.UseType3CurrentFeedback=true;
                link=new MotionLink{Type3Current=true};outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&link.Type3Commands>0&&link.Stopped&&
                    csv.Contains(",type3,")&&csv.Contains(",-1.250000,")&&csv.Contains(",-2.250000,")&&
                    csv.Contains(",100.000000,")&&!csv.Contains("已读取节点相电流量程"),
                    "current trial can acquire signed current and speed from type 3, and still stop using type 1");
                File.WriteAllText(reportLog,csv);
                TrialReport.Export(reportLog,reportPath);
                html=File.ReadAllText(reportPath);
                Check(html.Contains("类型 3 回包")&&html.Contains("平均绝对误差 2.25 A"),
                    "type 3 uses its own raw feedback and source label in the exported report");
                SettingsStore.Current.TemperatureAction=MonitorAction.告警;
                link=new MotionLink{Type3Current=true};outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.StartsWith("完成")&&link.Type3Commands==0&&csv.Contains(",type1,")&&
                    csv.Contains("温度监控已开启"),"temperature monitoring keeps the type 1 driver temperature");
                SettingsStore.Current.TemperatureAction=MonitorAction.关闭;
                link=new MotionLink{IgnoreType3=true};outcome=Play(document.Compile(true,true),link,out csv);
                Check(outcome.Contains("未收到类型 3 控制回包")&&link.Stopped,
                    "unavailable type 3 stops the trial and preserves the type 1 zero-current command");
                SettingsStore.Current.UseType3CurrentFeedback=false;
                string validReport=html;
                File.WriteAllText(reportLog,"event,segment\nsample,\"unterminated");
                try { TrialReport.Export(reportLog,reportPath); throw new Exception("expected a corrupt CSV to fail"); }
                catch (Microsoft.VisualBasic.FileIO.MalformedLineException) {}
                Check(File.ReadAllText(reportPath)==validReport,"a failed export preserves the existing HTML report");
                File.WriteAllLines(reportLog,new[]{
                    "event,run_type,segment,control,unit,round,group_iteration,dispatch_elapsed_s,sent_target,measured_value,command_period_ms,query_phase_current_a",
                    "sample,live,1,Velocity,rpm,1,1,0,50,48,5,",
                    "reply_timeout,live,1,Velocity,rpm,1,1,0.005,50,,5,",
                    "sample,live,2,Current,A,1,1,0.010,1,,5,",
                    "sample,live,1,Velocity,rpm,2,2,10,50,46,5,",
                    "skipped_late,live,1,Velocity,rpm,2,2,,,,5,",
                    "sample,live,1,Velocity,rpm,2,2,10.01,50,48,5,"
                });
                TrialReport.Export(reportLog,reportPath);
                html=File.ReadAllText(reportPath);
                Check(html.Contains("统计包含本段全部 2 次执行") && html.Contains("平均绝对误差 2.667 rpm") &&
                    html.Contains("P95 10 ms · 最大 10 ms") && html.Contains("控制回包超时 1") &&
                    html.Contains("迟到跳点 1") && html.Contains("E0/03 独立查询 · 0 点") &&
                    html.Contains("记录缺少结束事件"),"repeated steps aggregate every round without measuring the gap between rounds");
            } finally {SettingsStore.Current=saved;}
            Console.WriteLine("PASS: selected execution, workspace and recipe roundtrip, cumulative arrival, timed miss, arrival timeout, speed hold and peak reporting");
        }

        private static string Play(TrialSchedule plan,MotionLink link,out string csv,Action<RunProgress> progress=null)
        {
            using(var output=new StringWriter())using(var stop=new CancellationTokenSource(4000)) {
                string result=QueueProgram.Execute(plan.Waves,plan.Plan(),false,link,1,stop.Token,Stopwatch.StartNew(),output,text=>{},progress,plan);
                csv=output.ToString();return result;
            }
        }

        private sealed class MotionLink : ICanLink
        {
            private float angle=30,target=30;
            private int legQueries;
            private int angleReads;
            public int JumpAtRead;
            public bool MissingRestSpeed;
            public int MissingCurrentRead;
            private int currentReads;
            public int CurrentReads { get { return currentReads; } }
            public bool ReachAngle, ReachSpeed, Stopped;
            public bool Type3Current, IgnoreType3;
            public float? FixedType3Rpm;
            public int Type3Commands, Type3SpeedCommands;
            public int SpeedCommands;
            public double[] SpeedSequence;
            public readonly List<float> Positions=new List<float>();
            public readonly List<double> SpeedLimits=new List<double>();

            public CanFrame Query(CanFrame request,Func<CanFrame,bool> matches,Action<string> trace,int timeout)
            {
                trace("TX simulated");
                byte[] bytes=request.Data;
                CanFrame reply;
                if(bytes[0]==0xe0 && bytes[1]==28)
                    reply=new CanFrame(1,0xa0,28,0xfe,0xd4,1,0x2c);
                else if(bytes[0]==0xe0) {
                    if(bytes[1]==3&&++currentReads==MissingCurrentRead)throw new TimeoutException("missing phase current");
                    if(ReachAngle&&++legQueries>=2)angle=target;
                    angleReads++;
                    if (bytes[1] == 2 && Stopped && MissingRestSpeed) throw new TimeoutException("missing rest speed");
                    float reading = bytes[1] == 3 ? -4.9f : bytes[1] == 2 ? 0 : angle;
                    if (JumpAtRead > 0 && bytes[1] == 1)
                    {
                        bool jumped = angleReads >= JumpAtRead;
                        reading = jumped ? .089349f : 2579.023193f;
                        trace(jumped ? "RX after-jump" : "RX before-jump");
                    }
                    byte[] value=BitConverter.GetBytes(reading);Array.Reverse(value);
                    reply=new CanFrame(1,0xa0,bytes[1],value[0],value[1],value[2],value[3]);
                } else {
                    if((bytes[0]==0x63 || bytes[0]==0x43) && IgnoreType3)throw new TimeoutException("type 3 unavailable");
                    if(bytes[0]==0x63 && Type3Current)
                    {
                        Type3Commands++;
                        reply=new CanFrame(1,0x60,0x42,0xC8,0,0,0xFF,0x83,122);
                        Check(matches(reply),"type 3 current fixture matches request");
                        return reply;
                    }
                    if(bytes[0]==0x43)
                    {
                        Type3SpeedCommands++;
                        SpeedCommands++;
                        double rpm3=FixedType3Rpm.HasValue?FixedType3Rpm.Value:(ReachSpeed&&SpeedCommands>=2?10:0);
                        if(SpeedSequence!=null&&SpeedCommands>0)
                            rpm3=SpeedSequence[(SpeedCommands-1)%SpeedSequence.Length];
                        byte[] spd=BitConverter.GetBytes((float)rpm3);
                        if(BitConverter.IsLittleEndian)Array.Reverse(spd);
                        reply=new CanFrame(1,0x60,spd[0],spd[1],spd[2],spd[3],0x00,0x64,122);
                        Check(matches(reply),"type 3 velocity fixture matches request");
                        return reply;
                    }
                    if(bytes.Length==8) {
                        ulong packed=0;foreach(byte value in bytes)packed=(packed<<8)|value;
                        float next=BitConverter.ToSingle(BitConverter.GetBytes((uint)(packed>>29)),0);
                        if(next!=target){target=next;legQueries=0;}
                        if (ReachAngle && Math.Abs(target-angle)<100) angle=target;
                        Positions.Add(target);SpeedLimits.Add(((packed>>14)&0x7fff)/10.0);
                    }
                    if(bytes[0]==0x41)SpeedCommands++;
                    if(bytes[0]==0x61&&bytes[1]==0&&bytes[2]==0)Stopped=true;
                    double rpm=ReachSpeed&&SpeedCommands>=2?10:0;
                    if(SpeedSequence!=null&&SpeedCommands>0&&bytes[0]==0x41)
                        rpm=SpeedSequence[(SpeedCommands-1)%SpeedSequence.Length];
                    int raw=(int)Math.Round((rpm*2*Math.PI/60+18)/36*4095);
                    int phaseCurrent = 2099;
                    reply=new CanFrame(1,0x20,0,0,(byte)(raw>>4),(byte)(((raw&15)<<4)|(phaseCurrent>>8)),(byte)phaseCurrent,100,100);
                }
                Check(matches(reply),"fake reply matches request");return reply;
            }
        }
    }
}
