using System;
using System.IO;

namespace MotorWorkbench
{
    internal static class PlatformChecks
    {
        internal static void Run()
        {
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
            var env=SessionEnvelope.Parse(new[]{"--allow-physical","--max-torque=20","--max-current=10"});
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
    }
}
