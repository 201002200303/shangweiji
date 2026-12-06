using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // Compile a package once. The session treats the resulting run like any other submission.
    internal static class ExperimentCommands
    {
        internal static TrialRun Compile(Dictionary<string,object> request)
        {
            var input=new ExperimentInput(request);
            bool simulate=ModernRequest.Bool(request,"simulate",true);
            TrialRun run;
            switch(input.Definition.operation)
            {
                case "plan": run=new ModernTrialExecutor(RecipeExpansion.Expand(input,simulate),true); break;
                case "signed-triangle": run=new TorqueCycleRun(input,simulate); break;
                default: throw new ArgumentException("不支持的试验动作 · "+input.Definition.operation);
            }
            run.Package=input.Definition;
            return run;
        }
    }
}
