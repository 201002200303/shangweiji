using System;
using System.Threading;
using System.Threading.Tasks;

namespace MotorWorkbench
{
    internal enum BoardStopState { NotStarted, Confirmed, Unconfirmed }

    internal sealed class BoardStopResult
    {
        internal static readonly BoardStopResult NotStarted = new BoardStopResult(BoardStopState.NotStarted, "本次活动未启动板卡");
        internal static readonly BoardStopResult Idle = new BoardStopResult(BoardStopState.Confirmed, "板卡已报告 Idle 且无故障 · 机械静止和残余载荷需另行核对");
        internal readonly BoardStopState State;
        internal readonly string Message;
        internal bool Confirmed { get { return State == BoardStopState.Confirmed; } }

        internal BoardStopResult(BoardStopState state, string message)
        {
            State = state;
            Message = message;
        }

        internal static BoardStopResult Unconfirmed(string reason)
        {
            return new BoardStopResult(BoardStopState.Unconfirmed, "停机未确认 · " + reason);
        }
    }

    internal sealed class BoardActivityCoordinator
    {
        readonly object gate = new object();
        Lease current;
        int stopRequests;

        internal Lease Current { get { lock (gate) return current; } }

        internal Lease Acquire(H723Connection board = null)
        {
            lock (gate)
            {
                if (current != null || stopRequests != 0)
                    throw new InvalidOperationException("板卡活动进行中或正在停机，请等待收尾完成。");
                return current = new Lease(this, board);
            }
        }

        internal BoardStopResult StopAndWait(H723Connection board)
        {
            Lease lease;
            lock (gate)
            {
                stopRequests++;
                lease = current;
            }
            try
            {
                // Stop a separate connected board before waiting for offline analysis.
                if (board != null && lease != null && !ReferenceEquals(lease.Board,board))
                {
                    lease.Cancel();
                    var physical = StopAndConfirm(board,null);
                    var rehearsal = lease.CancelAndWait();
                    if (!physical.Confirmed) return physical;
                    return rehearsal.State == BoardStopState.Unconfirmed ? rehearsal : physical;
                }
                var result = lease == null ? BoardStopResult.NotStarted : lease.CancelAndWait();
                if (board == null || (lease != null && !lease.IsComplete)) return result;
                if (lease != null && ReferenceEquals(lease.Board, board) && result.State != BoardStopState.NotStarted)
                    return result;
                // A parameter operation or an offline rehearsal might not own the connected board.
                return StopAndConfirm(board, null);
            }
            finally { lock (gate) stopRequests--; }
        }

        static BoardStopResult StopAndConfirm(H723Connection board, uint? owner)
        {
            try
            {
                if (board.Inhibited)
                {
                    if (owner.HasValue) board.StopIfOwned(owner.Value);
                    board.ConfirmEmergencyStop();
                    return new BoardStopResult(BoardStopState.Confirmed,"板卡已报告急停锁存，需显式复位");
                }
                board.StopAndConfirm(owner);
                return BoardStopResult.Idle;
            }
            catch (Exception error) { return BoardStopResult.Unconfirmed(error.Message); }
        }

        void Release(Lease lease, TaskCompletionSource<BoardStopResult> completion, BoardStopResult result)
        {
            lock (gate)
            {
                if (ReferenceEquals(current, lease)) current = null;
                // A waiter that starts the next activity must observe the lease released first.
                completion.SetResult(result);
            }
        }

        internal sealed class Lease
        {
            const int FinishTimeoutMs = 3000;
            readonly BoardActivityCoordinator coordinator;
            readonly object gate = new object();
            readonly CancellationTokenSource cancellation = new CancellationTokenSource();
            readonly TaskCompletionSource<BoardStopResult> completion = new TaskCompletionSource<BoardStopResult>();
            H723Connection board;
            uint owner;
            BoardStopResult stopResult;

            internal readonly CancellationToken Token;
            internal H723Connection Board { get { lock (gate) return board; } }
            internal bool IsComplete { get { return completion.Task.IsCompleted; } }

            internal Lease(BoardActivityCoordinator coordinator, H723Connection board)
            {
                this.coordinator = coordinator;
                this.board = board;
                Token = cancellation.Token;
            }

            internal uint BeginRun(H723Connection previewBoard = null)
            {
                lock (gate)
                {
                    Token.ThrowIfCancellationRequested();
                    if (IsComplete || owner != 0)
                        throw new InvalidOperationException("当前板卡租约已结束或已启动。");
                    if (board != null && previewBoard != null && !ReferenceEquals(board, previewBoard))
                        throw new InvalidOperationException("当前板卡租约不能切换连接。");
                    H723Connection selected = board ?? previewBoard;
                    if (selected == null) throw new InvalidOperationException("当前活动没有板卡连接。");
                    owner = selected.BeginRun();
                    board = selected;
                    return owner;
                }
            }

            internal void Cancel()
            {
                lock (gate)
                    if (!IsComplete) cancellation.Cancel();
            }

            internal BoardStopResult StopMotion()
            {
                lock (gate)
                {
                    if (owner == 0) return BoardStopResult.NotStarted;
                    if (stopResult == null) stopResult = StopAndConfirm(board, owner);
                    return stopResult;
                }
            }

            internal BoardStopResult CancelAndWait()
            {
                Cancel();
                StopMotion();
                if (completion.Task.Wait(FinishTimeoutMs)) return completion.Task.Result;
                return BoardStopResult.Unconfirmed("等待活动收尾超过 " + FinishTimeoutMs + " ms，请检查板卡连接、输出状态及最终结果。");
            }

            internal BoardStopResult Complete()
            {
                lock (gate)
                {
                    if (IsComplete) return completion.Task.Result;
                    var result = StopMotion();
                    coordinator.Release(this, completion, result);
                    cancellation.Dispose();
                    return result;
                }
            }
        }
    }
}
