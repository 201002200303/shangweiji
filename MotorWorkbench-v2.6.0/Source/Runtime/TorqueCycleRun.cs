using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class TorqueCycleRun : TrialRun
    {
        readonly ExperimentInput input;
        readonly SignedTorqueController controller;
        readonly double current, volts, trip, travel, age, settle, scale, flangeScale;
        readonly int warm, count;
        byte mode;
        FlangeEncoder shared;
        internal void Use(FlangeEncoder e){
            if(flangeScale==0)throw new ArgumentException("输出角倍率不得为零");
            shared=e;dual=true;mode=e.EncoderMode;
        }
        readonly bool subtract; bool dual;
        bool simulated;
        internal readonly double Peak, Period;
        internal readonly List<StiffnessPoint> Points = new List<StiffnessPoint>();
        internal double Duration { get { return settle + Period*(warm+count); } }

        internal TorqueCycleRun(ExperimentInput p, bool simulate)
        {
            input=p;
            Preview=simulate;
            Accelerate=true;
            dual=!simulate && p.Text("port")!="";
            int m=p.Values.ContainsKey("vescMode")?p.Count("vescMode",1):1;
            if(m!=1 && m!=2 && m!=4) throw new ArgumentException("辅助测角模式应为 1、2 或 4");
            mode=(byte)m;
            string zero=p.Values.ContainsKey("zeroOffsetMode")?p.Text("zeroOffsetMode"):"none";
            subtract=zero=="subtractLockedZero";
            if(!subtract && zero!="none") throw new ArgumentException("未知扣零模式 "+zero);
            inputRecord=new {p.Definition,p.Values,p.CheckOnly,p.Fingerprint,simulate};
            controller=new SignedTorqueController(p);
            current=p.Positive("current"); volts=p.Positive("volts"); trip=p.Positive("trip");
            travel=p.Number("travel");
            if(travel<0) throw new ArgumentException("偏转上限不能为负，0 表示不限");
            age=p.Positive("age"); settle=p.Positive("settle");
            scale=p.Number("scale"); flangeScale=p.Number("flangeScale");
            if (scale==0 || dual && flangeScale==0) throw new ArgumentException("角度倍率不得为零，方向由符号表示");
            Peak=p.CheckOnly ? p.Positive("checkPeak") :
                p.Definition.ratedFraction>0 ? p.Positive("rated")*p.Definition.ratedFraction : p.Positive("peak");
            Period=p.Positive(p.CheckOnly ? "checkPeriod":"period");
            warm=p.CheckOnly ? 0:p.Count("warm",0);
            count=p.CheckOnly ? 1:p.Count("count",1);
            if(p.CheckOnly) p.Positive("tracking");
            progress.TotalS=Duration; progress.GroupName=p.Definition.name; progress.Message="核对设备并准备采集";
            if (trip<=Peak) throw new ArgumentException("实测中止幅值必须大于本次目标峰值");
            if (warm>int.MaxValue-count || double.IsInfinity(Duration)) throw new ArgumentException("圈数或总时长超出可表示范围");
        }

        protected override string AngleSource(bool simulation) { return simulation ? "simulated" : dual ? "dual" : "single"; }
        protected override string EncoderPort {get{return shared==null?input.Text("port"):shared.PortName;}}
        protected override int? EncoderMode {get{return dual?(int?)mode:null;}}
        protected override void SaveMeasurement() { StiffnessReport.WriteCsv(Folder,Points); }

        internal static bool VoltageReady(int actual,int target)
        {
            return Math.Abs(actual-target)<=Math.Max(50,target*.02);
        }
        internal static bool OverTravel(double limit,double displacement) { return limit>0 && Math.Abs(displacement)>limit; }

        internal sealed class Timing
        {
            double consecutive;
            internal bool Late(double ms,double limit)
            {
                if(ms<=limit) { consecutive=0; return false; }
                bool repeated=consecutive>0;
                consecutive+=ms;
                if(repeated && consecutive>=500) throw new IOException("连续控制超时累计 "+consecutive+" ms，达到 500 ms");
                return true;
            }
        }
        internal override LimitReview Review(H723Connection board, BoardV2Params settings)
        {
            var r=LimitReview.Board(board,settings);
            if(Envelope!=null) Envelope.Review(r,Peak,current,volts,settings);
            if (!board.Supports(H723Mode.Current)) r.errors.Add("板卡未声明有符号电流模式");
            if (!board.IsVirtual && (input.Text("sample")=="" || input.Text("sample")=="待填写"))
                r.errors.Add("请填写实际样品编号");
            double max=Math.Min(327.674,settings.MotorLimitMilliA/1000.0);
            if (current>max) r.errors.Add("请求 "+current+" A，双向可用上限 "+max+" A，取板卡读回和 ENCOS 有符号编码较小值");
            if (volts*1000>LimitReview.VoltageLimit(settings) || volts*1000<.5)
                r.errors.Add("请求 "+volts+" V，需为可表达的正电压，板卡有效上限 "+LimitReview.VoltageLimit(settings)/1000.0+" V");
            if ((settings.ProtectMask & BoardProtectionMask.Overload)!=0 && settings.TripMilliNm>0 && settings.TripMilliNm<=Peak*1000)
                r.errors.Add("目标 "+Peak+" N·m 已达到板卡过载阈值 "+settings.TripMilliNm/1000.0+" N·m");
            r.details.Add(string.Format("本次 ±{0} N·m，{1} s/圈，预加载 {2} 圈、记录 {3} 圈。稳压 {4} s。输出限幅 ±{5} A，OUT1 {6} V。",Peak,Period,warm,count,settle,current,volts));
            r.details.Add("原始扭矩达到 ±"+trip+" N·m 中止。反馈超过 "+age+" ms 中止，控制间隔单次超时告警，连续超时累计达到 500 ms 中止。OUT1 容差取 50 mV 与 2% 较大值。"+(subtract?"稳压后扣零。":"不扣零。"));
            if (!board.IsVirtual) r.details.Add(dual?"辅助测角 "+EncoderPort+" · 模式 "+mode+"，首帧等待 3 s，启动轴角年龄上限 250 ms，按接收时间配对，跨圈要求相邻变化小于 180°。偏转"+(travel>0?"上限 "+travel+"°":"不限"):"单端测角，假设输出端固定，无独立偏转监测。");
            r.details.Add(string.Format("电流上限取工程设置、板卡读回和双向编码能力。当前板卡与编码允许 ±{0} A。前馈 {1}，比例 {2}，积分 {3}，积分限幅 ±{4} A，死区 {5} N·m，变化率 {6} A/s。可在本包参数调整。",max,input.Number("ff"),input.Number("kp"),input.Number("ki"),input.Number("integral"),input.Number("dead"),input.Number("slew")));
            double ff=input.Positive("ff");
            r.details.Add(string.Format("直接电流指令最小步距 0.01 A。按本次前馈折算约 {0:G4} N·m/步，峰值前馈约 {1:G4} 步。",.01/ff,Peak*ff*100));
            if (Peak*ff<.005) r.details.Add("分辨率提示 · 峰值前馈不足半个电流指令步距，会舍入为零。请核对目标与前馈，反馈调节仍受原有编码分辨率影响。");
            if (board.IsVirtual) r.details.Add("演练使用独立虚拟板，电机模型 2.5 N·m/A，法兰与扭转角为合成值。");
            return r;
        }

        protected override string Analyze(string directory)
        {
            StiffnessAnalysis metrics;
            string units="扭矩与刚度按传感器端计算";
            if(Bench!=null&&Bench.ContainsKey("transmission")){
                var t=Bench["transmission"] as Dictionary<string,object>;
                if(t!=null&&t.ContainsKey("outputFactor")&&t["outputFactor"]!=null)units+="，估算待测件输出侧需乘 "+t["outputFactor"];
            }
            StiffnessReport.Save(directory,(simulated?"合成演练，不能用于验收":"台架采集，需核验同步与工装")+" · "+
                (input.CheckOnly?"低载预检":"正式流程")+" · "+input.Text("sample")+" · "+input.Definition.version+" · "+units+(simulated?" · 仿真测角":dual?" · 双端测角":" · 单端，假定输出固定"),
                Points,Peak,Period,out metrics);
            if (!input.CheckOnly) return string.Format("刚度正向 {0:F3}、负向 {1:F3} N·m/角分。{2}",metrics.positive,metrics.negative,metrics.product);
            bool pass=metrics.rmsNm<=input.Positive("tracking");
            return string.Format("预检 RMS {0:F3} N·m，允许 {1} N·m。{2}",metrics.rmsNm,input.Positive("tracking"),
                pass?"请核对曲线、极性、微滑和测角精度。":"跟踪误差超限，未通过。");
        }

        protected override string Execute(BoardActivityCoordinator.Lease lease,H723Connection b,BoardV2Params settings)
        {
            var token=lease.Token;
            simulated=b.IsVirtual;
            if (b.IsVirtual) b.Simulate(v=>v.VirtualTorsionFixture=true);
            using (var temporary=shared!=null || b.IsVirtual || !dual ? null : new FlangeEncoder(input.Text("port"),mode,b.Capture))
            {
                try { WithEncoder(temporary,b.Capture,e=>RunLoop(lease,b,e,token));return "加载结束"; }
                finally { lease.StopMotion(); }
            }
        }

        internal void WithEncoder(FlangeEncoder temporary,ICapture capture,Action<FlangeEncoder> run)
        {
            if(shared!=null)shared.Attach(capture);
            try { run(shared??temporary); }
            finally { if(shared!=null)shared.Attach(null); }
        }

        void RunLoop(BoardActivityCoordinator.Lease lease,H723Connection board,FlangeEncoder encoder,
            CancellationToken token)
        {
            var clock=Stopwatch.StartNew();
            long auxStamp=0,boardStamp;double flange=0, flangeAge=0;
            while (encoder!=null && (!encoder.TryRead(out flange,out flangeAge) || !board.Latest.HasValue))
            {
                token.ThrowIfCancellationRequested();
                if (clock.Elapsed.TotalSeconds>=3) throw new IOException("3 s 内未收到法兰或板卡数据，请核对端口和编码器模式");
                token.WaitHandle.WaitOne(10);
            }
            if (encoder!=null) board.ReadAngleMilliDegrees();
            uint owner=lease.BeginRun(board);
            ushort mv=(ushort)Math.Round(volts*1000);
            double origin=flange, rotorZero=0, flangeZero=0, last=0;
            uint? logged=null;
            double torque0=0;
            var timing=new Timing();
            bool anchored=false;
            int previousCycle=0;
            clock.Restart();
            foreach (double now in TrialScheduler.Ticks(board,clock,token,board.FastForward))
            {
                double dt=now-last;
                last=now;
                if(dt*1000>age) board.Capture.Event("jitter",new {now,intervalMs=dt*1000,limitMs=age});
                timing.Late(dt*1000,age);
                if (now>=Duration) break;
                if (encoder!=null && (!encoder.TryRead(out flange,out flangeAge,out auxStamp) || flangeAge>age))
                    throw new IOException("法兰反馈年龄 "+flangeAge+" ms 超过设定 "+age+" ms，请核对第二串口");
                bool matches; long delay;
                var latest=board.Snapshot(owner,out matches,out delay,out boardStamp);
                double command=0;
                if (!latest.HasValue && (!board.IsVirtual || now>=settle)) throw new IOException("缺少板卡反馈");
                if (latest.HasValue)
                {
                    var s=latest.Value;
                    if (board.FastForward) delay=0;
                    if (now>=settle && !matches) throw new IOException("稳压结束后未收到本次运行的反馈，请检查板卡运行状态和稳压时间");
                    if (s.Fault!=BoardFault.None) throw new IOException("板卡故障 · "+s.Fault);
                    if (s.TorqueAgeMs==BoardSample.UnknownAge || s.TorqueAgeMs+delay>age ||
                        (now>=settle && (s.AngleAgeMs==BoardSample.UnknownAge ||
                        Math.Max(s.TorqueAgeMs,s.AngleAgeMs)+delay>age)))
                        throw new IOException(string.Format("反馈过期 · 扭矩 {0} ms，轴角 {1} ms，接收后 {2} ms，允许 {3} ms。65535 表示未知。",s.TorqueAgeMs,s.AngleAgeMs,delay,age));
                    double measured=s.TorqueMilliNm/1000.0;
                    if (Math.Abs(measured)>=trip) throw new IOException("实测 "+measured+" N·m 达到中止幅值 "+trip+" N·m");
                    if (encoder!=null && OverTravel(travel,(flange-origin)*flangeScale))
                        throw new IOException("法兰偏转 "+(flange-origin)*flangeScale+"° 超过设定 "+travel+"°，请核对工装和倍率");
                    if (now>=settle)
                    {
                        if (!anchored)
                        {
                            if (!VoltageReady(s.DacCommandMilliV,mv)) throw new IOException("稳压结束时 OUT1 指令 "+s.DacCommandMilliV+" mV，目标 "+mv+" mV，允许偏差 "+Math.Max(50,mv*.02)+" mV，请核对斜率并调整稳压时间");
                            torque0=measured;
                            rotorZero=s.AngleMilliDegrees/1000.0; flangeZero=flange; anchored=true;
                            board.Capture.Event("anchor",new {rotorZero,flangeZero,scale,flangeScale,torque0,subtract,dual,mode});
                        }
                        double time=now-settle;
                        int cycle=(int)(time/Period)+1;
                        double phase=time-(cycle-1)*Period;
                        double target=SignedTorqueController.Triangle(phase,Period,Peak);
                        double corrected=measured-(subtract?torque0:0);
                        command=controller.Next(target,corrected,dt);
                        string stage=input.CheckOnly ? "低载预检" : cycle<=warm ? "预加载" : "正式记录";
                        if (cycle!=previousCycle)
                        {
                            previousCycle=cycle;
                            board.Capture.Event("cycle",new {cycle,stage,time});
                        }
                        if (logged!=s.TickMs)
                        {
                            logged=s.TickMs;
                            double output=(flange-flangeZero)*flangeScale;
                            double rotor=(s.AngleMilliDegrees/1000.0-rotorZero)*scale;
                            if (board.IsVirtual)
                            {
                                output=dual?measured/600:0;
                                rotor=output+(measured/1.2+2*Math.Tanh(measured))/60;
                            }
                            var point=new StiffnessPoint {
                                angleSource=AngleSource(board.IsVirtual),dual=board.IsVirtual?(bool?)null:dual,pair=encoder==null?(double?)null:(boardStamp-auxStamp)*1000d/Stopwatch.Frequency,
                                torqueAge=s.TorqueAgeMs+delay,angleAge=s.AngleAgeMs+delay,flangeAge=encoder==null?(double?)null:flangeAge,cycle=cycle,formal=cycle>warm,time=time,phase=phase,
                                target=target,raw=measured,torque0=torque0,measured=corrected,rotor=rotor,flange=output,twist=60*(rotor-output)};
                            Points.Add(point);
                            board.Capture.Event("paired",new {point,flangeAge,delay,s.TickMs,s.TorqueAgeMs,s.AngleAgeMs,command});
                            var dto=ModernRunJournal.ToSample(s,time,target,command,cycle-1,cycle);
                            dto.stage=stage;
                            journal.Publish(dto,true);
                            lock(gate)
                            {
                                progress.ElapsedS=now;
                                progress.GroupRound=progress.Round=cycle;
                                progress.StepName=stage;
                                progress.Message=(Preview?"合成演练 · ":"")+stage+" · 第 "+cycle+" 圈";
                            }
                        }
                    }
                }
                board.Send(owner,new H723Setpoint {Mode=H723Mode.Current,CurrentA=command,BrakeDirect=true,BrakeDirectMv=mv});
            }
        }
    }
}
