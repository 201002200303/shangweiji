using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class TrialPlanChecks
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static void Run()
        {
            ControlTransitionChecks.Run();
            RejectsInvalidPlans();
            RestReleasesBrakeAndOmitsSeek();
            PreviewUsesClippedPlanCommands();
            LegacyStepsAndCompleteDuration();
            BoardLimitsAreCheckedBeforeExecution();
            VisibleLimits();
            var map=new SineStallCalibration {PosStiffnessNmPerDeg=2,NegStiffnessNmPerDeg=2};
            var sine=new TrialSineStallPlan(10,4,5000,8,1);
            double target,speed;
            double a=map.Next(sine,1,.005,null,out target,out speed);
            if (Math.Abs(target-10)>1e-8 || a<=0 || speed<=0) throw new Exception("positive sine tracking");
            double b=map.Next(sine,3,.005,null,out target,out speed);
            if (Math.Abs(a+b)>1e-8 || target>=0) throw new Exception("negative sine tracking");
            var pos=new PeakSearch(sine,0,5,null);
            var neg=new PeakSearch(sine,0,5,pos);
            foreach(var side in new[]{pos,neg})
            {
                double sign=Math.Sign(side.Target);
                if(side.Observe(0,0,sign,3*sign,1,2) || !side.Observe(1,0,3*sign,10*sign,1,2) ||
                    Math.Abs(side.Stiffness-3.5)>1e-9) throw new Exception("signed peak slope");
            }
            var stalled=new PeakSearch(sine,0,5,null);
            stalled.Observe(0,0,0,1,5,0);
            bool tripped=false;
            try { stalled.Observe(3.6,0,0,1,5,0); } catch(InvalidOperationException) { tripped=true; }
            if(tripped) throw new Exception("disabled current stop interrupted search");
            var window=new AutoLoadController(1,100);
            var sample=new BoardSample {SpeedMilliRpm=4000,TorqueMilliNm=1000,DacCommandMilliV=500};
            window.Observe(sample,0,false);
            sample.TickMs=800;
            if (window.Observe(sample,.8,true)!=null) throw new Exception("gap must restart stability");
            sample.TickMs=1300;
            if (window.Observe(sample,1.3,false)!=500) throw new Exception("steady window");
            Console.WriteLine("PASS independent sine mapping and load stability reset");
            Console.WriteLine("PASS compiled trial plans: strict repeat and numeric input, Rest release, preview setpoint parity, repeat limits and board preflight");
        }

        static CompiledTrialPlan Compile(string json, bool allowEmpty = false)
        {
            return TrialPlanCompiler.Compile(Json.Deserialize<Dictionary<string, object>>(json), allowEmpty);
        }

        static void RejectsInvalidPlans()
        {
            Reject("{\"groups\":[{\"repeatPolicy\":\"foreveer\",\"steps\":[{\"motorMode\":\"rest\"}]}]}", "foreveer");
            Reject("{\"groups\":[{\"repeatPolicy\":\"count\",\"repeatCount\":2.5,\"steps\":[{\"motorMode\":\"rest\"}]}]}", "repeatCount");
            Reject("{\"steps\":[{\"durationS\":null}]}", "durationS");
            Reject("{\"steps\":[{\"motorMode\":\"speeed\"}]}", "speeed");
            Reject("{\"steps\":[{\"motorCurrentA\":2,\"motorStart\":\"NaN\"}]}", "motorStart");
            Reject("{\"steps\":[{\"motorMode\":\"current\",\"motorShape\":\"sine\",\"motorAmp\":400}]}", "Current");
            Reject("{\"steps\":[{\"motorCurrentA\":2,\"lockCurrentA\":2,\"lockSpeedRpm\":20,\"brakeMode\":\"lock_nm\",\"brakeStart\":1,\"lockTimeoutS\":0.1}]}", "lockTimeoutS");
            Reject("{\"groups\":[],\"steps\":[{\"motorMode\":\"rest\"}]}", "请至少勾选");
            Assert(Compile("{\"groups\":[]}", true).BuildPreview().time.Length == 0, "empty editor preview");
        }

        static void RestReleasesBrakeAndOmitsSeek()
        {
            var plan = Compile("{\"steps\":[{\"motorMode\":\"rest\",\"motorStart\":700,\"brakeMode\":\"lock_nm\",\"brakeStart\":18}]}");
            var step = plan.Groups[0].Steps[0];
            var point = step.Evaluate(.1, step.DurationS, 5000);
            Assert(!plan.HasAutoLoad && step.AutoLoad == null && point.MotorValue == 0 &&
                point.Command.Mode == H723Mode.Rest && !point.Command.BrakeDirect &&
                point.Command.BrakeDirectMv == 0 && point.Command.BrakeNm == 0, "Rest ignores inactive draft output");
            var preview = plan.BuildPreview();
            Assert(preview.motor.All(value => value == 0) && preview.brakeNm.All(value => value == 0)
                && preview.brakeV.All(value => value == 0), "Rest plotted as zero");
        }

        static void PreviewUsesClippedPlanCommands()
        {
            var plan = Compile("{\"groups\":[{\"repeatPolicy\":\"duration\",\"repeatDurationS\":2.5,\"steps\":[" +
                "{\"motorCurrentA\":2,\"durationS\":2,\"motorShape\":\"ramp\",\"motorStart\":0,\"motorEnd\":20,\"brakeMode\":\"direct_v\"," +
                "\"brakeShape\":\"ramp\",\"brakeStart\":0,\"brakeEnd\":6}]}]}");
            var group = plan.Groups[0];
            var step = group.Steps[0];
            var preview = plan.BuildPreview();
            double clipped = group.StepDuration(step, 2);
            var point = step.Evaluate(1.0, step.DurationS, 0);
            int sample = Array.IndexOf(preview.time, 1.0);
            Assert(group.HasRound(2, 2) && !group.HasRound(3, 2.5)
                && clipped == .5 && group.StepDuration(step, 2.5) == 0 && preview.time.Last() == 2.0 && preview.totalS == 2.5,
                "single-cycle preview and duration cap shared by chart and executor");
            Assert(sample >= 0 && point.Command.SpeedRpm == 10 && point.Command.BrakeDirectMv == 3000
                && preview.motor[sample] == point.Command.SpeedRpm
                && preview.brakeV[sample] == point.Command.BrakeDirectMv / 1000.0 && !preview.brakeNm[sample].HasValue,
                "same evaluator and elapsed time drive both chart columns and wire command");

            var both = Compile("{\"steps\":[{\"mode\":\"stall\",\"stallMaxCurrentA\":2,\"stallStartNm\":1,\"stallLockV\":5}," +
                "{\"motorCurrentA\":2,\"lockCurrentA\":2,\"lockSpeedRpm\":20,\"brakeMode\":\"lock_nm\",\"brakeStart\":1.5}]}");
            var traces = both.BuildPreview();
            Assert(traces.hasAutoLoad && traces.motor[0] == 0 && traces.brakeNm[0] == 1 && traces.brakeV[0] == 5
                && traces.brakeNm.Last() == 1.5 && !traces.brakeV.Last().HasValue, "stall and auto-load plotted in their own channels");
            var locked = both.Groups[0].Steps[1].Evaluate(0, 2, 273);
            Assert(locked.TargetTorqueNm == 1.5 && locked.Command.BrakeDirect && locked.Command.BrakeDirectMv == 273,
                "persistent locked voltage preserved by compiled step");
            var serialized = Json.Deserialize<Dictionary<string, object>>(Json.Serialize(traces));
            Assert(serialized.ContainsKey("time") && serialized.ContainsKey("brakeNm") && serialized.ContainsKey("hasAutoLoad"),
                "preview HTTP wire fields");

            var highFreq = Compile("{\"steps\":[{\"motorSpeedLimitRpm\":120,\"motorCurrentA\":3,\"durationS\":100,\"motorMode\":\"position\",\"motorShape\":\"sine\",\"motorStart\":0,\"motorAmp\":360,\"motorFreqHz\":1}]}");
            var hfPreview = highFreq.BuildPreview();
            int posPeaks = 0, negPeaks = 0;
            for (int i = 1; i < hfPreview.motor.Length - 1; i++)
            {
                if (hfPreview.motor[i] >= 355 && hfPreview.motor[i] >= hfPreview.motor[i - 1] && hfPreview.motor[i] > hfPreview.motor[i + 1]) posPeaks++;
                if (hfPreview.motor[i] <= -355 && hfPreview.motor[i] <= hfPreview.motor[i - 1] && hfPreview.motor[i] < hfPreview.motor[i + 1]) negPeaks++;
            }
            Assert(hfPreview.time.Length >= 2400 && posPeaks == 100 && negPeaks == 100,
                "high-cycle sine preview samples >=24 pts/cycle without aliasing");
        }

        static void LegacyStepsAndCompleteDuration()
        {
            var plan = Compile("{\"previewOnly\":true,\"rounds\":6,\"steps\":[" +
                "{\"motorCurrentA\":2,\"durationS\":2,\"motorShape\":\"step\",\"motorStart\":5,\"motorEnd\":10,\"motorFreqHz\":1}]}");
            var group = plan.Groups[0];
            var preview = plan.BuildPreview();
            Assert(plan.PreviewOnly && plan.TotalS == 12 && preview.totalS == 12 && group.RepeatCount == 6
                && preview.time.Last() == 2 && preview.activeStepCount == 1, "legacy steps and single-cycle preview");
            Assert(double.IsPositiveInfinity(group.RemainingDurationS(2)), "count repeat does not shorten the lock timeout");
            Assert(group.Steps[0].Evaluate(.75, 2, 0).Command.SpeedRpm == 5, "legacy step wave alias");
            var infinite = Compile("{\"groups\":[{\"repeatPolicy\":\"infinite\",\"steps\":[{\"motorCurrentA\":2,\"durationS\":3}]}]}").BuildPreview();
            Assert(infinite.hasInfinite && infinite.totalS == -1 && infinite.time.Last() == 3, "one displayed round for infinite plan");

            var selected = Compile("{\"groups\":[{\"enabled\":false,\"steps\":[{\"motorMode\":\"rest\"}]},{\"steps\":[{\"enabled\":false},{\"motorMode\":\"rest\"}]}]}");
            Assert(selected.Groups.Length == 1 && selected.BuildPreview().activeStepCount == 1, "compiled selection");
        }

        static void BoardLimitsAreCheckedBeforeExecution()
        {
            using (var board = H723Connection.OpenVirtual(5, true))
            {
                var settings = board.ReadParams();
                var plan = Compile("{\"steps\":[{\"motorMode\":\"current\",\"motorShape\":\"sine\",\"motorStart\":0,\"motorAmp\":20}]}");
                try { plan.ValidateBoard(board, settings); }
                catch (InvalidOperationException ex)
                {
                    Assert(ex.Message.Contains("电流"), "peak of waveform checked against board, not just start");
                    return;
                }
                throw new Exception("Trial plan · peak exceeding board current limit accepted");
            }
        }

        static void VisibleLimits()
        {
            var plan = Compile("{\"steps\":[{\"mode\":\"sine_stall\",\"stallMaxCurrentA\":300,\"sineStallRampAps\":1,\"sineStallTimeoutS\":306}]}");
            using (var board = H723Connection.OpenVirtual(5,true))
            {
                var p = board.ReadParams();
                p.DacLimitMilliV = 1200;
                var review = LimitReview.Inspect(plan,board,p);
                Assert(!review.allowed && review.errors.Any(x=>x.Contains("300")) &&
                    review.errors.Any(x=>x.Contains("OUT1")), "report both current and voltage conflicts");
            }
            Reject("{\"steps\":[{\"mode\":\"stall\",\"stallLockV\":11}]}", "stallLockV");
            var timed = new TrialGroupPlan("timed",TrialRepeatPolicy.Duration,1,4,plan.Groups[0].Steps);
            var budget = new StageBudget(plan,timed,3);
            budget.CheckPreparation(6.9);
            try { budget.CheckPreparation(7); }
            catch (InvalidOperationException ex) { Assert(ex.Message.Contains("组合"),"deadline source"); return; }
            throw new Exception("preparation exceeded group deadline");
        }

        static void Reject(string json, string field)
        {
            try { Compile(json); }
            catch (ArgumentException ex)
            {
                Assert(ex.Message.Contains(field), "error names rejected plan value · " + field);
                return;
            }
            throw new Exception("Trial plan · accepted invalid " + field + " · " + json);
        }

        static void Assert(bool condition, string context)
        {
            if (!condition) throw new Exception("Trial plan · " + context);
        }
    }
}
