using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MotorWorkbench
{
    internal static class TrialMotion
    {
        public static IEnumerable<RunSample> Plan(Segment step, double start, int index, long round,
            string group, WorkbenchSettings settings, bool simulate, bool continuingCycle = false, double commandPeriod = 0)
        {
            double period = commandPeriod > 0 ? commandPeriod : WaveRunner.TrialPeriod(step);
            double time = start;
            int legs = step.IsPositionPair ? 2 : 1;
            for (int leg = 0; leg < legs; leg++)
            {
                double target = step.Offset + (leg == 1 ? step.Amplitude : 0);
                double legStart = time;
                double legDuration=LegDuration(step,leg);
                double from=leg==0?0:step.Offset;
                if (step.Action == StepAction.PositionTimed)
                {
                    double duration = leg == 0 ? step.FirstLegSeconds : step.Duration - step.FirstLegSeconds;
                    // A shaped leg already starts at the preceding checkpoint. Send that shared point once.
                    bool sharedStart = step.MotionCurve != "直接给定" && (leg > 0 || continuingCycle);
                    for (long tick = sharedStart ? 1 : 0; tick * period < duration - 1e-9; tick++)
                    {
                        double elapsed = tick * period;
                        var point = Point(index, round, group, start, legStart + elapsed, leg,
                            Curve(step, from, target, elapsed, legDuration), "按周期换向", false, period);
                        if (step.Mode == ControlMode.Position)
                            point.PositionVelocity = CurveVelocity(step, from, target, elapsed, legDuration);
                        yield return point;
                    }
                    time = legStart + duration;
                    yield return Point(index, round, group, start, time, leg, target, "检查角度", true, period);
                    continue;
                }

                double? steadySince = null;
                double? started = null;
                double? holdStarted = null;
                double? outOfBandSince = null;
                double longestSteady = 0;
                double? lastMeasured = null;
                bool reachedSpeed = false;
                bool outOfBand = false;
                for (long tick = 0; ; tick++)
                {
                    time = legStart + tick * period;
                    string state = step.IsPositionPair ? "等待到位" : reachedSpeed ? (outOfBand ? "保持中（转速波动）" : "保持中") : "等待到速";
                    double given=step.IsPositionPair?Curve(step,from,target,time-legStart,legDuration):target;
                    if(step.IsPositionPair&&time-legStart<legDuration)state="沿轨迹运行";
                    var sample = Point(index, round, group, start, time, leg, given, state, false, period);
                    if (step.Mode == ControlMode.Position)
                        sample.PositionVelocity = CurveVelocity(step, from, target, time-legStart, legDuration);
                    yield return sample;

                    double observedAt = simulate ? time : sample.FeedbackTime ?? sample.SentTime;
                    if (!started.HasValue) started = observedAt;
                    bool matches = (!step.IsPositionPair||time-legStart>=legDuration-1e-9) && (simulate || (sample.Measured.HasValue && sample.FeedbackTime.HasValue &&
                        (step.IsPositionPair
                            ? Math.Abs(target - sample.Measured.Value) <= settings.ArrivalDegrees && sample.Speed.HasValue && Math.Abs(sample.Speed.Value) <= settings.ArrivalRpm
                            : Math.Abs(target - sample.Measured.Value) <= settings.SpeedTolerance)));
                    if (matches && !steadySince.HasValue) steadySince = observedAt;
                    if (!matches) steadySince = null;
                    double steady = steadySince.HasValue ? observedAt - steadySince.Value : 0;
                    longestSteady = Math.Max(longestSteady, steady);
                    if (sample.FeedbackTime.HasValue && sample.Measured.HasValue) lastMeasured = sample.Measured;
                    double elapsed = observedAt - started.Value;
                    if (!reachedSpeed && (step.IsPositionPair || step.ArrivalTimeout > 0) && elapsed > step.ArrivalTimeout + 1e-9)
                        throw new IOException(step.Name + (step.IsPositionPair ? "：未到位，已超时。" :
                            SpeedTimeout("未到速", target, lastMeasured, longestSteady, settings.SpeedTolerance, settings.StableSeconds)));
                    if (step.IsPositionPair && steady >= settings.StableSeconds - 1e-9) break;
                    if (!step.IsPositionPair && !reachedSpeed && steady >= settings.StableSeconds - 1e-9)
                    {
                        reachedSpeed = true;
                        holdStarted = observedAt;
                    }
                    if (!step.IsPositionPair && reachedSpeed)
                    {
                        if (matches) outOfBandSince = null;
                        else
                        {
                            if (!outOfBandSince.HasValue) outOfBandSince = observedAt;
                            double driftSeconds = observedAt - outOfBandSince.Value;
                            if (driftSeconds > settings.StableSeconds + 1e-9)
                                throw new IOException(step.Name + string.Format(CultureInfo.InvariantCulture,
                                    "：保持期间持续偏离容差（目标 {0:0.###} rpm，容差 ±{1:0.###} rpm，末次反馈 {2}，持续偏离 {3:0.###} s，允许短时抖动 ≤{4:0.###} s）。",
                                    target, settings.SpeedTolerance,
                                    lastMeasured.HasValue ? lastMeasured.Value.ToString("0.###", CultureInfo.InvariantCulture) + " rpm" : "无转速反馈",
                                    driftSeconds, settings.StableSeconds));
                        }
                    }
                    outOfBand = !step.IsPositionPair && reachedSpeed && !matches;
                    if (reachedSpeed && holdStarted.HasValue && observedAt - holdStarted.Value >= step.Duration - 1e-9) break;
                }
                time += period;
            }
        }

        // Version 6 recipes begin the hold only after motor speed and the DYN load are both stable.
        internal static IEnumerable<RunSample> Coupled(Segment step, double start, int index, long round,
            string group, WorkbenchSettings settings, CoupledSafetyLimits limits, double period)
        {
            var phase = BoardStage.Stabilizing;
            double phaseStart=0, acquireStart=0, demand=0;
            double? stableSince=null;
            double timeout=step.ArrivalTimeout>0 ? step.ArrivalTimeout : 30;
            for(long tick=0;;tick++)
            {
                double elapsed=tick*period;
                if (phase==BoardStage.Loading)
                    demand=Math.Min(step.BrakeTargetNm,demand+step.CoupledLoad.RampNmPerSecond*period);
                if (phase==BoardStage.Unloading || phase==BoardStage.Stopping) demand=0;
                double rpm=phase==BoardStage.Stopping ? 0 : step.Offset;
                var point=Point(index,round,group,start,start+elapsed,-1,rpm,BoardStageText.Name(phase),false,period);
                point.BrakeDemand=demand;
                yield return point;

                if (point.BrakeMeasured.HasValue && Math.Abs(point.BrakeMeasured.Value)>=limits.OverloadTripNm)
                    throw new IOException(step.Name+" 达到旧配方设定的过载阈值。");
                bool atSpeed=point.Speed.HasValue && Math.Abs(point.Speed.Value-rpm)<=settings.SpeedTolerance;
                bool atLoad=point.BrakeMeasured.HasValue && Math.Abs(Math.Abs(point.BrakeMeasured.Value)-step.BrakeTargetNm)<=settings.CoupledTorqueTolerance;
                bool matches=phase==BoardStage.Loading ? (atSpeed && atLoad && demand>=step.BrakeTargetNm) : atSpeed;
                if (!matches) stableSince=null;
                else if(!stableSince.HasValue)stableSince=elapsed;
                bool stable=stableSince.HasValue && elapsed-stableSince.Value>=settings.StableSeconds-1e-9;
                var next=phase;
                switch(phase)
                {
                    case BoardStage.Stabilizing: if(stable)next=BoardStage.Loading; break;
                    case BoardStage.Loading: if(stable)next=BoardStage.Holding; break;
                    case BoardStage.Holding:
                        if(!atSpeed || !atLoad) { next=BoardStage.Loading; acquireStart=elapsed; }
                        else if(elapsed-phaseStart>=step.Duration)next=BoardStage.Unloading;
                        break;
                    case BoardStage.Unloading:
                        if(point.BrakeMeasured.HasValue && Math.Abs(point.BrakeMeasured.Value)<=.125)next=BoardStage.Stopping;
                        else if(elapsed-phaseStart>=1)throw new IOException(step.Name+" 卸载超时。");
                        break;
                    case BoardStage.Stopping:
                        if(stable) yield break;
                        if(elapsed-phaseStart>=1.5)throw new IOException(step.Name+" 停稳超时。");
                        break;
                }
                if((phase==BoardStage.Stabilizing || phase==BoardStage.Loading) && elapsed-acquireStart>=timeout)
                    throw new IOException(step.Name+" 等待转速与 DYN-200 负载双达标超时。");
                if(phase!=next) { phase=next; phaseStart=elapsed; stableSince=null; }
            }
        }

        private static string SpeedTimeout(string reason, double target, double? lastMeasured, double longestSteady,
            double tolerance, double required)
        {
            string last = lastMeasured.HasValue
                ? lastMeasured.Value.ToString("0.###", CultureInfo.InvariantCulture) + " rpm"
                : "无转速反馈";
            return string.Format(CultureInfo.InvariantCulture,
                "：{0}，已超时。目标 {1:0.###} rpm，容差 ±{2:0.###} rpm，末次反馈 {3}，最长连续达标 {4:0.###} s，要求 {5:0.###} s。",
                reason, target, tolerance, last, longestSteady, required);
        }

        internal static double LegDuration(Segment step,int leg) {
            if(!step.IsPositionPair||step.MotionCurve=="直接给定")return 0;
            return leg==0?step.FirstLegSeconds:step.Duration-step.FirstLegSeconds;
        }
        internal static double Curve(Segment step,double from,double target,double elapsed,double duration) {
            if(step.MotionCurve=="直接给定"||duration<=0)return target;
            double u=Math.Max(0,Math.Min(1,elapsed/duration));
            if(step.MotionCurve=="平滑正弦")u=(1-Math.Cos(Math.PI*u))/2;
            return from+(target-from)*u;
        }
        private static double CurveVelocity(Segment step,double from,double target,double elapsed,double duration) {
            if (duration <= 0 || elapsed >= duration) return 0;
            double slope = (target-from)/duration;
            return step.MotionCurve=="平滑正弦" ? slope*Math.PI/2*Math.Sin(Math.PI*elapsed/duration) : slope;
        }
        internal static Segment[] Preview(Segment step) {
            var result=new Segment[2];
            for(int leg=0;leg<2;leg++) {
                var part=step.Copy();part.Action=StepAction.Wave;part.JoinPrevious=false;part.PositionCycles=1;
                double ramp=LegDuration(step,leg);
                part.Duration=step.Action==StepAction.PositionTimed?(leg==0?step.FirstLegSeconds:step.Duration-step.FirstLegSeconds):ramp>0?ramp:1;
                double from=leg==0?0:step.Offset,target=step.Offset+(leg==1?step.Amplitude:0);
                part.Shape="CSV";part.Times=new double[101];part.Values=new double[101];
                for(int i=0;i<=100;i++){part.Times[i]=part.Duration*i/100;part.Values[i]=Curve(step,from,target,part.Times[i],ramp);}
                part.Offset=part.Values[0];part.Amplitude=0;result[leg]=part;
            }
            return result;
        }

        private static RunSample Point(int index, long round, string group, double start, double time,
            int leg, double target, string state, bool checkpoint, double period)
        {
            return new RunSample { Segment=index, Iteration=round, GroupName=group, PlannedTime=time, PeriodSeconds=period,
                LocalTime=time-start, PairStart=start, Leg=leg, Target=target, MotionState=state, Checkpoint=checkpoint,
                Event=checkpoint?"position_checkpoint":"sample" };
        }

        public static string PositionResult(RunSample sample, WorkbenchSettings settings)
        {
            if (!sample.Measured.HasValue) return "角度无法判定：未收到累计角度反馈";
            double error = sample.Measured.Value - sample.Target;
            return string.Format(CultureInfo.InvariantCulture, "{0} · 目标 {1:0.##}° / 实测 {2:0.##}° / 差 {3:+0.##;-0.##;0}°",
                Math.Abs(error)<=settings.ArrivalDegrees?"角度达标":"角度未到位",sample.Target,sample.Measured.Value,error);
        }
    }

    internal sealed class SpeedPeakCheck
    {
        private double start = double.NaN, minimum, maximum;
        private int index = -1;
        private long round, cycle = -1;
        private bool received, missing;

        public string Record(Segment step, RunSample sample, double tolerance)
        {
            if (step.Mode!=ControlMode.Velocity || step.Action!=StepAction.Wave || step.Frequency<=0) return null;
            double period = 1 / step.Frequency;
            long currentCycle = (long)Math.Floor(sample.LocalTime / period + 1e-9);
            double segmentStart = sample.PlannedTime - sample.LocalTime;
            if (sample.Segment!=index || sample.Iteration!=round || Math.Abs(segmentStart-start)>1e-8 || currentCycle!=cycle)
            {
                index=sample.Segment; round=sample.Iteration; cycle=currentCycle; start=segmentStart;
                received=false; missing=false; minimum=double.PositiveInfinity; maximum=double.NegativeInfinity;
            }
            if (sample.Measured.HasValue)
            {
                received=true;
                minimum=Math.Min(minimum,sample.Measured.Value);
                maximum=Math.Max(maximum,sample.Measured.Value);
            }
            else missing=true;
            double boundary = (cycle + 1) * period;
            if (sample.Event=="terminal" || boundary>sample.WindowEnd+1e-9 || sample.LocalTime+sample.PeriodSeconds<boundary-1e-9) return null;
            var full = step.Copy(); full.Duration=period;
            double low,high;
            full.GetRange(out low,out high);
            if (!received) return "峰值无法判定：该周期缺少转速反馈";
            bool matched = Math.Abs(maximum - high) <= tolerance && Math.Abs(minimum - low) <= tolerance;
            return string.Format(CultureInfo.InvariantCulture, "{0} · 周期 {1} · 给定 {2:0.##}/{3:0.##} · 实测 {4:0.##}/{5:0.##} · 差 {6:+0.##;-0.##;0}/{7:+0.##;-0.##;0} rpm",
                matched?"峰值达标":missing?"峰值无法判定：反馈不全":"转速未达峰值",cycle+1,high,low,maximum,minimum,maximum-high,minimum-low);
        }
    }
}
