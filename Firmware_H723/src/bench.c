#include "bench.h"

#include <math.h>

enum {
    POSITION_REST_MRPM = 500, POSITION_ARRIVAL_MDEG = 1000,
    POSITION_MAX_TRAVEL_MDEG = 360000 + POSITION_ARRIVAL_MDEG,
    POSITION_LOAD_MIN_MRPM = 1000, POSITION_MAX_SPEED_MRPM = 117000,
    POSITION_FEEDBACK_MAX_AGE_MS = 200, POSITION_STALL_MS = 2000,
    POSITION_BUS_SENSE_MAX_MV = 85000
};

static uint32_t magnitude(int32_t value)
{
    return value < 0 ? (uint32_t)-(int64_t)value : (uint32_t)value;
}

static uint16_t age(const bench *b, enum bench_source source)
{
    uint32_t elapsed;
    if (!(b->input.valid & (1u << source))) return MWB_UNKNOWN_AGE;
    elapsed = b->now - b->input.at[source];
    return elapsed < MWB_UNKNOWN_AGE ? (uint16_t)elapsed : MWB_UNKNOWN_AGE - 1;
}

int bench_active(const bench *b)
{
    return (b->stage >= MWB_SPIN_UP && b->stage <= MWB_STOPPING) ||
           b->stage == MWB_DEBUG_OPEN || b->stage == MWB_LIVE_TRACK;
}

static int busy(const bench *b) { return bench_active(b) || b->offline_running; }
static void advance_offline(bench *b);

int bench_limits_valid(const bench_limits *l)
{
    return l->armed == 1 && (l->dac_range_mv == 5000 || l->dac_range_mv == 10000) &&
           l->dac_limit_mv > 0 && l->dac_limit_mv <= l->dac_range_mv && l->dac_slew_mv_s > 0 &&
           l->safe_torque_mnm > 0 && l->safe_torque_mnm < l->trip_mnm &&
           l->trip_mnm <= l->sensor_range_mnm && l->sensor_range_mnm <= INT32_MAX &&
           l->max_speed_mrpm > 0 && l->max_speed_mrpm <= INT32_MAX &&
           l->max_motor_ma >= 100 && l->max_motor_ma <= ENCOS_SPEED_CURRENT_MAX_MA &&
           l->max_motor_cc > 0 && l->max_ntc_cc > 0 &&
           isfinite(l->kp) && isfinite(l->ki) && isfinite(l->kd) &&
           l->kp > 0 && l->kp <= 10000 && l->ki >= 0 && l->ki <= 10000 && l->kd >= 0 && l->kd <= 1000;
}

static void apply(bench *b)
{
    if (b->live_mode == MWB_LIVE_STREAM && b->stage == MWB_LIVE_TRACK && b->stream_mode != MWB_STREAM_REST)
        b->stream_output(b->io.context, b->brake_mv, b->stream_can, b->stream_length, b->stream_reply_type, b->stream_mode);
    else if (b->live_mode == MWB_LIVE_POSITION && b->stage == MWB_LIVE_TRACK)
        b->position_output(b->io.context, b->brake_mv, b->position_target_mdeg, b->position_speed_mrpm, b->motor_ma);
    else
        b->io.output(b->io.context, b->brake_mv, b->motor_rpm, b->motor_ma);
}

static void clear_pid(bench *b)
{
    b->pid_seen = 0;
    b->stall_pid_seen = 0;
    b->stall_dither_tick = 0;
    b->stall_spd_sign = 0;
    b->stall_base_ma = 0.0f;
    b->stall_ctrl_ma = 0.0f;
    b->stall_gain_ma_nm = 0.0f;
    b->stall_last_meas = 0.0f;
    b->stall_last_target = 0.0f;
    b->stall_dtau_filt = 0.0f;
    b->stall_stuck_s = 0.0f;
    b->ramp_demand = b->integrator = b->derivative = b->last_measured = b->desired_mv = b->slew_mv = b->live_pid_out = 0;
}

static void zero(bench *b)
{
    b->brake_mv = 0;
    b->motor_rpm = 0;
    b->motor_ma = 0;
    clear_pid(b);
}

static void enter(bench *b, uint8_t stage)
{
    b->stage = stage;
    b->phase_at = b->now;
    b->stable_seen = 0;
}

static void finish_curve(bench *b)
{
    if (b->run_curve && b->stage == MWB_HOLDING)
    {
        uint32_t elapsed = b->now - b->phase_at;
        uint32_t duration = b->curve[b->curve_count - 1].end_ms;
        b->curve_elapsed = elapsed < duration ? elapsed : duration;
    }
    b->curve_segment = MWB_CURVE_NO_SEGMENT;
    b->curve_target = 0;
}

static void end_offline(bench *b)
{
    b->offline_running = b->offline_dwell = b->offline_stopping = 0;
    b->configured = b->planned = 0;
}

static void publish(bench *b, uint8_t message)
{
    mwb_frame frame = {0};
    uint8_t *p = frame.payload + MWB_BATCH_HEADER;
    frame.seq = b->publish_seq++;
    frame.message = message;
    frame.length = MWB_BATCH_HEADER + MWB_SAMPLE_SIZE;
    mwb_put_u32(frame.payload, b->boot);
    mwb_put_u32(frame.payload + MWB_BATCH_RUN, b->run);
    frame.payload[MWB_BATCH_COUNT] = 1;
    mwb_put_u32(p + MWB_SAMPLE_TICK, b->now);
    p[MWB_SAMPLE_STAGE] = b->stage;
    p[MWB_SAMPLE_FAULT] = b->fault;
    mwb_put_u16(p + MWB_SAMPLE_MOTOR_AGE, age(b, BENCH_MOTOR));
    mwb_put_u16(p + MWB_SAMPLE_TORQUE_AGE, age(b, BENCH_TORQUE));
    mwb_put_u16(p + MWB_SAMPLE_DAC_AGE, age(b, BENCH_DAC));
    mwb_put_u16(p + MWB_SAMPLE_POWER_AGE, age(b, BENCH_POWER));
    mwb_put_u16(p + MWB_SAMPLE_NTC_AGE, age(b, BENCH_NTC));
    mwb_put_i32(p + MWB_SAMPLE_SPEED, b->input.rpm_milli);
    mwb_put_i32(p + MWB_SAMPLE_TORQUE, b->input.torque_milli);
    mwb_put_i32(p + MWB_SAMPLE_MOTOR_CURRENT, b->input.motor_ma);
    mwb_put_u16(p + MWB_SAMPLE_DAC_COMMAND, b->brake_mv);
    mwb_put_u16(p + MWB_SAMPLE_DAC_MEASURED, b->input.dac_mv);
    mwb_put_u32(p + MWB_SAMPLE_BUS_MV, b->input.bus_mv);
    mwb_put_i32(p + MWB_SAMPLE_BUS_MA, b->input.bus_ma);
    mwb_put_i16(p + MWB_SAMPLE_MOTOR_CENTIC, b->input.motor_cc);
    mwb_put_i16(p + MWB_SAMPLE_NTC_CENTIC, b->input.ntc_cc);
    if (message == MWB_TELEMETRY_BATCH && (b->live_mode == MWB_LIVE_POSITION ||
        b->live_mode == MWB_LIVE_STREAM || (b->drive_temp_telemetry && !b->run_curve)))
    {
        frame.message = MWB_POSITION_TELEMETRY;
        frame.length = MWB_BATCH_HEADER + MWB_POSITION_SAMPLE_SIZE;
        mwb_put_u16(p + MWB_POSITION_SAMPLE_AGE, age(b, BENCH_ANGLE));
        mwb_put_i32(p + MWB_POSITION_SAMPLE_ANGLE, b->input.angle_mdeg);
        if (b->drive_temp_telemetry && b->input.drive_temp_valid)
        {
            frame.length = MWB_BATCH_HEADER + MWB_POSITION_DRIVE_SAMPLE_SIZE;
            mwb_put_i16(p + MWB_POSITION_SAMPLE_DRIVE_CENTIC, b->input.drive_cc);
        }
    }
    else if (message == MWB_TELEMETRY_BATCH && b->run_curve)
    {
        frame.message = MWB_CURVE_TELEMETRY;
        frame.length = MWB_BATCH_HEADER + MWB_CURVE_SAMPLE_SIZE;
        p[MWB_CURVE_SAMPLE_SEGMENT] = b->curve_segment;
        mwb_put_u32(p + MWB_CURVE_SAMPLE_ELAPSED, b->curve_elapsed);
        mwb_put_u32(p + MWB_CURVE_SAMPLE_TARGET, b->curve_target);
    }
    b->io.transmit(b->io.context, &frame, message == MWB_EVENT_ALARM);
}

static void latch(bench *b, uint8_t fault)
{
    finish_curve(b);
    if (b->offline_running) end_offline(b);
    b->live_mode = MWB_LIVE_IDLE;
    b->live_target_mnm = 0;
    b->live_direct_mv = 0;
    b->run_curve = 0;
    zero(b);
    b->fault = fault;
    enter(b, MWB_FAULT_LATCHED);
    apply(b);
    b->io.buzz(b->io.context, 1);
    publish(b, MWB_EVENT_ALARM);
}

void bench_link_lost(bench *b, uint32_t now)
{
    if (b->offline_running) return;
    b->now = now;
    b->configured = b->planned = 0;
    if (bench_active(b)) latch(b, MWB_HEARTBEAT_LOST);
}

static uint8_t interlock(const bench *b)
{
    if (!bench_limits_valid(&b->limits) || !b->input.power_ok || age(b, BENCH_POWER) > 100) return MWB_POWER;
    if (age(b, BENCH_TORQUE) > b->torque_age) return MWB_TORQUE_STALE;
    if (b->input.drive_fault || age(b, BENCH_MOTOR) > b->motor_age) return MWB_MOTOR_STALE;
    if (magnitude(b->input.torque_milli) >= b->trip) return MWB_OVERLOAD;
    if (age(b, BENCH_NTC) > 100 || b->input.ntc_cc >= b->limits.max_ntc_cc ||
        b->input.motor_cc >= b->limits.max_motor_cc || b->input.drive_cc >= b->limits.max_motor_cc) return MWB_OVERTEMPERATURE;
    if (b->input.dac_fault || age(b, BENCH_DAC) > 50) return MWB_DAC_MISMATCH;
    return MWB_NO_FAULT;
}

static void unload(bench *b)
{
    finish_curve(b);
    b->brake_mv = 0;
    clear_pid(b);
    enter(b, MWB_UNLOADING);
    apply(b);
}

static int near_i32(int32_t a, int32_t target, uint32_t tolerance)
{
    int64_t delta = (int64_t)a - target;
    if (delta < 0) delta = -delta;
    return (uint64_t)delta <= tolerance;
}

static int stable(bench *b, int in_band)
{
    if (!in_band) b->stable_seen = 0;
    else if (!b->stable_seen) { b->stable_at = b->now; b->stable_seen = 1; }
    return b->stable_seen && b->now - b->stable_at >= b->plan.stable;
}

static float clamp(float value, float low, float high)
{
    return fminf(high, fmaxf(low, value));
}

void bench_v2_defaults(bench_v2_params *p)
{
    memset(p, 0, sizeof *p);
    p->dyn_address = 1;
    p->dyn_decimals = 1;
    p->dyn_sign = 1;
    p->dyn_stop_bits = 2;
    p->can_reply_type = 3;
    p->can_id = 1;
    p->dyn_baud = 19200;
    p->dyn_poll_ms = 25;
    p->type1_speed_range_mrad_s = 18000;
    p->type1_phase_range_ma = 30000;
    p->motor_limit_ma = 15000;
    p->dac_range_mv = 10000;
    p->dac_limit_mv = 0;
    p->dac_slew_mv_s = 50000;
    p->dac_bias_mv = 0;
    p->dac_mismatch_mv = 1500;
    p->kp_x100 = 4000;
    p->ki_x100 = 20000;
    p->kd_x100 = 50;
    p->protect_mask = 0;
    p->motor_max_age_ms = 200;
    p->torque_max_age_ms = 300;
}

