using System;
using System.Threading;
using System.Threading.Tasks;

namespace MotorWorkbench
{
    internal static class BoardActivityChecks
    {
        static void Assert(bool condition, string reason)
        {
            if (!condition) throw new Exception("板卡活动 · " + reason);
        }

        static void RejectConcurrentActivity(BoardActivityCoordinator coordinator, H723Connection connection)
        {
            try { coordinator.Acquire(connection); }
            catch (InvalidOperationException) { return; }
            throw new Exception("板卡活动 · 同一板卡允许并发租约");
        }

        static uint Drive(BoardActivityCoordinator.Lease lease)
        {
            uint owner = lease.BeginRun();
            for (int frame = 0; frame < 12; frame++)
            {
                lease.Board.Send(owner, new H723Setpoint {
                    Mode = H723Mode.Speed, SpeedRpm = 30, CurrentA = 1,
                    BrakeDirect = true, BrakeDirectMv = 2500
                });
            }
            Assert(lease.Board.Latest.HasValue && lease.Board.Latest.Value.DacCommandMilliV == 2500,
                "虚拟板处于非零输出");
            return owner;
        }

        static void AssertIdle(VirtualBoard board, H723Connection connection)
        {
            Assert(board.Stage == BoardStage.Idle && board.SpeedCommandMilliRpm == 0 &&
                board.CurrentLimitMilliA == 0 && connection.Latest.HasValue &&
                connection.Latest.Value.DacCommandMilliV == 0, "板卡已确认 Idle 且电机给定与 OUT1 归零");
        }

        internal static void Run()
        {
            EmergencyStopWaitsForOwner();
            CleanupPrecedesRelease();
            BoardStopAndCalibration();
            ConnectionLost();
            Console.WriteLine("PASS board activity: emergency Idle confirmation, cancellation waits for lease, immediate restart, K2, calibration hold and disconnect honesty");
        }

        static void CleanupPrecedesRelease()
        {
            var coordinator = new BoardActivityCoordinator();
            var lease = coordinator.Acquire();
            string published = null;
            using (var entered = new ManualResetEventSlim())
            using (var resume = new ManualResetEventSlim())
            {
                var worker = Task.Run(() => RunSupervisor.Finish(new object(), lease, "first", () => {
                    entered.Set();
                    Assert(resume.Wait(2000), "cleanup resumed");
                    throw new Exception("second");
                }, (stop, error) => published = error));
                Assert(entered.Wait(2000), "cleanup started");
                var waiter = Task.Run(() => lease.CancelAndWait());
                Assert(lease.Token.WaitHandle.WaitOne(2000), "stop received");
                Assert(!waiter.IsCompleted && !lease.IsComplete, "waiter cannot settle during cleanup");
                RejectConcurrentActivity(coordinator, null);
                resume.Set();
                Assert(waiter.Wait(2000) && published != null && published.Contains("first") &&
                    published.Contains("second"), "both errors published before waiter returns");
                worker.Wait();
                coordinator.Acquire().Complete();
            }
        }

        static void EmergencyStopWaitsForOwner()
        {
            var board = new VirtualBoard(761, 5);
            using (var connection = H723Connection.OpenVirtual(board, true))
            using (var cancelling = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                var coordinator = new BoardActivityCoordinator();
                var lease = coordinator.Acquire(connection);
                uint first = Drive(lease);
                var worker = Task.Run(() => {
                    try
                    {
                        Assert(lease.Token.WaitHandle.WaitOne(2000), "运行收到停止通知");
                        Assert(lease.StopMotion().Confirmed, "等待收尾之前先确认停机");
                        cancelling.Set();
                        Assert(finish.Wait(2000), "测试获准结束运行");
                    }
                    finally { lease.Complete(); }
                });
                var stop = Task.Run(() => coordinator.StopAndWait(connection));
                try
                {
                    Assert(cancelling.Wait(2000), "急停驱动执行方收尾");
                    AssertIdle(board, connection);
                    Assert(!stop.IsCompleted, "物理已停时仍等待先前执行方退出");
                    RejectConcurrentActivity(coordinator, connection);
                }
                finally { finish.Set(); }
                Assert(stop.GetAwaiter().GetResult().Confirmed, "急停报告板卡已确认");
                worker.GetAwaiter().GetResult();
                var next = coordinator.Acquire(connection);
                uint second = Drive(next);
                Assert(first != second && lease.Complete().Confirmed, "重新启动使用新编号且旧租约收尾幂等");
                Assert(board.Stage == BoardStage.LiveTrack && board.RunId == second, "旧租约收尾不停止新运行");
                var nextWorker = FinishOnCancellation(next);
                Assert(next.CancelAndWait().Confirmed, "持续点动租约可主动结束");
                nextWorker.GetAwaiter().GetResult();
                AssertIdle(board, connection);
            }
        }

