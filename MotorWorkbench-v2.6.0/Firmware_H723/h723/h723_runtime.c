#include "h723.h"
#include "motor_mailbox.h"
#include <limits.h>

enum { TX_SLOTS = 8, RX_CAPACITY = 512 };
typedef struct { uint8_t bytes[MWB_MAX_FRAME]; uint16_t size; } packet;
typedef struct { uint8_t byte; uint32_t tick; } rx_byte;

static bench controller;
static bench_inputs inputs;
static rx_byte rx[RX_CAPACITY];
static volatile unsigned rx_head, rx_tail;
static volatile uint8_t rx_overrun, pc_sent;
#ifdef MWB_H723_USB_CDC
static volatile uint8_t pc_reset_pending;
static volatile unsigned pc_reset_head;
#endif
static packet priority_tx[TX_SLOTS], latest_tx, sending;
static unsigned tx_head, tx_tail;
static uint32_t last_rx_tick;
static uint8_t sending_active;
static uint8_t torque_out[8], torque_in[9], spi_out[3] = {6, 0, 0}, spi_in[3];
static uint8_t expected_type = 1;
static uint8_t motor_pending, stop_pending;
static int32_t motor_target;
static uint32_t motor_limit;
enum {
    MOTOR_QUERY_ANGLE = 0x01, MOTOR_QUERY_SPEED_RANGE = 0x1a, MOTOR_QUERY_PHASE_RANGE = 0x1c,
    MOTOR_QUERY_REPLY_TIMEOUT_MS = 15, MOTOR_RANGE_FEEDBACK_MAX_AGE_MS = 100
};
static uint8_t motor_query_pending, next_range_index;
static uint32_t next_range_query, motor_query_requested_at;
#ifdef MWB_H723_V1
enum { ANGLE_QUERY_PERIOD_MS = 20, MOTOR_RANGE_QUERY_PERIOD_MS = 40 };
static const uint8_t range_queries[] = {MOTOR_QUERY_PHASE_RANGE, MOTOR_QUERY_SPEED_RANGE, 0x17, 0x18, 0x19, 0x1b};
static uint8_t motor_position_mode;
static uint8_t stream_can[8], stream_dlc, stream_reply, stream_mode, expected_mixed;
static uint16_t queued_stream_seq;
static int32_t motor_position_target;
static uint32_t motor_position_speed, next_angle_query;
#else
enum { MOTOR_RANGE_QUERY_PERIOD_MS = 250 };
static const uint8_t range_queries[] = {MOTOR_QUERY_PHASE_RANGE, MOTOR_QUERY_SPEED_RANGE};
#endif
static uint16_t last_dac_cmd, spi_cmd;
static uint32_t dac_changed, spi_cmd_at, next_torque, next_spi, next_ntc;
static uint32_t torque_requested_at;
static volatile uint8_t torque_rx_done, torque_bad, spi_done;
static volatile unsigned ntc_count;
static volatile uint8_t ntc_done;
static uint16_t ntc_raw[7];
static uint8_t torque_busy;
static uint8_t transceiver_on;
#ifndef MWB_H723_V1
static uint8_t ina[2], i2c_reg = 4, have_shunt;
static volatile uint8_t i2c_done;
static uint32_t next_ina, shunt_at;
static uint16_t latest_shunt_raw;
#endif

static void valid(enum bench_source source, uint32_t now)
{
    inputs.valid |= (uint8_t)(1u << source);
    inputs.at[source] = now;
}
static void invalidate(enum bench_source source) { inputs.valid &= (uint8_t)~(1u << source); }

static void transmit(void *unused, const mwb_frame *frame, int priority)
{
    packet *out = &latest_tx;
    (void)unused;
    if (priority)
    {
        unsigned next = (tx_head + 1) % TX_SLOTS;
        if (next == tx_tail) return; /* Host retries commands; fault is repeated in telemetry. */
        out = &priority_tx[tx_head];
        tx_head = next;
    }
    out->size = (uint16_t)mwb_encode(frame, out->bytes, sizeof out->bytes);
}