int bench_v2_decode_params(bench_v2_params *out, const uint8_t *p, uint8_t length)
{
    bench_v2_params v = {0};
    if (length != MWB_PARAMS_SIZE) return 0;
    v.dyn_address = p[MWB_PARAMS_DYN_ADDR];
    v.dyn_decimals = p[MWB_PARAMS_DYN_DECIMALS];
    v.dyn_sign = p[MWB_PARAMS_DYN_SIGN] == 1 ? 1 : p[MWB_PARAMS_DYN_SIGN] == 255 ? -1 : 0;
    v.dyn_stop_bits = p[MWB_PARAMS_DYN_STOPS];
    v.can_reply_type = p[MWB_PARAMS_CAN_TYPE];
    v.can_id = mwb_get_u16(p + MWB_PARAMS_CAN_ID);
    v.dyn_baud = mwb_get_u32(p + MWB_PARAMS_DYN_BAUD);
    v.dyn_poll_ms = mwb_get_u16(p + MWB_PARAMS_DYN_POLL_MS);
    v.dyn_zero_mnm = mwb_get_i32(p + MWB_PARAMS_DYN_ZERO);
    v.type1_speed_range_mrad_s = mwb_get_u16(p + MWB_PARAMS_T1_SPEED);
    v.type1_phase_range_ma = mwb_get_u16(p + MWB_PARAMS_T1_PHASE);
    v.motor_limit_ma = mwb_get_u32(p + MWB_PARAMS_MOTOR_LIMIT);
    v.dac_range_mv = mwb_get_u16(p + MWB_PARAMS_DAC_RANGE);
    v.dac_limit_mv = mwb_get_u16(p + MWB_PARAMS_DAC_LIMIT);
    v.dac_slew_mv_s = mwb_get_u32(p + MWB_PARAMS_DAC_SLEW);
    v.dac_bias_mv = mwb_get_u16(p + MWB_PARAMS_DAC_BIAS);
    v.kp_x100 = mwb_get_u32(p + MWB_PARAMS_KP_X100);
    v.ki_x100 = mwb_get_u32(p + MWB_PARAMS_KI_X100);
    v.kd_x100 = mwb_get_u32(p + MWB_PARAMS_KD_X100);
    v.protect_mask = mwb_get_u16(p + MWB_PARAMS_PROTECT_MASK);
    v.trip_mnm = mwb_get_u32(p + MWB_PARAMS_TRIP_MNM);
    v.motor_trip_cc = mwb_get_i16(p + MWB_PARAMS_MOTOR_TRIP_CC);
    v.ntc_trip_cc = mwb_get_i16(p + MWB_PARAMS_NTC_TRIP_CC);
    v.bus_min_mv = mwb_get_u32(p + MWB_PARAMS_BUS_MIN_MV);
    v.bus_max_mv = mwb_get_u32(p + MWB_PARAMS_BUS_MAX_MV);
    v.bus_max_ma = mwb_get_u32(p + MWB_PARAMS_BUS_MAX_MA);
    v.motor_max_age_ms = mwb_get_u16(p + MWB_PARAMS_MOTOR_AGE);
    v.torque_max_age_ms = mwb_get_u16(p + MWB_PARAMS_TORQUE_AGE);
    v.ff_count = p[MWB_PARAMS_FF_COUNT];
    v.dac_mismatch_mv = mwb_get_u16(p + MWB_PARAMS_DAC_MISMATCH);
    if (v.dyn_address == 0 || v.dyn_address > 247 || v.dyn_decimals > 6 || v.dyn_sign == 0 ||
        (v.dyn_stop_bits != 1 && v.dyn_stop_bits != 2) ||
        (v.can_reply_type != 1 && v.can_reply_type != 3) ||
        v.can_id == 0 || v.can_id >= 0x7ff ||
        v.dyn_baud < 9600 || v.dyn_baud > 115200 ||
        v.dyn_poll_ms < 10 || v.dyn_poll_ms > 500 ||
        v.motor_limit_ma > ENCOS_SPEED_CURRENT_MAX_MA ||
        (v.dac_range_mv != 5000 && v.dac_range_mv != 10000) ||
        v.dac_limit_mv > v.dac_range_mv || v.dac_bias_mv > v.dac_range_mv ||
        v.ff_count > MWB_FF_MAX_POINTS)
        return 0;
    for (unsigned i = 0; i < v.ff_count; ++i)
    {
        const uint8_t *pt = p + MWB_PARAMS_FF_TABLE + i * MWB_FF_POINT_SIZE;
        v.ff[i].torque_mnm = mwb_get_u32(pt);
        v.ff[i].mv = mwb_get_u16(pt + 4);
        if (v.ff[i].mv > v.dac_range_mv) return 0;
        if (i > 0 && v.ff[i].torque_mnm <= v.ff[i - 1].torque_mnm) return 0;
    }
    *out = v;
    return 1;
}

int bench_v2_load_params(bench_v2_params *out, const uint8_t *blob, uint8_t length)
{
    uint8_t frame[MWB_PARAMS_SIZE] = {0};
    if (length != MWB_PARAMS_SIZE - 1 || memcmp(blob, "MWV2", 4)) return 0;
    memcpy(frame + 5, blob + 4, MWB_PARAMS_SIZE - 5);
    return bench_v2_decode_params(out, frame, MWB_PARAMS_SIZE);
}

void bench_v2_encode_params(const bench_v2_params *in, uint32_t boot_id, uint8_t flags, uint8_t out[MWB_PARAMS_SIZE])
{
    memset(out, 0, MWB_PARAMS_SIZE);
    mwb_put_u32(out, boot_id);
    out[MWB_PARAMS_FLAGS] = flags;
    out[MWB_PARAMS_DYN_ADDR] = in->dyn_address;
    out[MWB_PARAMS_DYN_DECIMALS] = in->dyn_decimals;
    out[MWB_PARAMS_DYN_SIGN] = in->dyn_sign < 0 ? 255 : 1;
    out[MWB_PARAMS_DYN_STOPS] = in->dyn_stop_bits;
    out[MWB_PARAMS_CAN_TYPE] = in->can_reply_type;
    mwb_put_u16(out + MWB_PARAMS_CAN_ID, in->can_id);
    mwb_put_u32(out + MWB_PARAMS_DYN_BAUD, in->dyn_baud);
    mwb_put_u16(out + MWB_PARAMS_DYN_POLL_MS, in->dyn_poll_ms);
    mwb_put_i32(out + MWB_PARAMS_DYN_ZERO, in->dyn_zero_mnm);
    mwb_put_u16(out + MWB_PARAMS_T1_SPEED, in->type1_speed_range_mrad_s);
    mwb_put_u16(out + MWB_PARAMS_T1_PHASE, in->type1_phase_range_ma);
    mwb_put_u32(out + MWB_PARAMS_MOTOR_LIMIT, in->motor_limit_ma);
    mwb_put_u16(out + MWB_PARAMS_DAC_RANGE, in->dac_range_mv);
    mwb_put_u16(out + MWB_PARAMS_DAC_LIMIT, in->dac_limit_mv);
    mwb_put_u32(out + MWB_PARAMS_DAC_SLEW, in->dac_slew_mv_s);
    mwb_put_u16(out + MWB_PARAMS_DAC_BIAS, in->dac_bias_mv);
    mwb_put_u32(out + MWB_PARAMS_KP_X100, in->kp_x100);
    mwb_put_u32(out + MWB_PARAMS_KI_X100, in->ki_x100);
    mwb_put_u32(out + MWB_PARAMS_KD_X100, in->kd_x100);
    mwb_put_u16(out + MWB_PARAMS_PROTECT_MASK, in->protect_mask);
    mwb_put_u32(out + MWB_PARAMS_TRIP_MNM, in->trip_mnm);
    mwb_put_i16(out + MWB_PARAMS_MOTOR_TRIP_CC, in->motor_trip_cc);
    mwb_put_i16(out + MWB_PARAMS_NTC_TRIP_CC, in->ntc_trip_cc);
    mwb_put_u32(out + MWB_PARAMS_BUS_MIN_MV, in->bus_min_mv);
    mwb_put_u32(out + MWB_PARAMS_BUS_MAX_MV, in->bus_max_mv);
    mwb_put_u32(out + MWB_PARAMS_BUS_MAX_MA, in->bus_max_ma);
    mwb_put_u16(out + MWB_PARAMS_MOTOR_AGE, in->motor_max_age_ms);
    mwb_put_u16(out + MWB_PARAMS_TORQUE_AGE, in->torque_max_age_ms);
    out[MWB_PARAMS_FF_COUNT] = in->ff_count;
    for (unsigned i = 0; i < in->ff_count && i < MWB_FF_MAX_POINTS; ++i)
    {
        uint8_t *pt = out + MWB_PARAMS_FF_TABLE + i * MWB_FF_POINT_SIZE;
        mwb_put_u32(pt, in->ff[i].torque_mnm);
        mwb_put_u16(pt + 4, in->ff[i].mv);
    }
    mwb_put_u16(out + MWB_PARAMS_DAC_MISMATCH, in->dac_mismatch_mv);
}

static uint16_t effective_dac_limit(const bench_v2_params *p)
{
    return (p->dac_limit_mv > 0 && p->dac_limit_mv <= p->dac_range_mv) ? p->dac_limit_mv : p->dac_range_mv;
}

static float feedforward_mv(const bench_v2_params *p, uint32_t target_mnm)
{
    uint32_t t0, t1;
    float v0, v1;
    if (target_mnm == 0) return 0.0f;
    if (p->ff_count == 0) return (float)p->dac_bias_mv;
    if (target_mnm <= p->ff[0].torque_mnm)
    {
        if (p->ff[0].torque_mnm == 0) return (float)p->ff[0].mv;
        v0 = (float)p->dac_bias_mv;
        v1 = (float)p->ff[0].mv;
        return v0 + (v1 - v0) * (float)target_mnm / (float)p->ff[0].torque_mnm;
    }
    for (unsigned i = 0; i + 1u < p->ff_count; ++i)
    {
        if (target_mnm <= p->ff[i + 1].torque_mnm)
        {
            t0 = p->ff[i].torque_mnm; v0 = (float)p->ff[i].mv;
            t1 = p->ff[i + 1].torque_mnm; v1 = (float)p->ff[i + 1].mv;
            return v0 + (v1 - v0) * (float)(target_mnm - t0) / (float)(t1 - t0);
        }
    }
    if (p->ff_count == 1)
    {
        if (p->ff[0].torque_mnm == 0) return (float)p->ff[0].mv;
        t0 = 0; v0 = (float)p->dac_bias_mv;
        t1 = p->ff[0].torque_mnm; v1 = (float)p->ff[0].mv;
    }
    else
    {
        t0 = p->ff[p->ff_count - 2].torque_mnm; v0 = (float)p->ff[p->ff_count - 2].mv;
        t1 = p->ff[p->ff_count - 1].torque_mnm; v1 = (float)p->ff[p->ff_count - 1].mv;
    }
    return v1 + (v1 - v0) * (float)(target_mnm - t1) / (float)(t1 - t0);
}

