#ifndef RECIPE_JOURNAL_H
#define RECIPE_JOURNAL_H

#include "mwb_board_protocol.h"

enum {
    MWB_FLASH_WORD_BYTES = 32,
    MWB_RECIPE_SLOT_BYTES = 512,
    MWB_RECIPE_BODY_MAX = MWB_RECIPE_MAX_SIZE - 4
};

typedef struct {
    void *context;
    unsigned slots;
    int (*read)(void *context, unsigned offset, uint8_t word[MWB_FLASH_WORD_BYTES]);
    int (*write)(void *context, unsigned offset, const uint8_t word[MWB_FLASH_WORD_BYTES]);
} recipe_flash;

typedef struct {
    recipe_flash flash;
    unsigned next_slot;
    uint32_t generation;
    uint8_t length, saved[MWB_RECIPE_BODY_MAX];
} recipe_journal;

void recipe_journal_open(recipe_journal *journal, const recipe_flash *flash);
uint8_t recipe_journal_save(void *context, const uint8_t *data, uint8_t length);

#endif