static void pump_tx(void)
{
    packet *next;
    int submitted;
#ifdef MWB_H723_USB_CDC
    if (pc_reset_pending) return;
#endif
    if (pc_sent) { pc_sent = 0; sending_active = 0; }
    if (sending_active) return;
    next = tx_tail != tx_head ? &priority_tx[tx_tail] : &latest_tx;
    if (!next->size) return;
    sending = *next;
#ifdef MWB_H723_USB_CDC
    submitted = h723_usb_submit(sending.bytes, sending.size);
#else
    submitted = HAL_UART_Transmit_IT(&usb_uart, sending.bytes, sending.size) == HAL_OK;
#endif
    if (submitted)
    {
        sending_active = 1;
        next->size = 0;
        if (next != &latest_tx) tx_tail = (tx_tail + 1) % TX_SLOTS;
    }
}

static void receive_pc_bytes(const uint8_t *data, unsigned size)
{
    const uint32_t tick = control_tick;
    unsigned head = rx_head;
    for (unsigned i = 0; i < size; ++i)
    {
        unsigned next = (head + 1u) % RX_CAPACITY;
        if (next == rx_tail) { rx_overrun = 1; break; }
        rx[head].byte = data[i];
        rx[head].tick = tick;
        head = next;
    }
    __DMB();
    rx_head = head;
}

#ifdef MWB_H723_USB_CDC
void h723_pc_receive(const uint8_t *data, unsigned size) { receive_pc_bytes(data, size); }
void h723_pc_tx_complete(void) { pc_sent = 1; }

void h723_pc_usb_reset(int transfer_released)
{
    pc_reset_head = rx_head;
    pc_reset_pending = 1;
    if (transfer_released) pc_sent = 1;
}

static void service_pc_reset(uint32_t now)
{
    if (!pc_reset_pending) return;
    HAL_NVIC_DisableIRQ(OTG_HS_IRQn);
    /* Bytes received after the last reset belong to the new USB session. */
    rx_tail = pc_reset_head;
    rx_overrun = 0;
    pc_reset_pending = 0;
    HAL_NVIC_EnableIRQ(OTG_HS_IRQn);
    mwb_reader_reset(&controller.reader);
    tx_tail = tx_head;
    latest_tx.size = 0;
    bench_link_lost(&controller, now);
}
#endif

static void pump_rx(uint32_t now)
{
#ifdef MWB_H723_USB_CDC
    service_pc_reset(now);
#endif
    if (rx_overrun)
    {
        /* Interrupt only produces the ring, main loop owns tail and parser. */
        rx_overrun = 0;
        rx_tail = rx_head;
        mwb_reader_reset(&controller.reader);
    }
    /* One USB FS packet includes a complete 46-byte stream frame or Idle/ESTOP. */
    for (unsigned i = 0; i < 64 && rx_tail != rx_head; ++i)
    {
#ifdef MWB_H723_USB_CDC
        if (pc_reset_pending) break;
#endif
        rx_byte item = rx[rx_tail];
        rx_tail = (rx_tail + 1u) % RX_CAPACITY;
        if (item.tick - last_rx_tick >= MWB_FRAME_GAP_MS) mwb_reader_reset(&controller.reader);
        last_rx_tick = item.tick;
        /* The byte IRQ may see a tick newer than this main-loop snapshot. */
        if ((int32_t)(now - item.tick) < MWB_FRAME_GAP_MS) bench_feed(&controller, now, &item.byte, 1);
        else mwb_reader_reset(&controller.reader);
    }
#ifdef MWB_H723_USB_CDC
    if (!pc_reset_pending) h723_usb_service_rx((rx_tail + RX_CAPACITY - rx_head - 1u) % RX_CAPACITY);
#endif
}

static int can_pending(void) { return HAL_FDCAN_IsTxBufferMessagePending(&motor_can, FDCAN_TX_BUFFER0); }
static void cancel_motor_can(void) { (void)HAL_FDCAN_AbortTxRequest(&motor_can, FDCAN_TX_BUFFER0); }

