using System;
using System.IO;

namespace MotorWorkbench
{
    internal sealed partial class VirtualBoard
    {
        internal const double BrakeMilliNmPerMilliV = 5.5;
        internal const double DefaultCalibrationKtNmPerA = 10;
        internal const double DefaultCalibrationIdleA = .1;
        // Physical fixture values at the measurement shaft. They are independent of
        // the board's stored table, including across a simulated board reboot.
        double fixtureKt = DefaultCalibrationKtNmPerA, fixtureIdleA = DefaultCalibrationIdleA;
        double fixtureBrakeNmPerV = BrakeMilliNmPerMilliV;

        bool fixtureConfigured;
        // Test fixtures can include a voltage dead band and a convex torque curve.
        // The controller only sees the sensor data, never this hidden plant model.
        internal Func<double,double> SimulatedBrakeNm;

        double BrakeCapacityMnm(double mv)
        {
            return SimulatedBrakeNm==null ? mv*fixtureBrakeNmPerV : 1000*SimulatedBrakeNm(mv*.001);
        }

        internal void ConfigureCalibrationFixture(double ktNmPerA, double idleA, double brakeNmPerV)
        {
            if (!(ktNmPerA > 0) || double.IsInfinity(ktNmPerA)) throw new ArgumentOutOfRangeException("ktNmPerA");
            if (!(idleA >= 0) || double.IsInfinity(idleA)) throw new ArgumentOutOfRangeException("idleA");
            if (!(brakeNmPerV >= 0) || double.IsInfinity(brakeNmPerV)) throw new ArgumentOutOfRangeException("brakeNmPerV");
            fixtureConfigured=true;
            SimulatedBrakeNm=null;
            VirtualTorsionFixture=false;
            fixtureKt = ktNmPerA;
            fixtureIdleA = idleA;
            fixtureBrakeNmPerV = brakeNmPerV;
            thermalTimeScale = 0;
        }
        internal const double ThermalFastForward = 100;
        internal const double DefaultThermalKtNmPerA = 2.5;
        const double ThermalRotaryIdleA = .5;
        internal bool VirtualTorsionFixture;
        double thermalTimeScale, thermalKt, thermalAmbientC = 25, thermalCoilC = 25, thermalMosC = 25;
        bool driveTelemetry, brakeStatusTelemetry, lowSlipActive;
        int rawTorqueMilliNm;
        static readonly int[] SensorUnitsPerNm = { 1, 10, 100, 1000, 10000, 100000, 1000000 };

        void SampleTorque()
        {
            // Simulate a sensor configured to match the selected DYN-200
            // resolution. Wire telemetry is always integer mNm. Injected
            // feedback is already corrected and deliberately bypasses rounding.
            if (InjectedTorqueMilliNm.HasValue)
            {
                measuredTorque = InjectedTorqueMilliNm.Value;
                rawTorqueMilliNm = measuredTorque * liveParams.DynSign + liveParams.DynZeroMilliNm;
                return;
            }
            int units = SensorUnitsPerNm[liveParams.DynDecimals];
            long raw = (long)Math.Round(plantTorque * units / 1000, MidpointRounding.AwayFromZero);
            rawTorqueMilliNm = (int)(raw * 1000 / units);
            measuredTorque = (rawTorqueMilliNm - liveParams.DynZeroMilliNm) * liveParams.DynSign;
        }