        static void BoardStopAndCalibration()
        {
            var board = new VirtualBoard(762, 5);
            using (var connection = H723Connection.OpenVirtual(board, true))
            {
                var coordinator = new BoardActivityCoordinator();
                var lease = coordinator.Acquire(connection);
                uint owner = Drive(lease);
                var envelope=SessionEnvelope.Parse(new[]{"--allow-physical","--max-torque=20","--max-current=15"});
                connection.OnControlLost(envelope.Revoke);
                connection.Simulate(b => b.PressK2());
                Assert(!envelope.Valid,"K2 撤销托管");
                Assert(board.Stage == BoardStage.Complete && board.CurrentLimitMilliA == 0 &&
                    connection.Latest.Value.DacCommandMilliV == 0, "K2 在板端立即卸载");
                bool stopped = false;
                try { connection.Send(owner, new H723Setpoint { Mode = H723Mode.Current, CurrentA = 1 }); }
                catch (OperationCanceledException) { stopped = true; }
                Assert(stopped && lease.Complete().Confirmed, "K2 停止使执行退出并确认 Idle");
                AssertIdle(board, connection);

                var calibration = coordinator.Acquire(connection);
                try
                {
                    Drive(calibration);
                    Assert(calibration.StopMotion().Confirmed, "标定在写入前确认停机");
                    RejectConcurrentActivity(coordinator, connection);
                    // Keep the lease during the read/write phase after stopping motion.
                    var settings = connection.ReadParams();
                    connection.ApplyParams(settings, false);
                }
                finally { Assert(calibration.Complete().Confirmed, "保留确认结果并结束标定租约"); }
                var read = coordinator.Acquire(connection);
                Assert(read.Complete().State == BoardStopState.NotStarted, "只读操作不发送运行给定");
            }
        }

        static void ConnectionLost()
        {
            var board = new VirtualBoard(763, 5);
            using (var connection = H723Connection.OpenVirtual(board, true))
            {
                var coordinator = new BoardActivityCoordinator();
                var lease = coordinator.Acquire(connection);
                Drive(lease);
                var worker = FinishOnCancellation(lease);
                connection.Simulate(b => b.SetConnected(false));
                try
                {
                    var result = coordinator.StopAndWait(connection);
                    worker.GetAwaiter().GetResult();
                    Assert(result.State == BoardStopState.Unconfirmed && !result.Message.Contains("输出已归零"),
                        "断链如实报告停机未确认");
                    Assert(coordinator.Current == null, "已退出的断链活动释放租约");
                    connection.Simulate(b => b.Advance(BoardProtocol.HeartbeatTimeoutMs));
                    Assert(board.Fault == BoardFault.HeartbeatLost && board.CurrentLimitMilliA == 0 &&
                        board.SpeedCommandMilliRpm == 0, "断链后板端看门狗停止");
                }
                finally { connection.Simulate(b => b.SetConnected(true)); }
            }
        }

        static Task FinishOnCancellation(BoardActivityCoordinator.Lease lease)
        {
            return Task.Run(() =>
            {
                try { Assert(lease.Token.WaitHandle.WaitOne(2000), "活动收到取消通知"); }
                finally { lease.Complete(); }
            });
        }
    }
}
