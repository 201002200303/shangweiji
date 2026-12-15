#include "h723.h"
#include <stdbool.h>
#ifdef MWB_H723_V1
#include "h723_flash.h"
#endif

#ifndef MWB_H723_USB_CDC
UART_HandleTypeDef usb_uart;
#endif
UART_HandleTypeDef torque_uart;
SPI_HandleTypeDef dac_adc;
#ifndef MWB_H723_V1
I2C_HandleTypeDef power_i2c;
#endif
ADC_HandleTypeDef ntc_adc;
FDCAN_HandleTypeDef motor_can;
TIM_HandleTypeDef pwm_timer;
IWDG_HandleTypeDef watchdog;
board_profile profile;
uint32_t h723_dyn_baud = 19200;
uint16_t h723_dyn_poll_ms = 25;
uint16_t h723_dac_mismatch_mv = 1500;
static TIM_HandleTypeDef control_timer;
static RNG_HandleTypeDef rng;
volatile uint32_t control_tick;
volatile uint8_t ticks_pending;

static void require(HAL_StatusTypeDef status)
{
    if (status != HAL_OK) h723_fatal();
}

static void pin(GPIO_TypeDef *port, uint32_t mask, uint32_t mode, uint32_t pull, uint32_t af)
{
    GPIO_InitTypeDef init = {0};
    init.Pin = mask;
    init.Mode = mode;
    init.Pull = pull;
    init.Speed = GPIO_SPEED_FREQ_HIGH;
    init.Alternate = af;
    HAL_GPIO_Init(port, &init);
}

static void clock_init(void)
{
    RCC_OscInitTypeDef osc = {0};
    RCC_ClkInitTypeDef clock = {0};
    RCC_PeriphCLKInitTypeDef peripherals = {0};
    osc.OscillatorType = RCC_OSCILLATORTYPE_HSI | RCC_OSCILLATORTYPE_HSE |
                         RCC_OSCILLATORTYPE_HSI48 | RCC_OSCILLATORTYPE_LSI;
    osc.HSIState = RCC_HSI_DIV1;
    osc.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;
    osc.HSEState = RCC_HSE_ON;
    osc.HSI48State = RCC_HSI48_ON;
    osc.LSIState = RCC_LSI_ON;
    osc.PLL.PLLState = RCC_PLL_NONE;
    require(HAL_RCC_OscConfig(&osc));
    clock.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK | RCC_CLOCKTYPE_D1PCLK1 |
                      RCC_CLOCKTYPE_PCLK1 | RCC_CLOCKTYPE_PCLK2 | RCC_CLOCKTYPE_D3PCLK1;
    clock.SYSCLKSource = RCC_SYSCLKSOURCE_HSI;
    clock.SYSCLKDivider = RCC_SYSCLK_DIV1;
    clock.AHBCLKDivider = RCC_HCLK_DIV1;
    clock.APB3CLKDivider = RCC_APB3_DIV1;
    clock.APB1CLKDivider = RCC_APB1_DIV1;
    clock.APB2CLKDivider = RCC_APB2_DIV1;
    clock.APB4CLKDivider = RCC_APB4_DIV1;
    require(HAL_RCC_ClockConfig(&clock, FLASH_LATENCY_1));

    peripherals.PeriphClockSelection = RCC_PERIPHCLK_FDCAN | RCC_PERIPHCLK_RNG | RCC_PERIPHCLK_SPI5;
    peripherals.FdcanClockSelection = RCC_FDCANCLKSOURCE_HSE;
    peripherals.RngClockSelection = RCC_RNGCLKSOURCE_HSI48;
    peripherals.Spi45ClockSelection = RCC_SPI45CLKSOURCE_D2PCLK2;
    require(HAL_RCCEx_PeriphCLKConfig(&peripherals));
}

static void eeprom_delay(void)
{
    for (volatile unsigned i = 0; i < 140; ++i) __NOP();
}
static void scl(int high) { HAL_GPIO_WritePin(GPIOE, GPIO_PIN_2, high ? GPIO_PIN_SET : GPIO_PIN_RESET); eeprom_delay(); }
static void sda(int high) { HAL_GPIO_WritePin(GPIOE, GPIO_PIN_3, high ? GPIO_PIN_SET : GPIO_PIN_RESET); eeprom_delay(); }
static int get_sda(void) { return HAL_GPIO_ReadPin(GPIOE, GPIO_PIN_3) == GPIO_PIN_SET; }
static void ee_start(void) { sda(1); scl(1); sda(0); scl(0); }
static void ee_stop(void) { sda(0); scl(1); sda(1); }