static int send_motor_can(const uint8_t data[8], uint8_t length)
{
    FDCAN_TxHeaderTypeDef header = {0};
    header.Identifier = profile.motor_id;
    header.IdType = FDCAN_STANDARD_ID;
    header.TxFrameType = FDCAN_DATA_FRAME;
    switch (length) {
    case 2: header.DataLength = FDCAN_DLC_BYTES_2; break;
    case 3: header.DataLength = FDCAN_DLC_BYTES_3; break;
    case 7: header.DataLength = FDCAN_DLC_BYTES_7; break;
    case 8: header.DataLength = FDCAN_DLC_BYTES_8; break;
    default: return 0;
    }
    header.ErrorStateIndicator = FDCAN_ESI_ACTIVE;
    header.BitRateSwitch = FDCAN_BRS_OFF;
    header.FDFormat = FDCAN_CLASSIC_CAN;
    header.TxEventFifoControl = FDCAN_NO_TX_EVENTS;
    return HAL_FDCAN_AddMessageToTxBuffer(&motor_can, &header, data, FDCAN_TX_BUFFER0) == HAL_OK &&
           HAL_FDCAN_EnableTxBufferRequest(&motor_can, FDCAN_TX_BUFFER0) == HAL_OK;
}

static motor_mailbox mailbox = {.pending=can_pending, .cancel=cancel_motor_can, .send=send_motor_can};

static void pump_motor(void)
{
    uint8_t data[8] = {0};
    uint8_t type = 1;
    uint8_t length;
    int moving = motor_target != 0 && motor_limit != 0;
    if (!motor_pending && !stop_pending) return;
#ifdef MWB_H723_V1
    moving |= motor_position_mode || stream_dlc;
#endif
    if (stop_pending)
    {
        length = (uint8_t)encos_command(data, 0, 0, 1);
        if (!motor_mailbox_offer(&mailbox, MOTOR_TX_STOP, data, length)) return;
        stop_pending = 0;
        if (!moving) motor_pending = 0;
        expected_type = 1;
#ifdef MWB_H723_V1
        expected_mixed = 0;
#endif
        return;
    }
#ifdef MWB_H723_V1
    if (stream_dlc)
    {
        if (queued_stream_seq != controller.stream_seq) return; /* next control tick consumes the latest point */
        memcpy(data, stream_can, stream_dlc);
        length = stream_dlc;
        type = stream_reply;
    }
    else if (motor_position_mode)
    {
        if (!encos_position_command(data, motor_position_target, motor_position_speed, motor_limit)) return;
        length = 8;
    }
    else
#endif
    {
        type = moving ? profile.motor_type : 1;
        length = (uint8_t)encos_command(data, motor_target, motor_limit, type);
    }
    if (length && motor_mailbox_offer(&mailbox, moving ? MOTOR_TX_COMMAND : MOTOR_TX_STOP, data, length))
    {
        expected_type = type;
        motor_pending = 0;
#ifdef MWB_H723_V1
        expected_mixed = stream_dlc && stream_mode == MWB_STREAM_MIT;
#endif
    }
}

static void set_out1(uint16_t millivolts)
{
    TIM23->CCR4 = (uint32_t)millivolts * PWM_COUNTS / profile.limits.dac_range_mv;
    if (millivolts != last_dac_cmd) { last_dac_cmd = millivolts; dac_changed = control_tick; }
}

static void output(void *unused, uint16_t millivolts, int32_t mrpm, uint32_t ma)
{
    (void)unused;
    set_out1(millivolts);
#ifdef MWB_H723_V1
    motor_position_mode = 0;
    stream_dlc = 0;
#endif
    motor_target = mrpm;
    motor_limit = ma;
    motor_pending = 1;
    if (!mrpm || !ma) { stop_pending = 1; pump_motor(); }
}

#ifdef MWB_H723_V1
static void position_output(void *unused, uint16_t millivolts, int32_t angle_mdeg, uint32_t speed_mrpm, uint32_t ma)
{
    (void)unused;
    if (speed_mrpm < 100u || speed_mrpm > ENCOS_POSITION_SPEED_MAX_MRPM ||
        ma < 100u || ma > ENCOS_POSITION_CURRENT_MAX_MA)
    {
        inputs.drive_fault = 1;
        invalidate(BENCH_MOTOR);
        output(NULL, 0, 0, 0);
        return;
    }
    set_out1(millivolts);
    stream_dlc = 0;
    motor_position_mode = 1;
    motor_target = 0;
    motor_position_target = angle_mdeg;
    motor_position_speed = speed_mrpm;
    motor_limit = ma;
    motor_pending = 1;
}

static void stream_output(void *unused, uint16_t mv, const uint8_t can[8], uint8_t length, uint8_t type, uint8_t mode)
{
    (void)unused;
    set_out1(mv);
    motor_position_mode = 0;
    motor_target = motor_limit = 0;
    memcpy(stream_can, can, length);
    stream_dlc = length;
    stream_reply = type;
    stream_mode = mode;
    queued_stream_seq = controller.stream_seq;
    motor_pending = 1;
}

