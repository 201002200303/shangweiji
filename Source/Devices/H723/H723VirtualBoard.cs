using System;
using System.IO;

namespace MotorWorkbench
{
    internal sealed partial class VirtualBoard
    {
        internal const double BrakeMilliNmPerMilliV = 5.5;
        internal const double ThermalFastForward = 100;
        internal const double DefaultThermalKtNmPerA = 2.5;
        const double ThermalRotaryIdleA = .5;
        internal bool VirtualTorsionFixture;
        double thermalTimeScale, thermalKt, thermalAmbientC = 25, thermalCoilC = 25, thermalMosC = 25;
        bool driveTelemetry;

        internal void UseThermalFixture(double ambientC, double ktNmPerA, bool accelerate)
        {
            thermalMosC = thermalCoilC = thermalAmbientC = ambientC;
            thermalKt = ktNmPerA;
            thermalTimeScale = accelerate ? ThermalFastForward : 1;
        }

        // ENCOS reports half-degree steps with a 102.5 °C upper saturation.
        static short QuantizedTemperature(double c) { return (short)(50 * Math.Max(-50, Math.Min(205, Math.Round(c * 2)))); }
        short MotorTemperature { get { return QuantizedTemperature(thermalCoilC); } }
        short DriveTemperature { get { return QuantizedTemperature(thermalMosC); } }
        short NtcTemperature { get { return Overtemperature ? (short)9500 :
            (short)Math.Max(short.MinValue,Math.Min(short.MaxValue,Math.Round(100 * thermalAmbientC))); } }

        void UpdateThermalModel(double seconds)
        {
            if (thermalTimeScale == 0) return;
            double amps = (InjectedCurrentMilliA ?? liveCurrent) * .001;
            double time = seconds * thermalTimeScale, ampsSquared = amps * amps;
            thermalCoilC += (thermalAmbientC + 2.8 * ampsSquared - thermalCoilC) * (1 - Math.Exp(-time / 450));
            thermalMosC += (thermalAmbientC + 2.5 * ampsSquared - thermalMosC) * (1 - Math.Exp(-time / 300));
        }
        readonly int livePeriod;
        BoardV2Params liveParams, flashParams;
        public int? InjectedCurrentMilliA { get; set; }
        public int? InjectedSpeedMilliRpm { get; set; }
        H723Mode liveMode;
        double liveAngle, liveIntegral, positionLockOrigin;
        bool positionLocked;
        int positionTarget, positionSpeed, liveCurrent;
        int mixedVelocity, effortMilliNm;
        double mixedKp, mixedKd;
        double previousTorque, filteredSlope, pidCorrection;
        ulong? pidSampleAt;
        uint brakeTarget;
        ushort directMv, directTargetMv;
        double slewMv;
        bool brakeDirect;
        int stallTargetMnm, stallLimitMa;
        double stallIntegral, stallKt, stallCmdMa;
        bool stallKtReady;
        ulong? stallSampleAt;
        ushort? lastStreamSeq;
        bool k2Stopped;

