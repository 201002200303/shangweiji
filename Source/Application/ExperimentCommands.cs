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
            switch(input.Definition.operation)
            {
                case "plan": return new ModernTrialExecutor(RecipeExpansion.Expand(input,simulate),true);
                case "signed-triangle": return new TorqueCycleRun(input,simulate);
                default: throw new ArgumentException("不支持的试验动作 · "+input.Definition.operation);
            }
        }
    }
}
