"""Synthetic checks for the V1 provisioning tool. No hardware is accessed."""

import json
import struct
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path

import provision_flash_profile as tool


UID = ["12345678", "00ABCDEF", "89ABCDEF"]
FIXTURE_HARDWARE = {
    "dyn_address": 42, "dyn_decimals": 3, "dyn_sign": -1, "dyn_stop_bits": 2, "can_reply_type": 3,
    "can_id": 55, "dac_range_mv": 5000, "dac_limit_mv": 1200, "dac_slew_mv_s": 700,
    "motor_trip_cc": 5432, "ntc_trip_cc": 4321, "sensor_range_mnm": 50000, "coupled_max_mnm": 21000,
    "trip_mnm": 23000, "motor_max_mrpm": 45000, "motor_limit_ma": 950, "dyn_zero_mnm": -54,
    "type1_speed_range_mrad_s": 12345, "type1_phase_range_ma": 26543,
    "kp_x10": 175, "ki_x10": 24, "kd_x10": 6, "bus_min_v": 42, "bus_max_v": 54, "bus_limit_ma": 2130,
}
FIXTURE_PC = {
    "approval": "SYNTHETIC-TEST",
    "max_speed_mrpm": 30000, "max_rounds": 3, "current_limit_ma": 900, "ramp_mnm_per_s": 3000,
    "speed_tol_mrpm": 1000, "torque_tol_mnm": 300, "stable_ms": 200, "acquire_timeout_ms": 5000,
    "unload_tol_mnm": 200, "unload_timeout_ms": 6000, "stop_timeout_ms": 6000,
    "sensor_range_mnm": 50000, "max_torque_mnm": 19000, "trip_mnm": 22000,
    "motor_max_age_ms": 50, "torque_max_age_ms": 160,
}


def fixture(dump, **overrides):
    data = {
        "schema": 1, "board_uid": UID, "dump_sha256": tool.sha256(dump), "review_id": "SYNTHETIC-TEST",
        "reviewed_by": "Fixture", "hardware_profile": FIXTURE_HARDWARE,
    }
    data.update(overrides)
    return json.dumps(data).encode("utf-8")


def extract_hex(encoded):
    """Independent minimal unpacker for the generated fixed-format Intel HEX."""
    base = None
    output = {}
    for text in encoded.decode().splitlines():
        record = bytes.fromhex(text[1:])
        if sum(record) & 0xFF or len(record) != record[0] + 5:
            raise AssertionError("invalid Intel HEX record")
        kind, content = record[3], record[4:-1]
        if kind == 4:
            base = int.from_bytes(content, "big") << 16
        elif kind == 0:
            address = base + int.from_bytes(record[1:3], "big")
            for index, byte in enumerate(content):
                if address + index in output:
                    raise AssertionError("duplicate Intel HEX byte")
                output[address + index] = byte
        elif kind != 1:
            raise AssertionError("unexpected Intel HEX record type")
    return output


