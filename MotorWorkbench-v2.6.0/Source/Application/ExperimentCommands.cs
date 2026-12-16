using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // Compile a package once. The session treats the resulting run like any other submission.
    internal static class ExperimentCommands
    {
        internal static TrialRun Compile(Dictionary<string,object> request,Func<Dictionary<string,object>> fixture=null)
        {
            var input=new ExperimentInput(request);
            bool simulate=ModernRequest.Bool(request,"simulate",true);
            TrialRun run;
            switch(input.Definition.operation)
            {
                case "plan":
                    run=new ModernTrialExecutor(RecipeExpansion.Expand(input,simulate),true,fixture==null?null:fixture());
                    break;
                case "signed-triangle": run=new TorqueCycleRun(input,simulate); break;
                case "thermal-equilibrium": run=new ThermalEquilibriumRun(input,simulate); break;
                default: throw new ArgumentException("不支持的试验动作 · "+input.Definition.operation);
            }
#if MWB_GUI_ACCEPTANCE
            // Use the real-time clock when exercising live controls in WebView2.
            if (run.Preview && ModernRequest.Bool(request,"guiRealtime",false))
                run.Accelerate=false;
            // Keep thermally accelerated previews observable in WebView2.
            if (run.Preview && run is ThermalEquilibriumRun && ModernRequest.Bool(request,"guiPaced",false))
                ((ThermalEquilibriumRun)run).PaceGuiSamples=true;
#endif
            run.Package=input.Definition;
            return run;
        }
    }
}
