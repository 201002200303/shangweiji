#include "mwb_board_protocol.h"

#include <stdio.h>
#include <stdlib.h>

typedef struct {
    size_t count;
    mwb_frame frame;
} result;

static void require(int ok, const char *message)
{
    if (!ok) {
        fprintf(stderr, "FAIL: %s\n", message);
        exit(1);
    }
}

static void on_frame(void *context, const mwb_frame *frame)
{
    result *received = (result *)context;
    ++received->count;
    received->frame = *frame;
}

static int hex_digit(char ch)
{
    if (ch >= '0' && ch <= '9') return ch - '0';
    if (ch >= 'A' && ch <= 'F') return ch - 'A' + 10;
    return -1;
}

static void check_fields(const mwb_frame *frame)
{
    const uint8_t *payload = frame->payload;
    const uint8_t *point;
    require(mwb_payload_length_valid(frame), "payload size");
    if (frame->message != MWB_GET_CAPS) require(mwb_get_u32(payload + MWB_BOOT_ID) == 0x12345678u, "boot ID");
    switch (frame->message) {
    case MWB_GET_CAPS:
        require(frame->seq == 0x1234, "GET_CAPS sequence");
        break;
    case MWB_CAPS:
        require(mwb_get_u32(payload + MWB_CAPS_RUN) == 9 && payload[MWB_CAPS_STAGE] == MWB_FAULT_LATCHED &&
                payload[MWB_CAPS_FAULT] == MWB_TORQUE_STALE && payload[MWB_CAPS_HAS_SEQ] == 1 &&
                mwb_get_u16(payload + MWB_CAPS_LAST_SEQ) == 65535, "CAPS fields");
        break;
    case MWB_HEARTBEAT:
        require(mwb_get_u32(payload + MWB_HEARTBEAT_RUN) == 9, "heartbeat run ID");
        break;
    case MWB_SET_CONFIG:
        require(mwb_get_u32(payload + MWB_CONFIG_RANGE) == 50000 && mwb_get_u32(payload + MWB_CONFIG_MAX_TORQUE) == 30000 &&
                mwb_get_u32(payload + MWB_CONFIG_TRIP) == 40000 && mwb_get_u16(payload + MWB_CONFIG_MAX_MOTOR_AGE) == 50 &&
                mwb_get_u16(payload + MWB_CONFIG_MAX_TORQUE_AGE) == 160 &&
                payload[MWB_CONFIG_HOLD_TRIGGER] == MWB_HOLD_BOTH_STABLE, "config fields");
        break;
    case MWB_STEP_PLAN:
        require(mwb_get_u32(payload + MWB_PLAN_ID) == 7 && mwb_get_i32(payload + MWB_PLAN_SPEED) == -30000 &&
                mwb_get_u32(payload + MWB_PLAN_CURRENT_LIMIT) == 2200 && mwb_get_u32(payload + MWB_PLAN_TORQUE) == 16500 &&
                mwb_get_u32(payload + MWB_PLAN_RAMP) == 60000 && mwb_get_u32(payload + MWB_PLAN_SPEED_TOLERANCE) == 1000 &&
                mwb_get_u32(payload + MWB_PLAN_TORQUE_TOLERANCE) == 500 && mwb_get_u32(payload + MWB_PLAN_STABLE_MS) == 50 &&
                mwb_get_u32(payload + MWB_PLAN_HOLD_MS) == 250 && mwb_get_u32(payload + MWB_PLAN_ACQUIRE_TIMEOUT) == 2000 &&
                mwb_get_u32(payload + MWB_PLAN_UNLOAD_TOLERANCE) == 125 && mwb_get_u32(payload + MWB_PLAN_UNLOAD_TIMEOUT) == 1000 &&
                mwb_get_u32(payload + MWB_PLAN_STOP_TIMEOUT) == 1000, "plan fields");
        break;
    case MWB_RUNTIME_CONTROL:
        require(frame->seq == 0 && payload[MWB_CONTROL_ACTION] == MWB_START &&
                mwb_get_u32(payload + MWB_CONTROL_REFERENCE) == 7, "START fields");
        break;
    case MWB_ACK: case MWB_NACK:
        require(payload[MWB_REPLY_REQUEST] == MWB_RUNTIME_CONTROL && mwb_get_u32(payload + MWB_REPLY_RUN) == 9 &&
                payload[MWB_REPLY_STATUS] == (frame->message == MWB_ACK ? MWB_OK : MWB_WRONG_BOOT), "reply fields");
        break;
    case MWB_TELEMETRY_BATCH: case MWB_EVENT_ALARM:
        point = payload + MWB_BATCH_HEADER;
        require(mwb_get_u32(payload + MWB_BATCH_RUN) == 9 &&
                payload[MWB_BATCH_COUNT] == (frame->message == MWB_EVENT_ALARM ? 1 : 2), "batch fields");
        require(mwb_get_u32(point + MWB_SAMPLE_TICK) == 0xfffffff0u && point[MWB_SAMPLE_STAGE] == MWB_FAULT_LATCHED &&
                point[MWB_SAMPLE_FAULT] == MWB_TORQUE_STALE && mwb_get_u16(point + MWB_SAMPLE_MOTOR_AGE) == 7 &&
                mwb_get_u16(point + MWB_SAMPLE_TORQUE_AGE) == 180 && mwb_get_u16(point + MWB_SAMPLE_DAC_AGE) == 1 &&
                mwb_get_u16(point + MWB_SAMPLE_POWER_AGE) == 2 && mwb_get_u16(point + MWB_SAMPLE_NTC_AGE) == 3 &&
                mwb_get_i32(point + MWB_SAMPLE_SPEED) == -30000 && mwb_get_i32(point + MWB_SAMPLE_TORQUE) == -16500 &&
                mwb_get_i32(point + MWB_SAMPLE_MOTOR_CURRENT) == 1500 && mwb_get_u16(point + MWB_SAMPLE_DAC_COMMAND) == 0 &&
                mwb_get_u16(point + MWB_SAMPLE_DAC_MEASURED) == 110 && mwb_get_u32(point + MWB_SAMPLE_BUS_MV) == 48000 &&
                mwb_get_i32(point + MWB_SAMPLE_BUS_MA) == -210 && mwb_get_i16(point + MWB_SAMPLE_MOTOR_CENTIC) == 4025 &&
                mwb_get_i16(point + MWB_SAMPLE_NTC_CENTIC) == -150, "batch sample fields");
        if (frame->message == MWB_TELEMETRY_BATCH)
            require(mwb_get_u32(point + MWB_SAMPLE_SIZE + MWB_SAMPLE_TICK) == 4, "tick wrap in batch");
        break;
    default: require(0, "unexpected message ID");
    }
}