        internal void UseThermalFixture(double ambientC, double ktNmPerA, bool accelerate)
        {
            thermalMosC = thermalCoilC = thermalAmbientC = ambientC;
            thermalKt = fixtureConfigured ? fixtureKt : ktNmPerA;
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
        double liveAngle, positionLockOrigin;
        bool positionLocked;
        int positionTarget, positionSpeed, liveCurrent;
        int mixedVelocity, effortMilliNm;
        double mixedKp, mixedKd;
        float liveIntegral, previousTorque, filteredSlope, pidCorrection;
        ulong? pidSampleAt;
        uint brakeTarget;
        ushort directMv, directTargetMv;
        double slewMv;
        bool brakeDirect;
        int stallTargetMnm, stallLimitMa;
        double stallPosition, stallSpeed, stallStiffness, stallBaseAngle;
        double stallMeasured, stallReference, stallRate;
        ulong? stallSampleAt;
        ushort? lastStreamSeq;
        bool k2Stopped;

        void ResetLive()
        {
            liveParams = flashParams == null ? new BoardV2Params() : flashParams.Clone();
            lastStreamSeq = null; k2Stopped = false;
            plantTorque = plantSpeed = liveAngle = 0;
            ResetLivePid();
            brakeTarget = 0; brakeDirect = false; directTargetMv = 0; positionLocked = false; positionLockOrigin = 0;
            stallTargetMnm = stallLimitMa = 0; stallSampleAt = null;
            thermalTimeScale = 0;
            thermalMosC = thermalCoilC = thermalAmbientC = 25;
            driveTelemetry = brakeStatusTelemetry = false;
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
                    if (p.Length == 0) driveTelemetry = brakeStatusTelemetry = false;
                    if (p.Length != 1 || p[0] != 1) return false;
                    Send(new BoardCaps { BootId=BootId, RunId=RunId, Stage=Stage, Fault=Fault,
                        HasControlSequence=lastControl!=null, LastControlSequence=lastControl==null ? (ushort)0 : lastControl.Sequence,
                        ModeMask=127,PeriodMs=(ushort)livePeriod }.Encode(f.Sequence));
                    break;
                case BoardMessage.GetFeatures:
                    if (p.Length != 0 && !(p.Length == 1 && (p[0] == BoardFeatures.ExtendedRequest || p[0] == BoardFeatures.DriveTempRequest || p[0] == BoardFeatures.BrakeStatusRequest))) return true;
                    brakeStatusTelemetry = p.Length == 1 && p[0] == BoardFeatures.BrakeStatusRequest;
                    driveTelemetry = brakeStatusTelemetry || (p.Length == 1 && p[0] == BoardFeatures.DriveTempRequest);
                    Send(new BoardFrame(f.Sequence, BoardMessage.Features, BoardProtocol.Payload(w => {
                        w.Write(BootId); w.Write(4u | 16u | 32u | BoardFeatures.DriveTempCapability | 128u); w.Write((byte)1); w.Write((byte)3);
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
                case BoardMessage.ZeroTorque:
                    // Firmware uses the same sequenced request/replay cache as RuntimeControl.
                    Control(f);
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
                case BoardMessage.LiveCommand:
                    if (p.Length != 24 || BitConverter.ToUInt32(p, 0) != BootId) break;
                    var mode = (BoardLiveMode)p[8];
                    if (mode == BoardLiveMode.Idle || mode == BoardLiveMode.Unload)
                    {
                        if (Fault == BoardFault.None) StopLive();
                        break;
                    }
                    if (k2Stopped || Fault != BoardFault.None || (mode != BoardLiveMode.Debug && mode != BoardLiveMode.Torque)) break;
                    if (lastStreamSeq.HasValue || BitConverter.ToUInt32(p,13)>liveParams.MotorLimitMilliA ||
                        (BitConverter.ToInt32(p,9)!=0 && (BitConverter.ToUInt32(p,13)==0 ? liveParams.MotorLimitMilliA : BitConverter.ToUInt32(p,13))<100))
                    {
                        Send(Reply(f,lastStreamSeq.HasValue ? BoardStatus.WrongState : BoardStatus.UnsafePlan));
                        break;
                    }
                    RunId = BitConverter.ToUInt32(p, 4);
                    if (RunId == 0) RunId = 1;
                    SpeedCommandMilliRpm = BitConverter.ToInt32(p, 9);
                    CurrentLimitMilliA = SpeedCommandMilliRpm == 0 ? 0u : BitConverter.ToUInt32(p, 13);
                    if (SpeedCommandMilliRpm != 0 && CurrentLimitMilliA == 0) CurrentLimitMilliA = liveParams.MotorLimitMilliA;
                    directTargetMv = Math.Min(LimitMv, BitConverter.ToUInt16(p, 21));
                    lastStreamSeq = null;
                    brakeDirect = false;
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

        BoardStatus ApplyLiveParams(BoardFrame frame)
        {
            if (frame.Message == BoardMessage.ZeroTorque)
            {
                if (frame.Payload.Length != 4) return BoardStatus.InvalidPayload;
                if (Stage == BoardStage.LiveTrack || !torqueSeen) return BoardStatus.WrongState;
                liveParams.DynZeroMilliNm = rawTorqueMilliNm;
                return BoardStatus.Ok;
            }
            var next = BoardV2Params.Decode(new BoardFrame(frame.Sequence, BoardMessage.Params, frame.Payload));
            if (next.DynDecimals >= SensorUnitsPerNm.Length) return BoardStatus.InvalidPayload;
            bool persist = (next.Flags & 1) != 0;
            if (Stage == BoardStage.LiveTrack || (persist && (Stage == BoardStage.DebugOpen || Active)))
                return BoardStatus.WrongState;
            if (Stage==BoardStage.DebugOpen && CurrentLimitMilliA>next.MotorLimitMilliA) return BoardStatus.UnsafeConfig;
            liveParams = next;
            if (persist) flashParams = next.Clone();
            return BoardStatus.Ok;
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
                (current > 0 && current < 100))) return BoardStatus.UnsafePlan;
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
            SpeedCommandMilliRpm = mode == H723Mode.Speed && current > 0 ? speed : 0;
            if (mode == H723Mode.Rest) ZeroOutputs();
            if (Stage != BoardStage.LiveTrack) Enter(BoardStage.LiveTrack);
            return BoardStatus.Ok;
        }

        ushort LimitMv { get { return liveParams.DacLimitMilliV == 0 ? liveParams.DacRangeMilliV : liveParams.DacLimitMilliV; } }

        void ResetLivePid()
        {
            positionLocked=false;
            pidSampleAt=null; stallSampleAt=null;
            liveIntegral=filteredSlope=pidCorrection=previousTorque=0;
        }

        float FeedforwardSlope(uint torque)
        {
            var pts = liveParams.Feedforward;
            if (pts.Length < 2) return 0;
            float best = 0;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                float dt = (pts[i + 1].TorqueMilliNm - pts[i].TorqueMilliNm) * .001f;
                float dv = pts[i + 1].MilliV - pts[i].MilliV;
                if (dt >= .05f && dv > 0)
                {
                    best = dv / dt;
                    if (torque <= pts[i + 1].TorqueMilliNm) return Math.Max(5, Math.Min(4000, best));
                }
            }
            if (best == 0)
            {
                var end = pts[pts.Length - 1];
                float span = (end.TorqueMilliNm - pts[0].TorqueMilliNm) * .001f;
                if (span > .005f && end.MilliV > pts[0].MilliV) best = (end.MilliV - pts[0].MilliV) / span;
            }
            return best > 0 ? Math.Max(5, Math.Min(4000, best)) : 0;
        }

        float Feedforward(uint torque)
        {
            var points = liveParams.Feedforward;
            if (points.Length == 0) return liveParams.DacBiasMilliV;
            FeedforwardPoint a = new FeedforwardPoint(0,liveParams.DacBiasMilliV), b = points[0];
            for (int i=1; torque > b.TorqueMilliNm && i<points.Length; i++) { a=b; b=points[i]; }
            if (b.TorqueMilliNm == a.TorqueMilliNm) return b.MilliV;
            var origin = torque > b.TorqueMilliNm ? b : a;
            return origin.MilliV + (torque-origin.TorqueMilliNm)*(float)(b.MilliV-a.MilliV)/(b.TorqueMilliNm-a.TorqueMilliNm);
        }

        void ApplyBrakeSlew(double target, double seconds)
        {
            double maxStep = liveParams.DacSlewMilliVPerS * seconds;
            slewMv = maxStep == 0 ? target : Math.Max(slewMv - maxStep, Math.Min(slewMv + maxStep, target));
            directMv = (ushort)Math.Round(Math.Max(0, Math.Min(LimitMv, slewMv)), MidpointRounding.AwayFromZero);
        }

        // Mirrors Firmware_H723/src/bench.c regulate_v2. Nonzero gains enable
        // each normalized term when the table provides a usable local slope.
        double RegulateBrake()
        {
            if (brakeTarget == 0) { liveIntegral = pidCorrection = 0; return 0; }
            float ff = Math.Max(0, Math.Min(LimitMv, Feedforward(brakeTarget)));
            bool lowSlip = lastStreamSeq.HasValue && motorSeen && Math.Abs((long)measuredSpeed) < 1500;
            lowSlipActive=lowSlip;
            if (torqueSeen && pidSampleAt != torqueAt)
            {
                float measured = Math.Abs((float)measuredTorque) / 1000f;
                float error = brakeTarget / 1000f - measured;
                if (lowSlip && error >= 0) filteredSlope = 0;
                else
                {
                    float interval = pidSampleAt.HasValue ? Math.Max(.005f, Math.Min(.25f, (torqueAt - pidSampleAt.Value) * .001f)) : .025f;
                    float slope = pidSampleAt.HasValue ? (measured - previousTorque) / interval : 0;
                    float ffSlope = FeedforwardSlope(brakeTarget);
                    float kp = liveParams.KpX100 * .01f, ki = liveParams.KiX100 * .01f, kd = liveParams.KdX100 * .01f;
                    if (ffSlope > 0)
                    {
                        if (kp > 0) kp = .45f * ffSlope;
                        if (ki > 0) ki = 3.20f * ffSlope;
                        if (kd > 0) kd = .08f * ffSlope;
                    }
                    if (error < -.04f) { kp *= 1.35f; ki *= 1.35f; }
                    filteredSlope += .3f * (slope - filteredSlope);
                    float proportional = error * kp - filteredSlope * kd;
                    if (error > 0 && filteredSlope > Math.Max(1.5f, .15f * (brakeTarget * .001f))) ki = 0;
                    float next = Math.Max(-LimitMv, Math.Min(LimitMv, liveIntegral + ki * error * interval));
                    float raw = ff + proportional + next;
                    if ((raw >= 0 && raw <= LimitMv) || (raw > LimitMv && error < 0) || (raw < 0 && error > 0)) liveIntegral = next;
                    pidCorrection = proportional + liveIntegral;
                    if(lowSlip && error<0) pidCorrection=Math.Min(pidCorrection,(float)slewMv-ff+(kp+ki*interval)*error);
                }
                previousTorque = measured;
                pidSampleAt = torqueAt;
            }
            return Math.Max(0, Math.Min(lowSlip?slewMv:LimitMv, ff + pidCorrection));
        }

        void UpdateSpeedFixture(double seconds)
        {
            // mA * Nm/A = mNm. A saturated drive can hold only the available
            // torque against the brake, so speed falls instead of tracking an
            // impossible speed/torque pair. No implicit motor or board limits.
            int direction = Math.Sign(SpeedCommandMilliRpm);
            double idleMa = fixtureIdleA * 1000;
            double capacity = Math.Max(0, CurrentLimitMilliA - idleMa) * fixtureKt;
            double demand = BrakeCapacityMnm(directMv);
            bool saturated = demand > capacity || CurrentLimitMilliA < idleMa;
            double speed = saturated ? 0 : SpeedCommandMilliRpm;
            plantSpeed += (speed - plantSpeed) * Math.Min(1, seconds * 32);
            double transmitted = direction * Math.Min(capacity, demand);
            plantTorque += (transmitted - plantTorque) * Math.Min(1, seconds * 18);
            double required = idleMa + Math.Abs(plantTorque) / fixtureKt;
            liveCurrent = direction * (int)Math.Round(saturated ? CurrentLimitMilliA : Math.Min(CurrentLimitMilliA, required));
        }

        // Mirror the angle cascade in Firmware_H723/src/bench.c.
        // Quantization, shaft compliance and feedback latency remain simulated.
        bool StallPositionCommand(double dt)
        {
            double angle=Math.Round(liveAngle)*.001;
            if (stallLimitMa<100 || !motorSeen || !torqueSeen || directMv+150<directTargetMv)
            {
                stallSampleAt=null;
                SpeedCommandMilliRpm=0;
                return true;
            }
            double target=stallTargetMnm*.001, measured=measuredTorque*.001;
            if (!stallSampleAt.HasValue)
            {
                stallPosition=stallBaseAngle=angle;
                stallStiffness=500;
                stallMeasured=measured;
                stallReference=target;
                stallSpeed=3; stallRate=0;
                stallSampleAt=torqueAt;
            }
            if(torqueAt>stallSampleAt.Value)
            {
                dt=Math.Min(.25,(torqueAt-stallSampleAt.Value)*.001);
                stallSampleAt=torqueAt;
                double slope=Math.Max(-250,Math.Min(250,(target-stallReference)/dt));
                stallRate+=.25*(slope-stallRate);
                stallReference=target;
                double res=Math.Max(.001,1.0/SensorUnitsPerNm[liveParams.DynDecimals]);
                double change=measured-stallMeasured,travel=angle-stallBaseAngle;
                if(travel!=0 && (Math.Abs(change)>=res || Math.Abs(travel)*stallStiffness>=2*res))
                {
                    double k=change/travel;
                    if(k>=0) stallStiffness+=(k>stallStiffness?.8:.35)*(Math.Max(1,k)-stallStiffness);
                    stallBaseAngle=angle;
                    stallMeasured=measured;
                }
                double dead=Math.Max(.03,Math.Max(.6*res,.002*Math.Abs(target)));
                double error=target-measured-.58*stallStiffness*(stallPosition-angle);
                double effective=Math.Sign(error)*Math.Max(0,Math.Abs(error)-dead);
                double rate=Math.Max(-26,Math.Min(26,(stallRate+2.8*effective)/stallStiffness));
                double lead=stallStiffness<3.5 ? 1.5 : 1.8;
                stallPosition=Math.Max(angle-lead,Math.Min(angle+lead,stallPosition+rate*dt));
                stallSpeed=Math.Min(18,Math.Abs(rate)/6*2.2+3);
            }
            double rpm=stallSpeed;
            SpeedCommandMilliRpm=(int)Math.Round(Math.Max(-rpm*1000,Math.Min(rpm*1000,(Math.Round(stallPosition*1000)-liveAngle)*12)));
            return true;
        }

        void LiveCycle()
        {
            lowSlipActive=false;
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
                else target = RegulateBrake();
                ApplyBrakeSlew(target, dt);
                if (liveMode==H723Mode.StallTorque && !StallPositionCommand(dt)) return;
            }
            if (Stage==BoardStage.LiveTrack && (liveMode==H723Mode.Mit || liveMode==H723Mode.Current || liveMode==H723Mode.Torque))
            {
                // Virtual motor constants: 1 Nm/A, inertia 0.03 kg m², viscous friction 0.025 Nm s/rad.
                double omega=plantSpeed*Math.PI/30000;
                double torque=liveMode==H723Mode.Current?liveCurrent*.001:effortMilliNm*.001;
                if(liveMode==H723Mode.Mit)
                {
                    torque+=mixedKp*(positionTarget-liveAngle)*Math.PI/180000+mixedKd*(mixedVelocity*Math.PI/30000-omega);
                    // Only the MIT drive range is +/-30 Nm. Current and effort
                    // commands already passed their own wire and board checks.
                    torque=Math.Max(-30,Math.Min(30,torque));
                }
                liveCurrent=(int)Math.Round(torque*1000);
                if (liveMode == H723Mode.Current)
                {
                    if (thermalTimeScale > 0) torque *= thermalKt;
                    else if (fixtureConfigured) torque *= fixtureKt;
                    else if (VirtualTorsionFixture) torque *= 2.5;
                }
                double brakeCap = BrakeCapacityMnm(directMv) * .001;
                // The brake can absorb the torque needed to stop within this tick, up to its slip limit.
                const double inertia = .03, friction = .025;
                double freeOmega = omega + (torque - friction * omega) / inertia * dt;
                double resist = Math.Max(-brakeCap, Math.Min(brakeCap, freeOmega * inertia / dt));
                plantSpeed = (freeOmega - resist * dt / inertia) * 30000 / Math.PI;
                plantTorque += (resist*1000 - plantTorque)*Math.Min(1,dt*18);
            }
            else if (Stage==BoardStage.LiveTrack && (liveMode==H723Mode.Position || liveMode==H723Mode.StallTorque) && brakeDirect && directMv > 0)
            {
                // Locked-brake torsional spring model (10 N*m/deg around lock anchor)
                if (!positionLocked) { positionLocked = true; positionLockOrigin = liveAngle; }
                plantSpeed += (SpeedCommandMilliRpm - plantSpeed) * Math.Min(1, dt * 40);
                double nextAngle = liveAngle + plantSpeed * 6 * dt;
                double gain=fixtureConfigured ? fixtureKt : liveMode==H723Mode.StallTorque ? 2.5 : 25;
                double cap = fixtureConfigured || liveMode==H723Mode.StallTorque ? BrakeCapacityMnm(directMv) : directMv * 20.0;
                if (CurrentLimitMilliA>0) cap=Math.Min(cap,CurrentLimitMilliA*gain);
                double springMnm = (nextAngle - positionLockOrigin) * 10.0; // 10 mNm / mdeg = 10 Nm/deg
                double clamped = Math.Max(-cap, Math.Min(cap, springMnm));
                plantTorque += (clamped - plantTorque) * Math.Min(1, dt * 35);
                liveCurrent = (int)Math.Round(clamped / gain);
            }
            else if (Stage == BoardStage.DebugOpen || (Stage == BoardStage.LiveTrack && liveMode == H723Mode.Speed && (thermalTimeScale == 0 || fixtureConfigured)))
            {
                positionLocked = false;
                UpdateSpeedFixture(dt);
            }
            else
            {
                positionLocked = false;
                plantSpeed += (SpeedCommandMilliRpm - plantSpeed)*Math.Min(1,dt*32);
                plantTorque += (Math.Sign(plantSpeed)*BrakeCapacityMnm(directMv) - plantTorque)*Math.Min(1,dt*18);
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
                SampleTorque();
            }
            if (!driving) return;
            var mask = liveParams.ProtectMask;
            bool badPower=!PowerOk || liveParams.BusMinMilliV>48000 ||
                (liveParams.BusMaxMilliV!=0 && liveParams.BusMaxMilliV<48000) ||
                (liveParams.BusMaxMilliA!=0 && Math.Abs((long)(InjectedCurrentMilliA??liveCurrent))/2>liveParams.BusMaxMilliA);
            bool badTemp=(liveParams.NtcTripCentiC>0 && NtcTemperature>=liveParams.NtcTripCentiC) ||
                         (motorSeen && liveParams.MotorTripCentiC>0 && (MotorTemperature>=liveParams.MotorTripCentiC || DriveTemperature>=liveParams.MotorTripCentiC));
            // First-fault order is part of bench.c v2_interlock diagnostics.
            if ((mask & BoardProtectionMask.BusPower) != 0 && badPower) Latch(BoardFault.Power);
            else if ((mask & BoardProtectionMask.TorqueStale) != 0 && Stage==BoardStage.LiveTrack &&
                Age(torqueSeen,torqueAt)>(liveParams.TorqueMaxAgeMs==0?300:liveParams.TorqueMaxAgeMs)) Latch(BoardFault.TorqueStale);
            else if ((mask & BoardProtectionMask.MotorStale) != 0 && (SpeedCommandMilliRpm!=0 || (lastStreamSeq.HasValue && liveMode!=H723Mode.Rest)) &&
                Age(motorSeen,motorAt)>(liveParams.MotorMaxAgeMs==0?200:liveParams.MotorMaxAgeMs)) Latch(BoardFault.MotorStale);
            else if ((mask & BoardProtectionMask.Overload) != 0 && torqueSeen && liveParams.TripMilliNm>0 &&
                Math.Abs((long)measuredTorque)>=liveParams.TripMilliNm) Latch(BoardFault.Overload);
            else if ((mask & BoardProtectionMask.Overtemp) != 0 && badTemp) Latch(BoardFault.Overtemperature);
            else if ((mask & BoardProtectionMask.DacMismatch) != 0 && Stage==BoardStage.LiveTrack &&
                DacMismatch && Math.Abs(5000-directMv)>liveParams.DacMismatchMilliV) Latch(BoardFault.DacMismatch);
        }
    }
}
