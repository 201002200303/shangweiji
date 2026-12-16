using System;

namespace MotorWorkbench
{
    // Pure control calculation, with no device, file or UI dependencies.
    internal sealed class SignedTorqueController
    {
        readonly double ff, kp, ki, dead, integralLimit, slew, limit;
        double integral, command;
        internal SignedTorqueController(ExperimentInput p)
        {
            ff=p.Positive("ff"); kp=p.Number("kp"); ki=p.Number("ki"); dead=p.Number("dead");
            integralLimit=p.Positive("integral"); slew=p.Positive("slew"); limit=p.Positive("current");
            if (kp<0 || ki<0 || dead<0) throw new ArgumentException("比例、积分和死区不得为负");
        }
        static double Bound(double value,double max) { return Math.Max(-max,Math.Min(max,value)); }
        // Same normalized feed-forward and anti-windup as the signed controller, independent of the experiment package.
        internal SignedTorqueController(double kt,double maxA,double slewAps)
        {
            ff=1/kt;kp=.35/kt;ki=1.5/kt;dead=0;
            limit=maxA;integralLimit=maxA;slew=slewAps;
        }
        internal double Integral {get{return integral;}}
        internal double Next(double target,double measured,double dt)
        {
            double error=target-measured;
            error=Math.Sign(error)*Math.Max(0,Math.Abs(error)-dead);
            double feed=ff*target+kp*error;
            // Integrate only inside the reachable current interval or towards recovery.
            double lo=Math.Max(-limit,command-slew*dt),hi=Math.Min(limit,command+slew*dt);
            double delta=ki*error*dt;
            if(delta>0)delta=Math.Min(delta,Math.Max(0,hi-feed-integral));
            else delta=Math.Max(delta,Math.Min(0,lo-feed-integral));
            integral=Bound(integral+delta,integralLimit);
            command=Math.Max(lo,Math.Min(hi,feed+integral));
            return command;
        }
        internal static double Triangle(double phase,double period,double peak)
        {
            double u=phase/period;
            return peak*(u<.25 ? 4*u : u<.75 ? 2-4*u : 4*u-4);
        }
    }
}
