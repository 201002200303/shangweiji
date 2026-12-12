#ifndef BENCH_H
#define BENCH_H

#include "mwb_board_protocol.h"
#include "devices.h"

enum bench_source {
    BENCH_MOTOR, BENCH_TORQUE, BENCH_DAC, BENCH_POWER, BENCH_NTC, BENCH_ANGLE, BENCH_PHASE_RANGE, BENCH_SOURCES
};

typedef struct {
    uint32_t at[BENCH_SOURCES];
    uint8_t valid;
    int32_t rpm_milli, torque_milli, raw_torque_milli, motor_ma, bus_ma, angle_mdeg;
    int32_t phase_range_min_ma, phase_range_max_ma;
    uint32_t bus_mv;
    uint16_t dac_mv;
    int16_t motor_cc, drive_cc, ntc_cc;
    uint8_t power_ok, drive_fault, dac_fault, drive_temp_valid;
} bench_inputs;

typedef struct {
    uint8_t armed;
    uint16_t dac_range_mv, dac_limit_mv, dac_slew_mv_s;
    uint32_t sensor_range_mnm, safe_torque_mnm, trip_mnm, max_speed_mrpm, max_motor_ma;
    int16_t max_motor_cc, max_ntc_cc;
    float kp, ki, kd; /* mV/(N*m), mV/(N*m*s), mV*s/(N*m) */
} bench_limits;

typedef struct {
    void *context;
    /* Nonblocking. Zero PWM must be applied before enqueueing zero current. */
    void (*output)(void *context, uint16_t millivolts, int32_t mrpm, uint32_t ma);
    void (*transmit)(void *context, const mwb_frame *frame, int priority);
    void (*buzz)(void *context, int asserted);
} bench_io;

typedef struct {
    uint32_t target, ramp, speed_tol, torque_tol, stable, hold, acquire, unload_tol, unload, stop, ma, id;
    int32_t speed;
} bench_plan;

typedef struct {
    uint32_t end_ms, target_mnm;
} bench_curve_segment;

typedef uint8_t (*bench_store_recipe)(void *context, const uint8_t *data, uint8_t length);

typedef struct {
    uint32_t torque_mnm;
    uint16_t mv;
} bench_ff_point;

typedef struct {
    uint8_t dyn_address, dyn_decimals, dyn_stop_bits, can_reply_type, ff_count;
    int8_t dyn_sign;
    uint16_t can_id, dyn_poll_ms, type1_speed_range_mrad_s, type1_phase_range_ma;
    uint16_t dac_range_mv, dac_limit_mv, dac_bias_mv, dac_mismatch_mv;
    uint16_t protect_mask, motor_max_age_ms, torque_max_age_ms;
    int16_t motor_trip_cc, ntc_trip_cc;
    int32_t dyn_zero_mnm;
    uint32_t dyn_baud, motor_limit_ma, dac_slew_mv_s;
    uint32_t kp_x100, ki_x100, kd_x100;
    uint32_t trip_mnm, bus_min_mv, bus_max_mv, bus_max_ma;
    bench_ff_point ff[MWB_FF_MAX_POINTS];
} bench_v2_params;

typedef void (*bench_apply_params)(void *context, const bench_v2_params *params);
typedef void (*bench_position_output)(void *context, uint16_t dac_mv, int32_t angle_mdeg,
                                      uint32_t speed_mrpm, uint32_t current_ma);
typedef void (*bench_stream_output)(void *context, uint16_t dac_mv, const uint8_t can[8],
                                    uint8_t length, uint8_t reply_type, uint8_t mode);

typedef struct {
    bench_io io;
    bench_limits limits;
    bench_inputs input;
    bench_plan plan;
    mwb_reader reader;
    mwb_frame last_request, last_reply;
    uint32_t boot, run, run_counter, now, phase_at, acquire_at, stable_at, last_heartbeat, last_byte;
    uint32_t max_torque, trip, last_tick, last_publish, torque_pid_at;
    uint16_t motor_age, torque_age, pulse_seq, publish_seq, brake_mv;
    uint8_t stage, fault, configured, planned, sequenced, pulse_seen, stable_seen, pid_seen, tick_seen;
    bench_curve_segment curve[MWB_CURVE_MAX_SEGMENTS];
    uint32_t curve_elapsed, curve_target, curve_speed_out_at;
    uint8_t board_type, curve_count, run_curve, curve_segment, curve_speed_out;
    void *storage_context;
    bench_store_recipe storage_write;
    uint8_t recipe[MWB_RECIPE_MAX_SIZE], recipe_length;
    uint8_t keys_mapped, keys_seen, start_pressed, start_ready, stop_pressed;
    uint8_t offline_running, offline_dwell, offline_stopping;
    uint32_t start_changed_at, offline_round, offline_rounds;
    int32_t motor_rpm;
    uint32_t motor_ma;
    float ramp_demand, integrator, derivative, last_measured, desired_mv, slew_mv;
    /* v2.0.0 live streaming & configurable parameters */
    uint8_t v2_enabled, v2_from_flash, live_mode, k2_stopped;
    uint32_t live_target_mnm, live_run_id;
    uint16_t live_direct_mv;
    float live_pid_out;
    bench_v2_params v2;
    void *v2_context;
    bench_apply_params v2_apply;
    bench_store_recipe v2_save;
    bench_position_output position_output;
    uint8_t drive_temp_telemetry;
    int32_t position_origin_mdeg, position_target_mdeg;
    uint32_t position_speed_mrpm;
    encos_ranges drive_ranges;
    bench_stream_output stream_output;
    uint16_t stream_period_ms, stream_seq;
    uint8_t stream_mode, stream_can[8], stream_length, stream_reply_type;
    uint8_t live_brake_direct, stall_pid_seen, stall_dither_tick;
    int8_t stall_spd_sign;
    int32_t stall_target_mnm, stall_limit_ma;
    uint32_t stall_pid_at;
    double stall_pos_deg, stall_anchor_deg;
    float stall_base_ma, stall_ctrl_ma, stall_gain_ma_nm, stall_last_meas, stall_last_target, stall_dtau_filt, stall_stuck_s;
    float stall_ref_rate_filt;
} bench;

void bench_init(bench *b, uint32_t boot, const bench_limits *limits, const bench_io *io);
void bench_enable_v1(bench *b);
void bench_v2_defaults(bench_v2_params *params);
int bench_v2_decode_params(bench_v2_params *out, const uint8_t *payload, uint8_t length);
int bench_v2_load_params(bench_v2_params *out, const uint8_t *blob, uint8_t length);
void bench_v2_encode_params(const bench_v2_params *in, uint32_t boot_id, uint8_t flags, uint8_t out[MWB_PARAMS_SIZE]);
void bench_enable_v2(bench *b, const bench_v2_params *params, int from_flash,
                     void *context, bench_apply_params apply_cb, bench_store_recipe save_cb);
void bench_enable_position(bench *b, bench_position_output output);
void bench_enable_stream(bench *b, uint16_t period_ms, bench_stream_output output);
void bench_attach_storage(bench *b, void *context, bench_store_recipe write, const uint8_t *saved, uint8_t length);
void bench_enable_keys(bench *b);
void bench_local_keys(bench *b, uint32_t now, int start_pressed, int stop_pressed);
void bench_link_lost(bench *b, uint32_t now);
void bench_feed(bench *b, uint32_t now, const uint8_t *bytes, size_t size);
void bench_tick(bench *b, uint32_t now, const bench_inputs *inputs);
int bench_active(const bench *b);
int bench_limits_valid(const bench_limits *limits);

#endif
