using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class ExperimentScope
    {
        public string layout { get; set; }
        public int? windowS { get; set; }
        public string[] channels { get; set; }
    }

    internal sealed class ExperimentDefinition
    {
        public int schema { get; set; }
        public string id { get; set; }
        public string version { get; set; }
        public string name { get; set; }
        public string description { get; set; }
        public string operation { get; set; }
        internal string DirectoryPath;
        public double ratedFraction {get;set;}
        public int analysisTimeoutSeconds {get;set;}
        public string analysis { get; set; }
        public object[][] parameters { get; set; }
        public string[] stages { get; set; }
        public ExperimentScope scope { get; set; }
        public Dictionary<string,object> recipe { get; set; }
        public string previewText { get; set; }
        public string runText { get; set; }
        public object[] sections { get; set; }
        public bool hasPrecheck { get { return operation=="signed-triangle"; } }
        public bool canReanalyze { get { return analysis=="torsion-ols-v1"; } }
        public string digest { get; set; }
    }

    internal static class ExperimentCatalog
    {
        internal static string Hash(string text)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","");
        }
        static ExperimentDefinition Parse(string text,string directory=null)
        {
            var d = new JavaScriptSerializer().Deserialize<ExperimentDefinition>(text);
            if (d.schema != 1 || string.IsNullOrWhiteSpace(d.id) || string.IsNullOrWhiteSpace(d.version) ||
                d.parameters == null || d.stages == null || d.parameters.Any(p => p.Length != 4) ||
                d.parameters.Select(p => (string)p[0]).Distinct().Count() != d.parameters.Length ||
                !(d.operation=="signed-triangle" || d.operation=="thermal-equilibrium" || d.operation=="plan" && d.recipe!=null) ||
                !(d.analysis=="none" || ExternalScriptAnalyzer.IsScript(d.analysis) ||
                  d.operation=="signed-triangle" && d.analysis=="torsion-ols-v1" ||
                  d.operation=="plan" && d.analysis=="segments"))
                throw new InvalidDataException("试验包格式、参数或能力不受支持 · " + d.id);
            d.DirectoryPath=directory;
            d.digest = Hash(text);
            return d;
        }
        internal static string Folder = Path.Combine(JointModuleProfile.Root,"Experiments");
        internal static ExperimentDefinition[] List()
        {
            var result = new List<ExperimentDefinition>();
            var assembly = typeof(ExperimentCatalog).Assembly;
            foreach (var resource in assembly.GetManifestResourceNames().Where(x=>x.StartsWith("MotorWorkbench.Experiments.")))
                using (var reader = new StreamReader(assembly.GetManifestResourceStream(resource))) result.Add(Parse(reader.ReadToEnd()));
            if (Directory.Exists(Folder))
                foreach (var sub in Directory.GetDirectories(Folder))
                {
                    var file = Path.Combine(sub,"manifest.json");
                    if (File.Exists(file)) result.Add(Parse(File.ReadAllText(file,Encoding.UTF8),sub));
                }
            if (result.GroupBy(x=>x.id).Any(g=>g.Count()>1)) throw new InvalidDataException("试验包 ID 重复，请检查 " + Folder);
            return result.OrderBy(x=>x.id).ToArray();
        }
    }

    internal sealed class ExperimentInput
    {
        public readonly ExperimentDefinition Definition;
        public readonly Dictionary<string,object> Values;
        public readonly bool CheckOnly;
        public readonly string Fingerprint;
        public ExperimentInput(Dictionary<string,object> request)
        {
            Definition = ExperimentCatalog.List().SingleOrDefault(x=>x.id==ModernRequest.Str(request,"id",""));
            if (Definition == null || Definition.digest != ModernRequest.Str(request,"digest",""))
                throw new ArgumentException("试验包不存在或已变更，请刷新并重新核对。");
            if(Definition.DirectoryPath!=null && ExternalScriptAnalyzer.IsScript(Definition.analysis)) ExternalScriptAnalyzer.Resolve(Definition);
            Values = request["values"] as Dictionary<string,object>;
            if(Values!=null && Definition.operation=="signed-triangle")
                foreach(var p in Definition.parameters)
                {
                    string key=(string)p[0];
                    if(!Values.ContainsKey(key) && (key=="port" || key=="vescMode" || key=="zeroOffsetMode")) Values[key]=p[3];
                }
            if (Values == null || Values.Count != Definition.parameters.Length ||
                Definition.parameters.Any(p=>!Values.ContainsKey((string)p[0]))) throw new ArgumentException("试验参数与包定义不一致");
            CheckOnly = ModernRequest.Bool(request,"checkOnly",false);
            Fingerprint = ExperimentCatalog.Hash(Definition.digest + new JavaScriptSerializer().Serialize(
                Definition.parameters.Select(p=>Values[(string)p[0]]).ToArray()));
        }
        public string Text(string key) { return Convert.ToString(Values[key],CultureInfo.InvariantCulture).Trim(); }
        string Label(string key) { return (string)Definition.parameters.First(p=>(string)p[0]==key)[1]; }
        public double Number(string key)
        {
            double n;
            if (!double.TryParse(Text(key),NumberStyles.Float,CultureInfo.InvariantCulture,out n) || double.IsNaN(n) || double.IsInfinity(n))
                throw new ArgumentException(Label(key)+" 必须为有限数值");
            return n;
        }
        public double Positive(string key)
        {
            double n = Number(key);
            if (n <= 0) throw new ArgumentException(Label(key)+" 输入 "+n+"，必须大于零");
            return n;
        }
        public int Count(string key, int minimum)
        {
            double n = Number(key);
            if (n < minimum || n > int.MaxValue || n != Math.Truncate(n))
                throw new ArgumentException(Label(key)+" 必须是至少 "+minimum+" 的整数");
            return (int)n;
        }
    }
}
