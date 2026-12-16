using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal sealed class RunProgress
    {
        public double ElapsedS, TotalS, LockElapsedS;
        public int StepIndex, Round = 1, GlobalRound = 1, GroupRound = 1;
        public string GroupName = "", StepName = "", LockStage, Message;
        public double? LockedV, TargetNm, LockTimeoutS;
        public RunProgress Copy() { return (RunProgress)MemberwiseClone(); }
    }

    // One instance per submission. The session owns the lease, the run owns its capture and results.
    internal abstract class TrialRun
    {
        protected readonly object gate = new object();
        protected RunProgress progress = new RunProgress();
        protected ModernRunJournal journal;
        protected object inputRecord;
        internal ExperimentDefinition Package;
        internal SessionEnvelope Envelope;
        internal System.Collections.Generic.Dictionary<string,object> Bench;
        protected virtual string EncoderPort {get{return null;}}
        protected virtual int? EncoderMode {get{return null;}}
        protected virtual uint? PreviewMotorLimitMilliA {get{return null;}}
        protected virtual void SaveMeasurement() { File.WriteAllBytes(Path.Combine(Folder,"measurement.csv"),journal.Csv()); }
        protected virtual bool AnalyzeInterruptedMeasurement {get{return false;}}
        H723Connection source;
        RunArchive archive;
        string runId;
        protected virtual string AngleSource(bool simulation) { return simulation ? "simulated" : "motor"; }
        internal bool Preview, Accelerate;
        internal volatile string Folder = "", Report = "", Summary = "";
        internal RunProgress Snapshot() { lock (gate) return progress.Copy(); }
        internal abstract LimitReview Review(H723Connection board, BoardV2Params settings);
        protected abstract string Execute(BoardActivityCoordinator.Lease lease, H723Connection board, BoardV2Params settings);
        protected abstract string Analyze(string directory);

        internal string Run(BoardActivityCoordinator.Lease lease, ModernRunJournal log, string id)
        {
            runId=id;
            journal = log;
            lease.Token.ThrowIfCancellationRequested();
            source = Preview ? OpenPreviewBoard(Accelerate) : lease.Board;
            var settings = source.ReadParams();
            journal.RecordBoardCurve(source.IsVirtual,settings);
            journal.Bind(source,Bench);
            journal.RecordAngleSource(AngleSource(source.IsVirtual));
            archive = new RunArchive(RunArchive.Root,inputRecord,source,bench:Bench,mode:source.IsVirtual?null:EncoderMode,port:source.IsVirtual?null:EncoderPort,
                runId:id,angleSource:AngleSource(source.IsVirtual),
                calibration:new {source=source.IsVirtual?"虚拟板实读":"H723 实读",settings.LoadedFromFlash,settings.Feedforward});
            Folder = archive.Folder;
            source.Capture = archive;
            archive.Event("run", new {runId=id});
            archive.Event("settings", settings);
            if(Envelope!=null) source.ValidateCommand=Envelope.Check;
            var limits = Review(source, settings);
            archive.Event("limits", limits);
            limits.Require();
            return Execute(lease, source, settings);
        }

        internal void Release()
        {
            if (source == null) return;
            journal.Bind(null,null);
            source.ValidateCommand=null;
            source.Capture = null;
            if (Preview) source.Dispose();
        }

        internal void Finish(BoardStopResult stop, string message, string error, CancellationToken token)
        {
            if (archive == null) return;
            archive.Finish(stop, message, error);
            if (Package == null)
            {
                if(journal.Count>0)
                {
                    File.WriteAllBytes(Path.Combine(Folder,"measurement.csv"),journal.Csv());
                    File.WriteAllBytes(Path.Combine(Folder,"report.html"),journal.Html());
                }
                return;
            }
            bool cancelled=token.IsCancellationRequested;
            bool completed=stop.Confirmed && error==null && !cancelled;
            if (!completed && journal.Count==0) return;
            string analysis=Package.analysis;
            bool script=ExternalScriptAnalyzer.IsScript(analysis);
            string directory=script ? Path.Combine(Folder,"analysis") : Path.Combine(Folder,"results",analysis);
            try
            {
                if (!completed || script || analysis=="none") SaveMeasurement();
                string summary;
                if (!completed && (!script || !AnalyzeInterruptedMeasurement))
                    summary=SavePartialReport(directory,stop,cancelled,error);
                else if (script) summary=ExternalScriptAnalyzer.Run(Package,Folder,directory);
                else if (analysis=="none") summary="仅保存测量数据";
                else summary=Analyze(directory);
                PublishReport(directory,summary);
            }
            catch (Exception ex)
            {
                string failure="分析失败，保留原始记录 · "+ex.Message;
                Summary=failure+" · "+archive.Statistics;
                File.WriteAllText(Path.Combine(Folder,"analysis-error.txt"),ex.ToString());
                if (!completed)
                    PublishReport(directory,SavePartialReport(directory,stop,cancelled,error)+" · "+failure);
            }
        }

        string SavePartialReport(string directory,BoardStopResult stop,bool cancelled,string error)
        {
            string reason=cancelled ? "操作者中途停止试验" : error ?? "试验提前结束";
            string summary=reason+" · 已输出当前阶段报告";
            Directory.CreateDirectory(directory);
            var metrics=new {
                summary,reason,conclusion=cancelled ? "aborted_cancelled" : "aborted_runtime",
                sampleCount=journal.Count,stop=stop.State.ToString(),stopMessage=stop.Message
            };
            File.WriteAllText(Path.Combine(directory,"metrics.json"),new JavaScriptSerializer().Serialize(metrics));
            string html=Encoding.UTF8.GetString(journal.Html());
            File.WriteAllText(Path.Combine(directory,"report.html"),html.Replace("<body>","<body><p>"+
                WebUtility.HtmlEncode(summary+" · "+stop.Message)+"</p>"));
            return summary;
        }

        void PublishReport(string directory,string summary)
        {
            string report=Path.Combine(directory,"report.html");
            if (File.Exists(report))
            {
                string html=File.ReadAllText(report);
                int body=html.IndexOf("<body>",StringComparison.OrdinalIgnoreCase);
                File.WriteAllText(report,html.Insert(body<0?html.Length:body+6,"<p>试验编号 "+WebUtility.HtmlEncode(runId)+" · "+archive.Statistics+"</p>"));
            }
            else report="";
            Summary=summary+" · "+archive.Statistics;
            Report=report;
        }

        internal H723Connection OpenPreviewBoard(bool accelerate)
        {
            var board=H723Connection.OpenVirtual(5,accelerate);
            try
            {
                ConfigureVirtualBrake(board,false,PreviewMotorLimitMilliA);
                return board;
            }
            catch
            {
                board.Dispose();
                throw;
            }
        }

        internal static void ConfigureVirtualBrake(H723Connection connection, bool persist, uint? motorLimitMilliA = null)
        {
            var settings = connection.ReadParams().Clone();
            if (motorLimitMilliA.HasValue) settings.MotorLimitMilliA = motorLimitMilliA.Value;
            settings.DynDecimals = 3;
            ushort full = settings.DacRangeMilliV;
            settings.Feedforward = new[] {
                new FeedforwardPoint(0,0),
                new FeedforwardPoint((uint)(full * VirtualBoard.BrakeMilliNmPerMilliV),full)
            };
            connection.ApplyParams(settings,persist);
        }
    }
}
