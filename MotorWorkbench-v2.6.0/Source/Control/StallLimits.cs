using System;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // Absent fields can have an acquisition default. An explicit null or nonpositive
    // value always disables that criterion. Never turn malformed input into "off".
    internal static class Option
    {
        internal static double Read(Map values,string key,double fallback=0)
        {
            object raw;
            if(values==null || !values.TryGetValue(key,out raw)) return fallback;
            if(raw==null) return 0;
            double n=ModernRequest.Dbl(values,key,double.NaN);
            if(raw is bool || double.IsNaN(n) || double.IsInfinity(n))
                throw new ArgumentException(key+" 需要有限数值或 null");
            return Math.Max(0,n);
        }
        internal static int Count(Map values,string key,int fallback)
        {
            double n=Read(values,key,fallback);
            if(n!=Math.Truncate(n)||n>int.MaxValue) throw new ArgumentException(key+" 需要整数");
            return (int)n;
        }
    }

    internal sealed class StallLimits
    {
        public readonly double slipRpm,slipDeg,tripNm,stopCurrentRatio;
        internal StallLimits(double rpm=0,double trip=0,double degrees=0,double ratio=0)
        {
            slipRpm=rpm; tripNm=trip; slipDeg=degrees; stopCurrentRatio=ratio;
        }

        internal static StallLimits ForTrial(Map step,bool sine)
        {
            string mode=sine?"sine_stall":"stall";
            if (ModernRequest.Str(step,"stallOptionsMode",mode)!=mode)
                throw new ArgumentException("堵转策略和滑移参数属于另一模式，请重新选择。");
            // Historical servoSlipRpm/servoTripNm and slip/trip belong to ordinary stall only.
            return sine ? new StallLimits(Option.Read(step,"slipRpm"),Option.Read(step,"tripNm"),
                Option.Read(step,"slipDeg"),Option.Read(step,"stopCurrentRatio")) : Parse(step);
        }

        internal static StallLimits Parse(Map p)
        {
            return new StallLimits(Option.Read(p,p.ContainsKey("slipRpm")?"slipRpm":p.ContainsKey("servoSlipRpm")?"servoSlipRpm":"slip"),
                Option.Read(p,p.ContainsKey("tripNm")?"tripNm":p.ContainsKey("servoTripNm")?"servoTripNm":"trip"),
                Option.Read(p,"slipDeg"),Option.Read(p,"stopCurrentRatio"));
        }

        internal void Check(double torque,double speed,double amps,double limit,double? travel)
        {
            if(tripNm>0 && Math.Abs(torque)>=tripNm)
                throw new InvalidOperationException("实测扭矩达到中止值 "+tripNm+" N·m");
            if(slipRpm>0 && Math.Abs(speed)>=slipRpm)
                throw new InvalidOperationException("达到滑移中止转速 "+slipRpm+" rpm");
            if(slipDeg>0 && travel.HasValue && Math.Abs(travel.Value)>=slipDeg)
                throw new InvalidOperationException("达到滑移中止角度 "+slipDeg+"°");
            if(stopCurrentRatio>0 && limit>0 && Math.Abs(amps)>=limit*stopCurrentRatio)
                throw new InvalidOperationException("达到电流早停比例 "+stopCurrentRatio);
        }
    }

    // The displacement origin belongs to one execution, never to a reusable compiled plan.
    internal sealed class StallMonitor
    {
        readonly StallLimits limits;
        readonly double current;
        double? origin;
        internal StallMonitor(StallLimits limits,double current,double? origin=null)
        {
            this.limits=limits; this.current=current; this.origin=origin;
        }
        internal void Check(BoardSample s,long delay)
        {
            double angle=s.AngleMilliDegrees*.001;
            if(limits.slipDeg>0)
            {
                if(s.AngleAgeMs==BoardSample.UnknownAge || s.AngleAgeMs+delay>250)
                    throw new InvalidOperationException("启用滑移角度监视时需要新鲜的角度反馈。");
                if(!origin.HasValue) origin=angle;
            }
            limits.Check(s.TorqueMilliNm*.001,s.SpeedMilliRpm*.001,s.MotorCurrentMilliA*.001,current,angle-origin);
        }
    }
}
