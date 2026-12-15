using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class JointModuleProfile
    {
        public string id="",model="",dataSource="",measuredSource;
        public double? gearRatio=null;
        public double? ratedTorqueNm,peakTorqueNm=null,ratedCurrentA=null,peakCurrentA=null,ktNmPerA=null,measuredKtNmPerA;
        public bool canAngleAlreadyDivided=true;
        internal static string Root {get{return Environment.GetEnvironmentVariable("MWB_TEST_DATA")??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MotorWorkbench");}}
        static string FileName {get{return Path.Combine(Root,"Profiles","joint-modules.json");}}
        internal static JavaScriptSerializer Json {get{return new JavaScriptSerializer();}}
        internal static void Save(string path,object value){
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,Json.Serialize(value));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        static JointModuleProfile[] External(){return File.Exists(FileName)?Json.Deserialize<JointModuleProfile[]>(File.ReadAllText(FileName)):new JointModuleProfile[0];}
        internal void Validate(){
            if(string.IsNullOrWhiteSpace(id)||string.IsNullOrWhiteSpace(model)||string.IsNullOrWhiteSpace(dataSource)||
               (id!="custom"&&!gearRatio.HasValue)||new[]{gearRatio,ratedTorqueNm,peakTorqueNm,ratedCurrentA,peakCurrentA,ktNmPerA,measuredKtNmPerA}.Any(x=>x.HasValue&&(!(x>0)||double.IsInfinity(x.Value))))
                throw new ArgumentException("模组标识、来源或正值参数无效 · "+id);
        }
        internal static JointModuleProfile[] Load(){
            var all=new Dictionary<string,JointModuleProfile>();
            using(var r=new StreamReader(typeof(JointModuleProfile).Assembly.GetManifestResourceStream("MotorWorkbench.Modules.json")))
                foreach(var p in Json.Deserialize<JointModuleProfile[]>(r.ReadToEnd()).Concat(External())){
                    p.Validate();all[p.id]=p;
                }
            return all.Values.ToArray();
        }
        internal static void Measure(string id,double? value){
            var p=Load().Single(x=>x.id==id);
            p.measuredKtNmPerA=value;p.measuredSource=value.HasValue?"工程师实测 "+DateTimeOffset.Now.ToString("o"):null;
            p.Validate();Save(FileName,External().Where(x=>x.id!=id).Concat(new[]{p}).ToArray());
        }
    }
}
