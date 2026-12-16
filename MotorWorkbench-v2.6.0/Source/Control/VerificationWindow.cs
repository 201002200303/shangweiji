using System;

namespace MotorWorkbench
{
    // All intervals use device acquisition ticks. Replayed and duplicate frames do not add weight.
    internal sealed class VerificationWindow
    {
        readonly double rpm;
        readonly double allowed;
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
        public bool passed {get{return complete && samples>=10 && avgErrorNm<=allowed;}}
        public string Status {get{return !settled?"等待稳定超时":!complete||samples<10?"独立有效样本不足":passed?"通过":"独立采样误差超限";}}

        internal VerificationWindow(double target,double speed)
        {
            targetNm=target;rpm=speed;
            allowed=Math.Max(.05,target*.04);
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
                if(delta>300)Interrupt();
            }
            previous=tick;
            double error=Math.Abs(nm-targetNm);
            if(Math.Abs(speed-rpm)>Math.Abs(rpm)*.1) { Interrupt();return; }
            if(!settled)
            {
                if(error>allowed) {first=null;return;}
                if(!first.HasValue) first=tick;
                if(unchecked(tick-first.Value)>=500) settledS=elapsedMs*.001;
                return;
            }
            if(!independent.HasValue)independent=tick;
            sum+=nm; errors+=error; samples++;
            maxErrorNm=Math.Max(maxErrorNm,error);
            complete=unchecked(tick-independent.Value)>=1000;
        }
    }
}
