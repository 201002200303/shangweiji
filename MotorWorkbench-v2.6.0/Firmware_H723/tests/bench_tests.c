#include "bench.h"
#include "board_profile.h"
#include "devices.h"
#include "motor_mailbox.h"
#include "../src/flash_crc32.h"

#include <assert.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>

#undef assert
#define assert(condition) do { if (!(condition)) { \
    fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #condition); exit(1); \
} } while (0)

typedef struct {
    bench board;
    bench_inputs input;
    mwb_frame last, alarm;
    uint16_t mv;
    int32_t speed;
    uint32_t ma, now;
    int32_t position_target;
    uint32_t position_speed, position_calls;
    int buzzer;
    uint16_t seq, heartbeat_seq;
    uint32_t heartbeat_at;
    uint8_t stream_can[8], stream_length, stream_mode;
    uint32_t stream_calls;
    int send_heartbeats, torque_online, motor_online, angle_online;
} fixture;

static bench_limits calibrated(void)
{
    const bench_limits limits = { 1, 5000, 1200, 1000, 50000, 30000, 40000,
        50000, 3000, 7500, 6500, 70, 35, 5 };
    return limits;
}

static void drive(void *ctx, uint16_t mv, int32_t speed, uint32_t ma)
{
    fixture *f = ctx;
    f->mv = mv;
    f->speed = speed;
    f->ma = ma;
}

static void drive_position(void *ctx, uint16_t mv, int32_t angle, uint32_t speed, uint32_t ma)
{
    fixture *f = ctx;
    drive(ctx, mv, 0, ma);
    f->position_target = angle;
    f->position_speed = speed;
    ++f->position_calls;
}
static void tx(void *ctx, const mwb_frame *frame, int priority)
{
    fixture *f = ctx;
    f->last = *frame;
    if (frame->message == MWB_EVENT_ALARM)
    {
        assert(priority && !f->mv && !f->speed && !f->ma);
        f->alarm = *frame;
    }
}
static void buzz(void *ctx, int value) { ((fixture *)ctx)->buzzer = value; }

static void feed(fixture *f, const mwb_frame *frame)
{
    uint8_t bytes[MWB_MAX_FRAME];
    size_t size = mwb_encode(frame, bytes, sizeof bytes);
    assert(size > 5);
    bench_feed(&f->board, f->now, bytes, 5);
    bench_feed(&f->board, f->now, bytes + 5, size - 5);
}

static void step(fixture *f, int32_t speed, int32_t torque)
{
    uint8_t can[8] = {0}, sensor[9] = {1, 3, 4};
    const dyn200 dev = { DYN200_MODBUS, 1, 3, 0, 1, NULL, NULL };
    uint32_t data = (uint32_t)torque;
    encos_feedback motor;
    f->now += 5;
    if (f->motor_online)
    {
        (void)encos_command(can, speed ? speed : 1000, 2200, 3);
        if (!speed) can[1] = can[2] = can[3] = can[4] = 0;
        can[0] = 0x60; can[5] = 0; can[6] = 10; can[7] = 100;
        assert(encos_feedback_decode(can, 8, 3, 18000, 10000, NULL, &motor) == 1);
        f->input.rpm_milli = motor.milli_rpm;
        f->input.motor_ma = motor.milli_amp;
        f->input.motor_cc = motor.motor_cc;
        f->input.at[BENCH_MOTOR] = f->now;
    }
    if (f->torque_online && f->now % 40 == 0)
    {
        sensor[3] = (uint8_t)(data >> 24); sensor[4] = (uint8_t)(data >> 16);
        sensor[5] = (uint8_t)(data >> 8); sensor[6] = (uint8_t)data;
        mwb_put_u16(sensor + 7, mwb_crc16(sensor, 7));
        assert(dyn200_sample(&dev, sensor, sizeof sensor, &f->input.torque_milli, NULL));
        f->input.at[BENCH_TORQUE] = f->now;
    }
    if (f->angle_online) f->input.at[BENCH_ANGLE] = f->now;
    f->input.at[BENCH_DAC] = f->input.at[BENCH_POWER] = f->input.at[BENCH_NTC] = f->now;
    if (f->send_heartbeats && bench_active(&f->board) && f->now - f->heartbeat_at >= 200)
    {
        mwb_frame pulse = {0};
        pulse.message = MWB_HEARTBEAT; pulse.length = MWB_HEARTBEAT_SIZE; pulse.seq = f->heartbeat_seq++;
        mwb_put_u32(pulse.payload, f->board.boot);
        mwb_put_u32(pulse.payload + MWB_HEARTBEAT_RUN, f->board.run);
        feed(f, &pulse);
        f->heartbeat_at = f->now;
    }
    bench_tick(&f->board, f->now, &f->input);
}

static void init(fixture *f, uint32_t boot)
{
    memset(f, 0, sizeof *f);
    bench_io io = {f, drive, tx, buzz};
    bench_limits limits = calibrated();
    f->seq = 65534;
    f->send_heartbeats = 1;
    f->motor_online = f->torque_online = 1;
    f->input.valid = 31;
    f->input.power_ok = 1;
    f->input.ntc_cc = 2500;
    f->input.bus_mv = 48000;
    bench_init(&f->board, boot, &limits, &io);
    for (unsigned i = 0; i < 8; ++i) step(f, 0, 0);
}

static void config_plan(fixture *f)
{
    mwb_frame cfg = {0}, plan = {0};
    const uint32_t fields[] = {7, 30000, 2200, 16500, 60000, 1000, 500, 50, 30000, 2000, 125, 1000, 1500};
    cfg.message = MWB_SET_CONFIG; cfg.seq = f->seq++; cfg.length = MWB_CONFIG_SIZE;
    mwb_put_u32(cfg.payload, f->board.boot);
    mwb_put_u32(cfg.payload + MWB_CONFIG_RANGE, 50000);
    mwb_put_u32(cfg.payload + MWB_CONFIG_MAX_TORQUE, 30000);
    mwb_put_u32(cfg.payload + MWB_CONFIG_TRIP, 40000);
    mwb_put_u16(cfg.payload + MWB_CONFIG_MAX_MOTOR_AGE, 50);
    mwb_put_u16(cfg.payload + MWB_CONFIG_MAX_TORQUE_AGE, 160);
    cfg.payload[MWB_CONFIG_HOLD_TRIGGER] = MWB_HOLD_BOTH_STABLE;
    feed(f, &cfg);
    assert(f->last.message == MWB_ACK);

    plan.message = MWB_STEP_PLAN; plan.seq = f->seq++; plan.length = MWB_PLAN_SIZE;
    mwb_put_u32(plan.payload, f->board.boot);
    for (size_t i = 0; i < sizeof fields / sizeof fields[0]; ++i) mwb_put_u32(plan.payload + 4 + i * 4, fields[i]);
    feed(f, &plan);
    assert(f->last.message == MWB_ACK);
}

static mwb_frame control(fixture *f, uint8_t action, uint32_t reference)
{
    mwb_frame frame = {0};
    frame.message = MWB_RUNTIME_CONTROL; frame.seq = f->seq++; frame.length = MWB_CONTROL_SIZE;
    mwb_put_u32(frame.payload, f->board.boot);
    frame.payload[MWB_CONTROL_ACTION] = action;
    mwb_put_u32(frame.payload + MWB_CONTROL_REFERENCE, reference);
    feed(f, &frame);
    return frame;
}

static void init_position(fixture *f)
{
    bench_v2_params params;
    init(f, 42);
    bench_enable_v1(&f->board);
    bench_v2_defaults(&params);
    params.motor_limit_ma = 3000;
    params.dac_limit_mv = 1200;
    params.protect_mask = MWB_PROT_OVERLOAD | MWB_PROT_BUS_POWER;
    params.trip_mnm = 15000;
    params.bus_min_mv = 44000;
    params.bus_max_mv = 51000;
    params.bus_max_ma = 5000;
    params.ff_count = 3;
    params.ff[0] = (bench_ff_point){5000, 600};
    params.ff[1] = (bench_ff_point){10000, 1000};
    params.ff[2] = (bench_ff_point){12000, 1200};
    bench_enable_v2(&f->board, &params, 0, NULL, NULL, NULL);
    bench_enable_position(&f->board, drive_position);
    bench_enable_keys(&f->board);
    f->angle_online = 1;
    f->input.valid |= 1u << BENCH_ANGLE;
    f->input.angle_mdeg = -90000;
    step(f, 0, 0);
}

static mwb_frame position_command(fixture *f, uint32_t run, int32_t angle,
                                  uint32_t speed, uint32_t current, uint32_t load, uint8_t status)
{
    mwb_frame frame = {0};
    frame.message = MWB_POSITION_COMMAND;
    frame.seq = f->seq++;
    frame.length = MWB_POSITION_CMD_SIZE;
    mwb_put_u32(frame.payload, f->board.boot);
    mwb_put_u32(frame.payload + MWB_POSITION_RUN, run);
    mwb_put_i32(frame.payload + MWB_POSITION_TARGET, angle);
    mwb_put_u32(frame.payload + MWB_POSITION_SPEED, speed);
    mwb_put_u32(frame.payload + MWB_POSITION_CURRENT, current);
    mwb_put_u32(frame.payload + MWB_POSITION_TORQUE, load);
    feed(f, &frame);
    assert(f->last.seq == frame.seq && f->last.message == (status == MWB_OK ? MWB_ACK : MWB_NACK));
    assert(f->last.payload[MWB_REPLY_REQUEST] == MWB_POSITION_COMMAND && f->last.payload[MWB_REPLY_STATUS] == status);
    return frame;
}

static void motor_phase_range(void)
{
    fixture f;
    mwb_frame query = {0};
    init_position(&f);
    query.message = MWB_GET_MOTOR_PHASE_RANGE;
    query.seq = 18;
    feed(&f, &query);
    assert(f.last.message == MWB_MOTOR_PHASE_RANGE && f.last.seq == query.seq);
    assert(mwb_payload_length_valid(&f.last) && mwb_get_u32(f.last.payload) == f.board.boot);
    assert(mwb_get_u16(f.last.payload + MWB_PHASE_RANGE_AGE) == MWB_UNKNOWN_AGE);
    assert(!mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MIN) && !mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MAX));

    f.input.phase_range_min_ma = -60000;
    f.input.phase_range_max_ma = 45000;
    f.input.at[BENCH_PHASE_RANGE] = f.now;
    f.input.valid |= 1u << BENCH_PHASE_RANGE;
    step(&f, 0, 0);
    feed(&f, &query);
    assert(mwb_get_u16(f.last.payload + MWB_PHASE_RANGE_AGE) == 5);
    assert(mwb_get_u32(f.last.payload + MWB_PHASE_RANGE_TICK) == f.now);
    assert(mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MIN) == -60000);
    assert(mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MAX) == 45000);
    assert(!f.board.sequenced && !f.position_calls && !f.mv && !f.ma);

    f.input.at[BENCH_PHASE_RANGE] = f.now - MWB_PHASE_RANGE_MAX_AGE_MS;
    step(&f, 0, 0);
    feed(&f, &query);
    assert(mwb_get_u16(f.last.payload + MWB_PHASE_RANGE_AGE) == MWB_UNKNOWN_AGE);
    f.input.at[BENCH_PHASE_RANGE] = f.now;
    step(&f, 0, 0);
    (void)position_command(&f, 9, 270000, 30000, 2500, 0, MWB_OK);
    feed(&f, &query);
    assert(mwb_get_u16(f.last.payload + MWB_PHASE_RANGE_AGE) == MWB_UNKNOWN_AGE);
    assert(!mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MIN) && !mwb_get_i32(f.last.payload + MWB_PHASE_RANGE_MAX));
    puts("PASS: read-only motor phase range availability, freshness and active-run gating");
}

static void copy_frame(void *context, const mwb_frame *frame)
{
    *(mwb_frame *)context = *frame;
}

static void drive_temperature_telemetry(void)
{
    fixture f;
    mwb_frame query = {0}, decoded = {0};
    mwb_reader reader;
    uint8_t wire[MWB_MAX_FRAME];
    size_t length;
    const uint8_t *sample = decoded.payload + MWB_BATCH_HEADER;
    init_position(&f);
    f.input.drive_cc = -350;
    f.input.drive_temp_valid = 1;
    for (unsigned i = 0; i < 4; ++i) step(&f, 0, 0);
    assert(f.last.message == MWB_TELEMETRY_BATCH && f.last.length == MWB_BATCH_HEADER + MWB_SAMPLE_SIZE);

    query.message = MWB_GET_FEATURES;
    feed(&f, &query);
    assert(mwb_get_u32(f.last.payload + MWB_FEATURES_BITS) & MWB_FEATURE_DRIVE_TEMP);
    query.length = 1;
    query.payload[0] = MWB_REQUEST_DRIVE_TEMP;
    assert(mwb_payload_length_valid(&query));
    feed(&f, &query);
    for (unsigned i = 0; i < 4; ++i) step(&f, 0, 0);
    assert(f.last.message == MWB_POSITION_TELEMETRY && f.last.length == 61);
    assert(mwb_payload_length_valid(&f.last));
    length = mwb_encode(&f.last, wire, sizeof wire);
    assert(length == 61 + MWB_FRAME_OVERHEAD && wire[6] == 61);
    mwb_reader_reset(&reader);
    mwb_reader_feed(&reader, wire, length, copy_frame, &decoded);
    assert(decoded.message == MWB_POSITION_TELEMETRY && mwb_payload_length_valid(&decoded));
    assert(mwb_get_u16(sample + MWB_POSITION_SAMPLE_AGE) == 0);
    assert(mwb_get_i32(sample + MWB_POSITION_SAMPLE_ANGLE) == -90000);
    assert(mwb_get_i16(sample + MWB_POSITION_SAMPLE_DRIVE_CENTIC) == -350);

    f.input.drive_temp_valid = 0;
    for (unsigned i = 0; i < 4; ++i) step(&f, 0, 0);
    assert(f.last.message == MWB_POSITION_TELEMETRY && f.last.length == 59 && mwb_payload_length_valid(&f.last));
    query.message = MWB_GET_CAPS;
    query.length = 0;
    feed(&f, &query);
    f.input.drive_temp_valid = 1;
    for (unsigned i = 0; i < 4; ++i) step(&f, 0, 0);
    assert(f.last.message == MWB_TELEMETRY_BATCH && f.last.length == MWB_BATCH_HEADER + MWB_SAMPLE_SIZE);
    puts("PASS: negotiated position telemetry carries signed MOS temperature and retains legacy formats");
}

