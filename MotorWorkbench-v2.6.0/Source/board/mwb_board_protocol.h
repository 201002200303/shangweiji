#ifndef MWB_BOARD_PROTOCOL_H
#define MWB_BOARD_PROTOCOL_H

#include <stddef.h>
#include <stdint.h>
#include <string.h>

enum {
    MWB_VERSION = 1, MWB_MAX_PAYLOAD = 240, MWB_FRAME_OVERHEAD = 9,
    MWB_MAX_FRAME = MWB_MAX_PAYLOAD + MWB_FRAME_OVERHEAD,
    MWB_HEARTBEAT_MS = 200, MWB_HEARTBEAT_TIMEOUT_MS = 600, MWB_CONTROL_PERIOD_MS = 5, MWB_FRAME_GAP_MS = 30,
    MWB_UNKNOWN_AGE = 65535, MWB_MAX_SAMPLES = 5
};

enum mwb_message {
    MWB_HEARTBEAT = 0x01, MWB_GET_CAPS = 0x02, MWB_GET_FEATURES = 0x03, MWB_GET_SAVED_RECIPE = 0x04,
    MWB_GET_PARAMS = 0x05, MWB_GET_ANGLE = 0x06, MWB_GET_MOTOR_PHASE_RANGE = 0x07,
    MWB_SET_CONFIG = 0x10, MWB_SET_PARAMS = 0x11, MWB_ZERO_TORQUE = 0x12,
    MWB_STEP_PLAN = 0x20, MWB_RUNTIME_CONTROL = 0x21, MWB_CURVE_PLAN = 0x22,
    MWB_SAVE_RECIPE = 0x23, MWB_LIVE_COMMAND = 0x24, MWB_POSITION_COMMAND = 0x25, MWB_STREAM_SETPOINT = 0x26,
    MWB_TELEMETRY_BATCH = 0x80, MWB_EVENT_ALARM = 0x81, MWB_CAPS = 0x82,
    MWB_FEATURES = 0x83, MWB_CURVE_TELEMETRY = 0x84, MWB_SAVED_RECIPE = 0x85,
    MWB_PARAMS = 0x86, MWB_ANGLE = 0x87, MWB_POSITION_TELEMETRY = 0x88, MWB_MOTOR_PHASE_RANGE = 0x89,
    MWB_ACK = 0xf0, MWB_NACK = 0xf1
};
enum {
    MWB_FEATURE_CURVE = 1u, MWB_FEATURE_OFFLINE_RECIPE = 2u, MWB_FEATURE_LIVE_STREAM = 4u,
    MWB_FEATURE_POSITION = 8u, MWB_FEATURE_MOTOR_PHASE_RANGE = 16u, MWB_FEATURE_STREAM_MODES = 32u,
    MWB_FEATURE_DRIVE_TEMP = 64u, MWB_REQUEST_DRIVE_TEMP = 2u,
    MWB_FEATURE_BRAKE_STATUS = 128u, MWB_REQUEST_BRAKE_STATUS = 3u,
    MWB_BRAKE_LOW_SLIP = 1u,
    MWB_BOARD_V1 = 1, MWB_BOARD_V2 = 2
};
enum { MWB_FEATURE_LOCAL_ARMED = 1u, MWB_FEATURE_CONFIGURED = 2u };
enum { MWB_RECIPE_CURVE = 1, MWB_RECIPE_ENDURANCE = 2 };
enum { MWB_RECIPE_PRESENT = 1u, MWB_RECIPE_READY = 2u, MWB_RECIPE_RUNNING = 4u, MWB_RECIPE_KEYS_MAPPED = 8u };
#define MWB_RECIPE_LINEAR UINT32_C(0x80000000)
#define MWB_RECIPE_DURATION_MASK UINT32_C(0x7fffffff)
enum mwb_action { MWB_START = 1, MWB_STOP, MWB_ESTOP, MWB_CLEAR_FAULT };
enum mwb_stage {
    MWB_IDLE, MWB_SPIN_UP, MWB_STABILIZING, MWB_LOADING, MWB_HOLDING,
    MWB_UNLOADING, MWB_STOPPING, MWB_COMPLETE, MWB_FAULT_LATCHED,
    MWB_DEBUG_OPEN, MWB_LIVE_TRACK
};
enum mwb_live_mode {
    MWB_LIVE_IDLE = 0, MWB_LIVE_DEBUG = 1, MWB_LIVE_TORQUE = 2, MWB_LIVE_UNLOAD = 3,
    MWB_LIVE_POSITION = 4, MWB_LIVE_STREAM = 5
};
enum mwb_stream_mode {
    MWB_STREAM_REST, MWB_STREAM_SPEED, MWB_STREAM_POSITION, MWB_STREAM_MIT,
    MWB_STREAM_CURRENT, MWB_STREAM_MOTOR_TORQUE, MWB_STREAM_STALL_TORQUE, MWB_STREAM_MODE_COUNT
};
#define MWB_STREAM_BRAKE_DIRECT_MV UINT32_C(0x80000000)
/* GET_CAPS/GET_FEATURES with payload 01 requests the extended reply. Empty requests retain the v2.2 layout. */
enum {
    MWB_EXT_MODES = 13, MWB_EXT_PERIOD_MS = 15, MWB_EXT_SIZE = 17,
    MWB_STREAM_RUN = 4, MWB_STREAM_MODE = 8, MWB_STREAM_POSITION_MDEG = 9, MWB_STREAM_SPEED_MRPM = 13,
    MWB_STREAM_CURRENT_MA = 17, MWB_STREAM_FF_MNM = 21, MWB_STREAM_KP_X1000 = 25,
    MWB_STREAM_KD_X1000 = 29, MWB_STREAM_BRAKE_MNM = 33, MWB_STREAM_SIZE = 37
};
enum {
    MWB_PROT_MOTOR_STALE = 1u, MWB_PROT_TORQUE_STALE = 2u, MWB_PROT_BUS_POWER = 4u,
    MWB_PROT_OVERTEMP = 8u, MWB_PROT_DAC_MISMATCH = 16u, MWB_PROT_OVERLOAD = 32u
};
enum mwb_fault {
    MWB_NO_FAULT, MWB_HEARTBEAT_LOST, MWB_TORQUE_STALE, MWB_MOTOR_STALE, MWB_OVERLOAD,
    MWB_POWER, MWB_OVERTEMPERATURE, MWB_DAC_MISMATCH, MWB_ACQUIRE_TIMEOUT, MWB_UNLOAD_TIMEOUT,
    MWB_STOP_TIMEOUT, MWB_EMERGENCY_STOP
};
enum mwb_status {
    MWB_OK, MWB_INVALID_PAYLOAD, MWB_WRONG_BOOT, MWB_SEQUENCE_REJECTED, MWB_WRONG_STATE,
    MWB_UNSAFE_CONFIG, MWB_UNSAFE_PLAN, MWB_INTERLOCK_ACTIVE, MWB_WRONG_REFERENCE,
    MWB_STORAGE_UNAVAILABLE, MWB_STORAGE_FULL
};

