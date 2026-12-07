using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class FlangeDecoder
    {
        readonly List<byte> buffer = new List<byte>();
        double? last;
        double position;
        internal int BadFrames { get; private set; }

        static ushort Crc(byte[] bytes, int start, int count)
        {
            ushort crc = 0;
            for (int i = start; i < start + count; i++)
            {
                crc ^= (ushort)(bytes[i] << 8);
                for (int bit = 0; bit < 8; bit++)
                    crc = (ushort)((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021));
            }
            return crc;
        }

        internal static byte[] Packet(params byte[] payload)
        {
            ushort crc = Crc(payload, 0, payload.Length);
            var result = new List<byte> { 2, checked((byte)payload.Length) };
            result.AddRange(payload);
            result.AddRange(new byte[] { (byte)(crc >> 8), (byte)crc, 3 });
            return result.ToArray();
        }

        internal void Feed(byte[] bytes, int count, Action<int, double> accept)
        {
            for (int i = 0; i < count; i++) buffer.Add(bytes[i]);
            int start=0;
            while (buffer.Count-start >= 10)
            {
                if (buffer[start+0] != 2 || buffer[start+1] != 5 || buffer[start+2] != 22) { start++; continue; }
                var p = buffer.GetRange(start, 10).ToArray();
                if (p[9] != 3 || Crc(p, 2, 5) != (p[7] << 8 | p[8]))
                {
                    BadFrames++;
                    start++;
                    continue;
                }
                start+=10;
                int raw = p[3] << 24 | p[4] << 16 | p[5] << 8 | p[6];
                double angle = raw / 100000.0;
                double delta = angle - last.GetValueOrDefault(angle);
                if (delta > 180) delta -= 360;
                if (delta < -180) delta += 360;
                position = last.HasValue ? position + delta : angle;
                last = angle;
                accept(raw, position);
            }
            if(start>0) buffer.RemoveRange(0,start);
        }
    }

    internal sealed class FlangeEncoder : IDisposable
    {
        readonly SerialPort port;
        readonly Thread reader;
        ICapture capture;
        internal readonly byte EncoderMode;
        internal string PortName {get{return port==null?"replay":port.PortName;}}
        readonly FlangeDecoder decoder=new FlangeDecoder();
        readonly ChannelReading channel=new ChannelReading();
        double zero;
        int gaps;
        internal void Attach(ICapture sink){lock(gate)capture=sink;}
        internal void Zero(){lock(gate){if(sequence==0)throw new IOException("尚未收到有效角度");zero=degrees;}}
        internal object View(){lock(gate){var reading=channel.View();return new {angleDeg=reading.value,reading.updateHz,reading.ageMs,connected=!closing&&failure==null,port=PortName,mode=EncoderMode,
            reading,relativeDeg=sequence==0?(double?)null:degrees-zero,badFrames=decoder.BadFrames,gaps,lastError=failure};}}
        readonly object gate = new object();
        volatile bool closing;
        string failure;
        long stamp, sequence;
        double degrees;

        internal FlangeEncoder(byte mode){EncoderMode=mode;}
        internal void Receive(byte[] bytes,int count,long received){
            decoder.Feed(bytes,count,(raw,angle)=>{
                lock(gate){
                    if(sequence>0&&received-stamp>Stopwatch.Frequency)gaps++;
                    degrees=angle;stamp=received;sequence++;channel.Add(received,sequence,angle,0);
                    if(capture!=null)capture.Event("flange",new {sequence,raw,angle,received,badFrames=decoder.BadFrames});
                }
            });
        }
        public FlangeEncoder(string name, byte mode, ICapture capture)
        {
            EncoderMode=mode; this.capture = capture;
            port = new SerialPort(name, 115200) { ReadTimeout = 100, WriteTimeout = 300, DtrEnable = true, RtsEnable = true };
            reader = new Thread(Read) { IsBackground = true, Name = "MWB-Flange" };
            try { port.Open(); port.DiscardInBuffer(); Mode(mode); reader.Start(); }
            catch { port.Dispose(); throw; }
        }

        void Mode(byte mode)
        {
            var bytes = FlangeDecoder.Packet(11, mode);
            port.Write(bytes, 0, bytes.Length);
        }

        void Read()
        {

            var bytes = new byte[512];
            while (!closing)
            {
                try
                {
                    int count = port.Read(bytes, 0, bytes.Length);
                    long received = Stopwatch.GetTimestamp();
                    Receive(bytes,count,received);
                }
                catch (TimeoutException) { }
                catch (Exception ex) { lock (gate) failure = ex.Message; return; }
            }
        }

        public bool TryRead(out double angle,out double ageMs){long t;return TryRead(out angle,out ageMs,out t);}
        public bool TryRead(out double angle, out double ageMs,out long received)
        {
            lock (gate)
            {
                received=stamp;if(closing)throw new IOException("辅助编码器已断开");if (failure != null) throw new IOException("法兰编码器断流 · " + failure);
                angle = degrees;
                ageMs = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
                return sequence != 0;
            }
        }

        public void Dispose()
        {
            closing = true;if(port==null)return;
            try { reader.Join(500); Mode(0); }
            finally { port.Dispose(); }
        }
    }
}
