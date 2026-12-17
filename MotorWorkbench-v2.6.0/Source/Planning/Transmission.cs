using System;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class Transmission
    {
        public string moduleId="custom",mode="direct",dutId="",torqueSensorLocation="after_dut";
        public double? externalRatio=null,efficiency=null,dutRatedTorqueNm=null;
        public double? customRatio=null,customRated=null;
        public bool? divided=null;
        public string sensorName="",brakeName="",moduleName="",gearboxName="";
        public double? sensorRangeNm=null,brakeRatedNm=null,customKtNmPerA=null;

        // Only public instance fields describe the mounting. A serializer may enumerate them
        // in a different order after reading XML/JSON or warming the reflection cache.
        static readonly System.Reflection.FieldInfo[] fixtureFields=typeof(Transmission)
            .GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public)
            .OrderBy(field=>field.Name,StringComparer.Ordinal).ToArray();

        internal string Identity()
        {
            var values=new System.Collections.Generic.SortedDictionary<string,object>(StringComparer.Ordinal);
            foreach(var field in fixtureFields) values.Add(field.Name,field.GetValue(this));
            return JointModuleProfile.Json.Serialize(values);
        }

        internal bool SameFixture(Transmission other)
        {
            return other!=null && fixtureFields.All(field=>object.Equals(field.GetValue(this),field.GetValue(other)));
        }
        public string fixtureId=null;
        internal double? calibratedKtNmPerA,calibratedIdleA;
        internal string presetName;
        internal void SetCalibration(CalibrationFit fit){
            // Simulation results are evidence for the virtual fixture only.
            calibratedKtNmPerA=fit==null||fit.@virtual ? null : fit.ktNmPerA;
            calibratedIdleA=calibratedKtNmPerA.HasValue
                ? new[]{fit.forward,fit.reverse}.Where(side=>side!=null).Average(side=>(double?)Math.Max(0,side.idleA))
                : null;
        }
        static string PathName {get{return Path.Combine(JointModuleProfile.Root,"bench_context.json");}}
        internal static Transmission Load(){return File.Exists(PathName)?JointModuleProfile.Json.Deserialize<Transmission>(File.ReadAllText(PathName)):new Transmission();}
        internal void Save(){JointModuleProfile.Save(PathName,this);}
        internal double? totalRatio,effectiveRatedTorqueNm,suggestedMotorAngleScale,outputFactor;
        internal double? effectiveKt,ff,nominalFF,ratedReference,kp,ki,integral,slew;
        internal JointModuleProfile motor,dut;
        internal sealed class Imported
        {
            public string presetName=null;
            public JointModuleProfile jointModule=null;
            public ImportedTransmission transmission=null;
        }
        internal sealed class ImportedTransmission {public JointModuleProfile dut=null;public double? calibratedKtNmPerA=null;}
        internal object Resolve(double period,double fraction,double? peak,Imported frozen=null){
            var modules=frozen==null?JointModuleProfile.Load():new JointModuleProfile[0];
            if (string.IsNullOrWhiteSpace(moduleId)) moduleId="custom";
            motor=frozen==null?modules.SingleOrDefault(p=>p.id==moduleId):frozen.jointModule;
            if (motor==null) motor=new JointModuleProfile{id="custom",model=moduleId,dataSource="未收录型号"};
            if(motor.kind=="gearbox") throw new ArgumentException("动力端请选择关节模组。");
            if (motor.id=="custom") {
                motor.gearRatio=customRatio;
                motor.ratedTorqueNm=customRated;
                motor.ktNmPerA=null;
                motor.measuredKtNmPerA=customKtNmPerA;
                motor.measuredSource=customKtNmPerA.HasValue?"当前装夹输入":null;
                if (!string.IsNullOrWhiteSpace(moduleName)) motor.model=moduleName;
            }
            motor.Validate();
            bool direct=mode=="direct";
            if(!direct&&mode!="series_gearbox"||torqueSensorLocation!="after_dut"&&torqueSensorLocation!="before_dut")
                throw new ArgumentException("传动模式或传感器位置无效");
            dut=direct?motor:string.IsNullOrEmpty(dutId)?null:frozen==null?modules.SingleOrDefault(p=>p.id==dutId):frozen.transmission.dut;
            double? ratio=direct?1:dut==null?externalRatio:dut.gearRatio;
            double? eta=direct?1:efficiency;
            bool efficiencyAssumed=!direct && !efficiency.HasValue;
            double? calcEta=direct?1:(efficiency??1.0);
            effectiveRatedTorqueNm=dut==null?dutRatedTorqueNm:dut.ratedTorqueNm;
            if (ratio<=0 || eta<=0 || eta>1 || effectiveRatedTorqueNm<=0 || period<=0 || fraction<=0)
                throw new ArgumentException("减速比、额定扭矩可留空，填写时需为正数。效率可留空，填写范围 (0,1]。");
            totalRatio=motor.gearRatio*ratio;
            outputFactor=torqueSensorLocation=="before_dut"?ratio*calcEta:1;
            double? gain=torqueSensorLocation=="before_dut"?1:ratio*calcEta;
            double? calibrated=frozen==null ? calibratedKtNmPerA : frozen.transmission==null ? null : frozen.transmission.calibratedKtNmPerA;
            var measurement=frozen==null?AxisEvidence.Active(Identity(),"motor"):null;
            if(measurement!=null)calibrated=Convert.ToDouble(measurement["kt"]);
            // The measured slope belongs to this sensor shaft, even with an external gearbox.
            effectiveKt=calibrated??((motor.measuredKtNmPerA??motor.ktNmPerA)*gain);
            nominalFF=1/(motor.ktNmPerA*gain);
            ratedReference=motor.ratedCurrentA/(motor.ratedTorqueNm*gain);
            suggestedMotorAngleScale=1/(ratio*((divided??motor.canAngleAlreadyDivided)?1:motor.gearRatio));
            double? rated=effectiveRatedTorqueNm/outputFactor,target=peak??rated*fraction;
            if(target<=0)throw new ArgumentException("峰值须为正");
            ff=1/effectiveKt;kp=.35*ff;ki=1.5*ff;
            integral=target.HasValue?Math.Max(.35*target.Value,1.5)*ff:null;
            slew=target.HasValue?Math.Max(24*target.Value/period,2)*ff:null;
            string loads=rated.HasValue?string.Join(",",new[]{.1,.2,.3}.Select(x=>(rated.Value*x).ToString("G8",System.Globalization.CultureInfo.InvariantCulture))):null;
            string origin = measurement!=null?"双向堵转实测":calibrated.HasValue ? "装夹实测" :
                !effectiveKt.HasValue ? "缺少依据" :
                motor.measuredKtNmPerA.HasValue ? (motor.id=="custom"?"手填模组值":"型号实测") :
                efficiencyAssumed ? "产品标称（效率按 100% 估算）" : "产品标称";
            return new {jointModule=motor,context=this,fixtureKey=Identity(),presetName=frozen==null?presetName:frozen.presetName,transmission=new {origin,gain,mode,dut,externalRatio=ratio,efficiency=eta,efficiencyAssumed,torqueSensorLocation,
                effectiveRatedTorqueNm,totalRatio,outputFactor,effectiveKt,calibratedKtNmPerA=calibrated,idleA=frozen==null?calibratedIdleA:null,measurement,dynamics=frozen==null?AxisEvidence.Active(Identity(),"dynamic"):null,nominalFF,ratedReference,suggestedMotorAngleScale,period,fraction},
                suggested=new {rated,loads,peak=target,scale=suggestedMotorAngleScale,ff,kp,ki,integral,slew}};
        }
    }
}