static float feedforward_slope(const bench_v2_params *p, uint32_t target_mnm)
{
    float best = 0.0f;
    if (p->ff_count < 2) return 0.0f;
    for (unsigned i = 0; i + 1u < p->ff_count; ++i)
    {
        float dt = (float)(p->ff[i + 1].torque_mnm - p->ff[i].torque_mnm) * 0.001f;
        float dv = (float)(p->ff[i + 1].mv - p->ff[i].mv);
        if (dt >= 0.05f && dv > 0.0f)
        {
            float s = dv / dt;
            best = s;
            if (target_mnm <= p->ff[i + 1].torque_mnm) return clamp(s, 5.0f, 4000.0f);
        }
    }
    if (best > 0.0f) return clamp(best, 5.0f, 4000.0f);
    {
        float dt = (float)(p->ff[p->ff_count - 1].torque_mnm - p->ff[0].torque_mnm) * 0.001f;
        float dv = (float)(p->ff[p->ff_count - 1].mv - p->ff[0].mv);
        if (dt > 0.005f && dv > 0.0f) return clamp(dv / dt, 5.0f, 4000.0f);
    }
    return 0.0f;
}

static void regulate_direct_mv(bench *b, uint16_t direct_mv)
{
    const bench_v2_params *p = &b->v2;
    float limit_mv = (float)effective_dac_limit(p);
    float target_mv = clamp((float)direct_mv, 0.0f, limit_mv);
    b->integrator = 0.0f;
    b->live_pid_out = 0.0f;
    b->pid_seen = 0;
    b->desired_mv = target_mv;
    if (p->dac_slew_mv_s == 0) b->slew_mv = target_mv;
    else
    {
        float seconds = b->live_mode == MWB_LIVE_STREAM ? b->stream_period_ms * 0.001f : 0.005f;
        float max_step = p->dac_slew_mv_s * seconds;
        b->slew_mv = clamp(target_mv, b->slew_mv - max_step, b->slew_mv + max_step);
    }
    b->brake_mv = (uint16_t)lroundf(clamp(b->slew_mv, 0.0f, limit_mv));
}

static void regulate_stall_current(bench *b)
{
    static const float res_table[] = {1.0f, 0.1f, 0.01f, 0.001f, 0.0001f, 0.00001f, 0.000001f};
    uint32_t limit_ma = (uint32_t)(b->stall_limit_ma > 0 ? b->stall_limit_ma : 0);
    if (limit_ma > ENCOS_POSITION_CURRENT_MAX_MA) limit_ma = ENCOS_POSITION_CURRENT_MAX_MA;

    if (limit_ma < 100u || !(b->input.valid & (1u << BENCH_ANGLE)))
    {
        b->stall_pid_seen = 0;
        b->stall_base_ma = b->stall_ctrl_ma = 0.0f;
        b->stall_dtau_filt = b->stall_ref_rate_filt = 0.0f;
        b->stall_stuck_s = 0.0f;
        b->stream_reply_type = 1;
        b->stream_length = (uint8_t)encos_effort_command(b->stream_can, 0, 0);
        return;
    }

    double meas_angle_deg = (double)b->input.angle_mdeg * 0.001;
    uint32_t speed_mrpm = 3000u;

    /* Pre-lock stage: establish brake holding voltage while holding shaft stationary at current angle. */
    if ((b->live_direct_mv > 0 && b->brake_mv + 150u < b->live_direct_mv) ||
        !(b->input.valid & (1u << BENCH_TORQUE)))
    {
        b->stall_pid_seen = 0;
        b->stall_pos_deg = meas_angle_deg;
        b->stall_anchor_deg = meas_angle_deg;
        b->stall_gain_ma_nm = 10.0f; /* reused as torsional stiffness K_theta (N*m/deg) */
        b->stall_dtau_filt = b->stall_ref_rate_filt = 0.0f;
        b->stall_stuck_s = 0.0f;
        b->stream_reply_type = 1;
        b->stream_length = (uint8_t)encos_position_command(b->stream_can, b->input.angle_mdeg, 3000u, limit_ma);
        return;
    }

    {
        uint32_t tick = b->input.at[BENCH_TORQUE];
        float dt_ctrl = b->live_mode == MWB_LIVE_STREAM && b->stream_period_ms ? b->stream_period_ms * 0.001f : 0.005f;
        float target_nm = b->stall_target_mnm * 0.001f;
        float measured_nm = b->input.torque_milli * 0.001f;
        float sensor_res = b->v2.dyn_decimals < 7u ? res_table[b->v2.dyn_decimals] : 0.001f;
        float dead = fmaxf(0.03f, fmaxf(sensor_res * 0.6f, 0.002f * fabsf(target_nm)));
        float eff_err, k_theta, rate_deg_s, ref_slope;

        if (!b->stall_pid_seen)
        {
            b->stall_pos_deg = meas_angle_deg;
            b->stall_anchor_deg = meas_angle_deg;
            b->stall_gain_ma_nm = 10.0f; /* conservative default stiffness (N*m/deg) */
            b->stall_last_meas = measured_nm;
            b->stall_last_target = target_nm;
            b->stall_base_ma = (float)meas_angle_deg; /* last angle snapshot for stiffness update */
            b->stall_dtau_filt = 0.0f;
            b->stall_ref_rate_filt = 0.0f;
            b->stall_stuck_s = 0.0f;
            b->stall_pid_at = tick;
            b->stall_pid_seen = 1;
        }

        /* Filtered target slope for smooth feedforward (bounded so square/pulse edges do not kick). */
        ref_slope = clamp((target_nm - b->stall_last_target) / fmaxf(dt_ctrl, 0.002f), -250.0f, 250.0f);
        b->stall_ref_rate_filt += 0.25f * (ref_slope - b->stall_ref_rate_filt);
        b->stall_last_target = target_nm;

        /* Update sensor-tick diagnostics & safe online stiffness K_theta (clamped to [1.0, 80.0] N*m/deg). */
        if (tick != b->stall_pid_at)
        {
            float dt_s = clamp((tick - b->stall_pid_at) * 0.001f, 0.005f, 0.25f);
            float d_tau = measured_nm - b->stall_last_meas;
            float d_ang = (float)(meas_angle_deg - (double)b->stall_base_ma);
            float d_tau_rate = d_tau / dt_s;
            float rev_thresh_nm = fmaxf(2.5f, 0.25f * fabsf(target_nm));
            double rel_pos = b->stall_pos_deg - b->stall_anchor_deg;

            b->stall_dtau_filt += 0.35f * (d_tau_rate - b->stall_dtau_filt);

            /* Live local stiffness k_eff = d(torque)/d(angle): auto-adapts across soft backlash zone and stiff seated teeth! */
            if (fabsf(d_ang) >= 0.16f)
            {
                float k_inst = (d_tau * d_ang) > 0.0f ? clamp(d_tau / d_ang, 1.0f, 80.0f) : 1.2f;
                float alpha = k_inst > b->stall_gain_ma_nm ? 0.50f : 0.30f;
                b->stall_gain_ma_nm += alpha * (k_inst - b->stall_gain_ma_nm);
                b->stall_base_ma = (float)meas_angle_deg;
                b->stall_last_meas = measured_nm;
            }
            else if (fabsf(measured_nm) > fmaxf(5.0f, 0.45f * fabsf(target_nm)))
            {
                b->stall_gain_ma_nm += 0.05f * (fmaxf(b->stall_gain_ma_nm, 8.0f) - b->stall_gain_ma_nm);
            }

            /* Polarity-reversal protection: trip only if torque is opposite to travel AND growing opposite. */
            if (fabs(rel_pos) > 1.5 && fabsf(measured_nm) > rev_thresh_nm &&
                (rel_pos * (double)measured_nm) < 0.0 && (rel_pos * (double)b->stall_dtau_filt) < -0.5)
            {
                b->stall_stuck_s += dt_s;
                if (b->stall_stuck_s >= 0.20f)
                {
                    b->stream_reply_type = 1;
                    b->stream_length = (uint8_t)encos_effort_command(b->stream_can, 0, 0);
                    latch(b, MWB_OVERLOAD);
                    return;
                }
            }
            else
            {
                b->stall_stuck_s = fmaxf(0.0f, b->stall_stuck_s - dt_s * 2.0f);
            }

            b->stall_pid_at = tick;
        }

        k_theta = clamp(b->stall_gain_ma_nm, 1.0f, 80.0f);

        /* 200 Hz Torque -> 20 kHz ENCOS Position-Servo Cascade with live local stiffness & safe anti-slam lead clamp. */
        {
            float in_flight_nm = 0.58f * k_theta * (float)(b->stall_pos_deg - meas_angle_deg);
            float pred_err = target_nm - (measured_nm + in_flight_nm);
            float ff_rate = b->stall_ref_rate_filt / k_theta;
            float fb_rate, lead_clamp_deg;
            eff_err = fabsf(pred_err) < dead ? 0.0f : (pred_err > 0.0f ? pred_err - dead : pred_err + dead);
            fb_rate = (2.8f / k_theta) * eff_err;
            rate_deg_s = clamp(ff_rate + fb_rate, -26.0f, 26.0f);
            lead_clamp_deg = k_theta < 3.5f ? 1.5f : 1.8f;

            b->stall_pos_deg += (double)rate_deg_s * (double)dt_ctrl;
            /* Anti-windup lead clamp: prevents slamming blind into gear tooth wall across all waveforms (const/ramp/triangle/pulse/sine). */
            if (b->stall_pos_deg > meas_angle_deg + (double)lead_clamp_deg) b->stall_pos_deg = meas_angle_deg + (double)lead_clamp_deg;
            if (b->stall_pos_deg < meas_angle_deg - (double)lead_clamp_deg) b->stall_pos_deg = meas_angle_deg - (double)lead_clamp_deg;
            if (b->stall_pos_deg > INT32_MAX / 1000.0) b->stall_pos_deg = INT32_MAX / 1000.0;
            if (b->stall_pos_deg < INT32_MIN / 1000.0) b->stall_pos_deg = INT32_MIN / 1000.0;
        }

        {
            float spd_rpm = clamp(fabsf(rate_deg_s) / 6.0f * 2.2f + 3.0f, 3.0f, 18.0f);
            speed_mrpm = (uint32_t)lroundf(spd_rpm * 1000.0f);
            if (speed_mrpm < 100u) speed_mrpm = 100u;
        }

        b->stream_reply_type = 1;
        b->stream_length = (uint8_t)encos_position_command(
            b->stream_can, (int32_t)llround(b->stall_pos_deg * 1000.0), speed_mrpm, limit_ma);
    }
}

