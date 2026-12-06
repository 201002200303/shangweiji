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
        internal double Next(double target,double measured,double dt)
        {
            double error=target-measured;
            error=Math.Sign(error)*Math.Max(0,Math.Abs(error)-dead);
            double feed=ff*target+kp*error;
            double proposed=feed+integral;
            if (!(proposed>=limit && error>0 || proposed<=-limit && error<0))
                integral=Bound(integral+ki*error*dt,integralLimit);
            command+=Bound(Bound(feed+integral,limit)-command,slew*dt);
            return command;
        }
        internal static double Triangle(double phase,double period,double peak)
        {
            double u=phase/period;
            return peak*(u<.25 ? 4*u : u<.75 ? 2-4*u : 4*u-4);
        }
    }
}
