using System;
using System.Collections.Generic;
using System.Diagnostics;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    // Publish a complete command atomically, so a heartbeat cannot mix two modes.
    internal sealed class ManualDrive
    {
        internal double Speed, Current=1;
        internal ushort Voltage;
        internal string Message;
        string mode;
        bool hold;
        double angle;
        long beat;

        static double DebugRange(double value, double min, double max, string field)
        {
            if (!(value >= min && value <= max))
                throw new ArgumentException(string.Format("手动调试 · {0} 输入 {1}，范围 {2} 至 {3}，请修改调试参数。",field,value,min,max));
            return value;
        }


        internal ManualDrive Renew()
        {
            var copy=(ManualDrive)MemberwiseClone();
            copy.beat=Stopwatch.GetTimestamp();
            return copy;
        }

        internal ManualDrive Update(Dictionary<string,object> req,H723Connection board)
        {
            string mode = Request.Str(req, "mode", "speed").Trim().ToLowerInvariant();
            if (mode != "speed" && mode != "current" && mode != "position") throw new ArgumentException("未知调试模式 · " + mode);
            bool holdMode = Request.Bool(req, "holdMode", false);
            bool isHeartbeat = Request.Bool(req, "heartbeat", false);
            double deltaDeg = Request.Dbl(req, "positionDeltaDeg", 0);
            double? posTarget = null;
            if (mode == "position" && !isHeartbeat)
            {
                var currentBoard = board;
                if (currentBoard == null) throw new InvalidOperationException("请先连接 H723 串口或虚拟板卡。");
                var latest = currentBoard.Latest;
                double baseDeg = (latest.HasValue && latest.Value.AngleAgeMs <= 250)
                    ? latest.Value.AngleMilliDegrees / 1000.0
                    : currentBoard.ReadAngleMilliDegrees() / 1000.0;
                posTarget = DebugRange(baseDeg + deltaDeg,int.MinValue/1000d,int.MaxValue/1000d,"绝对位置 °");
            }
            double requestedSpeed = DebugRange(Request.Dbl(req,"speedRpm",0),DriveEncoding.MinRpm,DriveEncoding.MaxRpm,"转速 rpm");
            if (mode=="position") requestedSpeed=DebugRange(Math.Abs(requestedSpeed),.1,DriveEncoding.PositionRpm,"位置速度上限 rpm");
            double requestedCurrent = Request.Dbl(req,"currentA",1);
            requestedCurrent = mode == "current" ? DebugRange(requestedCurrent,-327.684,327.674,"ENCOS 直接电流 A") :
                DebugRange(requestedCurrent,DriveEncoding.LimitStepA,mode == "position" ? DriveEncoding.PositionLimitA : DriveEncoding.SpeedLimitA,"限流 A");
            double requestedVoltage = DebugRange(Request.Dbl(req,"dacV",0),0,ushort.MaxValue/1000d,"OUT1 V");

            if (isHeartbeat && mode!=this.mode) throw new InvalidOperationException("点动模式已变化，请重新操作");
            var next=new ManualDrive {
                mode=mode,hold=holdMode,beat=Stopwatch.GetTimestamp(),Speed=requestedSpeed,
                Current=requestedCurrent,Voltage=(ushort)Math.Round(requestedVoltage*1000),angle=posTarget??angle
            };
            string action=mode=="position" ? "位置微调 Δ"+deltaDeg+"° · 速度上限 "+next.Speed+" rpm" :
                mode=="current" ? "恒流" : next.Speed+" rpm";
            next.Message=(holdMode?"长按点动 · ":"调试 · ")+action+" · "+next.Current+" A · OUT1 "+next.Voltage/1000.0+" V";
            return next;
        }

        internal static string Run(BoardActivityCoordinator.Lease lease, Func<ManualDrive> latest)
        {
            var limits=lease.Board.ReadParams();
            uint owner=lease.BeginRun();
            bool? debugProtocol=null;
            while (!lease.Token.IsCancellationRequested)
            {
                var cmd=latest();
                if (cmd.hold && Stopwatch.GetTimestamp()-cmd.beat>Stopwatch.Frequency*.45)
                    return "点动松开已自动停止";
                DebugRange(Math.Abs(cmd.Current),0,limits.MotorLimitMilliA/1000.0,"板卡读回相电流幅值 A");
                DebugRange(cmd.Voltage/1000.0,0,LimitReview.VoltageLimit(limits)/1000.0,"板卡读回 OUT1 V");
                bool debug=cmd.mode=="speed";
                bool entering=debugProtocol!=debug;
                if (entering && debugProtocol.HasValue)
                {
                    lease.Board.IdleBetweenProtocols(owner);
                    lease.Token.ThrowIfCancellationRequested();
                    debugProtocol=null;
                    continue; // Re-read the latest intent and hold expiry after the round trip.
                }
                if (debug) lease.Board.SendDebug(owner,cmd.Speed,cmd.Current,cmd.Voltage);
                else lease.Board.Send(owner,new H723Setpoint {
                    Mode=cmd.mode=="current"?H723Mode.Current:H723Mode.Position,
                    AngleDegrees=cmd.mode=="position"?cmd.angle:0,
                    SpeedLimitRpm=cmd.mode=="position"?cmd.Speed:0,
                    CurrentA=cmd.Current,BrakeDirect=true,BrakeDirectMv=cmd.Voltage
                });
                if (entering) lease.Board.ConfirmManualMode(owner,debug);
                debugProtocol=debug;
                lease.Token.WaitHandle.WaitOne(25);
            }
            return "手动调试已停止";
        }
    }
}
