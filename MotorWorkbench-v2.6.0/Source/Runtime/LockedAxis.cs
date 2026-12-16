using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using Request=MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    // One owned run for a bidirectional staircase. It never writes a board setting.
    internal static class LockedAxis
    {
        internal static void Prepare(BoardActivityCoordinator.Lease lease,H723Connection b,uint owner,CurrentStallPlan plan,BoardV2Params p)
        {
            var clock=Stopwatch.StartNew();
            double timeout=2+(p.DacSlewMilliVPerS==0?0:p.DacRangeMilliV/(double)p.DacSlewMilliVPerS);
            uint? first=null;
            foreach(double time in TrialScheduler.Ticks(b,clock,lease.Token,b.FastForward))
            {
                if(time>timeout)throw new InvalidOperationException("抱闸等待超时，请核对 OUT1 指令、回采与反馈。");
                b.Send(owner,new H723Setpoint{Mode=H723Mode.Current,BrakeDirect=true,BrakeDirectMv=plan.lockMv});
                bool matches;long delay;var row=b.Snapshot(owner,out matches,out delay);
                if(!matches||!row.HasValue)continue;
                var s=row.Value;
                if(s.Stage!=BoardStage.LiveTrack || s.DacCommandMilliV!=plan.lockMv || s.DacAgeMs>100 ||
                    Math.Abs(s.DacMeasuredMilliV-plan.lockMv)>(p.DacMismatchMilliV==0?1500:p.DacMismatchMilliV))
                {first=null;continue;}
                plan.Check(s,b.FastForward?0:delay,p);
                if(!first.HasValue)first=s.TickMs;
                if(unchecked(s.TickMs-first.Value)>=300)return;
            }
        }

        internal sealed class Level
        {
            public double requested,amps,nm;
            public double? angle,t50;
            public int samples;
        }

        static Level Measure(BoardActivityCoordinator.Lease lease,uint owner,CurrentStallPlan plan,BoardV2Params p,double demand,double startA,ModernRunJournal log,double origin)
        {
            var b=lease.Board;
            var rows=new List<BoardSample>();
            var times=new List<double>();
            var clock=Stopwatch.StartNew();
            uint? last=null;
            double ramp=Math.Abs(demand-startA)/plan.slewAps;
            foreach(double t in TrialScheduler.Ticks(b,clock,lease.Token,b.FastForward))
            {
                if(t>ramp+.8)break;
                double a=startA+Math.Sign(demand-startA)*Math.Min(Math.Abs(demand-startA),t*plan.slewAps);
                b.Send(owner,new H723Setpoint{Mode=H723Mode.Current,CurrentA=a,BrakeDirect=true,BrakeDirectMv=plan.lockMv});
                bool matches;long delay;var row=b.Snapshot(owner,out matches,out delay);
                if(!matches||!row.HasValue)throw new InvalidOperationException("辨识反馈中断。");
                var s=row.Value;
                plan.Check(s,b.FastForward?0:delay,p);
                if(s.Stage!=BoardStage.LiveTrack||s.DacCommandMilliV!=plan.lockMv)
                    throw new InvalidOperationException("辨识时抱闸指令改变。");
                uint tick=unchecked(s.TickMs-s.TorqueAgeMs);
                if(last.HasValue && unchecked((int)(tick-last.Value))<=0)continue;
                last=tick;rows.Add(s);times.Add(t);
                log.Publish(ModernRunJournal.ToSample(s,origin+t,0,a,-1,0));
            }
            var tail=rows.Where((s,i)=>times[i]>=ramp+.5).ToArray();
            if(tail.Length<3)throw new InvalidOperationException("辨识末段独立扭矩点不足 3 个。");
            var level=new Level{requested=demand,samples=tail.Length,nm=tail.Average(s=>s.TorqueMilliNm*.001),
                amps=tail.Average(s=>s.MotorCurrentMilliA*.001),angle=tail.Where(s=>s.AngleAgeMs<=250).Select(s=>(double?)(s.AngleMilliDegrees*.001)).Average()};
            double from=rows[0].TorqueMilliNm*.001,change=level.nm-from;
            int index=rows.FindIndex(s=>(s.TorqueMilliNm*.001-from)*Math.Sign(change)>=Math.Abs(change)*.5);
            if(index>0)level.t50=times[index];
            return level;
        }

        internal static object Run(BoardActivityCoordinator.Lease lease,Dictionary<string,object> req,ModernRunJournal log,string identity)
        {
            var b=lease.Board; var p=b.ReadParams();
            if(identity!=Request.Str(req,"fixtureKey","") || Request.Str(req,"bootId","")!=p.BootId.ToString())
                throw new InvalidOperationException("装夹或板卡已变更，请重新核对。");
            double maxA=Request.Dbl(req,"maxA",0),volts=Request.Dbl(req,"volts",0);
            if(volts<=0||volts*1000>LimitReview.VoltageLimit(p)||maxA*1000>p.MotorLimitMilliA || maxA<.03)
                throw new ArgumentException("请核对板卡电压、电流上限，三档扫点至少需要 0.03 A。");
            var plan=new CurrentStallPlan(1,maxA,Request.Dbl(req,"slew",0),Request.Dbl(req,"slip",0),
                Request.Dbl(req,"trip",0),checked((ushort)Math.Round(volts*1000)));
            uint owner=lease.BeginRun();
            Prepare(lease,b,owner,plan,p);
            var rows=new List<Level>();
            double prev=0,t=0;
            foreach(int step in new[]{0,1,2,3,0,-1,-2,-3,0})
            {
                double a=maxA*step/3;
                rows.Add(Measure(lease,owner,plan,p,a,prev,log,t));
                t+=Math.Abs(a-prev)/plan.slewAps+.8;
                prev=a;
            }
            return AxisFit.Result(rows,b.IsVirtual,identity,Request.Str(req,"identify",""));
        }
    }
}