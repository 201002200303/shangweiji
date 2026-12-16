using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Threading;

namespace MotorWorkbench
{
    internal interface IBoardStreamLink : IDisposable
    {
        // One reader, one writer. Read returns zero on a bounded timeout and throws on disconnect.
        int Read(byte[] bytes);
        void Write(byte[] bytes);
    }

    internal sealed class BoardSerialLink : IBoardStreamLink
    {
        private readonly SerialPort port;

        public BoardSerialLink(string name, int baudRate = 921600)
        {
            port = new SerialPort(name, baudRate, Parity.None, 8, StopBits.One) {
                Handshake = Handshake.None, ReadBufferSize = 65536, ReadTimeout = 10, WriteTimeout = 100
            };
            try { port.Open(); }
            catch { port.Dispose(); throw; }
        }

        public int Read(byte[] bytes)
        {
            try { return port.Read(bytes, 0, bytes.Length); }
            catch (TimeoutException) { return 0; }
        }
        public void Write(byte[] bytes) { port.Write(bytes, 0, bytes.Length); }
        public void Dispose() { port.Dispose(); }
    }

    internal sealed class VirtualBoardStreamLink : IBoardStreamLink
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly VirtualBoard board;
        private readonly Queue<byte> inbound = new Queue<byte>();
        private readonly object gate = new object();
        private long advanced;
        private bool disposed;
        internal readonly bool ManualClock;
        internal event Action<byte[]> ManualFrame;
        public bool DropNextReply { get; set; }

        public VirtualBoardStreamLink(VirtualBoard board, bool manualClock = false)
        {
            this.board = board;
            ManualClock = manualClock;
            board.Transmitted += OnFrame;
        }

        private void OnFrame(byte[] bytes)
        {
            if (ManualClock) { if (ManualFrame != null) ManualFrame(bytes); return; }
            if (DropNextReply && (bytes[5] == (byte)BoardMessage.Ack || bytes[5] == (byte)BoardMessage.Nack))
            {
                DropNextReply = false;
                return;
            }
            foreach (byte b in bytes) inbound.Enqueue(b);
        }

        private void Advance()
        {
            if (ManualClock) return;
            long now = clock.ElapsedMilliseconds;
            board.Advance(checked((uint)(now - advanced)));
            advanced = now;
        }

        public void Change(Action<VirtualBoard> change)
        {
            lock (gate) { Advance(); change(board); }
        }

        private void CheckConnection()
        {
            if (disposed || !board.Connected) throw new IOException("虚拟板卡串口已断开。");
        }

        public int Read(byte[] bytes)
        {
            lock (gate)
            {
                Advance();
                CheckConnection();
                int count = Math.Min(inbound.Count, bytes.Length);
                for (int i = 0; i < count; i++) bytes[i] = inbound.Dequeue();
                if (count > 0) return count;
            }
            Thread.Sleep(5);
            return 0;
        }

        public void Write(byte[] bytes)
        {
            lock (gate) { Advance(); CheckConnection(); board.Receive(bytes); }
        }

        public void Dispose()
        {
            lock (gate) { disposed = true; board.Transmitted -= OnFrame; }
        }
    }
}
