"""Pack a reviewed board configuration for AT24C02C address 0x00."""
import argparse
import json
import struct
from pathlib import Path


def crc16(data):
    crc = 0xFFFF
    for byte in data:
        crc ^= byte
        for _ in range(8):
            crc = (crc >> 1) ^ (0xA001 if crc & 1 else 0)
    return crc


def pack(profile, arm, board="v2"):
    def integer(name, low, high):
        value = profile[name]
        if type(value) is not int or not low <= value <= high:
            raise ValueError(f"{name}: expected integer in [{low}, {high}]")
        return value

    raw = bytearray(64)
    raw[0:4] = b"MW23"
    raw[4:6] = bytes((1, int(arm)))
    sign = integer("dyn_sign", -1, 1)
    if sign == 0:
        raise ValueError("dyn_sign must be -1 or 1")
    response_type = integer("can_reply_type", 1, 3)
    if response_type not in (1, 3):
        raise ValueError("can_reply_type must be 1 or 3")
    raw[6:11] = bytes((integer("dyn_address", 1, 247), integer("dyn_decimals", 0, 6),
                       sign & 255, integer("dyn_stop_bits", 1, 2), response_type))
    raw[11] = {"v1": 1, "v2": 0}[board]
    dac_range = integer("dac_range_mv", 5000, 10000)
    if dac_range not in (5000, 10000):
        raise ValueError("dac_range_mv must match a 5000 or 10000 mV jumper range")
    struct.pack_into("<HHHHhh", raw, 12, integer("can_id", 1, 2046), dac_range,
                     integer("dac_limit_mv", 1, dac_range), integer("dac_slew_mv_s", 1, 65535),
                     integer("motor_trip_cc", 1, 32767), integer("ntc_trip_cc", 1, 32767))
    sensor = integer("sensor_range_mnm", 2, 2147483647)
    trip = integer("trip_mnm", 2, sensor)
    struct.pack_into("<IIIIIi", raw, 24, sensor, integer("coupled_max_mnm", 1, trip - 1), trip,
                     integer("motor_max_mrpm", 1, 2147483647), integer("motor_limit_ma", 100, 6553500),
                     integer("dyn_zero_mnm", -2147483648, 2147483647))
    struct.pack_into("<HHHHH", raw, 48, integer("type1_speed_range_mrad_s", 1, 65535),
                     integer("type1_phase_range_ma", 1, 65535),
                     integer("kp_x10", 1, 65535), integer("ki_x10", 0, 65535), integer("kd_x10", 0, 10000))
    low = integer("bus_min_v", 1, 84)
    struct.pack_into("<BBH", raw, 58, low, integer("bus_max_v", low + 1, 85), integer("bus_limit_ma", 1, 65535))
    struct.pack_into("<H", raw, 62, crc16(raw[:62]))
    return raw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("json", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--board", choices=("v1", "v2"), default="v2", help="target board (default: v2)")
    parser.add_argument("--arm", action="store_true", help="set the commissioned flag for a reviewed profile")
    args = parser.parse_args()
    try:
        image = pack(json.loads(args.json.read_text(encoding="utf-8-sig")), args.arm, args.board)
        with args.output.open("xb") as output:
            output.write(image)
    except (ValueError, OSError, KeyError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
