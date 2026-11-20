#include "h723.h"

/* V1 source reference: 5f44a3f BSP/MyI2C and BSP/INA238. */
enum {
    INA_SDA = GPIO_PIN_12, INA_SCL = GPIO_PIN_13,
    INA_WRITE = 0x80, INA_READ = 0x81,
    INA_CONFIG_REG = 0x00, INA_ADC_REG = 0x01, INA_SHUNT_REG = 0x04, INA_BUS_REG = 0x05,
    INA_DIAG_REG = 0x0b, INA_MANUFACTURER_REG = 0x3e, INA_DEVICE_REG = 0x3f,
    INA_CONFIG = 0, INA_ADC_CONFIG = 0xbb6a, INA_MEMORY_OK = 1, INA_CONVERSION_READY = 2
};

enum ina_phase { RECOVER, MANUFACTURER, DEVICE, SET_CONFIG, SET_ADC, CHECK_CONFIG, CHECK_ADC, DIAG, BUS, SHUNT };
static enum ina_phase phase;
static uint32_t next_poll, cycles_per_us;
static uint16_t bus_raw;

static void release(unsigned pins) { GPIOD->BSRR = pins; }
static void low(unsigned pins) { GPIOD->BSRR = pins << 16; }
static int high(unsigned pins) { return (GPIOD->IDR & pins) == pins; }

static void delay_half_clock(void)
{
    const uint32_t start = DWT->CYCCNT;
    const uint32_t cycles = 5u * cycles_per_us;
    for (uint32_t guard = 0; guard < cycles && DWT->CYCCNT - start < cycles; ++guard) { }
}

static int scl_high(uint32_t deadline)
{
    const uint32_t start = DWT->CYCCNT;
    /* Each edge has its own stretch limit and shares a transaction budget. */
    release(INA_SCL);
    for (uint32_t guard = 0; !high(INA_SCL) && guard < 50u * cycles_per_us; ++guard)
    {
        const uint32_t now = DWT->CYCCNT;
        if ((int32_t)(now - deadline) >= 0 || now - start >= 50u * cycles_per_us) return 0;
    }
    return high(INA_SCL) && (int32_t)(DWT->CYCCNT - deadline) < 0;
}

static int start(uint32_t deadline)
{
    release(INA_SDA);
    delay_half_clock();
    if (!scl_high(deadline)) return 0;
    delay_half_clock();
    if (!high(INA_SDA)) return 0;
    low(INA_SDA);
    delay_half_clock();
    low(INA_SCL);
    return 1;
}

static int stop(uint32_t deadline)
{
    int stopped;
    low(INA_SCL | INA_SDA);
    delay_half_clock();
    stopped = scl_high(deadline);
    delay_half_clock();
    release(INA_SDA);
    delay_half_clock();
    return stopped && high(INA_SCL | INA_SDA);
}

static int transfer_bit(int release_sda, int *received, uint32_t deadline)
{
    if (release_sda) release(INA_SDA);
    else low(INA_SDA);
    delay_half_clock();
    if (!scl_high(deadline)) return 0;
    delay_half_clock();
    if (received) *received = high(INA_SDA);
    low(INA_SCL);
    return 1;
}

static int write_byte(unsigned data, uint32_t deadline)
{
    int nack;
    for (unsigned bit = 0x80; bit; bit >>= 1)
        if (!transfer_bit(data & bit, NULL, deadline)) return 0;
    return transfer_bit(1, &nack, deadline) && !nack;
}

static int read_byte(uint8_t *out, int last, uint32_t deadline)
{
    unsigned value = 0;
    for (unsigned bit = 0; bit < 8; ++bit)
    {
        int received;
        if (!transfer_bit(1, &received, deadline)) return 0;
        value = value << 1 | (unsigned)received;
    }
    *out = (uint8_t)value;
    return transfer_bit(last, NULL, deadline); /* ACK then final NACK. */
}

