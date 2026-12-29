"""Windows robustness: BOM-prefixed user files, transient file locks, Windows UI language.

Everything here is deterministic on macOS and Linux: the Windows parts are reached
through mocks (``winsupport.is_windows``, ``ctypes.windll``, ``sys.platform``), never
through the real machine.
"""

import contextlib
import io
import json
import os
import shutil
import tempfile
import types
import unittest
from unittest import mock

from kanjo import atomic_io, cli, config, config_cmd, winsupport
from kanjo.tui import i18n

try:
    import tomllib
except ImportError:  # Python 3.9 and 3.10
    tomllib = None

BOM = "\ufeff"


class BomUserFilesTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="kanjo-bom-")
        self.addCleanup(shutil.rmtree, self.dir, True)

    def write_bytes(self, name, data):
        path = os.path.join(self.dir, name)
        with open(path, "wb") as handle:
            handle.write(data)
        return path

    def test_json_config_with_bom_loads(self):
        path = self.write_bytes(
            "attribution.json",
            b"\xef\xbb\xbf" + json.dumps({"subscriptions": {"codex": {"anchor_day": 7}}}).encode("utf-8"),
        )
        cfg = config.load(path)
        self.assertEqual(cfg.subscriptions["codex"]["anchor_day"], 7)

    def test_toml_config_with_bom_loads(self):
        path = self.write_bytes(
            "attribution.toml",
            b"\xef\xbb\xbf[subscriptions.codex]\nanchor_day = 5\n",
        )
        cfg = config.load(path)
        self.assertEqual(cfg.subscriptions["codex"]["anchor_day"], 5)

    def test_toml_subset_parser_path_accepts_bom(self):
        # The fallback parser is used on Python 3.9/3.10; the BOM must not reach it.
        with mock.patch.dict("sys.modules", {"tomllib": None}):
            data = config._parse_text(BOM + "[subscriptions.codex]\nanchor_day = 5\n", "x.toml")
        self.assertEqual(data["subscriptions"]["codex"]["anchor_day"], 5)

    def test_a_windows_path_with_single_backslashes_gets_a_usable_message(self):
        for name, text, single_quotes in (
                ("attribution.toml", 'exclude = ["C:\\Users\\me\\app"]', True),
                ("attribution.toml", 'exclude = ["\\\\server\\share"]', True),
                ("attribution.toml", 'exclude = ["~\\code"]', True),
                ("attribution.json", '{"exclude": ["D:\\dev\\app"]}', False)):
            if name.endswith(".toml") and not tomllib:
                continue  # the small parser of Python 3.9 and 3.10 has its own messages
            with self.subTest(text=text):
                with self.assertRaises(config.ConfigError) as caught:
                    config.load(self.write_bytes(name, text.encode("utf-8")))
                self.assertIn('needs two backslashes each time: "C:\\\\code\\\\app"', str(caught.exception))
                self.assertEqual("'C:\\code\\app'" in str(caught.exception), single_quotes)
        with self.assertRaises(config.ConfigError) as caught:  # another mistake: no advice about paths
            config.load(self.write_bytes("attribution.json", b'{"exclude": [}'))
        self.assertNotIn("backslash", str(caught.exception))

    def test_a_windows_path_whose_backslashes_look_like_tabs_and_newlines_still_works(self):
        toml = '''exclude = ["C:\\temp\\new", "C:\\\\ok\\\\new", 'C:\\raw\\new', "/a\\tb"]
[aliases]
"github.com/me/app" = ["D:\\repos\\new"]
[overrides]
"D:\\repos\\fresh" = "github.com/me/app"
'''
        if not tomllib:
            self.skipTest("the small parser of Python 3.9 and 3.10 leaves these escapes alone")
        cfg = config.load(self.write_bytes("attribution.toml", toml.encode("utf-8")))
        self.assertEqual(cfg.exclude, ["C:\\temp\\new", "C:\\ok\\new", "C:\\raw\\new", "/a\tb"])
        self.assertEqual(cfg.aliases, {"github.com/me/app": ["D:\\repos\\new"]})
        self.assertEqual(cfg.overrides, {"D:\\repos\\fresh": "github.com/me/app"})
        cfg = config.load(self.write_bytes("attribution.json", b'{"exclude": ["C:\\temp\\new"]}'))
        self.assertEqual(cfg.exclude, ["C:\\temp\\new"])
        path = self.write_bytes(
            "attribution.toml", b'exclude = ["~\\temp", "~/a", "\\\\nas\\temp", "\\\\\\\\nas\\\\new"]')
        with mock.patch.object(config.os.path, "expanduser", lambda p: p.replace("~", "HOME", p.startswith("~"))):
            cfg = config.load(path)
        self.assertEqual(cfg.exclude, ["HOME\\temp", "HOME/a", "\\\\nas\\temp", "\\\\nas\\new"])

    def test_overrides_with_bom_are_read(self):
        path = self.write_bytes(
            "overrides.json",
            b"\xef\xbb\xbf" + json.dumps({"subscriptions": {"codex": {"anchor_day": 9}}}).encode("utf-8"),
        )
        self.assertEqual(config.read_overrides(path)["subscriptions"]["codex"]["anchor_day"], 9)

    def test_overrides_rewrite_after_bom_read_has_no_bom(self):
        path = self.write_bytes("overrides.json", b"\xef\xbb\xbf{\"subscriptions\": {}}")
        data = config.read_overrides(path)
        config_cmd._write(path, data)
        with open(path, "rb") as handle:
            raw = handle.read()
        self.assertFalse(raw.startswith(b"\xef\xbb\xbf"))
        self.assertEqual(json.loads(raw.decode("utf-8")), data)

    def test_pricing_override_with_bom_is_read(self):
        from kanjo import pricing
        path = self.write_bytes("pricing_overrides.json", b"\xef\xbb\xbf{\"models\": {}}")
        self.assertEqual(pricing._load_json(path), {"models": {}})

    def test_bad_json_still_reports_config_error(self):
        path = self.write_bytes("overrides.json", b"\xef\xbb\xbf{not json")
        with self.assertRaises(config.ConfigError):
            config.read_overrides(path)