static void position_cycle(void)
{
    fixture f;
    mwb_frame query = {0}, command, params = {0}, live = {0};
    const uint8_t *sample = f.last.payload + MWB_BATCH_HEADER;
    init_position(&f);
    query.message = MWB_GET_FEATURES;
    feed(&f, &query);
    assert(f.last.message == MWB_FEATURES && f.last.payload[MWB_FEATURES_FW_MINOR] == 2);
    assert((mwb_get_u32(f.last.payload + MWB_FEATURES_BITS) & (MWB_FEATURE_POSITION | MWB_FEATURE_MOTOR_PHASE_RANGE)) ==
           (MWB_FEATURE_POSITION | MWB_FEATURE_MOTOR_PHASE_RANGE));
    query.message = MWB_GET_ANGLE;
    query.seq = 17;
    feed(&f, &query);
    assert(f.last.message == MWB_ANGLE && f.last.seq == query.seq && f.last.length == MWB_ANGLE_SIZE);
    assert(mwb_get_u32(f.last.payload) == f.board.boot && mwb_get_u32(f.last.payload + MWB_ANGLE_TICK) == f.now);
    assert(mwb_get_u16(f.last.payload + MWB_ANGLE_AGE) == 0 && mwb_get_i32(f.last.payload + MWB_ANGLE_VALUE) == -90000);

    (void)position_command(&f, 9, 270000, 30000, 0, 10000, MWB_UNSAFE_PLAN);
    (void)position_command(&f, 9, 270000, 30000, 3100, 10000, MWB_UNSAFE_PLAN);
    (void)position_command(&f, 9, 270000, 117001, 2500, 10000, MWB_UNSAFE_PLAN);
    (void)position_command(&f, 9, 270000, 30000, 2500, 12500, MWB_UNSAFE_PLAN);
    (void)position_command(&f, 9, 271001, 30000, 2500, 10000, MWB_UNSAFE_PLAN);
    step(&f, 600, 0);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_INTERLOCK_ACTIVE);
    step(&f, 0, 0);

    command = position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    assert(mwb_get_u32(f.last.payload + MWB_REPLY_RUN) == 9 && f.board.stage == MWB_LIVE_TRACK);
    feed(&f, &command);
    assert(f.last.message == MWB_ACK && f.board.run == 9);
    step(&f, 0, 0);
    assert(f.position_calls && f.position_target == 270000 && f.position_speed == 30000 && f.ma == 2500 && f.mv == 0);
    assert(f.last.message == MWB_POSITION_TELEMETRY && f.last.length == MWB_BATCH_HEADER + MWB_POSITION_SAMPLE_SIZE);
    assert(mwb_payload_length_valid(&f.last) && mwb_get_u32(f.last.payload + MWB_BATCH_RUN) == 9);
    assert(mwb_get_u16(sample + MWB_POSITION_SAMPLE_AGE) == 0 && mwb_get_i32(sample + MWB_POSITION_SAMPLE_ANGLE) == -90000);

    (void)position_command(&f, 10, 270000, 30000, 2500, 10000, MWB_WRONG_REFERENCE);
    (void)position_command(&f, 9, -90000, 30000, 2500, 10000, MWB_INTERLOCK_ACTIVE);
    (void)control(&f, MWB_START, 0);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_STATE);
    params.message = MWB_SET_PARAMS;
    params.seq = f.seq++;
    params.length = MWB_PARAMS_SIZE;
    bench_v2_encode_params(&f.board.v2, f.board.boot, 0, params.payload);
    mwb_put_u32(params.payload + MWB_PARAMS_MOTOR_LIMIT, 30000);
    feed(&f, &params);
    assert(f.last.message == MWB_NACK && f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_STATE);
    assert(f.board.v2.motor_limit_ma == 3000);

    live.message = MWB_LIVE_COMMAND;
    live.length = MWB_LIVE_CMD_SIZE;
    mwb_put_u32(live.payload, f.board.boot);
    live.payload[MWB_LIVE_MODE] = MWB_LIVE_DEBUG;
    mwb_put_u16(live.payload + MWB_LIVE_DAC_MV, 5000);
    feed(&f, &live);
    assert(f.board.live_mode == MWB_LIVE_POSITION && f.board.run == 9);

    f.input.angle_mdeg = 0;
    step(&f, 25000, 0);
    assert(f.mv > 0 && f.mv <= f.board.v2.dac_limit_mv);
    f.input.angle_mdeg = 270000;
    step(&f, 600, 0);
    assert(f.mv == 0);
    (void)position_command(&f, 9, -90000, 30000, 2500, 10000, MWB_INTERLOCK_ACTIVE);
    step(&f, 0, 0);
    assert(f.mv == 0);
    (void)position_command(&f, 9, -90000, 30000, 2500, 10000, MWB_OK);
    f.input.angle_mdeg = 160000;
    step(&f, -20000, 0);
    assert(f.position_target == -90000 && f.mv > 0);
    bench_local_keys(&f.board, f.now, 0, 1);
    assert(f.board.stage == MWB_COMPLETE && f.board.run == 9 && !f.mv && !f.ma);
    (void)position_command(&f, 9, -90000, 30000, 2500, 10000, MWB_WRONG_STATE);
    live.payload[MWB_LIVE_MODE] = MWB_LIVE_IDLE;
    feed(&f, &live);
    assert(f.board.stage == MWB_IDLE && f.board.run == 0 && !f.mv && !f.ma);
    puts("PASS: position capability, angle packet, guarded start and reversal, motion-only load and K2 stop");
}

static void position_faults(void)
{
    fixture f;
    init_position(&f);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    f.angle_online = 0;
    for (unsigned i = 0; i < 41; ++i) step(&f, 10000, 0);
    assert(f.board.stage == MWB_FAULT_LATCHED && f.board.fault == MWB_MOTOR_STALE);
    assert(f.alarm.message == MWB_EVENT_ALARM && mwb_get_u32(f.alarm.payload + MWB_BATCH_RUN) == 9);

    init_position(&f);
    f.board.v2.protect_mask = MWB_PROT_BUS_POWER;
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_UNSAFE_PLAN);
    f.board.v2.protect_mask = MWB_PROT_OVERLOAD;
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_UNSAFE_PLAN);
    f.board.v2.protect_mask = MWB_PROT_OVERLOAD | MWB_PROT_BUS_POWER;
    f.board.v2.bus_min_mv = 0;
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_UNSAFE_PLAN);
    f.board.v2.bus_min_mv = 44000;
    f.board.v2.dac_limit_mv = 0;
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_UNSAFE_PLAN);
    f.board.v2.dac_limit_mv = 1200;
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    for (unsigned i = 0; i < 7; ++i) step(&f, 10000, 16000);
    assert(f.board.fault == MWB_OVERLOAD);

    init_position(&f);
    f.input.bus_mv = 51500;
    step(&f, 0, 0);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_INTERLOCK_ACTIVE);
    f.input.bus_mv = 48000;
    step(&f, 0, 0);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    f.input.bus_ma = -5500;
    step(&f, 10000, 0);
    assert(f.board.fault == MWB_POWER && !f.mv && !f.ma);

    init_position(&f);
    (void)position_command(&f, 9, 270000, 30000, 2500, 0, MWB_OK);
    f.send_heartbeats = 0;
    for (unsigned i = 0; i < 120; ++i) step(&f, 10000, 0);
    assert(f.board.fault == MWB_HEARTBEAT_LOST);

    init_position(&f);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    for (unsigned i = 0; i < 400; ++i) step(&f, 0, 0);
    assert(f.board.fault == MWB_NO_FAULT && f.ma && !f.mv);
    step(&f, 0, 0);
    assert(f.board.fault == MWB_ACQUIRE_TIMEOUT && !f.mv && !f.ma);

    init_position(&f);
    (void)position_command(&f, 9, 270000, 30000, 2500, 10000, MWB_OK);
    f.input.angle_mdeg = 270000;
    for (unsigned i = 0; i < 420; ++i) step(&f, 0, 0);
    assert(f.board.fault == MWB_NO_FAULT && f.ma && !f.mv);
    puts("PASS: position bus window, load validation, stale angle, overload, heartbeat and off-target stall");
}

static void start(fixture *f)
{
    config_plan(f);
    mwb_frame first = control(f, MWB_START, 7);
    assert(f->last.message == MWB_ACK && f->board.run == 1 && f->board.stage == MWB_SPIN_UP);
    feed(f, &first);
    assert(f->last.message == MWB_ACK && f->board.run == 1);
    first.payload[MWB_CONTROL_ACTION] = MWB_STOP;
    feed(f, &first);
    assert(f->last.payload[MWB_REPLY_STATUS] == MWB_SEQUENCE_REJECTED);
}

static void normal(void)
{
    fixture f;
    init(&f, 1);
    start(&f);
    for (unsigned i = 0; i < 16; ++i) step(&f, 0, 0);
    assert(f.board.stage == MWB_STABILIZING && !f.mv && f.speed == 30000);
    for (unsigned i = 0; i < 45; ++i) step(&f, 30000, 0);
    assert(f.board.stage == MWB_LOADING && f.mv > 0 && f.mv <= 1200);
    for (unsigned i = 0; i < 32; ++i) step(&f, 30000, 16500);
    assert(f.board.stage == MWB_HOLDING);
    step(&f, 0, 16500);
    assert(f.board.stage == MWB_LOADING);
    while (f.board.stage == MWB_LOADING) step(&f, 30000, 16500);
    assert(f.board.stage == MWB_HOLDING);
    for (unsigned i = 0; i < 5999; ++i) step(&f, 30000, 16500);
    assert(f.board.stage == MWB_HOLDING);
    step(&f, 30000, 16500);
    assert(f.board.stage == MWB_UNLOADING && !f.mv && f.speed);
    step(&f, 30000, 16500);
    assert(f.board.stage == MWB_UNLOADING && f.speed);
    for (unsigned i = 0; i < 8; ++i) step(&f, 30000, 0);
    assert(f.board.stage == MWB_STOPPING && !f.speed && !f.ma);
    for (unsigned i = 0; i < 14; ++i) step(&f, 0, 0);
    assert(f.board.stage == MWB_COMPLETE && !f.buzzer);
    puts("PASS: 30 rpm / 16.5 N*m, 30 s dual-qualified hold, reacquisition, output limit and measured stop");
}

static void fault_cases(void)
{
    fixture f;
    init(&f, 7);
    start(&f);
    for (unsigned i = 0; i < 8; ++i) step(&f, 30000, -40000);
    assert(f.board.stage == MWB_FAULT_LATCHED && f.board.fault == MWB_OVERLOAD && f.buzzer);
    assert(f.alarm.payload[MWB_BATCH_HEADER + MWB_SAMPLE_FAULT] == MWB_OVERLOAD);
    (void)control(&f, MWB_CLEAR_FAULT, 0);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_INTERLOCK_ACTIVE);
    for (unsigned i = 0; i < 8; ++i) step(&f, 0, 0);
    (void)control(&f, MWB_CLEAR_FAULT, 0);
    assert(f.last.message == MWB_ACK && f.board.stage == MWB_IDLE && !f.buzzer && !f.board.planned);

    init(&f, 8);
    start(&f);
    f.send_heartbeats = 0;
    for (unsigned i = 0; i < 119; ++i) step(&f, 30000, 0);
    assert(bench_active(&f.board));
    step(&f, 30000, 0);
    assert(f.board.stage == MWB_FAULT_LATCHED && f.board.fault == MWB_HEARTBEAT_LOST);
    assert(!f.speed && !f.ma && !f.mv);

    init(&f, 9);
    start(&f);
    f.torque_online = 0;
    for (unsigned i = 0; i < 33; ++i) step(&f, 30000, 0);
    assert(f.board.fault == MWB_TORQUE_STALE && f.alarm.message == MWB_EVENT_ALARM &&
        mwb_get_u16(f.alarm.payload + MWB_BATCH_HEADER + MWB_SAMPLE_TORQUE_AGE) == 165);
    init(&f, 11);
    start(&f);
    (void)control(&f, MWB_ESTOP, f.board.run);
    assert(f.board.fault == MWB_EMERGENCY_STOP && !f.ma && !f.mv);
    puts("PASS: firmware overload, 600 ms heartbeat expiry, stale torque age, synchronous ESTOP and manual CLEAR_FAULT");
}

