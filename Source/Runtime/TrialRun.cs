using System;
using System.IO;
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
        protected string analysis;
        H723Connection source;
        RunArchive archive;
        internal bool Preview, Accelerate;
        internal volatile string Folder = "", Report = "", Summary = "";
        internal string QualifiedSetup;
        internal RunProgress Snapshot() { lock (gate) return progress.Copy(); }
        internal abstract LimitReview Review(H723Connection board, BoardV2Params settings, string previous);
        protected abstract string Execute(BoardActivityCoordinator.Lease lease, H723Connection board, BoardV2Params settings);
        protected abstract string Analyze(string directory);

        internal static string SettingsKey(BoardV2Params settings)
        {
            return ExperimentCatalog.Hash(new JavaScriptSerializer().Serialize(settings));
        }

        internal string Run(BoardActivityCoordinator.Lease lease, ModernRunJournal log, string id, string previous, string approved)
        {
            journal = log;
            lease.Token.ThrowIfCancellationRequested();
            source = Preview ? H723Connection.OpenVirtual(5, Accelerate) : lease.Board;
            if (Preview) ConfigureVirtualBrake(source, false);
            archive = new RunArchive(RunArchive.Root, inputRecord, source);
            Folder = archive.Folder;
            source.Capture = archive;
            archive.Event("run", new {runId=id});
            var settings = source.ReadParams();
            archive.Event("settings", settings);
            var limits = Review(source, settings, previous);
            if (approved.Length != 0 && approved != SettingsKey(settings))
                limits.errors.Add("授权后板卡参数已变化，请重新预检和授权。");
            archive.Event("limits", limits);
            limits.Require();
            return Execute(lease, source, settings);
        }

        internal void Release()
        {
            if (source == null) return;
            source.Capture = null;
            if (Preview) source.Dispose();
        }

        internal void Finish(BoardStopResult stop, string message, string error, CancellationToken token)
        {
            if (archive == null) return;
            archive.Finish(stop, message, error);
            if (analysis == null || !stop.Confirmed || error != null || token.IsCancellationRequested) return;
            string directory = Path.Combine(Folder,"results",analysis);
            try
            {
                Summary = Analyze(directory);
                Report = Path.Combine(directory,"report.html");
            }
            catch (Exception ex)
            {
                QualifiedSetup = null;
                Summary = "分析失败，保留原始记录 · " + ex.Message;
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
