using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    // Trusted local Python runs only after stop and capture closure. Never invoke a shell.
    internal static class ExternalScriptAnalyzer
    {
        internal static bool IsScript(string name) { return name!=null && name.StartsWith("script:",StringComparison.Ordinal); }

        internal static string Resolve(ExperimentDefinition d)
        {
            string path=Path.GetFullPath(d.DirectoryPath);
            foreach(string part in d.analysis.Substring(7).Replace('/','\\').Split('\\'))
            {
                if(part==".") continue;
                if(part=="" || part==".." || part.TrimEnd(' ','.')!=part || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new InvalidDataException("分析路径必须在试验包内 · "+d.analysis);
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("分析路径不能穿过链接");
                path=Path.Combine(path,part);
            }
            if(!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("无效的包内脚本 · "+path);
            return path;
        }

        static string Quote(string path) { return (char)34+path+(char)34; }

        internal static string Run(ExperimentDefinition d,string root,string output)
        {
            Directory.CreateDirectory(output);
            string script;
            if(d.DirectoryPath!=null) script=Resolve(d);
            else
            {
                script=Path.Combine(root,"analyze.py");
                using(var resource=typeof(ExternalScriptAnalyzer).Assembly.GetManifestResourceStream("MotorWorkbench.Script."+d.id+"."+d.analysis.Substring(7)))
                using(var file=File.Create(script)) resource.CopyTo(file);
            }
            int seconds=d.analysisTimeoutSeconds==0 ? 120:d.analysisTimeoutSeconds;
            int timeout=checked(seconds*1000);
            if(timeout<=0) throw new ArgumentException("analysisTimeoutSeconds 必须为正");
            var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("MWB_PYTHON")??"python",
                Quote(script)+" --csv "+Quote(Path.Combine(root,"measurement.csv"))+
                " --meta "+Quote(Path.Combine(root,"manifest.json"))+" --out "+Quote(output)) {
                UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=root,
                RedirectStandardInput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8
            };
            info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
            using(var process=Process.Start(info))
            {
                process.StandardInput.Close();
                var errors=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(timeout))
                {
                    process.Kill();
                    throw new TimeoutException("Python 分析超时 "+seconds+" s · "+(errors.Wait(1000)?errors.Result:""));
                }
                string stderr=errors.Wait(1000)?errors.Result:"";
                if(process.ExitCode!=0) throw new IOException("Python 退出码 "+process.ExitCode+" · "+stderr);
                try
                {
                    var metrics=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(
                        File.ReadAllText(Path.Combine(output,"metrics.json")));
                    string summary=metrics["summary"] as string;
                    if(string.IsNullOrWhiteSpace(summary)) throw new InvalidDataException("metrics.json 缺少 summary 文本");
                    return summary;
                }
                catch(Exception ex) { throw new InvalidDataException("请检查 metrics.json · "+stderr,ex); }
            }
        }
    }
}
