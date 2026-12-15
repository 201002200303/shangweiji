using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class StiffnessReport
    {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string F(double x) { return x.ToString("0.###",Inv); }
        static string Spread(double? x) { return x.HasValue ? F(x.Value)+"%" : "单圈无法评价"; }
        static string H(string text) { return WebUtility.HtmlEncode(text); }
        internal static object Reanalyze(Dictionary<string,object> request)
        {
            string csv=ModernRequest.Str(request,"csv","");
            double peak=ModernRequest.Dbl(request,"peak",0), period=ModernRequest.Dbl(request,"period",0);
            var rows=StiffnessAnalysis.Read(new StringReader(csv));
            string folder=Path.Combine(RunArchive.Root,"Analysis",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"input.csv"),csv);
            StiffnessAnalysis metrics;
            var html=StiffnessReport.Save(folder,"历史 CSV 复算 · "+ModernRequest.Str(request,"name","")+" · 输入文本 SHA256 "+ExperimentCatalog.Hash(csv),rows,peak,period,out metrics);
            return new {ok=true,folder,metrics,html};
        }

        sealed class Line
        {
            public string name,color;
            public double[][] xy;
            public bool fit;
        }
        static string Chart(string title,string xUnit,string yUnit,List<Line> lines)
        {
            var points=lines.SelectMany(l=>l.xy).ToArray();
            double xmin=points.Min(p=>p[0]), xmax=points.Max(p=>p[0]);
            double ymin=points.Min(p=>p[1]), ymax=points.Max(p=>p[1]);
            if (xmin==xmax) xmax++;
            if (ymin==ymax) ymax++;
            Func<double,double> X=x=>90+730*(x-xmin)/(xmax-xmin);
            Func<double,double> Y=y=>308-268*(y-ymin)/(ymax-ymin);
            var sb=new StringBuilder("<h2>"+H(title)+"</h2>");
            foreach(var line in lines) sb.Append("<span style='color:"+line.color+"'>● "+H(line.name)+"　</span>");
            sb.Append("<svg viewBox='0 0 860 365' xmlns='http://www.w3.org/2000/svg'><text x='12' y='21'>"+H(yUnit)+"</text><text x='455' y='358' text-anchor='middle'>"+H(xUnit)+"</text>");
            for(int i=0;i<=5;i++)
            {
                double x=xmin+(xmax-xmin)*i/5, y=ymin+(ymax-ymin)*i/5;
                sb.AppendFormat(Inv,"<path stroke='#d9e2ea' d='M{0} 40V308 M90 {1}H820'/><text x='{0}' y='330' text-anchor='middle'>{2}</text><text x='80' y='{1}' text-anchor='end'>{3}</text>",F(X(x)),F(Y(y)),F(x),F(y));
            }
            foreach(var line in lines)
            {
                sb.Append("<polyline fill='none' stroke='"+line.color+"' stroke-width='"+(line.fit?"2.8":"1.25")+"' "+(line.fit?"stroke-dasharray='7 4'":"")+" points='");
                foreach(var p in line.xy) sb.Append(F(X(p[0]))+","+F(Y(p[1]))+" ");
                sb.Append("'/>");
            }
            return sb.Append("</svg>").ToString();
        }

        internal static void WriteCsv(string folder,IList<StiffnessPoint> rows)
        {
            Directory.CreateDirectory(folder);
            using(var w=new StreamWriter(Path.Combine(folder,"measurement.csv"),false,Encoding.UTF8))
            {
                w.WriteLine("time_s,cycle,is_formal,phase_s,target_nm,dyn200_nm,theta_i_deg,theta_o_deg,theta_g_arcmin,torque0,corrected_nm,pair_delta_ms,torque_age_ms,angle_age_ms,flange_age_ms,dual_angle,angle_source");
                foreach(var p in rows)
                    w.WriteLine(string.Join(",",new[]{p.time,p.cycle,p.formal?1:0,p.phase,p.target,p.raw,p.rotor,p.flange,p.twist,p.torque0,p.measured}.Select(x=>x.ToString("R",Inv)))+","+string.Join(",",new[]{p.pair,p.torqueAge,p.angleAge,p.flangeAge}.Select(x=>x.HasValue?x.Value.ToString("R",Inv):""))+","+(p.dual.HasValue?(p.dual.Value?"1":"0"):"")+","+p.angleSource);
            }
        }

        internal static string Save(string folder,string source,IList<StiffnessPoint> rows,double peak,double period,out StiffnessAnalysis result)
        {
            WriteCsv(folder,rows);
            var a=StiffnessAnalysis.Compute(rows,peak,period);
            result=a;
            File.WriteAllText(Path.Combine(folder,"metrics.json"),new JavaScriptSerializer().Serialize(a),Encoding.UTF8);
            var html=new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><title>双向刚度报告</title><style>body{max-width:940px;margin:28px auto;padding:0 22px;font:15px/1.7 system-ui;color:#183342;background:white}h1{font-size:24px}h2{font-size:19px;margin-top:30px}table{border-collapse:collapse;width:100%}td,th{padding:7px;border-bottom:1px solid #ccd8dc;text-align:right}svg{display:block;width:100%;break-inside:avoid}small{color:#526776}</style><body>");
            html.Append("<h1>双向准静态刚度</h1><p>"+H(source)+"</p><small>"+a.method+" · "+rows.Count+" 点 · ±"+F(peak)+" N·m · "+F(period)+" s/圈 · 角度对实测扭矩线性拟合，刚度取斜率倒数</small>");
            var offsets=rows.Where(p=>p.pair.HasValue).Select(p=>p.pair.Value).OrderBy(x=>x).ToArray();
            int n=offsets.Length;
            html.Append("<p>"+(rows.All(p=>p.angleSource=="simulated")?"仿真测角（合成数据）":rows.All(p=>p.angleSource=="dual" && p.dual==true)?"双端直接测角":rows.All(p=>p.angleSource=="single" && p.dual==false)?"单端测角（不满足双端规范，仅供研发参考）":"历史测角方式未确认")+
                " · 板卡减辅助接收时差 "+(n==0?"无配对时间":("中位数 "+F((offsets[(n-1)/2]+offsets[n/2])/2)+" ms · P95 "+F(offsets[(int)Math.Ceiling(.95*n)-1])+" ms"))+"</p>");
            html.AppendFormat(Inv,"<h2>正向 {0}　负向 {1} N·m/角分</h2><p>重复性 {2} / {3}　正式记录跟踪 RMS {4} N·m</p>",F(a.positive),F(a.negative),Spread(a.positiveSpreadPct),Spread(a.negativeSpreadPct),F(a.rmsNm));
            html.Append("<p>"+H(a.repeatability)+" "+H(a.product)+"</p>");
            if(a.positiveSpreadPct>5 || a.negativeSpreadPct>5) html.Append("<strong>至少一个方向超过研发建议值，请复核。</strong>");
            html.Append("<table><tr><th>圈</th><th>方向</th><th>拟合点</th><th>实测 N·m</th><th>刚度</th><th>R²</th><th>截距 / 角分</th></tr>");
            foreach(var f in a.fits)
                html.AppendFormat(Inv,"<tr><td>{0}</td><td>{1}</td><td>{2}</td><td>{3} 至 {4}</td><td>{5}</td><td>{6}</td><td>{7}</td></tr>",f.cycle,f.sign>0?"正":"负",f.count,F(f.minTorque),F(f.maxTorque),F(f.stiffness),F(f.r2),F(f.intercept));
            html.Append("</table>");
            string[] colors={"#007b79","#c05a14","#5551b5","#1664aa"};
            var loops=new List<Line>();
            foreach(var group in rows.Where(p=>p.formal).GroupBy(p=>p.cycle))
                loops.Add(new Line{name="第 "+group.Key+" 圈",color=colors[loops.Count%colors.Length],xy=group.Select(p=>new[]{p.twist,p.measured}).ToArray()});
            foreach(var f in a.fits) loops.Add(new Line{name="拟合 "+f.cycle+(f.sign>0?"+":"−"),color="#263444",fit=true,
                xy=new[]{f.minTorque,f.maxTorque}.Select(x=>new[]{f.slope*x+f.intercept,x}).ToArray()});
            html.Append(Chart("全程扭矩跟踪","时间 / s","扭矩 / N·m",new List<Line>{
                new Line{name="目标",color=colors[1],xy=rows.Select(p=>new[]{p.time,p.target}).ToArray()},
                new Line{name="DYN 实测",color=colors[0],xy=rows.Select(p=>new[]{p.time,p.measured}).ToArray()}}));
            html.Append(Chart("记录周期滞回曲线与 50%–100% 加载区间拟合","等效扭转角 / 角分","实测扭矩 / N·m",loops));
            var angles=new List<Line>{
                new Line{name="转子折算",color=colors[2],xy=rows.Select(p=>new[]{p.time,p.rotor*60}).ToArray()}};
            if (!rows.All(p=>p.angleSource=="single"))
                angles.Add(new Line{name=rows.All(p=>p.angleSource=="simulated")?"仿真输出端":"输出端",color=colors[0],
                    xy=rows.Select(p=>new[]{p.time,p.flange*60}).ToArray()});
            html.Append(Chart("角度变化","时间 / s","输出侧角度 / 角分",angles));
            html.Append("<p>数据来源见页首与同目录 measurement.csv。检查采样缺口、角度量化、反力端滑移和加载覆盖率。拟合截距差不能直接认定为几何齿隙。</p></body></html>");
            string report=html.ToString();
            File.WriteAllText(Path.Combine(folder,"report.html"),report,Encoding.UTF8);
            return report;
        }
    }
}
