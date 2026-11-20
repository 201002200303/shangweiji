using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace JointBench
{
    internal static class Bootstrap
    {
        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveDependency;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 0)
            {
                RunWindow();
                return 0;
            }
            if (args.Length != 2) return 2;
            try
            {
                if (args[0] == "--self-test") { OfflineChecks.Run(args[1]); return 0; }
                if (args[0] == "--smoke-ui") { SmokeWindow(args[1]); return 0; }
                if (args[0] == "--ui-acceptance") return RunWindowChecks(args[1]);
                return 2;
            }
            catch (Exception error)
            {
                string file = args[0] == "--self-test" ? Path.Combine(args[1], "self-test.txt") : args[1] + ".error.txt";
                File.WriteAllText(file, error.ToString());
                return 1;
            }
        }

        private static Assembly ResolveDependency(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            string resource = null;
            if (name == "AntdUI") resource = "JointBench.AntdUI.dll";
            else if (name == "ScottPlot") resource = "JointBench.ScottPlot.dll";
            else if (name == "ScottPlot.WinForms") resource = "JointBench.ScottPlot.WinForms.dll";
            if (resource == null) return null;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var memory = new MemoryStream())
            {
                if (stream == null) return null;
                stream.CopyTo(memory);
                return Assembly.Load(memory.ToArray());
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunWindow() { Application.Run(new MainWindow()); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunWindowChecks(string directory) { return MainWindow.AcceptWindow(directory); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SmokeWindow(string file)
        {
            using (var window = new MainWindow { ShowInTaskbar = false, Opacity = 0 })
            {
                window.Show();
                window.ShowSimulationResult(OfflineChecks.Continuous());
                Application.DoEvents();
                using (var image = new Bitmap(window.Width, window.Height))
                {
                    window.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    TrialChart.SavePng(image, file);
                }
            }
        }
    }
}