static void regulate_v2(bench *b, uint32_t target_mnm)
{
    const bench_v2_params *p = &b->v2;
    float limit_mv = (float)effective_dac_limit(p);
    if (target_mnm == 0)
    {
        b->integrator = 0.0f;
        b->live_pid_out = 0.0f;
        b->desired_mv = 0.0f;
    }
    else
    {
        float ff = clamp(feedforward_mv(p, target_mnm), 0.0f, limit_mv);
        if (b->input.valid & (1u << BENCH_TORQUE))
        {
            uint32_t tick = b->input.at[BENCH_TORQUE];
            if (!b->pid_seen || tick != b->torque_pid_at)
            {
                float measured = magnitude(b->input.torque_milli) / 1000.0f;
                float error = target_mnm / 1000.0f - measured;
                int low_slip = b->live_mode == MWB_LIVE_STREAM && b->stream_mode != MWB_STREAM_STALL_TORQUE &&
                    (b->input.valid & (1u << BENCH_MOTOR)) && magnitude(b->input.rpm_milli) < 1500;
                /* At low slip, never wind OUT1 UP (error > 0) since stalled torque doesn't reflect brake capacity;
                   however if measured > target (error < 0), ALWAYS allow unloading OUT1 so the brake never deadlocks a stalled motor! */
                if (low_slip && error >= 0.0f)
                {
                    b->derivative = 0.0f;
                }
                else
                {
                    float slope = feedforward_slope(p, target_mnm);
                    float kp = p->kp_x100 * 0.01f;
                    float ki = p->ki_x100 * 0.01f;
                    float kd = p->kd_x100 * 0.01f;
                    float dt = b->pid_seen ? clamp((tick - b->torque_pid_at) * 0.001f, 0.005f, 0.25f) : 0.025f;
                    float slope_meas = b->pid_seen ? (measured - b->last_measured) / dt : 0.0f;
                    float p_term, next_i, raw, ki_eff;
                    if (slope > 0.0f)
                    {
                        /* True slope-normalized PID with measured-rate damping: fast hysteresis rejection + minimal step overshoot across 2.8-500 Nm brakes. */
                        if (p->kp_x100 > 0) kp = 0.45f * slope;
                        if (p->ki_x100 > 0) ki = 3.20f * slope;
                        if (p->kd_x100 > 0) kd = 0.08f * slope;
                    }
                    if (error < -0.04f)
                    {
                        /* Magnetic powder brake hysteresis compensation on unloading ramps (and fast recovery if brake stalled motor). */
                        kp *= 1.35f;
                        ki *= 1.35f;
                    }
                    b->derivative += 0.30f * (slope_meas - b->derivative);
                    p_term = kp * error - kd * b->derivative;
                    /* Do not wind integrator UP while torque is already climbing rapidly during magnetic-coil charging (prevents step/AutoLoad overshoot & stall). */
                    ki_eff = (error > 0.0f && b->derivative > fmaxf(1.5f, 0.15f * (target_mnm * 0.001f))) ? 0.0f : ki;
                    next_i = clamp(b->integrator + ki_eff * error * dt, -limit_mv, limit_mv);
                    raw = ff + p_term + next_i;
                    if ((raw >= 0.0f && raw <= limit_mv) || (raw > limit_mv && error < 0.0f) || (raw < 0.0f && error > 0.0f))
                        b->integrator = next_i;
                    b->live_pid_out = p_term + b->integrator;
                }
                b->torque_pid_at = tick;
                b->last_measured = measured;
                b->pid_seen = 1;
            }
        }
        b->desired_mv = clamp(ff + b->live_pid_out, 0.0f, limit_mv);
    }
    if (p->dac_slew_mv_s == 0) b->slew_mv = b->desired_mv;
    else
    {
        float seconds = b->live_mode == MWB_LIVE_STREAM ? b->stream_period_ms * 0.001f : 0.005f;
        float max_step = p->dac_slew_mv_s * seconds;
        b->slew_mv = clamp(b->desired_mv, b->slew_mv - max_step, b->slew_mv + max_step);
    }
    b->brake_mv = (uint16_t)lroundf(clamp(b->slew_mv, 0.0f, limit_mv));
}

static uint8_t v2_interlock(const bench *b)
{
    const bench_v2_params *p = &b->v2;
    uint16_t mask = p->protect_mask;
    if ((mask & MWB_PROT_BUS_POWER) && (!b->input.power_ok || age(b, BENCH_POWER) > 200))
        return MWB_POWER;
    if ((mask & MWB_PROT_TORQUE_STALE) && b->stage == MWB_LIVE_TRACK &&
        age(b, BENCH_TORQUE) > (p->torque_max_age_ms ? p->torque_max_age_ms : 300u))
        return MWB_TORQUE_STALE;
    if ((mask & MWB_PROT_MOTOR_STALE) && (b->motor_rpm != 0 ||
        (b->live_mode == MWB_LIVE_STREAM && b->stream_mode != MWB_STREAM_REST)) &&
        (b->input.drive_fault || age(b, BENCH_MOTOR) > (p->motor_max_age_ms ? p->motor_max_age_ms : 200u)))
        return MWB_MOTOR_STALE;
    if ((mask & MWB_PROT_OVERLOAD) && p->trip_mnm > 0 && (b->input.valid & (1u << BENCH_TORQUE)) &&
        magnitude(b->input.torque_milli) >= p->trip_mnm)
        return MWB_OVERLOAD;
    if (mask & MWB_PROT_OVERTEMP)
    {
        if (p->ntc_trip_cc > 0 && (b->input.valid & (1u << BENCH_NTC)) && b->input.ntc_cc >= p->ntc_trip_cc)
            return MWB_OVERTEMPERATURE;
        if (p->motor_trip_cc > 0 && (b->input.valid & (1u << BENCH_MOTOR)) &&
            (b->input.motor_cc >= p->motor_trip_cc || b->input.drive_cc >= p->motor_trip_cc))
            return MWB_OVERTEMPERATURE;
    }
    if ((mask & MWB_PROT_DAC_MISMATCH) && b->stage == MWB_LIVE_TRACK &&
        (b->input.dac_fault || age(b, BENCH_DAC) > 100))
        return MWB_DAC_MISMATCH;
    return MWB_NO_FAULT;
}

static int position_load_valid(const bench_v2_params *p, uint32_t target)
{
    if (!target) return 1;
    if (!p->dac_limit_mv || p->dac_limit_mv > p->dac_range_mv || !p->dac_slew_mv_s ||
        !(p->protect_mask & MWB_PROT_OVERLOAD) || p->trip_mnm <= target ||
        !(p->protect_mask & MWB_PROT_BUS_POWER) || !p->bus_min_mv || p->bus_max_mv <= p->bus_min_mv ||
        p->bus_max_mv > POSITION_BUS_SENSE_MAX_MV || p->bus_max_ma > INT32_MAX ||
        p->ff_count < 2 || p->ff_count > MWB_FF_MAX_POINTS ||
        !p->ff[0].torque_mnm || p->dac_bias_mv > p->ff[0].mv ||
        p->ff[p->ff_count - 1].torque_mnm < target) return 0;
    for (unsigned i = 0; i < p->ff_count; ++i)
    {
        if (p->ff[i].mv > p->dac_limit_mv ||
            (i && (p->ff[i].torque_mnm <= p->ff[i - 1].torque_mnm || p->ff[i].mv < p->ff[i - 1].mv))) return 0;
    }
    return 1;
}

static uint8_t position_interlock(const bench *b, uint32_t target)
{
    const bench_v2_params *p = &b->v2;
    uint16_t max_motor_age = p->motor_max_age_ms && p->motor_max_age_ms < POSITION_FEEDBACK_MAX_AGE_MS ?
        p->motor_max_age_ms : POSITION_FEEDBACK_MAX_AGE_MS;
    uint16_t max_torque_age = p->torque_max_age_ms && p->torque_max_age_ms < 300u ? p->torque_max_age_ms : 300u;
    if (!b->input.power_ok || age(b, BENCH_POWER) > 200u) return MWB_POWER;
    if (target && (b->input.bus_mv < p->bus_min_mv || b->input.bus_mv > p->bus_max_mv ||
        (p->bus_max_ma && magnitude(b->input.bus_ma) > p->bus_max_ma))) return MWB_POWER;
    if (b->input.drive_fault || age(b, BENCH_MOTOR) > max_motor_age || age(b, BENCH_ANGLE) > max_motor_age)
        return MWB_MOTOR_STALE;
    if (age(b, BENCH_TORQUE) > max_torque_age) return MWB_TORQUE_STALE;
    if (target && magnitude(b->input.torque_milli) >= p->trip_mnm) return MWB_OVERLOAD;
    if (target && (b->input.dac_fault || age(b, BENCH_DAC) > 100u)) return MWB_DAC_MISMATCH;
    return v2_interlock(b);
}

static uint8_t position_motion_fault(bench *b)
{
    if (!near_i32(b->input.angle_mdeg, b->position_origin_mdeg, POSITION_MAX_TRAVEL_MDEG))
        return MWB_MOTOR_STALE;
    if (magnitude(b->input.rpm_milli) > POSITION_REST_MRPM ||
        near_i32(b->input.angle_mdeg, b->position_target_mdeg, POSITION_ARRIVAL_MDEG))
        b->stable_seen = 0;
    else if (!b->stable_seen)
    {
        b->stable_seen = 1;
        b->stable_at = b->now;
    }
    else if (b->now - b->stable_at >= POSITION_STALL_MS) return MWB_ACQUIRE_TIMEOUT;
    return MWB_NO_FAULT;
}

static void regulate(bench *b, float demand_mnm)
{
    const bench_limits *l = &b->limits;
    uint32_t tick = b->input.at[BENCH_TORQUE];
    float max_step;
    if (!b->pid_seen || tick != b->torque_pid_at)
    {
        float measured = magnitude(b->input.torque_milli) / 1000.0f;
        float error = demand_mnm / 1000.0f - measured;
        float dt = b->pid_seen ? (tick - b->torque_pid_at) * 0.001f : 0.005f;
        float slope = b->pid_seen ? (measured - b->last_measured) / dt : 0;
        float p, i, raw;
        b->derivative += 0.25f * (slope - b->derivative);
        p = l->kp * error - l->kd * b->derivative;
        i = clamp(b->integrator + l->ki * error * dt, 0, l->dac_limit_mv);
        raw = p + i;
        if ((raw >= 0 && raw <= l->dac_limit_mv) || (raw > l->dac_limit_mv && error < 0) || (raw < 0 && error > 0))
            b->integrator = i;
        b->desired_mv = clamp(p + b->integrator, 0, l->dac_limit_mv);
        b->torque_pid_at = tick;
        b->last_measured = measured;
        b->pid_seen = 1;
    }
    max_step = l->dac_slew_mv_s * 0.005f;
    b->slew_mv = clamp(b->desired_mv, b->slew_mv - max_step, b->slew_mv + max_step);
    b->brake_mv = (uint16_t)lroundf(b->slew_mv);
}

static void preload(bench *b)
{
    if (!b->plan.target) return;
    b->ramp_demand = fminf((float)b->plan.target, b->ramp_demand + b->plan.ramp * 0.005f);
    if (b->run_curve)
    {
        /* The float can round INT32_MAX up by one. Cap the reported demand to the plan target. */
        b->curve_target = (uint32_t)b->ramp_demand;
        if (b->curve_target > b->plan.target) b->curve_target = b->plan.target;
    }
    regulate(b, b->ramp_demand);
}

static void run_curve(bench *b, uint32_t elapsed)
{
    uint8_t segment = b->curve_segment;
    uint32_t start_ms = 0, start_target = b->plan.target;
    const bench_curve_segment *end;
    int64_t delta;
    if (elapsed >= b->curve[b->curve_count - 1].end_ms)
    {
        unload(b);
        return;
    }
    while (elapsed >= b->curve[segment].end_ms) ++segment;
    if (segment)
    {
        start_ms = b->curve[segment - 1].end_ms;
        start_target = b->curve[segment - 1].target_mnm;
    }
    end = &b->curve[segment];
    delta = (int64_t)end->target_mnm - start_target;
    b->curve_segment = segment;
    b->curve_elapsed = elapsed;
    b->curve_target = (uint32_t)(start_target + delta * (elapsed - start_ms) / (end->end_ms - start_ms));
    regulate(b, (float)b->curve_target);
}

