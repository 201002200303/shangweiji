using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class ArchiveSettings
    {
        public string rootDir = "";
        public string lastExportDir = "";

        static string ConfigPath
        {
            get { return Path.Combine(JointModuleProfile.Root, "archive_settings.json"); }
        }

        internal static ArchiveSettings Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                    return JointModuleProfile.Json.Deserialize<ArchiveSettings>(File.ReadAllText(ConfigPath, Encoding.UTF8)) ?? new ArchiveSettings();
            }
            catch { }
            return new ArchiveSettings();
        }

        internal void Save()
        {
            JointModuleProfile.Save(ConfigPath, this);
        }

        internal static string DefaultRoot()
        {
            // Keep automated regression & GUI tests isolated in their temporary MWB_DATA_ROOT.
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MWB_DATA_ROOT")))
                return Path.Combine(JointModuleProfile.Root, "Runs");

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                string candidate = Path.Combine(baseDir.TrimEnd('\\', '/'), "logs");
                if (CanWriteDirectory(candidate)) return candidate;
            }

            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs))
                return Path.Combine(docs, "MotorWorkbench", "logs");

            return Path.Combine(JointModuleProfile.Root, "logs");
        }

        internal static string ResolveRoot()
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MWB_DATA_ROOT")))
                return Path.Combine(JointModuleProfile.Root, "Runs");

            var cfg = Load();
            if (!string.IsNullOrWhiteSpace(cfg.rootDir) && CanWriteDirectory(cfg.rootDir))
                return cfg.rootDir;
            string def = DefaultRoot();
            try { Directory.CreateDirectory(def); } catch { }
            return def;
        }

        internal static bool CanWriteDirectory(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".mwb-write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        internal static string SanitizeSegment(string raw, int maxLen = 36)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char ch in raw.Trim())
            {
                if (Array.IndexOf(invalid, ch) >= 0 || ch == '\\' || ch == '/' || ch == ':')
                    sb.Append('_');
                else if (char.IsWhiteSpace(ch))
                    sb.Append('_');
                else
                    sb.Append(ch);
            }
            string clean = sb.ToString().Trim('_', '.');
            while (clean.Contains("__")) clean = clean.Replace("__", "_");
            if (clean.Length > maxLen) clean = clean.Substring(0, maxLen).TrimEnd('_', '.');
            return clean;
        }

        internal static string MakeUniqueFolder(string root, string label)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string suffix = SanitizeSegment(label, 48);
            string baseName = string.IsNullOrEmpty(suffix) ? stamp : (stamp + "_" + suffix);
            string folder = Path.Combine(root, baseName);
            int n = 2;
            while (Directory.Exists(folder))
            {
                folder = Path.Combine(root, baseName + "_" + n);
                n++;
            }
            return folder;
        }

        internal static string BrowseFolder(string description, string initialPath)
        {
            string selected = null;
            var thread = new Thread(() =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = description;
                    dlg.ShowNewFolderButton = true;
                    if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
                        dlg.SelectedPath = initialPath;
                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                        selected = dlg.SelectedPath;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return selected;
        }

        internal static void OpenInExplorer(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                throw new DirectoryNotFoundException("目录不存在：" + folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }

        static void CopyDirectoryRecursive(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
                File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), true);
            foreach (string sub in Directory.GetDirectories(srcDir))
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }

        internal static string CopyRunTo(string sourceFolder, string targetParentDir)
        {
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                throw new DirectoryNotFoundException("原始数据目录不存在：" + sourceFolder);
            if (string.IsNullOrWhiteSpace(targetParentDir))
                throw new ArgumentException("目标目录为空。");
            string fullSrc = Path.GetFullPath(sourceFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(targetParentDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (fullTarget.StartsWith(fullSrc, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标目录不能位于源记录目录内部。");
            if (!CanWriteDirectory(targetParentDir))
                throw new UnauthorizedAccessException("目标目录不可写：" + targetParentDir);
            string name = Path.GetFileName(sourceFolder.TrimEnd('\\', '/'));
            string dest = Path.Combine(targetParentDir, name);
            int n = 2;
            while (Directory.Exists(dest))
            {
                dest = Path.Combine(targetParentDir, name + "_" + n);
                n++;
            }
            CopyDirectoryRecursive(sourceFolder, dest);
            var cfg = Load();
            cfg.lastExportDir = targetParentDir;
            cfg.Save();
            return dest;
        }

        internal static string RenameRunFolder(string sourceFolder, string newLabel)
        {
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                throw new DirectoryNotFoundException("原始数据目录不存在：" + sourceFolder);
            if (!File.Exists(Path.Combine(sourceFolder, "manifest.json")))
                throw new InvalidOperationException("该目录不是有效的试验记录目录，拒绝重命名。");
            string clean = SanitizeSegment(newLabel, 64);
            if (string.IsNullOrEmpty(clean))
                throw new ArgumentException("请输入有效的名称。");
            string parent = Path.GetDirectoryName(sourceFolder.TrimEnd('\\', '/'));
            string dest = Path.Combine(parent, clean);
            if (string.Equals(sourceFolder.TrimEnd('\\', '/'), dest, StringComparison.OrdinalIgnoreCase))
                return sourceFolder;
            int n = 2;
            while (Directory.Exists(dest))
            {
                dest = Path.Combine(parent, clean + "_" + n);
                n++;
            }
            Directory.Move(sourceFolder, dest);
            return dest;
        }

        internal static void DiscardRunFolder(string sourceFolder)
        {
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                return;
            // Safety guard: only delete verified run archive folders containing manifest.json
            if (!File.Exists(Path.Combine(sourceFolder, "manifest.json")))
                throw new InvalidOperationException("该目录不是试验记录目录，拒绝删除。");
            Directory.Delete(sourceFolder, true);
        }
    }
}