int main(int argc, char **argv)
{
    FILE *file;
    char line[1024];
    uint8_t bytes[MWB_MAX_FRAME], encoded[MWB_MAX_FRAME], combined[2 * MWB_MAX_FRAME];
    uint8_t get_caps[MWB_FRAME_OVERHEAD];
    uint8_t signed_values[6];
    mwb_reader reader;
    result rx = {0};
    size_t valid_count = 0, bad_count = 0;

    require(argc == 2, "usage: test_vectors board/vectors.txt");
    file = fopen(argv[1], "r");
    require(file != NULL, "can open vectors.txt");
    mwb_reader_reset(&reader);
    while (fgets(line, sizeof(line), file)) {
        const char *p = strchr(line, ' ');
        size_t size = 0;
        size_t before = rx.count;
        require(p != NULL, "vector delimiter");
        for (++p; *p && *p != '\n' && *p != '\r'; p += 2) {
            int high = hex_digit(p[0]), low = hex_digit(p[1]);
            require(size < sizeof(bytes) && high >= 0 && low >= 0, "vector hex data");
            bytes[size++] = (uint8_t)(high * 16 + low);
        }
        require(size > 5, "vector size");
        mwb_reader_feed(&reader, bytes, 5, on_frame, &rx);
        require(rx.count == before, "no premature frame");
        mwb_reader_feed(&reader, bytes + 5, size - 5, on_frame, &rx);
        if (strncmp(line, "bad_", 4) == 0) {
            require(rx.count == before, "reject malformed frame");
            ++bad_count;
            continue;
        }
        require(rx.count == before + 1, "emit exactly one complete frame");
        require(mwb_encode(&rx.frame, encoded, sizeof(encoded)) == size, "encoded length");
        require(memcmp(bytes, encoded, size) == 0, "encoded bytes match vector");
        check_fields(&rx.frame);
        if (rx.frame.message == MWB_GET_CAPS) memcpy(get_caps, bytes, sizeof(get_caps));
        ++valid_count;
    }
    fclose(file);
    require(valid_count == 10 && bad_count == 3, "all fixtures exercised");
    memcpy(combined, get_caps, sizeof(get_caps));
    memcpy(combined + sizeof(get_caps), get_caps, sizeof(get_caps));
    mwb_reader_feed(&reader, combined, 2 * sizeof(get_caps), on_frame, &rx);
    require(rx.count == valid_count + 2, "joined frames and recovery after invalid length");
    require(mwb_seq_is_newer(0, 65535) && !mwb_seq_is_newer(32768, 0) && !mwb_seq_is_newer(0, 0), "sequence wrap");
    mwb_put_i32(signed_values, INT32_MIN);
    mwb_put_i16(signed_values + 4, INT16_MIN);
    require(mwb_get_i32(signed_values) == INT32_MIN && mwb_get_i16(signed_values + 4) == INT16_MIN, "signed limits");
    puts("PASS: C99 board protocol shared vectors, split/joined frames and frame recovery");
    return 0;
}