static int ee_write(uint8_t byte)
{
    for (unsigned i = 0; i < 8; ++i)
    {
        sda((byte & 0x80) != 0); scl(1); scl(0); byte <<= 1;
    }
    sda(1); scl(1);
    int ack = !get_sda();
    scl(0);
    return ack;
}
static uint8_t ee_read(int ack)
{
    uint8_t byte = 0;
    sda(1);
    for (unsigned i = 0; i < 8; ++i)
    {
        scl(1); byte = (uint8_t)(byte << 1 | get_sda()); scl(0);
    }
    sda(!ack); scl(1); scl(0); sda(1);
    return byte;
}
static void eeprom_profile(void)
{
    uint8_t raw[BOARD_PROFILE_SIZE];
    ee_start();
    if (!ee_write(0xa0) || !ee_write(0)) { ee_stop(); return; }
    ee_start();
    if (!ee_write(0xa1)) { ee_stop(); return; }
    for (unsigned i = 0; i < sizeof raw; ++i) raw[i] = ee_read(i + 1 < sizeof raw);
    ee_stop();
    (void)board_profile_read(&profile, raw, H723_BOARD_TYPE);
}

static void gpio_init(void)
{
    __HAL_RCC_GPIOA_CLK_ENABLE();
    __HAL_RCC_GPIOB_CLK_ENABLE();
    __HAL_RCC_GPIOC_CLK_ENABLE();
    __HAL_RCC_GPIOD_CLK_ENABLE();
    __HAL_RCC_GPIOE_CLK_ENABLE();
    __HAL_RCC_GPIOF_CLK_ENABLE();
    __HAL_RCC_GPIOG_CLK_ENABLE();

    HAL_GPIO_WritePin(GPIOF, GPIO_PIN_0 | GPIO_PIN_1 | GPIO_PIN_2 | GPIO_PIN_3, GPIO_PIN_RESET);
    pin(GPIOF, GPIO_PIN_0 | GPIO_PIN_1 | GPIO_PIN_2 | GPIO_PIN_3, GPIO_MODE_OUTPUT_PP, GPIO_PULLDOWN, 0);
    HAL_GPIO_WritePin(GPIOF, DAC_CS_PIN, GPIO_PIN_SET);
    pin(GPIOF, DAC_CS_PIN, GPIO_MODE_OUTPUT_PP, GPIO_NOPULL, 0);
    HAL_GPIO_WritePin(GPIOA, TORQUE_POWER_PIN, GPIO_PIN_SET);
    HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_RESET);
    pin(GPIOA, TORQUE_POWER_PIN | TORQUE_DE_PIN, GPIO_MODE_OUTPUT_PP, GPIO_NOPULL, 0);
    HAL_GPIO_WritePin(GPIOG, GPIO_PIN_3, GPIO_PIN_RESET);
    pin(GPIOG, GPIO_PIN_3, GPIO_MODE_OUTPUT_PP, GPIO_NOPULL, 0);
    pin(GPIOG, GPIO_PIN_5, GPIO_MODE_INPUT, GPIO_NOPULL, 0);
    pin(GPIOD, GPIO_PIN_11, GPIO_MODE_INPUT, GPIO_PULLUP, 0);
    HAL_GPIO_WritePin(GPIOE, GPIO_PIN_2 | GPIO_PIN_3, GPIO_PIN_SET);
    pin(GPIOE, GPIO_PIN_2 | GPIO_PIN_3, GPIO_MODE_OUTPUT_OD, GPIO_NOPULL, 0);
#ifndef MWB_H723_USB_CDC
    pin(GPIOA, GPIO_PIN_9 | GPIO_PIN_10, GPIO_MODE_AF_PP, GPIO_PULLUP, GPIO_AF7_USART1);
    pin(GPIOA, GPIO_PIN_11 | GPIO_PIN_12, GPIO_MODE_INPUT, GPIO_NOPULL, 0);
