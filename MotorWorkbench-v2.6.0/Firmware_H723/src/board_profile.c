#include "board_profile.h"
#include "flash_crc32.h"

int board_profile_read(board_profile *profile, const uint8_t raw[BOARD_PROFILE_SIZE], uint8_t board_type)
{
    board_profile p = {0};
    if (board_type != MWB_BOARD_V1 && board_type != MWB_BOARD_V2) return 0;
    if (memcmp(raw, "MW23", 4) || raw[4] != 1 || raw[5] != 1 ||
        raw[11] != (board_type == MWB_BOARD_V1 ? MWB_BOARD_V1 : 0) ||
        mwb_crc16(raw, 62) != mwb_get_u16(raw + 62)) return 0;

    p.limits.armed = 1;
    p.sensor.mode = DYN200_MODBUS;
    p.sensor.address = raw[6];
    p.sensor.decimals = raw[7];
    p.sensor.sign = raw[8] == 1 ? 1 : raw[8] == 255 ? -1 : 0;
    p.stop_bits = raw[9];
    p.motor_type = raw[10];
    p.motor_id = mwb_get_u16(raw + 12);
    p.limits.dac_range_mv = mwb_get_u16(raw + 14);
    p.limits.dac_limit_mv = mwb_get_u16(raw + 16);
    p.limits.dac_slew_mv_s = mwb_get_u16(raw + 18);
    p.limits.max_motor_cc = mwb_get_i16(raw + 20);
    p.limits.max_ntc_cc = mwb_get_i16(raw + 22);
    p.limits.sensor_range_mnm = mwb_get_u32(raw + 24);
    p.limits.safe_torque_mnm = mwb_get_u32(raw + 28);
    p.limits.trip_mnm = mwb_get_u32(raw + 32);
    p.limits.max_speed_mrpm = mwb_get_u32(raw + 36);
    p.limits.max_motor_ma = mwb_get_u32(raw + 40);
    p.sensor.zero_mnm = mwb_get_i32(raw + 44);
    p.speed_range_mrad_s = mwb_get_u16(raw + 48);
    p.phase_range_ma = mwb_get_u16(raw + 50);
    p.limits.kp = mwb_get_u16(raw + 52) / 10.0f;
    p.limits.ki = mwb_get_u16(raw + 54) / 10.0f;
    p.limits.kd = mwb_get_u16(raw + 56) / 10.0f;
    p.bus_min_mv = (uint32_t)raw[58] * 1000;
    p.bus_max_mv = (uint32_t)raw[59] * 1000;
    p.bus_max_ma = mwb_get_u16(raw + 60);

    if (!bench_limits_valid(&p.limits) || p.motor_id == 0 || p.motor_id >= 0x7ff ||
        (p.motor_type != 1 && p.motor_type != 3) || !p.phase_range_ma || !p.speed_range_mrad_s ||
        p.sensor.address == 0 || p.sensor.address > 247 || p.sensor.decimals > 6 || p.sensor.sign == 0 ||
        (p.stop_bits != 1 && p.stop_bits != 2) ||
        p.bus_min_mv < 1000 || p.bus_max_mv > 85000 || p.bus_max_mv <= p.bus_min_mv || !p.bus_max_ma)
        return 0;
    *profile = p;
    return 1;
}

static int erased(const uint8_t *bytes, unsigned size)
{
    for (unsigned i = 0; i < size; ++i)
        if (bytes[i] != 0xff) return 0;
    return 1;
}

board_profile_flash_state board_profile_flash_load(board_profile *profile, const uint8_t uid[BOARD_PROFILE_UID_BYTES],
    int (*read_slot)(void *context, unsigned slot_index, uint8_t out[BOARD_PROFILE_FLASH_SLOT_BYTES]), void *context)
{
    enum { UID_AT = 8, PROFILE_AT = 32, COMMIT_AT = 96, COMMIT_CRC_AT = 104, COMMIT_PADDING_AT = 108 };
    uint8_t slot[BOARD_PROFILE_FLASH_SLOT_BYTES];

    profile->limits.armed = 0;
    for (unsigned ordinal = BOARD_PROFILE_FLASH_SLOTS; ordinal != 0; --ordinal)
    {
        if (!read_slot(context, ordinal - 1, slot)) return BOARD_PROFILE_FLASH_UNUSABLE;
        if (erased(slot, sizeof slot)) continue;

        /* A newer torn, unreadable, revoked or foreign slot must not restore old authority. */
        if (memcmp(slot, "MWP1", 4) || mwb_get_u32(slot + 4) != ordinal ||
            memcmp(slot + UID_AT, uid, BOARD_PROFILE_UID_BYTES) ||
            !erased(slot + UID_AT + BOARD_PROFILE_UID_BYTES, PROFILE_AT - UID_AT - BOARD_PROFILE_UID_BYTES) ||
            memcmp(slot + COMMIT_AT, "MWPC", 4) || mwb_get_u32(slot + COMMIT_AT + 4) != ordinal ||
            mwb_get_u32(slot + COMMIT_CRC_AT) != ~flash_crc32_update(UINT32_MAX, slot, COMMIT_AT) ||
            !erased(slot + COMMIT_PADDING_AT, sizeof slot - COMMIT_PADDING_AT) ||
            !board_profile_read(profile, slot + PROFILE_AT, MWB_BOARD_V1)) return BOARD_PROFILE_FLASH_UNUSABLE;
        return BOARD_PROFILE_FLASH_ARMED;
    }
    return BOARD_PROFILE_FLASH_BLANK;
}
