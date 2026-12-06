using System;
using System.Collections.Generic;
using System.Threading;

namespace MotorWorkbench
{
    // One visit owns its reuse window. Lazy iteration also supports infinite
    // plans without expanding rounds or reading the clock during compilation.
    internal sealed class TrialScheduler
    {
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