static int recover_bus(void)
{
    const uint32_t deadline = DWT->CYCCNT + 1300u * cycles_per_us;
    release(INA_SDA);
    for (unsigned i = 0; i < 9 && !high(INA_SDA); ++i)
    {
        low(INA_SCL);
        delay_half_clock();
        if (!scl_high(deadline)) break;
        delay_half_clock();
    }
    return stop(deadline);
}

static int transfer(uint8_t reg, uint16_t *value, int read)
{
    const uint32_t deadline = DWT->CYCCNT + 1300u * cycles_per_us;
    int ok = start(deadline) && write_byte(INA_WRITE, deadline) && write_byte(reg, deadline);
    if (ok && read)
    {
        uint8_t upper, lower;
        ok = start(deadline) && write_byte(INA_READ, deadline) &&
             read_byte(&upper, 0, deadline) && read_byte(&lower, 1, deadline);
        if (ok) *value = (uint16_t)((unsigned)upper << 8 | lower);
    }
    else if (ok) ok = write_byte(*value >> 8, deadline) && write_byte(*value & 0xffu, deadline);
    return stop(deadline) && ok;
}

void h723_v1_ina238_init(void)
{
    GPIO_InitTypeDef pin = {0};
    uint32_t before;
    pin.Pin = INA_SDA | INA_SCL;
    pin.Mode = GPIO_MODE_OUTPUT_OD;
    pin.Pull = GPIO_NOPULL;
    pin.Speed = GPIO_SPEED_FREQ_LOW;
    release(pin.Pin);
    HAL_GPIO_Init(GPIOD, &pin);

    CoreDebug->DEMCR |= CoreDebug_DEMCR_TRCENA_Msk;
    DWT->LAR = 0xc5acce55u;
    DWT->CTRL |= DWT_CTRL_CYCCNTENA_Msk;
    before = DWT->CYCCNT;
    __NOP(); __NOP(); __NOP();
    if (DWT->CYCCNT != before) cycles_per_us = SystemCoreClock / 1000000u;
}

/* Returns 1 for a new coherent sample, 0 while awaiting it, or -1 on a bus/device error. */
int h723_v1_ina238_poll(uint32_t now, uint32_t *mv, int32_t *ma)
{
    uint16_t value;
    int ok;
    if (!cycles_per_us) return -1;
    if ((int32_t)(now - next_poll) < 0) return 0;
    next_poll = now + MWB_CONTROL_PERIOD_MS;
    switch (phase)
    {
    case RECOVER: ok = recover_bus(); break;
    case MANUFACTURER: ok = transfer(INA_MANUFACTURER_REG, &value, 1) && value == 0x5449u; break;
    case DEVICE: ok = transfer(INA_DEVICE_REG, &value, 1) && (value & 0xfff0u) == 0x2380u; break;
    case SET_CONFIG: value = INA_CONFIG; ok = transfer(INA_CONFIG_REG, &value, 0); break;
    case SET_ADC: value = INA_ADC_CONFIG; ok = transfer(INA_ADC_REG, &value, 0); break;
    case CHECK_CONFIG: ok = transfer(INA_CONFIG_REG, &value, 1) && value == INA_CONFIG; break;
    case CHECK_ADC: ok = transfer(INA_ADC_REG, &value, 1) && value == INA_ADC_CONFIG; break;
    case DIAG:
        ok = transfer(INA_DIAG_REG, &value, 1) && (value & INA_MEMORY_OK);
        if (ok && !(value & INA_CONVERSION_READY)) return 0;
        break;
    case BUS: ok = transfer(INA_BUS_REG, &bus_raw, 1); break;
    case SHUNT:
        ok = transfer(INA_SHUNT_REG, &value, 1) && ina238_bus_sample(bus_raw, value, mv, ma);
        if (ok) { phase = DIAG; return 1; }
        break;
    default: ok = 0; break;
    }
    if (!ok)
    {
        phase = RECOVER;
        next_poll = now + 100;
        return -1;
    }
    phase = (enum ina_phase)(phase + 1);
    return 0;
}