void bench_tick(bench *b, uint32_t now, const bench_inputs *inputs)
{
    uint8_t fault;
    uint32_t phase_time;
    int at_speed, at_load;
    b->now = now;
    b->input = *inputs;
    uint32_t period = b->live_mode == MWB_LIVE_STREAM ? b->stream_period_ms : MWB_CONTROL_PERIOD_MS;
    if (b->tick_seen && now - b->last_tick > period && busy(b))
        latch(b, MWB_POWER);
    b->last_tick = now;
    b->tick_seen = 1;
    if (bench_active(b))
    {
        if (b->stage == MWB_DEBUG_OPEN || b->stage == MWB_LIVE_TRACK)
        {
            if (now - b->last_heartbeat >= MWB_HEARTBEAT_TIMEOUT_MS) { latch(b, MWB_HEARTBEAT_LOST); return; }
            fault = b->live_mode == MWB_LIVE_POSITION ? position_interlock(b, b->live_target_mnm) : v2_interlock(b);
            if (!fault && b->live_mode == MWB_LIVE_POSITION) fault = position_motion_fault(b);
            if (fault != MWB_NO_FAULT) { latch(b, fault); return; }
            if (b->stage == MWB_DEBUG_OPEN)
            {
                float limit_mv = (float)effective_dac_limit(&b->v2);
                float target_mv = clamp((float)b->live_direct_mv, 0.0f, limit_mv);
                if (b->v2.dac_slew_mv_s == 0) b->slew_mv = target_mv;
                else
                {
                    float max_step = b->v2.dac_slew_mv_s * 0.005f;
                    b->slew_mv = clamp(target_mv, b->slew_mv - max_step, b->slew_mv + max_step);
                }
                b->brake_mv = (uint16_t)lroundf(clamp(b->slew_mv, 0.0f, limit_mv));
            }
            else
            {
                b->curve_elapsed = now - b->phase_at;
                b->curve_target = (b->live_mode == MWB_LIVE_STREAM && b->stream_mode == MWB_STREAM_STALL_TORQUE)
                                      ? magnitude(b->stall_target_mnm)
                                      : b->live_target_mnm;
                if (b->live_mode == MWB_LIVE_POSITION && magnitude(b->input.rpm_milli) < POSITION_LOAD_MIN_MRPM)
                {
                    b->brake_mv = 0;
                    clear_pid(b);
                }
                else if (b->live_mode == MWB_LIVE_STREAM && b->stream_mode == MWB_STREAM_STALL_TORQUE)
                {
                    regulate_direct_mv(b, b->live_direct_mv);
                    regulate_stall_current(b);
                }
                else if (b->live_mode == MWB_LIVE_STREAM && b->live_brake_direct)
                {
                    regulate_direct_mv(b, b->live_direct_mv);
                }
                else regulate_v2(b, b->live_target_mnm);
            }
        }
        else
        {
            fault = !b->offline_running && now - b->last_heartbeat >= MWB_HEARTBEAT_TIMEOUT_MS ?
                    MWB_HEARTBEAT_LOST : interlock(b);
            if (fault != MWB_NO_FAULT) { latch(b, fault); return; }
            phase_time = now - b->phase_at;
            at_speed = near_i32(b->input.rpm_milli, b->plan.speed, b->plan.speed_tol);
            at_load = near_i32((int32_t)magnitude(b->input.torque_milli), (int32_t)b->plan.target, b->plan.torque_tol);
            if (b->stage <= MWB_LOADING && now - b->acquire_at >= b->plan.acquire)
            {
                latch(b, MWB_ACQUIRE_TIMEOUT);
                return;
            }

            switch (b->stage)
            {
            case MWB_SPIN_UP:
                b->motor_rpm = b->plan.speed;
                b->motor_ma = b->plan.ma;
                enter(b, MWB_STABILIZING);
                break;
            case MWB_STABILIZING:
                if (stable(b, at_speed)) enter(b, MWB_LOADING);
                break;
            case MWB_LOADING:
                preload(b);
                if (stable(b, at_speed && at_load && b->ramp_demand >= b->plan.target))
                {
                    enter(b, MWB_HOLDING);
                    if (b->run_curve)
                    {
                        b->curve_segment = 0;
                        b->curve_target = b->plan.target;
                    }
                }
                break;
            case MWB_HOLDING:
                if (b->run_curve)
                {
                    if (at_speed) b->curve_speed_out = 0;
                    else if (!b->curve_speed_out)
                    {
                        b->curve_speed_out = 1;
                        b->curve_speed_out_at = now;
                    }
                    else if (now - b->curve_speed_out_at >= b->plan.acquire)
                    {
                        latch(b, MWB_ACQUIRE_TIMEOUT);
                        return;
                    }
                    run_curve(b, phase_time);
                }
                else if (!at_speed || !at_load) { b->acquire_at = now; enter(b, MWB_LOADING); }
                else if (phase_time >= b->plan.hold) unload(b);
                else preload(b);
                break;
            case MWB_UNLOADING:
                if ((int32_t)(b->input.at[BENCH_TORQUE] - b->phase_at) > 0 &&
                    magnitude(b->input.torque_milli) <= b->plan.unload_tol)
                {
                    zero(b);
                    enter(b, MWB_STOPPING);
                }
                else if (phase_time >= b->plan.unload) { latch(b, MWB_UNLOAD_TIMEOUT); return; }
                break;
            case MWB_STOPPING:
                if (stable(b, near_i32(b->input.rpm_milli, 0, b->plan.speed_tol))) enter(b, MWB_COMPLETE);
                else if (phase_time >= b->plan.stop) { latch(b, MWB_STOP_TIMEOUT); return; }
                break;
            }
        }
    }
    if (b->offline_running && b->stage == MWB_COMPLETE) advance_offline(b);
    apply(b);
    if (now - b->last_publish >= 20)
    {
        b->last_publish = now;
        publish(b, MWB_TELEMETRY_BATCH);
    }
}

static int config_valid(const bench_limits *limits, uint32_t range, uint32_t max, uint32_t trip,
                        uint16_t motor_age, uint16_t torque_age)
{
    return max && max < trip && trip <= range && range <= INT32_MAX &&
           motor_age && motor_age <= 50 && torque_age && torque_age <= 160 &&
           (!limits || (bench_limits_valid(limits) && range == limits->sensor_range_mnm &&
                        max <= limits->safe_torque_mnm && trip <= limits->trip_mnm));
}

static void set_config(bench *b, uint32_t max, uint32_t trip, uint16_t motor_age, uint16_t torque_age)
{
    b->motor_age = motor_age;
    b->torque_age = torque_age;
    b->trip = trip;
    b->max_torque = max;
    b->configured = 1;
    b->planned = 0;
}

static uint8_t configure(bench *b, const uint8_t *data)
{
    uint32_t range = mwb_get_u32(data + MWB_CONFIG_RANGE);
    uint32_t max = mwb_get_u32(data + MWB_CONFIG_MAX_TORQUE);
    uint32_t trip = mwb_get_u32(data + MWB_CONFIG_TRIP);
    uint16_t motor = mwb_get_u16(data + MWB_CONFIG_MAX_MOTOR_AGE);
    uint16_t torque = mwb_get_u16(data + MWB_CONFIG_MAX_TORQUE_AGE);
    if (busy(b) || b->stage == MWB_FAULT_LATCHED) return MWB_WRONG_STATE;
    if (!config_valid(&b->limits, range, max, trip, motor, torque) ||
        data[MWB_CONFIG_HOLD_TRIGGER] != MWB_HOLD_BOTH_STABLE)
        return MWB_UNSAFE_CONFIG;
    set_config(b, max, trip, motor, torque);
    return MWB_OK;
}

static int segment_valid(uint8_t kind, uint32_t duration, uint32_t target, uint32_t previous,
                         uint32_t elapsed, uint32_t max, uint32_t ramp)
{
    uint32_t delta = target > previous ? target - previous : previous - target;
    return (kind == MWB_CURVE_LINEAR || (kind == MWB_CURVE_HOLD && !delta)) &&
           duration && duration <= (uint32_t)INT32_MAX - elapsed && target <= max &&
           (uint64_t)delta * 1000u <= (uint64_t)ramp * duration;
}

static uint8_t prepare_curve(bench *b, const uint8_t *data, const bench_plan *plan)
{
    uint32_t elapsed = 0, previous = plan->target;
    uint8_t count = data[MWB_CURVE_COUNT];
    const uint8_t *segment = data + MWB_CURVE_HEADER;
    for (uint8_t i = 0; i < count; ++i, segment += MWB_CURVE_SEGMENT_SIZE)
    {
        uint8_t kind = segment[MWB_CURVE_SEGMENT_KIND];
        uint32_t duration = mwb_get_u32(segment + MWB_CURVE_SEGMENT_DURATION);
        uint32_t target = mwb_get_u32(segment + MWB_CURVE_SEGMENT_TARGET);
        if (!segment_valid(kind, duration, target, previous, elapsed, b->max_torque, plan->ramp))
            return MWB_UNSAFE_PLAN;
        elapsed += duration;
        b->curve[i].end_ms = elapsed;
        b->curve[i].target_mnm = target;
        previous = target;
    }
    b->curve_count = count;
    return MWB_OK;
}

static int plan_valid(const bench_plan *p, int is_curve, uint32_t max_torque, const bench_limits *limits)
{
    return p->id && p->speed && magnitude(p->speed) <= (limits ? limits->max_speed_mrpm : INT32_MAX) &&
           p->ma >= 100 && p->ma <= (limits ? limits->max_motor_ma : 6553500u) && p->ma % 100 == 0 &&
           p->target <= max_torque && (!p->target || p->ramp) && p->speed_tol &&
           p->speed_tol < magnitude(p->speed) && p->torque_tol && (!p->target || p->torque_tol < p->target) &&
           p->unload_tol && p->unload_tol <= p->torque_tol && p->stable &&
           (is_curve ? p->hold == 0 && p->ramp : p->hold != 0) && p->acquire > p->stable && p->unload && p->stop;
}

static uint8_t prepare(bench *b, const uint8_t *data, int is_curve)
{
    bench_plan p;
    if (busy(b) || b->stage == MWB_FAULT_LATCHED) return MWB_WRONG_STATE;
    if (!b->configured) return MWB_UNSAFE_CONFIG;
    p.id = mwb_get_u32(data + MWB_PLAN_ID);
    p.speed = mwb_get_i32(data + MWB_PLAN_SPEED);
    p.ma = mwb_get_u32(data + MWB_PLAN_CURRENT_LIMIT);
    p.target = mwb_get_u32(data + MWB_PLAN_TORQUE);
    p.ramp = mwb_get_u32(data + MWB_PLAN_RAMP);
    p.speed_tol = mwb_get_u32(data + MWB_PLAN_SPEED_TOLERANCE);
    p.torque_tol = mwb_get_u32(data + MWB_PLAN_TORQUE_TOLERANCE);
    p.stable = mwb_get_u32(data + MWB_PLAN_STABLE_MS);
    p.hold = mwb_get_u32(data + MWB_PLAN_HOLD_MS);
    p.acquire = mwb_get_u32(data + MWB_PLAN_ACQUIRE_TIMEOUT);
    p.unload_tol = mwb_get_u32(data + MWB_PLAN_UNLOAD_TOLERANCE);
    p.unload = mwb_get_u32(data + MWB_PLAN_UNLOAD_TIMEOUT);
    p.stop = mwb_get_u32(data + MWB_PLAN_STOP_TIMEOUT);
    if (!plan_valid(&p, is_curve, b->max_torque, &b->limits)) return MWB_UNSAFE_PLAN;
    if (is_curve)
    {
        uint8_t status = prepare_curve(b, data, &p);
        if (status != MWB_OK) return status;
    }
    else b->curve_count = 0;
    b->plan = p;
    b->planned = 1;
    return MWB_OK;
}

typedef struct {
    bench_plan motion;
    bench_curve_segment curve[MWB_CURVE_MAX_SEGMENTS];
    uint32_t max_torque, trip, rounds;
    uint8_t motor_age, torque_age, count;
} decoded_recipe;

