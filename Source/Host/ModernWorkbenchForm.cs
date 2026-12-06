using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MotorWorkbench
{
    internal sealed class ModernWorkbenchForm : Form
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibrary(string lpFileName);

        readonly ModernBridge bridge;
        readonly WebView2 webView;
        readonly Label loadingLabel;
        static bool loaderReady;

        public ModernWorkbenchForm(int port = 0)
        {
            Text = "MotorWorkbench v" + Application.ProductVersion + " · 智能电机与测功台架";
            MinimumSize = new Size(1024, 640);
            Size = new Size(1280, 760);
            WindowState = FormWindowState.Maximized;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(11, 15, 23);

            EnsureWebView2Loader();
            bridge = new ModernBridge(port);

            loadingLabel = new Label
            {
                Dock = DockStyle.Fill,
                Text = "正在启动 MotorWorkbench v" + Application.ProductVersion + " 测功示波器工作台...",
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.FromArgb(11, 15, 23),
                Font = new Font("Microsoft YaHei UI", 11f),
                TextAlign = ContentAlignment.MiddleCenter
            };
            Controls.Add(loadingLabel);

            webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(11, 15, 23),
                Visible = false
            };
            Controls.Add(webView);

            Shown += async (s, e) => await InitializeWebViewAsync();
            FormClosing += (s, e) =>
            {
                try { bridge.Dispose(); } catch { }
            };
        }

        internal static void EnsureWebView2Loader()
        {
            if (loaderReady) return;
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MotorWorkbench", "webview2", "1.0.2903.40");
                Directory.CreateDirectory(dir);
                string dllPath = Path.Combine(dir, "WebView2Loader.dll");
                var asm = Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("MotorWorkbench.WebView2Loader.dll"))
                {
                    if (s != null)
                    {
                        if (!File.Exists(dllPath) || new FileInfo(dllPath).Length != s.Length)
                        {
                            using (var fs = File.Create(dllPath)) s.CopyTo(fs);
                        }
                    }
                }
                if (File.Exists(dllPath)) LoadLibrary(dllPath);
                loaderReady = true;
            }
            catch { }
        }

        async Task InitializeWebViewAsync()
        {
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MotorWorkbench", "webview2-profile");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await webView.EnsureCoreWebView2Async(env);
                webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
                webView.NavigationCompleted += (s, e) =>
                {
                    if (!IsDisposed)
                    {
                        webView.Visible = true;
                        loadingLabel.Visible = false;
                    }
                };
                webView.Source = new Uri(bridge.BaseUrl);
            }
            catch (Exception ex)
            {
                loadingLabel.Text = "WebView2 初始化失败（已改用默认浏览器打开）：" + ex.Message + "\r\n地址：" + bridge.BaseUrl;
                try { Process.Start(new ProcessStartInfo(bridge.BaseUrl) { UseShellExecute = true }); } catch { }
            }
        }
    }
}
