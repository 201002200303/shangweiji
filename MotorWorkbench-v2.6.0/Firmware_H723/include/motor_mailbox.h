#ifndef MOTOR_MAILBOX_H
#define MOTOR_MAILBOX_H

#include <stdint.h>

enum motor_tx_kind { MOTOR_TX_STOP, MOTOR_TX_COMMAND, MOTOR_TX_QUERY };
typedef struct {
    int (*pending)(void);
    void (*cancel)(void);
    int (*send)(const uint8_t data[8], uint8_t length);
    uint8_t last[8], length;
    enum motor_tx_kind kind;
} motor_mailbox;

/* A stop already in the hardware buffer is ordered before a restart. A superseded
 * command or query may be cancelled until hardware reports transmission complete. */
int motor_mailbox_offer(motor_mailbox *box, enum motor_tx_kind kind, const uint8_t data[8], uint8_t length);
void motor_mailbox_retire(motor_mailbox *box, enum motor_tx_kind next, const uint8_t data[8], uint8_t length);

#endif