#endif
    pin(GPIOA, GPIO_PIN_2 | GPIO_PIN_3, GPIO_MODE_AF_PP, GPIO_PULLUP, GPIO_AF7_USART2);
    pin(GPIOB, GPIO_PIN_8 | GPIO_PIN_9, GPIO_MODE_AF_PP, GPIO_NOPULL, GPIO_AF9_FDCAN1);
    pin(GPIOF, GPIO_PIN_7 | GPIO_PIN_8 | GPIO_PIN_9, GPIO_MODE_AF_PP, GPIO_NOPULL, GPIO_AF5_SPI5);
#ifndef MWB_H723_V1
    pin(GPIOD, GPIO_PIN_12 | GPIO_PIN_13, GPIO_MODE_AF_OD, GPIO_NOPULL, GPIO_AF4_I2C4);
#endif
    pin(GPIOB, GPIO_PIN_0 | GPIO_PIN_1, GPIO_MODE_ANALOG, GPIO_NOPULL, 0);
    pin(GPIOC, GPIO_PIN_4 | GPIO_PIN_5, GPIO_MODE_ANALOG, GPIO_NOPULL, 0);
    pin(GPIOA, GPIO_PIN_5 | GPIO_PIN_6 | GPIO_PIN_7, GPIO_MODE_ANALOG, GPIO_NOPULL, 0);
}

static void timer_init(void)
{
    TIM_OC_InitTypeDef oc = {0};
    __HAL_RCC_TIM23_CLK_ENABLE();
    pwm_timer.Instance = TIM23;
    pwm_timer.Init.CounterMode = TIM_COUNTERMODE_UP;
    pwm_timer.Init.Period = PWM_COUNTS - 1u; /* 64 MHz / 16000 = 4 kHz */
    require(HAL_TIM_PWM_Init(&pwm_timer));
    oc.OCMode = TIM_OCMODE_PWM1;
    oc.OCPolarity = TIM_OCPOLARITY_HIGH;
    require(HAL_TIM_PWM_ConfigChannel(&pwm_timer, &oc, TIM_CHANNEL_4));
    CLEAR_BIT(TIM23->CCMR2, TIM_CCMR2_OC4PE); /* write zero without waiting for a preload transfer */
    require(HAL_TIM_PWM_Start(&pwm_timer, TIM_CHANNEL_4));
    pin(GPIOF, GPIO_PIN_3, GPIO_MODE_AF_PP, GPIO_PULLDOWN, 13u);

    __HAL_RCC_TIM6_CLK_ENABLE();
    control_timer.Instance = TIM6;
    control_timer.Init.Prescaler = 6399;
    control_timer.Init.Period = 49; /* 200 Hz */
    control_timer.Init.CounterMode = TIM_COUNTERMODE_UP;
    require(HAL_TIM_Base_Init(&control_timer));
    HAL_NVIC_SetPriority(TIM6_DAC_IRQn, 1, 0);
    HAL_NVIC_EnableIRQ(TIM6_DAC_IRQn);
}

void TIM6_DAC_IRQHandler(void)
{
    if (__HAL_TIM_GET_FLAG(&control_timer, TIM_FLAG_UPDATE))
    {
        __HAL_TIM_CLEAR_FLAG(&control_timer, TIM_FLAG_UPDATE);
        control_tick += 5;
        if (ticks_pending != 0) TIM23->CCR4 = 0; /* fail-zero if loop missed the previous service window */
        if (ticks_pending < 255) ++ticks_pending;
    }
}

static void uart_init(UART_HandleTypeDef *uart, USART_TypeDef *instance, uint32_t baud, uint32_t stops)
{
    uart->Instance = instance;
    uart->Init.BaudRate = baud;
    uart->Init.WordLength = UART_WORDLENGTH_8B;
    uart->Init.StopBits = stops;
    uart->Init.Parity = UART_PARITY_NONE;
    uart->Init.Mode = UART_MODE_TX_RX;
    uart->Init.HwFlowCtl = UART_HWCONTROL_NONE;
    uart->Init.OverSampling = UART_OVERSAMPLING_16;
    uart->Init.ClockPrescaler = UART_PRESCALER_DIV1;
    require(HAL_UART_Init(uart));
}

