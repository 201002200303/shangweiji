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
                Bootstrap.Initialize();
                BoardProtocolChecks.Run(args[1]);
                VirtualBoardChecks.Run();
                H723Checks.Run();
                BoardActivityChecks.Run();
                TrialPlanChecks.Run();
                ArchiveChecks.Run(args[0]);
                StiffnessChecks.Run();
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
