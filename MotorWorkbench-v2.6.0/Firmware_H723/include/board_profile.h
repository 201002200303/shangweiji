#ifndef BOARD_PROFILE_H
#define BOARD_PROFILE_H
#include "bench.h"
#include "devices.h"

#define BOARD_PROFILE_SIZE 64u
#define BOARD_PROFILE_UID_BYTES 12u
#define BOARD_PROFILE_FLASH_SLOT_BYTES 128u
#define BOARD_PROFILE_FLASH_SLOTS 256u
typedef struct {
    bench_limits limits;
    dyn200 sensor;
    uint16_t motor_id;
    uint8_t motor_type, stop_bits;
    uint32_t speed_range_mrad_s, phase_range_ma, bus_min_mv, bus_max_mv, bus_max_ma;
} board_profile;

int board_profile_read(board_profile *profile, const uint8_t raw[BOARD_PROFILE_SIZE], uint8_t board_type);

typedef enum {
    BOARD_PROFILE_FLASH_BLANK,
    BOARD_PROFILE_FLASH_UNUSABLE,
    BOARD_PROFILE_FLASH_ARMED
} board_profile_flash_state;

/* The reader must return zero when any part of the slot cannot be read. */
board_profile_flash_state board_profile_flash_load(board_profile *profile, const uint8_t uid[BOARD_PROFILE_UID_BYTES],
    int (*read_slot)(void *context, unsigned slot_index, uint8_t out[BOARD_PROFILE_FLASH_SLOT_BYTES]), void *context);
#endif
