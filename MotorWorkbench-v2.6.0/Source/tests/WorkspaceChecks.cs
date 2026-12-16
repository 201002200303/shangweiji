using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace MotorWorkbench
{
    internal static class WorkspaceChecks
    {
        static void Check(bool ok,string why) { if(!ok)throw new Exception(why); }
        static void Rejected(Action action)
        {
            try {action();} catch(ArgumentException){return;} catch(InvalidOperationException){return;}
            throw new Exception("unexpected acceptance");
        }
        static Map Object(object item) {var j=JointModuleProfile.Json;return j.Deserialize<Map>(j.Serialize(item));}
        internal static void Run()
        {
            Environment.SetEnvironmentVariable("MWB_TEST_DATA",Path.Combine(JointModuleProfile.Root,"workspace-test"));
            var previous=Path.Combine(JointModuleProfile.Root,"bench_context.json");
            Directory.CreateDirectory(JointModuleProfile.Root);
            File.WriteAllText(previous,"{}");
            ProfileBackup.Capture();
            File.WriteAllText(previous,"{\"moduleId\":\"custom\"}");
            ProfileBackup.Capture();
            Check(File.ReadAllText(Path.Combine(ProfileBackup.Snapshot,"bench_context.json"))=="{}","snapshot overwritten");
            var profiles=JointModuleProfile.Legacy();
            var legacy=new JointModuleProfile{id="ec-a4315-p2-36",model="EC-A4315-P2-36",gearRatio=36,
                ratedTorqueNm=12,measuredKtNmPerA=2.71,dataSource="历史台架或自定义，缺项请实测"};
            JointModuleProfile.RegisterLocal(profiles,legacy);
            Check(profiles[legacy.id].ratedTorqueNm==15 && profiles[legacy.id].measuredKtNmPerA==2.71,"legacy measurement");
            var manual=new JointModuleProfile{id="ec-a6408-p2-25",model="原有样品",gearRatio=30,dataSource="local"};
            JointModuleProfile.RegisterLocal(profiles,manual);
            Check(profiles[manual.id].gearRatio==30 && profiles["encos:"+manual.id].gearRatio==25,"local ID collision");
            var motor=new {kind="module",id="电机'一",model="新产品",gearRatio=6,ratedTorqueNm=10,ktNmPerA=2,dataSource="内部受控"};
            var box=new {kind="gearbox",id="g1",model="外箱",gearRatio=10,ratedTorqueNm=80,dataSource="台账"};
            var batch=Object(new {items=new object[]{motor,box}});
            ProductCatalog.Import(batch);
            Check(!JointModuleProfile.Load().Any(x=>x.id==box.id),"preview changed catalog");
            batch["commit"]=true;
            ProductCatalog.Import(batch);
            Rejected(()=>ProductCatalog.Import(batch));
            Rejected(()=>ProductCatalog.Import(Object(new {items=new object[]{new {id="other",model="ABC",gearRatio=1,dataSource="x"},box},commit=true})));
            Check(!JointModuleProfile.Load().Any(x=>x.id=="other"),"partial import");
            JointModuleProfile.Measure(motor.id,2.1);
            var t=new Transmission{mode="series_gearbox",moduleId=motor.id,dutId=box.id,efficiency=.9};
            t.Resolve(120,1,null);
            Check(Math.Abs(t.effectiveKt.Value-18.9)<1e-8 && t.motor.ktNmPerA==2,"product override");
            t.SetCalibration(new CalibrationFit{ktNmPerA=17.3});
            t.Resolve(120,1,null);
            Check(t.effectiveKt==17.3,"fixture factor applied twice");
            JointModuleProfile.Measure(motor.id,null);
            Check(!JointModuleProfile.Load().Single(x=>x.id==motor.id).measuredKtNmPerA.HasValue,"clear measurement");
            var copy=JointModuleProfile.Json.Deserialize<Transmission>(t.Identity());
            Check(copy.SameFixture(t) && copy.Identity()==t.Identity(),"stable fixture after round trip");
            copy.torqueSensorLocation="before_dut";
            Check(!copy.SameFixture(t),"measurement shaft change must detach");
            var plans=new BenchPlans();
            plans.Current.SetCalibration(new CalibrationFit{ktNmPerA=19});
            plans.Edit(new Transmission(),true);
            Check(!plans.Current.calibratedKtNmPerA.HasValue,"new anonymous fixture inherited K");
            var p=new BenchPreset{Name="可撤销",Feedforward=new[]{new FeedforwardPoint(0,0),new FeedforwardPoint(2200,600)}};
            p.setup.context=t;
            p.setup.calFit=new CalibrationFit{ktNmPerA=17.3};
            WorkbenchPresets.SaveOrUpdate(p);
            p.Note="修订二";
            WorkbenchPresets.SaveOrUpdate(p);
            WorkbenchPresets.Delete(p.Name);
            var saved=PlanRevisions.Load("1");
            Check(saved.Note=="" && saved.Feedforward[1].MilliV==600 && saved.setup.calFit.ktNmPerA==17.3 &&
                  PlanRevisions.Load("2").Note=="修订二","archive round trip");
            using(var b=H723Connection.OpenVirtual(new VirtualBoard(2607,5),true))
            {
                var settings=new ModernDeviceSettings();
                Func<Map> read=()=> (Map)Object(settings.Read(b,71))["params"];
                var original=read();
                var request=new Map{{"bootId",b.Features.BootId},{"connectionId",71},{"expectedDigest",original["digest"]},{"motorLimitMa",2300}};
                settings.Write(b,71,request);
                var now=read();
                Check(now["undo"]!=null && b.ReadParams().MotorLimitMilliA==2300,"apply RAM");
                Rejected(()=>settings.Write(b,71,request));
                request.Remove("motorLimitMa");
                request["expectedDigest"]=now["digest"];
                request["restore"]=true;
                settings.Write(b,71,request);
                Check(Equals(read()["digest"],original["digest"]) && read()["undo"]==null,"restore RAM");
                request.Remove("restore");request["persist"]=true;request["saveDefaults"]=true;
                Rejected(()=>settings.Write(b,71,request));
                request["expectedDigest"]=original["digest"];
                settings.Write(b,71,request);
                Check(Equals(read()["digest"],original["digest"]),"verify whole board");
            }
            Console.WriteLine("PASS catalog preview, atomic import, independent K, revisions, RAM undo, stale write, explicit defaults");
        }
    }
}
