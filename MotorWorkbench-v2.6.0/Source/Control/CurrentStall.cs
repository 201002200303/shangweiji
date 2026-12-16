using System;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    internal sealed class CurrentStallPlan
    {
        public readonly double kt,maxA,slewAps,frictionA,resolutionNm,gain;
        public readonly ushort lockMv;
        public readonly string sensitivity;
        public readonly StallLimits limits;
        public readonly VoltageConfirmation confirmation;

        internal CurrentStallPlan(double k,double amps,double slew,double slip,double trip,ushort mv)
            :this(k,amps,slew,mv,new StallLimits(slip,trip),0,"balanced",null) {}

        internal CurrentStallPlan(double k,double amps,double slew,ushort mv,StallLimits limits,
            double friction,string sensitivity,Map options)
        {
            if(!(k>0 && !double.IsInfinity(1/k) && amps>0 && amps<=327.67 && slew>0 && mv>0))
                throw new ArgumentException("电流堵转需要有效 K_eff、抱闸电压、正电流斜率与不超过 327.67 A 的正限流。");
            switch(sensitivity)
            {
                case "smooth": gain=.55; break;
                case "balanced": gain=1; break;
                case "fast": gain=1.6; break;
                default: throw new ArgumentException("未知堵转灵敏度 "+sensitivity);
            }
            kt=k; maxA=amps; slewAps=slew; lockMv=mv; this.limits=limits;
            this.sensitivity=sensitivity; frictionA=friction; resolutionNm=k*.01;
            confirmation=new VoltageConfirmation(options,stall:true);
        }

        internal void Check(BoardSample s,long delay,BoardV2Params p)
        {
            if(!BrakeCalibrationRunner.Fresh(s,delay,p))
                throw new InvalidOperationException("电流堵转需要新鲜的扭矩、转速反馈且无故障。");
        }
    }

    // Keep the signed-triangle package controller independent. Only a new
    // DYN acquisition may change PI. Feedforward follows each scheduled reference.
    internal sealed class CurrentStallLoop
    {
        readonly CurrentStallPlan plan;
        readonly BoardV2Params settings;
        readonly StallMonitor monitor;
        uint? stamp,commandStamp;
        double command,integral,proportional;
        internal CurrentStallLoop(CurrentStallPlan model,BoardV2Params p,StallMonitor monitor=null)
        {
            plan=model; settings=p; this.monitor=monitor??new StallMonitor(model.limits,model.maxA);
        }
        internal H723Setpoint Demand(double target,BoardSample s,long delay)
        {
            plan.Check(s,delay,settings);
            monitor.Check(s,delay);
            if(!plan.confirmation.Matches(s,delay,plan.lockMv,settings))
                throw new InvalidOperationException("抱闸状态或指令电压已改变。");
            uint sample=unchecked(s.TickMs-s.TorqueAgeMs);
            int elapsed=commandStamp.HasValue?unchecked((int)(s.TickMs-commandStamp.Value)):0;
            if(elapsed<0) throw new InvalidOperationException("板卡时钟回退。");
            commandStamp=s.TickMs;
            double step=plan.slewAps*elapsed*.001;
            double lo=Math.Max(-plan.maxA,command-step),hi=Math.Min(plan.maxA,command+step);
            double ff=Math.Sign(target)*plan.frictionA+target/plan.kt;
            int delta=stamp.HasValue?unchecked((int)(sample-stamp.Value)):0;
            if(!stamp.HasValue || delta>0)
            {
                stamp=sample;
                double error=(target-s.TorqueMilliNm*.001)*plan.gain/plan.kt;
                proportional=.35*error;
                double increment=1.5*error*delta*.001;
                double raw=ff+proportional+integral;
                if(increment>0) increment=Math.Min(increment,Math.Max(0,hi-raw));
                else increment=Math.Max(increment,Math.Min(0,lo-raw));
                integral=Math.Max(-plan.maxA,Math.Min(plan.maxA,integral+increment));
            }
            command=Math.Max(lo,Math.Min(hi,ff+proportional+integral));
            return new H723Setpoint{Mode=H723Mode.Current,CurrentA=command,BrakeDirect=true,BrakeDirectMv=plan.lockMv};
        }
    }
}
