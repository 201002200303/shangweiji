using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class Bootstrap
    {
        [STAThread]
        private static void Main()
        {
            Initialize();
            Run();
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
            if (name != "AntdUI" && name != "ScottPlot" && name != "ScottPlot.WinForms") return null;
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
        private static void Run()
        {
            Application.Run(new Dashboard());
        }
    }

    internal sealed class WorkbenchButton : AntdUI.Button
    {
        public WorkbenchButton()
        {
            AutoSize = true;
            AutoSizeMode = AntdUI.TAutoSize.Width;
            Height = 42;
            WaveSize = 0;
            Radius = 6;
            Padding = new Padding(2);
            TextAlign = ContentAlignment.MiddleCenter;
            Margin = new Padding(0, 0, 8, 8);
            Font = new Font("Microsoft YaHei UI", 10);
        }

    }

    internal static class UiKit
    {
        public static readonly Color Background = Color.FromArgb(245, 247, 250);
        public static readonly Color Ink = Color.FromArgb(31, 43, 61);
        public static readonly Color Muted = Color.FromArgb(104, 118, 139);

        public static WorkbenchButton Button(string text, Action action, bool primary = false, bool danger = false)
        {
            var button = new WorkbenchButton
            {
                Text = text,
                Type = danger ? AntdUI.TTypeMini.Error : primary ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default,
                BorderWidth = primary || danger ? 0 : 1
            };
            button.Click += delegate { action(); };
            return button;
        }

        public static void ShowVersion(IWin32Window owner)
        {
            using (var window = new Form
            {
                Text = "版本与开源许可", Size = new Size(760, 580),
                StartPosition = FormStartPosition.CenterParent, Font = new Font("Microsoft YaHei UI", 10)
            })
            {
                var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, BackColor = Color.White };
                string info = "MotorWorkbench " + Application.ProductVersion + Environment.NewLine
                    + "设备配置 EC-A4310-P2-36 / COM 115200 8N1" + Environment.NewLine
                    + "运行记录 " + Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs") + Environment.NewLine + Environment.NewLine;
                foreach (string name in new[] { "THIRD-PARTY-NOTICES.txt", "Apache-2.0.txt", "ScottPlot-MIT.txt" })
                {
                    using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MotorWorkbench." + name))
                    {
                        if (stream == null) continue;
                        using (var reader = new StreamReader(stream)) info += reader.ReadToEnd() + Environment.NewLine;
                    }
                }
                text.Text = info;
                window.Controls.Add(text);
                window.ShowDialog(owner);
            }
        }

        public static Panel Heading(string title, string subtitle)
        {
            var panel = new Panel { Dock=DockStyle.Fill, Height=84, BackColor=Color.White, Padding=new Padding(12,6,12,6), Margin=new Padding(0,0,0,10) };
            panel.Controls.Add(new AntdUI.PageHeader { Dock=DockStyle.Top, Height=44, Text=title, Font=new Font("Microsoft YaHei UI",18,FontStyle.Bold), ShowButton=false });
            panel.Controls.Add(new AntdUI.Label { Dock=DockStyle.Bottom, Height=26, Text=subtitle, ForeColor=Muted, Font=new Font("Microsoft YaHei UI",9) });
            return panel;
        }
    }
}
