#include "recipe_journal.h"
#include "flash_crc32.h"

enum { COMMIT_OFFSET = MWB_RECIPE_SLOT_BYTES - MWB_FLASH_WORD_BYTES, COMMIT_HEADER_BYTES = 12 };

static uint32_t checksum(const uint8_t *header, const uint8_t *body, unsigned length)
{
    return ~flash_crc32_update(flash_crc32_update(UINT32_MAX, header, COMMIT_HEADER_BYTES), body, length);
}

static int empty_word(const uint8_t *word)
{
    for (unsigned i = 0; i < MWB_FLASH_WORD_BYTES; ++i)
        if (word[i] != 0xff) return 0;
    return 1;
}

static int read_body(const recipe_flash *flash, unsigned offset, uint8_t *body, unsigned length)
{
    uint8_t word[MWB_FLASH_WORD_BYTES];
    for (unsigned i = 0; i < length; i += MWB_FLASH_WORD_BYTES)
    {
        unsigned remaining = length - i;
        if (!flash->read(flash->context, offset + i, word)) return 0;
        memcpy(body + i, word, remaining < sizeof word ? remaining : sizeof word);
    }
    return 1;
}

void recipe_journal_open(recipe_journal *journal, const recipe_flash *flash)
{
    uint8_t first[MWB_FLASH_WORD_BYTES], commit[MWB_FLASH_WORD_BYTES], body[MWB_RECIPE_BODY_MAX];
    memset(journal, 0, sizeof *journal);
    journal->flash = *flash;
    for (unsigned slot = 0; slot < flash->slots; ++slot)
    {
        unsigned offset = slot * MWB_RECIPE_SLOT_BYTES;
        int commit_read = flash->read(flash->context, offset + COMMIT_OFFSET, commit);
        int first_read = flash->read(flash->context, offset, first);
        uint32_t generation, length;
        if (!commit_read || !first_read || !empty_word(commit) || !empty_word(first)) journal->next_slot = slot + 1;
        if (!commit_read || !first_read || memcmp(commit, "MWR1", 4)) continue;
        generation = mwb_get_u32(commit + 4);
        length = mwb_get_u32(commit + 8);
        if (generation != slot + 1 || generation <= journal->generation ||
            length < MWB_RECIPE_HEADER - 4 || length > sizeof body ||
            !read_body(flash, offset, body, length) || checksum(commit, body, length) != mwb_get_u32(commit + 12)) continue;
        journal->generation = generation;
        journal->length = (uint8_t)length;
        memcpy(journal->saved, body, length);
    }
}

uint8_t recipe_journal_save(void *context, const uint8_t *data, uint8_t length)
{
    recipe_journal *journal = context;
    const recipe_flash *flash = &journal->flash;
    uint8_t word[MWB_FLASH_WORD_BYTES], committed[MWB_FLASH_WORD_BYTES], verify[MWB_RECIPE_BODY_MAX];
    unsigned offset;
    if (!flash->read || !flash->write || length < MWB_RECIPE_HEADER - 4 || length > sizeof journal->saved)
        return MWB_STORAGE_UNAVAILABLE;
    if (journal->length == length && !memcmp(data, journal->saved, length)) return MWB_OK;
    if (journal->next_slot >= flash->slots) return MWB_STORAGE_FULL;
    /* Consume even a failed slot. A reset will find it by the first or commit word/ECC. */
    offset = journal->next_slot++ * MWB_RECIPE_SLOT_BYTES;
    for (unsigned i = 0; i < length; i += sizeof word)
    {
        unsigned remaining = length - i;
        if (!flash->read(flash->context, offset + i, word) || !empty_word(word)) return MWB_STORAGE_UNAVAILABLE;
        memset(word, 0xff, sizeof word);
        memcpy(word, data + i, remaining < sizeof word ? remaining : sizeof word);
        if (!flash->write(flash->context, offset + i, word)) return MWB_STORAGE_UNAVAILABLE;
    }
    if (!read_body(flash, offset, verify, length) || memcmp(verify, data, length) ||
        !flash->read(flash->context, offset + COMMIT_OFFSET, word) || !empty_word(word)) return MWB_STORAGE_UNAVAILABLE;
    memset(word, 0xff, sizeof word);
    memcpy(word, "MWR1", 4);
    mwb_put_u32(word + 4, journal->next_slot);
    mwb_put_u32(word + 8, length);
    mwb_put_u32(word + 12, checksum(word, data, length));
    if (!flash->write(flash->context, offset + COMMIT_OFFSET, word) ||
        !flash->read(flash->context, offset + COMMIT_OFFSET, committed) || memcmp(committed, word, sizeof word))
        return MWB_STORAGE_UNAVAILABLE;
    journal->generation = journal->next_slot;
    journal->length = length;
    memcpy(journal->saved, data, length);
    return MWB_OK;
}
