using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    // A specification revision has a stable ID. Measurements never rewrite supplier specifications.
    internal static class ProductCatalog
    {
        static readonly object Gate=new object();
        sealed class Measurement { public double? value; public string source; }

        internal static JointModuleProfile[] List()
        {
            lock(Gate)
            {
                var json=JointModuleProfile.Json;
                var all=JointModuleProfile.Legacy();
                if (File.Exists(BenchDatabase.Location))
                using(var data=new BenchDatabase())
                {
                    foreach(var row in data.Query("SELECT spec FROM products ORDER BY id"))
                    {
                        var item=json.Deserialize<JointModuleProfile>(row[0]);
                        JointModuleProfile.RegisterLocal(all,item);
                    }
                    foreach(var row in data.Query("SELECT id,evidence FROM measurements"))
                    {
                        JointModuleProfile item;
                        if(!all.TryGetValue(row[0],out item)) continue;
                        var measured=json.Deserialize<Measurement>(row[1]);
                        item.measuredKtNmPerA=measured.value;
                        item.measuredSource=measured.source;
                        item.Validate();
                    }
                }
                return all.Values.ToArray();
            }
        }

        internal static void Measure(string id,double? value)
        {
            lock(Gate)
            {
                var item=List().Single(x=>x.id==id);
                if(item.kind!="module" || id=="custom") throw new ArgumentException("请选择一个已登记的动力模组。");
                item.measuredKtNmPerA=value;
                item.Validate();
                var record=new Measurement {value=value,source=value.HasValue?"工程师实测 "+DateTimeOffset.Now.ToString("o"):null};
                using(var data=new BenchDatabase())
                    data.Query("INSERT OR REPLACE INTO measurements(id,evidence) VALUES(?,?)",id,JointModuleProfile.Json.Serialize(record));
            }
        }

        internal static object Import(Dictionary<string,object> request)
        {
            lock(Gate)
            {
                var json=JointModuleProfile.Json;
                var entries=json.ConvertToType<Dictionary<string,object>[]>(request["items"]);
                var keys=new HashSet<string>(typeof(JointModuleProfile).GetFields().Select(f=>f.Name));
                if(entries==null||entries.Any(entry=>entry==null||entry.Keys.Any(key=>!keys.Contains(key))))
                    throw new ArgumentException("规格字段与模板不符。请按产品库 JSON 字段与单位核对。");
                var items=entries.Select(entry=>json.ConvertToType<JointModuleProfile>(entry)).ToArray();
                if(items==null||items.Length==0) throw new ArgumentException("请选择要登记的产品。");
                var current=List();
                var ids=new HashSet<string>(current.Select(p=>p.id),StringComparer.OrdinalIgnoreCase);
                foreach(var p in items)
                {
                    if(p==null) throw new ArgumentException("产品行为空。");
                    p.Validate();
                    if(p.catalog!=null) throw new ArgumentException("厂商核对信息由内置目录维护，请仅导入产品参数。");
                    if (p.id.Trim()!=p.id || !ids.Add(p.id)) throw new ArgumentException("编号已存在或不规范，请为新修订指定独立编号 · "+p.id);
                    if (p.measuredKtNmPerA.HasValue || !string.IsNullOrEmpty(p.measuredSource))
                        throw new ArgumentException("规格导入仅接受标称值。请在装夹中单独录入型号实测值。");
                }
                if(ModernRequest.Bool(request,"commit",false))
                    using(var data=new BenchDatabase())
                        data.Transaction(delegate {
                            foreach(var p in items)
                                data.Query("INSERT INTO products(id,spec) VALUES(?,?)",p.id,json.Serialize(p));
                        });
                return new {ok=true,items};
            }
        }
    }
}
