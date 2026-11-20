using System;
using System.IO;

namespace MotorWorkbench
{
    internal sealed partial class VirtualBoard
    {
        readonly int livePeriod;
        BoardV2Params liveParams, flashParams;
        public int? InjectedCurrentMilliA { get; set; }
        public int? InjectedSpeedMilliRpm { get; set; }
        H723Mode liveMode;
        double liveAngle, liveIntegral;
        int positionTarget, positionSpeed, liveCurrent;
        int mixedVelocity, effortMilliNm;
        double mixedKp, mixedKd;
        double previousTorque, filteredSlope, pidCorrection;
        ulong? pidSampleAt;
        uint brakeTarget;
        ushort directMv;
        ushort? lastStreamSeq;
        bool k2Stopped;

        void ResetLive()
        {
            liveParams = flashParams == null ? new BoardV2Params() : flashParams.Clone();
            lastStreamSeq = null; k2Stopped = false;
            plantTorque = plantSpeed = liveAngle = liveIntegral = 0;
            ResetLivePid();
            brakeTarget = 0;
        }

        public void PressK2()
        {
            if (Stage != BoardStage.LiveTrack && Stage != BoardStage.DebugOpen) return;
            k2Stopped = true;
            ZeroOutputs();
            Enter(BoardStage.Complete);
            Publish(false);
        }

        bool LiveDispatch(BoardFrame f)
        {
            var p = f.Payload;
            switch (f.Message)
            {
                case BoardMessage.GetCaps:
                    if (p.Length != 1 || p[0] != 1) return false;
                    Send(new BoardCaps { BootId=BootId, RunId=RunId, Stage=Stage, Fault=Fault,
                        HasControlSequence=lastControl!=null, LastControlSequence=lastControl==null ? (ushort)0 : lastControl.Sequence,
                        ModeMask=63,PeriodMs=(ushort)livePeriod }.Encode(f.Sequence));
                    break;
                case BoardMessage.GetFeatures:
                    if (p.Length != 0 && !(p.Length == 1 && p[0] == 1)) return true;
                    Send(new BoardFrame(f.Sequence, BoardMessage.Features, BoardProtocol.Payload(w => {
                        w.Write(BootId); w.Write(4u | 16u | 32u); w.Write((byte)1); w.Write((byte)3);
                        w.Write((byte)2); w.Write((byte)3); w.Write((byte)0);
                        if (p.Length == 1) { w.Write((ushort)63); w.Write((ushort)livePeriod); }
                    })));
                    break;
                case BoardMessage.GetParams:
                    var bytes = liveParams.Encode(0, BootId, false).Payload;
                    bytes[4] = (byte)((flashParams == null ? 0 : 1) | (k2Stopped ? 2 : 0));
                    Send(new BoardFrame(f.Sequence, BoardMessage.Params, bytes));
                    break;
                case BoardMessage.SetParams:
                    var next = BoardV2Params.Decode(new BoardFrame(f.Sequence, BoardMessage.Params, p));
                    if (next.BootId != BootId) Send(Reply(f, BoardStatus.WrongBoot));
                    else if (Stage == BoardStage.LiveTrack || ((next.Flags & 1) != 0 && Stage == BoardStage.DebugOpen)) Send(Reply(f, BoardStatus.WrongState));
                    else
                    {
                        liveParams = next;
                        if ((next.Flags & 1) != 0) flashParams = next.Clone();
                        Send(Reply(f, BoardStatus.Ok));
                    }
                    break;
                case BoardMessage.ZeroTorque:
                    if (p.Length != 4 || BitConverter.ToUInt32(p,0) != BootId) Send(Reply(f, BoardStatus.WrongBoot));
                    else { liveParams.DynZeroMilliNm += measuredTorque; Send(Reply(f, BoardStatus.Ok)); }
                    break;
                case BoardMessage.GetAngle:
                    Send(new BoardAngle { BootId = BootId, TickMs = (uint)now, AgeMs = MotorFeedbackEnabled ? (ushort)0 : ushort.MaxValue,
                        AngleMilliDegrees = (int)Math.Round(liveAngle) }.Encode(f.Sequence));
                    break;
                case BoardMessage.GetPhaseRange:
                    Send(new BoardFrame(f.Sequence, BoardMessage.PhaseRange, BoardProtocol.Payload(w => {
                        w.Write(BootId); w.Write((uint)now); w.Write(Stage == BoardStage.Idle ? (ushort)0 : ushort.MaxValue);
                        w.Write(-30000); w.Write(30000);
                    })));
                    break;
                case BoardMessage.RuntimeControl:
                    var control = BoardControl.Decode(f);
                    if (control.Action != BoardAction.ClearFault) return false;
                    if (control.BootId != BootId) Send(Reply(f, BoardStatus.WrongBoot));
                    else { Fault = BoardFault.None; StopLive(); Send(Reply(f, BoardStatus.Ok)); }
                    break;
                case BoardMessage.LiveCommand:
                    if (p.Length != 24 || BitConverter.ToUInt32(p, 0) != BootId) break;
                    var mode = (BoardLiveMode)p[8];
                    if (mode == BoardLiveMode.Idle || mode == BoardLiveMode.Unload)
                    {
                        if (Fault == BoardFault.None) StopLive();
                        break;
                    }
                    if (k2Stopped || Fault != BoardFault.None) break;
                    RunId = BitConverter.ToUInt32(p, 4);
                    SpeedCommandMilliRpm = BitConverter.ToInt32(p, 9);
                    CurrentLimitMilliA = BitConverter.ToUInt32(p, 13);
                    directMv = Math.Min(LimitMv, BitConverter.ToUInt16(p, 21));
                    liveMode = H723Mode.Speed;
                    brakeTarget = BitConverter.ToUInt32(p, 17);
                    lastHeartbeat = now;
                    Enter(mode == BoardLiveMode.Debug ? BoardStage.DebugOpen : BoardStage.LiveTrack);
                    break;
                case BoardMessage.StreamSetpoint:
                    var status = Stream(f);
                if (status != BoardStatus.Ok)
                {
                    if (Stage == BoardStage.LiveTrack && (status == BoardStatus.InvalidPayload || status == BoardStatus.UnsafePlan))
                        PressK2();
                    Send(Reply(f, status));
                }
                    break;
                default: return false;
            }
            return true;
        }