static int position_angle_continuous(int32_t angle, uint32_t now)
{
    int64_t change, allowance;
    uint32_t elapsed;
    if (!motor_position_mode || !(inputs.valid & (1u << BENCH_ANGLE))) return 1;
    elapsed = now - inputs.at[BENCH_ANGLE];
    change = (int64_t)angle - inputs.angle_mdeg;
    /* Include one reply window and 5 degrees of tracking margin. Never unwrap a drive reset. */
    allowance = 5000 + (int64_t)motor_position_speed * 6 * ((int64_t)elapsed + MOTOR_QUERY_REPLY_TIMEOUT_MS) / 1000;
    return change >= -allowance && change <= allowance;
}
#endif

static int can_query_motor_ranges(uint32_t now)
{
#ifdef MWB_H723_V1
    if (motor_position_mode || stream_dlc) return 0;
#endif
    /* Poll only with zero output. The decoded speed can be biased before the real range arrives. */
    return (controller.stage == MWB_IDLE || controller.stage == MWB_COMPLETE) &&
           !controller.offline_running && !last_dac_cmd && motor_target == 0 && motor_limit == 0 &&
           !inputs.drive_fault && (inputs.valid & (1u << BENCH_MOTOR)) &&
           now - inputs.at[BENCH_MOTOR] <= MOTOR_RANGE_FEEDBACK_MAX_AGE_MS;
}

static void reset_motor_ranges(uint32_t now)
{
    controller.drive_ranges.valid_mask = 0;
    next_range_index = 0;
    next_range_query = now;
    if (motor_query_pending != MOTOR_QUERY_ANGLE) motor_query_pending = 0;
    invalidate(BENCH_PHASE_RANGE);
    controller.input.valid &= (uint8_t)~(1u << BENCH_PHASE_RANGE);
}

static void pump_motor_queries(uint32_t now)
{
    uint8_t data[8] = {0xe0};
    uint8_t query = 0;
    if (motor_query_pending && now - motor_query_requested_at >= MOTOR_QUERY_REPLY_TIMEOUT_MS)
    {
        if (motor_query_pending == MOTOR_QUERY_PHASE_RANGE) invalidate(BENCH_PHASE_RANGE);
        motor_query_pending = 0;
    }
    if (motor_query_pending && motor_query_pending != MOTOR_QUERY_ANGLE && !can_query_motor_ranges(now))
        motor_query_pending = 0;
    if (motor_query_pending || motor_pending || stop_pending || can_pending()) return;
#ifdef MWB_H723_V1
    if ((int32_t)(now - next_angle_query) >= 0) query = MOTOR_QUERY_ANGLE;
#endif
    if (!query && (int32_t)(now - next_range_query) >= 0 && can_query_motor_ranges(now))
        query = range_queries[next_range_index];
    if (!query) return;
    data[1] = query;

    if (motor_mailbox_offer(&mailbox, MOTOR_TX_QUERY, data, 2))
    {
        motor_query_requested_at = now;
        motor_query_pending = query;
#ifdef MWB_H723_V1
        if (query == MOTOR_QUERY_ANGLE)
        {
            next_angle_query = now + ANGLE_QUERY_PERIOD_MS;
            return;
        }
#endif
        /* Retry an unanswered field on the next pass without blocking the other ranges. */
        next_range_index = (uint8_t)((next_range_index + 1u) % sizeof range_queries);
        next_range_query = now + MOTOR_RANGE_QUERY_PERIOD_MS;
    }
}

static void buzz(void *unused, int active)
{
    (void)unused;
    HAL_GPIO_WritePin(GPIOG, GPIO_PIN_3, active ? GPIO_PIN_SET : GPIO_PIN_RESET);
}

static uint32_t last_can_recover_ms;

