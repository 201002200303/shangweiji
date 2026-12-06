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
                H723Connection currentBoard;
                currentBoard = board;
                if (currentBoard == null) throw new InvalidOperationException("请先连接 H723 串口或虚拟板卡。");
                var latest = currentBoard.Latest;
                double baseDeg = (latest.HasValue && latest.Value.AngleAgeMs <= 250)
                    ? latest.Value.AngleMilliDegrees / 1000.0
                    : currentBoard.ReadAngleMilliDegrees() / 1000.0;
                posTarget = baseDeg + DebugRange(deltaDeg,-3600,3600,"位置增量 °");
            }
            double requestedSpeed = DebugRange(Request.Dbl(req,"speedRpm",0),-500,500,"转速 rpm");
            double requestedCurrent = Request.Dbl(req,"currentA",1);
            if (Math.Abs(requestedCurrent)>100 && !Request.Bool(req,"allowAboveLegacyLimit",false))
                throw new ArgumentException("手动调试请求 "+requestedCurrent+" A。旧版会截到 100 A。请在设备与安全页核对后明确允许超过旧值，或修改请求。");
            requestedCurrent = mode == "current" ? DebugRange(requestedCurrent,-327.684,327.674,"ENCOS 直接电流 A") :
                DebugRange(requestedCurrent,mode == "position" ? .2 : .1,mode == "position" ? 409.5 : 6553.5,"限流 A");
            double requestedVoltage = DebugRange(Request.Dbl(req,"dacV",0),0,10,"OUT1 V");

            if (isHeartbeat && mode!=this.mode) throw new InvalidOperationException("点动模式已变化，请重新操作");
            var next=new ManualDrive {
                mode=mode,hold=holdMode,beat=Stopwatch.GetTimestamp(),Speed=requestedSpeed,
                Current=requestedCurrent,Voltage=(ushort)Math.Round(requestedVoltage*1000),angle=posTarget??angle
            };
            string action=mode=="position" ? "位置微调 Δ"+deltaDeg+"° · 速度上限 "+Math.Max(1,Math.Abs(next.Speed))+" rpm" :
                mode=="current" ? "恒流" : next.Speed+" rpm";
            next.Message=(holdMode?"长按点动 · ":"调试 · ")+action+" · "+next.Current+" A · OUT1 "+next.Voltage/1000.0+" V";
            return next;
        }

        internal static string Run(BoardActivityCoordinator.Lease lease, Func<ManualDrive> latest)
        {
            var limits=lease.Board.ReadParams();
            uint owner=lease.BeginRun();
            while (!lease.Token.IsCancellationRequested)
            {
                var cmd=latest();
                if (cmd.hold && Stopwatch.GetTimestamp()-cmd.beat>Stopwatch.Frequency*.45)
                    return "点动松开已自动停止";
                DebugRange(Math.Abs(cmd.Current),0,limits.MotorLimitMilliA/1000.0,"板卡读回相电流幅值 A");
                DebugRange(cmd.Voltage/1000.0,0,LimitReview.VoltageLimit(limits)/1000.0,"板卡读回 OUT1 V");
                if (cmd.mode=="speed") lease.Board.SendDebug(owner,cmd.Speed,cmd.Current,cmd.Voltage);
                else lease.Board.Send(owner,new H723Setpoint {
                    Mode=cmd.mode=="current"?H723Mode.Current:H723Mode.Position,
                    AngleDegrees=cmd.mode=="position"?cmd.angle:0,
                    SpeedLimitRpm=cmd.mode=="position"?Math.Max(1,Math.Abs(cmd.Speed)):0,
                    CurrentA=cmd.Current,BrakeDirect=true,BrakeDirectMv=cmd.Voltage
                });
                lease.Token.WaitHandle.WaitOne(25);
            }
            return "手动调试已停止";
        }
    }
}