        void StopLive()
        {
            ZeroOutputs(); k2Stopped = false; RunId = brakeTarget = 0; lastStreamSeq = null;
            Enter(BoardStage.Idle);
            Publish(false);
        }

        BoardStatus Stream(BoardFrame frame)
        {
            byte[] p = frame.Payload;
            if (p.Length != 37) return BoardStatus.InvalidPayload;
            if (BitConverter.ToUInt32(p, 0) != BootId) return BoardStatus.WrongBoot;
            uint run = BitConverter.ToUInt32(p,4);
            if (run == 0 || (Stage == BoardStage.LiveTrack && RunId != run)) return BoardStatus.WrongReference;
            if (k2Stopped || (Stage != BoardStage.Idle && Stage != BoardStage.LiveTrack)) return BoardStatus.WrongState;
            if (lastStreamSeq.HasValue && !BoardProtocol.IsNewer(frame.Sequence, lastStreamSeq.Value)) return BoardStatus.SequenceRejected;
            var mode = (H723Mode)p[8];
            int angle = BitConverter.ToInt32(p,9), speed = BitConverter.ToInt32(p,13), current = BitConverter.ToInt32(p,17);
            int torque = BitConverter.ToInt32(p,21);
            uint kp = BitConverter.ToUInt32(p,25), kd = BitConverter.ToUInt32(p,29), brake = BitConverter.ToUInt32(p,33);
            if ((byte)mode > 5) return BoardStatus.InvalidPayload;
            if ((mode == H723Mode.Speed || mode == H723Mode.Position) && (current < 0 || current > liveParams.MotorLimitMilliA ||
                (speed != 0 && current < 100))) return BoardStatus.UnsafePlan;
            if (mode == H723Mode.Position && (speed < 100 || speed > 3276700 || current < 100 || current > 409500)) return BoardStatus.UnsafePlan;
            // The virtual drive reports +/-12.5 rad, +/-18 rad/s and +/-30 Nm.
            if (mode == H723Mode.Mit && (Math.Abs((double)angle) > 12500 * 180 / Math.PI ||
                Math.Abs((double)speed) > 18000 * 30 / Math.PI || Math.Abs((long)torque) > 30000 ||
                kp > 500000 || kd > 5000)) return BoardStatus.UnsafePlan;
            if ((mode == H723Mode.Current || mode == H723Mode.Torque) &&
                (brake != 0 || (mode == H723Mode.Current && Math.Abs((long)current) > liveParams.MotorLimitMilliA) ||
                 Math.Round((mode == H723Mode.Current ? current : torque)/10.0, MidpointRounding.AwayFromZero) < short.MinValue ||
                 Math.Round((mode == H723Mode.Current ? current : torque)/10.0, MidpointRounding.AwayFromZero) > short.MaxValue))
                return BoardStatus.UnsafePlan;
            if (mode != liveMode || brake == 0) ZeroOutputs();
            RunId = run; lastStreamSeq = frame.Sequence; lastHeartbeat = now; liveMode = mode;
            brakeTarget = mode == H723Mode.Rest ? 0 : brake;
            positionTarget = angle;
            positionSpeed = speed;
            mixedVelocity = speed; effortMilliNm = torque;
            mixedKp = kp / 1000.0; mixedKd = kd / 1000.0;
            CurrentLimitMilliA = (uint)Math.Abs((long)current);
            liveCurrent = mode == H723Mode.Current ? current : mode == H723Mode.Torque || mode == H723Mode.Mit ? torque : 0;
            SpeedCommandMilliRpm = mode == H723Mode.Speed ? speed : 0;
            if (mode == H723Mode.Rest) ZeroOutputs();
            if (Stage != BoardStage.LiveTrack) Enter(BoardStage.LiveTrack);
            return BoardStatus.Ok;
        }