/* All names below are payload offsets, except the per-sample offsets which are relative to the sample. */
enum {
    MWB_BOOT_ID = 0,
    MWB_HEARTBEAT_RUN = 4, MWB_HEARTBEAT_SIZE = 8,
    MWB_CAPS_RUN = 4, MWB_CAPS_STAGE = 8, MWB_CAPS_FAULT = 9, MWB_CAPS_HAS_SEQ = 10,
    MWB_CAPS_LAST_SEQ = 11, MWB_CAPS_SIZE = 13,
    MWB_FEATURES_BITS = 4, MWB_FEATURES_BOARD = 8, MWB_FEATURES_FLAGS = 9,
    MWB_FEATURES_FW_MAJOR = 10, MWB_FEATURES_FW_MINOR = 11, MWB_FEATURES_FW_PATCH = 12,
    MWB_FEATURES_SIZE = 13,
    MWB_CONFIG_RANGE = 4, MWB_CONFIG_MAX_TORQUE = 8, MWB_CONFIG_TRIP = 12,
    MWB_CONFIG_MAX_MOTOR_AGE = 16, MWB_CONFIG_MAX_TORQUE_AGE = 18,
    MWB_CONFIG_HOLD_TRIGGER = 20, MWB_CONFIG_SIZE = 21, MWB_HOLD_BOTH_STABLE = 1,
    MWB_PLAN_ID = 4, MWB_PLAN_SPEED = 8, MWB_PLAN_CURRENT_LIMIT = 12, MWB_PLAN_TORQUE = 16,
    MWB_PLAN_RAMP = 20, MWB_PLAN_SPEED_TOLERANCE = 24, MWB_PLAN_TORQUE_TOLERANCE = 28,
    MWB_PLAN_STABLE_MS = 32, MWB_PLAN_HOLD_MS = 36, MWB_PLAN_ACQUIRE_TIMEOUT = 40,
    MWB_PLAN_UNLOAD_TOLERANCE = 44, MWB_PLAN_UNLOAD_TIMEOUT = 48, MWB_PLAN_STOP_TIMEOUT = 52,
    MWB_PLAN_SIZE = 56,
    MWB_CURVE_COUNT = 56, MWB_CURVE_HEADER = 57, MWB_CURVE_MAX_SEGMENTS = 20,
    MWB_CURVE_SEGMENT_KIND = 0, MWB_CURVE_SEGMENT_DURATION = 1, MWB_CURVE_SEGMENT_TARGET = 5,
    MWB_CURVE_SEGMENT_SIZE = 9, MWB_CURVE_HOLD = 0, MWB_CURVE_LINEAR = 1,
    MWB_RECIPE_KIND = 4, MWB_RECIPE_COUNT = 5, MWB_RECIPE_ROUNDS = 6,
    MWB_RECIPE_SPEED = 10, MWB_RECIPE_CURRENT_LIMIT = 14, MWB_RECIPE_TORQUE = 18,
    MWB_RECIPE_RAMP = 22, MWB_RECIPE_SPEED_TOLERANCE = 26, MWB_RECIPE_TORQUE_TOLERANCE = 30,
    MWB_RECIPE_STABLE_MS = 34, MWB_RECIPE_HOLD_MS = 38, MWB_RECIPE_ACQUIRE_TIMEOUT = 42,
    MWB_RECIPE_UNLOAD_TOLERANCE = 46, MWB_RECIPE_UNLOAD_TIMEOUT = 50, MWB_RECIPE_STOP_TIMEOUT = 54,
    MWB_RECIPE_SENSOR_RANGE = 58, MWB_RECIPE_MAX_TORQUE = 62, MWB_RECIPE_TRIP = 66,
    MWB_RECIPE_MAX_MOTOR_AGE = 70, MWB_RECIPE_MAX_TORQUE_AGE = 71, MWB_RECIPE_HEADER = 72,
    MWB_RECIPE_SEGMENT_SIZE = 8, MWB_RECIPE_SEGMENT_DURATION = 0, MWB_RECIPE_SEGMENT_TARGET = 4,
    MWB_RECIPE_MAX_SIZE = MWB_RECIPE_HEADER + MWB_CURVE_MAX_SEGMENTS * MWB_RECIPE_SEGMENT_SIZE,
    MWB_RECIPE_MAX_ROUNDS = 999999, MWB_RECIPE_DWELL_MS = 30000,
    MWB_SAVED_RECIPE_FLAGS = 4, MWB_SAVED_RECIPE_HEADER = 5,
    MWB_CONTROL_ACTION = 4, MWB_CONTROL_REFERENCE = 5, MWB_CONTROL_SIZE = 9,
    MWB_REPLY_REQUEST = 4, MWB_REPLY_STATUS = 5, MWB_REPLY_RUN = 6, MWB_REPLY_SIZE = 10,
    MWB_BATCH_RUN = 4, MWB_BATCH_COUNT = 8, MWB_BATCH_HEADER = 9,
    MWB_SAMPLE_TICK = 0, MWB_SAMPLE_STAGE = 4, MWB_SAMPLE_FAULT = 5,
    MWB_SAMPLE_MOTOR_AGE = 6, MWB_SAMPLE_TORQUE_AGE = 8, MWB_SAMPLE_DAC_AGE = 10,
    MWB_SAMPLE_POWER_AGE = 12, MWB_SAMPLE_NTC_AGE = 14,
    MWB_SAMPLE_SPEED = 16, MWB_SAMPLE_TORQUE = 20, MWB_SAMPLE_MOTOR_CURRENT = 24,
    MWB_SAMPLE_DAC_COMMAND = 28, MWB_SAMPLE_DAC_MEASURED = 30, MWB_SAMPLE_BUS_MV = 32,
    MWB_SAMPLE_BUS_MA = 36, MWB_SAMPLE_MOTOR_CENTIC = 40, MWB_SAMPLE_NTC_CENTIC = 42,
    MWB_SAMPLE_SIZE = 44,
    MWB_CURVE_SAMPLE_SEGMENT = 44, MWB_CURVE_SAMPLE_ELAPSED = 45, MWB_CURVE_SAMPLE_TARGET = 49,
    MWB_CURVE_SAMPLE_SIZE = 53, MWB_CURVE_NO_SEGMENT = 255, MWB_CURVE_MAX_SAMPLES = 4,
    /* v2.0.0 live streaming & parameter configuration offsets */
    MWB_LIVE_RUN = 4, MWB_LIVE_MODE = 8, MWB_LIVE_SPEED = 9, MWB_LIVE_CURRENT = 13,
    MWB_LIVE_TARGET_TORQUE = 17, MWB_LIVE_DAC_MV = 21, MWB_LIVE_FLAGS = 23, MWB_LIVE_CMD_SIZE = 24,
    MWB_POSITION_RUN = 4, MWB_POSITION_TARGET = 8, MWB_POSITION_SPEED = 12,
    MWB_POSITION_CURRENT = 16, MWB_POSITION_TORQUE = 20, MWB_POSITION_CMD_SIZE = 24,
    MWB_ANGLE_TICK = 4, MWB_ANGLE_AGE = 8, MWB_ANGLE_VALUE = 10, MWB_ANGLE_SIZE = 14,
    MWB_PHASE_RANGE_TICK = 4, MWB_PHASE_RANGE_AGE = 8, MWB_PHASE_RANGE_MIN = 10,
    MWB_PHASE_RANGE_MAX = 14, MWB_PHASE_RANGE_SIZE = 18, MWB_PHASE_RANGE_MAX_AGE_MS = 2500,
    MWB_POSITION_SAMPLE_AGE = 44, MWB_POSITION_SAMPLE_ANGLE = 46, MWB_POSITION_SAMPLE_SIZE = 50,
    MWB_POSITION_SAMPLE_DRIVE_CENTIC = 50, MWB_POSITION_DRIVE_SAMPLE_SIZE = 52,
    MWB_ZERO_TORQUE_SIZE = 4,
    MWB_FF_MAX_POINTS = 11, MWB_FF_POINT_SIZE = 6,
    MWB_PARAMS_FLAGS = 4, MWB_PARAMS_DYN_ADDR = 5, MWB_PARAMS_DYN_DECIMALS = 6,
    MWB_PARAMS_DYN_SIGN = 7, MWB_PARAMS_DYN_STOPS = 8, MWB_PARAMS_CAN_TYPE = 9,
    MWB_PARAMS_CAN_ID = 10, MWB_PARAMS_DYN_BAUD = 12, MWB_PARAMS_DYN_POLL_MS = 16,
    MWB_PARAMS_DYN_ZERO = 18, MWB_PARAMS_T1_SPEED = 22, MWB_PARAMS_T1_PHASE = 24,
    MWB_PARAMS_MOTOR_LIMIT = 26, MWB_PARAMS_DAC_RANGE = 30, MWB_PARAMS_DAC_LIMIT = 32,
    MWB_PARAMS_DAC_SLEW = 34, MWB_PARAMS_DAC_BIAS = 38, MWB_PARAMS_KP_X100 = 40,
    MWB_PARAMS_KI_X100 = 44, MWB_PARAMS_KD_X100 = 48, MWB_PARAMS_PROTECT_MASK = 52,
    MWB_PARAMS_TRIP_MNM = 54, MWB_PARAMS_MOTOR_TRIP_CC = 58, MWB_PARAMS_NTC_TRIP_CC = 60,
    MWB_PARAMS_BUS_MIN_MV = 62, MWB_PARAMS_BUS_MAX_MV = 66, MWB_PARAMS_BUS_MAX_MA = 70,
    MWB_PARAMS_MOTOR_AGE = 74, MWB_PARAMS_TORQUE_AGE = 76, MWB_PARAMS_FF_COUNT = 78,
    MWB_PARAMS_RESERVED = 79, MWB_PARAMS_FF_TABLE = 80, MWB_PARAMS_DAC_MISMATCH = 146,
    MWB_PARAMS_SIZE = 148
};

