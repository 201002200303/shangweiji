using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace MotorWorkbench
{
    internal sealed class TelemetrySink
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly TextWriter writer;
        private readonly Stopwatch clock;
        private readonly bool live;
        private readonly int id;
        private readonly Action<RunProgress> progress;
        private readonly bool boardRun, simulated;
        private double simulationSeconds;

        public TelemetrySink(TextWriter writer, Stopwatch clock, bool live, int id, Action<RunProgress> progress, bool boardRun = false, bool simulated = false)
        {
            this.writer = writer;
            this.clock = clock;
            this.live = live;
            this.id = id;
            this.progress = progress;
            this.boardRun = boardRun;
            this.simulated = simulated;
        }

        public void WriteHeader()
        {
            writer.WriteLine("utc,elapsed_s,event,run_type,node,round,segment,name,control,unit,plan_round_s,dispatch_elapsed_s,reply_elapsed_s,target,feedback_rpm,raw,message,position_origin_deg,command_position_deg,feedback_position_deg,motor_temp_c,driver_temp_c,group,group_iteration,segment_elapsed_s,measured_value,leg,motion_state,sent_target,tracking_error,measurement_elapsed_s,plot_offset,position_mode,mixed_kp,mixed_kd,mixed_feedforward_nm,mixed_target_rpm,feedback_phase_current_a,command_period_ms,scheduler_late_ms,current_feedback_source,control_reply_elapsed_s,query_phase_current_a,current_query_elapsed_s" +
                (boardRun ? ",external_torque_nm,external_torque_age_ms,dac_cmd_mv,dac_meas_mv,board_stage,board_fault,external_torque_target_nm,bus_voltage_v,bus_current_a,bus_power_w,ntc_c" : ""));
        }

        public void Publish(RunProgress update)
        {
            if (progress != null) progress(update);
        }

        public void Record(string entry, long round,
            RunSample sample, Segment segment, string frames, string message, double? actualDispatch = null,
            double? positionOrigin = null, double? commandedAngle = null, BoardReading board = null)
        {
            var instruments = board == null ? null : InstrumentSample.FromBoard(0, board).Values;
            if (simulated && actualDispatch.HasValue) simulationSeconds = actualDispatch.Value;
            string row = string.Join(",", DateTimeOffset.UtcNow.ToString("o"), Num(simulated ? simulationSeconds : clock.Elapsed.TotalSeconds), entry,
                simulated ? "virtual" : !live ? "offline" : "live", !live || boardRun ? "" : id.ToString(Invariant), round.ToString(Invariant),
                sample == null ? "" : (sample.Segment + 1).ToString(Invariant), Csv(segment == null ? "" : segment.Name),
                segment == null ? "" : segment.Mode.ToString(), Csv(segment == null ? "" : QueueProgram.Unit(segment.Mode)),
                sample == null ? "" : Num(sample.PlannedTime), Num(actualDispatch),
                sample == null ? "" : Num(sample.FeedbackTime), sample == null ? "" : Num(sample.Target),
                sample == null ? "" : Num(sample.Speed), Csv(frames), Csv(message), Num(positionOrigin), Num(commandedAngle),
                instruments != null ? Num(instruments[0]) : sample == null || sample.Feedback == null ? "" : Num(sample.Feedback.Position),
                sample == null || sample.Feedback == null ? "" : Num(sample.Feedback.MotorTemperature),
                sample == null || sample.Feedback == null ? "" : Num(sample.Feedback.DriverTemperature),
                Csv(sample==null?"":sample.GroupName ?? ""),sample==null?"":sample.Iteration.ToString(Invariant),sample==null?"":Num(sample.LocalTime),
                sample==null?"":Num(sample.Measured),sample==null||sample.Leg<0?"":(sample.Leg+1).ToString(Invariant),Csv(sample==null?"":sample.MotionState??""),
                sample==null?"":Num(sample.SentTarget), sample==null?"":Num(sample.TrackingError), sample==null?"":Num(sample.MeasurementTime),
                sample==null?"":Num(sample.PlotOffset),
                segment==null||segment.Mode!=ControlMode.Position?"":segment.MixedPosition?"mixed":"servo",
                segment!=null&&segment.MixedPosition?Num(segment.MixedKp):"",
                segment!=null&&segment.MixedPosition?Num(segment.MixedKd):"",
                segment!=null&&segment.MixedPosition?Num(segment.MixedTorque):"",
                sample==null||!actualDispatch.HasValue?"":Num(sample.MixedVelocity),
                instruments != null ? Num(instruments[4]) : sample==null||sample.Feedback==null?"":Num(sample.Feedback.PhaseCurrent),
                sample==null?"":Num(sample.PeriodSeconds*1000),
                sample==null||!live?"":Num(sample.LatenessSeconds*1000),
                segment!=null&&(segment.Mode==ControlMode.Current||segment.Mode==ControlMode.Velocity)&&sample!=null&&sample.Measured.HasValue&&sample.Feedback!=null
                    ? (boardRun ? "board" : sample.Feedback.ReplyType==3?"type3":"type1") : "",
                sample==null?"":Num(sample.ControlReplyTime),
                sample==null?"":Num(sample.PhaseCurrentQuery),
                sample==null?"":Num(sample.PhaseCurrentQueryTime));
            if (boardRun)
                row += board == null ? ",,,,,,,,,,," : "," + string.Join(",", Num(board.TorqueNm),
                    board.Point.TorqueAgeMs.ToString(Invariant), board.Point.DacCommandMilliV.ToString(Invariant),
                    Num(board.DacMeasuredMv), board.Point.Stage.ToString(), board.Point.Fault.ToString(), Num(board.TargetTorqueNm),
                    Num(instruments[6]), Num(instruments[6].HasValue ? board.Point.BusCurrentMilliA / 1000.0 : (double?)null),
                    Num(instruments[7]), Num(instruments[8]));
            writer.WriteLine(row);
        }

        private static string Num(double? value) { return value.HasValue ? value.Value.ToString("0.000000", Invariant) : ""; }
        private static string Csv(string value) { return "\"" + value.Replace("\"", "\"\"") + "\""; }
    }
}
