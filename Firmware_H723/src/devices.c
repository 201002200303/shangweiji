#include "devices.h"
#include "mwb_board_protocol.h"
#include <math.h>

static uint32_t be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

static int32_t signed32(uint32_t value)
{
    return value <= INT32_MAX ? (int32_t)value : -1 - (int32_t)(UINT32_MAX - value);
}

size_t encos_command(uint8_t out[8], int32_t milli_rpm, uint32_t limit_ma, uint8_t type)
{
    float rpm;
    uint32_t bits;
    uint16_t current;
    if (!milli_rpm || !limit_ma)
    {
        out[0] = 0x61; /* ENCOS zero current, Type 1 acknowledgment */
        out[1] = out[2] = 0;
        return 3;
    }
    rpm = (float)(milli_rpm / 1000.0);
    memcpy(&bits, &rpm, sizeof(bits));
    current = (uint16_t)(limit_ma / 100);
    out[0] = type == 3 ? 0x43 : 0x41;
    out[1] = (uint8_t)(bits >> 24);
    out[2] = (uint8_t)(bits >> 16);
    out[3] = (uint8_t)(bits >> 8);
    out[4] = (uint8_t)bits;
    out[5] = (uint8_t)(current >> 8);
    out[6] = (uint8_t)current;
    return 7;
}

size_t encos_position_command(uint8_t out[8], int32_t angle_mdeg, uint32_t speed_mrpm, uint32_t limit_ma)
{
    uint32_t angle_bits;
    float degrees;
    uint64_t packed;
    if (speed_mrpm < 100u || speed_mrpm > ENCOS_POSITION_SPEED_MAX_MRPM ||
        limit_ma < 100u || limit_ma > ENCOS_POSITION_CURRENT_MAX_MA) return 0;
    degrees = (float)(angle_mdeg / 1000.0);
    memcpy(&angle_bits, &degrees, sizeof angle_bits);
    /* Absolute output-shaft angle and unsigned speed/current ceilings, with Type 1 feedback. */
    packed = (UINT64_C(1) << 61) | ((uint64_t)angle_bits << 29) |
             ((uint64_t)(speed_mrpm / 100u) << 14) | ((uint64_t)(limit_ma / 100u) << 2) | UINT64_C(1);
    for (unsigned i = 0; i < 8u; ++i)
    {
        out[7u - i] = (uint8_t)packed;
        packed >>= 8;
    }
    return 8;
}

int encos_read_range(encos_ranges *r, uint8_t code, const uint8_t *p, size_t n)
{
    unsigned index;
    int32_t low, high;
    if (code < 0x17 || code > 0x1c || n != 6 || p[0] >> 5 != 5 || p[1] != code) return 0;
    index = code - 0x17;
    low = ((int32_t)p[2] << 8) | p[3];
    high = ((int32_t)p[4] << 8) | p[5];
    if (index >= 2) {
        if (low >= 32768) low -= 65536;
        if (high >= 32768) high -= 65536;
    }
    r->valid_mask &= (uint8_t)~(1u << index);
    if ((p[0] & 31u) || low >= high) return -1;
    r->low[index] = low;
    r->high[index] = high;
    r->valid_mask |= (uint8_t)(1u << index);
    return 1;
}

size_t encos_mixed_command(uint8_t out[8], const encos_ranges *r, int32_t angle_mdeg,
                           int32_t speed_mrpm, uint32_t kp, uint32_t kd, int32_t torque)
{
    const double pi = 3.141592653589793;
    const double values[] = {kp / 1000.0, kd / 1000.0, angle_mdeg * (pi / 1800.0),
                             speed_mrpm * (pi / 300.0), torque / 100.0};
    const unsigned counts[] = {4095, 511, 65535, 4095, 4095};
    uint64_t fields[5], bits;
    if (r->valid_mask != 63) return 0;
    for (unsigned i = 0; i < 5; ++i) {
        if (values[i] < r->low[i] || values[i] > r->high[i]) return 0;
        fields[i] = (uint64_t)((values[i] - r->low[i]) / (r->high[i] - r->low[i]) * counts[i]);
    }
    bits = fields[0] << 49 | fields[1] << 40 | fields[2] << 24 | fields[3] << 12 | fields[4];
    for (unsigned i = 8; i > 0; --i) { out[i-1] = (uint8_t)bits; bits >>= 8; }
    return 8;
}

