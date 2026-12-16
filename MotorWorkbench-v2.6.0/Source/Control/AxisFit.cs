using System;
using System.Collections.Generic;
using System.Linq;
using Level=MotorWorkbench.LockedAxis.Level;

namespace MotorWorkbench
{
    internal static class AxisFit
    {
        internal sealed class Line
        {
            public double slope,intercept,r2;
        }
        static Line Fit(Level[] points,Func<Level,double> x,Func<Level,double> y)
        {
            if(points.Length<3)return null;
            double mx=points.Average(x),my=points.Average(y);
            double xx=points.Sum(p=>Math.Pow(x(p)-mx,2)),yy=points.Sum(p=>Math.Pow(y(p)-my,2));
            double xy=points.Sum(p=>(x(p)-mx)*(y(p)-my));
            if(xx<=0 || yy<=0 || xy<=0)return null;
            return new Line{slope=xy/xx,intercept=my-mx*xy/xx,r2=Math.Min(1,xy*xy/(xx*yy))};
        }

        internal static object Result(List<Level> rows,bool simulation,string fixtureKey,string kind)
        {
            bool dynamicTest=kind=="dynamic";
            Func<Level,double> x=dynamicTest?(Func<Level,double>)(p=>p.nm):p=>p.amps;
            Func<Level,double> y=dynamicTest?(Func<Level,double>)(p=>p.angle.Value):p=>p.nm;
            var valid=rows.Where(p=>p.nm*p.requested>0 && p.amps*p.requested>0 && (!dynamicTest||p.angle.HasValue));
            var plus=Fit(valid.Where(p=>p.requested>0).ToArray(),x,y);
            var minus=Fit(valid.Where(p=>p.requested<0).ToArray(),x,y);
            double? gain=plus==null||minus==null?(double?)null:(plus.slope+minus.slope)/2;
            double? t50=rows.Where(p=>p.requested!=0).Average(p=>p.t50);
            return new {kind,fixtureKey,simulation,at=DateTimeOffset.Now.ToString("o"),plus,minus,rows,
                kt=dynamicTest?null:gain,stiffness=dynamicTest?1/gain:null,
                clearanceDeg=dynamicTest&&gain.HasValue?(double?)Math.Abs(plus.intercept-minus.intercept):null,
                t50,frictionNm=!dynamicTest&&gain.HasValue?(double?)Math.Abs(plus.intercept-minus.intercept)/2:null};
        }
    }
}