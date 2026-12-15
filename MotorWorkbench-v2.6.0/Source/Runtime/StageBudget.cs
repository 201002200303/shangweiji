using System;

namespace MotorWorkbench
{
    // All inputs use the same monotonic run clock. Preparation consumes
    // explicitly timed groups/runs, but has no implicit sine seek timeout.
    internal sealed class StageBudget
    {
        readonly CompiledTrialPlan plan;
        readonly TrialGroupPlan group;
        readonly double groupStart;

        public StageBudget(CompiledTrialPlan plan, TrialGroupPlan group, double groupStart)
        {
            this.plan = plan;
            this.group = group;
            this.groupStart = groupStart;
        }

        public double Remaining(double elapsed)
        {
            return Math.Min(group.RemainingDurationS(elapsed - groupStart), plan.RemainingGlobalS(elapsed));
        }

        public double Duration(TrialStepPlan step, double elapsed)
        {
            return Math.Min(step.DurationS, Remaining(elapsed));
        }

        public void CheckPreparation(double elapsed)
        {
            if (Remaining(elapsed) > 0) return;
            bool global = plan.RemainingGlobalS(elapsed) <= 0;
            throw new InvalidOperationException(string.Format(
                "正弦辨识计入{0}时长，已用 {1:F3} s，设定 {2:F3} s。请调整{0}执行时长或选择按次数运行。",
                global ? "全局" : "组合", global ? elapsed : elapsed - groupStart,
                global ? elapsed + plan.RemainingGlobalS(elapsed) : group.RepeatDurationS));
        }
    }
}
