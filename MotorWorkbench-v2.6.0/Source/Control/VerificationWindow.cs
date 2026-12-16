using System;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // All intervals use device acquisition ticks. Replayed and duplicate frames do not add weight.
    internal sealed class VerificationWindow
    {
        readonly double rpm;
        public readonly double allowed, speedTolerancePct;
        public readonly int settleMs,sampleMs,minSamples,maxGapMs;
        uint? first, previous, independent;
        double sum, errors;
        public readonly double targetNm;
        public int samples;
        public double? settledS;
        public double maxErrorNm;
        public double avgMeasuredNm {get{return samples>0 ? sum/samples : 0;}}
        public double avgErrorNm {get{return samples>0 ? errors/samples : 0;}}
        public bool settled {get{return settledS.HasValue;}}
        public bool complete {get;private set;}
        public bool passed {get{return complete && samples>=minSamples && (allowed<=0 || avgErrorNm<=allowed);}}
        public string Status {get{return !settled?"等待稳定超时":!complete||samples<minSamples?"独立有效样本不足":passed?"通过":"独立采样误差超限";}}

        internal VerificationWindow(double target,double speed,Map options=null)
        {
            targetNm=target;rpm=speed;
            settleMs=Option.Count(options,"settleMs",500);
            sampleMs=Option.Count(options,"sampleMs",1000);
            minSamples=Option.Count(options,"minSamples",10);
            maxGapMs=Option.Count(options,"maxGapMs",300);
            speedTolerancePct=Option.Read(options,"speedTolerancePct",10);
            allowed=Math.Max(Option.Read(options,"toleranceNm",.05),target*Option.Read(options,"tolerancePct",4)/100);
        }

        internal void Interrupt()
        {
            first=null;independent=null;previous=null;settledS=null;
            samples=0;sum=errors=maxErrorNm=0;complete=false;
        }

        internal void Observe(uint tick,double nm,double speed,int elapsedMs)
        {
            if(complete)return;
            if(previous.HasValue)
            {
                int delta=unchecked((int)(tick-previous.Value));
                if(delta<=0)return;
                if(maxGapMs>0 && delta>maxGapMs)Interrupt();
            }
            previous=tick;
            double error=Math.Abs(nm-targetNm);
            if(speedTolerancePct>0 && Math.Abs(speed-rpm)>Math.Abs(rpm)*speedTolerancePct/100) { Interrupt();return; }
            if(!settled)
            {
                if(allowed>0 && error>allowed) {first=null;return;}
                if(!first.HasValue) first=tick;
                if(unchecked(tick-first.Value)>=settleMs) settledS=elapsedMs*.001;
                return;
            }
            if(!independent.HasValue)independent=tick;
            sum+=nm; errors+=error; samples++;
            maxErrorNm=Math.Max(maxErrorNm,error);
            complete=unchecked(tick-independent.Value)>=sampleMs && samples>=minSamples;
        }
    }
}
