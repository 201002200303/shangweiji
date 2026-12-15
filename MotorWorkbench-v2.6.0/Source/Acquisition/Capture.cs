using System;

namespace MotorWorkbench
{
    // Receive time belongs to the host clock. Board ticks and sensor ages
    // remain in the original frames and must survive offline reprocessing.
    internal interface ICapture
    {
        void Frame(string direction, BoardFrame frame);
        void Event(string kind, object value);
        void Check();
    }
}