static void read_motor(uint32_t now)
{
    FDCAN_ProtocolStatusTypeDef status = {0};
    int bus_down = HAL_FDCAN_GetProtocolStatus(&motor_can, &status) != HAL_OK ||
                   status.BusOff || (motor_can.Instance->CCCR & FDCAN_CCCR_INIT) != 0u;
    if (bus_down)
    {
        inputs.drive_fault = 1;
        invalidate(BENCH_MOTOR);
        motor_query_pending = 0;
        reset_motor_ranges(now);
#ifdef MWB_H723_V1
        invalidate(BENCH_ANGLE);
#endif
        if ((controller.stage == MWB_IDLE || controller.stage == MWB_COMPLETE || controller.stage == MWB_FAULT_LATCHED) &&
            (uint32_t)(now - last_can_recover_ms) >= 200u)
        {
            last_can_recover_ms = now;
            cancel_motor_can();
            (void)HAL_FDCAN_Stop(&motor_can);
            (void)HAL_FDCAN_Start(&motor_can);
        }
        return;
    }
    /* Drop the old motor's scales before decoding the first reply after a feedback gap. */
    if (controller.drive_ranges.valid_mask && (!(inputs.valid & (1u << BENCH_MOTOR)) ||
        now - inputs.at[BENCH_MOTOR] > MOTOR_RANGE_FEEDBACK_MAX_AGE_MS)) reset_motor_ranges(now);
    for (unsigned i = 0; i < 4 && HAL_FDCAN_GetRxFifoFillLevel(&motor_can, FDCAN_RX_FIFO0); ++i)
    {
        FDCAN_RxHeaderTypeDef header;
        uint8_t data[8];
        encos_feedback feedback;
        int ok;
        if (HAL_FDCAN_GetRxMessage(&motor_can, FDCAN_RX_FIFO0, &header, data) != HAL_OK) break;
        if (header.Identifier != profile.motor_id || header.IdType != FDCAN_STANDARD_ID ||
            header.RxFrameType != FDCAN_DATA_FRAME) continue;
        if (header.DataLength == FDCAN_DLC_BYTES_6)
        {
            uint8_t query = motor_query_pending;
            if (!query ||
                now - motor_query_requested_at >= MOTOR_QUERY_REPLY_TIMEOUT_MS) continue;
#ifdef MWB_H723_V1
            if (query == MOTOR_QUERY_ANGLE)
            {
                int32_t angle;
                ok = encos_angle_decode(data, 6, &angle);
                if (ok) motor_query_pending = 0;
                if (ok > 0 && position_angle_continuous(angle, now))
                {
                    inputs.angle_mdeg = angle;
                    valid(BENCH_ANGLE, now);
                }
                else if (ok)
                {
                    invalidate(BENCH_ANGLE);
                    if ((data[0] & 31u) >= 2u) inputs.drive_fault = 1;
                }
                continue;
            }
#endif
            if (!can_query_motor_ranges(now))
            {
                motor_query_pending = 0;
                continue;
            }
            ok = encos_read_range(&controller.drive_ranges, query, data, 6);
            if (ok) motor_query_pending = 0;
            if (ok && query == MOTOR_QUERY_PHASE_RANGE)
            {
                if (ok > 0 && encos_phase_range_decode(data, 6, &inputs.phase_range_min_ma, &inputs.phase_range_max_ma) > 0)
                    valid(BENCH_PHASE_RANGE, now);
                else invalidate(BENCH_PHASE_RANGE);
            }
            continue;
        }
        if (header.DataLength != FDCAN_DLC_BYTES_8) continue;
#ifdef MWB_H723_V1
        if (expected_mixed)
            ok = encos_mixed_feedback(data, sizeof data, &controller.drive_ranges, &feedback);
        else
#endif
            ok = encos_feedback_decode(data, sizeof data, expected_type, profile.speed_range_mrad_s,
                                       profile.phase_range_ma, &controller.drive_ranges, &feedback);
        if (ok < 0) { inputs.drive_fault = 1; continue; }
        if (!ok) continue;
        inputs.rpm_milli = feedback.milli_rpm;
        inputs.motor_ma = feedback.milli_amp;
        inputs.motor_cc = feedback.motor_cc;
        inputs.drive_cc = feedback.drive_cc;
        inputs.drive_temp_valid = (data[0] >> 5) == 1;
        inputs.drive_fault = 0;
        valid(BENCH_MOTOR, now);
    }
}

static void rs485_receive(void)
{
    __HAL_UART_FLUSH_DRREGISTER(&torque_uart);
    __HAL_UART_CLEAR_FLAG(&torque_uart, UART_CLEAR_OREF | UART_CLEAR_NEF | UART_CLEAR_FEF | UART_CLEAR_PEF);
    HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_RESET);
    if (HAL_UART_Receive_IT(&torque_uart, torque_in, sizeof torque_in) != HAL_OK) torque_bad = 1;
}

