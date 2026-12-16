using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // Torque and travel along the search direction are positive. Stored angles stay in shaft coordinates.
    internal sealed class PeakSearch
    {
        readonly TrialSineStallPlan plan;
        readonly double currentLimit, scale;
        readonly List<KeyValuePair<double,double>> curve = new List<KeyValuePair<double,double>>();
        readonly int sign;
        double referenceTorque, referenceAngle, lowTorque, lowAngle, localSlope, peakTorque;
        bool haveWindow, nearLoadedContact, limited;
        double freeRate, windowTime, windowAngle, windowTorque;
        double baselineTorque, baselineAngle;
        bool haveBaseline;
        internal double Stiffness, PeakAngle;

        internal PeakSearch(TrialSineStallPlan plan, double anchor, double currentLimit, PeakSearch positive)
        {
            this.plan=plan;
            this.currentLimit=currentLimit;
            sign=positive==null ? 1 : -1;
            scale=plan.RampScale;
            Stiffness=positive==null ? 200 : positive.Stiffness;
            freeRate=Clamp(plan.PeakNm*.01,.1,3)*scale;
        }

        static double Clamp(double x,double min,double max) { return Math.Max(min,Math.Min(max,x)); }
        internal double Target { get { return sign*plan.PeakNm; } }
        internal double Contact
        {
            get { return curve.Count==0 ? PeakAngle-sign*peakTorque/Stiffness :
                curve[0].Value-sign*curve[0].Key/Stiffness; }
        }

        internal void Table(double contact,out double[] torque,out double[] angle)
        {
            SineStallCalibration.BuildMonotoneCurve(curve,sign>0,contact,peakTorque,PeakAngle,out torque,out angle);
        }

        internal void RecordPeak(double angle,double torque)
        {
            PeakAngle=angle;
            peakTorque=sign*torque;
            double travel=sign*(angle-lowAngle);
            if (lowTorque>0 && travel>=.002) Stiffness=Math.Max(.001,(peakTorque-lowTorque)/travel);
        }

        internal bool Observe(double now,double command,double? measuredAngle,double torque,double amps,double rpm,bool newFeedback=true)
        {
            double t=sign*torque, peak=plan.PeakNm;
            plan.CheckPreparationTorque(torque);
            limited=Math.Abs(amps)>=currentLimit;
            if (!newFeedback || !measuredAngle.HasValue) return false;
            double angle=measuredAngle.Value;
            UpdateTravel(now,angle,t,command);
            if (t>0)
            {
                double travel=sign*(angle-referenceAngle);
                if (referenceTorque==0 && t>=peak*.005)
                {
                    referenceTorque=t;
                    referenceAngle=angle;
                }
                else if (referenceTorque>0 && travel>=.002 && t-referenceTorque>=Math.Max(.001,peak*.01))
                {
                    double slope=(t-referenceTorque)/travel;
                    localSlope=localSlope<=0 ? slope : localSlope+.35*(slope-localSlope);
                    referenceTorque=t;
                    referenceAngle=angle;
                }
                double last=curve.Count==0 ? 0 : curve[curve.Count-1].Key;
                if (t>=last+Math.Max(.001,peak*.015)) curve.Add(new KeyValuePair<double,double>(t,angle));
            }
            if (lowTorque==0 && t>=peak*.25) { lowTorque=t; lowAngle=angle; }
            if (t<peak*.96) return false;
            if (localSlope>0) Stiffness=localSlope;
            RecordPeak(angle,torque);
            return true;
        }

        void UpdateTravel(double now,double angle,double t,double command)
        {
            // Watch signed torque changes even while the unloaded sensor still reads the old sign.
            double band=Math.Max(.001,plan.PeakNm*.012);
            if ((sign>0 || Math.Abs(t)<=plan.PeakNm*.10) && (!haveBaseline || t<baselineTorque))
            {
                haveBaseline=true; baselineTorque=t; baselineAngle=angle;
            }
            if (haveBaseline && t-baselineTorque>=2*band && sign*(angle-baselineAngle)>.002)
                nearLoadedContact=true;
            if (!haveWindow)
            {
                haveWindow=true; windowTime=now; windowAngle=angle; windowTorque=t;
                return;
            }
            if (now-windowTime<.10) return;
            double travel=sign*(angle-windowAngle);
            double change=t-windowTorque;
            if (travel>=.002 && !limited)
            {
                if (nearLoadedContact && change>=band)
                    freeRate=Math.Min(freeRate,plan.PeakNm*.45*scale*travel/change);
                else if (Math.Abs(change)<band && Math.Abs(command-angle)<=Math.Max(.01,freeRate*.11))
                    freeRate=Math.Min(30*scale,freeRate*1.35);
            }
            windowTime=now; windowTorque=t; windowAngle=angle;
        }

        internal double Advance(double command,double? measuredAngle,double torque,double dt,out double speed)
        {
            double t=sign*torque, rate=freeRate;
            if(sign<0&&t<-.06*plan.PeakNm)rate=Math.Min(90,Math.Max(freeRate,-t/Stiffness));
            if (nearLoadedContact && localSlope>0)
            {
                double remaining=Clamp(1-t/plan.PeakNm,.08,1);
                double ramp=plan.PeakNm*Clamp(.55*remaining,.12,.55)*scale;
                double stiffness=localSlope>0 ? localSlope : Stiffness;
                rate=Clamp(ramp/stiffness,.0001,90);
            }
            rate=Math.Min(rate,90);
            speed=Clamp(rate/6*2.5+4,4,60);
            command+=sign*rate*Clamp(dt,.002,.05);
            if (!measuredAngle.HasValue) return command;
            double lead=Clamp(rate*.10,.002,15);
            return Clamp(command,measuredAngle.Value-lead,measuredAngle.Value+lead);
        }
    }
}