class ReplaceWithRetryTest(unittest.TestCase):
    def setUp(self):
        sleep = mock.patch("kanjo.atomic_io.time.sleep")
        self.sleep = sleep.start()
        self.addCleanup(sleep.stop)

    def windows(self, value):
        patch = mock.patch.object(winsupport, "is_windows", return_value=value)
        patch.start()
        self.addCleanup(patch.stop)

    def test_non_windows_is_a_plain_replace_without_retry(self):
        self.windows(False)
        with mock.patch("kanjo.atomic_io.os.replace", side_effect=PermissionError(13, "locked")) as rep:
            with self.assertRaises(PermissionError):
                atomic_io.replace_with_retry("a.tmp", "a.json")
        self.assertEqual(rep.call_count, 1)
        self.sleep.assert_not_called()

    def test_windows_retries_a_transient_lock_then_succeeds(self):
        self.windows(True)
        with mock.patch("kanjo.atomic_io.os.replace",
                        side_effect=[PermissionError(13, "locked"), PermissionError(13, "locked"), None]) as rep:
            atomic_io.replace_with_retry("a.tmp", "a.json")
        self.assertEqual(rep.call_count, 3)
        self.assertEqual(self.sleep.call_count, 2)
        rep.assert_called_with("a.tmp", "a.json")

    def test_windows_gives_up_after_the_retry_budget(self):
        self.windows(True)
        with mock.patch("kanjo.atomic_io.os.replace", side_effect=PermissionError(13, "locked")) as rep:
            with self.assertRaises(PermissionError):
                atomic_io.replace_with_retry("a.tmp", "a.json")
        self.assertEqual(rep.call_count, len(atomic_io.RETRY_DELAYS) + 1)
        self.assertEqual(self.sleep.call_count, len(atomic_io.RETRY_DELAYS))

    def test_windows_other_errors_are_not_retried(self):
        self.windows(True)
        with mock.patch("kanjo.atomic_io.os.replace", side_effect=FileNotFoundError(2, "missing")) as rep:
            with self.assertRaises(FileNotFoundError):
                atomic_io.replace_with_retry("a.tmp", "a.json")
        self.assertEqual(rep.call_count, 1)
        self.sleep.assert_not_called()


