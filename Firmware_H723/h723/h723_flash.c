#include "h723.h"
#include "h723_flash.h"

extern const uint8_t __mwb_profile_start[], __mwb_profile_end[];
extern const uint8_t __mwb_recipe_start[], __mwb_recipe_end[];
extern const uint8_t h723_flash_probe_load[], h723_flash_probe_failed[];
extern int h723_flash_probe(uint32_t address, uint32_t *value);

static volatile uint32_t expected_probe_address;

static int in_region(uint32_t address, uint32_t length, const uint8_t *start, const uint8_t *end)
{
    return address >= (uintptr_t)start && address < (uintptr_t)end && length <= (uintptr_t)end - address;
}

static int flash_range(uint32_t address, uint32_t length)
{
    return in_region(address, length, __mwb_profile_start, __mwb_profile_end) ||
           in_region(address, length, __mwb_recipe_start, __mwb_recipe_end);
}

/* RM0468 4.7.7 reports double ECC as a bus error. Recover only a precise fault
 * from the marked load at the expected address in the two allowed regions.
 */
void h723_flash_bus_fault(uint32_t *stack, uint32_t exc_return)
{
    const uint32_t address = expected_probe_address;
    const uint32_t expected = SCB_CFSR_PRECISERR_Msk | SCB_CFSR_BFARVALID_Msk;
    if (!(exc_return & 8u) || !flash_range(address, sizeof(uint32_t)) ||
        SCB->CFSR != expected || SCB->BFAR != address ||
        stack[6] != ((uint32_t)(uintptr_t)h723_flash_probe_load & ~1u) || !(FLASH->SR1 & FLASH_SR_DBECCERR))
        h723_fatal();
    FLASH->CCR1 = FLASH_CCR_CLR_DBECCERR;
    SCB->CFSR = expected;
    stack[6] = (uint32_t)(uintptr_t)h723_flash_probe_failed & ~1u;
    __DSB();
    __ISB();
}

int h723_flash_read(uint32_t address, uint8_t out[MWB_FLASH_WORD_BYTES])
{
    uint32_t words[MWB_FLASH_WORD_BYTES / sizeof(uint32_t)];
    if (address % MWB_FLASH_WORD_BYTES != 0 || !flash_range(address, sizeof words)) return 0;
    FLASH->CCR1 = FLASH_CCR_CLR_SNECCERR | FLASH_CCR_CLR_DBECCERR;
    for (unsigned i = 0; i < sizeof words / sizeof words[0]; ++i)
    {
        int read;
        expected_probe_address = address + i * sizeof words[0];
        read = h723_flash_probe(expected_probe_address, words + i);
        expected_probe_address = 0;
        if (!read || (FLASH->SR1 & FLASH_SR_SNECCERR))
        {
            FLASH->CCR1 = FLASH_CCR_CLR_SNECCERR | FLASH_CCR_CLR_DBECCERR;
            return 0;
        }
    }
    memcpy(out, words, sizeof words);
    return 1;
}

static int profile_slot_read(void *context, unsigned slot, uint8_t out[BOARD_PROFILE_FLASH_SLOT_BYTES])
{
    const uint32_t address = (uint32_t)(uintptr_t)__mwb_profile_start + slot * BOARD_PROFILE_FLASH_SLOT_BYTES;
    (void)context;
    if (!in_region(address, BOARD_PROFILE_FLASH_SLOT_BYTES, __mwb_profile_start, __mwb_profile_end)) return 0;
    for (unsigned i = 0; i < BOARD_PROFILE_FLASH_SLOT_BYTES; i += MWB_FLASH_WORD_BYTES)
        if (!h723_flash_read(address + i, out + i)) return 0;
    return 1;
}

board_profile_flash_state h723_flash_profile_load(board_profile *profile)
{
    uint8_t uid[BOARD_PROFILE_UID_BYTES];
    SCB->SHCSR |= SCB_SHCSR_BUSFAULTENA_Msk;
    __DSB();
    __ISB();
    mwb_put_u32(uid, HAL_GetUIDw0());
    mwb_put_u32(uid + 4, HAL_GetUIDw1());
    mwb_put_u32(uid + 8, HAL_GetUIDw2());
    return board_profile_flash_load(profile, uid, profile_slot_read, NULL);
}
