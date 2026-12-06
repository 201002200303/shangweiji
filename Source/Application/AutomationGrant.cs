using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed partial class ModernWorkbenchSession
    {
        sealed class Permit
        {
            public string Token;
            public readonly Stopwatch Age=Stopwatch.StartNew();
            public Dictionary<string,object> Plan;
        }
        Permit grant;

        static string SettingsHash(H723Connection b)
        {
            return ExperimentCatalog.Hash(new JavaScriptSerializer().Serialize(b.ReadParams()));
        }
        static void VerifyGrantedSettings(Dictionary<string,object> request,H723Connection b)
        {
            if(request.ContainsKey("approvedSettings") && ModernRequest.Str(request,"approvedSettings","")!=SettingsHash(b))
                throw new InvalidOperationException("授权后板卡参数或启动代次已变化，请重新预检和授权。");
        }

        internal object Grant(Dictionary<string,object> request)
        {
            lock(gate)
            {
                grant=null;
                if(ModernRequest.Bool(request,"revoke",false)) return new {ok=true};
                if(board==null || board.IsVirtual || ModernRequest.Bool(request,"simulate",true) ||
                    !ModernRequest.Bool(request,"engineerConfirmed",false) ||
                    ModernRequest.Str(request,"connectionId","")!=connectionId.ToString())
                    throw new InvalidOperationException("授权需要工程师在当前实机连接核对完整计划。");
                var input=new ExperimentInput(request);
                request["approvedSettings"]=WithBoard((b,id)=>SettingsHash(b));
                grant=new Permit {Token=Guid.NewGuid().ToString("N"),Plan=request};
                return new {ok=true,token=grant.Token,fingerprint=input.Fingerprint,expiresSeconds=300};
            }
        }

        internal object UseGrant(Dictionary<string,object> request)
        {
            lock(gate)
            {
                if(grant==null || grant.Age.Elapsed.TotalSeconds>=300 || grant.Token!=ModernRequest.Str(request,"token",""))
                    throw new InvalidOperationException("单次授权无效、已使用或超过 5 分钟。请在试验库核对计划后重新授权。");
                var approved=grant.Plan;
                grant=null;
                return Experiment(approved,false);
            }
        }
    }
}
