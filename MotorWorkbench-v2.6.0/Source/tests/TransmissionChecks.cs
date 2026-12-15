using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;

namespace MotorWorkbench
{
    internal static class TransmissionChecks
    {
        static void Eq(double? x,double y){if(!x.HasValue||!(Math.Abs(x.Value-y)<1e-8))throw new Exception("Transmission "+x+" expected "+y);}
        internal static void Run(){
            Eq(JointModuleProfile.Load().Count(p=>p.id.EndsWith("-b")),5);
            var t=new Transmission{moduleId="ec-a7225-p2-22h-b"};
            t.Resolve(120,1,null);Eq(t.effectiveKt,2);Eq(t.ff,.5);Eq(t.suggestedMotorAngleScale,1);
            t.mode="series_gearbox";t.externalRatio=10;t.efficiency=.9;t.Resolve(120,1,null);
            Eq(t.effectiveKt,18);Eq(t.totalRatio,220);Eq(t.suggestedMotorAngleScale,.1);Eq(t.kp,.35/18);
            t.torqueSensorLocation="before_dut";t.Resolve(120,.03,null);
            Eq(t.ff,.5);Eq(t.outputFactor,9);Eq(t.suggestedMotorAngleScale,.1);
            t.dutId="ec-a5020-p2-17h-b";t.divided=false;t.Resolve(120,1,null);Eq(t.suggestedMotorAngleScale,1d/374);
            JointModuleProfile.Measure(t.moduleId,2.2);t.Resolve(120,1,null);Eq(t.effectiveKt,2.2);Eq(t.nominalFF,.5);
            t.Save();var stored=Transmission.Load();stored.Resolve(120,1,null);Eq(stored.nominalFF,.5);
            var frozen=JointModuleProfile.Json.Deserialize<Transmission.Imported>(JointModuleProfile.Json.Serialize(stored.Resolve(120,1,null)));
            JointModuleProfile.Measure(t.moduleId,3);
            stored.Resolve(60,1,10,frozen);Eq(stored.effectiveKt,2.2);Eq(stored.slew,4/2.2);
            stored.Resolve(60,1,10);Eq(stored.effectiveKt,3);
            using(var s=new ModernWorkbenchSession("test")){
                var e=new FlangeEncoder(1);s.OpenEncoder=(name,mode)=>e;
                var req=new Dictionary<string,object>{{"port","replay"},{"vescMode",1}};
                s.Auxiliary("connect",req);
                e.Receive(FlangeDecoder.Packet(22,0,1,134,160),10,Stopwatch.GetTimestamp());
                s.Auxiliary("zero",req);
                var d=ExperimentCatalog.List().Single(x=>x.id=="stiffness");
                var v=d.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);v["sample"]="test";
                var cycle=new TorqueCycleRun(new ExperimentInput(new Dictionary<string,object>{{"id",d.id},{"digest",d.digest},{"values",v}}),false);
                cycle.Use(e);
                cycle.WithEncoder(null,null,active=>{if(active!=e)throw new Exception("shared encoder");});
                double angle,age;if(!e.TryRead(out angle,out age))throw new Exception("closed shared encoder");
                e.Receive(FlangeDecoder.Packet(22,0,3,13,64),10,Stopwatch.GetTimestamp());
                if(!JointModuleProfile.Json.Serialize(s.Snapshot()).Contains("\"relativeDeg\":1"))throw new Exception("encoder zero");
                s.Auxiliary("disconnect",req);
                s.HandleConnect(new Dictionary<string,object>());
                string before=JointModuleProfile.Json.Serialize(s.HandleGetParams());
                var data=JointModuleProfile.Json.Deserialize<Dictionary<string,object>>(@"{""name"":""test"",""applyToBoard"":true,""feedforward"":[{""mv"":0,""torqueMnm"":0},{""mv"":1000,""torqueMnm"":1234}]}");
                s.HandleSavePreset(data);s.HandleApplyPreset(data);
                Eq(WorkbenchPresets.LoadAll().Single(x=>x.Name=="test").Feedforward.Last().TorqueMilliNm,1234);
                if(before!=JointModuleProfile.Json.Serialize(s.HandleGetParams()))throw new Exception("implicit board write");
            }
            // Verify BrakeCalibrationRunner full-range 11-point compression (31 points 0..6000 mV -> 11 points preserving endpoints)
            var rawPts=new SortedDictionary<ushort,List<uint>>();
            for(int mv=0;mv<=6000;mv+=200) rawPts[(ushort)mv]=new List<uint>{(uint)(mv*15)};
            int steep=BrakeCalibrationRunner.NextVoltage(1000,900,20,10,40,500,6000,.01);
            int flat=BrakeCalibrationRunner.NextVoltage(1000,900,20,20,40,500,6000,.01);
            if (steep!=1040 || flat!=1200) throw new Exception("adaptive voltage spacing");
            var both=BrakeCalibrationRunner.SharedCurve(new List<List<FeedforwardPoint>> {
                new List<FeedforwardPoint> {new FeedforwardPoint(0,0),new FeedforwardPoint(20000,1000)},
                new List<FeedforwardPoint> {new FeedforwardPoint(0,0),new FeedforwardPoint(10000,1500)}
            });
            if (both.Last().TorqueMilliNm!=10000 || both.Last().MilliV!=1000)
                throw new Exception("bidirectional common range/interpolation");
            var compressed=BrakeCalibrationRunner.CompressFeedforward(rawPts);
            if(compressed.Count!=11 || compressed[0].MilliV!=0 || compressed[10].MilliV!=6000 || compressed[10].TorqueMilliNm!=90000)
                throw new Exception("calibration compression endpoint lost: count="+compressed.Count+" topMv="+compressed[compressed.Count-1].MilliV);
            for(int i=1;i<compressed.Count;i++)
                if(compressed[i].MilliV<=compressed[i-1].MilliV || compressed[i].TorqueMilliNm<=compressed[i-1].TorqueMilliNm)
                    throw new Exception("calibration compression not strictly monotonic");
            Console.WriteLine("PASS transmission, auxiliary replay, local calibration isolation and 11-point compression");
        }
    }
}
