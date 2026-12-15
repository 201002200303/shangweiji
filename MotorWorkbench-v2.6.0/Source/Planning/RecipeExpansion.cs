using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MotorWorkbench
{
    // Data substitution only. A package cannot execute arbitrary expressions.
    internal static class RecipeExpansion
    {
        static object Resolve(object value,ExperimentInput p,double? item)
        {
            string text=value as string;
            if (text!=null && text.StartsWith("$"))
            {
                if(text=="$item" && item.HasValue) return item.Value;
                return p.Number(text.Substring(1));
            }
            var map=value as Dictionary<string,object>;
            if(map!=null) return map.Where(k=>k.Key!="forEach").ToDictionary(k=>k.Key,k=>Resolve(k.Value,p,item));
            if(value is IList) return ((IList)value).Cast<object>().Select(x=>Resolve(x,p,item)).ToArray();
            return value;
        }

        internal static Dictionary<string,object> Expand(ExperimentInput p,bool simulate)
        {
            var recipe=p.Definition.recipe;
            var steps=new List<object>();
            foreach(Dictionary<string,object> step in (IEnumerable)recipe["steps"])
            {
                if(!step.ContainsKey("forEach")) { steps.Add(Resolve(step,p,null)); continue; }
                foreach(var part in p.Text((string)step["forEach"]).Split(',', '，'))
                {
                    double value;
                    if(!double.TryParse(part,NumberStyles.Float,CultureInfo.InvariantCulture,out value) ||
                        double.IsNaN(value) || double.IsInfinity(value))
                        throw new ArgumentException("扫点列表需要逗号分隔的有限数值 · "+part);
                    var row=(Dictionary<string,object>)Resolve(step,p,value);
                    row["name"]=ModernRequest.Str(row,"name","扫点")+" "+value.ToString(CultureInfo.InvariantCulture);
                    steps.Add(row);
                }
            }
            var expanded=new Dictionary<string,object>{{"steps",steps.ToArray()},{"previewOnly",simulate},
                {"package",p.Definition},{"values",p.Values},{"fingerprint",p.Fingerprint}};
            if(recipe.ContainsKey("stability"))
            {
                var criteria=(Dictionary<string,object>)Resolve(recipe["stability"],p,null);
                foreach(string key in new[]{"window","speedTolerance","torqueTolerance","gap"})
                    if(!(ModernRequest.Dbl(criteria,key,0)>0)) throw new ArgumentException("稳定判据 "+key+" 必须大于零");
                foreach(var step in steps.Cast<Dictionary<string,object>>())
                {
                    if(ModernRequest.Dbl(step,"durationS",2)<ModernRequest.Dbl(criteria,"window",0))
                        throw new ArgumentException("稳定窗口不得长于每点持续时间");
                    if(ModernRequest.Dbl(step,"brakeStart",0)<0) throw new ArgumentException("制动器负载幅值不能为负数");
                }
                expanded["stability"]=criteria;
            }
            return expanded;
        }
    }
}
