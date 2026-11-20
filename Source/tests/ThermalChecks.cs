using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal static class ThermalChecks
    {
        static void Check(bool ok,string message) { if (!ok) throw new Exception(message); }
        static MotorFeedback Feedback(double temp,double a)
        { return new MotorFeedback { MotorTemperature=temp, DriverTemperature=30, PhaseCurrent=a }; }
        sealed class TestLink : ICanLink
        {
            public bool Lost, Applied, Stuck;
            public int Last = -1;
            public CanFrame Query(CanFrame request, Func<CanFrame,bool> matches,Action<string> trace,int timeout)
            {
                CanFrame reply;
                if(request.Data[0]==0xe0) reply=new CanFrame(1,0xa0,28,0xfe,0xd4,1,0x2c);
                else
                {
                    Last=(request.Data[1]<<8)|request.Data[2];
                    Applied |= Last>0;
                    if (Lost && Applied) throw new TimeoutException("模拟失联");
                    int code=(int)Math.Round((30+(Stuck && Applied ? 3 : Last/100.0))*4095/60);
                    reply=new CanFrame(1,0x20,0x80,0,0x80,(byte)(code>>8),(byte)code,
                        (byte)(Last==0 ? 100 : 254),110);
                }
                Check(matches(reply),"模拟 CAN 帧过滤");
                return reply;
            }
        }
        public static void Run(string dir)
        {
            var plan=new ThermalPlan { Levels="4,5", Hold=.1,Window=.1,Timeout=3, Resolution=.25m };
            var settings=new WorkbenchSettings();
            int[] levels=plan.Validate(settings);
            var search=new ThermalSearch(plan,levels);
            for(int t=0;t<14;t++) search.Update(t,Feedback(95,4),.02);
            Check(search.Target==500 && search.StablePoints.Count==1,"4 A plateau");
            Check(search.Update(14,Feedback(102,5),.02)=="到限撤流" && search.Target==0,"102.0 inclusive");
            search.Update(15,Feedback(102.5,0),.02);
            search.Update(16,Feedback(95,0),.02);
            search.Update(17,Feedback(95.5,0),.02);
            for(int t=18;t<=24;t++) search.Update(t,Feedback(95,0),.02);
            Check(search.Target==450 && !search.Cooling,"cooled midpoint");
            for(int t=25;t<=38;t++) search.Update(t,Feedback(98,4.5),.02);
            Check(search.Target==475,"stable midpoint moves lower bound");
            search.Update(39,Feedback(102.5,4.75),.02);
            Check(search.Outcome!=null && search.StablePoints.Count==2,"precision termination excludes limit points");

            search=new ThermalSearch(plan,levels);
            for(int t=0;t<=12;t++) search.Update(t,Feedback(95,4),.02);
            search.Update(13,Feedback(102,4),.02);
            Check(search.Outcome!=null && search.StablePoints.Count==0,"limit before simultaneous stability");
            search=new ThermalSearch(plan,levels);
            for(int t=0;t<=20;t++) search.Update(t,Feedback(95,2),.02);
            Check(search.StablePoints.Count==0,"current mismatch cannot certify equilibrium");
            search.Update(181,Feedback(95,2),.02);
            Check(search.Outcome.Contains("超时"),"finite hold timeout");
            search=new ThermalSearch(plan,levels);
            for(int t=0;t<14;t++) search.Update(t,Feedback(95,4),.02);
            search.Update(14,Feedback(102,5),.02);
            for(int t=15;t<=21;t++) search.Update(t,Feedback(95,0),.02);
            search.Update(22,Feedback(102,4.5),.02);
            for(int t=23;t<=29;t++) search.Update(t,Feedback(95,0),.02);
            Check(search.Target==425,"failed midpoint lowers upper bound");
            var report=new ThermalReport(plan,search,1);
            report.Add(new ThermalPoint{State="到限撤流", Seconds=14, Target=5, Current=5, Motor=102, Driver=33});
            report.Add(new ThermalPoint{State="已确认撤流", Seconds=14.1, Target=0, Current=0, Motor=102.5, Driver=33});
            report.Add(new ThermalPoint{State="冷却完成", Seconds=21, Target=0, Current=0, Motor=95, Driver=32});
            string reportCsv=Path.Combine(dir,"thermal-example.csv");
            report.Save(reportCsv,"验证");
            string html=File.ReadAllText(Path.ChangeExtension(reportCsv,"html"));
            Check(html.Contains("102.5") && html.Contains("polyline") && html.Contains("冷却完成"),"report curve and cooling peak");
            Check(File.ReadAllLines(Path.ChangeExtension(reportCsv,"points.csv")).Length==2,"only stable point exported");
            var old=SettingsStore.Current;
            SettingsStore.Current=settings;
            try
            {
                foreach(var link in new[]{new TestLink(),new TestLink{Lost=true},new TestLink{Stuck=true}})
                {
                    string path=Path.Combine(dir,Guid.NewGuid().ToString("N")+".csv");
                    string result=ThermalRunner.Run(plan,link,1,path,CancellationToken.None,delegate{});
                    Check(link.Last==0 && link.Applied,"physical stop command");
                    Check(link.Lost||link.Stuck ? result.Contains("零电流未确认") : result.Contains("首档"),"stop result "+result);
                    Check(File.Exists(Path.ChangeExtension(path,"html")) && File.ReadAllLines(Path.ChangeExtension(path,"points.csv")).Length==1,"partial report");
                }
            }
            finally { SettingsStore.Current=old; }
            Console.WriteLine("PASS: thermal plateau, cooldown, bisection, 102 C priority, timeout and simulated CAN zero confirmation");
        }
    }
}
