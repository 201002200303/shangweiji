using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class JointModuleProfile
    {
        // Reference data for display and audit. Control calculations only read the
        // established mechanical and electrical fields on JointModuleProfile.
        public sealed class Reference
        {
            public string baseModel="", series="", variant="", edition="", productId="", review="";
            public int pdfPage=0, thermalPage=0;
            public bool siteCompared=false, discontinued=false;
            public double voltageV=0, busCurrentA=0, inputW=0, ratedRpm=0, rotationNm=0, peakRpm=0;
            public double diameterMm=0, thermalStallNm=0, thermalRotationNm=0;
            public double? boreMm=null, thicknessMm=null, withoutConnectorMm=null;
            public string weightG=null, backlash="";
        }
        public Reference catalog=null;
        public string kind="module";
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
            if((kind!="module" && kind!="gearbox")||string.IsNullOrWhiteSpace(id)||string.IsNullOrWhiteSpace(model)||string.IsNullOrWhiteSpace(dataSource)||
               (id!="custom"&&!gearRatio.HasValue)||new[]{gearRatio,ratedTorqueNm,peakTorqueNm,ratedCurrentA,peakCurrentA,ktNmPerA,measuredKtNmPerA}.Any(x=>x.HasValue&&(!(x>0)||double.IsInfinity(x.Value))))
                throw new ArgumentException("模组标识、来源或正值参数无效 · "+id);
        }
        internal static JointModuleProfile[] Load(){return ProductCatalog.List();}
        internal static Dictionary<string,JointModuleProfile> Legacy(){
            var all=new Dictionary<string,JointModuleProfile>();
            using(var r=new StreamReader(typeof(JointModuleProfile).Assembly.GetManifestResourceStream("MotorWorkbench.Modules.json")))
                foreach(var p in Json.Deserialize<JointModuleProfile[]>(r.ReadToEnd())){
                    p.Validate();all.Add(p.id,p);
                }
            foreach(var p in External()) RegisterLocal(all,p);
            return all;
        }
        // Keep the original ID bound to a previously registered local model. A new
        // manufacturer entry must not silently retarget an existing fixture.
        internal static void RegisterLocal(Dictionary<string,JointModuleProfile> all,JointModuleProfile p)
        {
            p.Validate();
            p.catalog=null;
            JointModuleProfile existing;
            if(all.TryGetValue(p.id,out existing) && existing.catalog!=null)
            {
                // Pre-2.7 "measure" copied the entire factory row into the override file.
                // Only the measured field is a user override in that case.
                if(p.model==existing.model && (p.dataSource=="公开规格/手册摘录，实机前建议核对" ||
                   p.dataSource=="历史台架或自定义，缺项请实测"))
                {
                    existing.measuredKtNmPerA=p.measuredKtNmPerA;
                    existing.measuredSource=p.measuredSource;
                    return;
                }
                string key="encos:"+existing.id;
                while(all.ContainsKey(key)) key="encos:"+key;
                existing.id=key;
                all.Add(key,existing);
            }
            all[p.id]=p;
        }
        internal static void Measure(string id,double? value){ProductCatalog.Measure(id,value);}
    }
}
