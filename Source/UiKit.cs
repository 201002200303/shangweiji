using System;

using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class Bootstrap
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Initialize();
            Run(args);
        }

        internal static void Initialize()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveDependency;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }

        private static Assembly ResolveDependency(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != "Microsoft.Web.WebView2.Core" && name != "Microsoft.Web.WebView2.WinForms") return null;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MotorWorkbench." + name + ".dll"))
            {
                if (stream == null) return null;
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return Assembly.Load(memory.ToArray());
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run(string[] args)
        {
            bool headless = false;
            int port = 0;
            if (args != null)
            {
                foreach (var a in args)
                {
                    if (a == "--headless") headless = true;
                    else if (a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(a.Substring(7), out port);
                }
            }
            if (headless)
            {
                if (port <= 0) throw new ArgumentException("--headless requires --port");
                using (var bridge = new ModernBridge(port,true,SessionEnvelope.Parse(args)))
                using(var input=new System.IO.StreamReader(Console.OpenStandardInput())) input.ReadLine();
            }
            else Application.Run(new ModernWorkbenchForm(port));
        }
    }

}