static uint8_t decode_recipe(decoded_recipe *r, const uint8_t *data, uint8_t length, const bench_limits *limits)
{
    uint32_t elapsed = 0, previous;
    uint8_t kind;
    bench_plan *p = &r->motion;
    if (length < MWB_RECIPE_HEADER || length > MWB_RECIPE_MAX_SIZE) return MWB_INVALID_PAYLOAD;
    kind = data[MWB_RECIPE_KIND];
    r->count = data[MWB_RECIPE_COUNT];
    if (r->count > MWB_CURVE_MAX_SEGMENTS || length != MWB_RECIPE_HEADER + r->count * MWB_RECIPE_SEGMENT_SIZE)
        return MWB_INVALID_PAYLOAD;
    r->rounds = mwb_get_u32(data + MWB_RECIPE_ROUNDS);
    r->max_torque = mwb_get_u32(data + MWB_RECIPE_MAX_TORQUE);
    r->trip = mwb_get_u32(data + MWB_RECIPE_TRIP);
    r->motor_age = data[MWB_RECIPE_MAX_MOTOR_AGE];
    r->torque_age = data[MWB_RECIPE_MAX_TORQUE_AGE];
    if (!config_valid(limits, mwb_get_u32(data + MWB_RECIPE_SENSOR_RANGE), r->max_torque, r->trip,
                      r->motor_age, r->torque_age)) return MWB_UNSAFE_CONFIG;
    p->id = 1;
    p->speed = mwb_get_i32(data + MWB_RECIPE_SPEED);
    p->ma = mwb_get_u32(data + MWB_RECIPE_CURRENT_LIMIT);
    p->target = mwb_get_u32(data + MWB_RECIPE_TORQUE);
    p->ramp = mwb_get_u32(data + MWB_RECIPE_RAMP);
    p->speed_tol = mwb_get_u32(data + MWB_RECIPE_SPEED_TOLERANCE);
    p->torque_tol = mwb_get_u32(data + MWB_RECIPE_TORQUE_TOLERANCE);
    p->stable = mwb_get_u32(data + MWB_RECIPE_STABLE_MS);
    p->hold = mwb_get_u32(data + MWB_RECIPE_HOLD_MS);
    p->acquire = mwb_get_u32(data + MWB_RECIPE_ACQUIRE_TIMEOUT);
    p->unload_tol = mwb_get_u32(data + MWB_RECIPE_UNLOAD_TOLERANCE);
    p->unload = mwb_get_u32(data + MWB_RECIPE_UNLOAD_TIMEOUT);
    p->stop = mwb_get_u32(data + MWB_RECIPE_STOP_TIMEOUT);
    if (!plan_valid(p, kind == MWB_RECIPE_CURVE, r->max_torque, limits)) return MWB_UNSAFE_PLAN;
    if (kind == MWB_RECIPE_ENDURANCE)
        return r->count == 0 && r->rounds > 0 && r->rounds <= MWB_RECIPE_MAX_ROUNDS &&
               p->speed == 30000 && p->target == 16500 && p->hold == 30000 ? MWB_OK : MWB_UNSAFE_PLAN;
    if (kind != MWB_RECIPE_CURVE || !r->count || r->rounds != 1) return MWB_UNSAFE_PLAN;
    previous = p->target;
    for (unsigned i = 0; i < r->count; ++i)
    {
        const uint8_t *segment = data + MWB_RECIPE_HEADER + i * MWB_RECIPE_SEGMENT_SIZE;
        uint32_t packed = mwb_get_u32(segment + MWB_RECIPE_SEGMENT_DURATION);
        uint32_t duration = packed & MWB_RECIPE_DURATION_MASK;
        uint32_t target = mwb_get_u32(segment + MWB_RECIPE_SEGMENT_TARGET);
        if (!segment_valid(packed & MWB_RECIPE_LINEAR ? MWB_CURVE_LINEAR : MWB_CURVE_HOLD,
                           duration, target, previous, elapsed, r->max_torque, p->ramp)) return MWB_UNSAFE_PLAN;
        elapsed += duration;
        r->curve[i].end_ms = elapsed;
        r->curve[i].target_mnm = target;
        previous = target;
    }
    return MWB_OK;
}

static uint8_t save_recipe(bench *b, const uint8_t *p, uint8_t length)
{
    decoded_recipe decoded;
    uint8_t status;
    if (busy(b) || b->stage == MWB_FAULT_LATCHED) return MWB_WRONG_STATE;
    status = decode_recipe(&decoded, p, length, NULL);
    if (status != MWB_OK) return status;
    if (!b->storage_write) return MWB_STORAGE_UNAVAILABLE;
    status = b->storage_write(b->storage_context, p + 4, (uint8_t)(length - 4));
    if (status == MWB_OK)
    {
        memcpy(b->recipe, p, length);
        b->recipe_length = length;
    }
    return status;
}

static uint8_t start_blocker(const bench *b)
{
    uint8_t issue = interlock(b);
    if (issue) return issue;
    if (b->stop_pressed) return MWB_EMERGENCY_STOP;
    if (magnitude(b->input.rpm_milli) > b->plan.speed_tol) return MWB_STOP_TIMEOUT;
    if (magnitude(b->input.torque_milli) > b->plan.unload_tol) return MWB_UNLOAD_TIMEOUT;
    return MWB_NO_FAULT;
}

static void begin_motion(bench *b, int new_run)
{
    if (new_run)
    {
        if (++b->run_counter == 0) ++b->run_counter;
        b->run = b->run_counter;
    }
    b->run_curve = b->curve_count != 0;
    b->curve_elapsed = 0;
    b->curve_target = 0;
    b->curve_segment = MWB_CURVE_NO_SEGMENT;
    b->curve_speed_out = 0;
    b->acquire_at = b->last_heartbeat = b->now;
    b->pulse_seen = 0;
    enter(b, MWB_SPIN_UP);
}

static void start_offline(bench *b)
{
    decoded_recipe r;
    if (busy(b) || b->stage == MWB_FAULT_LATCHED ||
        decode_recipe(&r, b->recipe, b->recipe_length, &b->limits) != MWB_OK) return;
    set_config(b, r.max_torque, r.trip, r.motor_age, r.torque_age);
    b->plan = r.motion;
    if (start_blocker(b)) { b->configured = 0; return; }
    b->curve_count = r.count;
    memcpy(b->curve, r.curve, r.count * sizeof r.curve[0]);
    b->offline_round = 1;
    b->offline_rounds = r.rounds;
    b->offline_running = 1;
    begin_motion(b, 1);
}

static void advance_offline(bench *b)
{
    uint8_t issue;
    if (b->offline_stopping || b->run_curve) { end_offline(b); return; }
    b->offline_dwell = 1;
    issue = start_blocker(b);
    if (issue) { latch(b, issue); return; }
    if (b->now - b->phase_at < MWB_RECIPE_DWELL_MS) return;
    if (b->offline_round >= b->offline_rounds) { end_offline(b); return; }
    ++b->offline_round;
    b->offline_dwell = 0;
    begin_motion(b, 0);
}

static void request_stop(bench *b)
{
    if (b->offline_running)
    {
        if (b->offline_dwell) { end_offline(b); return; }
        b->offline_stopping = 1;
    }
    if (b->stage == MWB_DEBUG_OPEN || b->stage == MWB_LIVE_TRACK)
    {
        b->k2_stopped = 1;
        b->live_mode = MWB_LIVE_IDLE;
        b->live_target_mnm = 0;
        b->live_direct_mv = 0;
        b->run_curve = 0;
        zero(b);
        enter(b, MWB_COMPLETE);
        apply(b);
        return;
    }
    if (bench_active(b) && b->stage < MWB_UNLOADING) unload(b);
}

static uint8_t operate(bench *b, const uint8_t *data)
{
    uint32_t reference = mwb_get_u32(data + MWB_CONTROL_REFERENCE);
    switch (data[MWB_CONTROL_ACTION])
    {
    case MWB_START:
        if (busy(b) || b->stage == MWB_FAULT_LATCHED) return MWB_WRONG_STATE;
        if (!b->configured) return MWB_UNSAFE_CONFIG;
        if (!b->planned || reference != b->plan.id) return MWB_WRONG_REFERENCE;
        if (start_blocker(b)) return MWB_INTERLOCK_ACTIVE;
        begin_motion(b, 1);
        return MWB_OK;
    case MWB_STOP:
    case MWB_ESTOP:
        if (b->v2_enabled && data[MWB_CONTROL_ACTION] == MWB_ESTOP)
        {
            latch(b, MWB_EMERGENCY_STOP);
            return MWB_OK;
        }
        if (!busy(b)) return MWB_WRONG_STATE;
        if (reference != b->run) return MWB_WRONG_REFERENCE;
        if (data[MWB_CONTROL_ACTION] == MWB_ESTOP) latch(b, MWB_EMERGENCY_STOP);
        else request_stop(b);
        return MWB_OK;
    case MWB_CLEAR_FAULT:
        if (reference) return MWB_WRONG_REFERENCE;
        if (b->stage != MWB_FAULT_LATCHED) return MWB_WRONG_STATE;
        if (!b->v2_enabled && (interlock(b) || magnitude(b->input.rpm_milli) > b->plan.speed_tol ||
            magnitude(b->input.torque_milli) > b->plan.unload_tol)) return MWB_INTERLOCK_ACTIVE;
        b->fault = MWB_NO_FAULT;
        b->run = b->planned = 0;
        b->run_curve = 0;
        b->live_mode = MWB_LIVE_IDLE;
        b->k2_stopped = 0;
        enter(b, MWB_IDLE);
        b->io.buzz(b->io.context, 0);
        return MWB_OK;
    default: return MWB_INVALID_PAYLOAD;
    }
}

static void send_params(bench *b, uint16_t sequence)
{
    mwb_frame frame = {0};
    uint8_t flags = (b->v2_from_flash ? 1u : 0u) | (b->stop_pressed ? 2u : 0u);
    frame.seq = sequence;
    frame.message = MWB_PARAMS;
    frame.length = MWB_PARAMS_SIZE;
    bench_v2_encode_params(&b->v2, b->boot, flags, frame.payload);
    b->io.transmit(b->io.context, &frame, 1);
}

static uint8_t apply_v2_params(bench *b, const uint8_t *p, uint8_t length)
{
    bench_v2_params next;
    int save_flash = (p[MWB_PARAMS_FLAGS] & 1u) != 0;
    if (!bench_v2_decode_params(&next, p, length)) return MWB_INVALID_PAYLOAD;
    if (b->live_mode == MWB_LIVE_POSITION || b->live_mode == MWB_LIVE_STREAM || (save_flash && busy(b))) return MWB_WRONG_STATE;
    if (save_flash)
    {
        uint8_t blob[4 + MWB_PARAMS_SIZE - 5];
        uint8_t st;
        if (!b->v2_save) return MWB_STORAGE_UNAVAILABLE;
        memcpy(blob, "MWV2", 4);
        memcpy(blob + 4, p + 5, MWB_PARAMS_SIZE - 5);
        st = b->v2_save(b->v2_context, blob, (uint8_t)sizeof blob);
        if (st != MWB_OK) return st;
        b->v2_from_flash = 1;
    }
    b->v2 = next;
    if (b->v2_apply) b->v2_apply(b->v2_context, &b->v2);
    return MWB_OK;
}

static uint8_t handle_zero_torque(bench *b)
{
    if (b->live_mode == MWB_LIVE_POSITION || b->live_mode == MWB_LIVE_STREAM) return MWB_WRONG_STATE;
    if (!(b->input.valid & (1u << BENCH_TORQUE))) return MWB_WRONG_STATE;
    b->v2.dyn_zero_mnm = b->input.raw_torque_milli;
    if (b->v2_apply) b->v2_apply(b->v2_context, &b->v2);
    return MWB_OK;
}

