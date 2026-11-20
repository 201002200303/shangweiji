#ifndef MWB_H723_FLASH_H
#define MWB_H723_FLASH_H

#include "board_profile.h"
#include "recipe_journal.h"

board_profile_flash_state h723_flash_profile_load(board_profile *profile);
int h723_flash_read(uint32_t address, uint8_t out[MWB_FLASH_WORD_BYTES]);

#endif
