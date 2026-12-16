using System;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MotorWorkbench
{
    // One visit owns its reuse window. Lazy iteration also supports infinite
    // plans without expanding rounds or reading the clock during compilation.
    internal sealed class TrialScheduler
    {
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION is available on Windows 10 1803+.
        // An older kernel can still pace against QPC without a coarse Sleep(1).
        sealed class DeadlineWait : WaitHandle
        {
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
            static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes,string name,uint flags,uint access);
            [DllImport("kernel32.dll",SetLastError=true)]
            static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long dueTime,int period,
                IntPtr completion,IntPtr state,bool resume);

            readonly WaitHandle[] signals;
            readonly CancellationToken token;
            bool available;
            internal DeadlineWait(CancellationToken token)
            {
                this.token=token;
                SafeWaitHandle=CreateWaitableTimerEx(IntPtr.Zero,null,2,0x00100002);
                available=!SafeWaitHandle.IsInvalid;
                signals=new WaitHandle[]{token.WaitHandle,this};
            }
            internal void Until(Stopwatch clock,long deadline)
            {
                for(;;)
                {
                    token.ThrowIfCancellationRequested();
                    long left=deadline-clock.ElapsedTicks;
                    if(left<=0) return;
                    long units=left*10000000L/Stopwatch.Frequency;
                    if(available && units>6000)
                    {
                        long due=3500-units;
                        if(SetWaitableTimer(SafeWaitHandle,ref due,0,IntPtr.Zero,IntPtr.Zero,false))
                            WaitHandle.WaitAny(signals);
                        else available=false;
                    }
                    else if(units>180000) token.WaitHandle.WaitOne((int)(units/10000)-16);
                    else if(units>2500) Thread.Yield();
                    else Thread.SpinWait(24);
                }
            }
        }

        // Phase is measured from stage entry. Skip missed slots instead of
        // replaying late commands or adding handler time to each period.
        internal static IEnumerable<double> Ticks(H723Connection board, Stopwatch clock,
            CancellationToken token, bool synthetic=false)
        {
            long period=Math.Max(1,(long)Math.Round(Stopwatch.Frequency*board.PeriodMs/1000.0));
            long deadline,index=0;
            using(var timer=synthetic?null:new DeadlineWait(token))
            {
                deadline=clock.ElapsedTicks;
                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    yield return synthetic ? index++*board.PeriodMs*.001 : clock.Elapsed.TotalSeconds;
                    if(synthetic) continue;
                    deadline+=period;
                    long now=clock.ElapsedTicks;
                    if(now>=deadline) deadline+=((now-deadline)/period+1)*period;
                    timer.Until(clock,deadline);
                }
            }
        }

        internal sealed class Step
        {
            public TrialStepPlan Plan;
            public int Round;
            public double Duration;
        }
        readonly CompiledTrialPlan plan;
        readonly Func<double> now;
        readonly CancellationToken token;
        public readonly TrialGroupPlan Group;
        public readonly int GlobalRound;
        public readonly StageBudget Budget;
        readonly double start;

        TrialScheduler(CompiledTrialPlan plan, TrialGroupPlan group, int globalRound, Func<double> now, CancellationToken token)
        {
            this.plan = plan;
            this.now = now;
            this.token = token;
            Group = group;
            GlobalRound = globalRound;
            start = now();
            Budget = new StageBudget(plan, group, start);
        }

        public static IEnumerable<TrialScheduler> Visits(CompiledTrialPlan plan, Func<double> now, CancellationToken token)
        {
            for (int global = 1; plan.HasGlobalRound(global, now()); global++)
                foreach (var group in plan.Groups)
                {
                    token.ThrowIfCancellationRequested();
                    if (!plan.HasGlobalRound(global, now())) yield break;
                    yield return new TrialScheduler(plan, group, global, now, token);
                }
        }

        public IEnumerable<Step> Steps()
        {
            for (int round = 1; Group.HasRound(round, now()-start) && plan.HasGlobalRound(GlobalRound, now()); round++)
                foreach (var step in Group.Steps)
                {
                    token.ThrowIfCancellationRequested();
                    double duration = Budget.Duration(step, now());
                    if (duration <= TrialGroupPlan.MinimumRemainingS) yield break;
                    yield return new Step { Plan = step, Round = round, Duration = duration };
                }
        }
    }
}
