using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed partial class ModernWorkbenchSession
    {
        string verifiedSetup, reportFile = "", analysisStatus = "";
        ModernTrialExecutor.Progress packageProgress;
        bool packageSimulation;

        internal byte[] ReadReport()
        {
            string path;
            lock (gate) path=reportFile;
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("暂无报告");
            return File.ReadAllBytes(path);
        }

        internal object Reanalyze(Dictionary<string,object> request)
        {
            string csv=ModernRequest.Str(request,"csv","");
            double peak=ModernRequest.Dbl(request,"peak",0), period=ModernRequest.Dbl(request,"period",0);
            var rows=StiffnessAnalysis.Read(new StringReader(csv));
            string folder=Path.Combine(RunArchive.Root,"Analysis",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"input.csv"),csv);
            StiffnessAnalysis metrics;
            var html=StiffnessReport.Save(folder,"历史 CSV 复算 · "+ModernRequest.Str(request,"name","")+" · 输入文本 SHA256 "+ExperimentCatalog.Hash(csv),rows,peak,period,out metrics);
            return new {ok=true,folder,metrics,html};
        }

        string SetupKey(ExperimentInput input, BoardV2Params settings)
        {
            return input.Fingerprint+"-"+connectionId+"-"+ExperimentCatalog.Hash(new JavaScriptSerializer().Serialize(settings));
        }

        internal object Experiment(Dictionary<string,object> request,bool inspect)
        {
            var input=new ExperimentInput(request);
            bool simulate=ModernRequest.Bool(request,"simulate",true);
            if (input.Definition.operation=="plan")
            {
                var expanded=RecipeExpansion.Expand(input,simulate);
                if(request.ContainsKey("approvedSettings")) expanded["approvedSettings"]=request["approvedSettings"];
                if(inspect && simulate)
                {
                    using(var demo=H723Connection.OpenVirtual(5,true))
                    {
                        ConfigureVirtualBrake(demo,false);
                        return new {ok=true,review=LimitReview.Inspect(TrialPlanCompiler.Compile(expanded),demo,demo.ReadParams())};
                    }
                }
                if(inspect) return ReviewPlan(expanded);
                lock(gate)
                {
                    if(!simulate && (board==null || board.IsVirtual || !ModernRequest.Bool(request,"engineerConfirmed",false) ||
                        ModernRequest.Str(request,"connectionId","")!=connectionId.ToString()))
                        throw new InvalidOperationException("请核对实际连接并确认工程限值，虚拟运行请选择离线演练。");
                    return HandleRunStart(expanded,true);
                }
            }
            var run=new TorqueCycleRun(input);
            if (inspect)
            {
                if (simulate)
                {
                    using (var demo=H723Connection.OpenVirtual(5,true))
                        return new {ok=true,review=run.Review(demo,demo.ReadParams())};
                }
                return WithBoard((b,id)=>{
                    var settings=b.ReadParams();
                    var review=run.Review(b,settings);
                    lock(gate)
                    {
                        if (motionBlock.Length!=0) review.errors.Add(motionBlock);
                        if (b.IsVirtual) review.errors.Add("当前连接为虚拟板，请选择演练或连接实际板卡");
                        if (!input.CheckOnly && verifiedSetup!=SetupKey(input,settings))
                            review.errors.Add("当前连接、参数与样品尚未通过低载预检。请先执行预检并核对报告。");
                    }
                    return new {ok=true,review};
                });
            }
            BoardActivityCoordinator.Lease lease;
            string runNumber;
            lock(gate)
            {
                if (!simulate)
                {
                    if (board==null || board.IsVirtual || !ModernRequest.Bool(request,"engineerConfirmed",false) ||
                        ModernRequest.Str(request,"connectionId","")!=connectionId.ToString())
                        throw new InvalidOperationException("请连接实际板卡并确认当前样品、方向、工装、量程和停止条件。");
                }
                lease=Start(Activity.Trial,"试验包准备中",simulate);
                runNumber=runId;
                trial=null;
                packageSimulation=simulate;
                packageProgress=new ModernTrialExecutor.Progress { TotalS=run.Duration, GroupName=input.Definition.name, Message="核对设备并准备采集" };
                archivePath=reportFile=analysisStatus="";
                Journal.Begin(activePreset,simulate?"合成演练":portName);
            }
            Task.Run(()=>{
                H723Connection source=null;
                RunArchive archive=null;
                string key=null;
                bool completed=false;
                RunWorker(lease,()=>{
                    source=simulate?H723Connection.OpenVirtual(5,true):lease.Board;
                    archive=new RunArchive(RunArchive.Root,new {input.Definition,input.Values,input.CheckOnly,input.Fingerprint,simulate},source);
                    lock(gate) archivePath=archive.Folder;
                    source.Capture=archive;
                    archive.Event("run",new {runId=runNumber});
                    VerifyGrantedSettings(request,source);
                    var settings=source.ReadParams();
                    if (!simulate)
                    {
                        lock(gate)
                        {
                            key=SetupKey(input,settings);
                            bool verified=verifiedSetup==key;
                            verifiedSetup=null;
                            if (!input.CheckOnly && !verified)
                                throw new InvalidOperationException("样品、板卡或参数尚无匹配的低载预检，请重新预检。");
                        }
                    }
                    run.Execute(lease,source,Journal,(elapsed,cycle,stage)=>{
                        lock(gate)
                        {
                            packageProgress.ElapsedS=elapsed;
                            packageProgress.GroupRound=packageProgress.Round=cycle;
                            packageProgress.StepName=stage;
                            packageProgress.Message=(simulate?"合成演练 · ":"")+stage+" · 第 "+cycle+" 圈";
                        }
                    });
                    completed=true;
                    return "加载结束";
                },"试验包已取消","试验包异常停止",()=>{
                    if(source!=null) source.Capture=null;
                    if(simulate && source!=null) source.Dispose();
                },(stop,message,error)=>{
                    if(archive==null) return;
                    archive.Finish(stop,message,error);
                    if(!completed || error!=null || !stop.Confirmed || lease.Token.IsCancellationRequested) return;
                    string folder=Path.Combine(archive.Folder,"results","torsion-ols-v1");
                    try
                    {
                        StiffnessAnalysis metrics;
                        StiffnessReport.Save(folder,(simulate?"合成演练，不能用于验收":"台架采集，需核验同步与工装")+" · "+
                            (input.CheckOnly?"低载预检":"正式流程")+" · "+input.Text("sample")+" · "+input.Definition.version,
                            run.Points,run.Peak,run.Period,out metrics);
                        bool pass=metrics.rmsNm<=input.Positive("tracking");
                        lock(gate)
                        {
                            reportFile=Path.Combine(folder,"report.html");
                            analysisStatus=input.CheckOnly ? string.Format("预检 RMS {0:F3} N·m，允许 {1} N·m。{2}",metrics.rmsNm,input.Positive("tracking"),
                                pass?"请核对曲线、极性、微滑和测角精度。":"跟踪误差超限，未通过。") :
                                string.Format("刚度正向 {0:F3}、负向 {1:F3} N·m/角分。{2}",metrics.positive,metrics.negative,metrics.product);
                            if(!simulate && input.CheckOnly && pass && !lease.Token.IsCancellationRequested) verifiedSetup=key;
                        }
                    }
                    catch(Exception ex)
                    {
                        lock(gate) analysisStatus="分析失败，保留原始记录 · "+ex.Message;
                        File.WriteAllText(Path.Combine(archive.Folder,"analysis-error.txt"),ex.ToString());
                    }
                });
            });
            return new {ok=true,runId=runNumber,totalS=run.Duration};
        }
    }
}
