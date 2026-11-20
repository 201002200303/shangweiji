#include "h723.h"
#include "usb_device.h"
#include "usbd_cdc_if.h"

extern USBD_HandleTypeDef hUsbDeviceHS;
extern PCD_HandleTypeDef hpcd_USB_OTG_HS;

/* USB1 uses the full-speed embedded PHY of the USB_OTG_HS instance. */
static uint32_t out_words[CDC_DATA_FS_MAX_PACKET_SIZE / sizeof(uint32_t)];
static uint8_t line_coding[7] = {0x00, 0x10, 0x0e, 0, 0, 0, 8}; /* 921600 / 8N1 */
static volatile uint8_t out_armed;

static int8_t cdc_init(void)
{
    h723_pc_usb_reset(1);
    USBD_CDC_SetRxBuffer(&hUsbDeviceHS, (uint8_t *)out_words);
    out_armed = 1; /* The ST class arms its first OUT packet after this callback. */
    return USBD_OK;
}

static int8_t cdc_deinit(void)
{
    out_armed = 0;
    h723_pc_usb_reset(1);
    return USBD_OK;
}

static int8_t cdc_control(uint8_t command, uint8_t *data, uint16_t size)
{
    /* Line coding is informational on native USB. DTR/RTS never gate the transport. */
    if (command == CDC_SET_LINE_CODING && size == sizeof line_coding)
        memcpy(line_coding, data, sizeof line_coding);
    else if (command == CDC_GET_LINE_CODING && size >= sizeof line_coding)
        memcpy(data, line_coding, sizeof line_coding);
    return USBD_OK;
}

static int8_t cdc_receive(uint8_t *data, uint32_t *size)
{
    out_armed = 0;
    if (*size <= sizeof out_words) h723_pc_receive(data, *size);
    else h723_pc_usb_reset(0);
    /* Rearm from the main loop after it makes room for a whole packet. */
    return USBD_OK;
}

static int8_t cdc_sent(uint8_t *data, uint32_t *size, uint8_t endpoint)
{
    (void)data;
    (void)size;
    (void)endpoint;
    h723_pc_tx_complete();
    return USBD_OK;
}

USBD_CDC_ItfTypeDef USBD_Interface_fops_HS = {cdc_init, cdc_deinit, cdc_control, cdc_receive, cdc_sent};

void h723_usb_init(void) { MX_USB_DEVICE_Init(); }

int h723_usb_submit(uint8_t *data, uint16_t size)
{
    int submitted = 0;
    if (hUsbDeviceHS.dev_state != USBD_STATE_CONFIGURED) return 0;
    /* Protect the CDC class pointers from USB reset while starting the IN transfer. */
    HAL_NVIC_DisableIRQ(OTG_HS_IRQn);
    if (hUsbDeviceHS.dev_state == USBD_STATE_CONFIGURED && hUsbDeviceHS.pClassData != NULL &&
        ((USBD_CDC_HandleTypeDef *)hUsbDeviceHS.pClassData)->TxState == 0 &&
        USBD_CDC_SetTxBuffer(&hUsbDeviceHS, data, size) == USBD_OK)
        submitted = USBD_CDC_TransmitPacket(&hUsbDeviceHS) == USBD_OK;
    HAL_NVIC_EnableIRQ(OTG_HS_IRQn);
    return submitted;
}

void h723_usb_service_rx(unsigned space)
{
    if (out_armed || space < sizeof out_words || hUsbDeviceHS.dev_state != USBD_STATE_CONFIGURED) return;
    HAL_NVIC_DisableIRQ(OTG_HS_IRQn);
    if (!out_armed && hUsbDeviceHS.dev_state == USBD_STATE_CONFIGURED && hUsbDeviceHS.pClassData != NULL)
        out_armed = USBD_CDC_ReceivePacket(&hUsbDeviceHS) == USBD_OK;
    HAL_NVIC_EnableIRQ(OTG_HS_IRQn);
}

void OTG_HS_IRQHandler(void)
{
    uint8_t previous_state = hUsbDeviceHS.dev_state;
    HAL_PCD_IRQHandler(&hpcd_USB_OTG_HS);
    if (previous_state == USBD_STATE_CONFIGURED && hUsbDeviceHS.dev_state == USBD_STATE_SUSPENDED)
        h723_pc_usb_reset(0); /* Keep the IN buffer until completion or class deinit. */
}

void Error_Handler(void) { h723_fatal(); }