        ushort LimitMv { get { return liveParams.DacLimitMilliV == 0 ? liveParams.DacRangeMilliV : liveParams.DacLimitMilliV; } }

        void ResetLivePid()
        {
            pidSampleAt=null;
            liveIntegral=filteredSlope=pidCorrection=previousTorque=0;
        }

        double Feedforward(uint torque)
        {
            var points = liveParams.Feedforward;
            if (points.Length == 0) return liveParams.DacBiasMilliV;
            FeedforwardPoint a = new FeedforwardPoint(0,liveParams.DacBiasMilliV), b = points[0];
            for (int i=1; torque > b.TorqueMilliNm && i<points.Length; i++) { a=b; b=points[i]; }
            if (b.TorqueMilliNm == a.TorqueMilliNm) return b.MilliV;
            return a.MilliV + (torque-(double)a.TorqueMilliNm)*(b.MilliV-a.MilliV)/(b.TorqueMilliNm-a.TorqueMilliNm);
        }

        void LiveCycle()
        {
            bool driving = Stage == BoardStage.LiveTrack || Stage == BoardStage.DebugOpen;
            double dt = livePeriod * .001;
            if (driving && now - lastHeartbeat >= 600) { Latch(BoardFault.HeartbeatLost); return; }
            if (driving && Stage == BoardStage.LiveTrack)
            {
                if (liveMode == H723Mode.Position)
                    SpeedCommandMilliRpm = (int)Math.Max(-positionSpeed, Math.Min(positionSpeed,(positionTarget-liveAngle)*12));
                double ff=Feedforward(brakeTarget);
                if (brakeTarget==0) ResetLivePid();
                else if (torqueSeen && pidSampleAt!=torqueAt)
                {
                    double measured=Math.Abs((double)measuredTorque)/1000;
                    double interval=pidSampleAt.HasValue ? Math.Max(.005,Math.Min(.25,(torqueAt-pidSampleAt.Value)*.001)) : .025;
                    double slope=pidSampleAt.HasValue ? (measured-previousTorque)/interval : 0;
                    filteredSlope+=.3*(slope-filteredSlope);
                    double error=brakeTarget*.001-measured;
                    double proportional=(error*liveParams.KpX100-filteredSlope*liveParams.KdX100)*.01;
                    double next=Math.Max(-LimitMv,Math.Min(LimitMv,liveIntegral+error*interval*liveParams.KiX100*.01));
                    double raw=ff+proportional+next;
                    if ((raw>=0 && raw<=LimitMv) || (raw>LimitMv && error<0) || (raw<0 && error>0)) liveIntegral=next;
                    pidCorrection=proportional+liveIntegral; previousTorque=measured; pidSampleAt=torqueAt;
                }
                double target=brakeTarget==0?0:Math.Max(0,Math.Min(LimitMv,ff+pidCorrection));
                double slew=liveParams.DacSlewMilliVPerS*dt;
                directMv=(ushort)Math.Round(slew==0?target:Math.Max(directMv-slew,Math.Min(directMv+slew,target)));
            }
            if (Stage==BoardStage.LiveTrack && (liveMode==H723Mode.Mit || liveMode==H723Mode.Current || liveMode==H723Mode.Torque))
            {
                // Virtual motor constants: 1 Nm/A, inertia 0.03 kg m², viscous friction 0.025 Nm s/rad.
                double omega=plantSpeed*Math.PI/30000;
                double torque=liveMode==H723Mode.Current?liveCurrent*.001:effortMilliNm*.001;
                if(liveMode==H723Mode.Mit)
                    torque+=mixedKp*(positionTarget-liveAngle)*Math.PI/180000+mixedKd*(mixedVelocity*Math.PI/30000-omega);
                torque=Math.Max(-30,Math.Min(30,torque));
                liveCurrent=(int)Math.Round(torque*1000);
                double accel=(torque-plantTorque*.001-.025*omega)/.03;
                plantSpeed+=(accel*dt)*30000/Math.PI;
            }
            else plantSpeed += (SpeedCommandMilliRpm - plantSpeed)*Math.Min(1,dt*32);
            liveAngle += plantSpeed * 6 * dt;
            plantTorque += (Math.Sign(plantSpeed)*directMv*5.5 - plantTorque)*Math.Min(1,dt*18);
            if (MotorFeedbackEnabled) { motorAt=now; motorSeen=true; measuredSpeed=InjectedSpeedMilliRpm ?? (int)Math.Round(plantSpeed); }
            if (TorqueFeedbackEnabled && (!torqueSeen || now-torqueAt >= liveParams.DynPollMs))
            {
                torqueSeen=true; torqueAt=now;
                measuredTorque=InjectedTorqueMilliNm ?? ((int)Math.Round(plantTorque)-liveParams.DynZeroMilliNm);
            }
            if (!driving) return;
            var mask = liveParams.ProtectMask;
            bool badPower=!PowerOk || liveParams.BusMinMilliV>48000 ||
                (liveParams.BusMaxMilliV!=0 && liveParams.BusMaxMilliV<48000) ||
                (liveParams.BusMaxMilliA!=0 && Math.Abs((long)(InjectedCurrentMilliA??liveCurrent))/2>liveParams.BusMaxMilliA);
            bool badTemp=(liveParams.NtcTripCentiC>0 && (Overtemperature?9500:2500)>=liveParams.NtcTripCentiC) ||
                         (liveParams.MotorTripCentiC>0 && 2500>=liveParams.MotorTripCentiC);
            if ((mask & BoardProtectionMask.BusPower) != 0 && badPower) Latch(BoardFault.Power);
            else if ((mask & BoardProtectionMask.Overtemp) != 0 && badTemp) Latch(BoardFault.Overtemperature);
            else if ((mask & BoardProtectionMask.DacMismatch) != 0 && Stage==BoardStage.LiveTrack &&
                DacMismatch && Math.Abs(5000-directMv)>liveParams.DacMismatchMilliV) Latch(BoardFault.DacMismatch);
            else if ((mask & BoardProtectionMask.MotorStale) != 0 && (SpeedCommandMilliRpm!=0 || liveMode!=H723Mode.Rest) &&
                Age(motorSeen,motorAt)>(liveParams.MotorMaxAgeMs==0?200:liveParams.MotorMaxAgeMs)) Latch(BoardFault.MotorStale);
            else if ((mask & BoardProtectionMask.TorqueStale) != 0 && Stage==BoardStage.LiveTrack &&
                Age(torqueSeen,torqueAt)>(liveParams.TorqueMaxAgeMs==0?300:liveParams.TorqueMaxAgeMs)) Latch(BoardFault.TorqueStale);
            else if ((mask & BoardProtectionMask.Overload) != 0 && liveParams.TripMilliNm>0 &&
                Math.Abs((long)measuredTorque)>=liveParams.TripMilliNm) Latch(BoardFault.Overload);
        }
    }
}
