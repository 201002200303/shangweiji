using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class ThermalEquilibriumRun : TrialRun
    {
        readonly ExperimentInput input;
        readonly ThermalEquilibriumSettings thermal;
        readonly bool rotary;
        readonly double volts, settle, speedRpm, rotaryCurrentLimitA;
        readonly List<ThermalPoint> points = new List<ThermalPoint>();
        ThermalDecision latest;
        string abort, abortReason;
#if MWB_GUI_ACCEPTANCE
        internal bool PaceGuiSamples;
#endif

        sealed class ThermalPoint
        {
            internal double time, command;
            internal double? angle, torque, mos, ntc, busV, busA;
            internal BoardSample sample;
            internal ThermalDecision decision;
        }

        internal ThermalEquilibriumRun(ExperimentInput p, bool simulate)
        {
            input = p;
            Preview = simulate;
            Accelerate = true;
            inputRecord = new {p.Definition,p.Values,p.CheckOnly,p.Fingerprint,simulate};
            string workMode = p.Values.ContainsKey("workMode") ? p.Text("workMode") : "stall";
            rotary = workMode == "rotary";
            settle = rotary ? p.Number("settle") : p.Positive("settle");
            if (rotary)
            {
                speedRpm = p.Number("speedRpm");
                rotaryCurrentLimitA = p.Number("rotaryCurrentLimitA");
            }
            else volts = p.Positive("volts");
            thermal = new ThermalEquilibriumSettings {
                WorkMode=workMode, Mode=p.Text("mode"), NtcRole=p.Text("ntcRole"),
                CoilTripC=p.Number("coilTripC"),
                AmbientC=p.Number("ambientC"), AgeMs=p.Positive("age"),
                FreezeS=p.Number("freezeS"), MaxRateCPerMin=p.Number("maxRateCPerMin"),
                WindowS=p.Number("windowS"), SlopeLimitKPerH=p.Number("slopeLimitKPerH"), HoldStableS=p.Number("holdStableS"),
                MaxRunS=p.Number("maxRunS")
            };
            if (!rotary)
            {
                thermal.SlipRpm=Option.Read(p.Values,"slipRpm");
                thermal.SlipDeg=Option.Read(p.Values,"slipDeg");
                thermal.SlewAps=p.Number("slewAps");
                thermal.DerateHoldS=p.Number("derateHoldS");
            }
            if (thermal.Mode=="fixed-current")
            {
                if (rotary)
                {
                    thermal.LoadTorqueNm=p.Number("loadTorqueNm");
                    thermal.SlewNmPs=Math.Max(1,thermal.LoadTorqueNm)/10;
                }
                else thermal.CurrentA=p.Number("currentA");
            }
            if (thermal.Mode=="target-temp")
            {
                if (rotary)
                {
                    thermal.StartTorqueNm=p.Number("startTorqueNm");
                    thermal.MaxTorqueNm=p.Number("maxTorqueNm");
                    thermal.SlewNmPs=thermal.MaxTorqueNm/10;
                }
                else
                {
                    thermal.StartCurrentA=p.Number("startCurrentA");
                    thermal.MaxCurrentA=p.Number("maxCurrentA");
                }
                thermal.TargetTempC=p.Number("targetTempC");
                thermal.PreheatFactor=p.Number("preheatFactor");
                thermal.ApproachMarginC=p.Number("approachMarginC");
                thermal.VerifyS=p.Number("verifyS");
                if (p.Values.ContainsKey("mosLimitC")) thermal.MosLimitC=p.Number("mosLimitC");
            }
            if (thermal.NtcRole=="monitor") thermal.NtcTripC=p.Number("ntcTripC");
            if (p.Values.ContainsKey("mosTripC")) thermal.MosTripC=p.Number("mosTripC");
            progress.TotalS=settle+thermal.MaxRunS;
            progress.GroupName=p.Definition.name;
            progress.StepName=rotary ? "空载起速" : "制动器稳压";
            progress.Message=rotary ? "核对设备并准备起速" : "核对设备并准备稳压";
        }

        double EstimateKt()
        {
            object transmission;
            const double fallback=VirtualBoard.DefaultThermalKtNmPerA;
            if (Bench==null || !Bench.TryGetValue("transmission",out transmission)) return fallback;
            double kt=ModernRequest.Dbl(transmission as Dictionary<string,object>,"effectiveKt",fallback);
            return kt>0 && !double.IsInfinity(kt) ? kt : fallback;
        }

        internal override LimitReview Review(H723Connection board, BoardV2Params settings)
        {
            var review = LimitReview.Board(board,settings);
            try { new ThermalEquilibriumController(thermal); }
            catch (ArgumentException ex) { review.errors.Add(ex.Message); }
            if (!board.IsVirtual && (input.Text("sample")=="" || input.Text("sample")=="待填写"))
                review.errors.Add("请填写实际样品编号");
            bool targetMode=thermal.Mode=="target-temp";
            if (rotary) ReviewRotary(review,board,settings,targetMode);
            else
            {
                if (!board.Supports(H723Mode.Current)) review.errors.Add("板卡未声明有符号电流模式");
                double current=targetMode ? thermal.MaxCurrentA : thermal.CurrentA;
                double maxCurrent=Math.Min(327.67,settings.MotorLimitMilliA/1000.0);
                if (Math.Abs(current)>maxCurrent) review.errors.Add(string.Format("请求 {0:G} A，板卡读回和 ENCOS 双向编码共同限制为 ±{1:G} A",current,maxCurrent));
                if (volts*1000<.5 || volts*1000>LimitReview.VoltageLimit(settings))
                    review.errors.Add(string.Format("请求 OUT1 {0:G} V，需为可表达的正电压，板卡有效上限 {1:G} V",volts,LimitReview.VoltageLimit(settings)*.001));
                if (Envelope!=null) Envelope.Review(review,current*EstimateKt(),current,volts,settings);
                review.details.Add(targetMode ? string.Format("目标线圈 {0:G} °C，MOS 上限 {1:G} °C，额定堵转电流 {2:G} A，限流 {3:G} A，预热切换温差 {4:G} °C，恒流复核 {5:G} s。",thermal.TargetTempC,thermal.MosLimitC,thermal.StartCurrentA,current,thermal.ApproachMarginC,thermal.VerifyS) :
                    string.Format("恒流 {0:G} A，判稳窗口 {1:G} s，斜率限值 ±{2:G} °C/h。",current,thermal.WindowS,thermal.SlopeLimitKPerH));
                review.details.Add(string.Format("OUT1 {0:G} V，稳压 {1:G} s。",volts,settle));
            }
            if (targetMode)
                review.details.Add(string.Format("寻优转入复核前，按 {0:G} s 短窗口检查线圈及可用 MOS 净温升斜率，均须在设定的 ±{1:G} K/h 内，稳定确认 {2:G} s。复核结束仍独立判定斜率。",Math.Min(180,thermal.WindowS),thermal.SlopeLimitKPerH,Math.Min(30,thermal.HoldStableS)));
            if ((settings.ProtectMask & BoardProtectionMask.Overtemp)!=0 && settings.MotorTripCentiC>0)
            {
                double boardTrip=settings.MotorTripCentiC*.01;
                if (targetMode && boardTrip<=thermal.TargetTempC)
                    review.errors.Add(string.Format("板卡电机过温阈值 {0:G} °C 低于目标平衡温度或与之相等（{1:G} °C）",boardTrip,thermal.TargetTempC));
                if (boardTrip<thermal.CoilTripC)
                    review.details.Add(string.Format("板卡电机过温阈值 {0:G} °C 低于本试验线圈中止阈值 {1:G} °C。启用板卡过温保护时，达到板卡阈值将优先触发板卡保护停机。",boardTrip,thermal.CoilTripC));
            }
            review.details.Add(string.Format("起速和稳压期间也检查温度。线圈达到 {0:G} °C 或驱动 MOS 达到 {1:G} °C 中止，电机反馈超龄 {2:G} ms 中止。NTC 用途 {3}。扭矩仅在反馈新鲜时记录。",thermal.CoilTripC,thermal.MosTripC,thermal.AgeMs,thermal.NtcRole=="monitor" ? "监控，达到 "+thermal.NtcTripC+" °C 中止" : thermal.NtcRole));
            if (board.IsVirtual) review.details.Add("演练以一阶热模型和 0.5 °C 量化生成线圈与驱动 MOS 温度，热时间加速 100 倍。");
            return review;
        }

        void ReviewRotary(LimitReview review,H723Connection board,BoardV2Params settings,bool targetMode)
        {
            if (!board.Supports(H723Mode.Speed)) review.errors.Add("板卡未声明转速模式");
            if (settle<0) review.errors.Add("空载起速等待不能为负数");
            // The streaming parameter block only carries the Type 1 feedback range.
            bool hasReadbackRange=settings.CanReplyType==1 && settings.Type1SpeedRangeMradS>0;
            double maxSpeedRpm=hasReadbackRange ? settings.Type1SpeedRangeMradS*30.0/(1000*Math.PI) : int.MaxValue*.001;
            if (Math.Abs(speedRpm)>maxSpeedRpm || Math.Round(speedRpm*1000)==0)
                review.errors.Add(string.Format("目标转速须为可表达的非零值，{0}量程为 ±{1:G} rpm",hasReadbackRange?"板卡反馈":"流式给定",maxSpeedRpm));
            double maxCurrent=settings.MotorLimitMilliA*.001;
            if (rotaryCurrentLimitA<.1 || rotaryCurrentLimitA>maxCurrent)
                review.errors.Add(string.Format("转动相电流上限须在 0.1–{0:G} A（板卡读回相电流上限）内",maxCurrent));
            double load=targetMode ? thermal.MaxTorqueNm : thermal.LoadTorqueNm;
            if (load>(H723Setpoint.BrakeDirectMvFlag-1)/1000.0) review.errors.Add("负载扭矩超出流式给定范围");
            if ((settings.ProtectMask & BoardProtectionMask.Overload)!=0 && settings.TripMilliNm>0 && load>=settings.TripMilliNm/1000.0)
                review.errors.Add(string.Format("负载 {0:G} N·m 达到或超过板卡过载阈值 {1:G} N·m",load,settings.TripMilliNm/1000.0));
            if (Envelope!=null) Envelope.Review(review,load,rotaryCurrentLimitA,load>0?LimitReview.VoltageLimit(settings)*.001:0,settings);
            review.details.Add(string.Format("恒速 {0:G} rpm，相电流上限 {1:G} A，空载起速 {2:G} s。",speedRpm,rotaryCurrentLimitA,settle));
            review.details.Add(targetMode ? string.Format("目标线圈 {0:G} °C，MOS 上限 {1:G} °C，额定负载 {2:G} N·m，负载上限 {3:G} N·m，预热切换温差 {4:G} °C，恒载复核 {5:G} s。",thermal.TargetTempC,thermal.MosLimitC,thermal.StartTorqueNm,load,thermal.ApproachMarginC,thermal.VerifyS) :
                string.Format("恒定负载 {0:G} N·m，判稳窗口 {1:G} s，斜率限值 ±{2:G} °C/h。",load,thermal.WindowS,thermal.SlopeLimitKPerH));
        }

        protected override string Execute(BoardActivityCoordinator.Lease lease,H723Connection board,BoardV2Params settings)
        {
            if (board.IsVirtual) board.Simulate(v=>v.UseThermalFixture(thermal.AmbientC,EstimateKt(),board.FastForward));
            var controller = new ThermalEquilibriumController(thermal);
            try { return RunLoop(lease,board,controller); }
            catch (OperationCanceledException ex)
            {
                abort="aborted_cancelled";
                abortReason=lease.Token.IsCancellationRequested?"操作者中途停止试验":ex.Message;
                throw;
            }
            catch (Exception ex)
            {
                if (abort==null) abort="aborted_runtime";
                abortReason=ex.Message;
                throw;
            }
        }

        string RunLoop(BoardActivityCoordinator.Lease lease,H723Connection board,ThermalEquilibriumController controller)
        {
            var token=lease.Token;
            uint owner=lease.BeginRun(board);
            ushort mv=(ushort)Math.Round(volts*1000,MidpointRounding.AwayFromZero);
            double timeScale=board.FastForward?VirtualBoard.ThermalFastForward:1;
            var clock=Stopwatch.StartNew();
            double? anchor=null;
            double angle0=0, command=0;
            double lastRecord=double.NegativeInfinity;
            uint? tick=null;
            int phaseIndex=-1;
            foreach (double now in TrialScheduler.Ticks(board,clock,token,board.FastForward))
            {
                bool matches;
                long delay;
                var feedback=board.Snapshot(owner,out matches,out delay);
                if (board.FastForward && feedback.HasValue) delay=0;
                bool waitingForRotaryFeedback=rotary && !matches && now<settle+thermal.AgeMs*.001;
                // Settling must not mask a trip. Route a hot sample through the usual
                // decision/report path, without starting the stability window early.
                bool hot=matches && AboveTemperatureLimit(feedback.Value,delay);
                if (!anchor.HasValue && (now<settle || waitingForRotaryFeedback) && !hot)
                {
                    lock (gate) progress.ElapsedS=now;
                    Send(board,owner,mv,0);
                    continue;
                }
                if (!feedback.HasValue || !matches || delay>thermal.AgeMs)
                {
                    abort="aborted_stale_motor";
                    throw new IOException(rotary ? "缺少本次运行的新鲜板卡反馈，无法安全保持转速" : "缺少本次运行的新鲜板卡反馈，无法安全保持堵转电流");
                }
                var s=feedback.Value;
                if (s.Fault!=BoardFault.None) throw new IOException("板卡故障 · "+s.Fault);
                double angleAge=Age(s.AngleAgeMs,delay);
                if (!rotary && thermal.SlipDeg>0 && angleAge>thermal.AgeMs)
                {
                    abort="aborted_stale_angle";
                    throw new IOException("累计轴角反馈超龄，无法检测夹具偏移");
                }
                if (!anchor.HasValue)
                {
                    if (!hot && !rotary && !TorqueCycleRun.VoltageReady(s.DacCommandMilliV,mv))
                        throw new IOException(string.Format("稳压结束时 OUT1 指令 {0} mV，目标 {1} mV，请核对输出斜率与稳压时间",s.DacCommandMilliV,mv));
                    angle0=s.AngleMilliDegrees*.001;
                    anchor=now;
                    board.Capture.Event("anchor",new {angle0,brakeMv=s.DacCommandMilliV,timeScale,speedRpm});
                }
                if (hot || tick!=s.TickMs || Age(s.MotorAgeMs,delay)>thermal.AgeMs)
                {
                    tick=s.TickMs;
                    double time=(now-anchor.Value)*timeScale;
                    double motorAge=Age(s.MotorAgeMs,delay);
                    double ntcAge=Age(s.NtcAgeMs,delay);
                    double? mos=s.HasDriveTemp && motorAge<=thermal.AgeMs ? (double?)(s.DriveCentiC*.01) : null;
                    double? angle=angleAge<=thermal.AgeMs ? (double?)(s.AngleMilliDegrees*.001-angle0) : null;
                    double? torque=Age(s.TorqueAgeMs,delay)<=thermal.AgeMs ? (double?)(s.TorqueMilliNm*.001) : null;
                    var decision=controller.Update(new ThermalObservation {
                        TimeS=time, CoilC=s.MotorCentiC*.01, MosC=mos??double.NaN, NtcC=s.NtcCentiC*.01, MotorAgeMs=motorAge, NtcAgeMs=ntcAge,
                        ActualCurrentA=s.MotorCurrentMilliA*.001, TorqueNm=torque??double.NaN, SpeedRpm=s.SpeedMilliRpm*.001, AngleDeg=angle.GetValueOrDefault()
                    });
                    // A zero load in rotary mode still commands the requested rpm. Stop
                    // via the owning lease now, before publishing or waiting for the UI.
                    if (decision.Finished) lease.StopMotion();
                    bool changed=latest==null || latest.Phase!=decision.Phase;
                    if (changed)
                    {
                        phaseIndex++;
                        board.Capture.Event("step",new {time,phase=decision.Phase});
                    }
                    latest=decision;
                    if (changed || decision.Finished || time-lastRecord>=1)
                    {
                        lastRecord=time;
                        var point=new ThermalPoint {
                            time=time, command=command, angle=angle, torque=torque, mos=mos, sample=s, decision=decision,
                            ntc=ntcAge<=thermal.AgeMs ? (double?)(s.NtcCentiC*.01) : null,
                            busV=Age(s.PowerAgeMs,delay)<=thermal.AgeMs ? (double?)(s.BusMilliV*.001) : null,
                            busA=Age(s.PowerAgeMs,delay)<=thermal.AgeMs ? (double?)(s.BusCurrentMilliA*.001) : null
                        };
                        points.Add(point);
                        string stage=PhaseLabel(decision.Phase);
                        var dto=ModernRunJournal.ToSample(s,time,rotary?command:0,rotary?speedRpm:command,phaseIndex,1);
                        dto.stage=stage;
                        dto.thermalPhase=decision.Phase;
                        dto.fitSinceS=Finite(Math.Round(decision.FitSinceS,4));
                        dto.angle=point.angle;
                        dto.torque=point.torque;
                        dto.mosC=point.mos;
                        dto.ntcC=point.ntc;
                        dto.slopeCPerH=Finite(decision.SlopeKPerH);
                        dto.lockedBrakeV=s.DacCommandMilliV*.001;
                        journal.Publish(dto,true);
                        lock (gate)
                        {
                            progress.ElapsedS=settle+time;
                            progress.StepIndex=phaseIndex;
                            progress.StepName=stage;
                            progress.LockedV=s.DacCommandMilliV*.001;
                            if (rotary) progress.TargetNm=command;
                            progress.Message=string.Format("{0} · 线圈 {1:F1} °C · 相电流 {2:F2} A",stage,s.MotorCentiC*.01,s.MotorCurrentMilliA*.001);
                        }
#if MWB_GUI_ACCEPTANCE
                        if (PaceGuiSamples && board.FastForward && token.WaitHandle.WaitOne(50))
                            token.ThrowIfCancellationRequested();
#endif
                    }
                    if (decision.Finished)
                    {
                        board.Capture.Event("thermal-conclusion",new {time,decision.Conclusion,decision.Reason});
                        return decision.Reason;
                    }
                    command=rotary ? Math.Round(decision.CommandLoad*1000)*.001 : H723Setpoint.Milli(decision.CommandA)*.001;
                }
                Send(board,owner,mv,command);
            }
            throw new InvalidOperationException("失去试验调度节拍");
        }

        bool AboveTemperatureLimit(BoardSample sample,long delay)
        {
            return (Age(sample.MotorAgeMs,delay)<=thermal.AgeMs &&
                    (sample.MotorCentiC*.01>=thermal.CoilTripC ||
                    (sample.HasDriveTemp && sample.DriveCentiC*.01>=thermal.MosTripC))) ||
                (thermal.NtcRole=="monitor" && Age(sample.NtcAgeMs,delay)<=thermal.AgeMs &&
                    sample.NtcCentiC*.01>=thermal.NtcTripC);
        }

        static double Age(ushort age,long delay)
        {
            return age==BoardSample.UnknownAge ? double.PositiveInfinity : age+(double)delay;
        }

        void Send(H723Connection board,uint owner,ushort mv,double command)
        {
            var setpoint=rotary ? new H723Setpoint {Mode=H723Mode.Speed,SpeedRpm=speedRpm,CurrentA=rotaryCurrentLimitA,BrakeNm=command} :
                new H723Setpoint {Mode=H723Mode.Current,CurrentA=command,BrakeDirect=true,BrakeDirectMv=mv};
            board.Send(owner,setpoint);
        }

        string PhaseLabel(string phase)
        {
            switch (phase)
            {
                case "PreHeat": return "快速预热";
                case "SeekCurrent": return rotary ? "控温寻载" : "控温寻流";
                case "VerifyHold": return rotary ? "开环恒载复核" : "开环恒流复核";
                default: return rotary ? "恒速转动与判稳" : "恒流升温与判稳";
            }
        }

        protected override bool AnalyzeInterruptedMeasurement {get{return true;}}
        protected override uint? PreviewMotorLimitMilliA {get{return rotary?(uint?)20000:null;}}

        static double? Finite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? (double?)null : value;
        }

        static string Csv(double? value)
        {
            return value.HasValue && Finite(value.Value).HasValue ? value.Value.ToString("0.######",CultureInfo.InvariantCulture) : "";
        }

        protected override void SaveMeasurement()
        {
            using (var csv=new StreamWriter(Path.Combine(Folder,"measurement.csv"),false,new UTF8Encoding(true)))
            {
                csv.WriteLine("time_s,phase,cmd_current_a,actual_current_a,torque_nm,speed_rpm,angle_deg,coil_c,mos_c,ntc_c,ambient_c,delta_t_c,slope_k_per_h,pred_eq_c,pred_r2,brake_mv,bus_v,bus_a,derated" +
                    (rotary ? ",cmd_load_nm" : ""));
                foreach (var p in points)
                {
                    var s=p.sample;
                    var d=p.decision;
                    string row=string.Join(",",Csv(p.time),d.Phase,rotary?"":Csv(p.command),Csv(s.MotorCurrentMilliA*.001),Csv(p.torque),
                        Csv(s.SpeedMilliRpm*.001),Csv(p.angle),Csv(s.MotorCentiC*.01),Csv(p.mos),Csv(p.ntc),Csv(d.AmbientC),Csv(d.DeltaTC),
                        Csv(d.SlopeKPerH),"","",Csv(s.DacCommandMilliV),Csv(p.busV),Csv(p.busA),d.Derated?"1":"0");
                    csv.WriteLine(rotary ? row+","+Csv(p.command) : row);
                }
            }
            var end=latest ?? new ThermalDecision();
            var summary=new {
                conclusion=abort ?? end.Conclusion ?? "aborted_runtime", reason=abortReason ?? end.Reason,
                workMode=thermal.WorkMode,speedRpm,
                equilibriumCurrentA=abort==null?Finite(end.EquilibriumCurrentA):null,
                equilibriumLoadNm=abort==null?Finite(end.EquilibriumLoadNm):null,
                equilibriumTorqueNm=abort==null?Finite(end.EquilibriumTorqueNm):null,
                equilibriumCoilC=abort==null?Finite(end.EquilibriumCoilC):null,
                equilibriumMosC=abort==null?Finite(end.EquilibriumMosC):null,
                equilibriumDeltaC=abort==null?Finite(end.EquilibriumDeltaC):null,
                initialCoilC=latest==null?null:Finite(end.InitialCoilC), slopeKPerH=Finite(end.SlopeKPerH), mosSlopeKPerH=Finite(end.MosSlopeKPerH), derated=end.Derated,
                warmupS=Finite(end.HeatTimeS), stableFromS=Finite(end.StableSinceS), stableToS=points.Count>0?(double?)points[points.Count-1].time:null,
                windowStartS=Finite(end.WindowStartS), windowStartDeltaC=Finite(end.WindowStartDeltaTC),
                predictedEquilibriumC=(double?)null,
                fit=new {originS=(double?)null,amplitudeC=(double?)null,offsetC=(double?)null,tauS=(double?)null,r2=(double?)null}
            };
            File.WriteAllText(Path.Combine(Folder,"thermal-result.json"),new JavaScriptSerializer().Serialize(summary),Encoding.UTF8);
        }

        protected override string Analyze(string directory) { throw new NotSupportedException(); }
    }
}
