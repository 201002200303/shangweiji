"""Prepare or verify a reviewed V1 on-chip Flash profile append, entirely offline."""

import argparse
import hashlib
import json
import re
import struct
import xml.etree.ElementTree as ET
import zlib
from contextlib import suppress
from pathlib import Path

from pack_profile import crc16, pack


FLASH_BASE = 0x08000000
FLASH_SIZE = 512 * 1024
PROFILE_START = 0x08038000
PROFILE_END = 0x08040000
SLOT_SIZE = 128
BODY_SIZE = 96
FLASH_WORD = 32
UINT32_MAX = (1 << 32) - 1
AUDIT_NAME = "profile-audit.json"

HARDWARE_FIELDS = {
    "dyn_address", "dyn_decimals", "dyn_sign", "dyn_stop_bits", "can_reply_type",
    "can_id", "dac_range_mv", "dac_limit_mv", "dac_slew_mv_s", "motor_trip_cc",
    "ntc_trip_cc", "sensor_range_mnm", "coupled_max_mnm", "trip_mnm", "motor_max_mrpm",
    "motor_limit_ma", "dyn_zero_mnm", "type1_speed_range_mrad_s", "type1_phase_range_ma",
    "kp_x10", "ki_x10", "kd_x10", "bus_min_v", "bus_max_v", "bus_limit_ma",
}
PC_FIELDS = {
    "max_speed_mrpm", "max_rounds", "current_limit_ma", "ramp_mnm_per_s",
    "speed_tol_mrpm", "torque_tol_mnm", "stable_ms", "acquire_timeout_ms",
    "unload_tol_mnm", "unload_timeout_ms", "stop_timeout_ms", "sensor_range_mnm",
    "max_torque_mnm", "trip_mnm", "motor_max_age_ms", "torque_max_age_ms",
}


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def object_without_duplicates(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON field: {key}")
        result[key] = value
    return result


def parse_json(data):
    return json.loads(data.decode("utf-8-sig"), object_pairs_hook=object_without_duplicates)


def check_fields(value, required, optional=()):
    if not isinstance(value, dict):
        raise ValueError("expected a JSON object")
    actual = set(value)
    missing = sorted(required - actual)
    unknown = sorted(actual - required - set(optional))
    if missing or unknown:
        raise ValueError(f"missing fields={missing}; unknown fields={unknown}")


def review_text(value, field):
    if not isinstance(value, str) or not value.strip() or len(value) > 128 or any(ord(c) < 32 for c in value):
        raise ValueError(f"{field} must be non-blank text of up to 128 characters")
    return value.strip()


def parse_uid(words):
    if not isinstance(words, (list, tuple)) or len(words) != 3 or any(
        not isinstance(word, str) or re.fullmatch(r"(?:0[xX])?[0-9a-fA-F]{8}", word) is None for word in words
    ):
        raise ValueError("board UID must contain three eight-digit hexadecimal words in address order")
    uid = tuple(int(word, 16) for word in words)
    if all(word == 0 for word in uid) or all(word == UINT32_MAX for word in uid):
        raise ValueError("board UID is blank")
    return uid


def uid_text(uid):
    return [f"{word:08X}" for word in uid]


def read_flash(path):
    with path.open("rb") as stream:
        data = stream.read(FLASH_SIZE + 1)
    if len(data) != FLASH_SIZE:
        raise ValueError(f"{path}: expected a complete 512 KiB Flash dump starting at 0x{FLASH_BASE:08X}")
    return data


def next_slot(dump):
    blank = b"\xff" * SLOT_SIZE
    start = PROFILE_START - FLASH_BASE
    end = PROFILE_END - FLASH_BASE
    for offset in range(end - SLOT_SIZE, start - 1, -SLOT_SIZE):
        if dump[offset:offset + SLOT_SIZE] != blank:
            if offset + SLOT_SIZE == end:
                raise ValueError("profile region has no append slot after its last used slot")
            return offset + SLOT_SIZE
    return start


def decode_inner(data):
    if len(data) != 64 or data[:5] != b"MW23\x01" or data[5] not in (0, 1) or data[11] != 1:
        raise ValueError("invalid V1 MW23 profile header")
    if crc16(data[:62]) != struct.unpack_from("<H", data, 62)[0]:
        raise ValueError("inner profile CRC16 mismatch")
    fields = dict(zip(
        ("dyn_address", "dyn_decimals", "dyn_sign", "dyn_stop_bits", "can_reply_type"),
        struct.unpack_from("<BBbBB", data, 6),
    ))
    fields.update(zip(
        ("can_id", "dac_range_mv", "dac_limit_mv", "dac_slew_mv_s", "motor_trip_cc", "ntc_trip_cc"),
        struct.unpack_from("<HHHHhh", data, 12),
    ))
    fields.update(zip(
        ("sensor_range_mnm", "coupled_max_mnm", "trip_mnm", "motor_max_mrpm", "motor_limit_ma", "dyn_zero_mnm"),
        struct.unpack_from("<IIIIIi", data, 24),
    ))
    fields.update(zip(
        ("type1_speed_range_mrad_s", "type1_phase_range_ma", "kp_x10", "ki_x10", "kd_x10"),
        struct.unpack_from("<HHHHH", data, 48),
    ))
    fields.update(zip(("bus_min_v", "bus_max_v", "bus_limit_ma"), struct.unpack_from("<BBH", data, 58)))
    if pack(fields, bool(data[5]), "v1") != data:
        raise ValueError("invalid inner profile fields")
    return fields, bool(data[5])


def record_ordinal(address):
    if not PROFILE_START <= address < PROFILE_END or (address - PROFILE_START) % SLOT_SIZE:
        raise ValueError("profile slot address is out of bounds or misaligned")
    return (address - PROFILE_START) // SLOT_SIZE + 1


def make_record(address, uid, inner):
    ordinal = record_ordinal(address)
    body = struct.pack("<4sI3I", b"MWP1", ordinal, *uid) + b"\xff" * 12 + inner
    commit = struct.pack("<4sII", b"MWPC", ordinal, zlib.crc32(body)) + b"\xff" * 20
    return body, commit


def decode_record(address, uid, data):
    if len(data) != SLOT_SIZE:
        raise ValueError("invalid Flash profile slot length")
    body, commit = data[:BODY_SIZE], data[BODY_SIZE:]
    ordinal = record_ordinal(address)
    magic, seen, *record_uid = struct.unpack_from("<4sI3I", body)
    if magic != b"MWP1" or seen != ordinal or tuple(record_uid) != uid or body[20:32] != b"\xff" * 12:
        raise ValueError("Flash profile body header, identity, or padding mismatch")
    magic, seen, crc = struct.unpack_from("<4sII", commit)
    if magic != b"MWPC" or seen != ordinal or crc != zlib.crc32(body) or commit[12:] != b"\xff" * 20:
        raise ValueError("Flash profile commit ordinal, CRC32, or padding mismatch")
    return decode_inner(body[32:])


def line(address, record_type, payload):
    data = struct.pack(">BHB", len(payload), address, record_type) + payload
    return ":" + (data + bytes((-sum(data) & 0xFF,))).hex().upper()


def flash_hex(address, data):
    if address % FLASH_WORD or not data or len(data) % FLASH_WORD or (address & 0xFFFF) + len(data) > 0x10000:
        raise ValueError("Intel HEX payload must contain aligned whole flash words within one extended address")
    lines = [line(0, 4, struct.pack(">H", address >> 16))]
    for start in range(0, len(data), FLASH_WORD):
        lines.append(line((address + start) & 0xFFFF, 0, data[start:start + FLASH_WORD]))
    lines.append(line(0, 1, b""))
    return ("\n".join(lines) + "\n").encode("ascii")


def check_hex(encoded, expected_address, expected):
    address = None
    data = bytearray()
    lines = encoded.decode("ascii").splitlines()
    for number, text in enumerate(lines):
        if not text.startswith(":"):
            raise ValueError("invalid Intel HEX record prefix")
        record = bytes.fromhex(text[1:])
        if len(record) < 5 or record[0] + 5 != len(record) or sum(record) % 256:
            raise ValueError("invalid Intel HEX record length or checksum")
        offset, kind = struct.unpack_from(">HB", record, 1)
        payload = record[4:-1]
        if number == 0 and kind == 4 and offset == 0 and len(payload) == 2:
            address = int.from_bytes(payload, "big") << 16
        elif number == len(lines) - 1 and kind == 1 and offset == 0 and not payload:
            if address is not None and bytes(data) == expected:
                return
        elif number < len(lines) - 1 and kind == 0 and address is not None and len(payload) == FLASH_WORD:
            if address + offset != expected_address + len(data):
                raise ValueError("Intel HEX data outside the assigned append range")
            data.extend(payload)
        else:
            raise ValueError("unexpected Intel HEX record")
    raise ValueError("incomplete Intel HEX or profile data mismatch")


def pc_xml(pc, hardware):
    check_fields(pc, PC_FIELDS | {"approval"})
    approval = review_text(pc["approval"], "pc_profile.approval")
    for key in PC_FIELDS:
        value = pc[key]
        if type(value) is not int or not 1 <= value <= UINT32_MAX:
            raise ValueError(f"pc_profile.{key}: expected a positive unsigned 32-bit integer")
    if (
        pc["max_speed_mrpm"] > hardware["motor_max_mrpm"]
        or pc["current_limit_ma"] < 100
        or pc["current_limit_ma"] > hardware["motor_limit_ma"]
        or pc["sensor_range_mnm"] != hardware["sensor_range_mnm"]
        or pc["max_torque_mnm"] > hardware["coupled_max_mnm"]
        or not pc["max_torque_mnm"] < pc["trip_mnm"] <= hardware["trip_mnm"]
    ):
        raise ValueError("PC policy must match the sensor range and stay within the reviewed board limits")
    if (
        pc["max_rounds"] > 0x7FFFFFFF
        or pc["speed_tol_mrpm"] >= min(pc["max_speed_mrpm"], 30000)
        or pc["torque_tol_mnm"] >= 5000
        or pc["unload_tol_mnm"] > pc["torque_tol_mnm"]
        or pc["stable_ms"] >= pc["acquire_timeout_ms"]
        or pc["motor_max_age_ms"] > 50
        or pc["torque_max_age_ms"] > 160
    ):
        raise ValueError("PC tolerance, sampling age, round count or acquisition timing is incompatible with JointBench V1")
    root = ET.Element("JointBenchProfile", {"version": "1", "approval": approval})
    for name in sorted(PC_FIELDS):
        root.set(name, str(pc[name]))
    return ET.tostring(root, encoding="utf-8", xml_declaration=True) + b"\n"


def prepare(review_data, dump, arm, operator=None, confirmed_uid=None):
    review = parse_json(review_data)
    check_fields(review, {"schema", "board_uid", "dump_sha256", "review_id", "reviewed_by", "hardware_profile"},
                 ("pc_profile",))
    if type(review["schema"]) is not int or review["schema"] != 1:
        raise ValueError("unsupported review schema version")
    uid = parse_uid(review["board_uid"])
    digest = review["dump_sha256"]
    if not isinstance(digest, str) or re.fullmatch(r"[0-9a-fA-F]{64}", digest) is None or digest.lower() != sha256(dump):
        raise ValueError("prewrite Flash SHA-256 does not match the reviewed dump")
    review_id = review_text(review["review_id"], "review_id")
    reviewed_by = review_text(review["reviewed_by"], "reviewed_by")
    operator = None if operator is None else review_text(operator, "operator")
    confirmed = None if confirmed_uid is None else parse_uid(confirmed_uid)
    if arm and (operator is None or confirmed is None):
        raise ValueError("--arm requires an explicit --operator and --board-uid")
    if confirmed is not None and confirmed != uid:
        raise ValueError("explicit board UID does not match the reviewed board UID")
    hardware = review["hardware_profile"]
    check_fields(hardware, HARDWARE_FIELDS)
    inner = pack(hardware, arm, "v1")
    offset = next_slot(dump)
    address = FLASH_BASE + offset
    body, commit = make_record(address, uid, inner)
    fields, armed = decode_record(address, uid, body + commit)
    if fields != hardware or armed != arm:
        raise ValueError("generated profile differs from the reviewed fields")
    artifacts = {
        "profile-body.hex": flash_hex(address, body),
        "profile-commit.hex": flash_hex(address + BODY_SIZE, commit),
    }
    check_hex(artifacts["profile-body.hex"], address, body)
    check_hex(artifacts["profile-commit.hex"], address + BODY_SIZE, commit)
    if "pc_profile" in review:
        artifacts["jointbench-profile.xml"] = pc_xml(review["pc_profile"], hardware)
    audit = {
        "schema": 1, "board_uid": uid_text(uid), "dump_sha256": digest.lower(), "review_sha256": sha256(review_data),
        "review_id": review_id, "reviewed_by": reviewed_by, "operator": operator, "armed": armed,
        "confirmed_uid": None if confirmed is None else uid_text(confirmed),
        "address": f"0x{address:08X}", "ordinal": record_ordinal(address),
        "body_bytes": len(body), "commit_bytes": len(commit),
        "commit_crc32": f"{zlib.crc32(body):08X}", "inner_crc16": f"{crc16(inner[:62]):04X}",
        "files": {name: sha256(data) for name, data in artifacts.items()},
    }
    artifacts[AUDIT_NAME] = (json.dumps(audit, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    return artifacts, audit, offset, body, commit


def write_artifacts(directory, artifacts):
    directory.mkdir()
    created = []
    try:
        for name, data in artifacts.items():
            path = directory / name
            with path.open("xb") as stream:
                created.append(path)
                stream.write(data)
    except OSError:
        for path in reversed(created):
            with suppress(OSError):
                path.unlink()
        with suppress(OSError):
            directory.rmdir()
        raise


def verify_readback(original, observed, offset, body, commit, phase):
    expected_slot = body + (commit if phase == "committed" else b"\xff" * FLASH_WORD)
    if observed[:offset] != original[:offset] or observed[offset + SLOT_SIZE:] != original[offset + SLOT_SIZE:]:
        raise ValueError("Flash readback differs from the prewrite backup outside the assigned slot")
    if observed[offset:offset + SLOT_SIZE] != expected_slot:
        raise ValueError(f"Flash readback does not match the expected {phase} slot")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("build", help="create an exact body and commit append pair in a new output directory")
    verify = commands.add_parser("verify", help="recreate and validate the generated artifacts and optional complete readback")
    for command in (build, verify):
        command.add_argument("review", type=Path, help="reviewed UTF-8 JSON profile")
        command.add_argument("prewrite", type=Path, help="complete reviewed 512 KiB Flash dump")
        command.add_argument("output", type=Path, help="candidate artifact directory")
    build.add_argument("--arm", action="store_true", help="set authorization in the generated profile")
    build.add_argument("--operator", help="operator explicitly generating an authorized candidate")
    build.add_argument("--board-uid", nargs=3, metavar="WORD", help="three freshly verified UID words in address order")
    verify.add_argument("--readback", type=Path, help="complete 512 KiB readback dump")
    verify.add_argument("--phase", choices=("body", "committed"), help="expected contents at the assigned slot")
    args = parser.parse_args()
    try:
        review_data = args.review.read_bytes()
        dump = read_flash(args.prewrite)
        if args.command == "build":
            artifacts, audit, _, _, _ = prepare(review_data, dump, args.arm, args.operator, args.board_uid)
            write_artifacts(args.output, artifacts)
            print(f"Prepared {audit['address']} (ordinal {audit['ordinal']}, armed={audit['armed']}) in {args.output}")
            return
        if (args.readback is None) != (args.phase is None):
            raise ValueError("--readback and --phase must be supplied together")
        published = parse_json((args.output / AUDIT_NAME).read_bytes())
        if not isinstance(published, dict) or type(published.get("armed")) is not bool:
            raise ValueError("invalid profile audit manifest")
        artifacts, audit, offset, body, commit = prepare(
            review_data, dump, published["armed"], published.get("operator"), published.get("confirmed_uid")
        )
        for name, expected in artifacts.items():
            if (args.output / name).read_bytes() != expected:
                raise ValueError(f"artifact mismatch: {name}")
        if args.readback is not None:
            verify_readback(dump, read_flash(args.readback), offset, body, commit, args.phase)
        print(f"Verified {audit['address']} (ordinal {audit['ordinal']}, armed={audit['armed']})")
    except (KeyError, OSError, ValueError, struct.error) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
