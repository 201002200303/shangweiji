using System;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // All intervals use device acquisition ticks. Replayed and duplicate frames do not add weight.
    // Stability (flat torque over settleMs) is evaluated separately from steady-state accuracy (avgErrorNm <= allowed).
    internal sealed class VerificationWindow
    {
        readonly double rpm;
        readonly double settleBandNm;
        readonly LinkedList<Tuple<uint, double>> window = new LinkedList<Tuple<uint, double>>();
        public readonly double allowed, speedTolerancePct;
        public readonly int settleMs,sampleMs,minSamples,maxGapMs;
        uint? previous, independent;
        int speedMiss;
        double sum, errors;
        public readonly double targetNm;
        public int samples;
        public double? settledS;
        public double maxErrorNm;
        public double avgMeasuredNm {get{return samples>0 ? sum/samples : 0;}}
        public double avgErrorNm {get{return samples>0 ? errors/samples : 0;}}
        public bool settled {get{return settledS.HasValue;}}
        public bool complete {get{return _complete;}}
        bool _complete;
        public bool passed {get{return _complete && samples>=minSamples && (allowed<=0 || avgErrorNm<=allowed);}}
        public string Status {get{return !settled?"等待稳定超时":!_complete||samples<minSamples?"独立有效样本不足":passed?"通过":"独立采样误差超限";}}

        internal VerificationWindow(double target,double speed,Map options=null)
        {
            targetNm=target;rpm=speed;
            settleMs=Option.Count(options,"settleMs",500);
            sampleMs=Option.Count(options,"sampleMs",1000);
            minSamples=Option.Count(options,"minSamples",10);
            maxGapMs=Option.Count(options,"maxGapMs",300);
            speedTolerancePct=Option.Read(options,"speedTolerancePct",20);
            allowed=Math.Max(Option.Read(options,"toleranceNm",.5),target*Option.Read(options,"tolerancePct",10)/100);
            settleBandNm=Math.Max(0.8, Math.Max(allowed * 1.2, target * 0.12));
        }

        internal void Interrupt()
        {
            window.Clear();independent=null;previous=null;settledS=null;speedMiss=0;
            samples=0;sum=errors=maxErrorNm=0;_complete=false;
        }

        internal void Observe(uint tick,double nm,double speed,int elapsedMs)
        {
            if(_complete)return;
            if(previous.HasValue)
            {
                int delta=unchecked((int)(tick-previous.Value));
                if(delta<=0)return;
                if(maxGapMs>0 && delta>maxGapMs)Interrupt();
            }
            previous=tick;
            if(speedTolerancePct>0 && Math.Abs(speed-rpm)>Math.Abs(rpm)*speedTolerancePct/100)
            {
                speedMiss++;
                if(speedMiss>=3) Interrupt();
                return;
            }
            speedMiss=0;
            double error=Math.Abs(nm-targetNm);
            if(!settled)
            {
                if(settleMs<=0) { settledS=elapsedMs*.001; return; }
                window.AddLast(Tuple.Create(tick, nm));
                // Retain the last observation at or before the cutoff even when ticks skip it.
                while(window.Count>1 && unchecked((int)(tick-window.First.Next.Value.Item1))>=settleMs)
                    window.RemoveFirst();
                if(window.Count>=2 && unchecked((int)(tick-window.First.Value.Item1))>=settleMs)
                {
                    double lo=double.PositiveInfinity, hi=double.NegativeInfinity;
                    foreach(var item in window) { if(item.Item2<lo)lo=item.Item2; if(item.Item2>hi)hi=item.Item2; }
                    if(hi-lo<=settleBandNm) settledS=elapsedMs*.001;
                }
                return;
            }
            if(!independent.HasValue)independent=tick;
            sum+=nm; errors+=error; samples++;
            maxErrorNm=Math.Max(maxErrorNm,error);
            _complete=unchecked((int)(tick-independent.Value))>=sampleMs && samples>=minSamples;
        }
    }
}
