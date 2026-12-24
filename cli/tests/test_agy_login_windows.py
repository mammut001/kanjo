"""Antigravity account switching on Windows (opt-in), against a fake advapi32.

Only the classes at the end touch the real system: a child process they start and,
only with ``KANJO_REAL_CREDMAN_TEST=1``, scratch credentials named
``kanjo-selftest:<random>`` that they delete.
"""

import ctypes
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
import uuid
from unittest import mock

from kanjo import agy_login, cli, export, winsupport
from kanjo.agy_login import AgyLoginError, WindowsCredentialBackend
from kanjo.config import Config
from tests.test_agy_login import FakeAccountIndex, _span

SLOT = "gemini:antigravity"
UNIFIED = "gemini:antigravity-unified"
SAVED = "com.lanshuagent.kanjo.agy-login:"
WRITTEN_AT = 1_800_000_000.0


def login(refresh, odd=True, **extra):
    """An agy login blob with non-ASCII text, of an odd or even byte length."""
    doc = {
        "token": {"access_token": "at-" + refresh, "token_type": "Bearer",
                  "refresh_token": refresh, "expiry": "2026-12-19T10:00:00Z"},
        "auth_method": "oauth", "id_token": "名-é-" + refresh,
    }
    doc.update(extra)
    blob = json.dumps(doc, ensure_ascii=False).encode("utf-8")
    if len(blob) % 2 != int(odd):
        blob += b" "
    return blob


def _ticks(seconds):
    return int((seconds + 11644473600) * 10_000_000)


class FakeAdvapi32:
    """The five advapi32 calls, on real CREDENTIALW structures."""

    def __init__(self):
        self.store = {}
        self.errors = {}  # "read" / "write" / "delete" / "list" -> Windows error code
        self.writes = []
        self.deletes = []
        self.last_error = 0
        self.reads = self.frees = 0
        self.corrupt_next_write = False
        self._alive = []
        for name, implementation in (("CredReadW", self._read), ("CredWriteW", self._write),
                                     ("CredDeleteW", self._delete), ("CredEnumerateW", self._list),
                                     ("CredFree", self._free)):
            # Plain functions, so argtypes / restype can be assigned like on a DLL.
            setattr(self, name, self._function(implementation))

    @staticmethod
    def _function(implementation):
        def call(*args):
            return implementation(*args)
        return call

    def put(self, target, blob, user_name="antigravity", persist=2, written=WRITTEN_AT):
        self.store[target] = {"blob": blob, "user_name": user_name, "persist": persist, "written": written}

    def _fail(self, code):
        self.last_error = code
        return 0

    def _struct(self, target):
        record = self.store[target]
        buf = ctypes.create_string_buffer(record["blob"], len(record["blob"]))
        cred = winsupport.CREDENTIALW()
        cred.Type = winsupport.CRED_TYPE_GENERIC
        cred.TargetName = target
        cred.CredentialBlobSize = len(record["blob"])
        cred.CredentialBlob = ctypes.cast(buf, ctypes.c_void_p)
        cred.Persist = record["persist"]
        cred.UserName = record["user_name"]
        ticks = _ticks(record["written"])
        cred.LastWritten.dwLowDateTime = ticks & 0xFFFFFFFF
        cred.LastWritten.dwHighDateTime = ticks >> 32
        self._alive.append((buf, cred))
        return cred

    def _read(self, target, cred_type, flags, out):
        if "read" in self.errors:
            return self._fail(self.errors["read"])
        if target not in self.store:
            return self._fail(winsupport.ERROR_NOT_FOUND)
        out._obj.contents = self._struct(target)
        self.reads += 1
        return 1

    def _write(self, pointer, flags):
        if "write" in self.errors:
            return self._fail(self.errors["write"])
        cred = pointer.contents
        blob = ctypes.string_at(cred.CredentialBlob, cred.CredentialBlobSize)
        self.writes.append(cred.TargetName)
        if self.corrupt_next_write:
            self.corrupt_next_write = False
            blob = blob[:-1]
        self.put(cred.TargetName, blob, cred.UserName, cred.Persist, time.time())
        return 1

    def _delete(self, target, cred_type, flags):
        if "delete" in self.errors:
            return self._fail(self.errors["delete"])
        if target not in self.store:
            return self._fail(winsupport.ERROR_NOT_FOUND)
        self.deletes.append(target)
        del self.store[target]
        return 1

    def _list(self, pattern, flags, count, out):
        if "list" in self.errors:
            return self._fail(self.errors["list"])
        names = [n for n in self.store if n.lower().startswith(pattern[:-1].lower())]
        if not names:
            return self._fail(winsupport.ERROR_NOT_FOUND)
        entry = ctypes.POINTER(winsupport.CREDENTIALW)
        array = (entry * len(names))(*[ctypes.pointer(self._struct(n)) for n in names])
        self._alive.append(array)
        count._obj.value = len(names)
        ctypes.c_void_p.from_address(ctypes.addressof(out._obj)).value = ctypes.addressof(array)
        self.reads += 1
        return 1

    def _free(self, pointer):
        self.frees += 1


