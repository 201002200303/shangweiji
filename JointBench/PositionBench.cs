using System.IO;
using System.Threading;
using MotorWorkbench;

namespace JointBench
{
    internal interface IPositionBench : IConnectedBench
    {
        bool SupportsPosition { get; }
        BoardAngle ReadAngle();
        void SendPosition(BoardPositionCommand command, CancellationToken cancellation = default(CancellationToken));
    }

    internal sealed partial class SerialBench
    {
        public bool SupportsPosition { get { return SupportsLiveStream && features.SupportsPosition; } }

        public BoardAngle ReadAngle()
        {
            if (!SupportsPosition) throw new IOException("当前固件不支持输出轴角度反馈。");
            return session.ReadAngle();
        }

        public void SendPosition(BoardPositionCommand command, CancellationToken cancellation = default(CancellationToken))
        {
            if (!SupportsPosition) throw new IOException("当前固件不支持板端位置控制。");
            session.SendPosition(command, cancellation);
        }
    }
}
