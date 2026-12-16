using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    internal sealed class BrakeCalibrationRunner
    {
        readonly object gate = new object();
        readonly List<Dictionary<string, object>> calPoints = new List<Dictionary<string, object>>();
        Dictionary<string, object> calVerifyResult;
        string calMessage = "";
        CalibrationFit fit;
        public long ConnectionId;
        internal Transmission Fixture;
        internal BoardV2Params ScanSettings;
        internal FeedforwardPoint[] Table;
        internal void InvalidateVerification()
        {
            lock (gate)
            {
                if (calVerifyResult!=null) calMessage="自检结果已失效";
                calVerifyResult=null;
            }
        }

        void CheckSensor(Dictionary<string,object> req, BoardV2Params settings)
        {
            if ((req.ContainsKey("connectionId") && Request.Str(req,"connectionId","")!=ConnectionId.ToString()) ||
                (req.ContainsKey("bootId") && Request.Str(req,"bootId","")!=settings.BootId.ToString()) ||
                (req.ContainsKey("dynDecimals") && Request.Encoded(req,"dynDecimals",0,6)!=settings.DynDecimals) ||
                (req.ContainsKey("dynSign") && Request.Encoded(req,"dynSign",-1,1)!=settings.DynSign))
                throw new ArgumentException("板卡连接、小数位或方向已改变，请重新读取后核对。");
        }
        internal static bool Fresh(BoardSample s,long delay,BoardV2Params p)
        {
            return s.Fault==BoardFault.None && s.TorqueAgeMs!=BoardSample.UnknownAge && s.MotorAgeMs!=BoardSample.UnknownAge &&
                delay>=0 && delay<=(p.TorqueMaxAgeMs==0 ? 300 : p.TorqueMaxAgeMs)-s.TorqueAgeMs &&
                delay<=(p.MotorMaxAgeMs==0 ? 200 : p.MotorMaxAgeMs)-s.MotorAgeMs;
        }
        internal static bool AcceptVerifySample(BoardSample s,bool matches,long delay,BoardV2Params settings,double rpm,ref uint? last)
        {
            if (!matches || s.Stage!=BoardStage.LiveTrack || !Fresh(s,delay,settings)) return false;
            uint tick=unchecked(s.TickMs-s.TorqueAgeMs);
            if (last.HasValue && unchecked((int)(tick-last.Value))<=0) return false;
            last=tick;
            return true;
        }
        double calProgress; string scannedAt, scanId, stopReason; object curve;

        internal sealed class CalibrationStatus
        {
            public string Message, ScannedAt, ScanId, StopReason; public object Curve;
            public CalibrationFit Fit;
            public double Progress;
            public Dictionary<string, object>[] Points;
            public Dictionary<string, object> Verification;
        }

        public CalibrationStatus Snapshot()
        {
            lock (gate) return new CalibrationStatus
            {
                ScannedAt = scannedAt, ScanId = scanId, StopReason = stopReason,
                Fit = fit, Curve = curve, Message = calMessage, Progress = calProgress, Points = calPoints.ToArray(), Verification = calVerifyResult
            };
        }

        internal static string FeedforwardKey(FeedforwardPoint[] ff)
        {
            if (ff == null || ff.Length == 0) return "";
            return string.Join(";", ff.Select(p => p.MilliV + ":" + p.TorqueMilliNm));
        }

        internal static List<FeedforwardPoint> CompressFeedforward(SortedDictionary<ushort, List<uint>> measuredByMv)
        {
            var full = new List<FeedforwardPoint> { new FeedforwardPoint(0, 0) };
            foreach (var kv in measuredByMv)
            {
                if (kv.Key == 0) continue;
                uint tMnm = (uint)Math.Round(kv.Value.Average(x => (double)x));
                if (tMnm > full[full.Count - 1].TorqueMilliNm)
                    full.Add(new FeedforwardPoint(tMnm, kv.Key));
            }
            if (full.Count <= 11) return full;

            // The board interpolates voltage by torque. Split where its voltage error is largest.
            var picked = new List<int> { 0, full.Count - 1 };
            while (picked.Count < 11)
            {
                int best = -1;
                double largest = -1, widest = -1;
                for (int span = 1; span < picked.Count; span++)
                {
                    int lo = picked[span-1], hi = picked[span];
                    for (int j = lo+1; j < hi; j++)
                    {
                        double expected = InterpolateVoltage(full[lo], full[hi], full[j].TorqueMilliNm);
                        double error = Math.Abs(full[j].MilliV - expected);
                        double spacing = Math.Min(full[j].MilliV-full[lo].MilliV, full[hi].MilliV-full[j].MilliV);
                        if (error > largest || (error == largest && spacing > widest))
                        {
                            best = j; largest = error; widest = spacing;
                        }
                    }
                }
                picked.Add(best);
                picked.Sort();
            }
            return picked.Select(idx => full[idx]).ToList();
        }

        static double InterpolateVoltage(FeedforwardPoint lo, FeedforwardPoint hi, uint torque)
        {
            return lo.MilliV + (hi.MilliV-lo.MilliV)*(double)(torque-lo.TorqueMilliNm)/(hi.TorqueMilliNm-lo.TorqueMilliNm);
        }

        static double VoltageAt(List<FeedforwardPoint> side, uint torque)
        {
            int hi = side.FindIndex(p => p.TorqueMilliNm >= torque);
            return hi == 0 ? side[0].MilliV : InterpolateVoltage(side[hi-1], side[hi], torque);
        }

        internal static List<FeedforwardPoint> SharedCurve(List<List<FeedforwardPoint>> sides)
        {
            uint top = sides.Min(side => side.Last().TorqueMilliNm);
            var measured = new SortedDictionary<ushort,List<uint>>();
            foreach (uint torque in sides.SelectMany(side => side.Select(p => p.TorqueMilliNm))
                        .Where(t => t <= top).Distinct().OrderBy(t => t))
            {
                ushort mv = (ushort)Math.Round(sides.Average(side => VoltageAt(side,torque)));
                measured[mv] = new List<uint> { torque };
            }
            return CompressFeedforward(measured);
        }

        // stepMv is the user's maximum spacing. Begin with a small probe and use measured local gain.
        internal static int NextVoltage(int mv, int previousMv, double torque, double previousTorque,
            double target, int stepMv, int maxMv, double noise)
        {
            int width = mv-previousMv;
            // Start at one representable DAC step. A large brake can reach the entire
            // range of a small module before an arbitrary fraction of the user step.
            if (width <= 0) return Math.Min(maxMv, mv+1);
            double rise = torque-previousTorque;
            double remaining=target-torque;
            double desired = remaining<=target*.025 ? remaining : Math.Min(target/10,remaining*.7);
            double step = rise > noise ? width*desired/rise : width*2.0;
            return mv + Math.Min(maxMv-mv, Math.Max(1,(int)Math.Round(Math.Min(step,Math.Min(stepMv,2*width)))));
        }

        sealed class ScanWindow
        {
            internal readonly int settleMs,sampleMs,minSamples,maxGapMs;
            internal readonly double speedTolerancePct,timeoutMs,overshootPct;
            internal readonly StallLimits limits;
            internal ScanWindow(Dictionary<string,object> p)
            {
                settleMs=Option.Count(p,"settleMs",500);
                sampleMs=Option.Count(p,"sampleMs",350);
                minSamples=Option.Count(p,"minSamples",2);
                maxGapMs=Option.Count(p,"maxGapMs",300);
                speedTolerancePct=Option.Read(p,"speedTolerancePct",25);
                limits=StallLimits.Parse(p);
                overshootPct=Option.Read(p,"overshootPct",1.5);
                timeoutMs=Option.Read(p,"pointTimeoutMs",settleMs+(double)sampleMs+1500);
            }
        }

        sealed class Reading
        {
            internal double Torque, Speed, Current, Noise;
            internal bool Steady, CurrentStop;
        }

        static Reading Measure(BoardActivityCoordinator.Lease lease, uint owner, double rpm, double currentA,
            int mv, ScanWindow window, StallMonitor monitor, BoardV2Params limits, ModernRunJournal journal)
        {
            var board = lease.Board;
            var watch = Stopwatch.StartNew();
            uint? settled = null, first = null, last = null, lastMotor = null;
            double sumT=0, sumSpeed=0, sumCurrent=0, minT=0, maxT=0;
            int count=0;
            Reading latest = null;
            double rampMs=limits.DacSlewMilliVPerS==0 ? 0 : 1000.0*Math.Abs(mv-(int)(board.Latest??new BoardSample()).DacCommandMilliV)/limits.DacSlewMilliVPerS;
            foreach(double elapsed in TrialScheduler.Ticks(board,watch,lease.Token,board.FastForward))
            {
                if(window.timeoutMs>0 && elapsed*1000>window.timeoutMs+rampMs) break;
                board.SendDebug(owner,rpm,currentA,(ushort)mv);
                bool matches; long delay;
                var feedback=board.Snapshot(owner,out matches,out delay);
                if (feedback.HasValue && matches)
                {
                    var s=feedback.Value;
                    journal.Publish(ModernRunJournal.ToSample(s,watch.Elapsed.TotalSeconds,0,rpm,-1,0));
                    bool fresh=Fresh(s, board.FastForward?0:delay, limits);
                    if (s.Fault!=BoardFault.None) throw new IOException("标定中板卡报告故障 · "+s.Fault);
                    double speed=s.SpeedMilliRpm/1000.0, t=Math.Abs(s.TorqueMilliNm/1000.0);
                    double amps=Math.Abs(s.MotorCurrentMilliA/1000.0);
                    if (fresh) monitor.Check(s,board.FastForward?0:delay);
                    if (fresh) latest=new Reading {Torque=t, Speed=speed, Current=amps};
                    if(fresh && s.Stage==BoardStage.DebugOpen && window.limits.stopCurrentRatio>0 && amps>=currentA*window.limits.stopCurrentRatio)
                    {
                        latest.CurrentStop=true;
                        return latest;
                    }
                    bool ready=fresh && s.Stage==BoardStage.DebugOpen && s.DacCommandMilliV==mv
                        && (window.speedTolerancePct<=0 || Math.Abs(speed-rpm)<=Math.Abs(rpm)*window.speedTolerancePct/100);
                    if(ready && last.HasValue && window.maxGapMs>0 &&
                        unchecked((int)(s.TickMs-s.TorqueAgeMs-last.Value))>window.maxGapMs) ready=false;
                    if (!ready)
                    {
                        settled=first=last=lastMotor=null;
                        count=0; sumT=sumSpeed=sumCurrent=0;
                    }
                    else
                    {
                        if (!settled.HasValue) settled=s.TickMs;
                        uint stamp=unchecked(s.TickMs-s.TorqueAgeMs);
                        uint motor=unchecked(s.TickMs-s.MotorAgeMs);
                        if (unchecked((int)(motor-settled.Value))>=window.settleMs &&
                            (!lastMotor.HasValue || unchecked((int)(motor-lastMotor.Value))>0) &&
                            (int)unchecked(stamp-settled.Value)>=window.settleMs &&
                            (!last.HasValue || (int)unchecked(stamp-last.Value)>0))
                        {
                            if (count==0) { first=stamp; minT=maxT=t; }
                            last=stamp; lastMotor=motor; count++;
                            minT=Math.Min(minT,t); maxT=Math.Max(maxT,t);
                            sumT+=t; sumSpeed+=speed; sumCurrent+=amps;
                            if (count>=window.minSamples && unchecked(stamp-first.Value)>=window.sampleMs)
                                return new Reading {Steady=true, Torque=sumT/count, Speed=sumSpeed/count,
                                    Current=sumCurrent/count, Noise=(maxT-minT)*.5};
                        }
                    }
                }
            }
            if (latest==null) throw new TimeoutException("未收到有效的转速与 DYN-200 扭矩采样。");
            return latest;
        }

        public void Finish(string message)
        {
            lock (gate) calMessage = message;
        }

        static double Range(double value, double min, double max, string field)
        {
            if (!(value >= min && value <= max))
                throw new ArgumentException(string.Format("标定参数 {0} 输入 {1}，允许 {2} 至 {3}。请核对标定向导及板卡设置。",field,value,min,max));
            return value;
        }

        public string Scan(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req, ModernRunJournal journal)
        {
            var b = lease.Board;
            var token = lease.Token;
            double maxTorqueNm = Range(Request.Dbl(req, "maxTorqueNm", 2.8), .001, int.MaxValue/1000d, "maxTorqueNm");
            double currentA = Range(Request.Dbl(req, "currentA", 1.0), DriveEncoding.LimitStepA, DriveEncoding.SpeedLimitA, "currentA");
            double speedRpm = Range(Request.Dbl(req, "speedRpm", 20.0), .001, DriveEncoding.MaxRpm, "speedRpm");
            int maxMv = (int)Range(Request.Int(req, "maxMv", 6000), 1, ushort.MaxValue, "maxMv");
            int stepMv = (int)Range(Request.Int(req, "stepMv", 500), 1, ushort.MaxValue, "stepMv");
            var window=new ScanWindow(req);
            bool bidirectional = Request.Bool(req, "bidirectional", false);
            var boardLimits = b.ReadParams();
            CheckSensor(req,boardLimits);
            ScanSettings = boardLimits.Clone();
            Range(currentA,0,boardLimits.MotorLimitMilliA/1000.0,"板卡相电流 A");
            Range(maxMv,0,LimitReview.VoltageLimit(boardLimits),"板卡 OUT1 mV");
            uint owner = lease.BeginRun();
            var sides = new List<List<FeedforwardPoint>>();
            var reasons = new List<string>();
            int dirCount=bidirectional ? 2 : 1;
            for (int dir=0; dir<dirCount; dir++)
            {
                double rpm=dir==0 ? speedRpm : -speedRpm;
                string direction=dir==0 ? "正向" : "反向";
                // Ratio stops this sweep with partial results. Other configured trips abort the run.
                var monitor=new StallMonitor(window.limits,0);
                var side=new List<FeedforwardPoint> { new FeedforwardPoint(0,0) };
                sides.Add(side);
                int mv=0, lowerMv=0, upperMv=-1;
                double lowerTorque=0, upperTorque=0;
                bool returning=false;
                string reason;
                while (true)
                {
                    lock (gate) calMessage=string.Format("{0}{1} · OUT1 = {2:0.000} V",direction,
                        returning ? "回到低档" : "扫点",mv/1000.0);
                    var point=Measure(lease,owner,rpm,currentA,mv,window,monitor,boardLimits,journal);
                    bool valid=point.Steady && !point.CurrentStop;
                    bool above=window.overshootPct>0 && point.Torque>maxTorqueNm*(1+window.overshootPct/100);
                    lock (gate)
                    {
                        calPoints.Add(new Dictionary<string,object> {
                            {"dir",dir==0 ? "+" : "-"},{"mv",mv},{"v",mv/1000.0},
                            {"torqueNm",point.Torque},{"torqueMnm",(int)Math.Round(point.Torque*1000)},
                            {"speedRpm",Math.Round(point.Speed,2)},{"phaseA",point.Current},
                            {"valid",valid && !above && !returning}
                        });
                        double fraction=Math.Max((double)mv/maxMv,Math.Min(1,point.Torque/maxTorqueNm));
                        calProgress=Math.Max(calProgress,.95*(dir+fraction)/dirCount);
                    }
                    if (!valid) { reason=point.CurrentStop ? "相电流达到设定比例 "+window.limits.stopCurrentRatio : "未取得连续稳速样本"; break; }
                    if (above && !returning)
                    {
                        upperMv=mv; upperTorque=point.Torque;
                        if (upperMv-lowerMv<=1) { reason="已到目标附近的电压分辨率"; break; }
                        mv=lowerMv; returning=true;
                        continue;
                    }
                    if (returning && above) { reason="低档复测已超过目标范围"; break; }
                    uint torque=(uint)Math.Round(point.Torque*1000.0);
                    if (!returning && mv>0 && torque>side.Last().TorqueMilliNm)
                        side.Add(new FeedforwardPoint(torque,(ushort)mv));
                    if (point.Torque>=maxTorqueNm) { reason="达到目标扭矩"; break; }
                    if (mv==maxMv) { reason="达到预设电压上限"; break; }
                    int next;
                    if (upperMv>=0)
                    {
                        int width=upperMv-mv;
                        if (width<=1) { reason="已到目标附近的电压分辨率"; break; }
                        double fraction=(maxTorqueNm-point.Torque)/(upperTorque-point.Torque);
                        next=mv+Math.Max(1,Math.Min(width-1,(int)Math.Round(width*Math.Max(.2,Math.Min(.8,fraction)))));
                    }
                    else next=NextVoltage(mv,lowerMv,point.Torque,lowerTorque,maxTorqueNm,stepMv,maxMv,Math.Max(.001,point.Noise));
                    lowerMv=mv; lowerTorque=point.Torque; mv=next; returning=false;
                }
                reasons.Add(direction+"："+reason);
            }
            string stopSummary=string.Join("；",reasons);
            var ff=SharedCurve(sides);
            var measuredFit=CalibrationFit.Estimate(calPoints,b.IsVirtual,bidirectional);
            measuredFit.conditions=string.Format("扫描记录 · {0} rpm · 设定 {1} A · 目标 {2} N·m · 电压上限 {3} V · {4}",
                speedRpm,currentA,maxTorqueNm,maxMv/1000.0,stopSummary);
            if (ff.Count<2) throw new IOException(stopSummary+"。有效范围内缺少递增的稳速扭矩点。");

            var stop = lease.StopMotion();
            if (!stop.Confirmed) throw new IOException(stop.Message);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                Table=ff.ToArray();
                fit = measuredFit;
                scannedAt = DateTimeOffset.Now.ToString("o");
                scanId = Guid.NewGuid().ToString("N");
                stopReason = stopSummary;
                curve = ff.ConvertAll(p => new { torqueMnm = p.TorqueMilliNm, mv = p.MilliV });
                calProgress = 1.0;
                calMessage = string.Format("标定完成（{0}）· 实测范围压缩为 {1} 点待写表，最大 {2:0.###} N·m @ {3:0.##} V，尚未写入板卡",
                    stopSummary, ff.Count, ff[ff.Count - 1].TorqueMilliNm / 1000.0, ff[ff.Count - 1].MilliV / 1000.0);
                if (ff.Last().TorqueMilliNm < maxTorqueNm*1000)
                    calMessage += string.Format(" · 未覆盖目标 {0:0.###} N·m",maxTorqueNm);
                return calMessage;
            }
        }

        public object Verify(BoardActivityCoordinator.Lease lease, Dictionary<string, object> req)
        {
            var b = lease.Board;
            double targetNm = Range(Request.Dbl(req, "targetNm", 1.5), .001, int.MaxValue/1000d, "targetNm");
            double currentA = Range(Request.Dbl(req, "currentA", 1.0), DriveEncoding.LimitStepA, DriveEncoding.SpeedLimitA, "currentA");
            double speedRpm = Range(Request.Dbl(req, "speedRpm", 20.0), .001, DriveEncoding.MaxRpm, "speedRpm");
            var settings = b.ReadParams();
            CheckSensor(req,settings);
            double boardLimitA = settings.MotorLimitMilliA / 1000.0;
            if (currentA > boardLimitA + 1e-6)
                throw new InvalidOperationException(string.Format(
                    "自检相电流上限 ({0:0.##} A) 超过当前板卡 RAM 上限 ({1:0.##} A)，请核对运行参数。",
                    currentA, boardLimitA));
            var targets = new List<double>();
            if (Request.Bool(req,"threeLoads",false))
            {
                double low=Range(Request.Dbl(req,"lowNm",0),.001,targetNm,"lowNm");
                double mid=Range(Request.Dbl(req,"middleNm",0),low,targetNm,"middleNm");
                if (!(low<mid && mid<targetNm)) throw new ArgumentException("请按低、中、高顺序输入三个不同目标。");
                targets.Add(low); targets.Add(mid);
            }
            targets.Add(targetNm);
            double timeout=Option.Read(req,"timeoutS",15);
            var monitor=new StallMonitor(StallLimits.Parse(req),currentA);
            var results=new List<VerificationWindow>();
            uint owner = lease.BeginRun();
            foreach(double target in targets)
            {
                var window=new VerificationWindow(target,speedRpm,req);
                results.Add(window);
                var sw=Stopwatch.StartNew();
                uint? last=null;
                foreach(double time in TrialScheduler.Ticks(b,sw,lease.Token,b.FastForward))
                {
                    int elapsed=(int)(time*1000);
                    if(window.complete || (timeout>0 && time>timeout+(window.settled ? (window.sampleMs+window.maxGapMs)*.001 : 0))) break;
                    b.Send(owner,new H723Setpoint{Mode=H723Mode.Speed,SpeedRpm=speedRpm,CurrentA=currentA,BrakeNm=target});
                    bool matches;long delay;
                    var sample=b.Snapshot(owner,out matches,out delay);
                    if(matches && sample.HasValue && Fresh(sample.Value,b.FastForward?0:delay,settings))
                        monitor.Check(sample.Value,b.FastForward?0:delay);
                    if(sample.HasValue && AcceptVerifySample(sample.Value,matches,b.FastForward?0:delay,settings,speedRpm,ref last))
                        window.Observe(last.Value,Math.Abs(sample.Value.TorqueMilliNm*.001),sample.Value.SpeedMilliRpm*.001,elapsed);
                    else if(!matches || !sample.HasValue || !Fresh(sample.Value,b.FastForward?0:delay,settings) ||
                        sample.Value.Stage!=BoardStage.LiveTrack)
                        window.Interrupt();
                    if(elapsed%100<b.PeriodMs) lock(gate) calMessage=string.Format("{0:G} N·m · {1} · {2:0.0} s",target,window.settled?"独立采样":"等待稳态",elapsed*.001);
                }
                if(!window.complete) break;
            }
            var end=results.Last();
            int cnt=end.samples;
            double avgMeas=end.avgMeasuredNm,avgErr=end.avgErrorNm,maxErr=end.maxErrorNm;
            bool passed=results.Count==targets.Count && results.All(x=>x.passed);
            var res = new Dictionary<string, object>
            {
                {"levels",results}, {"timeoutS",timeout}, {"status",passed?"通过":results.First(x=>!x.passed).Status},
                { "passed", passed }, { "currentA", currentA }, { "speedRpm", speedRpm }, { "connectionId", ConnectionId },
                { "targetNm", Math.Round(targetNm, 3) },
                { "avgMeasuredNm", Math.Round(avgMeas, 3) },
                { "avgErrorNm", Math.Round(avgErr, 3) },
                { "maxErrorNm", Math.Round(maxErr, 3) },
                { "samples", cnt },
                { "bootId", b.Features.BootId },
                { "dynDecimals", settings.DynDecimals }, { "dynSign", settings.DynSign },
                { "dynZeroMilliNm", settings.DynZeroMilliNm },
                { "feedforwardKey", FeedforwardKey(settings.Feedforward) },
                { "verifiedAt", DateTimeOffset.Now.ToString("o") }
            };
            lock (gate)
            {
                calVerifyResult = res;
                calMessage=passed ? "独立稳态验证通过 · "+results.Count+" 档" :
                    "验证未通过 · "+results.First(x=>!x.passed).Status;
            }
            return new { ok = true, verify = res };
        }

    }
}