int encos_mixed_feedback(const uint8_t *p, size_t n, const encos_ranges *r, encos_feedback *out)
{
    unsigned position, speed, current;
    if (n != 8 || p[0] >> 5 != 1 || r->valid_mask != 63) return 0;
    if (p[0] & 31u) return -1;
    position = ((unsigned)p[1] << 8) | p[2];
    speed = ((unsigned)p[3] << 4) | (p[4] >> 4);
    current = ((unsigned)(p[4] & 15u) << 8) | p[5];
    out->milli_rpm = (int32_t)lround((r->low[3] + (r->high[3]-r->low[3]) * (speed/4095.0)) * (300.0/3.141592653589793));
    out->milli_amp = (int32_t)lround((r->low[5] + (r->high[5]-r->low[5]) * (current/4095.0)) * 100);
    out->mixed_angle_mdeg = (int32_t)lround((r->low[2] + (r->high[2]-r->low[2]) * (position/65535.0)) * (1800.0/3.141592653589793));
    out->motor_cc = (int16_t)(((int)p[6]-50)*50);
    out->drive_cc = (int16_t)(((int)p[7]-50)*50);
    return 1;
}

size_t encos_effort_command(uint8_t out[8], int torque_mode, int32_t millivalue)
{
    int32_t raw = millivalue / 10;
    if (millivalue % 10 >= 5) ++raw;
    if (millivalue % 10 <= -5) --raw;
    if (raw < INT16_MIN || raw > INT16_MAX) return 0;
    out[0] = torque_mode ? 0x65 : 0x61;
    out[1] = (uint8_t)((uint16_t)raw >> 8);
    out[2] = (uint8_t)raw;
    return 3;
}

size_t encos_angle_request(uint8_t out[8])
{
    out[0] = 0xe0;
    out[1] = 0x01;
    return 2;
}

int encos_angle_decode(const uint8_t *data, size_t n, int32_t *angle_mdeg)
{
    uint32_t bits;
    float degrees;
    double milli_degrees;
    if (n != 6u || data[0] >> 5 != 5u || data[1] != 0x01u) return 0;
    if (data[0] & 31u) return -1;
    bits = be32(data + 2);
    memcpy(&degrees, &bits, sizeof degrees);
    milli_degrees = degrees * 1000.0;
    if (!isfinite(milli_degrees) || milli_degrees < INT32_MIN || milli_degrees > INT32_MAX) return -1;
    *angle_mdeg = (int32_t)lround(milli_degrees);
    return 1;
}

size_t encos_phase_range_request(uint8_t out[8])
{
    out[0] = 0xe0;
    out[1] = 0x1c;
    return 2;
}

static int32_t encos_range_to_ma(const uint8_t *data)
{
    int32_t value = ((int32_t)data[0] << 8) | data[1];
    if (value >= 0x8000) value -= 0x10000;
    return value * 100;
}

int encos_phase_range_decode(const uint8_t *data, size_t n, int32_t *minimum_ma, int32_t *maximum_ma)
{
    int32_t minimum, maximum;
    if (n != 6u || data[0] >> 5 != 5u || data[1] != 0x1cu) return 0;
    if (data[0] & 31u) return -1;
    minimum = encos_range_to_ma(data + 2);
    maximum = encos_range_to_ma(data + 4);
    if (minimum >= maximum) return -1;
    *minimum_ma = minimum;
    *maximum_ma = maximum;
    return 1;
}

