using System;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    internal static class WorkbenchChecks
    {
        static void Require(bool ok,string why){ if(!ok)throw new Exception("Workbench v3: "+why); }

        internal static void Run()
        {
            var stable=new VerificationWindow(8,20);
            for(uint i=0;i<40;i++)stable.Observe(i*25,1.0+i*0.15,20,(int)i*25);
            Require(!stable.settled && stable.samples==0,"active ramp was mistaken for steady");
            for(uint i=40;i<=60;i++)stable.Observe(i*25,8,20,(int)i*25);
            Require(stable.settled && stable.samples==0,"settle samples reused");
            for(uint i=61;i<=101;i++) { stable.Observe(i*25,8,20,(int)i*25);stable.Observe(i*25,99,20,0); }
            Require(stable.passed && stable.samples==41,"independent window + duplicate removal");
            var jitter=new VerificationWindow(8,20);
            for(uint i=0;i<=30;i++)jitter.Observe(i*17,8,20,(int)i*17);
            Require(jitter.settled && jitter.samples==0,"non-divisible settling interval");
            var offset=new VerificationWindow(8,20);
            for(uint i=0;i<=70;i++) offset.Observe(i*25,6.0,20,(int)i*25);
            Require(offset.settled && offset.complete && !offset.passed && offset.Status=="独立采样误差超限","steady offset should report error instead of timeout");
            var jump=new VerificationWindow(8,20);
            jump.Observe(0,8,20,0);jump.Observe(501,8,20,501);
            Require(!jump.settled,"missing feedback mistaken for dwell");
            var json=JointModuleProfile.Json;
            using(var b=H723Connection.OpenVirtual(5,true))
            {
                b.Simulate(v=>v.ConfigureCalibrationFixture(1.4,.08,5.5));
                var lease=new BoardActivityCoordinator().Acquire(b);
                var p=b.ReadParams();
                var req=new Map{{"bootId",p.BootId},{"fixtureKey","qa"},{"maxA",3},{"volts",6},{"slew",8},{"trip",8},{"slip",2},{"identify","motor"}};
                try{
                    var result=LockedAxis.Run(lease,req,new ModernRunJournal(),"qa");
                    var parsed=json.Deserialize<Map>(json.Serialize(result));
                    Require(Math.Abs(Convert.ToDouble(parsed["kt"])-1.4)<.03,"measured bidirectional Kt");
                    AxisEvidence.Record("qa","motor",true,result,req);
                    AxisEvidence.Select("qa","motor",true,parsed["at"].ToString(),false);
                    Require(AxisEvidence.Active("qa","motor")==null && AxisEvidence.Active("qa","motor",true)!=null,"virtual result contamination");
                }
                finally{Require(lease.Complete().Confirmed,"axis stop");}
            }
            var testRows=new List<LockedAxis.Level>();
            foreach(int i in new[]{1,2,3,-1,-2,-3})
                testRows.Add(new LockedAxis.Level{requested=i,nm=i*2,angle=i*.25+Math.Sign(i)*.05,amps=i,t50=.2});
            var dynamics=json.Deserialize<Map>(json.Serialize(AxisFit.Result(testRows,true,"qa","dynamic")));
            Require(Math.Abs(Convert.ToDouble(dynamics["stiffness"])-8)<1e-6 && Math.Abs(Convert.ToDouble(dynamics["clearanceDeg"])-.1)<1e-6,"dynamic fit");
            // 2026-12-16 comparison.csv, 41 historical T1/I1 gains, no assumption of constant physical plant dynamics.
            double[] gains={103.568298,101.812201,103.420691,102.097823,100.182259,1.430397,29.515666,33.838118,32.772048,32.922649,32.770487,33.879171,33.339729,34.122016,34.255845,34.038062,34.107423,95.287899,92.439941,92.549464,91.938144,92.296718,91.751054,93.629146,93.594454,93.768241,92.203907,91.550749,93.064171,92.595932,50.144439,49.871574,49.500546,49.772099,49.692885,49.697450,49.416271,49.283682,48.985203,48.985808,48.960469};
            double worst=gains.Select(kt=>CheckCurrentLoop(kt)).Max();
            Require(worst<.06,"41 gain fixture normalized error "+worst);
            Console.WriteLine("PASS v3 settle independence, axis identification, simulation isolation and 41 bidirectional virtual current loops, worst endpoint relative error "+worst.ToString("P3"));
            foreach(double kt in new[]{.65,1.4,10,50,90})
            {
                double error=CheckCurrentLoop(kt,3);
                Require(error<.06,"cross-range Kt="+kt+" endpoint error "+error);
                Console.WriteLine("PASS virtual Kt={0} Nm/A, +/-{0} Nm, worst endpoint relative error {1:P3}", kt, error);
            }
        }

        static double CheckCurrentLoop(double kt,byte? decimals=null)
        {
            double worst=0;
            using(var b=H723Connection.OpenVirtual(5,true))
            {
                b.Simulate(v=>v.ConfigureCalibrationFixture(kt,.08,Math.Max(5.5,kt)));
                if(decimals.HasValue)
                {
                    var sensor=b.ReadParams().Clone();
                    sensor.DynDecimals=decimals.Value;
                    b.ApplyParams(sensor,false);
                }
                var lease=new BoardActivityCoordinator().Acquire(b);
                try{
                    var config=b.ReadParams();uint owner=lease.BeginRun();
                    var spec=new CurrentStallPlan(kt,3,10,5,kt*3,6000);
                    var loop=new CurrentStallLoop(spec,config);
                    LockedAxis.Prepare(lease,b,owner,spec,config);
                    for(int k=0;k<800;k++)
                    {
                        double target=k<400?kt:-kt;
                        var point=loop.Demand(target,b.Latest.Value,0);
                        Require(Math.Abs(point.CurrentA)<=3,"closed loop current limit");
                        b.Send(owner,point);
                        if(k==399||k==799)worst=Math.Max(worst,Math.Abs(target-b.Latest.Value.TorqueMilliNm*.001)/kt);
                    }
                }finally{Require(lease.Complete().Confirmed,"stall stop");}
            }
            return worst;
        }
    }
}