        void ResetLive()
        {
            liveParams = flashParams == null ? new BoardV2Params() : flashParams.Clone();
            lastStreamSeq = null; k2Stopped = false;
            plantTorque = plantSpeed = liveAngle = liveIntegral = 0;
            ResetLivePid();
            brakeTarget = 0; brakeDirect = false; directTargetMv = 0; positionLocked = false; positionLockOrigin = 0;
            stallTargetMnm = stallLimitMa = 0; stallIntegral = stallKt = stallCmdMa = 0; stallKtReady = false; stallSampleAt = null;
            thermalTimeScale = 0;
            thermalMosC = thermalCoilC = thermalAmbientC = 25;
            driveTelemetry = false;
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
                    if (p.Length == 0) driveTelemetry = false;
                    if (p.Length != 1 || p[0] != 1) return false;
                    Send(new BoardCaps { BootId=BootId, RunId=RunId, Stage=Stage, Fault=Fault,
                        HasControlSequence=lastControl!=null, LastControlSequence=lastControl==null ? (ushort)0 : lastControl.Sequence,
                        ModeMask=127,PeriodMs=(ushort)livePeriod }.Encode(f.Sequence));
                    break;
                case BoardMessage.GetFeatures:
                    if (p.Length != 0 && !(p.Length == 1 && (p[0] == BoardFeatures.ExtendedRequest || p[0] == BoardFeatures.DriveTempRequest))) return true;
                    driveTelemetry = p.Length == 1 && p[0] == BoardFeatures.DriveTempRequest;
                    Send(new BoardFrame(f.Sequence, BoardMessage.Features, BoardProtocol.Payload(w => {
                        w.Write(BootId); w.Write(4u | 16u | 32u | BoardFeatures.DriveTempCapability); w.Write((byte)1); w.Write((byte)3);
                        w.Write((byte)2); w.Write((byte)4); w.Write((byte)3);
                        if (p.Length == 1) { w.Write((ushort)127); w.Write((ushort)livePeriod); }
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
                    directTargetMv = Math.Min(LimitMv, BitConverter.ToUInt16(p, 21));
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
            uint kp = BitConverter.ToUInt32(p,25), kd = BitConverter.ToUInt32(p,29), brakeRaw = BitConverter.ToUInt32(p,33);
            bool direct = (brakeRaw & H723Setpoint.BrakeDirectMvFlag) != 0;
            uint brake = direct ? 0u : brakeRaw;
            ushort dMv = direct ? (ushort)(brakeRaw & 0xFFFFu) : (ushort)0;
            if ((byte)mode > 6) return BoardStatus.InvalidPayload;
            if ((mode == H723Mode.Speed || mode == H723Mode.Position) && (current < 0 || current > liveParams.MotorLimitMilliA ||
                (speed != 0 && current < 100))) return BoardStatus.UnsafePlan;
            if (mode == H723Mode.Position && (speed < 100 || speed > 3276700 || current < 100 || current > 409500)) return BoardStatus.UnsafePlan;
            // The virtual drive reports +/-12.5 rad, +/-18 rad/s and +/-30 Nm.
            if (mode == H723Mode.Mit && (Math.Abs((double)angle) > 12500 * 180 / Math.PI ||
                Math.Abs((double)speed) > 18000 * 30 / Math.PI || Math.Abs((long)torque) > 30000 ||
                kp > 500000 || kd > 5000)) return BoardStatus.UnsafePlan;
            if ((mode == H723Mode.Current || mode == H723Mode.Torque) &&
                ((mode == H723Mode.Current && Math.Abs((long)current) > liveParams.MotorLimitMilliA) ||
                 Math.Round((mode == H723Mode.Current ? current : torque)/10.0, MidpointRounding.AwayFromZero) < short.MinValue ||
                 Math.Round((mode == H723Mode.Current ? current : torque)/10.0, MidpointRounding.AwayFromZero) > short.MaxValue))
                return BoardStatus.UnsafePlan;
            if (mode == H723Mode.StallTorque)
            {
                if (current <= 0 || current > liveParams.MotorLimitMilliA) return BoardStatus.UnsafePlan;
                direct = true;
                dMv = (brakeRaw & H723Setpoint.BrakeDirectMvFlag) != 0 ? (ushort)(brakeRaw & 0xFFFFu) : (brakeRaw > 0 && brakeRaw <= LimitMv ? (ushort)brakeRaw : LimitMv);
                if (dMv > LimitMv) dMv = LimitMv;
                brake = 0;
            }
            if (Stage != BoardStage.LiveTrack || mode != liveMode || (!direct && brake == 0 && brakeTarget != 0))
            {
                bool keepBrake = Stage == BoardStage.LiveTrack && liveMode != H723Mode.Rest && mode != H723Mode.Rest && direct && dMv != 0;
                double previousSlew = slewMv;
                ushort previousMv = directMv;
                ZeroOutputs();
                if (keepBrake) { slewMv = previousSlew; directMv = previousMv; }
            }
            RunId = run; lastStreamSeq = frame.Sequence; lastHeartbeat = now; liveMode = mode;
            brakeDirect = mode != H723Mode.Rest && direct;
            directTargetMv = mode == H723Mode.Rest ? (ushort)0 : Math.Min(LimitMv, dMv);
            brakeTarget = mode == H723Mode.Rest ? 0 : brake;
            stallTargetMnm = mode == H723Mode.StallTorque ? torque : 0;
            stallLimitMa = mode == H723Mode.StallTorque ? current : 0;
            positionTarget = angle;
            positionSpeed = speed;
            mixedVelocity = speed; effortMilliNm = torque;
            mixedKp = kp / 1000.0; mixedKd = kd / 1000.0;
            CurrentLimitMilliA = (uint)Math.Abs((long)current);
            if (mode != H723Mode.StallTorque)
                liveCurrent = mode == H723Mode.Current ? current : mode == H723Mode.Torque || mode == H723Mode.Mit ? torque : 0;
            SpeedCommandMilliRpm = mode == H723Mode.Speed ? speed : 0;
            if (mode == H723Mode.Rest) ZeroOutputs();
            if (Stage != BoardStage.LiveTrack) Enter(BoardStage.LiveTrack);
            return BoardStatus.Ok;
        }

        ushort LimitMv { get { return liveParams.DacLimitMilliV == 0 ? liveParams.DacRangeMilliV : liveParams.DacLimitMilliV; } }

        void ResetLivePid()
        {
            pidSampleAt=null; stallSampleAt=null; stallKtReady=false;
            liveIntegral=filteredSlope=pidCorrection=previousTorque=stallIntegral=stallKt=stallCmdMa=0;
        }

        double FeedforwardSlope(uint torque)
        {
            var pts = liveParams.Feedforward;
            if (pts.Length < 2) return 0;
            double best = 0;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                double dt = (pts[i + 1].TorqueMilliNm - pts[i].TorqueMilliNm) * 0.001;
                double dv = pts[i + 1].MilliV - pts[i].MilliV;
                if (dt >= 0.05 && dv > 0)
                {
                    best = dv / dt;
                    if (torque <= pts[i + 1].TorqueMilliNm) return Math.Max(50, Math.Min(4000, best));
                }
            }
            return best > 0 ? Math.Max(50, Math.Min(4000, best)) : 0;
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

        void ApplyBrakeSlew(double target, double seconds)
        {
            double maxStep = liveParams.DacSlewMilliVPerS * seconds;
            slewMv = maxStep == 0 ? target : Math.Max(slewMv - maxStep, Math.Min(slewMv + maxStep, target));
            directMv = (ushort)Math.Round(Math.Max(0, Math.Min(LimitMv, slewMv)), MidpointRounding.AwayFromZero);
        }

        void LiveCycle()
        {
            bool driving = Stage == BoardStage.LiveTrack || Stage == BoardStage.DebugOpen;
            double dt = livePeriod * .001;
            if (driving && now - lastHeartbeat >= 600) { Latch(BoardFault.HeartbeatLost); return; }
            if (Stage == BoardStage.DebugOpen) ApplyBrakeSlew(directTargetMv, dt);
            if (Stage == BoardStage.LiveTrack)
            {
                if (liveMode == H723Mode.Position)
                    SpeedCommandMilliRpm = (int)Math.Max(-positionSpeed, Math.Min(positionSpeed,(positionTarget-liveAngle)*12));
                double target;
                if (liveMode == H723Mode.StallTorque || brakeDirect)
                {
                    pidSampleAt = null; liveIntegral = filteredSlope = pidCorrection = previousTorque = 0;
                    target = Math.Min(LimitMv, directTargetMv);
                }
                else
                {
                    double ff=Feedforward(brakeTarget);
                    if (brakeTarget==0) ResetLivePid();
                    else if (torqueSeen && pidSampleAt!=torqueAt)
                    {
                        double measured=Math.Abs((double)measuredTorque)/1000;
                        double interval=pidSampleAt.HasValue ? Math.Max(.005,Math.Min(.25,(torqueAt-pidSampleAt.Value)*.001)) : .025;
                        double slope=pidSampleAt.HasValue ? (measured-previousTorque)/interval : 0;
                        filteredSlope+=.3*(slope-filteredSlope);
                        double error=brakeTarget*.001-measured;
                        double ffSlope=FeedforwardSlope(brakeTarget);
                        double kp=liveParams.KpX100*.01, ki=liveParams.KiX100*.01, kd=liveParams.KdX100*.01;
                        if (ffSlope>0) { if (liveParams.KpX100>0) kp=Math.Max(kp,0.45*ffSlope); if (liveParams.KiX100>0) ki=Math.Max(ki,3.20*ffSlope); }
                        if (!motorSeen || Math.Abs((long)measuredSpeed) >= 1500)
                        {
                            double proportional=error*kp-filteredSlope*kd;
                            double next=Math.Max(-LimitMv,Math.Min(LimitMv,liveIntegral+error*interval*ki));
                            double raw=ff+proportional+next;
                            if ((raw>=0 && raw<=LimitMv) || (raw>LimitMv && error<0) || (raw<0 && error>0)) liveIntegral=next;
                            pidCorrection=proportional+liveIntegral;
                        }
                        previousTorque=measured; pidSampleAt=torqueAt;
                    }
                    target=brakeTarget==0?0:Math.Max(0,Math.Min(LimitMv,ff+pidCorrection));
                }
                ApplyBrakeSlew(target, dt);
                if (liveMode == H723Mode.StallTorque)
                {
                    if (stallTargetMnm == 0 || stallLimitMa <= 0) { stallIntegral = 0; stallCmdMa = 0; stallSampleAt = null; liveCurrent = 0; }
                    else if (torqueSeen)
                    {
                        double targetNm = stallTargetMnm * .001;
                        double measNm = measuredTorque * .001;
                        double dir = targetNm >= 0 ? 1 : -1;
                        if (stallSampleAt != torqueAt)
                        {
                            double interval = stallSampleAt.HasValue ? Math.Max(.005, Math.Min(.25, (torqueAt - stallSampleAt.Value) * .001)) : .025;
                            if (!stallKtReady)
                            {
                                double probeStep = Math.Max(120, stallLimitMa * 0.25) * interval;
                                double thresh = Math.Max(0.08, Math.Min(0.18, Math.Abs(targetNm) * 0.4));
                                double sameDir = measNm * dir;
                                if (sameDir >= thresh && Math.Abs(stallCmdMa) >= 5)
                                {
                                    stallKt = Math.Max(0.08, Math.Min(80, sameDir / (Math.Abs(stallCmdMa) * 0.001)));
                                    stallKtReady = true;
                                    stallIntegral = measNm - targetNm;
                                }
                                else
                                {
                                    stallCmdMa = Math.Max(-stallLimitMa, Math.Min(stallLimitMa, stallCmdMa + dir * probeStep));
                                    if (dir > 0 && stallCmdMa < 0) stallCmdMa = 0;
                                    if (dir < 0 && stallCmdMa > 0) stallCmdMa = 0;
                                    if (Math.Abs(stallCmdMa) >= stallLimitMa * 0.98)
                                    {
                                        stallKt = Math.Max(0.08, Math.Min(80, sameDir > 0.02 ? sameDir / (stallLimitMa * 0.001) : 1.0));
                                        stallKtReady = true;
                                        stallIntegral = measNm - targetNm;
                                    }
                                }
                            }
                            if (stallKtReady)
                            {
                                double err = targetNm - measNm;
                                if (Math.Abs(stallCmdMa) >= 20 && Math.Abs(measNm) >= 0.15 && (measNm * stallCmdMa) > 0)
                                    stallKt += 0.06 * (Math.Max(0.08, Math.Min(80, Math.Abs(measNm) / (Math.Abs(stallCmdMa) * 0.001))) - stallKt);
                                double kt = stallKt > 0.08 ? stallKt : 1.0;
                                double maxNm = stallLimitMa * 0.001 * kt;
                                double loNm = targetNm > 0.01 ? 0 : -maxNm;
                                double hiNm = targetNm < -0.01 ? 0 : maxNm;
                                double nextI = Math.Max(-maxNm, Math.Min(maxNm, stallIntegral + 1.80 * err * interval));
                                double raw = targetNm + 0.22 * err + nextI;
                                if ((raw >= loNm && raw <= hiNm) || (raw > hiNm && err < 0) || (raw < loNm && err > 0))
                                    stallIntegral = nextI;
                                double virtNm = Math.Max(loNm, Math.Min(hiNm, targetNm + 0.22 * err + stallIntegral));
                                double desMa = Math.Max(-stallLimitMa, Math.Min(stallLimitMa, (virtNm / kt) * 1000.0));
                                double maxStep = Math.Max(25, stallLimitMa * 2.5 * interval);
                                stallCmdMa = Math.Max(stallCmdMa - maxStep, Math.Min(stallCmdMa + maxStep, desMa));
                            }
                            stallSampleAt = torqueAt;
                        }
                        liveCurrent = (int)Math.Round(Math.Max(-stallLimitMa, Math.Min(stallLimitMa, stallCmdMa)));
                    }
                }
            }
            if (Stage==BoardStage.LiveTrack && liveMode==H723Mode.StallTorque)
            {
                plantSpeed = 0;
                double motorT = liveCurrent * 2.5; // 2.5 Nm/A virtual geared motor held against locked brake
                double cap = directMv * BrakeMilliNmPerMilliV;
                double clamped = Math.Max(-cap, Math.Min(cap, motorT));
                plantTorque += (clamped - plantTorque) * Math.Min(1, dt * 22);
            }
            else if (Stage==BoardStage.LiveTrack && (liveMode==H723Mode.Mit || liveMode==H723Mode.Current || liveMode==H723Mode.Torque))
            {
                // Virtual motor constants: 1 Nm/A, inertia 0.03 kg m², viscous friction 0.025 Nm s/rad.
                double omega=plantSpeed*Math.PI/30000;
                double torque=liveMode==H723Mode.Current?liveCurrent*.001:effortMilliNm*.001;
                if(liveMode==H723Mode.Mit)
                    torque+=mixedKp*(positionTarget-liveAngle)*Math.PI/180000+mixedKd*(mixedVelocity*Math.PI/30000-omega);
                torque=Math.Max(-30,Math.Min(30,torque));
                liveCurrent=(int)Math.Round(torque*1000);
                if (liveMode == H723Mode.Current)
                {
                    if (thermalTimeScale > 0) torque *= thermalKt;
                    else if (VirtualTorsionFixture) torque *= 2.5;
                }
                double brakeCap = directMv * BrakeMilliNmPerMilliV * .001;
                // The brake can absorb the torque needed to stop within this tick, up to its slip limit.
                const double inertia = .03, friction = .025;
                double freeOmega = omega + (torque - friction * omega) / inertia * dt;
                double resist = Math.Max(-brakeCap, Math.Min(brakeCap, freeOmega * inertia / dt));
                plantSpeed = (freeOmega - resist * dt / inertia) * 30000 / Math.PI;
                plantTorque += (resist*1000 - plantTorque)*Math.Min(1,dt*18);
            }
            else if (Stage==BoardStage.LiveTrack && liveMode==H723Mode.Position && brakeDirect && directMv > 0)
            {
                // Locked-brake torsional spring model (10 N*m/deg around lock anchor)
                if (!positionLocked) { positionLocked = true; positionLockOrigin = liveAngle; }
                plantSpeed += (SpeedCommandMilliRpm - plantSpeed) * Math.Min(1, dt * 40);
                double nextAngle = liveAngle + plantSpeed * 6 * dt;
                double cap = Math.Max(directMv * BrakeMilliNmPerMilliV, directMv * 20.0);
                double springMnm = (nextAngle - positionLockOrigin) * 10.0; // 10 mNm / mdeg = 10 Nm/deg
                double clamped = Math.Max(-cap, Math.Min(cap, springMnm));
                plantTorque += (clamped - plantTorque) * Math.Min(1, dt * 35);
                liveCurrent = (int)Math.Round(clamped * 0.04);
            }
            else
            {
                positionLocked = false;
                plantSpeed += (SpeedCommandMilliRpm - plantSpeed)*Math.Min(1,dt*32);
                plantTorque += (Math.Sign(plantSpeed)*directMv*BrakeMilliNmPerMilliV - plantTorque)*Math.Min(1,dt*18);
                if (thermalTimeScale > 0 && Stage == BoardStage.LiveTrack && liveMode == H723Mode.Speed)
                {
                    double loadA = Math.Abs(plantTorque) * .001 / thermalKt;
                    liveCurrent = Math.Sign(SpeedCommandMilliRpm) * (int)Math.Round(Math.Min(CurrentLimitMilliA, (loadA + ThermalRotaryIdleA)*1000));
                }
            }
            liveAngle += plantSpeed * 6 * dt;
            UpdateThermalModel(dt);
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
            bool badTemp=(liveParams.NtcTripCentiC>0 && NtcTemperature>=liveParams.NtcTripCentiC) ||
                         (liveParams.MotorTripCentiC>0 && (MotorTemperature>=liveParams.MotorTripCentiC || DriveTemperature>=liveParams.MotorTripCentiC));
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
