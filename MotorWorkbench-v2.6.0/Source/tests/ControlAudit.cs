using System;
using System.Linq;
using System.Collections.Generic;

namespace MotorWorkbench
{
    internal static class ControlAudit
    {
        const double dt=.005,gap=.125;
        static double worstRms,worstTrim,worstPeak,worstAngle,worstIntegral;
        static void Check(bool ok,string message){if(!ok)throw new Exception("audit "+message);}
        static double Contact(double x){return Math.Sign(x)*Math.Max(0,Math.Abs(x)-gap);}
        static double Limit(double v,double bound){return Math.Max(-bound,Math.Min(bound,v));}
        static ExperimentInput Input(Transmission t,double peak,double limit){
            var d=ExperimentCatalog.List().Single(x=>x.id=="stiffness");
            var v=d.parameters.ToDictionary(p=>(string)p[0],p=>p[3]);
            v["ff"]=t.ff;v["kp"]=t.kp;v["ki"]=t.ki;v["integral"]=t.integral;v["slew"]=t.slew;
            v["current"]=limit;v["dead"]=0;v["peak"]=peak;
            return new ExperimentInput(new Dictionary<string,object>{{"id",d.id},{"digest",d.digest},{"values",v}});
        }
        static void Triangle(double k,double stiffness,double bias){
            double peak=k==2?100:10,limit=k==2?50:1.5*peak/k;
            var t=new Transmission{moduleId="ec-a7225-p2-22h-b"};
            JointModuleProfile.Measure(t.moduleId,k/(1+bias));t.Resolve(120,1,peak);
            var pi=new SignedTorqueController(Input(t,peak,limit));
            double angle=0,feedback=0,ss=0,previous=0,trim=0,largest=0;
            int flips=0,lastSign=0;
            var delay=new Queue<double>(Enumerable.Repeat(0d,4));
            for(int i=0;i<48000;i++){
                double target=SignedTorqueController.Triangle(i*dt%120,120,peak);
                double u=pi.Next(target,delay.Dequeue(),dt);
                Check(Math.Abs(u)<=limit+1e-8&&Math.Abs(u-previous)<=t.slew*dt+1e-8,"command bounds");
                previous=u;trim=Math.Max(trim,Math.Abs(pi.Integral)/t.integral.Value);
                // Overdamped shaft, finite free speed, implicit spring update on either flank.
                double drive=k*u,free=angle+dt*drive/(.04*stiffness);
                double next=free-Contact(free)*(dt/(.04+dt));
                angle+=Limit(next-angle,180*dt);feedback=Contact(angle)*stiffness;
                delay.Enqueue(feedback);
                if(i>=24000){
                    double err=(feedback-target)/peak;ss+=err*err;largest=Math.Max(largest,Math.Abs(err));
                    if(Math.Abs(err)>.02){int sign=Math.Sign(err);if(sign!=lastSign)flips++;lastSign=sign;}
                }
            }
            worstRms=Math.Max(worstRms,Math.Sqrt(ss/24000));worstIntegral=Math.Max(worstIntegral,trim);
            worstPeak=Math.Max(worstPeak,largest);
            Check(trim<1&&Math.Sqrt(ss/24000)<.05&&largest<.15&&flips<=8,"tracking "+k+" "+stiffness+" "+bias+" "+trim+" "+largest+" "+flips);
        }
        static void Sine(double k,double stiffness){
            double peak=k==2?100:10,limit=k==2?50:1.5*peak/k;
            var sp=new TrialSineStallPlan(peak,12,6000,limit,1.5);
            PeakSearch pos=null;
            var cal=new SineStallCalibration();
            double x=0,cmd=0;
            for(int side=0;side<2;side++){
                var search=new PeakSearch(sp,0,limit,pos);
                for(int i=0;;i++){
                    Check(i<120000,"seek convergence");
                    double torque=Limit(Contact(x)*stiffness,k*limit);
                    if(search.Observe(i*dt,cmd,x,torque,torque/k,0))break;
                    double speed;cmd=search.Advance(cmd,x,torque,dt,out speed);
                    x+=Limit((cmd-x)*.25,speed*6*dt);
                }
                worstAngle=Math.Max(worstAngle,Math.Abs(search.Contact-(side==0?gap:-gap)));
                Check(Math.Abs(search.Stiffness/stiffness-1)<.03,"slope");
                if(side==0){pos=search;cal.PosContactDeg=search.Contact;cal.PosStiffnessNmPerDeg=search.Stiffness;
                    search.Table(search.Contact,out cal.PosTqTable,out cal.PosAngTable);}
                else{cal.NegContactDeg=search.Contact;cal.NegStiffnessNmPerDeg=search.Stiffness;
                    search.Table(search.Contact,out cal.NegTqTable,out cal.NegAngTable);}
            }
            x=0;double max=0;
            for(int i=0;i<7200;i++){
                double target,speed;
                cmd=cal.Next(sp,i*dt,dt,Contact(x)*stiffness,out target,out speed);
                x+=Limit((cmd-x)*.25,speed*6*dt);
                max=Math.Max(max,Math.Abs(Contact(x)*stiffness)/peak);
                worstTrim=Math.Max(worstTrim,Math.Max(Math.Abs(cal.TrimPosDeg),Math.Abs(cal.TrimNegDeg))*stiffness/peak);
            }
            Check(max>.8&&max<1.35+5/peak,"sine peak "+max);
        }
        static void SeekAndSettle(double k,double rigidity){
            double target=k==2?100:10;
            foreach(double slope in new[]{.1,1.0}){
                var window=new AutoLoadController(target,100);
                ushort? locked=null;double torque=0;
                for(uint i=0;i<1600;i++){
                    double voltage=Math.Min(10,target/(slope*target));
                    torque+=(voltage*slope*target-torque)*dt/(.15+1/rigidity*.1);
                    locked=window.Observe(new BoardSample{TickMs=i*5,TorqueMilliNm=(int)(1000*torque),
                        MotorCurrentMilliA=(int)(1000*torque/k),SpeedMilliRpm=3100,DacCommandMilliV=(ushort)(1000*voltage)},i*dt,i==150);
                    if(locked.HasValue){Check(i>=250,"gap window");break;}
                }
                Check(locked.HasValue,"low slope");
            }
        }
        static void NoFalseLock(double target){
            var slow=new AutoLoadController(target,100);
            for(uint i=0;i<400;i++){
                // Unreachable with a weak brake, overshoot, stale sensor and insufficient slip.
                var sample=new BoardSample{TickMs=i*5,SpeedMilliRpm=i<300?3100:2900,DacCommandMilliV=10000,
                    TorqueMilliNm=(int)(target*(i<100?500:i<200?1200:1000)),TorqueAgeMs=(ushort)(i>=200&&i<300?150:0)};
                Check(!slow.Observe(sample,i*dt,false).HasValue,"false lock");
            }
        }
        static void StallEnvelope(double k){
            double target=k==2?100:10;
            var step=new {mode="stall",stallShape="const",stallStartNm=target,stallEndNm=target,stallLockV=6,stallMaxCurrentA=target/k};
            var json=JointModuleProfile.Json;
            var plan=TrialPlanCompiler.Compile(json.Deserialize<Dictionary<string,object>>(json.Serialize(new {steps=new[]{step}})),false);
            var command=plan.Groups[0].Steps[0].Evaluate(0,1,0).Command;
            Check(command.BrakeDirectMv==6000&&command.CurrentA==target/k&&command.FeedTorqueNm==target,"stall units "+command.FeedTorqueNm);
            using(var board=H723Connection.OpenVirtual(5,true)){
                var settings=board.ReadParams();
                settings.MotorLimitMilliA=(uint)Math.Max(1,command.CurrentA*1000-1);
                settings.DacLimitMilliV=5999;
                var r=LimitReview.Inspect(plan,board,settings);
                Check(!r.allowed&&r.errors.Any(x=>x.Contains("电流"))&&r.errors.Any(x=>x.Contains("OUT1")),"stall limits");
            }
        }
        static void LongReverseTravel()
        {
            var plan=new TrialSineStallPlan(50.4,10,10000,30,2);
            var reverse=new PeakSearch(plan,0,30,new PeakSearch(plan,0,30,null));
            double x=0,cmd=0,speed;
            for(int i=0;i<6000;i++)
            {
                // 30 degrees of observed travel with residual positive torque before negative contact.
                double t=.7+Math.Min(0,x+30)*4;
                if(reverse.Observe(i*dt,cmd,x,t,1,0)) return;
                cmd=reverse.Advance(cmd,x,t,dt,out speed);
                x+=Limit((cmd-x)*.25,speed*6*dt);
            }
            throw new Exception("30-degree reverse travel failed to acquire negative peak within 30 s");
        }