int encos_feedback_decode(const uint8_t *p, size_t n, uint8_t type, uint32_t speed_range, uint32_t phase_range,
                          encos_feedback *out)
{
    if (n != 8 || (p[0] >> 5) != type || (type != 1 && type != 3)) return 0;
    if (p[0] & 31) return -1;
    if (type == 3)
    {
        uint32_t bits = be32(p + 1);
        uint8_t current[] = {p[6], p[5]};
        float rpm;
        double rpm_milli;
        memcpy(&rpm, &bits, sizeof(rpm));
        rpm_milli = rpm * 1000.0;
        if (!isfinite(rpm_milli) || rpm_milli < INT32_MIN || rpm_milli > INT32_MAX) return -1;
        out->milli_rpm = (int32_t)lround(rpm_milli);
        out->milli_amp = mwb_get_i16(current) * 10;
        out->motor_cc = out->drive_cc = (int16_t)(((int)p[7] - 50) * 50);
    }
    else
    {
        unsigned speed = ((unsigned)p[3] << 4) | (p[4] >> 4);
        unsigned current = ((unsigned)(p[4] & 15) << 8) | p[5];
        out->milli_rpm = (int32_t)lround((speed * (2.0 / 4095.0) - 1.0) * speed_range * (60.0 / (2.0 * 3.141592653589793)));
        out->milli_amp = (int32_t)lround((current * (2.0 / 4095.0) - 1.0) * phase_range);
        out->motor_cc = (int16_t)(((int)p[6] - 50) * 50);
        out->drive_cc = (int16_t)(((int)p[7] - 50) * 50);
    }
    return 1;
}

void dyn200_request(const dyn200 *device, uint8_t out[8])
{
    const uint8_t torque_read[] = {3, 0, 0, 0, 2};
    out[0] = device->address;
    memcpy(out + 1, torque_read, sizeof(torque_read));
    mwb_put_u16(out + 6, mwb_crc16(out, 6));
}

int dyn200_sample(const dyn200 *device, const uint8_t *in, size_t length, int32_t *torque)
{
    static const int32_t divisor[] = {1, 10, 100, 1000, 10000, 100000, 1000000};
    int64_t corrected;
    if (device->mode != DYN200_MODBUS)
    {
        size_t expected = device->mode == DYN200_HEX6 ? 6u : 8u;
        return device->active_decoder && length == expected &&
               device->active_decoder(in, length, device->context, torque);
    }
    if (length != 9 || in[0] != device->address || in[1] != 3 || in[2] != 4 ||
        mwb_get_u16(in + 7) != mwb_crc16(in, 7) || device->decimals >= sizeof(divisor) / sizeof(divisor[0]) ||
        (device->sign != 1 && device->sign != -1)) return 0;
    corrected = ((int64_t)signed32(be32(in + 3)) * 1000 / divisor[device->decimals] - device->zero_mnm) * device->sign;
    if (corrected < INT32_MIN || corrected > INT32_MAX) return 0;
    *torque = (int32_t)corrected;
    return 1;
}

uint16_t mcp3204_dc_out_mv(const uint8_t data[3])
{
    unsigned raw = ((unsigned)(data[1] & 15u) << 8) | data[2];
    /* 4.096 V reference, 12-bit ADC and 15k / 10k divider. */
    return (uint16_t)((raw * 5u + 1u) / 2u);
}

int ntc_temperature_cc(uint16_t raw, int16_t *out)
{
    float ratio, kelvin;
    /* 10k pullup, 10k thermistor (B=3950), ratiometric ADC. Rails indicate faults. */
    if (raw < 40 || raw > 4055) return 0;
    ratio = raw / (4095.0f - raw);
    kelvin = 1.0f / (1.0f / 298.15f + logf(ratio) / 3950.0f);
    *out = (int16_t)lroundf((kelvin - 273.15f) * 100);
    return 1;
}

int ina238_bus_sample(uint16_t bus_raw, uint16_t shunt_raw, uint32_t *mv, int32_t *ma)
{
    int32_t microvolts;
    if (bus_raw & 0x8000u) return 0;
    /* V1 5 uV/LSB shunt range and 22 mOhm R106. Keep reverse current signed. */
    microvolts = (shunt_raw & 0x8000u ? (int32_t)shunt_raw - 65536 : shunt_raw) * 5;
    *ma = (microvolts + (microvolts < 0 ? -11 : 11)) / 22;
    *mv = ((uint32_t)bus_raw * 25u + 4u) / 8u;
    return 1;
}
