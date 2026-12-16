using System;
using System.Diagnostics;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // Acquisition is a separate stage. A locked load keeps its seek speed until
    // the board has accepted direct voltage. Fixed voltage starts at zero effort.
    internal sealed class VoltageConfirmation
    {
        public readonly double stableMs,toleranceMv,timeoutS;
        public readonly int maxAgeMs;
        internal readonly bool ConfirmOnReuse;

        internal VoltageConfirmation(Map step,bool automatic=false,bool stall=false)
        {
            ConfirmOnReuse=!automatic;
            stableMs=Option.Read(step,"out1StableMs",stall?Option.Read(step,"lockStableMs",300):automatic?0:200);
            toleranceMv=Option.Read(step,"out1ToleranceMv",stall?-1:automatic?0:100);
            timeoutS=Option.Read(step,"out1TimeoutS",-1);
            maxAgeMs=Option.Count(step,"out1MaxAgeMs",100);
        }

        internal bool CanContinue(VoltageConfirmation previous,H723Connection board,uint owner,ushort target,BoardV2Params settings)
        {
            if(previous==null || stableMs!=previous.stableMs || toleranceMv!=previous.toleranceMv ||
               maxAgeMs!=previous.maxAgeMs) return false;
            bool owned; long delay;
            var row=board.Snapshot(owner,out owned,out delay);
            return owned && row.HasValue && row.Value.Fault==BoardFault.None &&
                Matches(row.Value,board.FastForward?0:delay,target,settings);
        }

        internal bool Matches(BoardSample s,long delay,ushort target,BoardV2Params settings)
        {
            double tolerance=toleranceMv<0?(settings.DacMismatchMilliV==0?1500:settings.DacMismatchMilliV):toleranceMv;
            return s.Stage==BoardStage.LiveTrack && s.DacCommandMilliV==target &&
                s.DacAgeMs!=BoardSample.UnknownAge && (maxAgeMs<=0 || s.DacAgeMs+delay<=maxAgeMs) &&
                (tolerance<=0 || Math.Abs(s.DacMeasuredMilliV-target)<=tolerance);
        }

        internal void Wait(H723Connection board,uint owner,BoardV2Params settings,TrialAutoLoadPlan load,
            ushort target,double remaining,CancellationToken token,Action<BoardSample,long> observe=null)
        {
            var hold=new H723Setpoint{Mode=H723Mode.Current,BrakeDirect=true,BrakeDirectMv=target};
            if(load!=null)
            {
                hold.Mode=H723Mode.Speed;
                hold.SpeedRpm=load.SpeedRpm;
                hold.CurrentA=load.CurrentA;
            }
            var clock=Stopwatch.StartNew();
            double ramp=settings.DacSlewMilliVPerS==0?0:settings.DacRangeMilliV/(double)settings.DacSlewMilliVPerS;
            double timeout=timeoutS<0?ramp+stableMs*.001+2:timeoutS;
            uint? first=null,last=null;
            var before=board.Latest;
            if(before.HasValue) last=unchecked(before.Value.TickMs-before.Value.DacAgeMs);
            foreach(double t in TrialScheduler.Ticks(board,clock,token,board.FastForward))
            {
                if(t>=remaining || (timeout>0 && t>timeout))
                    throw new TimeoutException("等待 OUT1 指令与回采稳定超时，未开始波形。");
                board.Send(owner,hold);
                bool matches; long delay;
                var row=board.Snapshot(owner,out matches,out delay);
                if(!matches || !row.HasValue){first=null;continue;}
                var s=row.Value;
                if(board.FastForward) delay=0;
                if(observe!=null) observe(s,delay);
                if(!Matches(s,delay,target,settings)) {first=null;continue;}
                uint stamp=unchecked(s.TickMs-s.DacAgeMs);
                if(last.HasValue)
                {
                    int gap=unchecked((int)(stamp-last.Value));
                    if(gap<=0) continue;
                    if(maxAgeMs>0 && gap>maxAgeMs) first=null;
                }
                last=stamp;
                if(!first.HasValue) first=stamp;
                if(unchecked(stamp-first.Value)>=stableMs) return;
            }
        }
    }
}
