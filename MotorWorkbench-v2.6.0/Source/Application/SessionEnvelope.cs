using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

namespace MotorWorkbench
{
    // Shared by review and the live send path. Revocation applies to an in-flight run too.
    internal sealed class SessionEnvelope
    {
        internal readonly string Token = Guid.NewGuid().ToString("N");
        public readonly double? maxTorqueNm,maxCurrentA,maxVoltageV;
        public readonly string expiresUtc;
        readonly DateTime until;
        volatile bool revoked;
        internal bool Valid { get { return !revoked && DateTime.UtcNow<until; } }
        internal void Revoke() { revoked=true; }
        internal void Require()
        {
            if(!Valid) throw new InvalidOperationException("自动化托管已到期或撤销");
        }
        internal SessionEnvelope(Dictionary<string,object> p)
        {
            maxTorqueNm=Limit(p,"maxTorqueNm");
            maxCurrentA=Limit(p,"maxCurrentA");
            maxVoltageV=Limit(p,"maxVoltageV");
            double? ttl=Limit(p,"ttlMinutes");
            until=ttl.HasValue?DateTime.UtcNow.AddMinutes(ttl.Value):DateTime.MaxValue;
            expiresUtc=ttl.HasValue?until.ToString("o"):null;
        }
        static double? Limit(Dictionary<string,object> p,string key)
        {
            if(string.IsNullOrWhiteSpace(ModernRequest.Str(p,key,""))) return null;
            double value=Option.Read(p,key);
            return value>0?(double?)value:null;
        }
        internal static SessionEnvelope Parse(string[] args)
        {
            if(!args.Contains("--allow-physical")) return null;
            var values=new Dictionary<string,object>();
            foreach(var pair in new[]{"max-torque:maxTorqueNm","max-current:maxCurrentA","max-voltage:maxVoltageV","ttl-minutes:ttlMinutes"})
            {
                var keys=pair.Split(':');
                string prefix="--"+keys[0]+"=";
                var option=args.SingleOrDefault(a=>a.StartsWith(prefix,StringComparison.Ordinal));
                if(option!=null) values[keys[1]]=option.Substring(prefix.Length);
            }
            return new SessionEnvelope(values);
        }
        static string Excess(string name,double n,double? limit,string unit)
        {
            return limit.HasValue && Math.Abs(n)>limit.Value ? "会话包络 · "+name+" "+n+" "+unit+" 超过 ±"+limit+" "+unit : null;
        }
        internal void Review(LimitReview r,double torque,double current,double volts,BoardV2Params p)
        {
            Require();
            r.details.Add("托管可选上限 · 扭矩 "+Display(maxTorqueNm,"N·m")+"，电流 "+Display(maxCurrentA,"A")+
                "，电压 "+Display(maxVoltageV,"V")+" · "+(expiresUtc==null?"有效至撤销或断开":"到期 "+expiresUtc));
            foreach(var error in new[]{Excess("扭矩",torque,maxTorqueNm,"N·m"),Excess("电流",current,maxCurrentA,"A"),Excess("电压",volts,maxVoltageV,"V")})
                if(error!=null) r.errors.Add(error);
        }
        static string Display(double? value,string unit)
        {
            return value.HasValue?value.Value.ToString(CultureInfo.InvariantCulture)+" "+unit:"未设置";
        }
        internal void Check(H723Setpoint cmd,BoardSample? feedback)
        {
            Require();
            string error=Excess("电流",cmd.CurrentA,maxCurrentA,"A") ??
                Excess("扭矩",cmd.FeedTorqueNm,maxTorqueNm,"N·m") ?? Excess("制动扭矩",cmd.BrakeNm,maxTorqueNm,"N·m") ??
                Excess("电压",cmd.BrakeDirectMv/1000.0,maxVoltageV,"V");
            if(feedback.HasValue)
            {
                var s=feedback.Value;
                error=error ?? Excess("实测扭矩",s.TorqueMilliNm/1000.0,maxTorqueNm,"N·m") ??
                    Excess("实测电流",s.MotorCurrentMilliA/1000.0,maxCurrentA,"A") ??
                    Excess("OUT1",s.DacCommandMilliV/1000.0,maxVoltageV,"V");
            }
            if(error!=null) throw new InvalidOperationException(error);
        }
    }
}