class FakeClock:
    def __init__(self):
        self.now = WRITTEN_AT

    def time(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


class WindowsCase(unittest.TestCase):
    """Flag on, a fake Credential Manager and process list, every directory in a temp folder."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-agy-win-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.profile = os.path.join(self.tmp, "profile")
        os.makedirs(os.path.join(self.profile, ".gemini"))
        env = {"KANJO_AGY_WINDOWS_SWITCH": "1", "KANJO_AGY_LOGIN_SYNC": "1", "KANJO_NO_NETWORK": "1"}
        for name, folder in (("USERPROFILE", "profile"), ("APPDATA", "appdata"), ("LOCALAPPDATA", "local"),
                             ("KANJO_DATA_DIR", "data"), ("KANJO_CACHE_DIR", "cache"),
                             ("KANJO_CONFIG_DIR", "config")):
            env[name] = os.path.join(self.tmp, folder)
        self.fake = FakeAdvapi32()
        self.processes = []  # None: the process list cannot be read
        self.killed = []
        self.kill_works = True
        self.blocked = set()    # PIDs that may not be ended (elevated, another user's)
        self.stubborn = set()   # PIDs that survive being ended
        self.others = set()     # PIDs known to belong to another user
        self._patch(mock.patch.dict(os.environ, env))
        self._patch(mock.patch("sys.platform", "win32"))
        self._patch(mock.patch("kanjo.winsupport.is_windows", return_value=True))
        self.advapi32 = self._patch(mock.patch("kanjo.winsupport._get_advapi32", return_value=self.fake))
        self._patch(mock.patch("kanjo.winsupport._last_error", side_effect=lambda: self.fake.last_error))
        self.process_ids = self._patch(mock.patch(
            "kanjo.winsupport.process_ids",
            side_effect=lambda name: None if self.processes is None else list(self.processes)))
        self._patch(mock.patch("kanjo.winsupport.terminate_processes", side_effect=self._terminate))
        self._patch(mock.patch("kanjo.winsupport.owned_by_another_user",
                               side_effect=lambda pid: pid in self.others))
        self._patch(mock.patch("kanjo.agy_login.time", FakeClock()))

    def _patch(self, patcher):
        mocked = patcher.start()
        self.addCleanup(patcher.stop)
        return mocked

    def _terminate(self, pids, image_name):
        self.assertEqual(image_name, "agy.exe")
        refused = [pid for pid in pids if pid in self.blocked]
        if refused:
            return refused
        for pid in pids:
            self.killed.append(pid)
            if self.kill_works and pid not in self.stubborn:
                self.processes.remove(pid)
        return []


class CredentialHelperTest(WindowsCase):
    def test_blobs_come_back_byte_for_byte(self):
        blobs = [b"", b"a", b"ab", "令牌é".encode("utf-8"), bytes(range(256)), bytes(range(255))]
        for index, blob in enumerate(blobs):
            winsupport.cred_write_bytes("t%d" % index, blob, "用户-é", 3)
            read = winsupport.cred_read_bytes("t%d" % index)
            self.assertEqual(read.blob, blob)
            self.assertEqual((read.user_name, read.persist), ("用户-é", 3))
            self.assertAlmostEqual(read.last_written, time.time(), delta=60)
        self.assertEqual(self.fake.frees, self.fake.reads)

    def test_only_not_found_reads_as_absent(self):
        self.assertIsNone(winsupport.cred_read_bytes("missing"))
        for code in (5, 87, 1312):
            self.fake.errors["read"] = code
            with self.assertRaises(winsupport.CredentialError) as caught:
                winsupport.cred_read_bytes("missing")
            self.assertEqual(caught.exception.code, code)

    def test_write_delete_and_list_report_failures(self):
        self.assertEqual(winsupport.cred_list_targets("p:"), [])
        self.assertFalse(winsupport.cred_delete_strict("p:a"))
        self.fake.put("p:a", b"x")
        self.fake.put("q:b", b"x")
        self.assertEqual(winsupport.cred_list_targets("p:"), ["p:a"])
        self.assertEqual(self.fake.frees, self.fake.reads)
        self.fake.errors.update(write=5, delete=5, list=5)
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_write_bytes("p:a", b"y", None)
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_delete_strict("p:a")
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_list_targets("p:")

    def test_no_advapi32_is_an_error_not_an_absent_entry(self):
        self.advapi32.return_value = None
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_read_bytes("t")
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_list_targets("p:")

    def test_blob_limit(self):
        winsupport.cred_write_bytes("t", b"x" * 2560, None)
        with self.assertRaises(winsupport.CredentialError):
            winsupport.cred_write_bytes("t2", b"x" * 2561, None)
        self.assertEqual(self.fake.writes, ["t"])

    def test_repr_does_not_show_the_blob(self):
        self.fake.put("t", b"TOP-SECRET")
        self.assertNotIn("TOP-SECRET", repr(winsupport.cred_read_bytes("t")))


class SwitchCase(WindowsCase):
    """Alice is signed in (owner known from the logs), Bob has a saved copy."""

    def setUp(self):
        super().setUp()
        self.alice = login("alice-secret", odd=False)
        self.bob = login("bob-secret", odd=True)
        self.fake.put(SLOT, self.alice)
        self.fake.put(SAVED + "bob@example.com", self.bob, "bob@example.com")
        self.index = FakeAccountIndex(spans=[_span(
            "cli-1.log", WRITTEN_AT - 100, WRITTEN_AT + 100,
            auth_events=[(WRITTEN_AT - 99, "alice@example.com", "keyring")], refresh_events=[WRITTEN_AT])])
        self.cache = os.path.join(self.tmp, "cache")

    def switch(self, email="bob@example.com", **kwargs):
        code, result = agy_login.switch(email, index=self.index, cache_dir=self.cache, **kwargs)
        for secret in ("alice-secret", "bob-secret", "carol-secret"):
            self.assertNotIn(secret, json.dumps(result))
        return code, result

    def assertRefused(self, error, **kwargs):
        before = dict(self.fake.store.get(SLOT) or {})
        code, result = self.switch(**kwargs)
        self.assertEqual((code, result.get("error")), (1, error), result)
        self.assertEqual(self.fake.store.get(SLOT) or {}, before)
        self.assertNotIn(SLOT, self.fake.writes)
        self.assertEqual(self.killed, [])


class WindowsSwitchTest(SwitchCase):
    def test_switch_writes_exact_bytes_and_keeps_user_name_and_persist(self):
        self.fake.put(SLOT, self.alice, "antigravity-é", 3)
        code, result = self.switch()
        self.assertEqual((code, result["status"], result["running_agy"]), (0, "ok", 0), result)
        slot = self.fake.store[SLOT]
        self.assertEqual((slot["blob"], slot["user_name"], slot["persist"]), (self.bob, "antigravity-é", 3))
        saved = self.fake.store[SAVED + "alice@example.com"]
        self.assertEqual((saved["blob"], saved["user_name"], saved["persist"]),
                         (self.alice, "alice@example.com", 2))
        self.assertEqual(self.fake.deletes, [])
        self.assertEqual(self.fake.frees, self.fake.reads)

    def test_odd_and_even_logins_switch_back_and_forth(self):
        self.assertEqual(self.switch()[0], 0)
        self.assertEqual(self.switch("alice@example.com")[0], 0)
        self.assertEqual(self.fake.store[SLOT]["blob"], self.alice)

    def test_empty_slot_gets_the_reported_user_name_and_local_machine(self):
        del self.fake.store[SLOT]
        self.assertEqual(self.switch()[0], 0)
        slot = self.fake.store[SLOT]
        self.assertEqual((slot["blob"], slot["user_name"], slot["persist"]), (self.bob, "antigravity", 2))

    def test_unified_marker_refuses(self):
        open(os.path.join(self.profile, ".gemini", "antigravity-unified-session"), "w").close()
        self.assertRefused("unsupported_storage")
        self.processes = [41]
        self.assertRefused("unsupported_storage", quit_running=True)
        self.assertEqual(agy_login.sync(index=self.index)["error"], "unsupported_storage")
        self.assertIsNone(WindowsCredentialBackend().slot_modified_at())
        self.assertEqual(self.fake.writes, [])

    def test_unified_credential_refuses_and_is_never_touched(self):
        self.fake.put(UNIFIED, login("carol-secret"))
        unified = dict(self.fake.store[UNIFIED])
        self.assertRefused("unsupported_storage")
        self.assertEqual(self.fake.store[UNIFIED], unified)
        self.assertEqual((self.fake.writes, self.fake.deletes), ([], []))

    def test_marker_that_cannot_be_checked_refuses(self):
        with mock.patch("kanjo.agy_login.os.lstat", side_effect=PermissionError("denied")):
            self.assertRefused("unsupported_storage")

    def test_slot_that_is_not_a_login_is_never_overwritten(self):
        for junk in (b"", b"go-keyring-base64:eyJ9", b"[1]", b'{"token":"x"}', b'{"token":{"access_token":"a"}}',
                     self.alice.decode("utf-8").encode("utf-16-le")):
            with self.subTest(junk=junk[:20]):
                self.fake.put(SLOT, junk)
                self.assertRefused("unrecognized_login")
                self.processes = [41]
                self.assertRefused("unrecognized_login", quit_running=True)
                self.processes = []
                self.assertFalse(agy_login.sync(index=self.index)["synced"])
        self.assertEqual(self.fake.writes, [])

    def test_saved_copy_that_is_not_a_login_is_never_written(self):
        self.fake.put(SAVED + "bob@example.com", b'{"token":{"refresh_token":""}}')
        self.assertRefused("unrecognized_login")
        self.processes = [41]
        self.assertRefused("unrecognized_login", quit_running=True)

    def test_backend_refuses_what_is_not_a_login_or_too_large(self):
        backend = WindowsCredentialBackend()
        large = login("alice-secret", padding="x" * 2560)
        for write in (backend.write_slot, lambda secret: backend.write_saved("a@example.com", secret)):
            with self.assertRaises(AgyLoginError) as caught:
                write(large)
            self.assertEqual(caught.exception.code, "login_too_large")
            with self.assertRaises(AgyLoginError) as caught:
                write(b"not json")
            self.assertEqual(caught.exception.code, "unrecognized_login")
        self.assertEqual(self.fake.writes, [])

    def test_unknown_owner_without_a_saved_match_is_not_overwritten(self):
        self.fake.put(SLOT, login("carol-secret"))
        self.index = FakeAccountIndex()
        self.assertRefused("unsaved_login")

    def test_read_error_is_not_an_empty_slot(self):
        self.fake.errors["read"] = 5
        self.assertRefused("credential_error")
        self.assertEqual(self.fake.writes, [])

    def test_failing_to_save_the_outgoing_login_stops_the_switch(self):
        self.fake.errors["write"] = 5
        self.assertRefused("credential_error")

    def test_read_back_mismatch_restores_the_previous_login(self):
        self.fake.put(SAVED + "alice@example.com", self.alice, "alice@example.com")
        self.fake.corrupt_next_write = True
        code, result = self.switch()
        self.assertEqual((code, result["error"]), (1, "verification_failed"))
        self.assertEqual(self.fake.store[SLOT]["blob"], self.alice)

    def test_list_and_forget(self):
        with mock.patch("kanjo.antigravity_accounts.get_account_index", return_value=self.index):
            code, result = agy_login.list_accounts_login()
            self.assertEqual(code, 0)
            self.assertEqual([(a["email"], a["saved_login"]) for a in result["accounts"]],
                             [("alice@example.com", False), ("bob@example.com", True)])
            self.fake.errors["list"] = 5
            self.assertEqual(agy_login.list_accounts_login()[1]["error"], "credential_error")
        self.fake.errors = {"delete": 5}
        self.assertEqual(agy_login.forget("bob@example.com", cache_dir=self.cache)[1]["error"],
                         "credential_error")
        self.fake.errors = {}
        self.assertEqual(agy_login.forget("bob@example.com", cache_dir=self.cache)[0], 0)
        self.assertEqual(self.fake.deletes, [SAVED + "bob@example.com"])

    def test_cli_switch_json(self):
        self.processes = [41]
        out = io.StringIO()
        with mock.patch("kanjo.antigravity_accounts.get_account_index", return_value=self.index), \
             mock.patch("sys.stdout", out):
            code = cli.main(["agy-account", "switch", "bob@example.com", "--json", "--quit-running"])
        result = json.loads(out.getvalue())
        self.assertEqual(code, 0, result)
        self.assertEqual((result["status"], result["account"], result["quit_agy"], result["running_agy"]),
                         ("ok", "bob@example.com", 1, 0))
        self.assertEqual(self.fake.store[SLOT]["blob"], self.bob)

    def test_export_fingerprint_follows_saved_logins(self):
        def fingerprint():
            return export.source_fingerprint(dirs={"antigravity": []}, config=Config())

        first = fingerprint()
        self.fake.put(SAVED + "carol@example.com", login("carol-secret"))
        self.assertNotEqual(fingerprint(), first)


class WindowsAgyProcessTest(SwitchCase):
    def test_quit_running_ends_agy_then_switches(self):
        self.processes = [41, 42]
        code, result = self.switch(quit_running=True)
        self.assertEqual(code, 0, result)
        self.assertEqual(self.killed, [41, 42])
        self.assertEqual((result["quit_agy"], result["running_agy"]), (2, 0))

    def test_survivors_block_the_switch(self):
        self.processes = [41]
        self.kill_works = False
        code, result = self.switch(quit_running=True)
        self.assertEqual((code, result["error"], result["running_agy"]), (1, "agy_still_running", 1))
        self.assertNotIn("quit_agy", result)
        self.assertEqual(self.fake.store[SLOT]["blob"], self.alice)

    def test_a_session_that_may_not_be_ended_leaves_every_session_running(self):
        self.processes = [41, 42]
        self.blocked = {42}
        code, result = self.switch(quit_running=True)
        self.assertEqual((code, result["error"], result["running_agy"]), (1, "agy_still_running", 2), result)
        self.assertIn("nothing was ended or changed", result["message"])
        self.assertNotIn("quit_agy", result)
        self.assertEqual((self.killed, self.processes), ([], [41, 42]))
        self.assertEqual(self.fake.store[SLOT]["blob"], self.alice)

    def test_sessions_already_ended_are_reported_when_another_survives(self):
        self.processes = [41, 42]
        self.stubborn = {42}
        code, result = self.switch(quit_running=True)
        self.assertEqual((code, result["error"], result["running_agy"], result["quit_agy"]),
                         (1, "agy_still_running", 1, 1), result)
        self.assertIn("the login was not switched", result["message"])
        self.assertNotIn("nothing was changed", result["message"])
        self.assertEqual(self.fake.store[SLOT]["blob"], self.alice)

    def test_another_users_sessions_are_neither_counted_nor_ended(self):
        self.processes = [41, 43]
        self.others = {43}
        self.assertEqual(agy_login.count_running_agy(), 1)
        self.assertEqual(agy_login.list_running_agy_pids(), [41])
        code, result = self.switch(quit_running=True)
        self.assertEqual((code, result["quit_agy"], result["running_agy"]), (0, 1, 0), result)
        self.assertEqual((self.killed, self.processes), ([41], [43]))

    def test_unreadable_process_list_is_not_zero_and_nothing_is_quit(self):
        self.processes = None
        self.assertIsNone(agy_login.count_running_agy())
        self.assertIsNone(agy_login.list_running_agy_pids())
        with self.assertRaises(AgyLoginError):
            agy_login.quit_running_agy()
        self.assertRefused("agy_list_unavailable", quit_running=True)
        code, result = self.switch()
        self.assertEqual(code, 0)
        self.assertIsNone(result["running_agy"])

    def test_list_turning_unreadable_while_quitting_counts_as_alive(self):
        self.process_ids.side_effect = [[41]] + [None] * 100
        self.kill_works = False
        self.assertEqual(agy_login.quit_running_agy(), [41])

    def test_nothing_is_quit_when_the_switch_would_be_refused(self):
        self.fake.put(SLOT, login("carol-secret"))
        self.index = FakeAccountIndex()
        self.processes = [41]
        self.assertRefused("unsaved_login", quit_running=True)


class OffByDefaultTest(WindowsCase):
    def test_flag_off_never_reads_or_writes_a_credential(self):
        for value in (None, "", "0", "true"):
            with self.subTest(value=value):
                if value is None:
                    del os.environ["KANJO_AGY_WINDOWS_SWITCH"]
                else:
                    os.environ["KANJO_AGY_WINDOWS_SWITCH"] = value
                self.assertIsNone(agy_login.get_backend())
                for argv in (["list"], ["sync"], ["switch", "bob@example.com", "--quit-running"],
                             ["forget", "bob@example.com"]):
                    out = io.StringIO()
                    with mock.patch("sys.stdout", out):
                        self.assertEqual(cli.main(["agy-account"] + argv + ["--json"]), 1)
                    self.assertEqual(json.loads(out.getvalue()),
                                     {"status": "error", "message": "only supported on macOS"})
                export.source_fingerprint(dirs={"antigravity": []}, config=Config())
        self.advapi32.assert_not_called()
        self.process_ids.assert_not_called()

    def test_flag_off_keeps_the_pgrep_count(self):
        del os.environ["KANJO_AGY_WINDOWS_SWITCH"]
        with mock.patch("subprocess.run", side_effect=OSError("no pgrep")):
            self.assertIsNone(agy_login.count_running_agy())
        self.process_ids.assert_not_called()

    def test_throwaway_data_dir_stays_off_the_real_store(self):
        del os.environ["KANJO_AGY_LOGIN_SYNC"]
        self.assertIsNone(agy_login.get_backend())
        self.assertIn("KANJO_AGY_LOGIN_SYNC", agy_login.switch("bob@example.com")[1]["message"])
        self.advapi32.assert_not_called()

    def test_export_syncs_only_when_opted_in(self):
        class Stop(Exception):
            pass

        def synced():
            with mock.patch("kanjo.agy_login.sync") as sync, \
                 mock.patch("kanjo.export.scan", side_effect=Stop):
                with self.assertRaises(Stop):
                    export.build_export()
            return sync.called

        self.assertTrue(synced())
        del os.environ["KANJO_AGY_LOGIN_SYNC"]
        self.assertFalse(synced())
        os.environ["KANJO_AGY_LOGIN_SYNC"] = "1"
        del os.environ["KANJO_AGY_WINDOWS_SWITCH"]
        self.assertFalse(synced())


class FakeKernel32:
    """The toolhelp snapshot calls over a fixed list of image names (PIDs count from 1)."""

    def __init__(self, names, snapshot=7, end_error=winsupport.ERROR_NO_MORE_FILES):
        self.names = names
        self.last_error = 0
        position = [0]

        def step(handle, out):
            if position[0] >= len(names):
                self.last_error = end_error
                return 0
            out._obj.th32ProcessID = position[0] + 1
            out._obj.szExeFile = names[position[0]]
            position[0] += 1
            return 1

        self.CreateToolhelp32Snapshot = lambda flags, pid: snapshot
        self.Process32FirstW = lambda handle, out: step(handle, out)
        self.Process32NextW = lambda handle, out: step(handle, out)
        self.CloseHandle = lambda handle: 1


class TerminateAllOrNoneTest(unittest.TestCase):
    """``terminate_processes`` over a fake kernel32: ``images`` maps a PID to its program."""

    def terminate(self, images, denied=(), listed=None):
        ended, closed = [], []

        def image_of(handle, flags, buf, size):
            buf.value = "C:\\tools\\" + images[handle]
            return 1

        kernel32 = mock.Mock()
        kernel32.OpenProcess = lambda access, inherit, pid: 0 if pid in denied else pid
        kernel32.QueryFullProcessImageNameW = image_of
        kernel32.TerminateProcess = lambda handle, code: ended.append(handle) or 1
        kernel32.CloseHandle = lambda handle: closed.append(handle) or 1
        with mock.patch("kanjo.winsupport._get_kernel32", return_value=kernel32), \
             mock.patch("kanjo.winsupport.process_ids", return_value=listed):
            blocked = winsupport.terminate_processes(sorted(images), "agy.exe")
        self.assertEqual(sorted(closed), [pid for pid in sorted(images) if pid not in denied])
        return blocked, ended

    def test_nothing_is_ended_when_one_cannot_be_opened(self):
        images = {41: "agy.exe", 42: "agy.exe", 43: "agy.exe"}
        self.assertEqual(self.terminate(images, denied={42}, listed=[41, 42, 43]), ([42], []))
        # An unreadable list cannot show that it is gone.
        self.assertEqual(self.terminate(images, denied={42}, listed=None), ([42], []))

    def test_one_that_already_exited_is_not_in_the_way(self):
        images = {41: "agy.exe", 42: "agy.exe"}
        self.assertEqual(self.terminate(images, denied={42}, listed=[41]), ([], [41]))

    def test_a_reused_pid_is_left_alone(self):
        self.assertEqual(self.terminate({41: "Agy.EXE", 42: "notepad.exe"}), ([], [41]))

    def test_without_kernel32_everything_counts_as_blocked(self):
        with mock.patch("kanjo.winsupport._get_kernel32", return_value=None):
            self.assertEqual(winsupport.terminate_processes([41], "agy.exe"), [41])


class ProcessListTest(unittest.TestCase):
    def process_ids(self, kernel32):
        with mock.patch("kanjo.winsupport._get_kernel32", return_value=kernel32), \
             mock.patch("kanjo.winsupport._last_error", side_effect=lambda: kernel32.last_error):
            return winsupport.process_ids("agy.exe")

    def test_matches_the_image_name_only(self):
        self.assertEqual(self.process_ids(FakeKernel32(["System", "Agy.EXE", "agy.exe.bak", "agy.exe"])), [2, 4])
        self.assertEqual(self.process_ids(FakeKernel32(["System"])), [])

    def test_a_list_that_cannot_be_read_is_none_not_empty(self):
        self.assertIsNone(self.process_ids(FakeKernel32(["agy.exe"], snapshot=ctypes.c_void_p(-1).value)))
        self.assertIsNone(self.process_ids(FakeKernel32([], end_error=5)))
        self.assertIsNone(self.process_ids(FakeKernel32(["agy.exe"], end_error=5)))
        with mock.patch("kanjo.winsupport._get_kernel32", return_value=None):
            self.assertIsNone(winsupport.process_ids("agy.exe"))


@unittest.skipUnless(os.name == "nt" and os.environ.get("KANJO_REAL_CREDMAN_TEST") == "1",
                     "writes to the real Windows Credential Manager; opt in with KANJO_REAL_CREDMAN_TEST=1")
class RealCredentialManagerTest(unittest.TestCase):
    """The real advapi32, on scratch entries only. Never part of a normal run."""

    def setUp(self):
        self.prefix = "kanjo-selftest:%s:" % uuid.uuid4().hex
        # Belt and braces: no call in this class may name anything but a scratch entry.
        for name in ("cred_read_bytes", "cred_write_bytes", "cred_delete_strict", "cred_list_targets"):
            patcher = mock.patch.object(winsupport, name, self._scratch_only(getattr(winsupport, name)))
            patcher.start()
            self.addCleanup(patcher.stop)

    def _scratch_only(self, function):
        def guarded(target, *args):
            if not target.startswith(self.prefix):
                raise AssertionError("not a scratch credential")
            return function(target, *args)
        return guarded

    def _write(self, target, blob, user_name, persist=1):  # 1: gone at sign-out
        self.addCleanup(self._remove, target)
        try:
            winsupport.cred_write_bytes(target, blob, user_name, persist)
        except winsupport.CredentialError as exc:
            if exc.code == 1312:  # no logon session to keep credentials in
                self.skipTest("Credential Manager is unavailable in this session")
            raise

    def _remove(self, target):
        try:
            winsupport.cred_delete_strict(target)
        except winsupport.CredentialError:
            pass

    def test_round_trip(self):
        target = self.prefix + "one"
        blob = "令牌é".encode("utf-8") + b"\x00\xff"
        self.assertEqual(len(blob) % 2, 0)
        for payload in (blob, blob + b"!"):
            self._write(target, payload, "kanjo-selftest-ü")
            read = winsupport.cred_read_bytes(target)
            self.assertEqual((read.blob, read.user_name, read.persist), (payload, "kanjo-selftest-ü", 1))
            self.assertAlmostEqual(read.last_written, time.time(), delta=300)
        self.assertEqual(winsupport.cred_list_targets(self.prefix), [target])
        self.assertTrue(winsupport.cred_delete_strict(target))
        self.assertIsNone(winsupport.cred_read_bytes(target))
        self.assertFalse(winsupport.cred_delete_strict(target))
        self.assertEqual(winsupport.cred_list_targets(self.prefix), [])

    def test_switch_on_scratch_entries(self):
        tmp = tempfile.mkdtemp(prefix="kanjo-agy-real-")
        self.addCleanup(shutil.rmtree, tmp, True)
        slot, saved = self.prefix + "slot", self.prefix + "saved"
        for name, value in (("WINDOWS_SLOT_TARGET", slot), ("WINDOWS_UNIFIED_TARGET", self.prefix + "unified"),
                            ("SAVED_SERVICE", saved)):
            patcher = mock.patch.object(agy_login, name, value)
            patcher.start()
            self.addCleanup(patcher.stop)
        alice, bob = login("alice-secret", odd=False), login("bob-secret", odd=True)
        self._write(slot, alice, "antigravity")
        self._write(saved + ":alice@example.com", alice, "alice@example.com")
        self._write(saved + ":bob@example.com", bob, "bob@example.com")
        with mock.patch.dict(os.environ, {"USERPROFILE": tmp}):
            code, result = agy_login.switch("bob@example.com", WindowsCredentialBackend(),
                                            FakeAccountIndex(), cache_dir=tmp, running_agy=0)
        self.assertEqual(code, 0, result)
        read = winsupport.cred_read_bytes(slot)
        self.assertEqual((read.blob, read.user_name, read.persist), (bob, "antigravity", 1))


@unittest.skipUnless(os.name == "nt", "needs the Windows process list")
class RealProcessTest(unittest.TestCase):
    def test_lists_and_ends_only_the_named_image(self):
        image = os.path.basename(sys.executable)
        child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"],
                                 creationflags=subprocess.CREATE_NO_WINDOW)
        self.addCleanup(child.wait, 10)
        self.addCleanup(child.kill)
        self.assertIn(child.pid, winsupport.process_ids(image.upper()))
        # The owner is really read, and it is this user.
        self.assertIsNotNone(winsupport.process_user(child.pid))
        self.assertEqual(winsupport.process_user(child.pid), winsupport.process_user(os.getpid()))
        self.assertFalse(winsupport.owned_by_another_user(child.pid))
        self.assertEqual(winsupport.terminate_processes([child.pid], "agy.exe"), [])  # not agy: left alone
        self.assertIsNone(child.poll())
        self.assertEqual(winsupport.terminate_processes([child.pid], image), [])
        child.wait(10)


if __name__ == "__main__":
    unittest.main()