class ProvisionChecks(unittest.TestCase):
    def setUp(self):
        self.empty = b"\xff" * tool.FLASH_SIZE
        self.address = 0x08038000
        self.offset = self.address - 0x08000000

    def test_contract_and_armed_identity(self):
        outputs, manifest, offset, body, commit = tool.prepare(fixture(self.empty), self.empty, False)
        self.assertEqual(struct.unpack("<4sI3I", body[:20]), (b"MWP1", 1, 0x12345678, 0x00ABCDEF, 0x89ABCDEF))
        self.assertEqual(body[20:32], b"\xff" * 12)
        self.assertEqual(body[32:38], b"MW23\x01\x00")
        self.assertEqual(struct.unpack("<4sII", commit[:12]), (b"MWPC", 1, zlib.crc32(body)))
        self.assertEqual(commit[12:], b"\xff" * 20)
        self.assertEqual(offset, self.offset)
        self.assertFalse(manifest["armed"])
        self.assertEqual(extract_hex(outputs["profile-body.hex"]), dict(zip(range(self.address, self.address + 96), body)))
        self.assertEqual(extract_hex(outputs["profile-commit.hex"]),
                         dict(zip(range(self.address + 96, self.address + 128), commit)))
        self.assertEqual(tool.decode_record(self.address, tool.parse_uid(UID), body + commit), (FIXTURE_HARDWARE, False))
        with self.assertRaisesRegex(ValueError, "explicit"):
            tool.prepare(fixture(self.empty), self.empty, True)
        with self.assertRaisesRegex(ValueError, "UID does not match"):
            tool.prepare(fixture(self.empty), self.empty, True, "Fixture", ["01000000", UID[1], UID[2]])
        _, manifest, _, authorized_body, authorized_commit = tool.prepare(
            fixture(self.empty), self.empty, True, "Fixture", UID
        )
        self.assertTrue(manifest["armed"])
        self.assertEqual(tool.decode_record(self.address, tool.parse_uid(UID), authorized_body + authorized_commit),
                         (FIXTURE_HARDWARE, True))

    def test_partial_slots_are_skipped_and_full_region_fails(self):
        dump = bytearray(self.empty)
        dump[self.offset + 3 * 128 + 40] = 0x7F
        artifacts, audit, offset, _, _ = tool.prepare(fixture(dump), dump, False)
        self.assertEqual(offset, self.offset + 4 * 128)
        self.assertEqual(audit["ordinal"], 5)
        self.assertEqual(min(extract_hex(artifacts["profile-body.hex"])), self.address + 4 * 128)
        dump[0x40000 - 128 - 7] = 0x7F
        artifacts, audit, offset, _, _ = tool.prepare(fixture(dump), dump, False)
        self.assertEqual(offset, 0x40000 - 128)
        self.assertEqual(audit["ordinal"], 256)
        self.assertEqual(max(extract_hex(artifacts["profile-commit.hex"])), 0x0803FFFF)
        dump[0x40000 - 7] = 0x7F
        with self.assertRaisesRegex(ValueError, "no append slot"):
            tool.prepare(fixture(dump), dump, False)

    def test_crc_and_padding_are_independently_verified(self):
        _, _, _, body, commit = tool.prepare(fixture(self.empty), self.empty, False)
        record = bytearray(body + commit)
        record[54] ^= 1
        with self.assertRaisesRegex(ValueError, "CRC32"):
            tool.decode_record(self.address, tool.parse_uid(UID), record)
        struct.pack_into("<I", record, 104, zlib.crc32(record[:96]))
        with self.assertRaisesRegex(ValueError, "CRC16"):
            tool.decode_record(self.address, tool.parse_uid(UID), record)

    def test_review_keys_hash_and_pc_policy(self):
        blank = tool.parse_json(Path(tool.__file__).with_name("reviewed-profile.template.json").read_bytes())
        self.assertEqual(set(blank["hardware_profile"]), tool.HARDWARE_FIELDS)
        self.assertEqual(set(blank["pc_profile"]), tool.PC_FIELDS | {"approval"})
        self.assertTrue(all(value is None for value in blank["hardware_profile"].values()))
        self.assertTrue(all(value is None for value in blank["pc_profile"].values()))
        with self.assertRaisesRegex(ValueError, "unknown fields"):
            tool.prepare(fixture(self.empty, armed=True), self.empty, False)
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            tool.prepare(fixture(self.empty, dump_sha256="a" * 64), self.empty, False)
        with self.assertRaisesRegex(ValueError, "duplicate JSON"):
            tool.prepare(fixture(self.empty).replace(b'"schema": 1', b'"schema": 1, "schema": 1'), self.empty, False)
        with self.assertRaisesRegex(ValueError, "missing fields"):
            tool.prepare(fixture(self.empty, hardware_profile={"can_id": 1}), self.empty, False)
        output, _, _, _, _ = tool.prepare(fixture(self.empty, pc_profile=FIXTURE_PC), self.empty, False)
        xml = ET.fromstring(output["jointbench-profile.xml"])
        self.assertEqual(xml.tag, "JointBenchProfile")
        self.assertEqual(xml.attrib, dict(version="1", **{key: str(value) for key, value in FIXTURE_PC.items()}))
        with self.assertRaisesRegex(ValueError, "board limits"):
            tool.prepare(fixture(self.empty, pc_profile=dict(FIXTURE_PC, current_limit_ma=999)), self.empty, False)

    def test_cli_no_overwrite_and_both_complete_readbacks(self):
        with tempfile.TemporaryDirectory() as temp_name:
            temp = Path(temp_name)
            dump, review, output = temp / "prewrite.bin", temp / "review.json", temp / "output"
            dump.write_bytes(self.empty)
            review.write_bytes(fixture(self.empty))
            command = [sys.executable, str(Path(tool.__file__)), "build", str(review), str(dump), str(output)]
            first = subprocess.run(command, capture_output=True)
            self.assertEqual(first.returncode, 0, first.stderr.decode())
            artifact = output / "profile-body.hex"
            original = artifact.read_bytes()
            self.assertNotEqual(subprocess.run(command, capture_output=True).returncode, 0)
            self.assertEqual(artifact.read_bytes(), original)

            _, _, offset, body, commit = tool.prepare(review.read_bytes(), self.empty, False)
            readback = temp / "readback.bin"
            verify = command.copy()
            verify[2] = "verify"
            verify += ["--readback", str(readback), "--phase"]
            for phase, payload in [("body", body), ("committed", body + commit)]:
                full = self.empty[:offset] + payload + self.empty[offset + len(payload):]
                readback.write_bytes(full)
                result = subprocess.run(verify + [phase], capture_output=True)
                self.assertEqual(result.returncode, 0, result.stderr.decode())
            wrong_phase = subprocess.run(verify + ["body"], capture_output=True)
            self.assertNotEqual(wrong_phase.returncode, 0)
            self.assertIn(b"expected body slot", wrong_phase.stderr)
            readback.write_bytes(b"\x00" + full[1:])
            result = subprocess.run(verify + ["committed"], capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"outside the assigned slot", result.stderr)
            artifact.write_bytes(original.replace(b":20", b":00", 1))
            result = subprocess.run(verify + ["committed"], capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"artifact mismatch", result.stderr)


if __name__ == "__main__":
    unittest.main()
