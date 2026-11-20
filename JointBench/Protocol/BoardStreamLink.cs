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
                Handshake = Handshake.None, ReadTimeout = 10, WriteTimeout = 100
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
}