typedef struct {
    uint16_t seq;
    uint8_t message, length;
    uint8_t payload[MWB_MAX_PAYLOAD];
} mwb_frame;

typedef struct {
    uint8_t bytes[MWB_MAX_FRAME];
    size_t count;
    mwb_frame frame;
} mwb_reader;

typedef void (*mwb_receive)(void *context, const mwb_frame *frame);

static inline uint16_t mwb_get_u16(const uint8_t *p)
{
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}
static inline uint32_t mwb_get_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}
static inline int16_t mwb_get_i16(const uint8_t *p)
{
    uint16_t value = mwb_get_u16(p);
    return (int16_t)(value <= INT16_MAX ? value : (int32_t)value - 65536);
}
static inline int32_t mwb_get_i32(const uint8_t *p)
{
    uint32_t value = mwb_get_u32(p);
    return value <= INT32_MAX ? (int32_t)value : -1 - (int32_t)(UINT32_MAX - value);
}
static inline void mwb_put_u16(uint8_t *p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}
static inline void mwb_put_u32(uint8_t *p, uint32_t value)
{
    mwb_put_u16(p, (uint16_t)value);
    mwb_put_u16(p + 2, (uint16_t)(value >> 16));
}
static inline void mwb_put_i16(uint8_t *p, int16_t value) { mwb_put_u16(p, (uint16_t)value); }
static inline void mwb_put_i32(uint8_t *p, int32_t value) { mwb_put_u32(p, (uint32_t)value); }

