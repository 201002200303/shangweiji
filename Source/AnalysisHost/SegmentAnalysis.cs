using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class SegmentAnalysis
    {
        public static string Save(string folder, ModernRunJournal journal, CompiledTrialPlan plan,
            Dictionary<string,object> criteria)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder,"measurement.csv"),journal.Csv());
            string html=Encoding.UTF8.GetString(journal.Html());
            var results=new List<object>();
            int failed=0;
            if(criteria!=null)
            {
                double window=ModernRequest.Dbl(criteria,"window",0), gap=ModernRequest.Dbl(criteria,"gap",0);
                double rpm=ModernRequest.Dbl(criteria,"speedTolerance",0), torque=ModernRequest.Dbl(criteria,"torqueTolerance",0);
                var samples=journal.Recorded().ToLookup(s=>s.stepIndex);
                var table=new StringBuilder("<section class='panel'><h2>末段稳定性</h2>");
                table.AppendFormat(CultureInfo.InvariantCulture,"末段 {0} s，允许转速误差 {1} rpm、扭矩幅值误差 {2} N·m、最大间隔 {3} s。<table><tr><th>段</th><th>目标 N·m</th><th>平均实测幅值 N·m</th><th>平均 rpm</th><th>点数</th><th>结果</th></tr>",window,rpm,torque,gap);
                double end=0;
                int index=0;
                foreach(var step in plan.Groups.SelectMany(g=>g.Steps))
                {
                    end+=step.DurationS;
                    var data=samples[index].Where(x=>x.t>=end-window).ToArray();
                    double target=step.Evaluate(0,step.DurationS,0).TargetTorqueNm;
                    string reason="";
                    if(data.Length<2 || data[0].t>end-window+gap || end-data.Last().t>gap ||
                        data.Skip(1).Where((s,i)=>s.t-data[i].t>gap).Any()) reason="窗口缺样";
                    else if(data.Any(s=>!s.speed.HasValue || !s.torque.HasValue)) reason="反馈过期";
                    else if(data.Any(s=>Math.Abs(s.speed.Value-s.motorCmd)>rpm)) reason="转速未稳定";
                    else if(data.Any(s=>Math.Abs(Math.Abs(s.torque.Value)-s.targetTorque)>torque)) reason="扭矩未稳定";
                    bool stable=reason.Length==0;
                    if(!stable) failed++;
                    double? mean=data.Where(s=>s.torque.HasValue).Select(s=>(double?)Math.Abs(s.torque.Value)).Average();
                    double? speed=data.Select(s=>s.speed).Average();
                    results.Add(new {index,target,mean,speed,stable,reason,count=data.Length});
                    table.AppendFormat(CultureInfo.InvariantCulture,"<tr><td>{0}</td><td>{1}</td><td>{2:F3}</td><td>{3:F2}</td><td>{4}</td><td>{5}</td></tr>",++index,target,mean,speed,data.Length,stable?"稳定":reason);
                }
                html=html.Replace("</body>",table.Append("</table></section></body>").ToString());
            }
            File.WriteAllText(Path.Combine(folder,"metrics.json"),new JavaScriptSerializer().Serialize(new {criteria,results}),Encoding.UTF8);
            File.WriteAllText(Path.Combine(folder,"report.html"),html,Encoding.UTF8);
            return criteria==null?"已生成分段报告":string.Format("共 {0} 点，稳定 {1} 点，未稳定或缺样 {2} 点。详见报告。",results.Count,results.Count-failed,failed);
        }
    }
}