static mwb_frame curve_plan(fixture *f)
{
    const uint32_t fields[] = {8, 30000, 2200, 5000, 60000, 1000, 500, 50, 0, 2000, 125, 1000, 1500};
    const uint32_t milliseconds[] = {10000, 2000, 5000, 2000, 10000, 2000, 10000};
    const uint32_t targets[] = {5000, 10000, 10000, 15000, 15000, 10000, 10000};
    mwb_frame plan = {0};
    plan.message = MWB_CURVE_PLAN;
    plan.seq = f->seq++;
    plan.length = MWB_CURVE_HEADER + 7 * MWB_CURVE_SEGMENT_SIZE;
    mwb_put_u32(plan.payload, f->board.boot);
    for (size_t i = 0; i < sizeof fields / sizeof fields[0]; ++i)
        mwb_put_u32(plan.payload + 4 + i * 4, fields[i]);
    plan.payload[MWB_CURVE_COUNT] = 7;
    for (unsigned i = 0; i < 7; ++i)
    {
        uint8_t *segment = plan.payload + MWB_CURVE_HEADER + i * MWB_CURVE_SEGMENT_SIZE;
        segment[MWB_CURVE_SEGMENT_KIND] = i % 2 == 0 ? MWB_CURVE_HOLD : MWB_CURVE_LINEAR;
        mwb_put_u32(segment + MWB_CURVE_SEGMENT_DURATION, milliseconds[i]);
        mwb_put_u32(segment + MWB_CURVE_SEGMENT_TARGET, targets[i]);
    }
    return plan;
}

static void expect_curve_start(fixture *f)
{
    const mwb_frame plan = curve_plan(f);
    feed(f, &plan);
    assert(f->last.message == MWB_ACK);
    feed(f, &plan);
    assert(f->last.message == MWB_ACK);
    (void)control(f, MWB_START, 8);
    assert(f->last.message == MWB_ACK && f->board.stage == MWB_SPIN_UP);
    for (unsigned i = 0; i < 180 && f->board.stage < MWB_HOLDING; ++i) step(f, 30000, 5000);
    assert(f->board.stage == MWB_HOLDING && f->board.curve_elapsed == 0 && f->board.curve_segment == 0);
}

static void v1_curve(void)
{
    const struct { uint32_t elapsed, target; uint8_t segment; } sample[] = {
        {0, 5000, 0}, {9995, 5000, 0}, {10000, 5000, 1}, {11000, 7500, 1},
        {11995, 9987, 1}, {12000, 10000, 2}, {17000, 10000, 3}, {18000, 12500, 3},
        {19000, 15000, 4}, {29000, 15000, 5}, {30000, 12500, 5}, {31000, 10000, 6}, {40995, 10000, 6}
    };
    size_t next = 0;
    uint32_t began;
    mwb_frame features = {0};
    fixture f;
    init(&f, 13);
    bench_enable_v1(&f.board);
    features.message = MWB_GET_FEATURES; features.seq = 144;
    feed(&f, &features);
    assert(f.last.message == MWB_FEATURES && f.last.seq == features.seq && f.last.length == MWB_FEATURES_SIZE);
    assert(mwb_get_u32(f.last.payload + MWB_FEATURES_BITS) == (MWB_FEATURE_CURVE | MWB_FEATURE_OFFLINE_RECIPE) &&
           f.last.payload[MWB_FEATURES_BOARD] == MWB_BOARD_V1 && f.last.payload[MWB_FEATURES_FW_MAJOR] == 1 &&
           f.last.payload[MWB_FEATURES_FW_MINOR] == 2 && f.last.payload[MWB_FEATURES_FW_PATCH] == 0 &&
           f.last.payload[MWB_FEATURES_FLAGS] == MWB_FEATURE_LOCAL_ARMED);
    config_plan(&f);
    feed(&f, &features);
    assert(f.last.payload[MWB_FEATURES_FLAGS] == (MWB_FEATURE_LOCAL_ARMED | MWB_FEATURE_CONFIGURED));
    expect_curve_start(&f);
    began = f.now;
    while (f.now - began < 41000)
    {
        uint32_t elapsed = f.now - began;
        uint16_t last_mv = f.mv;
        assert(f.board.stage == MWB_HOLDING && f.speed == 30000 && f.ma == 2200 && f.board.pid_seen);
        if (next < sizeof sample / sizeof sample[0] && elapsed == sample[next].elapsed)
        {
            assert(f.board.curve_elapsed == elapsed && f.board.curve_target == sample[next].target &&
                   f.board.curve_segment == sample[next].segment);
            ++next;
        }
        if (f.last.message == MWB_CURVE_TELEMETRY && f.board.last_publish == f.now)
        {
            const uint8_t *point = f.last.payload + MWB_BATCH_HEADER;
            assert(mwb_payload_length_valid(&f.last) && point[MWB_CURVE_SAMPLE_SEGMENT] == f.board.curve_segment &&
                   mwb_get_u32(point + MWB_CURVE_SAMPLE_ELAPSED) == elapsed &&
                   mwb_get_u32(point + MWB_CURVE_SAMPLE_TARGET) == f.board.curve_target);
        }
        step(&f, 30000, (int32_t)f.board.curve_target - 300);
        if (f.now - began < 41000) assert(abs((int)f.mv - last_mv) <= 5);
    }
    assert(next == sizeof sample / sizeof sample[0] && f.board.stage == MWB_UNLOADING && !f.mv && f.speed == 30000);
    for (unsigned i = 0; i < 30; ++i) step(&f, f.speed, 0);
    assert(f.board.stage == MWB_COMPLETE && f.board.curve_elapsed == 41000 &&
           f.board.curve_segment == MWB_CURVE_NO_SEGMENT && !f.board.curve_target && !f.speed);
    assert(f.last.message == MWB_CURVE_TELEMETRY &&
           mwb_get_u32(f.last.payload + MWB_BATCH_HEADER + MWB_CURVE_SAMPLE_ELAPSED) == 41000);
    config_plan(&f);
    (void)control(&f, MWB_START, 7);
    assert(f.last.message == MWB_ACK);
    for (unsigned i = 0; i < 4; ++i) step(&f, 30000, 0);
    assert(f.last.message == MWB_TELEMETRY_BATCH && f.last.length == MWB_BATCH_HEADER + MWB_SAMPLE_SIZE);
    puts("PASS: V1 capability, full 41 s board curve, 2.5 N*m/s ramps, target telemetry, continuous PID and legacy telemetry");
}

static void v1_curve_rejections(void)
{
    mwb_frame plan;
    fixture f;
    init(&f, 14);
    bench_enable_v1(&f.board);
    config_plan(&f);
    plan = curve_plan(&f);
    plan.payload[MWB_CURVE_COUNT] = 8; /* A valid CRC cannot make the declared eighth segment appear. */
    feed(&f, &plan);
    assert(f.last.message == MWB_NACK && f.last.payload[MWB_REPLY_STATUS] == MWB_INVALID_PAYLOAD && !f.board.planned);
    (void)control(&f, MWB_START, 7);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_REFERENCE);
    plan = curve_plan(&f);
    mwb_put_u32(plan.payload + MWB_PLAN_RAMP, 2499);
    feed(&f, &plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_PLAN && !f.board.planned);
    plan = curve_plan(&f);
    mwb_put_u32(plan.payload + MWB_CURVE_HEADER + MWB_CURVE_SEGMENT_DURATION, INT32_MAX);
    feed(&f, &plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_PLAN && !f.board.planned);
    plan = curve_plan(&f);
    mwb_put_u32(plan.payload + MWB_CURVE_HEADER + MWB_CURVE_SEGMENT_SIZE + MWB_CURVE_SEGMENT_TARGET, 31000);
    feed(&f, &plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_PLAN && !f.board.planned);
    plan = curve_plan(&f);
    mwb_put_u32(plan.payload + MWB_CURVE_HEADER + MWB_CURVE_SEGMENT_TARGET, 6000);
    feed(&f, &plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_PLAN && !f.board.planned);
    plan = curve_plan(&f);
    {
        uint8_t encoded[MWB_MAX_FRAME];
        size_t n = mwb_encode(&plan, encoded, sizeof encoded);
        bench_feed(&f.board, f.now, encoded, n / 2);
        f.now += MWB_FRAME_GAP_MS;
        bench_feed(&f.board, f.now, encoded + n / 2, n - n / 2);
        assert(!f.board.planned);
    }
    (void)control(&f, MWB_START, 8);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_REFERENCE);
    puts("PASS: V1 atomic plan rejects missing segments, interrupted upload, overload, excess slope and time overflow");
}

static void v1_curve_stops(void)
{
    fixture f;
    init(&f, 15);
    bench_enable_v1(&f.board);
    config_plan(&f);
    expect_curve_start(&f);
    for (unsigned i = 0; i < 23; ++i) step(&f, 30000, 5000);
    (void)control(&f, MWB_STOP, f.board.run);
    assert(f.board.stage == MWB_UNLOADING && f.board.curve_elapsed == 115 &&
           f.board.curve_segment == MWB_CURVE_NO_SEGMENT && !f.mv);
    for (unsigned i = 0; i < 30; ++i) step(&f, f.speed, 0);
    assert(f.board.stage == MWB_COMPLETE && f.board.curve_elapsed == 115);

    init(&f, 16);
    bench_enable_v1(&f.board);
    config_plan(&f);
    expect_curve_start(&f);
    f.send_heartbeats = 0;
    while (bench_active(&f.board)) step(&f, 30000, 5000);
    assert(f.board.fault == MWB_HEARTBEAT_LOST && f.board.curve_elapsed > 0 && f.board.curve_elapsed < 41000 &&
           f.alarm.message == MWB_EVENT_ALARM && !f.mv && !f.speed);

    init(&f, 17);
    bench_enable_v1(&f.board);
    config_plan(&f);
    expect_curve_start(&f);
    f.input.valid &= (uint8_t)~(1u << BENCH_POWER);
    step(&f, 30000, 5000);
    assert(f.board.fault == MWB_POWER && !f.mv && !f.speed && f.board.curve_elapsed == 5);
    puts("PASS: V1 STOP, heartbeat loss and invalid power sample end the curve with its captured elapsed time");
}

static void v1_curve_speed_guard(void)
{
    fixture f;
    init(&f, 19);
    bench_enable_v1(&f.board);
    config_plan(&f);
    expect_curve_start(&f);
    for (unsigned i = 0; i < 70; ++i) step(&f, 20000, 5000);
    assert(f.board.stage == MWB_HOLDING && f.board.curve_elapsed == 350 && f.board.curve_speed_out);
    step(&f, 30000, 5000);
    assert(f.board.stage == MWB_HOLDING && f.board.curve_elapsed == 355 && !f.board.curve_speed_out);
    for (unsigned i = 0; i < 400; ++i) step(&f, 20000, 5000);
    assert(f.board.stage == MWB_HOLDING && f.board.curve_elapsed == 2355);
    step(&f, 20000, 5000);
    assert(f.board.fault == MWB_ACQUIRE_TIMEOUT && f.board.curve_elapsed == 2360 && !f.mv && !f.speed);
    puts("PASS: V1 curve continues through a short speed deviation and latches after the continuous acquisition limit");
}

static void v1_usb_link_loss(void)
{
    fixture f;
    uint32_t first_run;
    init(&f, 20);
    bench_enable_v1(&f.board);
    config_plan(&f);
    bench_link_lost(&f.board, f.now);
    assert(f.board.stage == MWB_IDLE && !f.board.configured && !f.board.planned);
    (void)control(&f, MWB_START, 7);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_CONFIG && !f.mv && !f.speed);

    config_plan(&f);
    expect_curve_start(&f);
    first_run = f.board.run;
    for (unsigned i = 0; i < 20; ++i) step(&f, 30000, 5000);
    bench_link_lost(&f.board, f.now);
    assert(f.board.stage == MWB_FAULT_LATCHED && f.board.fault == MWB_HEARTBEAT_LOST &&
           f.board.curve_elapsed == 100 && !f.board.configured && !f.board.planned && !f.mv && !f.speed && !f.ma);
    for (unsigned i = 0; i < 20; ++i) step(&f, 0, 0);
    (void)control(&f, MWB_CLEAR_FAULT, 0);
    assert(f.last.message == MWB_ACK && f.board.stage == MWB_IDLE && !f.board.configured);
    (void)control(&f, MWB_START, 8);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_CONFIG && !f.mv && !f.speed);
    config_plan(&f);
    expect_curve_start(&f);
    assert(f.board.run != first_run);
    puts("PASS: V1 known USB link loss invalidates configuration and plan, latches immediately in motion, and requires fresh explicit START");
}

