#ifndef DEVICES_H
#define DEVICES_H
#include <stddef.h>
#include <stdint.h>

typedef struct {
    /* Bounded Type 1 shaft angle. Use E0 01 for cumulative position. */
    int32_t milli_rpm, milli_amp, mixed_angle_mdeg;
    int16_t motor_cc, drive_cc;
} encos_feedback;

/* Native range endpoints returned by E0 17..1C, with vendor scales (1,1,100,100,10,10). */
typedef struct {
    int32_t low[6], high[6];
    uint8_t valid_mask;
} encos_ranges;

int encos_read_range(encos_ranges *ranges, uint8_t code, const uint8_t *reply, size_t n);
size_t encos_mixed_command(uint8_t out[8], const encos_ranges *ranges, int32_t angle_mdeg,
                           int32_t speed_mrpm, uint32_t kp_x1000, uint32_t kd_x1000, int32_t torque_mnm);
int encos_mixed_feedback(const uint8_t *data, size_t n, const encos_ranges *ranges, encos_feedback *out);
size_t encos_effort_command(uint8_t out[8], int torque_mode, int32_t millivalue);

enum {
    ENCOS_SPEED_CURRENT_MAX_MA = 6553500,
    ENCOS_POSITION_SPEED_MAX_MRPM = 3276700,
    ENCOS_POSITION_CURRENT_MAX_MA = 409500
};

size_t encos_command(uint8_t out[8], int32_t milli_rpm, uint32_t limit_ma, uint8_t response_type);
size_t encos_position_command(uint8_t out[8], int32_t angle_mdeg, uint32_t speed_mrpm, uint32_t limit_ma);
size_t encos_angle_request(uint8_t out[8]);
/* Return 1 for a valid angle, 0 for an unrelated frame, -1 for a drive fault or invalid angle. */
int encos_angle_decode(const uint8_t *data, size_t n, int32_t *angle_mdeg);
size_t encos_phase_range_request(uint8_t out[8]);
/* Return 1 for a valid range, 0 for an unrelated frame, -1 for a drive fault or invalid range. */
int encos_phase_range_decode(const uint8_t *data, size_t n, int32_t *minimum_ma, int32_t *maximum_ma);
int encos_feedback_decode(const uint8_t *data, size_t n, uint8_t type, uint32_t speed_rad_s_milli,
                          uint32_t phase_range_ma, const encos_ranges *ranges, encos_feedback *out);

enum dyn200_mode { DYN200_MODBUS, DYN200_HEX6, DYN200_HEX8 };
typedef int (*dyn200_decode)(const uint8_t *frame, size_t length, void *context, int32_t *torque_mnm);
typedef struct {
    enum dyn200_mode mode;
    uint8_t address, decimals;
    int32_t zero_mnm;
    int8_t sign;
    dyn200_decode active_decoder;
    void *context;
} dyn200;

void dyn200_request(const dyn200 *device, uint8_t out[8]);
/* raw_mnm is optional and returns the reading before zero/sign correction. */
int dyn200_sample(const dyn200 *device, const uint8_t *in, size_t length, int32_t *torque_mnm, int32_t *raw_mnm);
uint16_t mcp3204_dc_out_mv(const uint8_t data[3]);
int ntc_temperature_cc(uint16_t raw, int16_t *out);
int ina238_bus_sample(uint16_t bus_raw, uint16_t shunt_raw, uint32_t *mv, int32_t *ma);

#endif
