using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class PlatformChecks
    {
        internal static void Run()
        {
            CheckExperimentScopes();
            var manual=new ManualDrive().Update(new System.Collections.Generic.Dictionary<string,object>{
                {"mode","current"},{"currentA",101}},null);
            if(manual.Current!=101) throw new Exception("manual current parser");
            var timing=new TorqueCycleRun.Timing();
            if(!timing.Late(300,250) || timing.Late(5,250) || !timing.Late(300,250)) throw new Exception("isolated jitter");
            try { timing.Late(300,250); throw new Exception("600 ms sustained jitter"); }
            catch(IOException) {}
            if(TorqueCycleRun.OverTravel(0,100) || !TorqueCycleRun.OverTravel(1,-2) ||
                !TorqueCycleRun.VoltageReady(6370,6500) || TorqueCycleRun.VoltageReady(6369,6500) ||
                !TorqueCycleRun.VoltageReady(950,1000)) throw new Exception("travel / DAC tolerance");
            using(var board=H723Connection.OpenVirtual(5,true))
            using(var archive=new RunArchive(ExperimentCatalog.Folder+"-archives",new {test=true},board,0))
            {
                board.Capture=archive;
                var owner=board.BeginRun();
                for(int i=0;i<40;i++) board.Send(owner,new H723Setpoint {Mode=H723Mode.Rest});
                archive.Event("jitter",300);
                archive.Event("paired",1);
                board.StopAndConfirm(owner);
                board.Capture=null;
                archive.Finish(BoardStopResult.Idle,"test",null);
                string result=File.ReadAllText(Path.Combine(archive.Folder,"result.json"));
                if(!result.Contains("原始帧存在丢弃") || !result.Contains("周期抖动 1 次") ||
                    !File.ReadAllText(Path.Combine(archive.Folder,"events.jsonl")).Contains("paired")) throw new Exception(result);
            }
            var env=SessionEnvelope.Parse(new[]{"--allow-physical","--max-torque=20","--max-current=10","--max-voltage=10"});
            using(var board=H723Connection.OpenVirtual(5,true))
            {
                var settings=board.ReadParams();
                var limits=new LimitReview();
                env.Review(limits,1,2,3,settings);
                env.Review(limits,2,3,4,settings);
                limits.Require();
                env.Review(limits,21,11,12,settings);
                if(limits.errors.Count!=3) throw new Exception("envelope bounds");
                try { env.Check(new H723Setpoint(),new BoardSample{TorqueMilliNm=-21000}); throw new Exception("live feedback"); }
                catch(InvalidOperationException) {}
            }
            var expired=SessionEnvelope.Parse(new[]{"--allow-physical","--max-torque=20","--max-current=10","--ttl-minutes=0.00001"});
            System.Threading.Thread.Sleep(15);
            if(expired.Valid) throw new Exception("expiry");
            env.Revoke();
            try { env.Require(); throw new Exception("revocation"); } catch(InvalidOperationException) {}
            Console.WriteLine("PASS jitter reset / sustained stop, travel, DAC tolerance, saturated capture, revoke");
        }

        static void CheckExperimentScopes()
        {
            var packages = ExperimentCatalog.List().ToDictionary(package => package.id);
            CheckScope(packages["thermal-equilibrium"], "dual", "motorC", "mosC", "phaseA", "motorCmd", "torque");
            CheckScope(packages["stiffness"], "dual", "targetTorque", "torque", "angle", "phaseA");
            CheckScope(packages["backlash"], "dual", "targetTorque", "torque", "angle", "phaseA");
            CheckScope(packages["load-sweep"], "triple", "targetTorque", "torque", "speed", "phaseA", "outCmdV", "outMeasV");

            var json = new JavaScriptSerializer();
            var manifest = (Dictionary<string, object>)json.DeserializeObject(json.Serialize(packages["load-sweep"]));
            var scope = (Dictionary<string, object>)manifest["scope"];
            if (!Equals(scope["layout"], "triple") || !Equals(scope["windowS"], 0) ||
                !((object[])scope["channels"]).SequenceEqual(packages["load-sweep"].scope.channels))
                throw new Exception("serialized experiment scope");

            string id = "scope-regression-" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(ExperimentCatalog.Folder, id);
            string file = Path.Combine(dir, "manifest.json");
            Directory.CreateDirectory(dir);
            try
            {
                manifest["id"] = id;
                manifest.Remove("scope");
                File.WriteAllText(file, json.Serialize(manifest));
                if (ExperimentCatalog.List().Single(package => package.id == id).scope != null)
                    throw new Exception("legacy manifest without a scope");

                manifest["scope"] = new { layout = "future-layout", channels = new[] { "future-channel", "speed" }, futureSetting = true };
                File.WriteAllText(file, json.Serialize(manifest));
                var future = ExperimentCatalog.List().Single(package => package.id == id).scope;
                if (future == null || future.layout != "future-layout" || future.windowS.HasValue ||
                    !future.channels.SequenceEqual(new[] { "future-channel", "speed" }))
                    throw new Exception("optional scope fields and future values");
            }
            finally { File.Delete(file); Directory.Delete(dir); }
            Console.WriteLine("PASS experiment scope presets, serialized catalog, legacy and future manifests");
        }

        static void CheckScope(ExperimentDefinition package, string layout, params string[] channels)
        {
            var scope = package.scope;
            if (scope == null || scope.layout != layout || scope.windowS != 0 ||
                scope.channels == null || !scope.channels.SequenceEqual(channels))
                throw new Exception("experiment scope preset: " + package.id);
        }
    }
}
