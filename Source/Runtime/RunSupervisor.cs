using System;

namespace MotorWorkbench
{
    // Only the worker finishes an activity. Waiters may cancel and stop motion,
    // but cannot consume the result before cleanup and publication have finished.
    internal static class RunSupervisor
    {
        internal static BoardStopResult Finish(object stateGate, BoardActivityCoordinator.Lease lease,
            string error, Action cleanup, Action<BoardStopResult, string> publish,
            Action<BoardStopResult, string> archive = null)
        {
            BoardStopResult stop = lease.StopMotion();
            try { if (cleanup != null) cleanup(); }
            catch (Exception ex)
            {
                error = (string.IsNullOrEmpty(error) ? "" : error + " · ") + "资源收尾失败 · " + ex.Message;
            }
            try { if (archive != null) archive(stop, error); }
            catch (Exception ex)
            {
                error = (string.IsNullOrEmpty(error) ? "" : error + " · ") + "记录未完整封存 · " + ex.Message;
            }
            lock (stateGate)
            {
                try { publish(stop, error); }
                finally { lease.Complete(); }
            }
            return stop;
        }
    }
}