static inline int mwb_seq_is_newer(uint16_t next, uint16_t previous)
{
    uint16_t delta = (uint16_t)(next - previous);
    return delta > 0 && delta < 32768;
}

static inline uint16_t mwb_crc16(const uint8_t *bytes, size_t count)
{
    uint16_t crc = 0xffffu;
    size_t i;
    for (i = 0; i < count; ++i) {
        unsigned bit;
        crc ^= bytes[i];
        for (bit = 0; bit < 8; ++bit)
            crc = (uint16_t)((crc & 1u) ? (crc >> 1) ^ 0xa001u : crc >> 1);
    }
    return crc;
}

/* out must be separate from frame. Returns bytes written or zero for insufficient capacity/invalid length. */
static inline size_t mwb_encode(const mwb_frame *frame, uint8_t *out, size_t capacity)
{
    size_t length = (size_t)frame->length + MWB_FRAME_OVERHEAD;
    if (frame->length > MWB_MAX_PAYLOAD || capacity < length) return 0;
    out[0] = 0xaau;
    out[1] = 0x55u;
    out[2] = MWB_VERSION;
    mwb_put_u16(out + 3, frame->seq);
    out[5] = frame->message;
    out[6] = frame->length;
    memcpy(out + 7, frame->payload, frame->length);
    mwb_put_u16(out + length - 2, mwb_crc16(out + 2, length - 4));
    return length;
}