static void read_torque(uint32_t now)
{
    if (!transceiver_on)
    {
        if (HAL_GPIO_ReadPin(GPIOG, GPIO_PIN_5) != GPIO_PIN_SET || HAL_GPIO_ReadPin(GPIOD, GPIO_PIN_11) != GPIO_PIN_SET) return;
        HAL_GPIO_WritePin(GPIOA, TORQUE_POWER_PIN, GPIO_PIN_RESET);
        next_torque = now + 100;
        transceiver_on = 1;
    }
    if (torque_busy && (torque_bad || now - torque_requested_at >= (h723_dyn_poll_ms > 22u ? h723_dyn_poll_ms - 2u : 20u)))
    {
        torque_busy = torque_bad = torque_rx_done = 0;
        (void)HAL_UART_AbortReceive_IT(&torque_uart);
        (void)HAL_UART_AbortTransmit_IT(&torque_uart);
        HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_RESET);
    }
    if (torque_rx_done)
    {
        int32_t value;
        torque_rx_done = torque_busy = 0;
        if (dyn200_sample(&profile.sensor, torque_in, sizeof torque_in, &value, &inputs.raw_torque_milli))
        {
            inputs.torque_milli = value;
            valid(BENCH_TORQUE, now);
        }
    }
    if (!torque_busy && (int32_t)(now - next_torque) >= 0 &&
        HAL_UART_GetState(&torque_uart) == HAL_UART_STATE_READY)
    {
        next_torque = now + (h723_dyn_poll_ms ? h723_dyn_poll_ms : 25u);
        dyn200_request(&profile.sensor, torque_out);
        __HAL_UART_FLUSH_DRREGISTER(&torque_uart);
        __HAL_UART_CLEAR_FLAG(&torque_uart, UART_CLEAR_OREF | UART_CLEAR_NEF | UART_CLEAR_FEF | UART_CLEAR_PEF);
        HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_SET);
        if (HAL_UART_Transmit_IT(&torque_uart, torque_out, sizeof torque_out) == HAL_OK)
        {
            torque_busy = 1;
            torque_requested_at = now;
        }
        else HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_RESET);
    }
}

static void read_dac(uint32_t now)
{
    if (spi_done)
    {
        uint8_t result = spi_done;
        spi_done = 0;
        if (result == 1)
        {
            int error;
            inputs.dac_mv = mcp3204_dc_out_mv(spi_in);
            valid(BENCH_DAC, now);
            error = (int)inputs.dac_mv - spi_cmd;
            /* Compare settled board-side output. Do not infer coil current or mechanical unloading. */
            if (now - spi_cmd_at >= 20 && spi_cmd == last_dac_cmd)
            {
                int limit = h723_dac_mismatch_mv;
                inputs.dac_fault = error > limit || error < -limit;
            }
        }
        else invalidate(BENCH_DAC);
    }
    if ((int32_t)(now - next_spi) >= 0 && HAL_SPI_GetState(&dac_adc) == HAL_SPI_STATE_READY)
    {
        next_spi = now + 5;
        spi_cmd = last_dac_cmd;
        spi_cmd_at = dac_changed;
        HAL_GPIO_WritePin(GPIOF, DAC_CS_PIN, GPIO_PIN_RESET);
        if (HAL_SPI_TransmitReceive_IT(&dac_adc, spi_out, spi_in, 3) != HAL_OK)
            HAL_GPIO_WritePin(GPIOF, DAC_CS_PIN, GPIO_PIN_SET);
    }
}