static void can_init(void)
{
    FDCAN_FilterTypeDef filter = {0};
    __HAL_RCC_FDCAN_CLK_ENABLE();
    motor_can.Instance = FDCAN1;
    motor_can.Init.FrameFormat = FDCAN_FRAME_CLASSIC;
    motor_can.Init.Mode = FDCAN_MODE_NORMAL;
    motor_can.Init.AutoRetransmission = DISABLE;
    motor_can.Init.NominalPrescaler = 1;
    motor_can.Init.NominalSyncJumpWidth = 1;
    motor_can.Init.NominalTimeSeg1 = 5;
    motor_can.Init.NominalTimeSeg2 = 2;
    motor_can.Init.DataPrescaler = motor_can.Init.DataSyncJumpWidth = motor_can.Init.DataTimeSeg1 = motor_can.Init.DataTimeSeg2 = 1;
    motor_can.Init.StdFiltersNbr = 1;
    motor_can.Init.RxFifo0ElmtsNbr = 8;
    motor_can.Init.RxFifo0ElmtSize = FDCAN_DATA_BYTES_8;
    motor_can.Init.TxBuffersNbr = 1;
    motor_can.Init.TxElmtSize = FDCAN_DATA_BYTES_8;
    motor_can.Init.TxFifoQueueMode = FDCAN_TX_FIFO_OPERATION;
    require(HAL_FDCAN_Init(&motor_can));
    filter.IdType = FDCAN_STANDARD_ID;
    filter.FilterType = FDCAN_FILTER_MASK;
    filter.FilterConfig = FDCAN_FILTER_TO_RXFIFO0;
    filter.FilterID1 = profile.motor_id;
    filter.FilterID2 = 0x7ff;
    require(HAL_FDCAN_ConfigFilter(&motor_can, &filter));
    require(HAL_FDCAN_ConfigGlobalFilter(&motor_can, FDCAN_REJECT, FDCAN_REJECT, FDCAN_REJECT_REMOTE, FDCAN_REJECT_REMOTE));
    require(HAL_FDCAN_Start(&motor_can));
}

#ifdef MWB_H723_V1
void h723_reconfigure_peripherals(const bench_v2_params *p)
{
    int uart_changed = (p->dyn_baud != h723_dyn_baud) || (p->dyn_stop_bits != profile.stop_bits);
    int can_changed = (p->can_id != profile.motor_id);
    profile.sensor.mode = DYN200_MODBUS;
    profile.sensor.address = p->dyn_address;
    profile.sensor.decimals = p->dyn_decimals;
    profile.sensor.sign = p->dyn_sign;
    profile.sensor.zero_mnm = p->dyn_zero_mnm;
    profile.stop_bits = p->dyn_stop_bits;
    profile.motor_id = p->can_id;
    profile.motor_type = p->can_reply_type;
    profile.speed_range_mrad_s = p->type1_speed_range_mrad_s ? p->type1_speed_range_mrad_s : 18000u;
    profile.phase_range_ma = p->type1_phase_range_ma ? p->type1_phase_range_ma : 30000u;
    profile.limits.dac_range_mv = p->dac_range_mv;
    profile.limits.dac_limit_mv = p->dac_limit_mv ? p->dac_limit_mv : p->dac_range_mv;
    profile.limits.dac_slew_mv_s = (uint16_t)(p->dac_slew_mv_s > 65535u ? 65535u : p->dac_slew_mv_s);
    profile.bus_min_mv = p->bus_min_mv;
    profile.bus_max_mv = p->bus_max_mv;
    profile.bus_max_ma = p->bus_max_ma;
    h723_dyn_baud = p->dyn_baud;
    h723_dyn_poll_ms = p->dyn_poll_ms;
    h723_dac_mismatch_mv = p->dac_mismatch_mv ? p->dac_mismatch_mv : 1500u;
    if (uart_changed)
    {
        (void)HAL_UART_Abort_IT(&torque_uart);
        HAL_GPIO_WritePin(GPIOA, TORQUE_DE_PIN, GPIO_PIN_RESET);
        (void)HAL_UART_DeInit(&torque_uart);
        uart_init(&torque_uart, USART2, h723_dyn_baud, profile.stop_bits == 2 ? UART_STOPBITS_2 : UART_STOPBITS_1);
    }
    if (can_changed)
    {
        FDCAN_FilterTypeDef filter = {0};
        (void)HAL_FDCAN_Stop(&motor_can);
        filter.IdType = FDCAN_STANDARD_ID;
        filter.FilterType = FDCAN_FILTER_MASK;
        filter.FilterConfig = FDCAN_FILTER_TO_RXFIFO0;
        filter.FilterID1 = profile.motor_id;
        filter.FilterID2 = 0x7ff;
        (void)HAL_FDCAN_ConfigFilter(&motor_can, &filter);
        (void)HAL_FDCAN_Start(&motor_can);
    }
}
#endif

