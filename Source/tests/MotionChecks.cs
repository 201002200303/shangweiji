using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace MotorWorkbench
{
    internal static class MotionChecks
    {
        public static void Run()
        {
            foreach (ControlMode mode in new[] { ControlMode.Current, ControlMode.Torque, ControlMode.Position, ControlMode.Velocity })
            {
                var link = new Motor();
                MotionTestResult result = TimedMotion.Run(link, 1, new MotionTest
                {
                    Mode = mode, RelativePosition = true, Target = .2, CurrentLimit = .5, Seconds = .1
                }, CancellationToken.None, text => {}, text => {});
                if (!result.Message.Contains("完成") || result.ZeroUnconfirmed || !link.ZeroReceived || link.ControlFrames.Count < 2)
                    throw new InvalidOperationException("timed mode failed: " + mode + " / " + result.Message);
                byte[] first = link.ControlFrames[0].Data;
                int expected = mode == ControlMode.Current ? 0x61 : mode == ControlMode.Torque ? 0x65
                    : mode == ControlMode.Velocity ? 0x41 : 0x20;
                if (mode == ControlMode.Position ? first[0] >> 5 != 1 : first[0] != expected)
                    throw new InvalidOperationException("mode command mismatch");
            }
            using (var cancel = new CancellationTokenSource())
            {
                var link = new Motor { StopToken = cancel };
                MotionTestResult result = TimedMotion.Run(link, 1, Settings(), cancel.Token, text => {}, text => {});
                if (!result.Message.Contains("停止") || !link.ZeroReceived) throw new InvalidOperationException("cancel must send zero");
            }
            SettingsStore.Current.MaxTravel=10;
            var blocked = new Motor();
            MotionTestResult refused = TimedMotion.Run(blocked, 1, new MotionTest
            {
                Mode = ControlMode.Position, RelativePosition = false, Target = 5, CurrentLimit = .5, Seconds = 30
            }, CancellationToken.None, text => {}, text => {});
            if (!refused.Message.Contains("零电流") || !blocked.ZeroReceived || blocked.ControlFrames.Count != 0)
                throw new InvalidOperationException("rejected position move must release torque: " + refused.Message);
            SettingsStore.Current.MaxTravel=0;
            var failed = new Motor { FailControl = true };
            MotionTestResult failure = TimedMotion.Run(failed, 1, Settings(), CancellationToken.None, text => {}, text => {});
            if (!failure.Message.Contains("中止") || !failed.ZeroReceived) throw new InvalidOperationException("failed motion must send zero");
            var zeroFailed = new Motor { FailZero = true };
            failure = TimedMotion.Run(zeroFailed, 1, Settings(), CancellationToken.None, text => {}, text => {});
            if (!failure.ZeroUnconfirmed || !failure.Message.Contains("未确认")) throw new InvalidOperationException("failed zero must remain visible");
            var jumped = new Motor { JumpDuringPosition = true };
            var position = Settings();
            position.Mode = ControlMode.Position;
            failure = TimedMotion.Run(jumped, 1, position, CancellationToken.None, text => {}, text => {});
            if (!failure.Message.Contains("累计角度跳变") || !jumped.ZeroReceived || jumped.ControlFrames.Count != 1)
                throw new InvalidOperationException("basic position control must abort and release after an angle jump");
            Console.WriteLine("PASS: four timed motion modes, cancellation, command failure and zero-ack failure");
        }

        private static MotionTest Settings()
        {
            return new MotionTest { Mode = ControlMode.Current, Target = .2, CurrentLimit = .5, Seconds = .5 };
        }

        private sealed class Motor : ICanLink
        {
            public readonly List<CanFrame> ControlFrames = new List<CanFrame>();
            public bool ZeroReceived, FailControl, FailZero;
            public bool JumpDuringPosition;
            public CancellationTokenSource StopToken;

            public CanFrame Query(CanFrame request, Func<CanFrame, bool> matches, Action<string> trace, int timeout)
            {
                byte[] data = request.Data;
                CanFrame response;
                if (data[0] == 0xe0)
                {
                    float angle = JumpDuringPosition ? (ControlFrames.Count == 0 ? 2579f : 0f) : 30f;
                    byte[] bytes = BitConverter.GetBytes(data[1] == 1 ? angle : 0f);
                    if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
                    response = new CanFrame(1, new[] { (byte)0xa0, data[1] }.Concat(bytes).ToArray());
                }
                else
                {
                    bool zero = data.SequenceEqual(new byte[] { 0x61, 0, 0 });
                    if (zero)
                    {
                        ZeroReceived = true;
                        if (FailZero) throw new TimeoutException("zero reply lost");
                    }
                    else
                    {
                        ControlFrames.Add(request);
                        if (StopToken != null) StopToken.Cancel();
                        if (FailControl) throw new TimeoutException("control reply lost");
                    }
                    response = new CanFrame(1, 0x20, 0x7f, 0xff, 0x80, 0, 0, 100, 110);
                }
                if (!matches(response)) throw new InvalidOperationException("reply mismatch");
                return response;
            }
        }
    }
}
