"""Hand-written files: encodings, and the TOML reader used before Python 3.11."""

import contextlib
import io
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo import cli, config, pricing
from kanjo.config import ConfigError, parse_toml_subset

try:
    import tomllib
except ImportError:  # Python 3.9, 3.10
    tomllib = None

SAME_AS_TOMLLIB = [
    r'exclude = ["C:\\Users\\a", "b"]',
    r"exclude = ['C:\Users\a']",
    '[overrides]\n"C:\\\\code\\\\x" = "p"',
    '[overrides]\n"/a/\u9879\u76ee" = "\u9879\\t\u76ee"',
    '[aliases."a \\"b\\""]\nx = ["y"]',
    'a = "x\\"y"',
    'a = "x\\" # y" # comment',
    'a = "\\U0001F600\u00e9"',
    'exclude = ["a,b", "c]", "d#e"]',
    'exclude = [\n  "a", # one\n\n  "b",\n]\nno_network = true',
    'exclude = [\n  [1, 2.5],\n  [true]]',
    "exclude = []",
]


class TomlSubsetTest(unittest.TestCase):
    @unittest.skipIf(tomllib is None, "needs tomllib")
    def test_agrees_with_tomllib(self):
        for text in SAME_AS_TOMLLIB:
            with self.subTest(text=text):
                self.assertEqual(parse_toml_subset(text), tomllib.loads(text))

    def test_backslashes_and_other_languages(self):
        # Also on the Python versions that really use this reader.
        data = parse_toml_subset('exclude = [\n  "C:\\\\\u9879\u76ee",\n]\n[overrides]\n"C:\\\\x" = "p"')
        self.assertEqual(data, {"exclude": ["C:\\\u9879\u76ee"], "overrides": {"C:\\x": "p"}})

    def test_windows_paths_with_single_backslashes_still_load(self):
        # Not valid TOML, but these files have always worked on Python 3.9 and 3.10.
        data = parse_toml_subset('exclude = ["C:\\work\\scratch"]\n[overrides]\n"D:\\src\\app" = "p"')
        self.assertEqual(data, {"exclude": ["C:\\work\\scratch"], "overrides": {"D:\\src\\app": "p"}})

    def test_bare_date(self):
        cfg = config.from_dict(parse_toml_subset("[family]\nsince = 2026-11-09\n"))
        self.assertEqual(cfg.family_since, "2026-11-09")

    def test_mistakes_name_the_line(self):
        for text in ('x = "a', 'x = ["a" "b"]', 'x = "a" b', 'x = ["a",\n"b"', 'x = """a"""',
                     "x = [,]", "= 1", "x"):
            with self.subTest(text=text), self.assertRaisesRegex(ConfigError, "line 2"):
                parse_toml_subset("\n" + text)


class UserFileTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="kanjo-text-")
        self.addCleanup(shutil.rmtree, self.dir, True)

    def write(self, name, data):
        path = os.path.join(self.dir, name)
        with open(path, "wb") as handle:
            handle.write(data)
        return path

    def test_utf16_files_from_powershell(self):
        path = self.write("attribution.toml", 'exclude = ["/\u9879\u76ee"]\r\n'.encode("utf-16"))
        self.assertEqual(config.load(path).exclude, ["/\u9879\u76ee"])
        path = self.write("pricing_overrides.json", '{"models": {"m": {"in": 1}}}'.encode("utf-16"))
        self.assertEqual(pricing._user_overrides(path)[0], {"m": {"in": 1}})

    def test_other_encodings_are_a_config_error(self):
        path = self.write("attribution.toml", 'exclude = ["/caf\u00e9"]\n'.encode("latin-1"))
        with self.assertRaisesRegex(ConfigError, "save it again as UTF-8"):
            config.load(path)
        overrides = self.write("overrides.json", b'{"a": "\xe9"}')
        with self.assertRaisesRegex(ConfigError, "save it again as UTF-8"):
            config.read_overrides(overrides)

    def test_wrong_types_are_a_config_error(self):
        for data in ({"exclude": 7}, {"exclude": {"a": 1}},
                     {"quota_windows": {"claude": {"weekly_reset": "Mon 09:00", "weekly_window_hours": float("nan")}}},
                     {"quota_windows": {"claude": {"weekly_reset": "Mon 09:00", "weekly_window_hours": float("inf")}}}):
            with self.subTest(data=data), self.assertRaises(ConfigError):
                config.from_dict(data)

    def test_data_option_reports_a_bad_file(self):
        with mock.patch.dict(os.environ, {"KANJO_CONFIG_DIR": self.dir}):
            for path in (os.path.join(self.dir, "none.json"), self.write("x.json", b"x"), self.write("l.json", b"[]")):
                err = io.StringIO()
                with self.subTest(path=path), contextlib.redirect_stderr(err):
                    self.assertEqual(cli.main(["usage", "--once", "--data", path]), 2)
                self.assertIn("--data", err.getvalue())


if __name__ == "__main__":
    unittest.main()
