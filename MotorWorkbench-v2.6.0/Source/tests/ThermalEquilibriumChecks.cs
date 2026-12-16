using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class ThermalEquilibriumChecks
    {
        const string CsvColumns = "time_s,phase,cmd_current_a,actual_current_a,torque_nm,speed_rpm,angle_deg,coil_c,mos_c,ntc_c,ambient_c,delta_t_c,slope_k_per_h,pred_eq_c,pred_r2,brake_mv,bus_v,bus_a,derated";
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly string[] TargetPhases = { "PreHeat", "SeekCurrent", "VerifyHold" };

        internal static void Run()
        {
            CheckFixedWindow();
            CheckProtection();
            CheckDualTemperature();
            CheckMosFirstVerification();
            CheckTargetTemperatureLanding();
            CheckQuantizedPlateau();
            CheckPreflight();
            CheckOptionalTorque();
            CheckCancelledRun();
            CheckVirtualRuns();
        }

        static void CheckFixedWindow()
        {
            var settings = new ThermalEquilibriumSettings {
                CurrentA = 2, WindowS = 20, HoldStableS = 3, SlewAps = 10, FreezeS = 0
            };
            var controller = new ThermalEquilibriumController(settings);
            double actual = 0;
            ThermalDecision decision = null;
            for (int t = 0; t <= 25; t++)
            {
                decision = controller.Update(Observation(t, 50, actual));
                Require(decision.Phase == "FixedCurrent", "mode A has one constant-current stage");
                if (t < 25) Require(!decision.Finished, "mode A waits for the observation window and confirmation hold");
                actual = decision.CommandA;
            }
            StopsAs(decision, "measured_equilibrium");
            Require(double.IsNaN(decision.MosSlopeKPerH), "missing MOS permits measured coil-only equilibrium");
            Console.WriteLine("PASS thermal fixed-current observation window and confirmation hold");
        }

        static ThermalObservation Observation(double t, double coil, double actual, double mos = double.NaN)
        {
            return new ThermalObservation { TimeS = t, CoilC = coil, MosC = mos, NtcC = 25, ActualCurrentA = actual };
        }

        static void CheckDualTemperature()
        {
            var settings = new ThermalEquilibriumSettings { CurrentA = 2, SlewAps = 10, FreezeS = 0,
                WindowS = 20, HoldStableS = 3, VerifyS = 20 };
            var controller = new ThermalEquilibriumController(settings);
            StopsAs(controller.Update(Observation(0, 50, 0, 93)), "unsustainable_mos_overtemp");
            controller = new ThermalEquilibriumController(settings);
            double current = 0;
            ThermalDecision decision = null;
            for (int t = 0; t <= 65; t++)
            {
                decision = controller.Update(Observation(t, 50, current, 35 + Math.Min(30, t) * .1));
                if (t == 30) Require(!decision.Finished && Math.Abs(decision.SlopeKPerH) < 1e-8 && decision.MosSlopeKPerH > 300,
                    "mode A waits while the coil is stable and MOS is warming");
                if (decision.Finished) break;
                current = decision.CommandA;
            }
            Require(decision.Conclusion == "measured_equilibrium", "mode A confirms once both temperatures are stable");
            Near(decision.EquilibriumMosC, 38, .05, "measured equilibrium MOS");
            Require(Math.Abs(decision.MosSlopeKPerH) <= settings.SlopeLimitKPerH, "measured MOS slope meets the limit");

            settings.Mode = "target-temp";
            controller = new ThermalEquilibriumController(settings);
            StopsAs(controller.Update(Observation(0, 50, 0, 93)), "aborted_mos_overtemp");
            controller = new ThermalEquilibriumController(settings);
            current = 0;
            int? verifyAt = null;
            for (int t = 0; t < 400; t++)
            {
                double mos = t < 5 ? 65 : verifyAt.HasValue ? 90 + .025 * (t - verifyAt.Value) : 90;
                decision = controller.Update(Observation(t, 76, current, mos));
                if (decision.Finished) break;
                if (decision.Phase == "VerifyHold" && !verifyAt.HasValue) verifyAt = t;
                current = decision.CommandA;
            }
            Require(verifyAt.HasValue && decision.Conclusion == "verification_failed" && decision.MosSlopeKPerH > 50 &&
                Math.Abs(decision.SlopeKPerH) < 1e-8, "mode B locks on MOS alone and rejects excess MOS slope during verification");
            Console.WriteLine("PASS thermal dual temperature trips, mode A stability and mode B MOS-limited verification");
        }

        static void CheckMosFirstVerification()
        {
            var settings = new ThermalEquilibriumSettings { Mode = "target-temp", FreezeS = 0, SlewAps = 10,
                WindowS = 20, HoldStableS = 3, VerifyS = 35, MaxRateCPerMin = 100 };
            var controller = new ThermalEquilibriumController(settings);
            var decision = controller.Update(Observation(0, 78, 0, 65));
            decision = controller.Update(Observation(1, 78, decision.CommandA, 77.5));
            Require(decision.Phase == "PreHeat" && !decision.Finished, "mode B preheats below both approach thresholds");
            Near(decision.CommandA, 5.75, .001, "mode B preheat uses rated current times the preheat factor");
            decision = controller.Update(Observation(2, 78, decision.CommandA, 78));
            Require(decision.Phase == "SeekCurrent" && !decision.Finished,
                "MOS reaching its configured approach threshold immediately starts predictive PI");
            Near(decision.CommandA, settings.StartCurrentA, .05, "the handoff returns to rated current with a small PI correction");
            bool verify = false;
            for (int t = 3; t < 400 && !decision.Finished; t++)
            {
                double mos = Math.Min(90, 78 + .1 * (t - 2));
                decision = controller.Update(Observation(t, 78, decision.CommandA, mos));
                verify |= decision.Phase == "VerifyHold";
            }
            Require(verify, "mode B verified a current limited by MOS");
            StopsAs(decision, "target_temp_equilibrium");
            Require(decision.Reason.Contains("驱动 MOS 限温主导热平衡"), "verification identifies the MOS constraint");
            Near(decision.EquilibriumCoilC, 78, .01, "coil stays below its target");
            Near(decision.EquilibriumMosC, 90, .01, "MOS reaches its own verification target");
            Require(Math.Abs(decision.SlopeKPerH) <= settings.SlopeLimitKPerH &&
                Math.Abs(decision.MosSlopeKPerH) <= settings.SlopeLimitKPerH, "both verification slopes qualify");

            controller = new ThermalEquilibriumController(settings);
            decision = controller.Update(Observation(0, 72, 0, 65));
            for (int t = 1; t < 400 && !decision.Finished; t++)
            {
                double actual = decision.Phase == "VerifyHold" ? .8 * decision.CommandA : decision.CommandA;
                double mos = Math.Min(90, 65 + .1 * Math.Max(0, t - 4));
                decision = controller.Update(Observation(t, 72, actual, mos));
            }
            StopsAs(decision, "aborted_derating");
            Require(decision.Derated, "MOS-limited verification detects derating even when the coil is below 75°C");

            controller = new ThermalEquilibriumController(settings);
            decision = controller.Update(Observation(0, 72, 0, 65));
            int? verifyAt = null;
            for (int t = 1; t < 400 && !decision.Finished; t++)
            {
                double mos = verifyAt.HasValue ? 88 : Math.Min(90, 65 + .1 * Math.Max(0, t - 4));
                decision = controller.Update(Observation(t, 72, decision.CommandA, mos));
                if (decision.Phase == "VerifyHold" && !verifyAt.HasValue) verifyAt = t;
            }
            StopsAs(decision, "verification_failed");
            Require(verifyAt.HasValue && decision.Phase == "VerifyHold" && decision.HeatTimeS - verifyAt.Value >= settings.VerifyS &&
                decision.Reason.Contains("未达到"), "verification completes its locked hold and rejects a stable MOS below target");
            Console.WriteLine("PASS thermal MOS-first threshold and dual-temperature verification");
        }

        static void CheckTargetTemperatureLanding()
        {
            var p = new ThermalEquilibriumSettings {
                Mode = "target-temp", TargetTempC = 80, StartCurrentA = 8.8, MaxCurrentA = 11,
                WindowS = 1800, HoldStableS = 120, VerifyS = 120, FreezeS = 0, MaxRateCPerMin = 100
            };
            var controller = new ThermalEquilibriumController(p);
            double coil = 54, peak = coil, applied = 0;
            var phases = new List<string>();
            ThermalDecision decision = null;
            int seekSince = -1, verifySince = -1;
            double locked = double.NaN;
            for (int t = 0; t <= 2300; t++)
            {
                double rounded = Math.Round(coil * 2) / 2;
                decision = controller.Update(Observation(t, rounded, applied));
                if (phases.Count == 0 || phases.Last() != decision.Phase)
                {
                    if (decision.Phase == "SeekCurrent")
                    {
                        seekSince = t;
                        Near(rounded, p.TargetTempC - p.ApproachMarginC, .001,
                            "rising coil starts predictive braking at the configured threshold");
                        Near(decision.FitSinceS, t, 1e-8, "prediction begins at the start of SeekCurrent");
                    }
                    if (decision.Phase == "VerifyHold")
                    {
                        verifySince = t;
                        locked = decision.CommandA;
                        Require(double.IsNaN(decision.FitSinceS) && decision.StableSinceS == t,
                            "entering VerifyHold ends the seek fit and starts the verification clock");
                    }
                    phases.Add(decision.Phase);
                }
                if (rounded < p.TargetTempC - p.ApproachMarginC && seekSince < 0)
                    Require(decision.Phase == "PreHeat", "the controller preheats above the configured temperature margin");
                if (decision.Finished) break;
                if (verifySince >= 0) Near(decision.CommandA, locked, 1e-8, "hot-start verification holds the lock-in current");
                applied = decision.CommandA;
                coil += (25 + 1.25 * applied * applied - coil) * (1 - Math.Exp(-1.0 / 180));
                peak = Math.Max(peak, coil);
            }
            Require(phases.SequenceEqual(TargetPhases),
                "hot-start phase sequence: " + string.Join(", ", phases));
            Require(verifySince - seekSince >= 210 && verifySince - seekSince < p.WindowS,
                "hot-start locks after the short window and confirmation before the 1800 s full window: " + (verifySince - seekSince));
            Require(peak <= 80.5, "hot-start peak exceeds 80.5°C: " + peak);
            StopsAs(decision, "target_temp_equilibrium");

            controller = new ThermalEquilibriumController(p);
            decision = controller.Update(Observation(0, 77, 0, 70));
            Require(decision.Phase == "SeekCurrent" && decision.CommandA == 0,
                "warm restart inside the approach margin starts braking without raising current");
            p.ApproachMarginC = 6;
            controller = new ThermalEquilibriumController(p);
            decision = controller.Update(Observation(0, 73.5, 0));
            Require(decision.Phase == "PreHeat", "changing the approach setting changes the transition threshold");
            decision = controller.Update(Observation(1, 74, decision.CommandA));
            Require(decision.Phase == "SeekCurrent", "the user-set threshold is inclusive");

            // Fast-heating real-motor regression: target 60°C, 10 A preheat (~2.3°C/s) must not crash current to 0 A at 48°C.
            var fastP = new ThermalEquilibriumSettings {
                Mode = "target-temp", TargetTempC = 60, StartCurrentA = 8.8, MaxCurrentA = 10,
                ApproachMarginC = 12, WindowS = 120, HoldStableS = 20, VerifyS = 1800, FreezeS = 0, MaxRateCPerMin = 200
            };
            controller = new ThermalEquilibriumController(fastP);
            double fastCoil = 22, fastApplied = 0, minApproachCommand = double.PositiveInfinity, fastPeak = fastCoil;
            bool reachedPreheatCommand = false;
            phases.Clear();
            for (int t = 0; t <= 3600; t++)
            {
                double rounded = Math.Round(fastCoil * 2) / 2;
                decision = controller.Update(Observation(t, rounded, fastApplied));
                if (phases.Count == 0 || phases.Last() != decision.Phase)
                {
                    if (decision.Phase == "SeekCurrent")
                    {
                        Near(fastApplied, 10, 1e-8, "fast-heating preheat reaches 10 A at handoff");
                        Near((22 + 1.15 * fastApplied * fastApplied - fastCoil) * (1 - Math.Exp(-1.0 / 38)),
                            2.3, .15, "fast-heating rate at handoff");
                    }
                    phases.Add(decision.Phase);
                }
                if (decision.Finished) break;
                if (decision.Phase == "PreHeat") reachedPreheatCommand |= decision.CommandA == 10;
                else
                {
                    minApproachCommand = Math.Min(minApproachCommand, decision.CommandA);
                    Require(Math.Abs(decision.CommandA - fastApplied) <= 1.21, "fast-heating current lands smoothly");
                }
                fastApplied = decision.CommandA;
                fastCoil += (22 + 1.15 * fastApplied * fastApplied - fastCoil) * (1 - Math.Exp(-1.0 / 38));
                fastPeak = Math.Max(fastPeak, fastCoil);
            }
            Require(phases.SequenceEqual(TargetPhases), "fast-heating phase sequence: " + string.Join(", ", phases));
            Require(reachedPreheatCommand && minApproachCommand >= 3.0, "fast-heating preheats at 10 A and holds above 3 A through verification, min " + minApproachCommand);
            Require(fastPeak <= 60.8, "fast-heating peak exceeds 60.8°C: " + fastPeak);
            StopsAs(decision, "target_temp_equilibrium");
            Console.WriteLine("PASS thermal 54°C hot start (peak {0:F2}°C, SeekCurrent {1} s), fast-heating 60°C handoff (min {2:F2} A, peak {3:F2}°C)",
                peak, verifySince - seekSince, minApproachCommand, fastPeak);
        }

        static void CheckQuantizedPlateau()
        {
            const int plateauAt = 100, qualificationS = 180, confirmationS = 30;
            const int verifyS = 1800;
            foreach (string workMode in new[] { "stall", "rotary" })
            {
                bool rotary = workMode == "rotary";
                var settings = new ThermalEquilibriumSettings {
                    Mode = "target-temp", WorkMode = workMode, TargetTempC = 80,
                    StartCurrentA = 8.15, StartTorqueNm = 8.15, MaxCurrentA = 10,
                    WindowS = 1800, HoldStableS = 120, VerifyS = verifyS
                };
                var controller = new ThermalEquilibriumController(settings);
                ThermalDecision decision = null;
                int verifySince = -1;
                double command = 0, locked = double.NaN;
                var phases = new List<string>();
                for (int t = 0; t <= plateauAt + qualificationS + confirmationS + verifyS + 20; t++)
                {
                    double coil = t < plateauAt ? Math.Min(78, 60 + Math.Floor(t * .4) / 2) : 79;
                    var sample = Observation(t, coil, rotary ? 7.2 : command, 76);
                    sample.SpeedRpm = rotary ? 50 : 0;
                    decision = controller.Update(sample);
                    if (phases.Count == 0 || phases.Last() != decision.Phase) phases.Add(decision.Phase);
                    if (decision.Finished) break;
                    command = rotary ? decision.CommandLoad : decision.CommandA;
                    if (decision.Phase != "VerifyHold") continue;
                    if (verifySince < 0)
                    {
                        verifySince = t;
                        locked = command;
                        Require(locked > 0 && decision.StableSinceS == t, workMode + " locks a positive command and records verification start");
                    }
                    Near(command, locked, 1e-8, workMode + " keeps its command fixed during the 79°C plateau");
                }
                Require(phases.SequenceEqual(TargetPhases), workMode + " plateau phase sequence: " + string.Join(", ", phases));
                Require(verifySince >= plateauAt + qualificationS + confirmationS &&
                    verifySince <= plateauAt + qualificationS + confirmationS + 30, workMode + " locks promptly on the plateau: " + verifySince);
                Near(locked, 7.2, .2, workMode + " locks near the observed operating command");
                StopsAs(decision, "target_temp_equilibrium");
                Require(decision.HeatTimeS - verifySince >= verifyS, workMode + " verifies for all 1800 s");
                Near(decision.EquilibriumCoilC, 79, 1e-8, workMode + " verifies one degree below the target");
                Near(decision.SlopeKPerH, 0, 1e-8, workMode + " verifies a flat coil temperature");
                Near(decision.MosSlopeKPerH, 0, 1e-8, workMode + " verifies a flat MOS temperature");
                Console.WriteLine("PASS thermal {0} 79°C quantized plateau locks {1:F2} {2} after {3} s and verifies for {4} s",
                    workMode, locked, rotary ? "N·m" : "A", verifySince - plateauAt, decision.HeatTimeS - verifySince);
            }
        }

        static void CheckProtection()
        {
            var settings = new ThermalEquilibriumSettings {
                CurrentA = 3, SlewAps = 10, DerateHoldS = 3, SlipRpm = 2, SlipDeg = .1,
                AgeMs = 250, FreezeS = 4, WindowS = 60
            };
            var ctrl = new ThermalEquilibriumController(settings);
            ctrl.Update(Observation(0, 80, 0));
            ctrl.Update(Observation(1, 80, 0));
            for (int t = 2; t < 5; t++)
                Require(!ctrl.Update(Observation(t, 80.5, 2)).Finished, "brief current deficit is not sustained derating");
            var derated = ctrl.Update(Observation(5, 81, 2));
            Require(derated.Derated, "sustained current deficit is marked as derating");
            StopsAs(derated, "unsustainable_derating");

            ctrl = new ThermalEquilibriumController(settings);
            var locked = Observation(0, 60, 0);
            locked.AngleDeg = 110;
            ctrl.Update(locked);
            var shifted = Observation(1, 60, 0);
            shifted.AngleDeg = 110.2;
            StopsAs(ctrl.Update(shifted), "aborted_slip");
            ctrl = new ThermalEquilibriumController(settings);
            ctrl.Update(locked);
            var spinning = Observation(1, 60, 0);
            spinning.AngleDeg = 110;
            spinning.SpeedRpm = -3;
            StopsAs(ctrl.Update(spinning), "aborted_slip");

            ctrl = new ThermalEquilibriumController(settings);
            ctrl.Update(Observation(0, 60, 0));
            var stale = Observation(1, 60, 0);
            stale.MotorAgeMs = 251;
            StopsAs(ctrl.Update(stale), "aborted_stale_motor");
            ctrl = new ThermalEquilibriumController(settings);
            ctrl.Update(Observation(0, 60, 0));
            ctrl.Update(Observation(1, 60, 0));
            ThermalDecision frozen = null;
            for (int t = 2; t <= 7; t++)
            {
                frozen = ctrl.Update(Observation(t, 60, 3));
                if (frozen.Finished) break;
            }
            StopsAs(frozen, "aborted_frozen_sensor");

            settings.FreezeS = 0;
            ctrl = new ThermalEquilibriumController(settings);
            ctrl.Update(Observation(0, 68, 0));
            ThermalDecision rising = null;
            for (int t = 1; t <= 15; t++)
            {
                rising = ctrl.Update(Observation(t, 68 + t, 3));
                if (rising.Finished) break;
            }
            StopsAs(rising, "aborted_rate");

            settings.NtcRole = "ambient";
            ctrl = new ThermalEquilibriumController(settings);
            var ambient = Observation(0, 50, 0);
            ambient.NtcC = 30;
            var compensated = ctrl.Update(ambient);
            Near(compensated.DeltaTC, 20, .001, "ambient NTC compensation");
            ambient.TimeS = 1;
            ambient.NtcAgeMs = 251;
            var staleNtc = ctrl.Update(ambient);
            Require(staleNtc.Conclusion == "aborted_stale_ntc" ||
                Math.Abs(staleNtc.AmbientC - settings.AmbientC) < .001, "stale ambient NTC aborts or falls back");
            var hotNtc = Observation(0, 50, 0);
            hotNtc.NtcC = settings.NtcTripC;
            settings.NtcRole = "monitor";
            StopsAs(new ThermalEquilibriumController(settings).Update(hotNtc), "aborted_ntc_overtemp");
            var absentNtc = Observation(0, 50, 0);
            absentNtc.NtcC = double.NaN;
            absentNtc.NtcAgeMs = double.PositiveInfinity;
            StopsAs(new ThermalEquilibriumController(settings).Update(absentNtc), "aborted_stale_ntc");
            settings.NtcRole = "ignore";
            var ignoredNtc = new ThermalEquilibriumController(settings).Update(hotNtc);
            Require(!ignoredNtc.Finished && ignoredNtc.AmbientC == settings.AmbientC, "ignored NTC has no effect on trip or ambient");
            ctrl = new ThermalEquilibriumController(new ThermalEquilibriumSettings());
            Require(!ctrl.Update(absentNtc).Finished, "default accepts a disconnected NTC");
            var atSpeedLimit = absentNtc;
            atSpeedLimit.TimeS = 1;
            atSpeedLimit.AngleDeg = 21;
            atSpeedLimit.SpeedRpm = 10;
            Require(!ctrl.Update(atSpeedLimit).Finished, "default ignores position drift and allows the speed threshold");
            atSpeedLimit.TimeS = 2;
            atSpeedLimit.SpeedRpm = 10.1;
            Require(!ctrl.Update(atSpeedLimit).Finished,"default does not force a stop above 10 rpm");
            ctrl=new ThermalEquilibriumController(new ThermalEquilibriumSettings { SlipRpm=10 });
            ctrl.Update(absentNtc);
            StopsAs(ctrl.Update(atSpeedLimit), "aborted_slip");
            ctrl = new ThermalEquilibriumController(new ThermalEquilibriumSettings { SlipRpm = 0, SlipDeg = 0 });
            ctrl.Update(locked);
            spinning.AngleDeg = 300;
            Require(!ctrl.Update(spinning).Finished, "zero speed and angle thresholds allow movement during a stall test");
            Console.WriteLine("PASS thermal derating, rate, speed and angle slip, stale/frozen feedback and all NTC roles");
        }

        static void CheckPreflight()
        {
            var defaults = new ThermalEquilibriumSettings();
            Require(defaults.NtcRole == "ignore" && defaults.SlipDeg == 0 && defaults.SlipRpm == 0 &&
                defaults.MosLimitC == 90 && defaults.MosTripC == 93,
                "host defaults use optional external sensing and leave slip abort disabled");
            var initial = new ExperimentInput(Request(new Dictionary<string, object>()));
            Require(initial.Text("ntcRole") == "ignore" && initial.Number("slipDeg") == 0 && initial.Number("slipRpm") == 0 &&
                initial.Number("mosLimitC") == 90 && initial.Number("mosTripC") == 93,
                "built-in thermal package matches the host's optional-sensor defaults");
            Require(initial.Number("approachMarginC") == defaults.ApproachMarginC &&
                initial.Number("preheatFactor") == defaults.PreheatFactor && initial.Number("verifyS") == defaults.VerifyS,
                "thermal preheat and verification defaults agree with the package");
            using (var board = H723Connection.OpenVirtual(5, true))
            {
                var settings = board.ReadParams();
                var values = new Dictionary<string, object> { { "coilTripC", 102 } };
                try
                {
                    var review = ExperimentCommands.Compile(Request(values)).Review(board, settings);
                    Require(!review.allowed && string.Join(" ", review.errors).Contains("101.5"), "CAN saturation red line");
                }
                catch (ArgumentException error)
                {
                    Require(error.Message.Contains("101.5"), "explicit CAN saturation red line: " + error.Message);
                }

                values = new Dictionary<string, object> { { "mode", "target-temp" } };
                var run = ExperimentCommands.Compile(Request(values));
                settings.ProtectMask &= ~BoardProtectionMask.Overtemp;
                settings.MotorTripCentiC=9000;
                Require(run.Review(board,settings).allowed,"disabled board temperature bit does not reject plan");
                settings.ProtectMask |= BoardProtectionMask.Overtemp;
                settings.MotorTripCentiC = 9000;
                RequireThresholdConflict(run.Review(board, settings), "90");
                var fixedRun = ExperimentCommands.Compile(Request(new Dictionary<string, object>()));
                RequireThresholdNotice(fixedRun.Review(board, settings), "90");
                settings.MotorTripCentiC = 9500;
                RequireThresholdConflict(run.Review(board, settings), "95");
                settings.MotorTripCentiC = 10000;
                RequireThresholdNotice(run.Review(board, settings), "100");
                settings.MotorTripCentiC = 10500;
                Require(run.Review(board, settings).allowed, "board temperature threshold above both host thresholds passes preflight");
                settings.MotorLimitMilliA = 400000;
                run = ExperimentCommands.Compile(Request(new Dictionary<string, object> { { "currentA", 327.671 } }));
                Require(run.Review(board, settings).errors.Any(e => e.Contains("ENCOS") && e.Contains("327.67")),
                    "ENCOS symmetric phase-current limit applies independently of board rating");
                settings.DacLimitMilliV = 5000;
                run = ExperimentCommands.Compile(Request(new Dictionary<string, object>()));
                Require(run.Review(board, settings).errors.Any(e => e.Contains("OUT1") && e.Contains("5")),
                    "OUT1 effective configured limit");

                settings.CanReplyType = 1;
                settings.Type1SpeedRangeMradS = 10000;
                settings.MotorLimitMilliA = 22000;
                settings.ProtectMask &= ~BoardProtectionMask.Overload;
                settings.TripMilliNm = 10000;
                var rotary = new Dictionary<string, object> {
                    { "workMode", "rotary" }, { "speedRpm", -95.492 }, { "loadTorqueNm", 10 }
                };
                Require(ExperimentCommands.Compile(Request(rotary)).Review(board, settings).allowed,
                    "reverse rotation at the board speed and torque limits ignores the stall voltage");
                rotary["loadTorqueNm"]=10.1;
                Require(ExperimentCommands.Compile(Request(rotary)).Review(board,settings).allowed,"disabled overload bit");
                settings.ProtectMask |= BoardProtectionMask.Overload;
                rotary["loadTorqueNm"]=10;
                Require(!ExperimentCommands.Compile(Request(rotary)).Review(board,settings).allowed,"enabled equality trips");
                rotary["speedRpm"] = -95.493;
                rotary["loadTorqueNm"] = 10.1;
                rotary["rotaryCurrentLimitA"] = 22.1;
                var rotaryReview = ExperimentCommands.Compile(Request(rotary)).Review(board, settings);
                Require(!rotaryReview.allowed && rotaryReview.errors.Count == 3,
                    "effective board speed, current and torque limits all reject excess settings: " + string.Join(" ", rotaryReview.errors));
                settings.CanReplyType = 3;
                rotary["speedRpm"] = 250;
                rotary["loadTorqueNm"] = 8;
                rotary["rotaryCurrentLimitA"] = 20;
                Require(ExperimentCommands.Compile(Request(rotary)).Review(board, settings).allowed,
                    "type 3 speed feedback is independent of the type 1 measurement range");
                rotary["speedRpm"] = 0;
                Require(!ExperimentCommands.Compile(Request(rotary)).Review(board, settings).allowed,
                    "rotary speed cannot be zero");
            }
            Console.WriteLine("PASS thermal CAN saturation and board temperature conflict preflight");
        }

        static void RequireThresholdNotice(LimitReview review, string degrees)
        {
            Require(review.allowed && review.details.Any(e => e.Contains("板卡") && e.Contains(degrees) && e.Contains("101.5")),
                "board limit " + degrees + "°C below host trip is shown in review details: " + string.Join(" ", review.errors));
        }

        static void RequireThresholdConflict(LimitReview review, string degrees)
        {
            Require(!review.allowed && review.errors.Any(e => e.Contains("板卡") && e.Contains(degrees)),
                "explicit board temperature conflict at " + degrees + "°C: " + string.Join(" ", review.errors));
        }

        static void CheckOptionalTorque()
        {
            var allMissing = TorqueWindow(false);
            var partlyMissing = TorqueWindow(true);
            Require(double.IsNaN(allMissing.EquilibriumTorqueNm), "entirely missing torque stays missing at equilibrium");
            Near(partlyMissing.EquilibriumTorqueNm, -7, .001, "torque mean uses only valid points in the current window");

            var virtualBoard = new VirtualBoard(723, 5) { TorqueFeedbackEnabled = false };
            using (var board = H723Connection.OpenVirtual(virtualBoard, true))
            {
                var request = Request(new Dictionary<string, object>());
                request["simulate"] = false;
                var run = ExperimentCommands.Compile(request);
                var lease = new BoardActivityCoordinator().Acquire(board);
                var journal = new ModernRunJournal();
                string message = null;
                BoardStopResult stop;
                try { message = run.Run(lease, journal, "thermal-without-dyn200"); }
                finally
                {
                    stop = RunSupervisor.Finish(new object(), lease, message == null ? "热试验未完成" : null, run.Release,
                        (s, e) => {}, (s, e) => run.Finish(s, message, e, lease.Token));
                }
                Require(stop.Confirmed && !string.IsNullOrEmpty(run.Report), "missing DYN-200 still permits a confirmed stop and report: " + run.Summary);
                var samples = journal.Recorded();
                Require(samples.Length > 20 && samples.All(s => !s.torque.HasValue), "unavailable DYN-200 is blank in live measurement data");
                Require(samples.All(s => s.mosC.HasValue) && samples.Any(s => s.slopeCPerH.HasValue && s.slopeCPerH.Value > 2),
                    "live thermal data carries negotiated MOS temperatures and coil slope through the journal");
                var rows = File.ReadAllLines(Path.Combine(run.Folder, "measurement.csv"));
                Require(rows.Length > 20 && rows[0] == CsvColumns && rows.Skip(1).All(r => r.Split(',')[4] == ""),
                    "unavailable DYN-200 is blank in thermal measurement CSV");
                var metrics = Parse(File.ReadAllText(Path.Combine(run.Folder, "analysis", "metrics.json")));
                Require((string)metrics["conclusion"] == "measured_equilibrium" && (bool)metrics["gb755Passed"] &&
                    metrics["equilibriumTorqueNm"] == null && metrics["lastTorqueNm"] == null,
                    "report preserves thermal equilibrium with missing torque metrics: " + Json.Serialize(metrics));
            }
            Console.WriteLine("PASS thermal optional DYN-200 feedback, valid-only torque window, CSV and metrics");
        }

        static ThermalDecision TorqueWindow(bool withSomeTorque)
        {
            var ctrl = new ThermalEquilibriumController(new ThermalEquilibriumSettings { WindowS = 10, HoldStableS = 0 });
            double applied = 0;
            for (int t = 0; t <= 30; t++)
            {
                var sample = Observation(t, 65, applied);
                sample.TorqueNm = double.NaN;
                if (withSomeTorque && t < 5) sample.TorqueNm = 42;
                else if (withSomeTorque && t % 2 != 0) sample.TorqueNm = -7;
                var decision = ctrl.Update(sample);
                if (decision.Finished)
                {
                    Require(decision.Conclusion == "measured_equilibrium", "optional torque is independent of thermal equilibrium");
                    return decision;
                }
                applied = decision.CommandA;
            }
            throw new Exception("Thermal equilibrium: optional torque window did not settle");
        }

        static void CheckCancelledRun()
        {
            using (var board = H723Connection.OpenVirtual(5, false))
            using (var cancellation = new CancellationTokenSource())
            {
                var request = Request(new Dictionary<string, object> {
                    { "mode", "target-temp" }
                });
                request["simulate"] = false;
                var run = ExperimentCommands.Compile(request);
                var coordinator = new BoardActivityCoordinator();
                var lease = coordinator.Acquire(board);
                var journal = new ModernRunJournal();
                bool cancelled = false;
                BoardStopResult stop = null;
                using (cancellation.Token.Register(lease.Cancel))
                {
                    var worker = Task.Run(() =>
                    {
                        try { run.Run(lease, journal, "thermal-manual-stop"); }
                        catch (OperationCanceledException) { cancelled = true; }
                        finally
                        {
                            stop = RunSupervisor.Finish(new object(), lease, null, run.Release, (s, e) => {},
                                (s, e) => run.Finish(s, "试验已停止", e, lease.Token));
                        }
                    });
                    bool sampled = SpinWait.SpinUntil(() => journal.Count > 0 || worker.IsCompleted, 5000) && journal.Count > 0;
                    cancellation.Cancel();
                    Require(worker.Wait(10000), "manual stop completes report finalization");
                    Require(sampled && cancelled && stop.Confirmed && coordinator.Current == null,
                        "manual stop interrupts recorded measurements and confirms Idle before releasing the lease");
                }
                Require(run.Report == Path.Combine(run.Folder, "analysis", "report.html"), "manual stop publishes the report path");
                CheckCancelledArchive(run.Folder, journal.Count, "stall", "target-temp");
            }
            Console.WriteLine("PASS thermal manual cancellation, confirmed Idle, CSV, metrics and published HTML report");
        }

        static void CheckVirtualRuns()
        {
            using (var session = new ModernWorkbenchSession("test"))
            {
                string[][] rows;
                var fixedCurrent = RunPackage(session, new Dictionary<string, object>(), "measured_equilibrium", out rows);
                Require(rows.All(r => r[1] == "FixedCurrent"), "stall mode A uses a single measurement phase");
                Require(rows.Select(r => r[7]).Distinct().Count() > 30 && rows.All(r => Num(r[7]) * 2 == Math.Round(Num(r[7]) * 2)),
                    "virtual coil temperature spans many half-degree steps");
                Require(rows.Select(r => r[8]).Distinct().Count() > 30 && rows.All(r => Num(r[8]) * 2 == Math.Round(Num(r[8]) * 2)),
                    "virtual MOS temperature spans many half-degree steps");
                CheckEquilibrium(fixedCurrent, 4, 69.8, 10);
                Near(Number(fixedCurrent, "equilibriumMosC"), 65, 1, "virtual fixed-current measured MOS equilibrium");
                Console.WriteLine("PASS virtual fixed-current equilibrium with 0.5°C ENCOS quantization");

                var targetTemperature = RunPackage(session, new Dictionary<string, object> {
                    { "mode", "target-temp" }
                }, "target_temp_equilibrium", out rows);
                string[] phases = rows.Select(r => r[1]).Where(s => s != "Lock").Distinct().ToArray();
                Require(phases.SequenceEqual(TargetPhases),
                    "ordered target-temperature phases: " + string.Join(", ", phases));
                CheckEquilibrium(targetTemperature, 5, 95, 12.5);
                double lockedCurrent = Number(targetTemperature, "equilibriumCurrentA");
                Near(Number(targetTemperature, "equilibriumMosC"), 25 + 2.5 * lockedCurrent * lockedCurrent, .75,
                    "virtual coil-limited measured MOS equilibrium matches heating at the locked current");
                Require(((string)targetTemperature["reason"]).Contains("线圈目标温度主导热平衡"), "coil-limited report identifies the coil constraint");
                var verification = rows.Where(r => r[1] == "VerifyHold").ToArray();
                double started = Num(verification[0][0]), ended = Num(verification.Last()[0]);
                // The transition row records feedback for the previous setpoint, before sending the new lock.
                Require(ended - started >= 1800 && rows.Last()[1] == "VerifyHold" &&
                    verification.Skip(1).All(r => r[2] == verification[1][2]),
                    "locked current is held throughout open-loop verification");
                Console.WriteLine("PASS virtual target-temperature preheat, predictive PI and open-loop verification");

                // The MOS plateaus first in this fixture, so allow the slower coil to settle before its final window.
                var mosLimited = RunPackage(session, new Dictionary<string, object> {
                    { "mode", "target-temp" }, { "mosLimitC", 80 }, { "verifyS", 3600 }
                }, "target_temp_equilibrium", out rows);
                Near(Number(mosLimited, "equilibriumMosC"), 80, 1, "virtual MOS-limited measured equilibrium");
                Require(Number(mosLimited, "equilibriumCoilC") < 93, "MOS can limit current before the coil reaches its target");
                Require(((string)mosLimited["reason"]).Contains("驱动 MOS 限温主导热平衡"), "MOS-limited report identifies the MOS constraint");
                Console.WriteLine("PASS virtual target-temperature run constrained by MOS");

                var overtemperature = RunPackage(session, new Dictionary<string, object> {
                    { "currentA", -5 }, { "coilTripC", 81 }, { "holdStableS", 80 }
                }, "unsustainable_overtemp", out rows);
                Require(!(bool)overtemperature["gb755Passed"] && Number(overtemperature, "heatTimeS") > 0,
                    "overtemperature is an unsustainable result with measured heat-up time");
                Near(rows.Min(r => Num(r[2])), -5, .01, "negative target phase current is preserved");
                Near(Num(rows.Last()[3]), -5, .01, "reverse phase current held until overtemperature");
                Require(Num(rows.Last()[7]) >= 81, "overtemperature report includes the triggering measurement");
                Require(rows.All(r => r[13] == "" && r[14] == ""), "legacy prediction columns stay empty in new measurements");
                Console.WriteLine("PASS virtual fixed-current overtemperature, confirmed stop, heat-up time, metrics and report");

                CheckVirtualRotary(session);
                CheckCancelledReportPublication(session);
            }
        }

        static void CheckCancelledReportPublication(ModernWorkbenchSession session)
        {
            foreach (string workMode in new[] { "stall", "rotary" })
            foreach (string mode in new[] { "fixed-current", "target-temp" })
            {
                var start = Parse(Json.Serialize(session.Experiment(Request(new Dictionary<string, object> {
                    { "workMode", workMode }, { "mode", mode }, { "windowS", 14400 }, { "verifyS", 14400 }, { "loadTorqueNm", 8 }
                }), false)));
                string context = workMode + " + " + mode;
                Require(SpinWait.SpinUntil(() => session.Journal.Count >= 10, 5000), context + " records measurements before stopping from the session");
                session.StopRunById((string)start["runId"]);
                Dictionary<string, object> state = null;
                Require(SpinWait.SpinUntil(() =>
                {
                    state = Parse(Json.Serialize(session.Snapshot()));
                    return !(bool)state["running"];
                }, 10000), context + " publishes the completed stop");
                Require((bool)state["stopConfirmed"] && (bool)state["hasReport"] &&
                    Encoding.UTF8.GetString(session.ReadReport()).Contains("data-conclusion=\"aborted_cancelled\""),
                    context + " exposes the cancelled run's downloadable report after confirming Idle");
                CheckCancelledArchive((string)state["archivePath"], session.Journal.Count, workMode, mode);
                Console.WriteLine("PASS stopped thermal rehearsal ({0}) confirms Idle and publishes CSV, metrics and HTML", context);
            }
        }

        static void CheckCancelledArchive(string directory, int sampleCount, string workMode, string mode)
        {
            string context = workMode + " + " + mode;
            string[] csv = File.ReadAllLines(Path.Combine(directory, "measurement.csv"));
            Require(sampleCount > 0 && csv.Length == sampleCount + 1 &&
                csv[0] == CsvColumns + (workMode == "rotary" ? ",cmd_load_nm" : ""),
                context + " manual stop preserves all recorded CSV rows and operating-condition columns");
            var stopRecord = Parse(File.ReadAllText(Path.Combine(directory, "result.json")));
            Require((string)stopRecord["stop"] == "Confirmed", context + " manual stop archives the confirmed board state");
            var metrics = Parse(File.ReadAllText(Path.Combine(directory, "analysis", "metrics.json")));
            Require((string)metrics["conclusion"] == "aborted_cancelled" && Number(metrics, "sampleCount") == sampleCount &&
                (string)metrics["reason"] == "操作者中途停止试验" && (string)metrics["mode"] == mode &&
                (string)metrics["workMode"] == workMode && !(bool)metrics["equilibriumPassed"],
                context + " manual stop reports the operator cancellation, operating condition and sample count");
            string html = File.ReadAllText(Path.Combine(directory, "analysis", "report.html"));
            Require(html.Contains("操作者中途停止 · 已输出当前阶段报告") && html.Contains("<svg"),
                context + " manual stop report explains the outcome and shows recorded curves");
        }

        static void CheckVirtualRotary(ModernWorkbenchSession session)
        {
            var rotary = new Dictionary<string, object> {
                { "workMode", "rotary" }, { "speedRpm", -72.5 }, { "settle", 0 }, { "slipRpm", 1 }, { "slipDeg", .1 }
            };
            string[][] rows;
            var idle = RunPackage(session, rotary, "measured_equilibrium", out rows);
            Near(Number(idle, "equilibriumLoadNm"), 0, .001, "rotary mode A no-load command");
            Require((string)idle["workCondition"] == "恒速 -72.5 rpm 空载", "rotary mode A report identifies reverse no-load rotation");
            Require(rows.All(r => r[1] == "FixedCurrent"), "rotary mode A uses a single measurement phase at no load");
            Require(rows.All(r => r[2] == "" && Num(r[19]) == 0 && Num(r[15]) == 0), "no-load rotation leaves the brake off");
            Near(Num(rows.Last()[5]), -72.5, .1, "rotary mode A reverse speed");
            double idleCurrent = Number(idle, "equilibriumCurrentA");
            Require(idleCurrent > 0, "the virtual motor draws idle current");

            rotary["speedRpm"] = 137.25;
            rotary["loadTorqueNm"] = 8;
            var loaded = RunPackage(session, rotary, "measured_equilibrium", out rows);
            Near(Number(loaded, "equilibriumLoadNm"), 8, .001, "rotary mode A closed-loop load command");
            Require(rows.All(r => r[1] == "FixedCurrent") && (bool)loaded["gb755Passed"] &&
                Math.Abs(Number(loaded, "slopeKPerH")) <= 2 && Math.Abs(Number(loaded, "mosSlopeKPerH")) <= 2,
                "rotary mode A uses one constant-load phase and passes the dual-temperature GB/T 755 criterion");
            Near(Math.Abs(Number(loaded, "equilibriumTorqueNm")), 8, .3, "rotary mode A measured load");
            Near(Num(rows.Last()[5]), 137.25, .1, "rotary mode A positive speed");
            Require(Number(loaded, "equilibriumCurrentA") > idleCurrent &&
                Number(loaded, "equilibriumCoilC") > Number(idle, "equilibriumCoilC") &&
                Number(loaded, "equilibriumMosC") > Number(idle, "equilibriumMosC"),
                "closed-loop rotary load raises phase current and both temperatures");

            rotary["speedRpm"] = 50;
            rotary["mode"] = "target-temp";
            var optimal = RunPackage(session, rotary, "target_temp_equilibrium", out rows);
            Require(rows.Select(r => r[1]).Distinct().SequenceEqual(TargetPhases),
                "rotary mode B uses the same controller phases");
            Require(rows.Max(r => Num(r[8])) < 93, "predictive rotary control stays below the MOS protection threshold");
            Near(Num(rows.Last()[5]), 50, .1, "rotary mode B holds 50 rpm");
            var hold = rows.Where(r => r[1] == "VerifyHold").ToArray();
            Require(hold.Length > 20 && Num(hold.Last()[0]) - Num(hold[0][0]) >= 1800 &&
                hold.Skip(1).All(r => r[19] == hold[1][19]), "rotary mode B holds a constant torque throughout verification");
            double lockedLoad = Number(optimal, "equilibriumLoadNm");
            Require(lockedLoad > 5 && lockedLoad < 15, "rotary mode B finds a load inside the allowed range");
            Near(Number(optimal, "maxContinuousRotaryTorqueNm"), lockedLoad, .3, "maximum sustained rotary torque is measured in closed loop");
            Near(Number(optimal, "equilibriumCurrentA"), hold.Average(r => Math.Abs(Num(r[3]))), .1,
                "reported rotary equilibrium current is measured during the locked-load hold");
            Console.WriteLine("PASS virtual rotary heat balance: reverse no-load, forward closed-loop load and 50 rpm verification at {0:F3} Nm / {1:F3} A",
                lockedLoad, Number(optimal, "equilibriumCurrentA"));
        }

        static void CheckEquilibrium(Dictionary<string, object> metrics, double current, double coil, double torque)
        {
            Near(Number(metrics, "equilibriumCurrentA"), current, .12, "sustained current");
            Near(Number(metrics, "equilibriumCoilC"), coil, 1.0, "equilibrium coil temperature");
            Near(Number(metrics, "equilibriumDeltaC"), coil - 25, 1.0, "equilibrium rise");
            Near(Number(metrics, "equilibriumTorqueNm"), torque, .3, "measured sustainable torque");
            Require(!(bool)metrics["derated"] && Math.Abs(Number(metrics, "slopeKPerH")) <= 2 &&
                Math.Abs(Number(metrics, "mosSlopeKPerH")) <= 2 && (bool)metrics["gb755Passed"], "measured dual slopes and formal thermal verdict");
        }

        static Dictionary<string, object> RunPackage(ModernWorkbenchSession session, Dictionary<string, object> overrides,
            string conclusion, out string[][] rows)
        {
            var request = Request(overrides);
            var preflight = Parse(Json.Serialize(session.Experiment(request, true)));
            Require((bool)((Dictionary<string, object>)preflight["review"])["allowed"], "package preflight: " + Json.Serialize(preflight));
            session.Experiment(request, false);
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 30)
            {
                var state = Parse(Json.Serialize(session.Snapshot()));
                if (!(bool)state["running"])
                {
                    string directory = (string)state["archivePath"];
                    string analysisError = Path.Combine(directory, "analysis-error.txt");
                    Require((bool)state["stopConfirmed"] && (bool)state["hasReport"] && string.IsNullOrEmpty((string)state["lastError"]),
                        "thermal package did not finish: " + Json.Serialize(state) +
                        (File.Exists(analysisError) ? Environment.NewLine + File.ReadAllText(analysisError) : ""));
                    string[] csv = File.ReadAllLines(Path.Combine(directory, "measurement.csv"));
                    bool rotary = overrides.ContainsKey("workMode") && (string)overrides["workMode"] == "rotary";
                    Require(csv[0] == CsvColumns + (rotary ? ",cmd_load_nm" : "") && csv.Length > 20, "thermal measurement CSV columns and data");
                    rows = csv.Skip(1).Select(s => s.Split(',')).ToArray();
                    Require(rows.All(r => r.Length == (rotary ? 20 : 19)) && rows.Zip(rows.Skip(1), (a, b) => Num(a[0]) < Num(b[0])).All(x => x),
                        "thermal CSV shape and strictly increasing times");
                    var result = Parse(File.ReadAllText(Path.Combine(directory, "result.json")));
                    Require((string)result["stop"] == "Confirmed", "stopped board recorded in the sealed archive");
                    var metrics = Parse(File.ReadAllText(Path.Combine(directory, "analysis", "metrics.json")));
                    Require((string)metrics["conclusion"] == conclusion && !string.IsNullOrWhiteSpace((string)metrics["summary"]),
                        "actual thermal metrics: " + Json.Serialize(metrics));
                    string html = Encoding.UTF8.GetString(session.ReadReport());
                    Require(html.Contains("<svg") && html.Contains(conclusion), "self-contained thermal HTML report");
                    string condition = (string)metrics["workCondition"];
                    Require(html.Contains("<title>" + condition) && ((string)metrics["summary"]).Contains(condition),
                        "report title and summary carry the operating condition");
                    return metrics;
                }
                Thread.Sleep(30);
            }
            throw new Exception("Thermal package timed out: " + conclusion);
        }

        static Dictionary<string, object> Request(Dictionary<string, object> overrides)
        {
            var d = ExperimentCatalog.List().Single(p => p.id == "thermal-equilibrium");
            var values = d.parameters.ToDictionary(p => (string)p[0], p => p[3]);
            values["sample"] = "Thermal-Reg";
            foreach (var value in overrides) values[value.Key] = value.Value;
            return new Dictionary<string, object> { { "id", d.id }, { "digest", d.digest }, { "values", values }, { "simulate", true } };
        }

        static void StopsAs(ThermalDecision decision, string expected)
        {
            Require(decision.Finished && decision.CommandA == 0 && decision.Conclusion == expected,
                "expected stop " + expected + ", got " + decision.Conclusion + " (" + decision.Reason + ")");
        }

        static Dictionary<string, object> Parse(string json)
        {
            return Json.Deserialize<Dictionary<string, object>>(json);
        }

        static double Num(string value) { return double.Parse(value, CultureInfo.InvariantCulture); }
        static double Number(Dictionary<string, object> values, string key)
        {
            Require(values.ContainsKey(key) && values[key] != null, "missing metric " + key);
            return Convert.ToDouble(values[key], CultureInfo.InvariantCulture);
        }
        static void Near(double actual, double expected, double tolerance, string context)
        {
            Require(Math.Abs(actual - expected) <= tolerance, context + " got " + actual + ", expected " + expected);
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception("Thermal equilibrium: " + message);
        }
    }
}
