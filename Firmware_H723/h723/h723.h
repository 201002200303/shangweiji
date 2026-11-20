#ifndef MWB_H723_H
#define MWB_H723_H
#include "stm32h7xx_hal.h"
#include "board_profile.h"

#define PWM_COUNTS 16000u
#define DAC_CS_PIN GPIO_PIN_6
#define TORQUE_POWER_PIN GPIO_PIN_0
#define TORQUE_DE_PIN GPIO_PIN_1
#define INA_ADDR (0x40u << 1)

#ifdef MWB_H723_USB_CDC
void h723_usb_init(void);
int h723_usb_submit(uint8_t *data, uint16_t size);
void h723_usb_service_rx(unsigned space);
void h723_pc_usb_reset(int transfer_released);
void h723_pc_receive(const uint8_t *data, unsigned size);
void h723_pc_tx_complete(void);
#else
extern UART_HandleTypeDef usb_uart;
#endif
extern UART_HandleTypeDef torque_uart;
extern SPI_HandleTypeDef dac_adc;
#ifdef MWB_H723_V1
#define H723_BOARD_TYPE MWB_BOARD_V1
void h723_v1_ina238_init(void);
int h723_v1_ina238_poll(uint32_t now, uint32_t *mv, int32_t *ma);
void h723_recipe_init(void);
void h723_recipe_attach(bench *controller);
void h723_recipe_keys(bench *controller, uint32_t now);
int h723_v2_params_load(bench_v2_params *out);
uint8_t h723_v2_params_save(void *context, const uint8_t *data, uint8_t length);
void h723_reconfigure_peripherals(const bench_v2_params *params);
extern uint32_t h723_dyn_baud;
#else
#define H723_BOARD_TYPE MWB_BOARD_V2
extern I2C_HandleTypeDef power_i2c;
#endif
extern uint16_t h723_dyn_poll_ms;
extern uint16_t h723_dac_mismatch_mv;
extern ADC_HandleTypeDef ntc_adc;
extern FDCAN_HandleTypeDef motor_can;
extern TIM_HandleTypeDef pwm_timer;
extern IWDG_HandleTypeDef watchdog;
extern board_profile profile;
extern volatile uint32_t control_tick;
extern volatile uint8_t ticks_pending;

uint32_t h723_init(void);
void h723_runtime(uint32_t boot);
void h723_fatal(void);
#endif
