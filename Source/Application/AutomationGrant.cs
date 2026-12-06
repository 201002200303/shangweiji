using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MotorWorkbench
{
    // Session serializes issue, revoke and consume under its existing connection lock.
    internal sealed class AutomationGrant
    {
        readonly string token=Guid.NewGuid().ToString("N");
        readonly Stopwatch age=Stopwatch.StartNew();
        readonly Dictionary<string,object> plan;
        internal AutomationGrant(Dictionary<string,object> request, string settings)
        {
            plan=request;
            plan["approvedSettings"]=settings;
        }
        internal object Receipt(string fingerprint)
        {
            return new {ok=true,token,fingerprint,expiresSeconds=300};
        }
        internal Dictionary<string,object> Consume(string supplied)
        {
            if (age.Elapsed.TotalSeconds>=300 || token!=supplied)
                throw new InvalidOperationException("单次授权无效或超过 5 分钟，请重新授权。");
            return plan;
        }
    }
}
