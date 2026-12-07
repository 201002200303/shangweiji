using System;
using System.IO;
using System.Threading;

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
        protected virtual void SaveMeasurement() { File.WriteAllBytes(Path.Combine(Folder,"measurement.csv"),journal.Csv()); }
        H723Connection source;
        RunArchive archive;
        internal bool Preview, Accelerate;
        internal volatile string Folder = "", Report = "", Summary = "";
        internal RunProgress Snapshot() { lock (gate) return progress.Copy(); }
        internal abstract LimitReview Review(H723Connection board, BoardV2Params settings);
        protected abstract string Execute(BoardActivityCoordinator.Lease lease, H723Connection board, BoardV2Params settings);
        protected abstract string Analyze(string directory);

        internal string Run(BoardActivityCoordinator.Lease lease, ModernRunJournal log, string id)
        {
            journal = log;
            lease.Token.ThrowIfCancellationRequested();
            source = Preview ? H723Connection.OpenVirtual(5, Accelerate) : lease.Board;
            if (Preview) ConfigureVirtualBrake(source, false);
            var settings = source.ReadParams();
            archive = new RunArchive(RunArchive.Root,inputRecord,source,bench:Bench,mode:EncoderMode,port:EncoderPort,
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
            source.ValidateCommand=null;
            source.Capture = null;
            if (Preview) source.Dispose();
        }

        internal void Finish(BoardStopResult stop, string message, string error, CancellationToken token)
        {
            if (archive == null) return;
            archive.Finish(stop, message, error);
            if (Package == null || !stop.Confirmed || error != null || token.IsCancellationRequested) return;
            try
            {
                string analysis=Package.analysis;
                bool script=ExternalScriptAnalyzer.IsScript(analysis);
                string directory=script ? Path.Combine(Folder,"analysis") : Path.Combine(Folder,"results",analysis);
                string summary;
                if(script || analysis=="none")
                {
                    SaveMeasurement();
                    summary=script ? ExternalScriptAnalyzer.Run(Package,Folder,directory) : "仅保存测量数据";
                }
                else summary=Analyze(directory);
                string report=Path.Combine(directory,"report.html");
                if(File.Exists(report))
                {
                    string html=File.ReadAllText(report);
                    int body=html.IndexOf("<body>",StringComparison.OrdinalIgnoreCase);
                    File.WriteAllText(report,html.Insert(body<0?html.Length:body+6,"<p>"+archive.Statistics+"</p>"));
                    Report=report;
                }
                Summary=summary+" · "+archive.Statistics;
            }
            catch (Exception ex)
            {
                Summary = "分析失败，保留原始记录 · " + ex.Message+" · "+archive.Statistics;
                File.WriteAllText(Path.Combine(Folder,"analysis-error.txt"),ex.ToString());
            }
        }

        internal static void ConfigureVirtualBrake(H723Connection connection, bool persist)
        {
            var settings = connection.ReadParams().Clone();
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