class ExportLockedOutputTest(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp(prefix="kanjo-export-lock-")
        self.addCleanup(shutil.rmtree, self.root, True)
        empty = os.path.join(self.root, "empty")
        os.mkdir(empty)
        env = mock.patch.dict(os.environ, {
            "KANJO_CONFIG_DIR": os.path.join(self.root, "config"),
            "KANJO_CACHE_DIR": os.path.join(self.root, "cache"),
            "KANJO_DATA_DIR": os.path.join(self.root, "data"),
            "KANJO_CLAUDE_CONFIG": os.path.join(self.root, "claude.json"),
            "KANJO_CLAUDE_DIR": empty,
            "KANJO_CODEX_DIR": empty,
            "KANJO_ANTIGRAVITY_DIR": empty,
        })
        env.start()
        self.addCleanup(env.stop)

    def test_locked_output_prints_one_line_and_returns_1(self):
        out_path = os.path.join(self.root, "export.json")
        out, err = io.StringIO(), io.StringIO()
        locked = PermissionError(13, "Access is denied")
        with mock.patch("kanjo.cli.replace_with_retry", side_effect=locked), \
                mock.patch("kanjo.atomic_io.time.sleep"), \
                contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = cli.main(["export", "-o", out_path, "--no-cache"])
        self.assertEqual(code, 1)
        self.assertEqual(out.getvalue(), "")
        lines = err.getvalue().splitlines()
        self.assertEqual(len(lines), 1, lines)
        self.assertTrue(lines[0].startswith("kanjo: cannot write %s: " % out_path), lines[0])
        self.assertNotIn("Traceback", err.getvalue())
        self.assertFalse(os.path.exists(out_path))
        leftovers = [name for name in os.listdir(self.root) if name.endswith(".tmp")]
        self.assertEqual(leftovers, [])


class WindowsUiLanguageTest(unittest.TestCase):
    def fake_windows(self, langid, platform="win32"):
        kernel32 = mock.Mock()
        kernel32.GetUserDefaultUILanguage.return_value = langid
        windll = types.SimpleNamespace(kernel32=kernel32)
        return mock.patch.multiple(
            "kanjo.tui.i18n",
            sys=types.SimpleNamespace(platform=platform),
        ), mock.patch("ctypes.windll", windll, create=True), kernel32

    def call_with(self, langid, platform="win32"):
        sys_patch, windll_patch, kernel32 = self.fake_windows(langid, platform)
        with sys_patch, windll_patch:
            return i18n._windows_ui_language(), kernel32

    def test_chinese_display_languages_are_zh(self):
        for langid in (0x0804, 0x0404, 0x0C04, 0x1004, 0x1404):  # zh-CN, zh-TW, zh-HK, zh-SG, zh-MO
            value, _ = self.call_with(langid)
            self.assertEqual(value, "zh", hex(langid))

    def test_other_display_languages_are_none(self):
        for langid in (0x0409, 0x0411, 0x0407, 0x040C):  # en-US, ja-JP, de-DE, fr-FR
            value, _ = self.call_with(langid)
            self.assertIsNone(value, hex(langid))

    def test_non_windows_never_calls_ctypes(self):
        sys_patch, windll_patch, kernel32 = self.fake_windows(0x0804, platform="darwin")
        with sys_patch, windll_patch:
            self.assertIsNone(i18n._windows_ui_language())
        kernel32.GetUserDefaultUILanguage.assert_not_called()

    def test_auto_uses_windows_language_before_english(self):
        with mock.patch("kanjo.tui.i18n._windows_ui_language", return_value="zh"):
            self.assertEqual(i18n.resolve_lang("auto", environ={}, app_language_value=""), "zh")

    def test_explicit_env_language_beats_windows_language(self):
        with mock.patch("kanjo.tui.i18n._windows_ui_language", return_value="zh"):
            self.assertEqual(i18n.resolve_lang("auto", environ={"LANG": "fr_FR.UTF-8"},
                                                app_language_value=""), "en")
            self.assertEqual(i18n.resolve_lang("auto", environ={"LC_ALL": "zh_CN.UTF-8"},
                                                app_language_value=""), "zh")

    def test_english_when_windows_language_is_not_chinese(self):
        with mock.patch("kanjo.tui.i18n._windows_ui_language", return_value=None):
            self.assertEqual(i18n.resolve_lang("auto", environ={}, app_language_value=""), "en")

    def test_explicit_option_ignores_windows_language(self):
        with mock.patch("kanjo.tui.i18n._windows_ui_language", return_value="zh"):
            self.assertEqual(i18n.resolve_lang("en", environ={}, app_language_value=""), "en")


if __name__ == "__main__":
    unittest.main()
