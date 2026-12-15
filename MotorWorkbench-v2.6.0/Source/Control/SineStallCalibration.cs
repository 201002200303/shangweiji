using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    internal sealed class SineStallCalibration
    {
        public double StiffnessNmPerDeg;
        public double PosStiffnessNmPerDeg;
        public double NegStiffnessNmPerDeg;
        public double PosContactDeg;
        public double NegContactDeg;
        public double AnchorAngleDeg;
        public double CmdAngleDeg;
        public double TrimPosDeg;
        public double TrimNegDeg;
        public double[] PosTqTable;
        public double[] PosAngTable;
        public double[] NegTqTable;
        public double[] NegAngTable;

        internal sealed class UnloadingCurve
        {
            readonly List<KeyValuePair<double,double>> samples=new List<KeyValuePair<double,double>>();
            internal void Observe(double torque,double angle,double peak,int sign)
            {
                double t=torque*sign;
                if (t<=0 || t>peak*1.1) return;
                if (samples.Count>0)
                {
                    var last=samples[samples.Count-1];
                    if (last.Key-t<peak*.012 || sign*(angle-last.Value)>0) return;
                }
                samples.Add(new KeyValuePair<double,double>(t,angle));
            }

            internal double Angle(double t,double loading,double peak)
            {
                if (samples.Count<3 || t>=samples[0].Key || t<=samples[samples.Count-1].Key) return loading;
                int hi=samples.FindIndex(p=>p.Key<=t);
                var a=samples[hi-1]; var b=samples[hi];
                double measured=a.Value+(b.Value-a.Value)*(a.Key-t)/(a.Key-b.Key);
                // Join smoothly to the loading branch at the reversal and outside measured coverage.
                double fade=Clamp(Math.Min(samples[0].Key-t,t-samples[samples.Count-1].Key)/(.12*peak),0,1);
                return loading+fade*(measured-loading);
            }
        }

        internal UnloadingCurve PosUnload, NegUnload;

        double BranchAngle(bool positive,double magnitude,bool rising,double peak)
        {
            double loading=positive ? LookupPosAngle(magnitude) : LookupNegAngle(magnitude);
            var unload=positive ? PosUnload : NegUnload;
            return rising==positive || unload==null ? loading : unload.Angle(magnitude,loading,peak);
        }

        public double LookupPosAngle(double torqueNm)
        {
            if (PosTqTable == null || PosTqTable.Length < 2)
                return PosContactDeg + torqueNm / PosStiffnessNmPerDeg;
            double t = Math.Max(0.0, torqueNm);
            int n = PosTqTable.Length;
            if (t <= PosTqTable[0])
            {
                double k0 = (PosTqTable[1] - PosTqTable[0]) / Math.Max(1e-4, PosAngTable[1] - PosAngTable[0]);
                return PosAngTable[0] - (PosTqTable[0] - t) / Clamp(k0, 0.3, 200.0);
            }
            if (t >= PosTqTable[n - 1])
            {
                int lo = Math.Max(0, n - 4);
                double dt = PosTqTable[n - 1] - PosTqTable[lo];
                double da = PosAngTable[n - 1] - PosAngTable[lo];
                double kTop = (dt > 0.2 && da > 0.05) ? Clamp(dt / da, 0.3, 200.0) : PosStiffnessNmPerDeg;
                return PosAngTable[n - 1] + (t - PosTqTable[n - 1]) / kTop;
            }
            int idx = Array.BinarySearch(PosTqTable, t);
            if (idx >= 0) return PosAngTable[idx];
            int hi = ~idx;
            int low = hi - 1;
            double frac = (t - PosTqTable[low]) / Math.Max(1e-6, PosTqTable[hi] - PosTqTable[low]);
            return PosAngTable[low] + frac * (PosAngTable[hi] - PosAngTable[low]);
        }

        public double LookupNegAngle(double absTorqueNm)
        {
            if (NegTqTable == null || NegTqTable.Length < 2)
                return NegContactDeg - absTorqueNm / NegStiffnessNmPerDeg;
            double t = Math.Max(0.0, absTorqueNm);
            int n = NegTqTable.Length;
            if (t <= NegTqTable[0])
            {
                double k0 = (NegTqTable[1] - NegTqTable[0]) / Math.Max(1e-4, NegAngTable[0] - NegAngTable[1]);
                return NegAngTable[0] + (NegTqTable[0] - t) / Clamp(k0, 0.3, 200.0);
            }
            if (t >= NegTqTable[n - 1])
            {
                int lo = Math.Max(0, n - 4);
                double dt = NegTqTable[n - 1] - NegTqTable[lo];
                double da = NegAngTable[lo] - NegAngTable[n - 1];
                double kTop = (dt > 0.2 && da > 0.05) ? Clamp(dt / da, 0.3, 200.0) : NegStiffnessNmPerDeg;
                return NegAngTable[n - 1] - (t - NegTqTable[n - 1]) / kTop;
            }
            int idx = Array.BinarySearch(NegTqTable, t);
            if (idx >= 0) return NegAngTable[idx];
            int hi = ~idx;
            int low = hi - 1;
            double frac = (t - NegTqTable[low]) / Math.Max(1e-6, NegTqTable[hi] - NegTqTable[low]);
            return NegAngTable[low] + frac * (NegAngTable[hi] - NegAngTable[low]);
        }

        internal static void BuildMonotoneCurve(List<KeyValuePair<double, double>> raw, bool positiveSide,
            double contactDeg, double peakTq, double peakDeg, out double[] tqOut, out double[] angOut)
        {
            var tqs = new List<double>();
            var angs = new List<double>();
            tqs.Add(0.0);
            angs.Add(contactDeg);
            if (raw != null && raw.Count > 0)
            {
                double lastT = 0.0;
                double lastA = contactDeg;
                for (int i = 0; i < raw.Count; i++)
                {
                    double t = raw[i].Key;
                    double a = raw[i].Value;
                    if (t <= lastT + 1e-4) continue;
                    if (positiveSide)
                    {
                        if (a < lastA) a = lastA;
                    }
                    else
                    {
                        if (a > lastA) a = lastA;
                    }
                    tqs.Add(t);
                    angs.Add(a);
                    lastT = t;
                    lastA = a;
                }
            }
            if (peakTq > tqs[tqs.Count - 1] + 1e-4)
            {
                double a = peakDeg;
                if (positiveSide && a < angs[angs.Count - 1]) a = angs[angs.Count - 1];
                if (!positiveSide && a > angs[angs.Count - 1]) a = angs[angs.Count - 1];
                tqs.Add(peakTq);
                angs.Add(a);
            }
            else if (tqs.Count > 1)
            {
                tqs[tqs.Count - 1] = Math.Max(peakTq, tqs[tqs.Count - 2] + 1e-3);
                angs[angs.Count - 1] = positiveSide?Math.Max(peakDeg,angs[angs.Count-2]):Math.Min(peakDeg,angs[angs.Count-2]);
            }
            tqOut = tqs.ToArray();
            angOut = angs.ToArray();
        }

        internal static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }


        readonly SinePhaseTracker phase=new SinePhaseTracker();
        internal double Next(TrialSineStallPlan sp,double elapsed,double dt,double? measured,out double targetNm,out double spdRpm,double sampleAgeS=0)
        {
            double kPos = Clamp(PosStiffnessNmPerDeg, 0.3, 200.0);
            double kNeg = Clamp(NegStiffnessNmPerDeg, 0.3, 200.0);
            double posContact = PosContactDeg;
            double negContact = NegContactDeg;
            double trimPos = TrimPosDeg;
            double trimNeg = TrimNegDeg;
            double backlashDeg = Math.Max(0.0, posContact - negContact);
            double omega = 2.0 * Math.PI / sp.PeriodS;
            double servoLeadS = phase.Advance(elapsed,sp.PeriodS,measured,sampleAgeS);
            double blendW = sp.PeakNm * 0.06;
            double cmdAngleDeg = CmdAngleDeg;

            double posStrokeDeg = Math.Max(.001, LookupPosAngle(sp.PeakNm) - posContact);
            double negStrokeDeg = Math.Max(.001, negContact - LookupNegAngle(sp.PeakNm));
            double maxTravelDeg = Math.Max(posStrokeDeg, negStrokeDeg);
            double posTrimLimit=posStrokeDeg*.25,negTrimLimit=negStrokeDeg*.25;

            double flankPeakDegS = maxTravelDeg * omega;
            double flankSpeedRpm = Clamp(flankPeakDegS / 6.0 * 2.5 + 4.0, 6.0, 80.0);
            double backlashSpeedRpm = Clamp(Math.Max(flankSpeedRpm, (backlashDeg / Math.Max(0.10, sp.PeriodS * 0.08)) / 6.0 * 1.6 + 4.0), 12.0, 90.0);

            targetNm = sp.PeakNm * Math.Sin(omega * elapsed);
            double leadTargetNm = sp.PeakNm * Math.Sin(omega * (elapsed + servoLeadS));

            if (measured.HasValue && elapsed > 0.25)
            {
                double refAligned = sp.PeakNm * Math.Sin(omega * Math.Max(0.0, elapsed - sampleAgeS));
                double tq=measured.Value;
                double err = refAligned - tq;
                if (refAligned >= sp.PeakNm * 0.70 && tq > sp.PeakNm * 0.30)
                    trimPos = Clamp(trimPos + (1.2 / kPos) * err * dt, -posTrimLimit, posTrimLimit);
                else if (refAligned <= -sp.PeakNm * 0.70 && tq < -sp.PeakNm * 0.30)
                    trimNeg = Clamp(trimNeg + (1.2 / kNeg) * err * dt, -negTrimLimit, negTrimLimit);
            }

            bool rising=Math.Cos(omega*(elapsed+servoLeadS))>=0;
            if (leadTargetNm >= blendW)
            {
                cmdAngleDeg = BranchAngle(true,leadTargetNm,rising,sp.PeakNm) + trimPos;
            }
            else if (leadTargetNm <= -blendW)
            {
                cmdAngleDeg = BranchAngle(false,-leadTargetNm,rising,sp.PeakNm) + trimNeg;
            }
            else
            {
                double u = (leadTargetNm + blendW) / (2.0 * blendW); // 0..1
                double thLo = BranchAngle(false,blendW,rising,sp.PeakNm) + trimNeg;
                double thHi = BranchAngle(true,blendW,rising,sp.PeakNm) + trimPos;
                cmdAngleDeg = thLo + u * (thHi - thLo);
            }

            spdRpm = Math.Abs(leadTargetNm) < sp.PeakNm * 0.20 ? backlashSpeedRpm : flankSpeedRpm;

            TrimPosDeg=trimPos;
            TrimNegDeg=trimNeg;
            return CmdAngleDeg=cmdAngleDeg;
        }
    }
}
