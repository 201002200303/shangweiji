#include "recipe_journal.h"
#include "bench.h"

#include <limits.h>
#include <stdio.h>
#include <stdlib.h>

#define check(condition) do { if (!(condition)) { \
    fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #condition); exit(1); \
} } while (0)

enum { MOCK_SLOTS = 4, LEN = MWB_RECIPE_HEADER - 4 };

typedef struct {
    uint8_t bytes[MOCK_SLOTS * MWB_RECIPE_SLOT_BYTES];
    unsigned writes, cut_at, damaged_word;
    int ambiguous_commit;
} mock_flash;

static int read_flash(void *context, unsigned offset, uint8_t *word)
{
    mock_flash *f = context;
    check(offset + MWB_FLASH_WORD_BYTES <= sizeof f->bytes && offset % MWB_FLASH_WORD_BYTES == 0);
    if (offset == f->damaged_word) return 0;
    memcpy(word, f->bytes + offset, MWB_FLASH_WORD_BYTES);
    return 1;
}

static int write_flash(void *context, unsigned offset, const uint8_t *word)
{
    mock_flash *f = context;
    check(offset + MWB_FLASH_WORD_BYTES <= sizeof f->bytes && offset % MWB_FLASH_WORD_BYTES == 0);
    for (unsigned i = 0; i < MWB_FLASH_WORD_BYTES; ++i) check(f->bytes[offset + i] == 0xff);
    if (f->writes++ == f->cut_at)
    {
        if (f->ambiguous_commit) memcpy(f->bytes + offset, word, MWB_FLASH_WORD_BYTES);
        else
        {
            memcpy(f->bytes + offset, word, 7);
            f->damaged_word = offset;
        }
        return 0;
    }
    memcpy(f->bytes + offset, word, MWB_FLASH_WORD_BYTES);
    return 1;
}

static void open_empty(mock_flash *f, recipe_journal *j, const recipe_flash *io)
{
    memset(f, 0, sizeof *f);
    memset(f->bytes, 0xff, sizeof f->bytes);
    f->cut_at = f->damaged_word = UINT_MAX;
    recipe_journal_open(j, io);
    check(j->length == 0 && j->next_slot == 0);
}

int main(int argc, char **argv)
{
    uint8_t a[LEN] = {MWB_RECIPE_ENDURANCE}, b[LEN] = {MWB_RECIPE_CURVE}, c[LEN] = {3};
    mock_flash f;
    recipe_journal j;
    const recipe_flash io = {&f, MOCK_SLOTS, read_flash, write_flash};
    open_empty(&f, &j, &io);
    check(recipe_journal_save(&j, a, LEN) == MWB_OK && f.writes == 4);
    check(recipe_journal_save(&j, a, LEN) == MWB_OK && f.writes == 4);
    recipe_journal_open(&j, &io);
    check(j.generation == 1 && j.length == LEN && !memcmp(j.saved, a, LEN));

    for (unsigned cut = 0; cut < 4; ++cut)
    {
        open_empty(&f, &j, &io);
        check(recipe_journal_save(&j, a, LEN) == MWB_OK);
        f.cut_at = f.writes + cut;
        check(recipe_journal_save(&j, b, LEN) == MWB_STORAGE_UNAVAILABLE);
        recipe_journal_open(&j, &io);
        check(j.generation == 1 && j.next_slot == 2 && !memcmp(j.saved, a, LEN));
        f.cut_at = UINT_MAX;
        check(recipe_journal_save(&j, c, LEN) == MWB_OK && j.generation == 3);
        recipe_journal_open(&j, &io);
        check(j.generation == 3 && !memcmp(j.saved, c, LEN));
    }

    open_empty(&f, &j, &io);
    check(recipe_journal_save(&j, a, LEN) == MWB_OK);
    f.ambiguous_commit = 1; f.cut_at = f.writes + 3;
    check(recipe_journal_save(&j, b, LEN) == MWB_STORAGE_UNAVAILABLE);
    f.cut_at = UINT_MAX;
    check(recipe_journal_save(&j, c, LEN) == MWB_OK);
    recipe_journal_open(&j, &io);
    check(j.generation == 3 && !memcmp(j.saved, c, LEN));
    /* Simulate a CRC mismatch with no hardware ECC indication. */
    f.bytes[2 * MWB_RECIPE_SLOT_BYTES + 5] ^= 1;
    recipe_journal_open(&j, &io);
    check(j.generation == 2 && j.next_slot == 3 && !memcmp(j.saved, b, LEN));
    check(recipe_journal_save(&j, a, LEN) == MWB_OK);
    check(recipe_journal_save(&j, c, LEN) == MWB_STORAGE_FULL && !memcmp(j.saved, a, LEN));
    recipe_journal_open(&j, &io);
    check(j.generation == 4 && j.next_slot == MOCK_SLOTS && !memcmp(j.saved, a, LEN));
    puts("PASS: recipe journal blank, verified readback, power loss on every flashword, ECC/CRC fallback, ambiguous ACK, full");
    {
        bench_v2_params params;
        FILE *file;
        check(argc == 2);
        file = fopen(argv[1], "rb");
        check(file != NULL);
        open_empty(&f, &j, &io);
        /* Actual v2.2.0 full Flash readback at 0x40400, third physical slot. */
        check(fread(f.bytes + 2 * MWB_RECIPE_SLOT_BYTES, 1, MWB_RECIPE_SLOT_BYTES, file) == MWB_RECIPE_SLOT_BYTES);
        check(fgetc(file) == EOF);
        fclose(file);
        recipe_journal_open(&j, &io);
        check(j.generation == 3 && j.length == 147 && bench_v2_load_params(&params, j.saved, j.length));
        check(params.dyn_decimals == 3 && params.dac_mismatch_mv == 300 && params.protect_mask == 0);
        puts("PASS: cold boot loaded archived v2.2.0 Flash slot 3, CRC verified, decimals=3 mismatch=300 mask=0 retained");
    }
    return 0;
}
