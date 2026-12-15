using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

namespace MotorWorkbench
{
    // Shared by review and the live send path. Revocation applies to an in-flight run too.
    internal sealed class SessionEnvelope
    {
        public readonly double maxTorqueNm,maxCurrentA,maxVoltageV;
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
            maxTorqueNm=Positive(p,"maxTorqueNm",0);
            maxCurrentA=Positive(p,"maxCurrentA",0);
            maxVoltageV=Positive(p,"maxVoltageV",10);
            until=DateTime.UtcNow.AddMinutes(Positive(p,"ttlMinutes",60));
            expiresUtc=until.ToString("o");
        }
        static double Positive(Dictionary<string,object> p,string key,double fallback)
        {
            double n;
            if(!double.TryParse(ModernRequest.Str(p,key,fallback.ToString(CultureInfo.InvariantCulture)),NumberStyles.Float,
                CultureInfo.InvariantCulture,out n) || !(n>0) || double.IsInfinity(n))
                throw new ArgumentException(key+" 必须为有限正数");
            return n;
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
        static string Excess(string name,double n,double limit,string unit)
        {
            return Math.Abs(n)>limit ? "会话包络 · "+name+" "+n+" "+unit+" 超过 ±"+limit+" "+unit : null;
        }
        internal void Review(LimitReview r,double torque,double current,double volts,BoardV2Params p)
        {
            Require();
            double amps=Math.Min(maxCurrentA,p.MotorLimitMilliA/1000.0);
            double voltage=Math.Min(maxVoltageV,LimitReview.VoltageLimit(p)/1000.0);
            r.details.Add("托管有效上限 · "+maxTorqueNm+" N·m / "+amps+" A / "+voltage+" V · 到期 "+expiresUtc);
            foreach(var error in new[]{Excess("扭矩",torque,maxTorqueNm,"N·m"),Excess("电流",current,amps,"A"),Excess("电压",volts,voltage,"V")})
                if(error!=null) r.errors.Add(error);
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