static inline void mwb_reader_reset(mwb_reader *reader) { reader->count = 0; }

static inline void mwb_reader_consume(mwb_reader *reader, size_t length)
{
    reader->count -= length;
    memmove(reader->bytes, reader->bytes + length, reader->count);
}

/* Reset before first use. The callback must consume/copy the frame before returning and must not reenter feed. */
static inline void mwb_reader_feed(mwb_reader *reader, const uint8_t *input, size_t count,
                                   mwb_receive receive, void *context)
{
    size_t i;
    for (i = 0; i < count; ++i) {
        uint8_t *bytes = reader->bytes;
        bytes[reader->count++] = input[i];
        while (reader->count != 0) {
            size_t length;
            if (bytes[0] != 0xaau || (reader->count >= 2 && bytes[1] != 0x55u) ||
                (reader->count >= 3 && bytes[2] != MWB_VERSION)) {
                mwb_reader_consume(reader, 1);
                continue;
            }
            if (reader->count < 7) break;
            if (bytes[6] > MWB_MAX_PAYLOAD) {
                mwb_reader_consume(reader, 1);
                continue;
            }
            length = (size_t)bytes[6] + MWB_FRAME_OVERHEAD;
            if (reader->count < length) break;
            if (mwb_crc16(bytes + 2, length - 4) != mwb_get_u16(bytes + length - 2)) {
                mwb_reader_consume(reader, 1);
                continue;
            }
            reader->frame.seq = mwb_get_u16(bytes + 3);
            reader->frame.message = bytes[5];
            reader->frame.length = bytes[6];
            memcpy(reader->frame.payload, bytes + 7, bytes[6]);
            mwb_reader_consume(reader, length);
            receive(context, &reader->frame);
        }
    }
}