static mwb_frame saved_plan(fixture *f, int curve, uint32_t rounds)
{
    mwb_frame frame = {0};
    const uint32_t fields[] = {rounds, 30000, 2200, curve ? 5000 : 16500, 60000, 1000, 500, 50,
                               curve ? 0u : 30000u, 2000, 125, 1000, 1500, 50000, 30000, 40000};
    frame.message = MWB_SAVE_RECIPE;
    frame.seq = f->seq++;
    frame.payload[MWB_RECIPE_KIND] = curve ? MWB_RECIPE_CURVE : MWB_RECIPE_ENDURANCE;
    frame.payload[MWB_RECIPE_COUNT] = curve ? 7 : 0;
    frame.length = (uint8_t)(MWB_RECIPE_HEADER + frame.payload[MWB_RECIPE_COUNT] * MWB_RECIPE_SEGMENT_SIZE);
    mwb_put_u32(frame.payload, f->board.boot);
    for (unsigned i = 0; i < sizeof fields / sizeof fields[0]; ++i)
        mwb_put_u32(frame.payload + MWB_RECIPE_ROUNDS + i * sizeof fields[0], fields[i]);
    frame.payload[MWB_RECIPE_MAX_MOTOR_AGE] = 50;
    frame.payload[MWB_RECIPE_MAX_TORQUE_AGE] = 160;
    if (curve)
    {
        mwb_frame planned = curve_plan(f);
        for (unsigned i = 0; i < 7; ++i)
        {
            const uint8_t *source = planned.payload + MWB_CURVE_HEADER + i * MWB_CURVE_SEGMENT_SIZE;
            uint8_t *target = frame.payload + MWB_RECIPE_HEADER + i * MWB_RECIPE_SEGMENT_SIZE;
            uint32_t duration = mwb_get_u32(source + MWB_CURVE_SEGMENT_DURATION);
            if (source[MWB_CURVE_SEGMENT_KIND] == MWB_CURVE_LINEAR) duration |= MWB_RECIPE_LINEAR;
            mwb_put_u32(target + MWB_RECIPE_SEGMENT_DURATION, duration);
            mwb_put_u32(target + MWB_RECIPE_SEGMENT_TARGET, mwb_get_u32(source + MWB_CURVE_SEGMENT_TARGET));
        }
    }
    return frame;
}

typedef struct {
    uint8_t bytes[MWB_RECIPE_MAX_SIZE - 4], length, status;
    unsigned saves;
} fixture_storage;

static uint8_t store_fixture(void *context, const uint8_t *data, uint8_t length)
{
    fixture_storage *store = context;
    if (store->status) return store->status;
    ++store->saves;
    memcpy(store->bytes, data, length);
    store->length = length;
    return MWB_OK;
}

static uint8_t saved_flags(fixture *f)
{
    const mwb_frame get = {0x4321, MWB_GET_SAVED_RECIPE, 0, {0}};
    feed(f, &get);
    assert(f->last.seq == get.seq && f->last.message == MWB_SAVED_RECIPE && mwb_payload_length_valid(&f->last));
    assert(mwb_get_u32(f->last.payload) == f->board.boot);
    return f->last.payload[MWB_SAVED_RECIPE_FLAGS];
}

static void key_samples(fixture *f, unsigned count, int start_pressed, int stop_pressed)
{
    while (count--)
    {
        bench_local_keys(&f->board, f->now + MWB_CONTROL_PERIOD_MS, start_pressed, stop_pressed);
        step(f, 0, 0);
    }
}

static void attach_fixture(fixture *f, fixture_storage *store)
{
    bench_enable_v1(&f->board);
    bench_attach_storage(&f->board, store, store_fixture, store->bytes, store->length);
}

static void offline_arrive(fixture *f, uint32_t torque)
{
    for (unsigned i = 0; i < 500 && f->board.stage < MWB_HOLDING; ++i) step(f, 30000, (int32_t)torque);
    assert(f->board.stage == MWB_HOLDING && f->board.offline_running);
}

static void offline_let_stop(fixture *f)
{
    for (unsigned i = 0; i < 40 && f->board.stage < MWB_COMPLETE; ++i) step(f, f->speed, 0);
    assert(f->board.stage == MWB_COMPLETE && !f->speed && !f->ma && !f->mv);
}

static void offline_curve_recipe(void)
{
    fixture f;
    fixture_storage store = {0};
    mwb_frame plan, new_plan;
    init(&f, 21);
    attach_fixture(&f, &store);
    assert(!saved_flags(&f) && f.last.length == MWB_SAVED_RECIPE_HEADER);
    f.board.limits.armed = 0;
    plan = saved_plan(&f, 1, 1);
    feed(&f, &plan);
    assert(f.last.message == MWB_ACK && store.saves == 1);
    feed(&f, &plan);
    assert(f.last.message == MWB_ACK && store.saves == 1);
    assert(saved_flags(&f) == MWB_RECIPE_PRESENT && !memcmp(f.last.payload + 5, plan.payload + 4, store.length));
    bench_enable_keys(&f.board);
    assert(saved_flags(&f) == (MWB_RECIPE_PRESENT | MWB_RECIPE_KEYS_MAPPED));
    key_samples(&f, 9, 0, 0);
    key_samples(&f, 9, 1, 0);
    assert(f.board.stage == MWB_IDLE && !f.speed);
    store.status = MWB_STORAGE_FULL;
    new_plan = saved_plan(&f, 0, 2);
    feed(&f, &new_plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_STORAGE_FULL && store.saves == 1);
    store.status = MWB_OK;
    new_plan = saved_plan(&f, 0, MWB_RECIPE_MAX_ROUNDS + 1);
    feed(&f, &new_plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_PLAN && store.saves == 1);

    init(&f, 22);
    attach_fixture(&f, &store);
    f.send_heartbeats = 0;
    key_samples(&f, 20, 1, 0);
    assert(!bench_active(&f.board) && !f.speed);
    bench_enable_keys(&f.board);
    key_samples(&f, 20, 1, 0); /* Held at power-up. */
    assert(!bench_active(&f.board) && !f.speed);
    key_samples(&f, 9, 0, 0);
    key_samples(&f, 5, 1, 0); /* Release and bounce cannot start. */
    key_samples(&f, 1, 0, 0);
    key_samples(&f, 9, 1, 1); /* STOP wins the simultaneous press. */
    key_samples(&f, 9, 1, 0);
    assert(!bench_active(&f.board) && !f.speed);
    key_samples(&f, 9, 0, 0);
    key_samples(&f, 9, 1, 0);
    offline_arrive(&f, 5000);
    assert(saved_flags(&f) == (MWB_RECIPE_PRESENT | MWB_RECIPE_READY | MWB_RECIPE_RUNNING | MWB_RECIPE_KEYS_MAPPED));
    bench_link_lost(&f.board, f.now);
    (void)control(&f, MWB_START, 1);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_STATE);
    new_plan = saved_plan(&f, 0, 2);
    feed(&f, &new_plan);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_WRONG_STATE && store.saves == 1);
    for (unsigned i = 0; i < 8200; ++i) step(&f, 30000, (int32_t)f.board.curve_target);
    assert(f.board.stage == MWB_UNLOADING && f.board.curve_elapsed == 41000 && !f.buzzer);
    offline_let_stop(&f);
    assert(!f.board.offline_running && !f.board.configured && !f.board.planned);
    key_samples(&f, 20, 1, 0);
    assert(!bench_active(&f.board));
    puts("PASS: saved offline 41 s curve, unarmed/missing keys blocked, boot-held/bouncing/STOP key safety, USB independence");
}

static void offline_endurance_recipe(void)
{
    fixture f;
    fixture_storage store = {0};
    mwb_frame plan;
    uint32_t run;
    init(&f, 23);
    attach_fixture(&f, &store);
    bench_enable_keys(&f.board);
    plan = saved_plan(&f, 0, 2);
    feed(&f, &plan);
    assert(f.last.message == MWB_ACK);
    f.send_heartbeats = 0;
    key_samples(&f, 10, 0, 0);
    key_samples(&f, 10, 1, 0);
    run = f.board.run;
    for (unsigned round = 1; round <= 2; ++round)
    {
        offline_arrive(&f, 16500);
        assert(f.board.offline_round == round && f.board.run == run);
        for (unsigned i = 0; i < 5999; ++i) step(&f, 30000, 16500);
        assert(f.board.stage == MWB_HOLDING);
        step(&f, 30000, 16500);
        assert(f.board.stage == MWB_UNLOADING);
        offline_let_stop(&f);
        assert(f.board.offline_dwell);
        for (unsigned i = 0; i < 5999; ++i) step(&f, 0, 0);
        assert(f.board.offline_dwell && !f.speed && !f.ma && !f.mv);
        step(&f, 0, 0);
        assert(!f.board.offline_dwell && f.board.stage == (round == 1 ? MWB_SPIN_UP : MWB_COMPLETE));
    }
    assert(!f.board.offline_running && !f.board.fault);
    key_samples(&f, 9, 0, 0);
    key_samples(&f, 9, 1, 0);
    offline_arrive(&f, 16500);
    for (unsigned i = 0; i < 6000; ++i) step(&f, 30000, 16500);
    offline_let_stop(&f);
    assert(f.board.offline_dwell);
    bench_link_lost(&f.board, f.now);
    assert(f.board.offline_dwell);
    (void)control(&f, MWB_STOP, f.board.run);
    assert(f.last.message == MWB_ACK && !f.board.offline_running);
    for (unsigned i = 0; i < 6100; ++i) step(&f, 0, 0);
    assert(f.board.stage == MWB_COMPLETE && !f.speed);
    key_samples(&f, 9, 0, 0);
    key_samples(&f, 9, 1, 0);
    offline_arrive(&f, 16500);
    for (unsigned i = 0; i < 6000; ++i) step(&f, 30000, 16500);
    offline_let_stop(&f);
    for (unsigned i = 0; i < 5999; ++i) step(&f, 0, 0);
    key_samples(&f, 1, 1, 1); /* Runtime samples STOP before the scheduled next round. */
    key_samples(&f, 10, 1, 0);
    assert(f.board.stage == MWB_COMPLETE && f.board.offline_round == 1 && !f.board.offline_running && !f.speed);
    puts("PASS: saved offline endurance two 30 s loaded/30 s stopped rounds; USB/physical stop suppress next round");
}

static void sample_profile(uint8_t bytes[BOARD_PROFILE_SIZE])
{
    memset(bytes, 0, BOARD_PROFILE_SIZE);
    memcpy(bytes, "MW23", 4);
    bytes[4] = bytes[5] = bytes[6] = bytes[8] = bytes[9] = 1;
    bytes[7] = bytes[10] = 3;
    mwb_put_u16(bytes + 12, 1);
    mwb_put_u16(bytes + 14, 5000);
    mwb_put_u16(bytes + 16, 1200);
    mwb_put_u16(bytes + 18, 1000);
    mwb_put_u16(bytes + 20, 7500);
    mwb_put_u16(bytes + 22, 6500);
    mwb_put_u32(bytes + 24, 50000);
    mwb_put_u32(bytes + 28, 30000);
    mwb_put_u32(bytes + 32, 40000);
    mwb_put_u32(bytes + 36, 50000);
    mwb_put_u32(bytes + 40, 3000);
    mwb_put_u16(bytes + 48, 18000);
    mwb_put_u16(bytes + 50, 10000);
    mwb_put_u16(bytes + 52, 700);
    bytes[58] = 40; bytes[59] = 55;
    mwb_put_u16(bytes + 60, 4000);
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
}

static void v1_profile(void)
{
    mwb_frame features = {0};
    board_profile profile = {0};
    fixture f;
    uint8_t bytes[BOARD_PROFILE_SIZE] = {0};
    assert(!board_profile_read(&profile, bytes, MWB_BOARD_V1));
    sample_profile(bytes);
    assert(board_profile_read(&profile, bytes, MWB_BOARD_V2) && !board_profile_read(&profile, bytes, MWB_BOARD_V1));
    bytes[11] = MWB_BOARD_V1;
    assert(!board_profile_read(&profile, bytes, MWB_BOARD_V1));
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    assert(board_profile_read(&profile, bytes, MWB_BOARD_V1) && !board_profile_read(&profile, bytes, MWB_BOARD_V2));
    bytes[5] = 0;
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    assert(!board_profile_read(&profile, bytes, MWB_BOARD_V1));
    init(&f, 18);
    bench_enable_v1(&f.board);
    f.board.limits.armed = 0;
    features.message = MWB_GET_FEATURES;
    feed(&f, &features);
    assert(f.last.message == MWB_FEATURES && f.last.payload[MWB_FEATURES_FLAGS] == 0);
    (void)control(&f, MWB_START, 8);
    assert(f.last.payload[MWB_REPLY_STATUS] == MWB_UNSAFE_CONFIG && !f.mv && !f.speed);
    puts("PASS: V1 requires a board-bound, CRC-valid, explicitly commissioned local profile");
}

typedef struct {
    uint8_t slots[BOARD_PROFILE_FLASH_SLOTS][BOARD_PROFILE_FLASH_SLOT_BYTES];
    unsigned unreadable, last_slot, reads;
} profile_flash_fixture;

static int read_profile_slot(void *context, unsigned slot, uint8_t out[BOARD_PROFILE_FLASH_SLOT_BYTES])
{
    profile_flash_fixture *flash = context;
    assert(slot < BOARD_PROFILE_FLASH_SLOTS);
    if (flash->reads) assert(slot + 1 == flash->last_slot);
    ++flash->reads;
    flash->last_slot = slot;
    if (slot == flash->unreadable) return 0;
    memcpy(out, flash->slots[slot], BOARD_PROFILE_FLASH_SLOT_BYTES);
    return 1;
}

static void profile_slot_commit(uint8_t *slot)
{
    mwb_put_u32(slot + 104, ~flash_crc32_update(UINT32_MAX, slot, 96));
}

