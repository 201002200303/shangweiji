using System;
using System.IO;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class Transmission
    {
        public string moduleId="ec-a5020-p2-17h-b",mode="direct",dutId="",torqueSensorLocation="after_dut";
        public double externalRatio=1,efficiency=.90,dutRatedTorqueNm=10;
        public double? customRatio=null,customRated=null;
        public bool? divided=null;
        static string PathName {get{return Path.Combine(JointModuleProfile.Root,"bench_context.json");}}
        internal static Transmission Load(){return File.Exists(PathName)?JointModuleProfile.Json.Deserialize<Transmission>(File.ReadAllText(PathName)):new Transmission();}
        internal void Save(){JointModuleProfile.Save(PathName,this);}
        internal double totalRatio,effectiveRatedTorqueNm,suggestedMotorAngleScale,outputFactor;
        internal double? effectiveKt,ff,nominalFF,ratedReference,kp,ki,integral,slew;
        internal JointModuleProfile motor,dut;
        internal sealed class Imported
        {
            public JointModuleProfile jointModule=null;
            public ImportedTransmission transmission=null;
        }
        internal sealed class ImportedTransmission {public JointModuleProfile dut=null;}
        internal object Resolve(double period,double fraction,double? peak,Imported frozen=null){
            var modules=frozen==null?JointModuleProfile.Load():new JointModuleProfile[0];
            motor=frozen==null?modules.Single(p=>p.id==moduleId):frozen.jointModule;
            motor.Validate();
            if(moduleId=="custom"){motor.gearRatio=customRatio??1;motor.ratedTorqueNm=customRated;motor.Validate();}
            bool direct=mode=="direct";
            if(!direct&&mode!="series_gearbox"||torqueSensorLocation!="after_dut"&&torqueSensorLocation!="before_dut")throw new ArgumentException("传动模式或传感器位置无效");
            dut=direct?motor:string.IsNullOrEmpty(dutId)?null:frozen==null?modules.Single(p=>p.id==dutId):frozen.transmission.dut;
            double ratio=direct?1:dut==null?externalRatio:dut.gearRatio;
            double eta=direct?1:efficiency;
            effectiveRatedTorqueNm=dut==null?dutRatedTorqueNm:dut.ratedTorqueNm??0;
            if(!(ratio>0&&eta>0&&eta<=1&&period>0&&fraction>0&&effectiveRatedTorqueNm>0))throw new ArgumentException("请填写正减速比、额定扭矩和周期，效率在 (0,1] 内");
            totalRatio=motor.gearRatio*ratio;
            outputFactor=torqueSensorLocation=="before_dut"?ratio*eta:1;
            double gain=ratio*eta/outputFactor;
            effectiveKt=(motor.measuredKtNmPerA??motor.ktNmPerA)*gain;
            nominalFF=1/(motor.ktNmPerA*gain);
            ratedReference=motor.ratedCurrentA/(motor.ratedTorqueNm*gain);
            suggestedMotorAngleScale=1/(ratio*((divided??motor.canAngleAlreadyDivided)?1:motor.gearRatio));
            double rated=effectiveRatedTorqueNm/outputFactor,target=peak??rated*fraction;
            if(!(target>0))throw new ArgumentException("峰值须为正");
            ff=1/effectiveKt;kp=.35*ff;ki=1.5*ff;
            integral=Math.Max(.35*target,1.5)*ff;
            slew=Math.Max(24*target/period,2)*ff;
            return new {jointModule=motor,context=this,transmission=new {mode,dut,externalRatio=ratio,efficiency=eta,torqueSensorLocation,
                effectiveRatedTorqueNm,totalRatio,outputFactor,effectiveKt,nominalFF,ratedReference,suggestedMotorAngleScale,period,fraction},
                suggested=new {rated,loads=string.Join(",",new[]{.1,.2,.3}.Select(x=>(rated*x).ToString("G8",System.Globalization.CultureInfo.InvariantCulture))),peak=target,scale=suggestedMotorAngleScale,ff,kp,ki,integral,slew}};
        }
    }
}
