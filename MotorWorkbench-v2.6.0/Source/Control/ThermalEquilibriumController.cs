using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    internal sealed class ThermalEquilibriumSettings
    {
        public string Mode = "fixed-current", WorkMode = "stall", NtcRole = "ignore";
        public double CurrentA = 4, StartCurrentA = 5, MaxCurrentA = 8;
        public double LoadTorqueNm = 0, StartTorqueNm = 5, MaxTorqueNm = 15, SlewNmPs = 1.5;
        public double TargetTempC = 95, CoilTripC = 101.5, NtcTripC = 85, AmbientC = 25, AgeMs = 250;
        public double MosLimitC = 90, MosTripC = 93;
        public double SlipRpm = 10, SlipDeg = 0, FreezeS = 300, DerateHoldS = 10, MaxRateCPerMin = 20;
        public double WindowS = 1800, SlopeLimitKPerH = 2, HoldStableS = 120;
        public double PreheatFactor = 1.15, ApproachMarginC = 12, VerifyS = 1800, SlewAps = 1;
        public double Kp = .14, Ki = .001, MaxRunS = 14400;

        internal ThermalEquilibriumSettings Copy() { return (ThermalEquilibriumSettings)MemberwiseClone(); }
    }

    internal struct ThermalObservation
    {
        public double TimeS, CoilC, MosC, NtcC, ActualCurrentA, TorqueNm, SpeedRpm, AngleDeg, MotorAgeMs, NtcAgeMs;
    }

    internal sealed class ThermalDecision
    {
        public string Phase, Conclusion, Reason;
        public bool Derated, Finished;
        public double CommandA, CommandLoad, AmbientC, DeltaTC, InitialCoilC;
        public double HeatTimeS = double.NaN, StableSinceS = double.NaN, FitSinceS = double.NaN;
        public double SlopeKPerH = double.NaN, MosSlopeKPerH = double.NaN, WindowChangeC = double.NaN;
        public double WindowStartS = double.NaN, WindowStartDeltaTC = double.NaN;
        public double EquilibriumCurrentA = double.NaN, EquilibriumTorqueNm = double.NaN, EquilibriumLoadNm = double.NaN;
        public double EquilibriumCoilC = double.NaN, EquilibriumMosC = double.NaN, EquilibriumDeltaC = double.NaN;
    }

    internal sealed class ThermalEquilibriumController
    {
        const string FixedCurrent = "FixedCurrent", PreHeat = "PreHeat", SeekCurrent = "SeekCurrent", VerifyHold = "VerifyHold";
        const double RateWindowS = 10, PredictionWindowS = 10, PredictionLeadS = 14, MaxPredictionLeadC = 8;
        const double FilterTauS = 6, DeadbandC = .5, VerifyToleranceC = 1.5, FitCommandFraction = .1;
        readonly ThermalEquilibriumSettings p;
        readonly bool fixedMode, rotary;
        readonly double fixedCommand, ratedCommand, maxCommand, slewPerS, seekWindowS;
        readonly string verification;
        readonly Window trend = new Window(), mosTrend = new Window(), rate = new Window();
        readonly Window coilPredictionTrend = new Window(), mosPredictionTrend = new Window();
        string phase;
        bool started, usingNtcAmbient, warmedSinceEnergized, extendingPreheat, verifyAboveTarget;
        bool seekWindowStable;
        double origin, previousTime, initialCoil, angleZero, filteredCoil, integral, command;
        double filteredMos = double.NaN;
        double lockedCommand = double.NaN;
        double verifyStart, stableSince = double.NaN, derateStart = double.NaN;
        double energizedSince = double.NaN, energizedMin, energizedMax, lastSampleTime = double.NaN;
        double fitSince = double.NaN, fitCommand;
        ThermalDecision final;

        internal ThermalEquilibriumController(ThermalEquilibriumSettings settings)
        {
            p = settings.Copy();
            fixedMode = p.Mode == "fixed-current";
            rotary = p.WorkMode == "rotary";
            fixedCommand = rotary ? p.LoadTorqueNm : p.CurrentA;
            ratedCommand = rotary ? p.StartTorqueNm : p.StartCurrentA;
            maxCommand = rotary ? p.MaxTorqueNm : p.MaxCurrentA;
            slewPerS = rotary ? p.SlewNmPs : p.SlewAps;
            seekWindowS = Math.Min(180, p.WindowS);
            verification = rotary ? "恒载复核" : "恒流复核";
            if (!fixedMode && p.Mode != "target-temp") throw new ArgumentException("未知热平衡模式 " + p.Mode);
            if (!rotary && p.WorkMode != "stall") throw new ArgumentException("未知热平衡工况 " + p.WorkMode);
            if (p.NtcRole != "monitor" && p.NtcRole != "ambient" && p.NtcRole != "ignore")
                throw new ArgumentException("未知外接 NTC 用途 " + p.NtcRole);
            if (!Finite(p.CoilTripC) || p.CoilTripC <= 0 || p.CoilTripC > 101.5)
                throw new ArgumentException("线圈中止温度须大于 0°C 且不得超过 101.5°C，避开 ENCOS CAN 102.5°C 饱和区");
            if (!Finite(p.MosTripC) || p.MosTripC <= 0 || p.MosTripC > 94)
                throw new ArgumentException("驱动 MOS 中止温度须大于 0°C 且不得超过 94°C");
            if (!fixedMode && (!Finite(p.TargetTempC) || p.TargetTempC <= 0 || p.TargetTempC > 100 || p.TargetTempC >= p.CoilTripC))
                throw new ArgumentException("目标温度须大于 0°C、不超过 100°C，且低于线圈中止温度");
            if (fixedMode)
            {
                if (rotary) NonNegative(fixedCommand, "目标负载扭矩");
                else Positive(Math.Abs(fixedCommand), "恒流相电流幅值");
            }
            else
            {
                if (!Finite(p.MosLimitC) || p.MosLimitC <= 0 || p.MosLimitC >= p.MosTripC)
                    throw new ArgumentException("目标 MOS 温度上限须大于 0°C 且低于驱动 MOS 中止温度");
                Positive(ratedCommand, rotary ? "额定转动扭矩" : "额定堵转电流");
                Positive(maxCommand, rotary ? "最大允许负载扭矩" : "寻流上限");
                if (ratedCommand > maxCommand)
                    throw new ArgumentException(rotary ? "额定转动扭矩不得超过最大允许负载扭矩" : "额定堵转电流不得超过寻流上限");
                Positive(p.PreheatFactor, "预热倍率"); Positive(p.VerifyS, "复核时长");
                NonNegative(p.ApproachMarginC, "预热提前量");
                NonNegative(p.Kp, "比例增益"); NonNegative(p.Ki, "积分增益");
            }
            if (!Finite(p.AmbientC)) throw new ArgumentException("环境温度必须为有限数值");
            if (p.NtcRole == "monitor") Positive(p.NtcTripC, "外接 NTC 中止温度");
            Positive(p.AgeMs, "反馈年龄上限");
            Positive(p.WindowS, "判稳窗口"); Positive(p.MaxRateCPerMin, "温升速率上限");
            Positive(slewPerS, rotary ? "负载扭矩变化率" : "电流变化率"); Positive(p.MaxRunS, "最长试验时长");
            NonNegative(p.SlopeLimitKPerH, "温度稳定判断阈值");
            NonNegative(p.HoldStableS, "连续判稳时长"); NonNegative(p.FreezeS, "传感器冻结时长");
            if (!rotary)
            {
                Positive(p.DerateHoldS, "持续降额时间");
                NonNegative(p.SlipRpm, "打滑转速上限"); NonNegative(p.SlipDeg, "打滑位移上限");
            }
            phase = fixedMode ? FixedCurrent : PreHeat;
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        static double Clamp(double value, double min, double max) { return Math.Max(min, Math.Min(max, value)); }
        static void Positive(double value, string name)
        {
            if (!Finite(value) || value <= 0) throw new ArgumentException(name + "必须为有限正数");
        }
        static void NonNegative(double value, string name)
        {
            if (!Finite(value) || value < 0) throw new ArgumentException(name + "必须为有限非负数");
        }

        internal ThermalDecision Update(ThermalObservation sample)
        {
            if (final != null) return final;
            if (!Finite(sample.TimeS)) throw new ArgumentException("试验时间必须为有限数值");
            if (!started)
            {
                started = true;
                origin = sample.TimeS;
                initialCoil = filteredCoil = sample.CoilC;
                angleZero = sample.AngleDeg;
            }
            double now = sample.TimeS - origin, dt = now - previousTime;
            if (dt < 0) throw new ArgumentException("试验时间不得倒退");
            previousTime = now;
            bool freshNtc = Finite(sample.NtcC) && sample.NtcAgeMs >= 0 && sample.NtcAgeMs <= p.AgeMs;
            bool ntcAmbient = p.NtcRole == "ambient" && freshNtc;
            double ambient = ntcAmbient ? sample.NtcC : p.AmbientC;
            var decision = new ThermalDecision { Phase = phase, InitialCoilC = initialCoil,
                AmbientC = ambient, DeltaTC = sample.CoilC - ambient, FitSinceS = fitSince };
            if (!Finite(sample.CoilC) || !(sample.MotorAgeMs >= 0 && sample.MotorAgeMs <= p.AgeMs))
                return Finish(decision, now, "aborted_stale_motor", "线圈温度反馈无效或超龄");
            if (!rotary && ((p.SlipRpm > 0 && Math.Abs(sample.SpeedRpm) > p.SlipRpm) ||
                (p.SlipDeg > 0 && Math.Abs(sample.AngleDeg - angleZero) > p.SlipDeg)))
                return Finish(decision, now, "aborted_slip", "实测转速或锁紧位置偏移超限，夹具打滑");
            if (sample.CoilC >= p.CoilTripC)
                return Finish(decision, now, fixedMode ? "unsustainable_overtemp" : "aborted_overtemp", "线圈温度达到中止阈值");
            bool hasMos = Finite(sample.MosC);
            if (hasMos && sample.MosC >= p.MosTripC)
                return Finish(decision, now, fixedMode ? "unsustainable_mos_overtemp" : "aborted_mos_overtemp", "驱动 MOS 温度达到中止阈值");
            if (p.NtcRole == "monitor" && !freshNtc)
                return Finish(decision, now, "aborted_stale_ntc", "外接 NTC 反馈无效或超龄");
            if (p.NtcRole == "monitor" && sample.NtcC >= p.NtcTripC)
                return Finish(decision, now, "aborted_ntc_overtemp", "外接 NTC 温度达到中止阈值");

            if (ntcAmbient != usingNtcAmbient)
            {
                usingNtcAmbient = ntcAmbient;
                ResetTrend();
            }
            double window = phase == SeekCurrent ? seekWindowS :
                phase == VerifyHold ? Math.Min(p.WindowS, p.VerifyS) : p.WindowS;
            bool collect = double.IsNaN(lastSampleTime) || now - lastSampleTime >= Math.Min(.5, window / 10) - 1e-8;
            if (!hasMos)
            {
                if (mosTrend.Count > 0) mosTrend.Clear();
                if (mosPredictionTrend.Count > 0) mosPredictionTrend.Clear();
            }
            if (collect)
            {
                lastSampleTime = now;
                rate.Add(now, sample.CoilC, sample.CoilC, RateWindowS);
                trend.Add(now, decision.DeltaTC, sample.CoilC, window, sample.TorqueNm, Math.Abs(sample.ActualCurrentA),
                    sample.MosC, Math.Abs(command));
                if (hasMos)
                    mosTrend.Add(now, sample.MosC - ambient, sample.MosC, window);
                if (phase == PreHeat || phase == SeekCurrent)
                {
                    coilPredictionTrend.Add(now, sample.CoilC, sample.CoilC, PredictionWindowS);
                    if (hasMos)
                        mosPredictionTrend.Add(now, sample.MosC, sample.MosC, PredictionWindowS);
                }
            }
            DescribeTrend(decision);
            double rateCPerMin = rate.Covers(RateWindowS) ? rate.SlopePerS * 60 : 0;
            if (phase != PreHeat && sample.CoilC > 70 && rateCPerMin > p.MaxRateCPerMin)
                return Finish(decision, now, "aborted_rate", "温升速率超过设定上限");

            if (!rotary && Math.Abs(command) >= 1 && (sample.CoilC > 75 || phase == VerifyHold) &&
                Math.Abs(sample.ActualCurrentA) < .92 * Math.Abs(command))
            {
                if (double.IsNaN(derateStart)) derateStart = now;
                if (now - derateStart >= p.DerateHoldS)
                {
                    decision.Derated = true;
                    return Finish(decision, now, fixedMode ? "unsustainable_derating" : "aborted_derating", "相电流反馈持续低于给定的 92%，触发驱动降额");
                }
                stableSince = double.NaN;
            }
            else derateStart = double.NaN;
            if (Frozen(now, sample.CoilC, rotary ? Math.Abs(sample.ActualCurrentA) : Math.Abs(command)))
                return Finish(decision, now, "aborted_frozen_sensor", "持续通电后线圈温度未变化 0.5°C，疑似传感器冻结");
            if (now >= p.MaxRunS)
                return Finish(decision, now, "aborted_timeout", "达到设定最长试验时长");

            if (fixedMode) FixedStep(decision, now, dt, hasMos);
            else
            {
                TargetStep(decision, sample, now, dt, collect);
                decision.Phase = phase;
                decision.FitSinceS = fitSince;
            }
            decision.CommandA = rotary ? 0 : command;
            decision.CommandLoad = rotary ? command : 0;
            decision.StableSinceS = stableSince;
            return decision;
        }

        bool Frozen(double now, double coil, double current)
        {
            if (p.FreezeS == 0 || !(current >= 1.5))
            {
                energizedSince = double.NaN;
                warmedSinceEnergized = false;
                return false;
            }
            if (double.IsNaN(energizedSince)) { energizedSince = now; energizedMin = energizedMax = coil; }
            // A genuine quantized plateau can stay on one code for minutes after a response is established.
            energizedMin = Math.Min(energizedMin, coil);
            energizedMax = Math.Max(energizedMax, coil);
            warmedSinceEnergized |= energizedMax - energizedMin >= .5;
            return !warmedSinceEnergized && now - energizedSince >= p.FreezeS;
        }

        void DescribeTrend(ThermalDecision d)
        {
            d.MosSlopeKPerH = mosTrend.SlopePerS * 3600;
            if (trend.Count < 2) return;
            d.SlopeKPerH = trend.SlopePerS * 3600;
            d.WindowStartS = trend.First.Time;
            d.WindowStartDeltaTC = trend.First.Temp;
            d.WindowChangeC = trend.Last.Temp - trend.First.Temp;
        }

        void ResetTrend()
        {
            trend.Clear();
            mosTrend.Clear();
            stableSince = double.NaN;
            lastSampleTime = double.NaN;
            seekWindowStable = false;
        }

        void FixedStep(ThermalDecision d, double now, double dt, bool hasMos)
        {
            bool holding = Math.Abs(command - fixedCommand) <= .00001;
            double next = Slew(fixedCommand, dt);
            if (!holding && next == fixedCommand) ResetTrend();
            command = next;
            if (!holding) return;
            if (Stable(now, double.IsNaN(derateStart) && TemperaturesSteady(d, hasMos), p.HoldStableS))
            {
                Equilibrium(d);
                Finish(d, now, "measured_equilibrium", "净温升斜率达到国标热平衡判据");
            }
        }

        bool TemperaturesSteady(ThermalDecision d, bool hasMos)
        {
            return trend.Covers(p.WindowS) && (!hasMos || mosTrend.Covers(p.WindowS)) && SlopesInRange(d,hasMos);
        }

        bool SlopesInRange(ThermalDecision d,bool hasMos)
        {
            return Math.Abs(d.SlopeKPerH)<=p.SlopeLimitKPerH &&
                (!hasMos || Math.Abs(d.MosSlopeKPerH)<=p.SlopeLimitKPerH);
        }

        bool Stable(double now, bool qualifies, double duration)
        {
            if (!qualifies) { stableSince = double.NaN; return false; }
            if (double.IsNaN(stableSince)) stableSince = now;
            return now - stableSince >= duration;
        }

        void Equilibrium(ThermalDecision d)
        {
            double sustainedCommand = phase == VerifyHold ? lockedCommand : fixedCommand;
            d.EquilibriumCurrentA = rotary ? trend.MeanActualCurrent : sustainedCommand;
            if (rotary) d.EquilibriumLoadNm = sustainedCommand;
            d.EquilibriumTorqueNm = trend.MeanTorque;
            d.EquilibriumCoilC = trend.MeanCoil;
            d.EquilibriumMosC = mosTrend.Count > 0 ? mosTrend.MeanCoil : double.NaN;
            d.EquilibriumDeltaC = trend.MeanTemp;
        }

        void TargetStep(ThermalDecision d, ThermalObservation s, double now, double dt, bool collect)
        {
            bool hasMos = Finite(s.MosC);
            double margin = TemperatureMargin(s.CoilC, s.MosC);
            if (phase == VerifyHold)
            {
                VerifyStep(d, s, now, hasMos, margin);
                return;
            }

            double alpha = 1 - Math.Exp(-dt / FilterTauS);
            filteredCoil += (s.CoilC - filteredCoil) * alpha;
            filteredMos = hasMos && Finite(filteredMos) ? filteredMos + (s.MosC - filteredMos) * alpha : s.MosC;
            double coilSlopeCps = WarmingSlope(coilPredictionTrend, s.CoilC, filteredCoil);
            double mosSlopeCps = hasMos ? WarmingSlope(mosPredictionTrend, s.MosC, filteredMos) : 0;
            double coilLead = Math.Min(MaxPredictionLeadC, PredictionLeadS * coilSlopeCps);
            double mosLead = Math.Min(MaxPredictionLeadC, PredictionLeadS * mosSlopeCps);
            double predictedMargin = TemperatureMargin(filteredCoil + coilLead, filteredMos + mosLead);
            double error = Math.Sign(predictedMargin) * Math.Max(0, Math.Abs(predictedMargin) - DeadbandC);
            if (phase == PreHeat)
            {
                if (margin > p.ApproachMarginC)
                {
                    double nominal = Math.Min(maxCommand, ratedCommand * p.PreheatFactor);
                    extendingPreheat |= command == nominal && TemperaturesSteady(d, hasMos);
                    // When nominal preheat plateaus below the threshold, ramp toward the configured maximum
                    // over one observation window. The thermal threshold still governs the phase transition.
                    double risePerS = (maxCommand - nominal) / p.WindowS;
                    double target = extendingPreheat ? Math.Min(maxCommand, command + risePerS * dt) : nominal;
                    command = Slew(target, dt);
                    return;
                }
                phase = SeekCurrent;
                integral = Math.Max(0, Math.Min(command, ratedCommand) - Math.Max(0, Proportional(error, margin)));
                command = Pi(dt, error, margin);
                StartFit(now);
                rate.Clear();
                ResetTrend();
                return;
            }

            if (collect) seekWindowStable = SeekWindowStable(hasMos);
            // A narrow temperature range can still be steadily rising, particularly
            // with quantized readings. Use the selected slope criterion before locking too.
            if (Stable(now, double.IsNaN(derateStart) && seekWindowStable && SlopesInRange(d,hasMos) &&
                (!hasMos || mosTrend.Covers(seekWindowS)) && Math.Abs(margin) <= VerifyToleranceC,
                Math.Min(30, p.HoldStableS)))
            {
                lockedCommand = command;
                phase = VerifyHold;
                fitSince = double.NaN;
                verifyStart = now;
                ResetTrend();
                stableSince = verifyStart;
                return;
            }
            command = Pi(dt, error, margin);
            if (Math.Abs(command - fitCommand) > fitCommand * FitCommandFraction) StartFit(now);
        }

        void VerifyStep(ThermalDecision d, ThermalObservation s, double now, bool hasMos, double margin)
        {
            command = lockedCommand;
            stableSince = verifyStart;
            verifyAboveTarget |= margin < -VerifyToleranceC;
            double window = Math.Min(p.WindowS, p.VerifyS);
            if (now - verifyStart < p.VerifyS || !trend.Covers(window) || (hasMos && !mosTrend.Covers(window))) return;
            if (!double.IsNaN(derateStart)) return;
            bool coilReached = s.CoilC >= p.TargetTempC - VerifyToleranceC;
            bool mosReached = hasMos && s.MosC >= p.MosLimitC - VerifyToleranceC;
            if (verifyAboveTarget)
                Finish(d, now, "verification_failed", verification + "过程中超过控温目标 1.5°C");
            else if (!SlopesInRange(d,hasMos))
                Finish(d, now, "verification_failed", "开环" + verification + "的净温升斜率超限");
            else if (!coilReached && !mosReached)
                Finish(d, now, "verification_failed", verification + "结束时线圈和驱动 MOS 均未达到各自控温目标");
            else
            {
                Equilibrium(d);
                bool mosLimited = mosReached && (!coilReached || p.MosLimitC - s.MosC < p.TargetTempC - s.CoilC);
                Finish(d, now, "target_temp_equilibrium", mosLimited
                    ? "驱动 MOS 限温主导热平衡，" + verification + "达标"
                    : "线圈目标温度主导热平衡，" + verification + "达标");
            }
        }

        static double WarmingSlope(Window window, double currentTemp, double filteredTemp)
        {
            if (!window.Covers(4) || currentTemp < filteredTemp - .1) return 0;
            return Math.Max(0, window.SlopePerS);
        }

        void StartFit(double now)
        {
            fitSince = now;
            fitCommand = command;
        }

        bool SeekWindowStable(bool hasMos)
        {
            if (!trend.Covers(seekWindowS)) return false;

            double lowCmd = double.PositiveInfinity, highCmd = 0;
            double minCoil = double.PositiveInfinity, maxCoil = double.NegativeInfinity;
            double minMos = double.PositiveInfinity, maxMos = double.NegativeInfinity;
            foreach (var point in trend.Points)
            {
                if (Math.Abs(TemperatureMargin(point.Coil, point.Mos)) > VerifyToleranceC) return false;
                lowCmd = Math.Min(lowCmd, point.Command);
                highCmd = Math.Max(highCmd, point.Command);
                minCoil = Math.Min(minCoil, point.Coil);
                maxCoil = Math.Max(maxCoil, point.Coil);
                if (Finite(point.Mos))
                {
                    minMos = Math.Min(minMos, point.Mos);
                    maxMos = Math.Max(maxMos, point.Mos);
                }
            }
            double meanCommand = trend.MeanCommand;
            return meanCommand > 0 && highCmd - lowCmd <= Math.Max(.05, meanCommand * .02) &&
                maxCoil - minCoil <= 1 && (!hasMos || maxMos - minMos <= 1);
        }

        double Proportional(double error, double actualMargin)
        {
            return (error < 0 && actualMargin <= 8 ? 2 : 1) * p.Kp * error;
        }

        double TemperatureMargin(double coil, double mos)
        {
            double coilMargin = p.TargetTempC - coil;
            return Finite(mos) ? Math.Min(coilMargin, p.MosLimitC - mos) : coilMargin;
        }

        double Pi(double dt, double error, double actualMargin)
        {
            double proportional = Proportional(error, actualMargin);
            if (error < 0)
            {
                bool nearOrAboveTarget = actualMargin <= 8;
                double kiScale = nearOrAboveTarget ? 2 : 1;
                double rollback = nearOrAboveTarget
                    ? Math.Max(0, integral - command) * (1 - Math.Exp(-dt * .8)) : 0;
                integral = Math.Max(0, integral + kiScale * p.Ki * error * dt - rollback);
                return Slew(Clamp(integral + proportional, 0, maxCommand), dt);
            }
            double nextIntegral = integral + p.Ki * error * dt;
            double requested = nextIntegral + proportional;
            double next = Slew(Clamp(requested, 0, maxCommand), dt);
            // Suppress positive integration while the output is capped or ramping up.
            if (error > 0 && requested > next) return Slew(Clamp(integral + proportional, 0, maxCommand), dt);
            integral = nextIntegral;
            return next;
        }

        double Slew(double target, double dt)
        {
            double step = slewPerS * dt;
            return Clamp(target, command - step, command + step);
        }

        ThermalDecision Finish(ThermalDecision decision, double now, string code, string reason)
        {
            command = decision.CommandA = decision.CommandLoad = 0;
            decision.Conclusion = code;
            decision.Reason = reason;
            decision.HeatTimeS = now;
            decision.StableSinceS = stableSince;
            decision.Finished = true;
            final = decision;
            return decision;
        }

        sealed class Window
        {
            internal struct Point { public double Time, Temp, Coil, Mos, Command, Torque, ActualCurrent; }
            readonly Queue<Point> points = new Queue<Point>();
            double t, y, tt, ty, c, commandSum, torqueSum, actualCurrentSum;
            int torqueCount, actualCurrentCount;
            Point? preceding;
            internal int Count { get { return points.Count; } }
            internal IEnumerable<Point> Points { get { return points; } }
            internal Point First { get { return points.Peek(); } }
            internal Point Last { get; private set; }
            internal double MeanTemp { get { return y / Count; } }
            internal double MeanCoil { get { return c / Count; } }
            internal double MeanCommand { get { return commandSum / Count; } }
            internal double MeanTorque { get { return torqueCount > 0 ? torqueSum / torqueCount : double.NaN; } }
            internal double MeanActualCurrent { get { return actualCurrentCount > 0 ? actualCurrentSum / actualCurrentCount : double.NaN; } }
            internal bool Covers(double duration)
            {
                return Count >= 3 && Last.Time - (preceding ?? First).Time >= duration - 1e-8;
            }
            internal double SlopePerS
            {
                get
                {
                    double den = Count * tt - t * t;
                    return Count >= 2 && den > 0 ? (Count * ty - t * y) / den : double.NaN;
                }
            }
            internal void Add(double time, double temp, double coil, double duration,
                double torque = double.NaN, double actualCurrent = double.NaN,
                double mos = double.NaN, double command = 0)
            {
                Last = new Point { Time = time, Temp = temp, Coil = coil,
                    Mos = mos, Command = command, Torque = torque, ActualCurrent = actualCurrent };
                points.Enqueue(Last);
                Accumulate(Last, 1);
                while (First.Time < time - duration - 1e-8)
                {
                    preceding = points.Dequeue();
                    Accumulate(preceding.Value, -1);
                }
            }
            void Accumulate(Point point, int sign)
            {
                t += sign * point.Time;
                y += sign * point.Temp;
                tt += sign * point.Time * point.Time;
                ty += sign * point.Time * point.Temp;
                c += sign * point.Coil;
                commandSum += sign * point.Command;
                if (Finite(point.Torque))
                {
                    torqueCount += sign;
                    torqueSum = torqueCount == 0 ? 0 : torqueSum + sign * point.Torque;
                }
                if (Finite(point.ActualCurrent))
                {
                    actualCurrentCount += sign;
                    actualCurrentSum = actualCurrentCount == 0 ? 0 : actualCurrentSum + sign * point.ActualCurrent;
                }
            }
            internal void Clear()
            {
                points.Clear();
                preceding = null;
                t = y = tt = ty = c = commandSum = torqueSum = actualCurrentSum = 0;
                torqueCount = actualCurrentCount = 0;
            }
        }
    }
}
