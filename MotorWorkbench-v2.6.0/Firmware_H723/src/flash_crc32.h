#ifndef MWB_FLASH_CRC32_H
#define MWB_FLASH_CRC32_H

#include <stddef.h>
#include <stdint.h>

/* Reflected IEEE CRC32. The caller supplies the initial and final XOR. */
static inline uint32_t flash_crc32_update(uint32_t crc, const uint8_t *bytes, size_t size)
{
    while (size--)
    {
        crc ^= *bytes++;
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (crc >> 1) ^ ((crc & 1) ? UINT32_C(0xedb88320) : 0);
    }
    return crc;
}

#endif
