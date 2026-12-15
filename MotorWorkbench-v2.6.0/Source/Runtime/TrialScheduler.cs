using System;
using System.Collections.Generic;
using System.Threading;

namespace MotorWorkbench
{
    // One visit owns its reuse window. Lazy iteration also supports infinite
    // plans without expanding rounds or reading the clock during compilation.
    internal sealed class TrialScheduler
    {
        // Stream stages share cancellation and pacing. Only accelerated simulation uses command time.
        internal static IEnumerable<double> Ticks(H723Connection board, System.Diagnostics.Stopwatch clock,
            CancellationToken token, bool synthetic=false)
        {
            double elapsed=0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                yield return synthetic ? elapsed : clock.Elapsed.TotalSeconds;
                if (synthetic) elapsed+=board.PeriodMs/1000.0;
                else token.WaitHandle.WaitOne(board.PeriodMs);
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