static void make_profile_slot(uint8_t *slot, unsigned ordinal, const uint8_t *uid, const uint8_t *body)
{
    memset(slot, 0xff, BOARD_PROFILE_FLASH_SLOT_BYTES);
    memcpy(slot, "MWP1", 4);
    mwb_put_u32(slot + 4, ordinal);
    memcpy(slot + 8, uid, BOARD_PROFILE_UID_BYTES);
    memcpy(slot + 32, body, BOARD_PROFILE_SIZE);
    memcpy(slot + 96, "MWPC", 4);
    mwb_put_u32(slot + 100, ordinal);
    profile_slot_commit(slot);
}

static board_profile_flash_state inspect_profile_flash(board_profile *profile, const uint8_t *uid,
    profile_flash_fixture *flash)
{
    flash->reads = 0;
    return board_profile_flash_load(profile, uid, read_profile_slot, flash);
}

static void v1_flash_profile(void)
{
    const uint8_t uid[BOARD_PROFILE_UID_BYTES] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11};
    profile_flash_fixture flash;
    board_profile profile = {.motor_id = 7};
    uint8_t bytes[BOARD_PROFILE_SIZE];
    uint8_t *latest = flash.slots[255];
    memset(flash.slots, 0xff, sizeof flash.slots);
    flash.unreadable = BOARD_PROFILE_FLASH_SLOTS;
    profile.limits.armed = 1;
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_BLANK);
    assert(flash.reads == BOARD_PROFILE_FLASH_SLOTS && !profile.limits.armed && profile.motor_id == 7);

    sample_profile(bytes);
    bytes[11] = MWB_BOARD_V1;
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    make_profile_slot(flash.slots[4], 5, uid, bytes);
    assert(mwb_get_u32(flash.slots[4] + 104) == UINT32_C(0x9f604970)); /* Python zlib.crc32 */
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_ARMED);
    assert(profile.limits.armed && profile.motor_id == 1 && flash.last_slot == 4);

    /* Invalid latest slots take precedence over a valid older profile. */
    flash.unreadable = 255;
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE);
    assert(!profile.limits.armed && flash.reads == 1);
    flash.unreadable = BOARD_PROFILE_FLASH_SLOTS;
    latest[76] = 0;
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 256, uid, bytes);
    memset(latest + 96, 0xff, 32);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 255, uid, bytes);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 256, uid, bytes);
    latest[8] ^= 1;
    profile_slot_commit(latest);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 256, uid, bytes);
    latest[104] ^= 1;
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 256, uid, bytes);
    latest[32 + 62] ^= 1;
    profile_slot_commit(latest);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    make_profile_slot(latest, 256, uid, bytes);
    latest[108] = 0;
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);

    bytes[4] = 2;
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    make_profile_slot(latest, 256, uid, bytes);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    bytes[4] = 1;
    bytes[5] = 0;
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    make_profile_slot(latest, 256, uid, bytes);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE);
    assert(!profile.limits.armed && flash.reads == 1);

    bytes[5] = 1;
    mwb_put_u16(bytes + 16, 5001);
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    make_profile_slot(latest, 256, uid, bytes);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_UNUSABLE && flash.reads == 1);
    mwb_put_u16(bytes + 16, 1200);
    mwb_put_u16(bytes + 12, 42);
    mwb_put_u16(bytes + 62, mwb_crc16(bytes, 62));
    make_profile_slot(latest, 256, uid, bytes);
    assert(inspect_profile_flash(&profile, uid, &flash) == BOARD_PROFILE_FLASH_ARMED);
    assert(profile.limits.armed && profile.motor_id == 42 && flash.reads == 1);
    puts("PASS: V1 Flash profile blank fallback, UID/ordinal/CRC, torn or ECC-unreadable newest slot, revoke, newest precedence");
}

static unsigned hex(char ch) { return ch <= '9' ? (unsigned)(ch - '0') : (unsigned)(ch - 'A' + 10); }
static void shared_vectors(const char *file)
{
    char line[1024];
    fixture f;
    FILE *stream = fopen(file, "r");
    assert(stream);
    init(&f, 0x12345678);
    while (fgets(line, sizeof line, stream))
    {
        uint8_t buffer[MWB_MAX_FRAME];
        const char *p = strchr(line, ' ');
        size_t n = 0;
        assert(p != NULL);
        for (++p; *p && *p != '\n' && *p != '\r'; p += 2)
        {
            assert(n < sizeof buffer);
            buffer[n++] = (uint8_t)(hex(p[0]) * 16 + hex(p[1]));
        }
        if (!strncmp(line, "get_caps ", 9))
        {
            bench_feed(&f.board, f.now, buffer, 5);
            bench_feed(&f.board, f.now, buffer + 5, n - 5);
            assert(f.last.message == MWB_CAPS && f.last.seq == 0x1234 && mwb_get_u32(f.last.payload) == 0x12345678);
        }
        else if (!strncmp(line, "set_config ", 11) || !strncmp(line, "step_plan ", 10) || !strncmp(line, "start ", 6))
        {
            bench_feed(&f.board, f.now, buffer, n);
            assert(f.last.message == MWB_ACK);
        }
    }
    fclose(stream);
    assert(f.board.run == 1 && f.board.plan.speed == -30000 && f.board.plan.target == 16500);
    puts("PASS: firmware dispatch of shared GET_CAPS, SET_CONFIG, STEP_PLAN and START vectors");
}

static void devices(void)
{
    uint8_t can[8] = {0};
    static const uint8_t velocity[] = {0x43, 0x41, 0xf0, 0, 0, 0, 22};
    /* Actual node 1 E0 1C reply captured in 20261113-202331-trial-48105b45.csv. */
    static const uint8_t phase_range[] = {0xa0, 0x1c, 0xfd, 0xa8, 0x02, 0x58};
    static const uint8_t phase_fault[] = {0xa3, 0x1c, 0xfd, 0xa8, 0x02, 0x58};
    static const uint8_t phase_reversed[] = {0xa0, 0x1c, 0x02, 0x58, 0xfd, 0xa8};
    static const uint8_t angle_reply[] = {0xa0, 0x01, 0, 0, 0, 0};
    static const uint8_t modbus[] = {1, 3, 0, 0, 0, 2, 0xc4, 0x0b};
    static const uint8_t mcp[] = {0, 0x08, 0};
    dyn200 dev = { DYN200_MODBUS, 1, 3, 0, 1, NULL, NULL };
    encos_feedback feedback;
    int16_t temperature;
    uint32_t bus_mv;
    int32_t bus_ma, minimum_ma, maximum_ma;
    assert(encos_command(can, 30000, 2200, 3) == 7 && !memcmp(can, velocity, 7));
    assert(encos_command(can, 30000, 2200, 1) == 7 && can[0] == 0x41);
    assert(encos_command(can, 0, 0, 3) == 3 && can[0] == 0x61 && !can[1] && !can[2]);
    can[0] = 0x20; can[3] = 0x80; can[4] = 0x08; can[5] = 0; can[6] = 100; can[7] = 110;
    assert(encos_feedback_decode(can, 8, 1, 18000, 10000, NULL, &feedback) == 1 &&
        abs(feedback.milli_rpm) < 50 && feedback.motor_cc == 2500 && feedback.drive_cc == 3000);
    assert(encos_phase_range_request(can) == 2 && can[0] == 0xe0 && can[1] == 0x1c);
    assert(encos_phase_range_decode(phase_range, sizeof phase_range, &minimum_ma, &maximum_ma) == 1 &&
        minimum_ma == -60000 && maximum_ma == 60000);
    assert(encos_phase_range_decode(phase_range, sizeof phase_range - 1, &minimum_ma, &maximum_ma) == 0);
    assert(encos_phase_range_decode(angle_reply, sizeof angle_reply, &minimum_ma, &maximum_ma) == 0);
    assert(encos_phase_range_decode(phase_fault, sizeof phase_fault, &minimum_ma, &maximum_ma) == -1);
    assert(encos_phase_range_decode(phase_reversed, sizeof phase_reversed, &minimum_ma, &maximum_ma) == -1 &&
        minimum_ma == -60000 && maximum_ma == 60000);
    dyn200_request(&dev, can);
    assert(!memcmp(can, modbus, sizeof modbus));
    assert(mcp3204_dc_out_mv(mcp) == 5120 && ntc_temperature_cc(2048, &temperature) &&
        abs(temperature - 2500) < 3 && !ntc_temperature_cc(0, &temperature));
    assert(ina238_bus_sample(15360, 4400, &bus_mv, &bus_ma) && bus_mv == 48000 && bus_ma == 1000);
    assert(ina238_bus_sample(15360, 65536u - 4400u, &bus_mv, &bus_ma) && bus_ma == -1000);
    assert(!ina238_bus_sample(0x8000u, 0, &bus_mv, &bus_ma) && bus_mv == 48000 && bus_ma == -1000);
    assert(ina238_bus_sample(0x7fffu, 0x7fffu, &bus_mv, &bus_ma) && bus_mv == 102397 && bus_ma == 7447);
    assert(ina238_bus_sample(0, 0x8000u, &bus_mv, &bus_ma) && bus_ma == -7447);
    puts("PASS: ENCOS Type 1/3 and phase range, Modbus-RTU request/CRC, MCP3204, NTC and signed V1 INA238 conversion");
}