static void read_power(uint32_t now)
{
#ifdef MWB_H723_V1
    int result = h723_v1_ina238_poll(now, &inputs.bus_mv, &inputs.bus_ma);
    if (result > 0) valid(BENCH_POWER, now);
    else if (result < 0) invalidate(BENCH_POWER);
#else
    if (i2c_done)
    {
        uint8_t result = i2c_done;
        i2c_done = 0;
        if (result == 1)
        {
            uint8_t le[2] = {ina[1], ina[0]};
            if (i2c_reg == 4)
            {
                latest_shunt_raw = mwb_get_u16(le);
                shunt_at = now;
                have_shunt = 1;
            }
            else if (have_shunt && now - shunt_at <= 40)
            {
                if (ina238_bus_sample(mwb_get_u16(le), latest_shunt_raw, &inputs.bus_mv, &inputs.bus_ma))
                    valid(BENCH_POWER, now);
                else invalidate(BENCH_POWER);
            }
        }
        else { invalidate(BENCH_POWER); have_shunt = 0; }
        i2c_reg = i2c_reg == 4 ? 5 : 4;
    }
    if ((int32_t)(now - next_ina) >= 0 && HAL_I2C_GetState(&power_i2c) == HAL_I2C_STATE_READY)
    {
        next_ina = now + 10;
        if (HAL_I2C_Mem_Read_IT(&power_i2c, INA_ADDR, i2c_reg, I2C_MEMADD_SIZE_8BIT, ina, 2) != HAL_OK)
        {
            invalidate(BENCH_POWER);
            have_shunt = 0;
        }
    }
#endif
    inputs.power_ok = HAL_GPIO_ReadPin(GPIOG, GPIO_PIN_5) == GPIO_PIN_SET &&
        HAL_GPIO_ReadPin(GPIOD, GPIO_PIN_11) == GPIO_PIN_SET &&
        (profile.bus_min_mv == 0 || inputs.bus_mv >= profile.bus_min_mv) &&
        (profile.bus_max_mv == 0 || inputs.bus_mv <= profile.bus_max_mv) &&
        (profile.bus_max_ma == 0 || (inputs.bus_ma >= -(int64_t)profile.bus_max_ma && inputs.bus_ma <= (int64_t)profile.bus_max_ma));
}

static void read_ntc(uint32_t now)
{
    if (ntc_done)
    {
        uint8_t result = ntc_done;
        int16_t max = INT16_MIN;
        for (unsigned i = 0; result == 1 && i < 7; ++i)
        {
            int16_t cc;
            if (!ntc_temperature_cc(ntc_raw[i], &cc)) result = 2;
            else if (cc > max) max = cc;
        }
        if (result == 1) { valid(BENCH_NTC, now); inputs.ntc_cc = max; }
        else invalidate(BENCH_NTC);
        ntc_done = 0;
    }
    if ((int32_t)(now - next_ntc) >= 0)
    {
        next_ntc = now + 20;
        ntc_count = 0;
        (void)HAL_ADC_Start_IT(&ntc_adc);
    }
}

#ifdef MWB_H723_V1
static void apply_v2_cb(void *unused, const bench_v2_params *params)
{
    uint16_t previous_id = profile.motor_id;
    (void)unused;
    h723_reconfigure_peripherals(params);
    if (previous_id != profile.motor_id)
    {
        motor_query_pending = 0;
        reset_motor_ranges(control_tick);
        invalidate(BENCH_ANGLE);
        invalidate(BENCH_MOTOR);
        controller.input.valid &= (uint8_t)~((1u << BENCH_ANGLE) | (1u << BENCH_MOTOR));
    }
}
#endif

void h723_runtime(uint32_t boot)
{
    const bench_io io = {NULL, output, transmit, buzz};
    bench_init(&controller, boot, &profile.limits, &io);
#ifdef MWB_H723_V1
    bench_enable_v1(&controller);
    h723_recipe_attach(&controller);
    {
        bench_v2_params v2;
        int from_flash = h723_v2_params_load(&v2);
        if (!from_flash) bench_v2_defaults(&v2);
        h723_reconfigure_peripherals(&v2);
        bench_enable_v2(&controller, &v2, from_flash, NULL, apply_v2_cb, h723_v2_params_save);
        bench_enable_position(&controller, position_output);
        bench_enable_stream(&controller, MWB_CONTROL_PERIOD_MS, stream_output);
    }
#endif
#ifdef MWB_H723_USB_CDC
    h723_usb_init();
#else
    __HAL_UART_FLUSH_DRREGISTER(&usb_uart);
    __HAL_UART_CLEAR_FLAG(&usb_uart, UART_CLEAR_OREF | UART_CLEAR_NEF | UART_CLEAR_FEF | UART_CLEAR_PEF);
    SET_BIT(USART1->CR1, USART_CR1_RXNEIE_RXFNEIE);
#endif
    for (;;)
    {
        uint32_t now;
        uint8_t pending;
        __disable_irq();
        now = control_tick;
        pending = ticks_pending;
        ticks_pending = 0;
        __enable_irq();

        read_motor(now);
#ifndef MWB_H723_V1
        read_power(now);
#endif
        read_torque(now);
        read_dac(now);
        read_ntc(now);
#ifdef MWB_H723_V1
        if (pending) h723_recipe_keys(&controller, now);
#endif
        pump_rx(now);
#ifdef MWB_H723_V1
        if (stream_dlc && controller.live_mode == MWB_LIVE_STREAM && queued_stream_seq != controller.stream_seq)
            motor_mailbox_retire(&mailbox, MOTOR_TX_COMMAND, controller.stream_can, controller.stream_length);
#endif
        if (pending)
        {
            bench_tick(&controller, now, &inputs);
            (void)HAL_IWDG_Refresh(&watchdog);
        }
        pump_motor();
        pump_motor_queries(now);
#ifdef MWB_H723_V1
        read_power(now); /* Run the bounded software-I2C transaction after CAN dispatch. */
#endif
        pump_tx();
    }
}

