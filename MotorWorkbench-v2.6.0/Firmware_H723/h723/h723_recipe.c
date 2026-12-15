#include "h723.h"
#include "h723_flash.h"

extern const uint8_t __mwb_recipe_start[], __mwb_recipe_end[];

typedef char flashword_size_must_match[(FLASH_NB_32BITWORD_IN_FLASHWORD * 4u == MWB_FLASH_WORD_BYTES) ? 1 : -1];

static recipe_journal journal;

static uint32_t region_start(void) { return (uint32_t)(uintptr_t)__mwb_recipe_start; }
static uint32_t region_size(void) { return (uint32_t)((uintptr_t)__mwb_recipe_end - (uintptr_t)__mwb_recipe_start); }

static int range_valid(unsigned offset)
{
    return offset % MWB_FLASH_WORD_BYTES == 0 && offset <= region_size() - MWB_FLASH_WORD_BYTES;
}

static int flash_read(void *context, unsigned offset, uint8_t out[MWB_FLASH_WORD_BYTES])
{
    (void)context;
    return range_valid(offset) && h723_flash_read(region_start() + offset, out);
}

static int flash_write(void *context, unsigned offset, const uint8_t in[MWB_FLASH_WORD_BYTES])
{
    uint32_t words[MWB_FLASH_WORD_BYTES / sizeof(uint32_t)];
    HAL_StatusTypeDef status;
    (void)context;
    if (!range_valid(offset) || HAL_FLASH_Unlock() != HAL_OK) return 0;
    memcpy(words, in, sizeof words);
    __HAL_FLASH_CLEAR_FLAG_BANK1(FLASH_FLAG_ALL_ERRORS_BANK1 | FLASH_FLAG_EOP_BANK1);
    status = HAL_FLASH_Program(FLASH_TYPEPROGRAM_FLASHWORD, region_start() + offset, (uint32_t)(uintptr_t)words);
    (void)HAL_FLASH_Lock();
    return status == HAL_OK;
}

void h723_recipe_init(void)
{
    const recipe_flash flash = {NULL, region_size() / MWB_RECIPE_SLOT_BYTES, flash_read, flash_write};
    recipe_journal_open(&journal, &flash);
#ifdef MWB_START_PORT
    GPIO_InitTypeDef key = {0};
    key.Mode = GPIO_MODE_INPUT;
    key.Pull = GPIO_NOPULL;
    key.Pin = MWB_START_PIN;
    HAL_GPIO_Init(MWB_START_PORT, &key);
    key.Pin = MWB_STOP_PIN;
    HAL_GPIO_Init(MWB_STOP_PORT, &key);
#endif
}

void h723_recipe_attach(bench *controller)
{
    bench_attach_storage(controller, &journal, recipe_journal_save, journal.saved, journal.length);
#ifdef MWB_START_PORT
    bench_enable_keys(controller);
#endif
}

void h723_recipe_keys(bench *controller, uint32_t now)
{
#ifdef MWB_START_PORT
    int start = HAL_GPIO_ReadPin(MWB_START_PORT, MWB_START_PIN) == MWB_KEY_ACTIVE_LEVEL;
    int stop = HAL_GPIO_ReadPin(MWB_STOP_PORT, MWB_STOP_PIN) == MWB_KEY_ACTIVE_LEVEL;
    bench_local_keys(controller, now, start, stop);
#else
    (void)controller;
    (void)now;
#endif
}

int h723_v2_params_load(bench_v2_params *out)
{
    return bench_v2_load_params(out, journal.saved, journal.length);
}

/* Parameters share the append-only journal (512 slots). Sector erase would stall the
 * single-bank CPU beyond the IWDG window, so a full journal is reported, not erased here.
 * Re-erase sectors 2-3 via SWD (tools/erase-journal.tcl) when the host reports STORAGE_FULL. */
uint8_t h723_v2_params_save(void *context, const uint8_t *data, uint8_t length)
{
    uint8_t st;
    (void)context;
    (void)HAL_IWDG_Refresh(&watchdog);
    st = recipe_journal_save(&journal, data, length);
    (void)HAL_IWDG_Refresh(&watchdog);
    return st;
}
