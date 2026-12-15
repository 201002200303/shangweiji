using System;

namespace MotorWorkbench
{
    // Fit the fundamental response y = d + a sin(wt) + b cos(wt) over
    // complete cycles. Use acquisition time, not packet arrival time.
    internal sealed class SinePhaseTracker
    {
        double period, omega, lead, nextLead, previousTime=-1, lastSample=-1;
        double ss, cc, sc, sy, cy, s, c, y;
        int cycle, bins, count;
        internal double Lead { get {return lead;} }

        void Clear()
        {
            ss=cc=sc=sy=cy=s=c=y=0;
            count=bins=0;
        }

        void Fit()
        {
            // Require actual measurements in all eight sectors, no extrapolation
            // across a missing part of a wave or a reversed response.
            if (bins!=255) return;
            double ss0=ss-s*s/count,cc0=cc-c*c/count,sc0=sc-s*c/count;
            double sy0=sy-s*y/count,cy0=cy-c*y/count;
            double a=sy0*cc0-cy0*sc0,b=cy0*ss0-sy0*sc0;
            if (!(a>0)) return;
            double phase=Math.Atan2(b,a);
            nextLead=Math.Max(0,Math.Min(Math.Min(.16,.10*period),lead-phase/omega));
        }

        internal double Advance(double elapsed,double periodS,double? value,double age)
        {
            if (period!=periodS || elapsed<previousTime)
            {
                period=periodS;omega=2*Math.PI/period;
                lead=nextLead=Math.Min(.16,.10*period);
                cycle=0;lastSample=-1;previousTime=elapsed;
                Clear();
            }
            double dt=elapsed-previousTime;
            previousTime=elapsed;
            if(value.HasValue)
            {
                double time=elapsed-age;
                if(time>=0 && time>lastSample)
                {
                    lastSample=time;
                    int index=(int)Math.Floor(time/period);
                    if(index!=cycle)
                    {
                        if (index==cycle+1) Fit();
                        cycle=index;
                        Clear();
                    }
                    double u=time/period-cycle;
                    double sn=Math.Sin(omega*time),cs=Math.Cos(omega*time);
                    bins|=1<<Math.Min(7,(int)(8*u));count++;
                    s+=sn;c+=cs;y+=value.Value;
                    ss+=sn*sn;cc+=cs*cs;sc+=sn*cs;
                    sy+=sn*value.Value;cy+=cs*value.Value;
                }
            }
            // Ease the phase change into the next wave; no change in peak or requested period.
            lead+=(nextLead-lead)*(1-Math.Exp(-dt/(period*.08)));
            return lead;
        }
    }
}
