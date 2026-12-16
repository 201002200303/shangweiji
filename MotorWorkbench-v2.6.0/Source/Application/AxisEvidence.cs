using System;
using System.IO;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    // A named evidence record belongs to one exact measurement chain. Simulation and hardware never share a slot.
    internal static class AxisEvidence
    {
        static string FileName(string key,string kind,bool simulated)
        {
            if(kind!="motor" && kind!="dynamic")throw new ArgumentException("未知的辨识类型");
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return Path.Combine(JointModuleProfile.Root,"axis-"+kind+(simulated?"-simulation-":"-")+
                    BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","")+".json");
        }
        static Map Read(string key,string kind,bool simulated)
        {
            string path=FileName(key,kind,simulated);
            return File.Exists(path)?JointModuleProfile.Json.Deserialize<Map>(File.ReadAllText(path)):new Map();
        }
        static object Get(Map m,string field)
        {
            object value;
            return m.TryGetValue(field,out value)?value:null;
        }
        internal static object View(string key,bool simulated)
        {
            return new {motor=Read(key,"motor",simulated),dynamicResult=Read(key,"dynamic",simulated),simulated};
        }
        internal static void Record(string key,string kind,bool simulated,object result,Map request)
        {
            var slot=Read(key,kind,simulated);
            slot["candidate"]=result;slot["configuration"]=request;
            JointModuleProfile.Save(FileName(key,kind,simulated),slot);
        }
        internal static void Select(string key,string kind,bool simulated,string stamp,bool clear)
        {
            var slot=Read(key,kind,simulated);
            if(clear){slot.Remove("selected");slot.Remove("selectedConfig");}
            else
            {
                var row=Get(slot,"candidate") as Map;
                if(row==null || ModernRequest.Str(row,"at","")!=stamp || Get(row,kind=="motor"?"kt":"stiffness")==null)
                    throw new InvalidOperationException("缺少有效的双向辨识结果或记录已更新。");
                slot["selected"]=row;slot["selectedConfig"]=Get(slot,"configuration");
            }
            JointModuleProfile.Save(FileName(key,kind,simulated),slot);
        }
        internal static Map Active(string key,string kind,bool simulated=false)
        {
            return Get(Read(key,kind,simulated),"selected") as Map;
        }
    }
}