/* Payload length and message ID must be checked before reading any fields. */
static inline int mwb_payload_length_valid(const mwb_frame *frame)
{
    uint8_t count;
    switch (frame->message) {
    case MWB_GET_CAPS: return !frame->length || (frame->length == 1 && frame->payload[0] == 1);
    case MWB_GET_FEATURES:
        return !frame->length || (frame->length == 1 &&
            (frame->payload[0] == 1 || frame->payload[0] == MWB_REQUEST_DRIVE_TEMP || frame->payload[0] == MWB_REQUEST_BRAKE_STATUS));
    case MWB_GET_SAVED_RECIPE: case MWB_GET_PARAMS:
    case MWB_GET_ANGLE: case MWB_GET_MOTOR_PHASE_RANGE: return frame->length == 0;
    case MWB_HEARTBEAT: return frame->length == MWB_HEARTBEAT_SIZE;
    case MWB_SET_CONFIG: return frame->length == MWB_CONFIG_SIZE;
    case MWB_SET_PARAMS: case MWB_PARAMS: return frame->length == MWB_PARAMS_SIZE;
    case MWB_ZERO_TORQUE: return frame->length == MWB_ZERO_TORQUE_SIZE;
    case MWB_LIVE_COMMAND: return frame->length == MWB_LIVE_CMD_SIZE;
    case MWB_POSITION_COMMAND: return frame->length == MWB_POSITION_CMD_SIZE;
    case MWB_STREAM_SETPOINT: return frame->length == MWB_STREAM_SIZE;
    case MWB_ANGLE: return frame->length == MWB_ANGLE_SIZE;
    case MWB_MOTOR_PHASE_RANGE: return frame->length == MWB_PHASE_RANGE_SIZE;
    case MWB_POSITION_TELEMETRY:
        return (frame->length == MWB_BATCH_HEADER + MWB_POSITION_SAMPLE_SIZE ||
                frame->length == MWB_BATCH_HEADER + MWB_POSITION_DRIVE_SAMPLE_SIZE ||
                frame->length == MWB_BATCH_HEADER + MWB_POSITION_SAMPLE_SIZE + 1 ||
                frame->length == MWB_BATCH_HEADER + MWB_POSITION_DRIVE_SAMPLE_SIZE + 1) &&
               frame->payload[MWB_BATCH_COUNT] == 1;
    case MWB_STEP_PLAN: return frame->length == MWB_PLAN_SIZE;
    case MWB_CURVE_PLAN:
        if (frame->length < MWB_CURVE_HEADER) return 0;
        count = frame->payload[MWB_CURVE_COUNT];
        return count > 0 && count <= MWB_CURVE_MAX_SEGMENTS &&
               frame->length == MWB_CURVE_HEADER + count * MWB_CURVE_SEGMENT_SIZE;
    case MWB_SAVE_RECIPE:
        if (frame->length < MWB_RECIPE_HEADER) return 0;
        count = frame->payload[MWB_RECIPE_COUNT];
        return count <= MWB_CURVE_MAX_SEGMENTS &&
               frame->length == MWB_RECIPE_HEADER + count * MWB_RECIPE_SEGMENT_SIZE;
    case MWB_RUNTIME_CONTROL: return frame->length == MWB_CONTROL_SIZE;
    case MWB_CAPS: return frame->length == MWB_CAPS_SIZE || frame->length == MWB_EXT_SIZE;
    case MWB_FEATURES: return frame->length == MWB_FEATURES_SIZE || frame->length == MWB_EXT_SIZE;
    case MWB_SAVED_RECIPE:
        if (frame->length < MWB_SAVED_RECIPE_HEADER) return 0;
        if (!(frame->payload[MWB_SAVED_RECIPE_FLAGS] & MWB_RECIPE_PRESENT))
            return frame->length == MWB_SAVED_RECIPE_HEADER;
        if (frame->length < MWB_RECIPE_HEADER + 1) return 0;
        count = frame->payload[MWB_RECIPE_COUNT + 1];
        return count <= MWB_CURVE_MAX_SEGMENTS &&
               frame->length == MWB_RECIPE_HEADER + 1 + count * MWB_RECIPE_SEGMENT_SIZE;
    case MWB_ACK: case MWB_NACK: return frame->length == MWB_REPLY_SIZE;
    case MWB_TELEMETRY_BATCH: case MWB_EVENT_ALARM:
        if (frame->length < MWB_BATCH_HEADER) return 0;
        count = frame->payload[MWB_BATCH_COUNT];
        return count > 0 && count <= (frame->message == MWB_EVENT_ALARM ? 1 : MWB_MAX_SAMPLES) &&
               frame->length == MWB_BATCH_HEADER + count * MWB_SAMPLE_SIZE;
    case MWB_CURVE_TELEMETRY:
        if (frame->length < MWB_BATCH_HEADER) return 0;
        count = frame->payload[MWB_BATCH_COUNT];
        return count > 0 && count <= MWB_CURVE_MAX_SAMPLES &&
               frame->length == MWB_BATCH_HEADER + count * MWB_CURVE_SAMPLE_SIZE;
    default: return 0;
    }
}

#endif