static void handle_live_command(bench *b, const uint8_t *p)
{
    uint8_t mode;
    int32_t speed;
    uint32_t current;
    if (!b->v2_enabled || mwb_get_u32(p) != b->boot) return;
    if (b->stage == MWB_FAULT_LATCHED) return;
    mode = p[MWB_LIVE_MODE];
    if (mode == MWB_LIVE_IDLE || mode == MWB_LIVE_UNLOAD)
    {
        b->k2_stopped = 0;
        b->live_mode = MWB_LIVE_IDLE;
        b->live_target_mnm = 0;
        b->live_direct_mv = 0;
        b->run_curve = 0;
        b->run = 0;
        zero(b);
        enter(b, MWB_IDLE);
        apply(b);
        return;
    }
    if (b->stop_pressed || b->k2_stopped || b->offline_running ||
        b->live_mode == MWB_LIVE_POSITION || b->live_mode == MWB_LIVE_STREAM) return;
    if (mode != MWB_LIVE_DEBUG && mode != MWB_LIVE_TORQUE) return;
    speed = mwb_get_i32(p + MWB_LIVE_SPEED);
    current = speed ? mwb_get_u32(p + MWB_LIVE_CURRENT) : 0;
    if (speed && !current) current = b->v2.motor_limit_ma;
    if (current > ENCOS_SPEED_CURRENT_MAX_MA) return;
    b->last_heartbeat = b->now;
    b->run = mwb_get_u32(p + MWB_LIVE_RUN);
    if (b->run == 0) b->run = 1;
    b->live_mode = mode;
    b->motor_rpm = speed;
    b->motor_ma = current;
    b->live_target_mnm = mwb_get_u32(p + MWB_LIVE_TARGET_TORQUE);
    b->live_direct_mv = mwb_get_u16(p + MWB_LIVE_DAC_MV);
    if (p[MWB_LIVE_FLAGS] & 1u) clear_pid(b);
    if (mode == MWB_LIVE_DEBUG)
    {
        b->run_curve = 0;
        if (b->stage != MWB_DEBUG_OPEN) enter(b, MWB_DEBUG_OPEN);
    }
    else
    {
        b->run_curve = 1;
        b->curve_segment = MWB_CURVE_NO_SEGMENT;
        b->curve_target = b->live_target_mnm;
        if (b->stage != MWB_LIVE_TRACK) enter(b, MWB_LIVE_TRACK);
    }
}

static void send_angle(bench *b, uint16_t sequence)
{
    mwb_frame frame = {0};
    frame.seq = sequence;
    frame.message = MWB_ANGLE;
    frame.length = MWB_ANGLE_SIZE;
    mwb_put_u32(frame.payload, b->boot);
    mwb_put_u32(frame.payload + MWB_ANGLE_TICK, b->now);
    mwb_put_u16(frame.payload + MWB_ANGLE_AGE, age(b, BENCH_ANGLE));
    mwb_put_i32(frame.payload + MWB_ANGLE_VALUE, b->input.angle_mdeg);
    b->io.transmit(b->io.context, &frame, 1);
}

static void send_motor_phase_range(bench *b, uint16_t sequence)
{
    mwb_frame frame = {0};
    uint16_t sample_age = age(b, BENCH_PHASE_RANGE);
    frame.seq = sequence;
    frame.message = MWB_MOTOR_PHASE_RANGE;
    frame.length = MWB_PHASE_RANGE_SIZE;
    mwb_put_u32(frame.payload, b->boot);
    mwb_put_u32(frame.payload + MWB_PHASE_RANGE_TICK, b->now);
    if (b->stage == MWB_IDLE && b->fault == MWB_NO_FAULT && sample_age <= MWB_PHASE_RANGE_MAX_AGE_MS &&
        b->input.phase_range_min_ma < 0 && b->input.phase_range_max_ma > 0)
    {
        mwb_put_i32(frame.payload + MWB_PHASE_RANGE_MIN, b->input.phase_range_min_ma);
        mwb_put_i32(frame.payload + MWB_PHASE_RANGE_MAX, b->input.phase_range_max_ma);
    }
    else sample_age = MWB_UNKNOWN_AGE;
    mwb_put_u16(frame.payload + MWB_PHASE_RANGE_AGE, sample_age);
    b->io.transmit(b->io.context, &frame, 1);
}

static uint8_t handle_position_command(bench *b, const uint8_t *p)
{
    const bench_v2_params *params = &b->v2;
    uint32_t run = mwb_get_u32(p + MWB_POSITION_RUN);
    int32_t target = mwb_get_i32(p + MWB_POSITION_TARGET);
    uint32_t speed = mwb_get_u32(p + MWB_POSITION_SPEED);
    uint32_t current = mwb_get_u32(p + MWB_POSITION_CURRENT);
    uint32_t load = mwb_get_u32(p + MWB_POSITION_TORQUE);
    int active = b->live_mode == MWB_LIVE_POSITION;
    int32_t origin = active ? b->position_origin_mdeg : b->input.angle_mdeg;
    if (!b->position_output || b->stage == MWB_FAULT_LATCHED || b->k2_stopped || b->stop_pressed ||
        (!active && (b->stage != MWB_IDLE || busy(b) || b->brake_mv != 0))) return MWB_WRONG_STATE;
    if (!run || (active && b->run != run)) return MWB_WRONG_REFERENCE;
    if (speed < POSITION_LOAD_MIN_MRPM || speed > POSITION_MAX_SPEED_MRPM ||
        current < 100u || current > ENCOS_POSITION_CURRENT_MAX_MA || current > params->motor_limit_ma ||
        !near_i32(target, origin, POSITION_MAX_TRAVEL_MDEG) ||
        !near_i32(target, b->input.angle_mdeg, POSITION_MAX_TRAVEL_MDEG) ||
        !position_load_valid(params, load)) return MWB_UNSAFE_PLAN;
    if (position_interlock(b, load) != MWB_NO_FAULT) return MWB_INTERLOCK_ACTIVE;
    if (active && (speed != b->position_speed_mrpm || current != b->motor_ma || load != b->live_target_mnm))
        return MWB_WRONG_STATE;
    if (!active || target != b->position_target_mdeg)
    {
        if (magnitude(b->input.rpm_milli) > POSITION_REST_MRPM ||
            (active && !near_i32(b->input.angle_mdeg, b->position_target_mdeg, POSITION_ARRIVAL_MDEG)))
            return MWB_INTERLOCK_ACTIVE;
        b->stable_seen = 0;
    }
    if (!active)
    {
        clear_pid(b);
        b->pulse_seen = 0;
        b->run_curve = 0;
        b->position_origin_mdeg = origin;
        b->run = run;
        b->live_mode = MWB_LIVE_POSITION;
        enter(b, MWB_LIVE_TRACK);
    }
    b->last_heartbeat = b->now;
    b->position_target_mdeg = target;
    b->position_speed_mrpm = speed;
    b->motor_ma = current;
    b->live_target_mnm = load;
    return MWB_OK;
}

static void send_reply(bench *b, const mwb_frame *request, uint8_t status, int cache)
{
    mwb_frame frame = {0};
    frame.message = status == MWB_OK ? MWB_ACK : MWB_NACK;
    frame.seq = request->seq;
    frame.length = MWB_REPLY_SIZE;
    mwb_put_u32(frame.payload, b->boot);
    frame.payload[MWB_REPLY_REQUEST] = request->message;
    frame.payload[MWB_REPLY_STATUS] = status;
    mwb_put_u32(frame.payload + MWB_REPLY_RUN, b->run);
    if (cache)
    {
        b->last_request = *request;
        b->last_reply = frame;
        b->sequenced = 1;
    }
    b->io.transmit(b->io.context, &frame, 1);
}

static void send_saved(bench *b, uint16_t sequence)
{
    mwb_frame frame = {0};
    uint8_t flags = b->keys_mapped ? MWB_RECIPE_KEYS_MAPPED : 0;
    frame.seq = sequence;
    frame.message = MWB_SAVED_RECIPE;
    frame.length = MWB_SAVED_RECIPE_HEADER;
    mwb_put_u32(frame.payload, b->boot);
    if (b->recipe_length)
    {
        decoded_recipe r;
        flags |= MWB_RECIPE_PRESENT;
        if (b->keys_mapped && decode_recipe(&r, b->recipe, b->recipe_length, &b->limits) == MWB_OK)
            flags |= MWB_RECIPE_READY;
        memcpy(frame.payload + MWB_SAVED_RECIPE_HEADER, b->recipe + 4, b->recipe_length - 4u);
        frame.length += (uint8_t)(b->recipe_length - 4u);
    }
    if (b->offline_running) flags |= MWB_RECIPE_RUNNING;
    frame.payload[MWB_SAVED_RECIPE_FLAGS] = flags;
    b->io.transmit(b->io.context, &frame, 1);
}

/* Decode with the same native range endpoints as the direct USB-CAN path before committing any output. */
static uint8_t stream_setpoint(bench *b, const mwb_frame *frame)
{
    const uint8_t *p = frame->payload;
    uint8_t data[8] = {0}, mode = p[MWB_STREAM_MODE], reply = 1;
    uint32_t run = mwb_get_u32(p + MWB_STREAM_RUN), brake_raw = mwb_get_u32(p + MWB_STREAM_BRAKE_MNM);
    uint8_t brake_direct = (brake_raw & MWB_STREAM_BRAKE_DIRECT_MV) != 0u;
    uint32_t brake = brake_direct ? 0u : brake_raw;
    uint16_t direct_mv = brake_direct ? (uint16_t)(brake_raw & 0xFFFFu) : 0u;
    int32_t speed = mwb_get_i32(p + MWB_STREAM_SPEED_MRPM), current = mwb_get_i32(p + MWB_STREAM_CURRENT_MA);
    int32_t pos = mwb_get_i32(p + MWB_STREAM_POSITION_MDEG), torque = mwb_get_i32(p + MWB_STREAM_FF_MNM);
    int active = b->live_mode == MWB_LIVE_STREAM;
    size_t length = 0;
    if (frame->length != MWB_STREAM_SIZE) return MWB_INVALID_PAYLOAD;
    if (mwb_get_u32(p) != b->boot) return MWB_WRONG_BOOT;
    if (!run || (active && b->run != run)) return MWB_WRONG_REFERENCE;
    if (!b->stream_output || b->offline_running || b->k2_stopped || b->stop_pressed ||
        (!active && b->stage != MWB_IDLE)) return MWB_WRONG_STATE;
    if (active && !mwb_seq_is_newer(frame->seq, b->stream_seq)) return MWB_SEQUENCE_REJECTED;
    switch (mode) {
    case MWB_STREAM_REST:
        length = encos_command(data, 0, 0, 1);
        brake = 0;
        brake_direct = 0;
        direct_mv = 0;
        break;
    case MWB_STREAM_SPEED:
        if (current < 0 || (uint32_t)current > b->v2.motor_limit_ma ||
             (speed && current < 100) || current > ENCOS_SPEED_CURRENT_MAX_MA) break;
        reply = speed ? b->v2.can_reply_type : 1;
        length = encos_command(data, speed, (uint32_t)current, reply);
        break;
    case MWB_STREAM_POSITION:
        if (speed > 0 && current > 0 && (uint32_t)current <= b->v2.motor_limit_ma)
            length = encos_position_command(data, pos, (uint32_t)speed, (uint32_t)current);
        break;
    case MWB_STREAM_MIT:
        length = encos_mixed_command(data, &b->drive_ranges, pos, speed, mwb_get_u32(p + MWB_STREAM_KP_X1000),
                                     mwb_get_u32(p + MWB_STREAM_KD_X1000), torque);
        break;
    case MWB_STREAM_CURRENT:
        if (magnitude(current) <= b->v2.motor_limit_ma) length = encos_effort_command(data, 0, current);
        break;
    case MWB_STREAM_MOTOR_TORQUE:
        length = encos_effort_command(data, 1, torque);
        break;
    case MWB_STREAM_STALL_TORQUE:
        if (current > 0 && (uint32_t)current <= b->v2.motor_limit_ma)
        {
            uint16_t lim = effective_dac_limit(&b->v2);
            brake_direct = 1;
            direct_mv = (brake_raw & MWB_STREAM_BRAKE_DIRECT_MV)
                            ? (uint16_t)(brake_raw & 0xFFFFu)
                            : (brake_raw > 0 && brake_raw <= lim ? (uint16_t)brake_raw : lim);
            if (direct_mv > lim) direct_mv = lim;
            brake = 0;
            length = encos_effort_command(data, 0, 0);
        }
        break;
    default: return MWB_INVALID_PAYLOAD;
    }
    if (!length) return MWB_UNSAFE_PLAN;
    if (!active) {
        b->run_curve = b->pulse_seen = 0;
        b->live_mode = MWB_LIVE_STREAM;
        b->run = run;
        enter(b, MWB_LIVE_TRACK);
    }
    if (!active || b->stream_mode != mode || (!brake_direct && !brake && b->live_target_mnm)) {
        int preserve_out1 = active && b->stream_mode != MWB_STREAM_REST && brake_direct && direct_mv > 0;
        uint16_t brake_mv = b->brake_mv;
        float slew_mv = b->slew_mv;
        zero(b);
        if (preserve_out1) {
            b->brake_mv = brake_mv;
            b->slew_mv = slew_mv;
        }
    }
    b->stream_mode = mode;
    b->stream_seq = frame->seq;
    b->stream_length = (uint8_t)length;
    b->stream_reply_type = reply;
    if (mode != MWB_STREAM_STALL_TORQUE || !active) memcpy(b->stream_can, data, sizeof data);
    b->last_heartbeat = b->now;
    b->live_brake_direct = brake_direct;
    b->live_direct_mv = direct_mv;
    b->live_target_mnm = brake;
    if (mode == MWB_STREAM_STALL_TORQUE) {
        b->stall_target_mnm = torque;
        b->stall_limit_ma = current;
    } else {
        b->stall_target_mnm = 0;
        b->stall_limit_ma = 0;
    }
    if (mode == MWB_STREAM_REST) apply(b);
    return MWB_OK;
}