#ifndef MWB_H723_USB_CDC
void USART1_IRQHandler(void)
{
    uint32_t isr = USART1->ISR;
    if (isr & (USART_ISR_ORE | USART_ISR_FE | USART_ISR_NE | USART_ISR_PE))
    {
        USART1->ICR = USART_ICR_ORECF | USART_ICR_FECF | USART_ICR_NECF | USART_ICR_PECF;
        rx_overrun = 1;
    }
    while (USART1->ISR & USART_ISR_RXNE_RXFNE)
    {
        uint8_t byte = (uint8_t)USART1->RDR;
        receive_pc_bytes(&byte, 1);
    }
    HAL_UART_IRQHandler(&usb_uart);
}
#endif
void USART2_IRQHandler(void) { HAL_UART_IRQHandler(&torque_uart); }
void SPI5_IRQHandler(void) { HAL_SPI_IRQHandler(&dac_adc); }
#ifndef MWB_H723_V1
void I2C4_EV_IRQHandler(void) { HAL_I2C_EV_IRQHandler(&power_i2c); }
void I2C4_ER_IRQHandler(void) { HAL_I2C_ER_IRQHandler(&power_i2c); }
#endif
void ADC_IRQHandler(void) { HAL_ADC_IRQHandler(&ntc_adc); }

void HAL_UART_RxCpltCallback(UART_HandleTypeDef *uart)
{
    if (uart == &torque_uart) torque_rx_done = 1;
}

void HAL_UART_TxCpltCallback(UART_HandleTypeDef *uart)
{
#ifndef MWB_H723_USB_CDC
    if (uart == &usb_uart) pc_sent = 1;
#endif
    if (uart == &torque_uart) rs485_receive(); /* TC means the final stop bit cleared TX. */
}

void HAL_UART_ErrorCallback(UART_HandleTypeDef *uart)
{
    if (uart == &torque_uart) torque_bad = 1;
}

void HAL_SPI_TxRxCpltCallback(SPI_HandleTypeDef *spi)
{
    if (spi == &dac_adc) { HAL_GPIO_WritePin(GPIOF, DAC_CS_PIN, GPIO_PIN_SET); spi_done = 1; }
}
void HAL_SPI_ErrorCallback(SPI_HandleTypeDef *spi)
{
    if (spi == &dac_adc) { HAL_GPIO_WritePin(GPIOF, DAC_CS_PIN, GPIO_PIN_SET); spi_done = 2; }
}
#ifndef MWB_H723_V1
void HAL_I2C_MemRxCpltCallback(I2C_HandleTypeDef *i2c) { if (i2c == &power_i2c) i2c_done = 1; }
void HAL_I2C_ErrorCallback(I2C_HandleTypeDef *i2c) { if (i2c == &power_i2c) i2c_done = 2; }
#endif
void HAL_ADC_ConvCpltCallback(ADC_HandleTypeDef *adc)
{
    if (adc == &ntc_adc && ntc_count < 7)
    {
        ntc_raw[ntc_count++] = (uint16_t)HAL_ADC_GetValue(adc);
        if (ntc_count == 7) ntc_done = 1;
    }
}
void HAL_ADC_ErrorCallback(ADC_HandleTypeDef *adc) { if (adc == &ntc_adc) ntc_done = 2; }