static void peripherals_init(void)
{
    __HAL_RCC_USART2_CLK_ENABLE();
#ifndef MWB_H723_USB_CDC
    __HAL_RCC_USART1_CLK_ENABLE();
    uart_init(&usb_uart, USART1, 921600, UART_STOPBITS_1);
    require(HAL_UARTEx_EnableFifoMode(&usb_uart));
    HAL_NVIC_SetPriority(USART1_IRQn, 2, 0);
    HAL_NVIC_EnableIRQ(USART1_IRQn);
#endif
    uart_init(&torque_uart, USART2, h723_dyn_baud, profile.stop_bits == 2 ? UART_STOPBITS_2 : UART_STOPBITS_1);
    HAL_NVIC_SetPriority(USART2_IRQn, 3, 0);
    HAL_NVIC_EnableIRQ(USART2_IRQn);

    __HAL_RCC_SPI5_CLK_ENABLE();
    dac_adc.Instance = SPI5;
    dac_adc.Init.Mode = SPI_MODE_MASTER;
    dac_adc.Init.Direction = SPI_DIRECTION_2LINES;
    dac_adc.Init.DataSize = SPI_DATASIZE_8BIT;
    dac_adc.Init.CLKPolarity = SPI_POLARITY_LOW;
    dac_adc.Init.CLKPhase = SPI_PHASE_1EDGE;
    dac_adc.Init.NSS = SPI_NSS_SOFT;
    dac_adc.Init.BaudRatePrescaler = SPI_BAUDRATEPRESCALER_64;
    dac_adc.Init.FirstBit = SPI_FIRSTBIT_MSB;
    dac_adc.Init.FifoThreshold = SPI_FIFO_THRESHOLD_01DATA;
    dac_adc.Init.MasterKeepIOState = SPI_MASTER_KEEP_IO_STATE_ENABLE;
    require(HAL_SPI_Init(&dac_adc));
    HAL_NVIC_SetPriority(SPI5_IRQn, 4, 0);
    HAL_NVIC_EnableIRQ(SPI5_IRQn);

#ifdef MWB_H723_V1
    h723_v1_ina238_init();
#else
    __HAL_RCC_I2C4_CLK_ENABLE();
    power_i2c.Instance = I2C4;
    power_i2c.Init.Timing = 0x10707dbcu;
    power_i2c.Init.AddressingMode = I2C_ADDRESSINGMODE_7BIT;
    require(HAL_I2C_Init(&power_i2c));
    HAL_NVIC_SetPriority(I2C4_EV_IRQn, 4, 0);
    HAL_NVIC_SetPriority(I2C4_ER_IRQn, 4, 0);
    HAL_NVIC_EnableIRQ(I2C4_EV_IRQn);
    HAL_NVIC_EnableIRQ(I2C4_ER_IRQn);
#endif
}

