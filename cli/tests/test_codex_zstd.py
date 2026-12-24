import os
import shutil
import struct
import sys
import tempfile
import unittest
from unittest import mock

from kanjo import zstdio
from kanjo.sources import codex
from kanjo.sources.base import ParseError

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_ROLLOUT = os.path.join(
    HERE, "fixtures", "codex", "2026", "07", "01",
    "rollout-2026-07-01T01-00-03-019f1c0c-6a90-7281-b963-a5dab473915f.jsonl",
)
BLOCK = 65536


def zstd_frame(data: bytes) -> bytes:
    """A valid zstd frame built from raw (uncompressed) blocks; no compressor needed."""
    out = bytearray(b"\x28\xb5\x2f\xfd")
    if len(data) <= 255:
        out.append(0x20)  # single segment, 1-byte content size
        out.append(len(data))
    else:
        out.append(0xA0)  # single segment, 4-byte content size
        out += struct.pack("<I", len(data))
    chunks = [data[i:i + BLOCK] for i in range(0, len(data), BLOCK)] or [b""]
    for index, chunk in enumerate(chunks):
        last = 1 if index == len(chunks) - 1 else 0
        out += ((len(chunk) << 3) | last).to_bytes(3, "little")  # block type 0 = raw
        out += chunk
    return bytes(out)


def _no_decoder():
    return mock.patch.dict(sys.modules, {"zstandard": None, "compression": None, "compression.zstd": None})


class CodexZstdDiscoveryTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.day = os.path.join(self.tmp, "2026", "07", "01")
        os.makedirs(self.day)

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def touch(self, name, data=b""):
        path = os.path.join(self.day, name)
        with open(path, "wb") as handle:
            handle.write(data)
        return path

    def test_discovers_compressed_rollouts(self):
        self.touch("rollout-old.jsonl.zst", zstd_frame(b""))
        self.touch("rollout-new.jsonl", b"{}\n")
        found = [os.path.basename(p) for p, _ in codex.discover([self.tmp])]
        self.assertEqual(found, ["rollout-new.jsonl", "rollout-old.jsonl.zst"])

    def test_plain_file_wins_over_compressed_copy(self):
        self.touch("rollout-dup.jsonl", b"{}\n")
        self.touch("rollout-dup.jsonl.zst", zstd_frame(b"{}\n"))
        found = [os.path.basename(p) for p, _ in codex.discover([self.tmp])]
        self.assertEqual(found, ["rollout-dup.jsonl"])

    def test_compressed_copy_in_other_directory_is_not_a_duplicate(self):
        other = os.path.join(self.tmp, "archived_sessions")
        os.makedirs(other)
        with open(os.path.join(other, "rollout-dup.jsonl.zst"), "wb") as handle:
            handle.write(zstd_frame(b""))
        self.touch("rollout-dup.jsonl", b"{}\n")
        found = sorted(os.path.basename(p) for p, _ in codex.discover([self.tmp]))
        self.assertEqual(found, ["rollout-dup.jsonl", "rollout-dup.jsonl.zst"])

    def test_non_rollout_zst_files_are_ignored(self):
        self.touch("other.jsonl.zst", zstd_frame(b""))
        self.assertEqual(codex.discover([self.tmp]), [])

    def test_missing_decoder_is_a_parse_error_and_other_files_still_parse(self):
        with open(FIXTURE_ROLLOUT, "rb") as handle:
            plain = handle.read()
        good = self.touch("rollout-good.jsonl", plain)
        bad = self.touch("rollout-bad.jsonl.zst", zstd_frame(plain))
        with _no_decoder(), mock.patch.object(zstdio, "zstd_executable", return_value=None):
            with self.assertRaises(ParseError) as ctx:
                codex.parse_file(bad)
            self.assertIn("no zstd decoder", str(ctx.exception))
            self.assertIn("zstandard", str(ctx.exception))
            session = codex.parse_file(good)
        self.assertGreater(len(session.messages), 0)

    def test_corrupt_compressed_file_is_a_parse_error(self):
        # Only the zstandard module reports corrupt input as an error; the zstd CLI
        # just writes nothing, so this check needs the Python decoder.
        try:
            import zstandard  # noqa: F401
        except ImportError:
            self.skipTest("needs the zstandard package to detect corrupt input")
        broken = self.touch("rollout-broken.jsonl.zst", b"not a zstd frame at all")
        with self.assertRaises(ParseError):
            codex.parse_file(broken)


@unittest.skipUnless(zstdio.zstd_available(), "no zstd decoder available")
class CodexZstdRoundTripTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_compressed_rollout_parses_like_the_plain_file(self):
        with open(FIXTURE_ROLLOUT, "rb") as handle:
            plain = handle.read()
        # Two frames back to back, as the multi-frame stream a compressor may write.
        half = len(plain) // 2
        cut = plain.rfind(b"\n", 0, half) + 1
        blob = zstd_frame(plain[:cut]) + zstd_frame(plain[cut:])
        path = os.path.join(self.tmp, "rollout-2026-07-01T01-00-03-x.jsonl.zst")
        with open(path, "wb") as handle:
            handle.write(blob)
        plain_path = os.path.join(self.tmp, "plain.jsonl")
        with open(plain_path, "wb") as handle:
            handle.write(plain)

        from_zst = codex.parse_file(path)
        from_plain = codex.parse_file(plain_path)

        self.assertEqual(from_zst.agent, "codex")
        self.assertEqual(from_zst.id, from_plain.id)
        self.assertEqual(from_zst.title, from_plain.title)
        self.assertEqual(from_zst.cwd, from_plain.cwd)
        self.assertGreater(len(from_plain.messages), 0)
        self.assertEqual(
            [(m.model, m.input, m.output, m.cache_read, m.thinking, m.key) for m in from_zst.messages],
            [(m.model, m.input, m.output, m.cache_read, m.thinking, m.key) for m in from_plain.messages],
        )

    def test_stem_strips_both_extensions_when_no_session_meta(self):
        path = os.path.join(self.tmp, "rollout-stem-test.jsonl.zst")
        with open(path, "wb") as handle:
            handle.write(zstd_frame(b""))
        session = codex.parse_file(path)
        self.assertEqual(session.id, "rollout-stem-test")
        self.assertEqual(session.messages, [])


if __name__ == "__main__":
    unittest.main()
