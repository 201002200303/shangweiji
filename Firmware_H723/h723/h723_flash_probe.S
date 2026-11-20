.syntax unified
.thumb

.section .text.h723_flash_probe, "ax", %progbits
.balign 2
.global h723_flash_probe
.type h723_flash_probe, %function
.thumb_func
h723_flash_probe:
.global h723_flash_probe_load
h723_flash_probe_load:
    ldr r2, [r0]
    str r2, [r1]
    movs r0, #1
    bx lr
.global h723_flash_probe_failed
h723_flash_probe_failed:
    movs r0, #0
    bx lr
.size h723_flash_probe, .-h723_flash_probe

.section .text.BusFault_Handler, "ax", %progbits
.balign 2
.global BusFault_Handler
.type BusFault_Handler, %function
.thumb_func
BusFault_Handler:
    tst lr, #4
    ite eq
    mrseq r0, msp
    mrsne r0, psp
    mov r1, lr
    b h723_flash_bus_fault
.size BusFault_Handler, .-BusFault_Handler