        internal static void Run(){
            LongReverseTravel();
            NoFalseLock(10);
            NoFalseLock(100);
            foreach(double gain in new[]{1d,2,18,40})StallEnvelope(gain);
            foreach(double k in new[]{1d,2,18,40})foreach(double s in new[]{.5,10,50,200}){
                foreach(double e in new[]{-.2,0,.2})Triangle(k,s,e);
                Sine(k,s);SeekAndSettle(k,s);
            }
            var t=new Transmission{moduleId="ec-a7225-p2-22h-b"};
            JointModuleProfile.Measure(t.moduleId,2);t.Resolve(120,1,100);
            var pi=new SignedTorqueController(Input(t,100,50));
            for(int i=0;i<10000;i++)pi.Next(100,0,dt);
            Check(pi.Integral==0,"integrator wound up against current/slew");
            var search=new PeakSearch(new TrialSineStallPlan(10,12,6000,5,1.5),0,5,null);
            search.Observe(0,0,0,9.5,5,0);
            bool stopped=false;
            try{search.Observe(3.6,0,0,9.5,5,0);}catch(InvalidOperationException){stopped=true;}
            Check(!stopped,"unconfigured 95% current stop");
            Console.WriteLine("AUDIT rms={0:F6} abs={1:F6} integral={2:F6} contactDeg={3:F6} trim={4:F6}",worstRms,worstPeak,worstIntegral,worstAngle,worstTrim);
        }
    }
}
