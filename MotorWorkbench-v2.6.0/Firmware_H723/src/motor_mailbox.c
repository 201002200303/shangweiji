#include "motor_mailbox.h"
#include <string.h>

void motor_mailbox_retire(motor_mailbox *b, enum motor_tx_kind kind, const uint8_t data[8], uint8_t length)
{
    if (kind == MOTOR_TX_QUERY || b->kind == MOTOR_TX_STOP || !b->pending()) return;
    if (b->kind == kind && length == b->length && !memcmp(data, b->last, length)) return;
    b->cancel();
}

int motor_mailbox_offer(motor_mailbox *b, enum motor_tx_kind kind, const uint8_t data[8], uint8_t length)
{
    motor_mailbox_retire(b, kind, data, length);
    if (b->pending()) return 0;
    if (!b->send(data, length)) return 0;
    memcpy(b->last, data, length);
    b->length = length;
    b->kind = kind;
    return 1;
}
