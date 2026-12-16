using System;
namespace MotorWorkbench
{
    internal static class ModernRegression
    {
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                ExperimentCatalog.Folder=System.IO.Path.Combine(args[0],"test-packages");
                Bootstrap.Initialize();
                Environment.SetEnvironmentVariable("MWB_TEST_DATA",args[0]);
                WorkbenchChecks.Run();
                ControlUpgradeChecks.Run();
                if(args.Length==3 && args[2]=="quick")
                {
                    BoardProtocolChecks.Run(args[1]);
                    TrialPlanChecks.Run();
                    WorkspaceChecks.Run();
                    Console.WriteLine("PASS quick checks only. Run full verification before release.");
                    return 0;
                }
                TransmissionChecks.Run();
                VirtualFixtureChecks.Run();
                BenchPlanChecks.Run();
                CalibrationPipelineChecks.Run();
                ControlAudit.Run();
                BoardProtocolChecks.Run(args[1]);
                VirtualBoardChecks.Run();
                H723Checks.Run();
                BoardActivityChecks.Run();
                TrialPlanChecks.Run();
                ArchiveChecks.Run(args[0]);
                StiffnessChecks.Run();
                ThermalEquilibriumChecks.Run();
                WorkspaceChecks.Run();
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