static void adc_init(void)
{
    static const uint32_t channel[] = { ADC_CHANNEL_5, ADC_CHANNEL_9, ADC_CHANNEL_8,
        ADC_CHANNEL_4, ADC_CHANNEL_7, ADC_CHANNEL_3, ADC_CHANNEL_19 };
    static const uint32_t rank[] = { ADC_REGULAR_RANK_1, ADC_REGULAR_RANK_2, ADC_REGULAR_RANK_3,
        ADC_REGULAR_RANK_4, ADC_REGULAR_RANK_5, ADC_REGULAR_RANK_6, ADC_REGULAR_RANK_7 };
    ADC_ChannelConfTypeDef input = {0};
    __HAL_RCC_ADC12_CLK_ENABLE();
    ntc_adc.Instance = ADC1;
    ntc_adc.Init.ClockPrescaler = ADC_CLOCK_SYNC_PCLK_DIV4;
    ntc_adc.Init.Resolution = ADC_RESOLUTION_12B;
    ntc_adc.Init.ScanConvMode = ADC_SCAN_ENABLE;
    ntc_adc.Init.EOCSelection = ADC_EOC_SINGLE_CONV;
    ntc_adc.Init.NbrOfConversion = 7;
    ntc_adc.Init.ExternalTrigConv = ADC_SOFTWARE_START;
    ntc_adc.Init.ConversionDataManagement = ADC_CONVERSIONDATA_DR;
    ntc_adc.Init.Overrun = ADC_OVR_DATA_PRESERVED;
    require(HAL_ADC_Init(&ntc_adc));
    require(HAL_ADCEx_Calibration_Start(&ntc_adc, ADC_CALIB_OFFSET_LINEARITY, ADC_SINGLE_ENDED));
    input.SamplingTime = ADC_SAMPLETIME_387CYCLES_5;
    input.SingleDiff = ADC_SINGLE_ENDED;
    for (unsigned i = 0; i < 7; ++i)
    {
        input.Channel = channel[i];
        input.Rank = rank[i];
        require(HAL_ADC_ConfigChannel(&ntc_adc, &input));
    }
    HAL_NVIC_SetPriority(ADC_IRQn, 2, 0);
    HAL_NVIC_EnableIRQ(ADC_IRQn);
}

uint32_t h723_init(void)
{
    uint32_t boot = 0, previous;
    HAL_Init();
    gpio_init();
    clock_init();
#ifndef MWB_H723_V1
    timer_init();
#endif
    /* Diagnostics defaults remain unarmed without an accepted local profile. */
    profile.motor_id = 1;
    profile.motor_type = 3;
    profile.stop_bits = 1;
    profile.sensor.address = 1;
    profile.sensor.decimals = 3;
    profile.sensor.sign = 1;
    profile.speed_range_mrad_s = 18000;
    profile.phase_range_ma = 30000;
    profile.limits.dac_range_mv = 10000;
#ifdef MWB_H723_V1
    const board_profile_flash_state flash_profile = h723_flash_profile_load(&profile);
    timer_init();
    if (flash_profile == BOARD_PROFILE_FLASH_BLANK) eeprom_profile();
#else
    eeprom_profile();
#endif
    peripherals_init();
    adc_init();
    can_init();
    __HAL_RCC_RNG_CLK_ENABLE();
    rng.Instance = RNG;
    rng.Init.ClockErrorDetection = RNG_CED_ENABLE;
    require(HAL_RNG_Init(&rng));
    __HAL_RCC_RTC_CLK_ENABLE();
    HAL_PWR_EnableBkUpAccess();
    previous = RTC->BKP0R;
    for (unsigned i = 0; (!boot || boot == previous) && i < 4; ++i)
        require(HAL_RNG_GenerateRandomNumber(&rng, &boot));
    if (!boot || boot == previous) h723_fatal();
    RTC->BKP0R = boot;
    HAL_PWR_DisableBkUpAccess();

#ifdef MWB_H723_V1
    h723_recipe_init();
#endif
    watchdog.Instance = IWDG1;
    watchdog.Init.Prescaler = IWDG_PRESCALER_16;
    watchdog.Init.Reload = 199;
    watchdog.Init.Window = IWDG_WINDOW_DISABLE;
    require(HAL_IWDG_Init(&watchdog));
    __HAL_TIM_CLEAR_FLAG(&control_timer, TIM_FLAG_UPDATE);
    require(HAL_TIM_Base_Start_IT(&control_timer));
    return boot;
}

void h723_fatal(void)
{
    __disable_irq();
    __HAL_RCC_GPIOF_CLK_ENABLE();
    HAL_GPIO_WritePin(GPIOF, GPIO_PIN_3, GPIO_PIN_RESET);
    pin(GPIOF, GPIO_PIN_3, GPIO_MODE_OUTPUT_PP, GPIO_PULLDOWN, 0);
    for (;;) __NOP(); /* IWDG resets the MCU once enabled. */
}

void SysTick_Handler(void) { HAL_IncTick(); }
void HardFault_Handler(void) { h723_fatal(); }
#ifndef MWB_H723_V1
void BusFault_Handler(void) { h723_fatal(); }
#endif
void MemManage_Handler(void) { h723_fatal(); }
void UsageFault_Handler(void) { h723_fatal(); }