static void encos_type1_ranges(void)
{
    static const struct {
        uint8_t reply[6];
        int32_t full_scale_ma;
    } phase[] = {
        {{0xa0, 0x1c, 0xfe, 0x70, 0x01, 0x90}, 40000},
        {{0xa0, 0x1c, 0xfd, 0xa8, 0x02, 0x58}, 60000},
        {{0xa0, 0x1c, 0xfc, 0x18, 0x03, 0xe8}, 100000},
        {{0xa0, 0x1c, 0xf9, 0xc0, 0x06, 0x40}, 160000},
        {{0xa0, 0x1c, 0xf7, 0x68, 0x08, 0x98}, 220000}
    };
    static const uint8_t minimum[] = {0x20, 0, 0, 0, 0, 0, 110, 120};
    static const uint8_t maximum[] = {0x20, 0xff, 0xff, 0xff, 0xff, 0xff, 110, 120};
    static const uint8_t near_three_amps[] = {0x20, 0x80, 0, 0x80, 0x08, 0x66, 110, 120};
    static const uint8_t midpoint[] = {0x20, 0x80, 0, 0x80, 0x08, 0x00, 110, 120};
    static const uint8_t speed_30[] = {0xa0, 0x1a, 0xf4, 0x48, 0x0b, 0xb8};
    static const uint8_t speed_asymmetric[] = {0xa0, 0x1a, 0xf6, 0xa0, 0x0b, 0xb8};
    static const uint8_t phase_asymmetric[] = {0xa0, 0x1c, 0xfc, 0x18, 0x08, 0x98};
    static const uint8_t phase_positive[] = {0xa0, 0x1c, 0x00, 0x01, 0x08, 0x98};
    static const uint8_t speed_fault[] = {0xa4, 0x1a, 0xf4, 0x48, 0x0b, 0xb8};
    static const uint8_t position_asymmetric[] = {0xa0, 0x19, 0xfb, 0x1e, 0x02, 0x71};
    encos_ranges ranges = {0};
    encos_feedback feedback;

    assert(encos_feedback_decode(near_three_amps, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 1502 && feedback.milli_rpm == 42 && feedback.mixed_angle_mdeg == 11);
    assert(encos_read_range(&ranges, 0x1c, phase[1].reply, sizeof phase[1].reply) == 1);
    assert(encos_feedback_decode(near_three_amps, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 3004 && feedback.milli_rpm == 42);

    for (size_t i = 0; i < sizeof phase / sizeof phase[0]; ++i) {
        assert(encos_read_range(&ranges, 0x1c, phase[i].reply, sizeof phase[i].reply) == 1);
        assert(encos_feedback_decode(minimum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
        assert(feedback.milli_amp == -phase[i].full_scale_ma && feedback.milli_rpm == -171887);
        assert(encos_feedback_decode(maximum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
        assert(feedback.milli_amp == phase[i].full_scale_ma && feedback.milli_rpm == 171887);
    }

    assert(encos_read_range(&ranges, 0x1a, speed_30, sizeof speed_30) == 1);
    assert(encos_feedback_decode(minimum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == -220000 && feedback.milli_rpm == -286479);
    assert(feedback.mixed_angle_mdeg == -716197);
    assert(encos_feedback_decode(maximum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 220000 && feedback.milli_rpm == 286479);
    assert(feedback.mixed_angle_mdeg == 716197);

    assert(encos_read_range(&ranges, 0x1a, speed_asymmetric, sizeof speed_asymmetric) == 1);
    assert(encos_read_range(&ranges, 0x1c, phase_asymmetric, sizeof phase_asymmetric) == 1);
    assert(encos_read_range(&ranges, 0x19, position_asymmetric, sizeof position_asymmetric) == 1);
    assert(encos_feedback_decode(midpoint, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 60039 && feedback.milli_rpm == 28711);

    /* A one-sided current range can be used by MIT, but cannot calibrate Type 1. */
    assert(encos_read_range(&ranges, 0x1c, phase_positive, sizeof phase_positive) == 1);
    assert(encos_feedback_decode(maximum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 30000 && feedback.milli_rpm == 286479 && feedback.mixed_angle_mdeg == 358099);
    assert(encos_read_range(&ranges, 0x1a, speed_fault, sizeof speed_fault) == -1);
    assert(encos_feedback_decode(maximum, 8, 1, 18000, 30000, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 30000 && feedback.milli_rpm == 171887);
    puts("PASS: Type 1 E0 19/1A/1C endpoints, asymmetric ranges, independent fallback, 40/60/100/160/220 A and 30 rad/s");
}

static void encos_wire_boundaries(void)
{
    static const uint8_t native_position[] = {0x38, 0x29, 0, 0, 0x02, 0xcc, 0x22, 0x61};
    static const uint8_t native_speed[] = {0x41, 0xc1, 0xf0, 0, 0, 0x08, 0x98};
    static const uint8_t current_positive[] = {0x61, 0x55, 0xf0};
    static const uint8_t current_negative[] = {0x61, 0xaa, 0x10};
    static const uint8_t torque_positive[] = {0x65, 0x7f, 0xff};
    static const uint8_t torque_negative[] = {0x65, 0x80, 0x00};
    uint8_t reply[] = {0x60, 0xc1, 0xf0, 0, 0, 0x80, 0, 110};
    uint8_t can[8];
    encos_feedback feedback = {0, 0, 123, 0, 0};

    assert(encos_command(can, -30000, 220000, 1) == sizeof native_speed);
    assert(!memcmp(can, native_speed, sizeof native_speed));
    assert(!encos_command(can, -30000, 6553600, 1));
    assert(!encos_command(can, -30000, UINT32_MAX, 1));
    assert(encos_position_command(can, -12500, 286400, 220000) == sizeof native_position);
    assert(!memcmp(can, native_position, sizeof native_position));
    assert(!encos_position_command(can, 0, 30000, ENCOS_POSITION_CURRENT_MAX_MA + 100u));
    assert(!encos_position_command(can, 0, ENCOS_POSITION_SPEED_MAX_MRPM + 100u, 220000));

    assert(encos_effort_command(can, 0, 220000) == 3 && !memcmp(can, current_positive, 3));
    assert(encos_effort_command(can, 0, -220000) == 3 && !memcmp(can, current_negative, 3));
    assert(encos_effort_command(can, 0, 5) == 3 && can[1] == 0 && can[2] == 1);
    assert(encos_effort_command(can, 0, -5) == 3 && can[1] == 0xff && can[2] == 0xff);
    assert(encos_effort_command(can, 0, -4) == 3 && can[1] == 0 && can[2] == 0);
    assert(encos_effort_command(can, 1, 327674) == 3 && !memcmp(can, torque_positive, 3));
    assert(encos_effort_command(can, 1, -327684) == 3 && !memcmp(can, torque_negative, 3));
    assert(!encos_effort_command(can, 1, 327675) && !encos_effort_command(can, 1, -327685));
    assert(!encos_effort_command(can, 1, 450000) && !encos_effort_command(can, 1, -450000));
    assert(!encos_effort_command(can, 0, INT32_MIN) && !encos_effort_command(can, 0, INT32_MAX));

    assert(encos_feedback_decode(reply, sizeof reply, 3, 18000, 30000, NULL, &feedback) == 1);
    assert(feedback.milli_rpm == -30000 && feedback.milli_amp == -327680 && feedback.mixed_angle_mdeg == 0);
    assert(feedback.motor_cc == 3000 && feedback.drive_cc == 3000);
    reply[5] = 0x7f;
    reply[6] = 0xff;
    assert(encos_feedback_decode(reply, sizeof reply, 3, 18000, 30000, NULL, &feedback) == 1);
    assert(feedback.milli_amp == 327670);
    reply[0] = 0x61;
    reply[7] = 210;
    assert(encos_feedback_decode(reply, sizeof reply, 3, 18000, 30000, NULL, &feedback) == 1 &&
        feedback.motor_cc == 8000 && feedback.drive_cc == 8000 &&
        feedback.milli_rpm == -30000 && feedback.milli_amp == 327670);
    reply[0] = 0x62;
    assert(encos_feedback_decode(reply, sizeof reply, 3, 18000, 30000, NULL, &feedback) == -1);
    assert(encos_feedback_decode(reply, sizeof reply, 1, 18000, 30000, NULL, &feedback) == 0);
    reply[0] = 0x3f;
    assert(encos_feedback_decode(reply, sizeof reply, 1, 18000, 30000, NULL, &feedback) == -1);
    reply[0] = 0x60;
    reply[1] = 0x7f;
    reply[2] = 0xc0;
    assert(encos_feedback_decode(reply, sizeof reply, 3, 18000, 30000, NULL, &feedback) == -1);
    puts("PASS: ENCOS native position/speed wire vectors, signed Type 3 limits, effort rounding and overflow bounds");
}

static void encos_mixed_wire_ranges(void)
{
    static const uint8_t replies[][6] = {
        {0xa0, 0x17, 0, 0, 0x01, 0xf4},
        {0xa0, 0x18, 0, 0, 0x00, 0x32},
        {0xa0, 0x19, 0xfb, 0x1e, 0x04, 0xe2},
        {0xa0, 0x1a, 0xf8, 0xf8, 0x0b, 0xb8},
        {0xa0, 0x1b, 0xee, 0x6c, 0x11, 0x94},
        {0xa0, 0x1c, 0xf7, 0x68, 0x08, 0x98}
    };
    static const uint8_t mixed_mid[] = {0x0f, 0xfe, 0xff, 0x7f, 0xff, 0x5f, 0xf3, 0xff};
    static const uint8_t mixed_max[] = {0x1f, 0xff, 0xff, 0x7f, 0xff, 0x5f, 0xff, 0xff};
    static const uint8_t mixed_reply[] = {0x20, 0xff, 0xff, 0xff, 0xff, 0xff, 100, 110};
    static const uint8_t phase_positive[] = {0xa0, 0x1c, 0, 0x01, 0x08, 0x98};
    static const uint8_t current_minimum[] = {0x20, 0, 0, 0, 0, 0, 100, 110};
    encos_ranges ranges = {0};
    encos_feedback feedback;
    uint8_t can[8];

    for (size_t i = 0; i < sizeof replies / sizeof replies[0]; ++i)
        assert(encos_read_range(&ranges, replies[i][1], replies[i], sizeof replies[i]) == 1);
    assert(encos_mixed_command(can, &ranges, 0, 0, 250000, 25000, -225000) == 8);
    assert(!memcmp(can, mixed_mid, sizeof mixed_mid));
    assert(encos_mixed_command(can, &ranges, 0, 0, 500000, 50000, 450000) == 8);
    assert(!memcmp(can, mixed_max, sizeof mixed_max));
    assert(!encos_mixed_command(can, &ranges, 0, 0, 500000, 50000, 450001));
    assert(encos_mixed_feedback(mixed_reply, sizeof mixed_reply, &ranges, &feedback) == 1);
    assert(feedback.mixed_angle_mdeg == 716197 && feedback.milli_rpm == 286479 && feedback.milli_amp == 220000);
    assert(feedback.motor_cc == 2500 && feedback.drive_cc == 3000);
    assert(encos_read_range(&ranges, 0x1c, phase_positive, sizeof phase_positive) == 1);
    assert(encos_mixed_feedback(current_minimum, sizeof current_minimum, &ranges, &feedback) == 1);
    assert(feedback.milli_amp == 100);
    puts("PASS: ENCOS MIT E0 17..1C scales, 450 Nm feed-forward and 220 A feedback");
}

static void dyn200_raw_torque(void)
{
    uint8_t reply[] = {1, 3, 4, 0, 0, 0x11, 0x94, 0, 0};
    dyn200 device = {DYN200_MODBUS, 1, 1, 0, 1, NULL, NULL};
    int32_t corrected, raw;

    mwb_put_u16(reply + 7, mwb_crc16(reply, 7));
    assert(dyn200_sample(&device, reply, sizeof reply, &corrected, &raw));
    assert(corrected == 450000 && raw == 450000);
    device.sign = -1;
    device.zero_mnm = 10000;
    assert(dyn200_sample(&device, reply, sizeof reply, &corrected, &raw));
    assert(corrected == -440000 && raw == 450000);

    /* (INT32_MAX - -1) is only representable after reversing its sign. */
    reply[3] = 0x7f;
    reply[4] = reply[5] = reply[6] = 0xff;
    mwb_put_u16(reply + 7, mwb_crc16(reply, 7));
    device.decimals = 3;
    device.zero_mnm = -1;
    assert(dyn200_sample(&device, reply, sizeof reply, &corrected, &raw));
    assert(corrected == INT32_MIN && raw == INT32_MAX);

    /* Scale first in int64. A corrected sample alone can fit when the raw output cannot. */
    reply[3] = 0x0c;
    reply[4] = reply[5] = 0xcc;
    reply[6] = 0xcd;
    mwb_put_u16(reply + 7, mwb_crc16(reply, 7));
    device.decimals = 2;
    device.zero_mnm = 1000;
    device.sign = 1;
    assert(dyn200_sample(&device, reply, sizeof reply, &corrected, NULL));
    assert(corrected == 2147482650);
    assert(!dyn200_sample(&device, reply, sizeof reply, &corrected, &raw));
    assert(corrected == 2147482650 && raw == INT32_MAX);
    puts("PASS: DYN-200 450 Nm, sign/zero correction and raw millitorque overflow bounds");
}

static void wide_board_sample(void)
{
    fixture f;
    mwb_frame params = {0}, query = {0};
    const uint8_t *sample = f.last.payload + MWB_BATCH_HEADER;
    init(&f, 42);
    f.input.rpm_milli = -286479;
    f.input.torque_milli = 450000;
    f.input.motor_ma = -220000;
    f.input.bus_mv = 48000;
    f.input.bus_ma = 100000;
    f.input.motor_cc = 10250;
    f.now += 20;
    bench_tick(&f.board, f.now, &f.input);
    assert(f.last.message == MWB_TELEMETRY_BATCH && f.last.length == MWB_BATCH_HEADER + 44);
    assert(mwb_payload_length_valid(&f.last));
    assert(mwb_get_i32(sample + MWB_SAMPLE_SPEED) == -286479 && mwb_get_i32(sample + MWB_SAMPLE_TORQUE) == 450000);
    assert(mwb_get_i32(sample + MWB_SAMPLE_MOTOR_CURRENT) == -220000 && mwb_get_i16(sample + MWB_SAMPLE_MOTOR_CENTIC) == 10250);
    assert(mwb_get_u32(sample + MWB_SAMPLE_BUS_MV) == 48000 && mwb_get_i32(sample + MWB_SAMPLE_BUS_MA) == 100000);

    init_position(&f);
    params.message = MWB_SET_PARAMS;
    params.seq = f.seq++;
    params.length = MWB_PARAMS_SIZE;
    bench_v2_encode_params(&f.board.v2, f.board.boot, 0, params.payload);
    mwb_put_u32(params.payload + MWB_PARAMS_MOTOR_LIMIT, 220000);
    feed(&f, &params);
    assert(f.last.message == MWB_ACK && f.board.v2.motor_limit_ma == 220000);
    query.message = MWB_GET_PARAMS;
    query.seq = f.seq++;
    feed(&f, &query);
    assert(f.last.message == MWB_PARAMS && mwb_get_u32(f.last.payload + MWB_PARAMS_MOTOR_LIMIT) == 220000);
    puts("PASS: unchanged 44-byte BoardSample carries 220 A/450 Nm, and PARAMS preserves a 220 A motor limit");
}

static void stream_capture(void *ctx, uint16_t mv, const uint8_t can[8], uint8_t len, uint8_t type, uint8_t mode)
{
    fixture *f = ctx;
    assert(type == 1 || type == 3);
    memcpy(f->stream_can, can, len);
    f->stream_length = len;
    f->stream_mode = mode;
    f->mv = mv;
    ++f->stream_calls;
}

static void init_stream(fixture *f, uint16_t period)
{
    bench_v2_params params;
    init_position(f);
    bench_v2_defaults(&params);
    assert(!params.protect_mask && params.dyn_decimals == 1 && params.dac_mismatch_mv == 1500);
    f->board.v2 = params;
    f->send_heartbeats = 0;
    bench_enable_stream(&f->board, period, stream_capture);
}

static void stream_point(fixture *f, uint8_t mode, int32_t position, int32_t rpm, int32_t current,
                         int32_t torque, uint32_t kp, uint32_t brake)
{
    mwb_frame cmd = {0};
    cmd.message = MWB_STREAM_SETPOINT;
    cmd.seq = ++f->seq;
    cmd.length = MWB_STREAM_SIZE;
    mwb_put_u32(cmd.payload, f->board.boot);
    mwb_put_u32(cmd.payload + MWB_STREAM_RUN, 91);
    cmd.payload[MWB_STREAM_MODE] = mode;
    mwb_put_i32(cmd.payload + MWB_STREAM_POSITION_MDEG, position);
    mwb_put_i32(cmd.payload + MWB_STREAM_SPEED_MRPM, rpm);
    mwb_put_i32(cmd.payload + MWB_STREAM_CURRENT_MA, current);
    mwb_put_i32(cmd.payload + MWB_STREAM_FF_MNM, torque);
    mwb_put_u32(cmd.payload + MWB_STREAM_KP_X1000, kp);
    mwb_put_u32(cmd.payload + MWB_STREAM_BRAKE_MNM, brake);
    feed(f, &cmd);
}

static void adjacent_feedforward_points(void)
{
    fixture f;
    init_stream(&f, 5);
    f.board.v2.kp_x100 = f.board.v2.ki_x100 = f.board.v2.kd_x100 = 0;
    f.board.v2.dac_slew_mv_s = 0;
    f.board.v2.ff_count = 2;
    f.board.v2.ff[0] = (bench_ff_point){16777216, 2000};
    f.board.v2.ff[1] = (bench_ff_point){16777217, 4000};
    stream_point(&f, MWB_STREAM_SPEED, 0, 20000, 1000, 0, 0, 16777217);
    step(&f, 20000, 0);
    assert(f.mv == 4000);
    stream_point(&f, MWB_STREAM_SPEED, 0, 20000, 1000, 0, 0, 16777218);
    step(&f, 20000, 0);
    assert(f.mv == 6000);
    puts("PASS: adjacent feedforward points above 2^24 mNm interpolate and extrapolate without a zero denominator");
}

static float native_position_degrees(const fixture *f)
{
    const uint8_t *p = f->stream_can;
    uint32_t bits;
    float degrees;
    assert(f->stream_length == 8 && p[0] >> 5 == 1 && (p[7] & 3u) == 1);
    bits = ((uint32_t)(p[0] & 31u) << 27) | ((uint32_t)p[1] << 19) | ((uint32_t)p[2] << 11) |
           ((uint32_t)p[3] << 3) | (p[4] >> 5);
    memcpy(&degrees, &bits, sizeof degrees);
    return degrees;
}

static void step_stall_plant(fixture *f, float stiffness, float backlash, float *angle, float *torque)
{
    const uint8_t *p = f->stream_can;
    float target = native_position_degrees(f);
    unsigned speed_tenth_rpm = ((unsigned)(p[4] & 31u) << 10) | ((unsigned)p[5] << 2) | (p[6] >> 6);
    float max_step = speed_tenth_rpm * 0.003f;
    float travel = fminf(max_step, fmaxf(-max_step, 0.25f * (target - *angle)));
    float deflection;
    *angle += travel;
    deflection = *angle + 90.0f;
    *torque += 0.25f * (copysignf(fmaxf(0.0f, fabsf(deflection) - backlash), deflection) * stiffness - *torque);
    f->input.angle_mdeg = (int32_t)lroundf(*angle * 1000.0f);
    step(f, (int32_t)lroundf(travel * (100000.0f / 3.0f)), (int32_t)lroundf(*torque * 1000.0f));
}

static void stream_feedback_regression(void)
{
    fixture f;
    init_stream(&f, 5);
    f.board.v2.can_reply_type = 3;
    stream_point(&f, MWB_STREAM_SPEED, 0, 0, 2200, 0, 0, 0);
    step(&f, 0, 0);
    assert(f.stream_length == 7 && f.stream_can[0] == 0x43 && f.stream_can[6] == 22);
    stream_point(&f, MWB_STREAM_SPEED, 0, 0, 0, 0, 0, 0);
    step(&f, 0, 0);
    assert(f.stream_length == 3 && f.stream_can[0] == 0x61);

    for (int k = 1; k <= 500; k *= 500) {
        float angle = -90, torque = 0;
        init_stream(&f, 5);
        f.board.v2.dyn_decimals = 3;
        stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 4000, 2000, 0, MWB_STREAM_BRAKE_DIRECT_MV);
        step(&f, 0, 0);
        for (int i = 0; i < 1200; ++i) {
            double held = f.board.stall_pos_deg;
            uint32_t stamp = f.board.stall_pid_at;
            int seen = f.board.stall_pid_seen;
            stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 4000, 2000, 0, MWB_STREAM_BRAKE_DIRECT_MV);
            step_stall_plant(&f, (float)k, 0, &angle, &torque);
            if (seen && f.board.stall_pid_at == stamp)
                assert(f.board.stall_pos_deg == held && f.stream_length == 8);
        }
        assert(fabsf(torque - 2) < .3f);
    }
}

static void stall_angle_limits(void)
{
    fixture f;
    const int32_t ends[] = {INT32_MIN, INT32_MAX};
    for (size_t i = 0; i < sizeof ends / sizeof ends[0]; ++i) {
        float degrees;
        init_stream(&f, 5);
        f.input.angle_mdeg = ends[i];
        stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 1000, i ? 450000 : -450000, 0, MWB_STREAM_BRAKE_DIRECT_MV);
        step(&f, 0, 0);
        degrees = native_position_degrees(&f);
        assert(degrees == (float)(ends[i] / 1000.0));
    }
    puts("PASS: stall angle lead saturates at both int32 angle endpoints without reversing the native target");
}

static void mit_ranges(bench *b)
{
    const int16_t lo[] = {0,0,-1250,-1800,-900,-300}, hi[] = {500,50,1250,1800,900,300};
    for (unsigned i = 0; i < 6; ++i) {
        uint8_t p[] = {0xa0,(uint8_t)(0x17+i),(uint8_t)((uint16_t)lo[i]>>8),(uint8_t)lo[i],
                       (uint8_t)((uint16_t)hi[i]>>8),(uint8_t)hi[i]};
        assert(encos_read_range(&b->drive_ranges, p[1], p, sizeof p) == 1);
    }
}

static int tx_busy, tx_cancel_delayed;
static unsigned tx_cancels, tx_sends;
static uint8_t tx_data[8];
static int mock_pending(void) { return tx_busy; }
static void mock_cancel(void) { ++tx_cancels; if (!tx_cancel_delayed) tx_busy=0; }
static int mock_send(const uint8_t data[8], uint8_t length)
{
    assert(!tx_busy);
    ++tx_sends;
    tx_busy = 1;
    memcpy(tx_data, data, length);
    return 1;
}

static void mailbox_regression(void)
{
    motor_mailbox box = {.pending=mock_pending, .cancel=mock_cancel, .send=mock_send};
    const uint8_t query[8]={0xe0,1}, forward[8]={0x43,0x41}, reverse[8]={0x43,0xc1};
    const uint8_t current[8]={0x61,0x00,0x64}, stop[8]={0x61,0,0};
    assert(motor_mailbox_offer(&box, MOTOR_TX_QUERY, query, 2));
    assert(motor_mailbox_offer(&box, MOTOR_TX_COMMAND, forward, 7) && tx_cancels==1);
    assert(!motor_mailbox_offer(&box, MOTOR_TX_QUERY, query, 2) && tx_cancels==1);
    motor_mailbox_retire(&box, MOTOR_TX_COMMAND, reverse, 7);
    assert(!tx_busy && tx_sends==2 && tx_cancels==2);
    assert(motor_mailbox_offer(&box, MOTOR_TX_COMMAND, reverse, 7) && tx_cancels==2);
    assert(motor_mailbox_offer(&box, MOTOR_TX_COMMAND, current, 3) && tx_cancels==3);
    tx_cancel_delayed=1;
    assert(!motor_mailbox_offer(&box, MOTOR_TX_STOP, stop, 3) && tx_sends==4);
    tx_busy=0; /* FDCAN completed its asynchronous cancellation. */
    assert(motor_mailbox_offer(&box, MOTOR_TX_STOP, stop, 3) && !memcmp(tx_data, stop, 3));
    assert(!motor_mailbox_offer(&box, MOTOR_TX_COMMAND, forward, 7) && tx_sends==5);
    tx_busy=0;
    assert(motor_mailbox_offer(&box, MOTOR_TX_COMMAND, forward, 7));
    puts("PASS: FDCAN mailbox stub: query preemption, pending reversal/mode replacement, asynchronous cancel, zero before restart");
}

static void rotating_brake_regression(void)
{
    fixture f;
    float held_integrator, plant_nm;
    uint16_t held_mv;
    init_stream(&f, 5);
    f.board.v2.kp_x100 = 1500;
    f.board.v2.ki_x100 = 4000;
    f.board.v2.ff_count = 2;
    f.board.v2.ff[0].torque_mnm = 0;
    f.board.v2.ff[0].mv = 0;
    f.board.v2.ff[1].torque_mnm = 2000;
    f.board.v2.ff[1].mv = 4000;
    for (int i = 0; i < 24; ++i) {
        stream_point(&f, MWB_STREAM_SPEED, 0, 20000, 1500, 0, 0, 1500);
        step(&f, 20000, 1300);
    }
    held_integrator = f.board.integrator;
    held_mv = f.mv;
    assert(held_integrator > 0 && held_mv < 5000);
    for (int i = 0; i < 200; ++i) {
        stream_point(&f, MWB_STREAM_SPEED, 0, -20000, 1500, 0, 0, 1500);
        step(&f, i < 100 ? 0 : -1400, 0);
        assert(f.board.integrator == held_integrator && f.mv == held_mv);
    }
    plant_nm = 0.0f;
    for (int i = 0; i < 600; ++i) {
        stream_point(&f, MWB_STREAM_SPEED, 0, -20000, 1500, 0, 0, 1500);
        plant_nm += 0.25f * (f.mv * 0.0005f - 0.15f - plant_nm);
        step(&f, -20000, (int32_t)(-plant_nm * 1000.0f));
    }
    assert(f.board.integrator != held_integrator);
    assert(f.input.torque_milli >= -1525 && f.input.torque_milli <= -1475);
    held_mv = f.mv;
    stream_point(&f, MWB_STREAM_SPEED, 0, 0, 1500, 0, 0, 2000);
    step(&f, 0, 0);
    assert(f.mv <= held_mv);
    for (int i = 0; i < 8; ++i) step(&f, 0, 2100);
    assert(f.mv < held_mv);
    puts("PASS: rotating brake holds its PI output below 1.5 rpm, resumes on reverse motion and converges within 25 mNm");

    /* Preserve output across the Speed -> Current transition even with a finite slew rate. */
    held_mv = f.mv;
    f.board.v2.dac_slew_mv_s = 1000;
    stream_point(&f, MWB_STREAM_CURRENT, 0, 0, -1000, 0, 0, MWB_STREAM_BRAKE_DIRECT_MV | held_mv);
    assert(f.mv == held_mv && f.board.brake_mv == held_mv);
    step(&f, -20000, -1500);
    assert(f.mv == held_mv && f.stream_mode == MWB_STREAM_CURRENT && f.stream_can[0] == 0x61);
    stream_point(&f, MWB_STREAM_REST, 0, 0, 0, 0, 0, 0);
    assert(f.mv == 0);
    puts("PASS: Speed -> Current switches to latched DAC voltage without a slew dip; Rest immediately unloads");
}

static void stream_regression(void)
{
    fixture f;
    uint32_t at;
    mwb_frame query = {0};
    mailbox_regression();
    adjacent_feedforward_points();
    stream_feedback_regression();
    stall_angle_limits();
    for (unsigned period = 2; period <= 5; period += 3) {
        init_stream(&f, (uint16_t)period);
        query.message = MWB_GET_FEATURES;
        query.length = 0;
        feed(&f, &query);
        assert(f.last.length == MWB_FEATURES_SIZE && (mwb_get_u32(f.last.payload+4) & MWB_FEATURE_STREAM_MODES));
        assert(f.last.payload[MWB_FEATURES_FW_MAJOR] == 2 && f.last.payload[MWB_FEATURES_FW_MINOR] == 4 &&
               f.last.payload[MWB_FEATURES_FW_PATCH] == 4);
        query.length = query.payload[0] = 1;
        feed(&f, &query);
        assert(f.last.length == 17 && mwb_get_u16(f.last.payload+13) == 127 && mwb_get_u16(f.last.payload+15) == period);
        query.message = MWB_GET_CAPS;
        feed(&f, &query);
        assert(f.last.message == MWB_CAPS && f.last.length == 17 && mwb_get_u16(f.last.payload+15) == period);
        stream_point(&f, MWB_STREAM_CURRENT, 0, 0, -1250, 0, 0, 0);
        f.now += period;
        bench_tick(&f.board, f.now, &f.input);
        assert(f.stream_length == 3 && f.stream_can[0] == 0x61 && f.stream_can[1] == 0xff && f.stream_can[2] == 0x83);
    }
    puts("PASS: legacy 13-byte and extended 17-byte handshakes, mask 0x003f, 5 ms and 2 ms clocks; signed current -1.25 A = 61 FF 83");
    init_stream(&f, 5);
    f.input.drive_fault = f.input.dac_fault = 1;
    f.input.power_ok = 0;
    for (unsigned i = 0; i < 12000; ++i) {
        int32_t speed = i < 6000 ? 30000 : -30000;
        uint32_t load = i < 6000 ? 16500 : 10000;
        stream_point(&f, MWB_STREAM_SPEED, 0, speed, 2200, 0, 0, load);
        step(&f, i < 20 ? 73000 : speed, (int32_t)load);
        assert(f.board.live_target_mnm == load && f.stream_length == 7 && f.board.stage == MWB_LIVE_TRACK);
        assert(f.stream_can[1] == (i < 6000 ? 0x41 : 0xc1));
    }
    assert(f.stream_calls == 12000);
    puts("PASS: 12000 streamed speed commands and 12000 outputs at 5 ms, +30 rpm/16.5 Nm for 30 s to -30 rpm/10 Nm for 30 s; ProtectMask=None tolerates transient +73 rpm and stale/fault inputs");
    stream_point(&f, MWB_STREAM_REST, 0, 0, 0, 0, 0, 0);
    assert(!f.mv && !f.speed && !f.ma && f.board.stage == MWB_LIVE_TRACK);
    for (int i = 0; i <= 720; ++i) {
        int32_t target = i <= 360 ? i*1000 : (720-i)*1000;
        uint8_t expected[8];
        stream_point(&f, MWB_STREAM_POSITION, target, 30000, 1000, 0, 0, 1200);
        step(&f, i < 360 ? 30000 : -30000, 1200);
        assert(encos_position_command(expected, target, 30000, 1000) == 8);
        assert(f.stream_length == 8 && !memcmp(expected, f.stream_can, 8) && f.board.stage == MWB_LIVE_TRACK);
    }
    assert(f.last.message == MWB_POSITION_TELEMETRY);
    puts("PASS: streaming position 0..360..0 deg, 721 successive native frames with 1-degree increments and brake target");
    mit_ranges(&f.board);
    stream_point(&f, MWB_STREAM_MIT, 0, 0, 0, 0, 0, 300);
    step(&f, 0, 300);
    {
        const uint8_t expected[] = {0,0,0,0x7f,0xff,0x7f,0xf7,0xff};
        const uint8_t feedback[] = {0x20,0xff,0xff,0xff,0xff,0xff,100,110};
        encos_feedback decoded;
        assert(f.stream_mode == MWB_STREAM_MIT && !memcmp(f.stream_can, expected, 8));
        assert(encos_mixed_feedback(feedback, 8, &f.board.drive_ranges, &decoded) == 1);
        assert(decoded.milli_amp == 30000 && decoded.milli_rpm == 171887 && decoded.mixed_angle_mdeg == 716197);
    }
    stream_point(&f, MWB_STREAM_MIT, 0, 0, 0, 0, 501000, 300);
    assert(f.last.message == MWB_NACK && f.last.payload[5] == MWB_UNSAFE_PLAN && !f.mv && !f.ma);
    puts("PASS: MIT E0 17..1C ranges, ENCOS truncation midpoint, feedback decode, rejected Kp 501 > driver limit 500");
    init_stream(&f, 5);
    stream_point(&f, MWB_STREAM_MOTOR_TORQUE, 0, 0, 0, -2500, 0, 0);
    step(&f, 0, 0);
    assert(f.stream_length == 3 && f.stream_can[0] == 0x65 && f.stream_can[1] == 0xff && f.stream_can[2] == 6);
    bench_local_keys(&f.board, f.now, 0, 1);
    assert(!f.mv && !f.ma && f.board.k2_stopped);
    stream_point(&f, MWB_STREAM_CURRENT, 0, 0, 1500, 0, 0, 0);
    assert(f.last.message == MWB_NACK);
    init_stream(&f, 5);
    stream_point(&f, MWB_STREAM_CURRENT, 0, 0, 1500, 0, 0, 0);
    at = f.now;
    while (f.now-at < 595) step(&f, 0, 0);
    assert(f.board.stage == MWB_LIVE_TRACK);
    step(&f, 0, 0);
    assert(f.board.fault == MWB_HEARTBEAT_LOST && !f.ma && !f.mv);
    init_stream(&f, 5);
    stream_point(&f, MWB_STREAM_CURRENT, 0, 0, 1500, 0, 0, 0);
    control(&f, MWB_ESTOP, 0);
    assert(f.board.fault == MWB_EMERGENCY_STOP && !f.ma && !f.mv);
    puts("PASS: pure torque -2.50 Nm = 65 FF 06; K2, ESTOP and exact 600 ms disconnect watchdog zero both outputs");
    {
        mwb_frame live = {0};
        uint32_t held_heartbeat;
        uint16_t held_mv;
        init_stream(&f, 5);
        live.message = MWB_LIVE_COMMAND;
        live.length = MWB_LIVE_CMD_SIZE;
        mwb_put_u32(live.payload, f.board.boot);
        live.payload[MWB_LIVE_MODE] = MWB_LIVE_DEBUG;
        mwb_put_i32(live.payload+MWB_LIVE_SPEED, -30000);
        mwb_put_u32(live.payload+MWB_LIVE_CURRENT, 2000);
        mwb_put_u16(live.payload+MWB_LIVE_DAC_MV, 1400);
        feed(&f,&live);
        step(&f,0,0);
        assert(f.mv && f.ma && f.speed < 0);
        held_heartbeat = f.board.last_heartbeat;
        held_mv = f.mv;
        mwb_put_u32(live.payload + MWB_LIVE_CURRENT, f.board.v2.motor_limit_ma + 1);
        feed(&f, &live);
        assert(f.last.message == MWB_NACK && f.board.motor_ma == 2000 && f.board.last_heartbeat == held_heartbeat);
        mwb_put_i32(live.payload + MWB_LIVE_SPEED, 30000);
        mwb_put_u32(live.payload + MWB_LIVE_CURRENT, 6553600);
        feed(&f, &live);
        assert(f.board.stage == MWB_DEBUG_OPEN && f.board.motor_rpm == -30000 && f.board.motor_ma == 2000);
        assert(f.board.last_heartbeat == held_heartbeat && f.mv == held_mv && f.ma == 2000 && f.speed == -30000);
        live.payload[MWB_LIVE_MODE] = MWB_LIVE_IDLE;
        feed(&f,&live);
        assert(!f.mv && !f.ma && !f.speed && f.board.stage == MWB_IDLE);
        stream_point(&f, MWB_STREAM_SPEED, 0, 1000, 1000, 0, 0, 2000);
        live.payload[MWB_LIVE_MODE] = MWB_LIVE_DEBUG;
        mwb_put_u32(live.payload + MWB_LIVE_CURRENT, 1000);
        feed(&f, &live);
        assert(f.last.message == MWB_NACK && f.board.live_mode == MWB_LIVE_STREAM);
        mwb_frame query = {0};
        query.message = MWB_GET_FEATURES;
        query.length = 1;
        query.payload[0] = MWB_REQUEST_BRAKE_STATUS;
        feed(&f, &query);
        assert(mwb_get_u32(f.last.payload + MWB_FEATURES_BITS) & MWB_FEATURE_BRAKE_STATUS);
        step(&f, 1000, 0);
        assert(mwb_payload_length_valid(&f.last) && f.last.payload[f.last.length-1] == MWB_BRAKE_LOW_SLIP && !f.mv);
        step(&f, 2000, 0);
        assert(!f.last.payload[f.last.length-1]);
        control(&f, MWB_ESTOP, 0);
        live.payload[MWB_LIVE_MODE] = MWB_LIVE_IDLE;
        feed(&f, &live);
        assert(f.board.stage == MWB_FAULT_LATCHED && f.board.fault == MWB_EMERGENCY_STOP && !f.mv && !f.ma);
        control(&f, MWB_CLEAR_FAULT, 0);
        assert(f.board.stage == MWB_IDLE);
        uint16_t seq = f.board.publish_seq;
        for (int i=0; i<2000; ++i) {
            step(&f, 0, 0);
            assert(f.last.seq == seq++ && mwb_payload_length_valid(&f.last));
            assert(mwb_get_u32(f.last.payload + MWB_BATCH_HEADER + MWB_SAMPLE_TICK) == f.now);
        }
        puts("PASS: 2000 consecutive 5 ms frames, low slip status, protocol exclusion, ESTOP latch and reset");
        puts("PASS: legacy debug rejects an overflowing current limit and Idle resets OUT1 and current immediately");
    }
    {
        const uint16_t masks[] = {MWB_PROT_MOTOR_STALE, MWB_PROT_TORQUE_STALE, MWB_PROT_BUS_POWER,
                                   MWB_PROT_OVERTEMP, MWB_PROT_DAC_MISMATCH, MWB_PROT_OVERLOAD};
        const uint8_t faults[] = {MWB_MOTOR_STALE, MWB_TORQUE_STALE, MWB_POWER, MWB_OVERTEMPERATURE,
                                  MWB_DAC_MISMATCH, MWB_OVERLOAD};
        for (unsigned i = 0; i < sizeof faults; ++i) {
            init_stream(&f, 5);
            f.board.v2.protect_mask = masks[i];
            f.board.v2.ntc_trip_cc = 6000;
            f.board.v2.trip_mnm = 2000;
            f.input.drive_fault = f.input.dac_fault = 1;
            f.input.power_ok = 0;
            f.input.ntc_cc = 6500;
            f.input.torque_milli = 2500;
            f.input.at[BENCH_TORQUE] = f.now - 400;
            stream_point(&f, MWB_STREAM_CURRENT, 0, 0, -1000, 0, 0, 0);
            bench_tick(&f.board, f.now + 5, &f.input);
            assert(f.board.fault == faults[i] && !f.mv && !f.ma);
        }
    }
    puts("PASS: all six individually selected protection bits trip their corresponding fault");

    rotating_brake_regression();

    /* v2.4.0: direct open-loop brake voltage alongside current sine, slope-normalized torque PI, and stall closed-loop */
    init_stream(&f, 5);
    stream_point(&f, MWB_STREAM_CURRENT, 0, 0, -1000, 0, 0, MWB_STREAM_BRAKE_DIRECT_MV | 5000u);
    for (int i = 0; i < 40; ++i) step(&f, 0, 0);
    assert(f.mv == 5000 && f.stream_length == 3 && f.stream_can[0] == 0x61);

    init_stream(&f, 5);
    f.board.v2.kp_x100 = 1500;
    f.board.v2.ki_x100 = 4000;
    f.board.v2.ff_count = 4;
    f.board.v2.ff[0].torque_mnm = 0;    f.board.v2.ff[0].mv = 0;
    f.board.v2.ff[1].torque_mnm = 317;  f.board.v2.ff[1].mv = 2000;
    f.board.v2.ff[2].torque_mnm = 1983; f.board.v2.ff[2].mv = 4000;
    f.board.v2.ff[3].torque_mnm = 2778; f.board.v2.ff[3].mv = 5000;
    {
        float plant_t = 0.0f;
        for (int i = 0; i < 600; ++i) {
            stream_point(&f, MWB_STREAM_SPEED, 0, 20000, 1000, 0, 0, 1500u);
            /* Brake with a 100 ms torque response and +0.25 Nm drift relative to the feedforward table. */
            float target_t = f.mv > 1600 ? ((f.mv - 1600.0f) / 1150.0f + 0.25f) : 0.0f;
            plant_t += 0.05f * (target_t - plant_t);
            step(&f, 20000, (int32_t)(plant_t * 1000.0f));
        }
        assert(f.input.torque_milli >= 1475 && f.input.torque_milli <= 1525);
    }

    /* A native position servo applies torque through the locked fixture's compliance. */
    {
        float angle = -90.0f, plant_t = 0.0f;
        init_stream(&f, 5);
        stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 4000, 1800, 0, MWB_STREAM_BRAKE_DIRECT_MV | 6000u);
        step(&f, 0, 0);
        for (int i = 0; i < 600; ++i) {
            stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 4000, 1800, 0, MWB_STREAM_BRAKE_DIRECT_MV | 6000u);
            step_stall_plant(&f, 8.0f, 0.0f, &angle, &plant_t);
        }
        assert(f.mv == 6000 && f.input.torque_milli >= 1720 && f.input.torque_milli <= 1880);
    }
    {
        /* A geared shaft crosses backlash before transmitting the fixture reaction. */
        float angle = -90.0f, plant_t = 0.0f;
        int32_t peak_t = 0;
        init_stream(&f, 5);
        stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 1000, 0, 0, MWB_STREAM_BRAKE_DIRECT_MV | 6000u);
        step(&f, 0, 0);
        for (int i = 0; i < 1600; ++i) {
            float t_s = i * 0.005f;
            float tgt_nm = t_s < 3.0f ? (2.0f * t_s / 3.0f) : (t_s < 6.0f ? (2.0f - (t_s - 3.0f) / 3.0f) : 1.0f);
            stream_point(&f, MWB_STREAM_STALL_TORQUE, 0, 0, 1000, (int32_t)(tgt_nm * 1000.0f), 0, MWB_STREAM_BRAKE_DIRECT_MV | 6000u);
            step_stall_plant(&f, 20.0f, 0.12f, &angle, &plant_t);
            if (f.input.torque_milli > peak_t) peak_t = f.input.torque_milli;
        }
        assert(f.mv == 6000 && peak_t >= 1800 && peak_t <= 2300);
        assert(f.input.torque_milli >= 880 && f.input.torque_milli <= 1120);
    }
    puts("PASS: direct brake mV + current, slope-normalized torque PI, and 200 Hz native-position stall loop with and without backlash");
}

int main(int argc, char **argv)
{
    assert(argc == 2);
    if (!strcmp(argv[1], "--stream")) { stream_regression(); return 0; }
    shared_vectors(argv[1]);
    devices();
    encos_type1_ranges();
    encos_wire_boundaries();
    encos_mixed_wire_ranges();
    dyn200_raw_torque();
    wide_board_sample();
    normal();
    fault_cases();
    v1_profile();
    v1_flash_profile();
    v1_curve();
    v1_curve_rejections();
    v1_curve_stops();
    v1_curve_speed_guard();
    v1_usb_link_loss();
    offline_curve_recipe();
    offline_endurance_recipe();
    motor_phase_range();
    drive_temperature_telemetry();
    position_cycle();
    position_faults();
    return 0;
}