static void extend_caps(const bench *b, mwb_frame *reply)
{
    reply->length = MWB_EXT_SIZE;
    mwb_put_u16(reply->payload + MWB_EXT_MODES, (1u << MWB_STREAM_MODE_COUNT) - 1u);
    mwb_put_u16(reply->payload + MWB_EXT_PERIOD_MS, b->stream_period_ms);
}

static void receive(void *context, const mwb_frame *frame)
{
    bench *b = context;
    const uint8_t *p = frame->payload;
    uint8_t status;
    int extended = b->stream_output && frame->length == 1 && p[0] == 1;
    int drive_temp = b->position_output && frame->length == 1 && p[0] == MWB_REQUEST_DRIVE_TEMP;
    if (frame->message == MWB_GET_CAPS && (frame->length == 0 || extended))
    {
        mwb_frame caps = {0};
        if (!extended) b->drive_temp_telemetry = 0;
        caps.seq = frame->seq;
        caps.message = MWB_CAPS;
        caps.length = MWB_CAPS_SIZE;
        mwb_put_u32(caps.payload, b->boot);
        mwb_put_u32(caps.payload + MWB_CAPS_RUN, b->run);
        caps.payload[MWB_CAPS_STAGE] = b->stage;
        caps.payload[MWB_CAPS_FAULT] = b->fault;
        caps.payload[MWB_CAPS_HAS_SEQ] = b->sequenced;
        mwb_put_u16(caps.payload + MWB_CAPS_LAST_SEQ, b->last_request.seq);
        if (extended) extend_caps(b, &caps);
        b->io.transmit(b->io.context, &caps, 1);
        return;
    }
    if (frame->message == MWB_HEARTBEAT)
    {
        if (!b->offline_running && bench_active(b) && frame->length == MWB_HEARTBEAT_SIZE && mwb_get_u32(p) == b->boot &&
            mwb_get_u32(p + MWB_HEARTBEAT_RUN) == b->run && (!b->pulse_seen || mwb_seq_is_newer(frame->seq, b->pulse_seq)))
        {
            b->pulse_seq = frame->seq;
            b->pulse_seen = 1;
            b->last_heartbeat = b->now;
        }
        return;
    }
    if (b->board_type == MWB_BOARD_V1 && frame->message == MWB_GET_FEATURES && (!frame->length || extended || drive_temp))
    {
        mwb_frame features = {0};
        uint32_t bits = MWB_FEATURE_CURVE | MWB_FEATURE_OFFLINE_RECIPE |
            (b->v2_enabled ? MWB_FEATURE_LIVE_STREAM : 0u) |
            (b->position_output ? (MWB_FEATURE_POSITION | MWB_FEATURE_MOTOR_PHASE_RANGE | MWB_FEATURE_DRIVE_TEMP) : 0u);
        b->drive_temp_telemetry = drive_temp;
        features.seq = frame->seq;
        if (b->stream_output) bits |= MWB_FEATURE_STREAM_MODES;
        features.message = MWB_FEATURES;
        features.length = MWB_FEATURES_SIZE;
        mwb_put_u32(features.payload, b->boot);
        mwb_put_u32(features.payload + MWB_FEATURES_BITS, bits);
        features.payload[MWB_FEATURES_BOARD] = b->board_type;
        features.payload[MWB_FEATURES_FLAGS] = ((b->v2_enabled || bench_limits_valid(&b->limits)) ? MWB_FEATURE_LOCAL_ARMED : 0) |
                                               (b->configured && !b->offline_running ? MWB_FEATURE_CONFIGURED : 0);
        features.payload[MWB_FEATURES_FW_MAJOR] = b->v2_enabled ? 2 : 1;
        features.payload[MWB_FEATURES_FW_MINOR] = b->stream_output ? 4 : (b->v2_enabled ? (b->position_output ? 2 : 0) : 2);
        features.payload[MWB_FEATURES_FW_PATCH] = b->stream_output ? 4 : 0;
        if (b->stream_output && (extended || drive_temp)) extend_caps(b, &features);
        b->io.transmit(b->io.context, &features, 1);
        return;
    }
    if (b->v2_enabled && frame->message == MWB_GET_PARAMS && frame->length == 0)
    {
        send_params(b, frame->seq);
        return;
    }
    if (b->position_output && frame->message == MWB_GET_ANGLE && frame->length == 0)
    {
        send_angle(b, frame->seq);
        return;
    }
    if (b->position_output && frame->message == MWB_GET_MOTOR_PHASE_RANGE && frame->length == 0)
    {
        send_motor_phase_range(b, frame->seq);
        return;
    }
    if (b->v2_enabled && frame->message == MWB_STREAM_SETPOINT)
    {
        status = stream_setpoint(b, frame);
        if (status != MWB_OK) {
            if (b->live_mode == MWB_LIVE_STREAM && (status == MWB_UNSAFE_PLAN || status == MWB_INVALID_PAYLOAD))
                request_stop(b);
            send_reply(b, frame, status, 0);
        }
        return;
    }
    if (b->v2_enabled && frame->message == MWB_LIVE_COMMAND && frame->length == MWB_LIVE_CMD_SIZE)
    {
        handle_live_command(b, p);
        return;
    }
    if (b->board_type == MWB_BOARD_V1 && frame->message == MWB_GET_SAVED_RECIPE && frame->length == 0)
    {
        send_saved(b, frame->seq);
        return;
    }
    if (frame->message != MWB_SET_CONFIG && frame->message != MWB_STEP_PLAN && frame->message != MWB_RUNTIME_CONTROL &&
        !(b->board_type == MWB_BOARD_V1 && (frame->message == MWB_CURVE_PLAN || frame->message == MWB_SAVE_RECIPE)) &&
        !(b->v2_enabled && (frame->message == MWB_SET_PARAMS || frame->message == MWB_ZERO_TORQUE ||
                            frame->message == MWB_POSITION_COMMAND))) return;
    if (frame->length < 4) { send_reply(b, frame, MWB_INVALID_PAYLOAD, 0); return; }
    if (mwb_get_u32(p) != b->boot) { send_reply(b, frame, MWB_WRONG_BOOT, 0); return; }
    if (b->sequenced && !mwb_seq_is_newer(frame->seq, b->last_request.seq))
    {
        if (frame->seq == b->last_request.seq && frame->message == b->last_request.message &&
            frame->length == b->last_request.length && !memcmp(p, b->last_request.payload, frame->length))
            b->io.transmit(b->io.context, &b->last_reply, 1);
        else send_reply(b, frame, MWB_SEQUENCE_REJECTED, 0);
        return;
    }
    if (frame->message == MWB_CURVE_PLAN && !busy(b) && b->stage != MWB_FAULT_LATCHED)
    {
        b->planned = 0;
        b->curve_count = 0;
    }
    if (!mwb_payload_length_valid(frame)) status = MWB_INVALID_PAYLOAD;
    else if (frame->message == MWB_SET_CONFIG) status = configure(b, p);
    else if (frame->message == MWB_SET_PARAMS) status = apply_v2_params(b, p, frame->length);
    else if (frame->message == MWB_ZERO_TORQUE) status = handle_zero_torque(b);
    else if (frame->message == MWB_POSITION_COMMAND) status = handle_position_command(b, p);
    else if (frame->message == MWB_SAVE_RECIPE) status = save_recipe(b, p, frame->length);
    else if (frame->message == MWB_STEP_PLAN || frame->message == MWB_CURVE_PLAN)
        status = prepare(b, p, frame->message == MWB_CURVE_PLAN);
    else status = operate(b, p);
    send_reply(b, frame, status, 1);
}

void bench_enable_v2(bench *b, const bench_v2_params *params, int from_flash,
                     void *context, bench_apply_params apply_cb, bench_store_recipe save_cb)
{
    b->v2_enabled = 1;
    b->v2_from_flash = from_flash != 0;
    b->v2 = *params;
    b->v2_context = context;
    b->v2_apply = apply_cb;
    b->v2_save = save_cb;
}

void bench_enable_position(bench *b, bench_position_output output)
{
    b->position_output = output;
}

void bench_enable_stream(bench *b, uint16_t period_ms, bench_stream_output output)
{
    b->stream_output = period_ms ? output : NULL;
    b->stream_period_ms = period_ms;
}

void bench_feed(bench *b, uint32_t now, const uint8_t *bytes, size_t size)
{
    if (!size) return;
    b->now = now;
    if (now - b->last_byte >= MWB_FRAME_GAP_MS) mwb_reader_reset(&b->reader);
    b->last_byte = now;
    mwb_reader_feed(&b->reader, bytes, size, receive, b);
}

void bench_init(bench *b, uint32_t boot, const bench_limits *limits, const bench_io *io)
{
    memset(b, 0, sizeof(*b));
    b->boot = boot;
    b->limits = *limits;
    b->io = *io;
    apply(b);
    b->io.buzz(b->io.context, 0);
}

void bench_enable_v1(bench *b)
{
    b->board_type = MWB_BOARD_V1;
}

void bench_attach_storage(bench *b, void *context, bench_store_recipe write, const uint8_t *saved, uint8_t length)
{
    decoded_recipe decoded;
    b->storage_context = context;
    b->storage_write = write;
    b->recipe_length = 0;
    if (!saved || length < MWB_RECIPE_HEADER - 4u || length > MWB_RECIPE_MAX_SIZE - 4u) return;
    mwb_put_u32(b->recipe, b->boot);
    memcpy(b->recipe + 4, saved, length);
    if (decode_recipe(&decoded, b->recipe, (uint8_t)(length + 4u), NULL) == MWB_OK)
        b->recipe_length = (uint8_t)(length + 4u);
}

void bench_enable_keys(bench *b) { b->keys_mapped = 1; }

void bench_local_keys(bench *b, uint32_t now, int start_pressed, int stop_pressed)
{
    const uint32_t debounce_ms = 35;
    uint8_t pressed = start_pressed != 0;
    if (!b->keys_mapped) return;
    b->now = now;
    b->stop_pressed = stop_pressed != 0;
    if (!b->keys_seen || pressed != b->start_pressed)
    {
        b->keys_seen = 1;
        b->start_pressed = pressed;
        b->start_changed_at = now;
    }
    if (stop_pressed)
    {
        b->start_ready = 0;
        request_stop(b);
        return;
    }
    if (now - b->start_changed_at < debounce_ms) return;
    if (!pressed) { b->start_ready = 1; return; }
    if (!b->start_ready) return;
    b->start_ready = 0;
    start_offline(b);
}
