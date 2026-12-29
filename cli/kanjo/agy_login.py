"""Antigravity CLI (agy) keychain login management and account switcher.

The Antigravity CLI keeps one generic password in the macOS keychain:
service: "gemini", account: "antigravity" (written by go-keyring).

Kanjo manages saved copies under:
service: "com.lanshuagent.kanjo.agy-login", account: <lowercased email>

All keychain operations go through an injectable backend.
Secrets are never passed in argv (interactive mode / stdin only),
never logged, and never included in error messages or exceptions.

Windows is opt-in (``KANJO_AGY_WINDOWS_SWITCH=1``) and uses Credential Manager:
the slot is the generic credential "gemini:antigravity", saved copies are
"com.lanshuagent.kanjo.agy-login:<lowercased email>". That layout comes from
third-party reports and has not been checked against a real agy install, so
anything that does not match it is refused instead of overwritten.
"""

from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
import os
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import time
from typing import Dict, List, Optional, Set, Tuple

from . import winsupport
from .cache import _cache_dir

SLOT_SERVICE = "gemini"
SLOT_ACCOUNT = "antigravity"
SAVED_SERVICE = "com.lanshuagent.kanjo.agy-login"
SLOT_WRITE_STATE_FILE = "agy-slot-write.json"

# Windows: go-keyring names the credential "service:account". Newer agy builds keep
# the login in "-unified" storage and ignore the slot; Kanjo only looks for that.
WINDOWS_SLOT_TARGET = "%s:%s" % (SLOT_SERVICE, SLOT_ACCOUNT)
WINDOWS_UNIFIED_TARGET = WINDOWS_SLOT_TARGET + "-unified"
WINDOWS_UNIFIED_MARKER = "antigravity-unified-session"  # in %USERPROFILE%\.gemini
WINDOWS_AGY_IMAGE = "agy.exe"

# Surfaced by `agy-account switch` / `list` JSON and localized by the app/TUI.
# Running agy processes rewrite the slot at their next token refresh, so the
# user must quit (or restart) them after switching.
_SWITCH_NOTE = (
    "running agy sessions write their own login back at their next token "
    "refresh — quit them (or restart them) after switching"
)


def _slot_write_state_path(cache_dir: Optional[str] = None) -> str:
    cdir = cache_dir or _cache_dir()
    return os.path.join(cdir, SLOT_WRITE_STATE_FILE)


def _read_slot_write_record(cache_dir: Optional[str] = None) -> Optional[dict]:
    path = _slot_write_state_path(cache_dir)
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
        if isinstance(data, dict) and "sha256" in data and "email" in data:
            return data
    except (OSError, ValueError):
        pass
    return None


def _record_slot_write(secret_bytes: bytes, email: str, cache_dir: Optional[str] = None) -> None:
    cdir = cache_dir or _cache_dir()
    try:
        os.makedirs(cdir, exist_ok=True)
    except OSError:
        pass
    digest = hashlib.sha256(secret_bytes).hexdigest()
    payload = {
        "sha256": digest,
        "email": email.strip().lower(),
        "written_at": time.time(),
    }
    path = _slot_write_state_path(cdir)
    tmp = None
    try:
        fd, tmp = tempfile.mkstemp(prefix=".agy-slot-write-", dir=cdir)
        os.chmod(tmp, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(payload, f, separators=(",", ":"))
        os.replace(tmp, path)
        try:
            os.chmod(path, 0o600)
        except OSError:
            pass
    except OSError:
        pass
    finally:
        if tmp is not None and os.path.exists(tmp):
            try:
                os.unlink(tmp)
            except OSError:
                pass


class AgyLoginError(RuntimeError):
    """A refusal; ``code`` is the JSON ``error`` value, ``fields`` go into the JSON too."""

    def __init__(self, code: str, message: str, **fields):
        super().__init__(message)
        self.code = code
        self.fields = fields


_REFUSALS = (AgyLoginError, winsupport.CredentialError)


def _failure(exc: Exception) -> dict:
    code = exc.code if isinstance(exc, AgyLoginError) else "credential_error"
    return {"status": "error", "error": code, "message": str(exc), **getattr(exc, "fields", {})}


def _error(code: str, message: str) -> Tuple[int, dict]:
    return 1, {"status": "error", "error": code, "message": message}


class KeychainBackend:
    """Interface for the OS credential store."""

    # Set where the store layout is unverified: every refusal is then decided before
    # any agy session is quit, and an unreadable process list stops the switch.
    strict = False

    def is_login(self, secret: bytes) -> bool:
        """False when ``secret`` is not something Kanjo may copy or overwrite."""
        return True

    def read_slot(self) -> Optional[bytes]:
        raise NotImplementedError

    def write_slot(self, secret: bytes) -> None:
        raise NotImplementedError

    def slot_modified_at(self) -> Optional[float]:
        raise NotImplementedError

    def read_saved(self, email: str) -> Optional[bytes]:
        raise NotImplementedError

    def write_saved(self, email: str, secret: bytes) -> None:
        raise NotImplementedError

    def delete_saved(self, email: str) -> None:
        raise NotImplementedError

    def list_saved(self) -> List[str]:
        raise NotImplementedError


# ``security -i`` reads at most this many bytes per line, newline included. It runs the
# first part of a longer line, which would store a cut-off login over the good one.
_SECURITY_LINE_MAX = 4095


# Exit status of ``security`` for errSecItemNotFound.
_SECURITY_NOT_FOUND = 44


def _escape_security_arg(val: str) -> str:
    """Escape argument for security -i interactive mode."""
    escaped = val.replace("\\", "\\\\").replace('"', '\\"')
    return f'"{escaped}"'


class SecurityKeychainBackend(KeychainBackend):
    """Real macOS keychain backend using /usr/bin/security without argv secrets."""

    def __init__(self, security_bin: str = "/usr/bin/security"):
        self.security_bin = security_bin

    def read_slot(self) -> Optional[bytes]:
        return self._read_generic_password(SLOT_SERVICE, SLOT_ACCOUNT)

    def write_slot(self, secret: bytes) -> None:
        self._write_generic_password(SLOT_SERVICE, SLOT_ACCOUNT, secret)

    def slot_modified_at(self) -> Optional[float]:
        try:
            res = subprocess.run(
                [self.security_bin, "find-generic-password", "-s", SLOT_SERVICE, "-a", SLOT_ACCOUNT],
                capture_output=True,
                text=True,
                errors="replace",
                check=False,
            )
            if res.returncode != 0:
                return None
            m = re.search(r'"mdat"[^\n]*"(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})', res.stdout)
            if m:
                dt = datetime(
                    int(m.group(1)),
                    int(m.group(2)),
                    int(m.group(3)),
                    int(m.group(4)),
                    int(m.group(5)),
                    int(m.group(6)),
                    tzinfo=timezone.utc,
                )
                return dt.timestamp()
            return None
        except Exception:
            return None

    def read_saved(self, email: str) -> Optional[bytes]:
        return self._read_generic_password(SAVED_SERVICE, email.lower())

    def write_saved(self, email: str, secret: bytes) -> None:
        self._write_generic_password(SAVED_SERVICE, email.lower(), secret)

    def delete_saved(self, email: str) -> None:
        try:
            subprocess.run(
                [self.security_bin, "delete-generic-password", "-s", SAVED_SERVICE, "-a", email.lower()],
                capture_output=True,
                check=False,
            )
        except Exception:
            pass

    def list_saved(self) -> List[str]:
        try:
            res = subprocess.run(
                [self.security_bin, "dump-keychain"],
                capture_output=True,
                text=True,
                errors="replace",
                check=False,
            )
            if res.returncode != 0:
                return []
            accounts: Set[str] = set()
            blocks = res.stdout.split("class: ")
            for block in blocks[1:]:
                # Check if service matches com.lanshuagent.kanjo.agy-login
                if f'"{SAVED_SERVICE}"' in block or f'<blob>={SAVED_SERVICE}' in block:
                    m = re.search(r'"acct"<blob>="([^"]+)"', block)
                    if m:
                        accounts.add(m.group(1).lower())
            return sorted(accounts)
        except Exception:
            return []

    def _read_generic_password(self, service: str, account: str) -> Optional[bytes]:
        try:
            res = subprocess.run(
                [self.security_bin, "find-generic-password", "-s", service, "-a", account, "-w"],
                capture_output=True,
                check=False,
            )
        except OSError:
            raise AgyLoginError("credential_error", "failed to execute keychain tool") from None
        if res.returncode == _SECURITY_NOT_FOUND:
            return None
        if res.returncode != 0:
            # Locked, or access denied. Taken for an empty slot, the login in it would be overwritten.
            raise AgyLoginError("credential_error", "cannot read the keychain; nothing was changed")
        out = res.stdout
        if out.endswith(b"\r\n"):
            out = out[:-2]
        elif out.endswith(b"\n"):
            out = out[:-1]
        return out

    def _write_generic_password(self, service: str, account: str, secret: bytes) -> None:
        try:
            val_str = secret.decode("utf-8")
        except UnicodeDecodeError:
            val_str = "\0"
        if any(char in val_str for char in "\0\r\n"):
            raise AgyLoginError(
                "unrecognized_login", "not a login format Kanjo recognizes; nothing was changed")
        cmd_line = f"add-generic-password -U -s {_escape_security_arg(service)} -a {_escape_security_arg(account)} -w {_escape_security_arg(val_str)}\n"
        stdin_data = cmd_line.encode("utf-8")
        if len(stdin_data) > _SECURITY_LINE_MAX:
            raise AgyLoginError(
                "login_too_large", "login is too long for the macOS security tool; nothing was changed")
        try:
            res = subprocess.run(
                [self.security_bin, "-i"],
                input=stdin_data,
                capture_output=True,
                check=False,
            )
        except Exception:
            # Strictly ensure secret is never included in exception message
            raise AgyLoginError("credential_error", "failed to execute keychain tool") from None
        if res.returncode != 0:
            raise AgyLoginError("credential_error", "failed to write keychain item")


def _is_login_blob(secret: bytes) -> bool:
    """UTF-8 JSON with a refresh token, small enough for one Windows credential."""
    if len(secret) > winsupport.CRED_MAX_CREDENTIAL_BLOB_SIZE:
        return False
    try:
        refresh = json.loads(secret.decode("utf-8"))["token"]["refresh_token"]
    except (ValueError, KeyError, TypeError, RecursionError):
        return False
    return isinstance(refresh, str) and bool(refresh)


class WindowsCredentialBackend(KeychainBackend):
    """Windows Credential Manager backend. Secrets stay bytes inside this process.

    UserName and Persist of the live slot are kept as agy wrote them. Any
    Credential Manager error other than "not found" raises, so a store that
    cannot be read is never taken for an empty one.
    """

    strict = True

    def is_login(self, secret: bytes) -> bool:
        return _is_login_blob(secret)

    def check_supported(self) -> None:
        """Refuse when this agy uses unified storage (never written or deleted)."""
        marker = winsupport.expanduser("~/.gemini/" + WINDOWS_UNIFIED_MARKER)
        try:
            os.lstat(marker)
            unified = True
        except OSError as exc:
            # Only "no such file or folder" (winerror 2 / 3) means there is no marker.
            if not isinstance(exc, FileNotFoundError) or getattr(exc, "winerror", None) not in (None, 2, 3):
                raise AgyLoginError(
                    "unsupported_storage",
                    "cannot tell which login storage agy uses; nothing was changed") from None
            unified = winsupport.cred_read_bytes(WINDOWS_UNIFIED_TARGET) is not None
        if unified:
            raise AgyLoginError(
                "unsupported_storage",
                "agy uses unified login storage, which Kanjo cannot switch; nothing was changed")

    def _slot(self) -> Optional[winsupport.Credential]:
        self.check_supported()
        return winsupport.cred_read_bytes(WINDOWS_SLOT_TARGET)

    def read_slot(self) -> Optional[bytes]:
        slot = self._slot()
        return slot.blob if slot else None

    def write_slot(self, secret: bytes) -> None:
        self._require_login(secret)
        slot = self._slot()
        winsupport.cred_write_bytes(
            WINDOWS_SLOT_TARGET, secret,
            slot.user_name if slot else SLOT_ACCOUNT,
            slot.persist if slot else winsupport.CRED_PERSIST_LOCAL_MACHINE)

    def slot_modified_at(self) -> Optional[float]:
        try:
            slot = self._slot()
        except _REFUSALS:
            return None
        return slot.last_written if slot else None

    def read_saved(self, email: str) -> Optional[bytes]:
        saved = winsupport.cred_read_bytes(self._saved_target(email))
        return saved.blob if saved else None

    def write_saved(self, email: str, secret: bytes) -> None:
        self._require_login(secret)
        winsupport.cred_write_bytes(self._saved_target(email), secret, email.lower())

    def delete_saved(self, email: str) -> None:
        winsupport.cred_delete_strict(self._saved_target(email))

    def list_saved(self) -> List[str]:
        prefix = SAVED_SERVICE + ":"
        return sorted({name[len(prefix):].lower()
                       for name in winsupport.cred_list_targets(prefix) if len(name) > len(prefix)})

    @staticmethod
    def _saved_target(email: str) -> str:
        return "%s:%s" % (SAVED_SERVICE, email.lower())

    def _require_login(self, secret: bytes) -> None:
        if len(secret) > winsupport.CRED_MAX_CREDENTIAL_BLOB_SIZE:
            raise AgyLoginError(
                "login_too_large", "login is larger than a Windows credential holds; nothing was changed")
        if not self.is_login(secret):
            raise AgyLoginError(
                "unrecognized_login", "not a login format Kanjo recognizes; nothing was changed")


_BACKEND: Optional[KeychainBackend] = None


def get_backend() -> Optional[KeychainBackend]:
    global _BACKEND
    if _BACKEND is not None:
        return _BACKEND
    if sys.platform == "darwin":
        return SecurityKeychainBackend()
    # A throwaway KANJO_DATA_DIR (tests, previews) must not reach the real Credential Manager.
    isolated = os.environ.get("KANJO_DATA_DIR") and not os.environ.get("KANJO_AGY_LOGIN_SYNC")
    if winsupport.agy_switch_enabled() and not isolated:
        return WindowsCredentialBackend()
    return None


def unavailable_message() -> str:
    """Why ``get_backend`` returned ``None``."""
    if winsupport.agy_switch_enabled():
        return "KANJO_DATA_DIR is set; also set KANJO_AGY_LOGIN_SYNC=1 to use Credential Manager"
    return "only supported on macOS"


def _agy_pids_windows() -> Optional[List[int]]:
    """``agy.exe`` processes that may use this user's login; ``None`` when unreadable.

    Another user's sessions are left out: Credential Manager is per user, so they
    never write this login back, and Kanjo has no business ending them.
    """
    pids = winsupport.process_ids(WINDOWS_AGY_IMAGE)
    if pids is None:
        return None
    return [pid for pid in pids if not winsupport.owned_by_another_user(pid)]


def count_running_agy() -> Optional[int]:
    """Number of running processes named exactly ``agy``.

    Uses ``pgrep -x agy`` (one PID per line), or the Windows process list for
    ``agy.exe``. Returns 0 when none are running, and ``None`` when the count
    cannot be determined (pgrep missing / error).
    Injectable for tests via patching ``kanjo.agy_login.count_running_agy``.
    """
    if winsupport.agy_switch_enabled():
        pids = _agy_pids_windows()
        return None if pids is None else len(pids)
    try:
        res = subprocess.run(
            ["pgrep", "-x", "agy"],
            capture_output=True,
            text=True,
            errors="replace",
            check=False,
        )
    except Exception:
        return None
    if res.returncode not in (0, 1):
        return None
    return len([line for line in (res.stdout or "").splitlines() if line.strip()])


def list_running_agy_pids() -> Optional[List[int]]:
    """PIDs of processes named exactly ``agy`` (None when undeterminable)."""
    if winsupport.agy_switch_enabled():
        return _agy_pids_windows()
    try:
        res = subprocess.run(
            ["pgrep", "-x", "agy"], capture_output=True, text=True,
            errors="replace", check=False,
        )
    except Exception:
        return None
    if res.returncode not in (0, 1):
        return None
    pids = []
    for line in (res.stdout or "").splitlines():
        line = line.strip()
        if line.isdigit():
            pids.append(int(line))
    return pids


def quit_running_agy(timeout: float = 8.0) -> List[int]:
    """SIGTERM every running ``agy`` and wait for them to exit.

    Returns the PIDs still alive after ``timeout`` seconds (never SIGKILLs).
    Windows has no SIGTERM: sessions are ended at once there.
    Injectable for tests via patching ``kanjo.agy_login.quit_running_agy``.
    """
    import signal

    if winsupport.agy_switch_enabled():
        return _quit_running_agy_windows(timeout)

    pids = list_running_agy_pids() or []
    for pid in pids:
        try:
            os.kill(pid, signal.SIGTERM)
        except OSError:
            pass
    deadline = time.time() + timeout
    alive = pids
    while alive and time.time() < deadline:
        time.sleep(0.2)
        alive = [p for p in (list_running_agy_pids() or []) if p in set(pids)]
    return alive


def _quit_running_agy_windows(timeout: float) -> List[int]:
    pids = _agy_pids_windows()
    if pids is None:
        raise AgyLoginError("agy_list_unavailable", "cannot list running processes; nothing was changed")
    blocked = winsupport.terminate_processes(pids, WINDOWS_AGY_IMAGE)
    if blocked:
        raise AgyLoginError(
            "agy_still_running",
            "%d agy session(s) cannot be ended from here (started as administrator, or by another user); "
            "nothing was ended or changed" % len(blocked),
            running_agy=len(pids))
    deadline = time.time() + timeout
    alive = pids
    while alive and time.time() < deadline:
        time.sleep(0.2)
        current = winsupport.process_ids(WINDOWS_AGY_IMAGE)
        # An unreadable list says nothing: keep counting them as alive.
        if current is not None:
            alive = [p for p in current if p in set(pids)]
    return alive


def _running_agy_field(running_agy: Optional[int]) -> Optional[int]:
    """Resolve the ``running_agy`` value: explicit override, else a live count."""
    if running_agy is not None:
        return running_agy
    return count_running_agy()


def set_backend(backend: Optional[KeychainBackend]) -> None:
    global _BACKEND
    _BACKEND = backend


def get_slot_owner(
    backend: KeychainBackend,
    index=None,
    slot_bytes: Optional[bytes] = None,
    cache_dir: Optional[str] = None,
) -> Optional[str]:
    """Determine the account currently in the slot.

    1. Kanjo-write hash match: if sha256(current slot bytes) equals the hash
       recorded by a Kanjo switch, owner = recorded email.
    2. Candidate slot-writing events: every ``login`` auth event and every
       ``refresh`` event, across all files, with ``mdat - 5s <= ts <= mdat + 2s``.
       The owner of such an event is the file's active email at that event.
       If the candidates agree on exactly one email, that is the owner.
    3. Keyring-launch evidence: otherwise, if a launch that *started after mdat*
       loaded the token via keyring (``via == "keyring"``), its email is the owner.
    4. If the two rules disagree, or the candidates disagree, -> None. Never guess.
    """
    if slot_bytes is None:
        slot_bytes = backend.read_slot()

    effective_cache_dir = cache_dir or getattr(index, "cache_dir", None)

    # 1. Kanjo-write hash match
    if slot_bytes:
        record = _read_slot_write_record(effective_cache_dir)
        if record:
            rec_sha = record.get("sha256")
            rec_email = record.get("email")
            if rec_sha and rec_email:
                cur_sha = hashlib.sha256(slot_bytes).hexdigest()
                if cur_sha.lower() == str(rec_sha).strip().lower():
                    return str(rec_email).strip().lower()

    mdat = backend.slot_modified_at()
    if mdat is None:
        return None

    if index is None:
        from .antigravity_accounts import get_account_index
        index = get_account_index()

    # 2. Candidate slot-writing events (logins + refreshes) near mdat.
    lo = mdat - 5.0
    hi = mdat + 2.0
    candidate_emails: Set[str] = set()
    for span in index.spans:
        for ts, email, via in getattr(span, "auth_events", []):
            if via == "login" and lo <= ts <= hi:
                candidate_emails.add(str(email).strip().lower())
        for ts in getattr(span, "refresh_events", []):
            if lo <= ts <= hi:
                em = span.active_email_at(ts)
                if em:
                    candidate_emails.add(str(em).strip().lower())

    if len(candidate_emails) > 1:
        # Candidates disagree -> unknown.
        return None
    rule_a = next(iter(candidate_emails)) if candidate_emails else None

    # 3. Keyring-launch evidence: a launch that started after mdat and loaded
    #    the token from the keychain owns whatever was in the slot.
    keyring_emails: Set[str] = set()
    for span in index.spans:
        if span.start > mdat:
            for _ts, email, via in getattr(span, "auth_events", []):
                if via == "keyring":
                    keyring_emails.add(str(email).strip().lower())
    if len(keyring_emails) > 1:
        rule_b: Optional[str] = None
    else:
        rule_b = next(iter(keyring_emails)) if keyring_emails else None

    # 4. Reconcile the two rules; never guess between disagreement.
    if rule_a is not None and rule_b is not None:
        return rule_a if rule_a == rule_b else None
    return rule_a if rule_a is not None else rule_b


def sync(
    backend: Optional[KeychainBackend] = None,
    index=None,
    cache_dir: Optional[str] = None,
) -> dict:
    """Save/refresh the slot value into that account's saved copy if owner is known."""
    backend = backend or get_backend()
    if backend is None:
        return {"status": "error", "message": unavailable_message()}
    try:
        return _sync(backend, index, cache_dir)
    except _REFUSALS as exc:
        return _failure(exc)


def _sync(backend: KeychainBackend, index, cache_dir: Optional[str]) -> dict:
    slot_bytes = backend.read_slot()
    if not slot_bytes:
        return {"status": "ok", "synced": False, "reason": "slot empty"}
    if not backend.is_login(slot_bytes):
        return {"status": "ok", "synced": False, "reason": "unrecognized login"}

    owner = get_slot_owner(backend, index, slot_bytes=slot_bytes, cache_dir=cache_dir)
    if not owner:
        return {"status": "ok", "synced": False, "reason": "slot owner unknown"}

    saved_bytes = backend.read_saved(owner)
    if saved_bytes != slot_bytes:
        for other_email in backend.list_saved():
            if other_email.lower() != owner.lower():
                if backend.read_saved(other_email) == slot_bytes:
                    return {"status": "ok", "synced": False, "reason": "slot matches another account"}
        backend.write_saved(owner, slot_bytes)
        return {"status": "ok", "synced": True, "account": owner}

    return {"status": "ok", "synced": False, "account": owner, "reason": "already up to date"}


def switch(
    email: str,
    backend: Optional[KeychainBackend] = None,
    index=None,
    cache_dir: Optional[str] = None,
    running_agy: Optional[int] = None,
    quit_running: bool = False,
) -> Tuple[int, dict]:
    """Switch active login slot to target email.

    With ``quit_running`` every running agy is asked to exit first (they would
    otherwise write their own login back at their next token refresh). If any
    refuses to exit, nothing is written.
    """
    backend = backend or get_backend()
    if backend is None:
        return 1, {"status": "error", "message": unavailable_message()}

    target = email.strip().lower()
    if not target:
        return 1, {"status": "error", "message": "email cannot be empty"}

    try:
        return _switch(target, backend, index, cache_dir, running_agy, quit_running)
    except _REFUSALS as exc:
        return 1, _failure(exc)


def _switch(
    target: str,
    backend: KeychainBackend,
    index,
    cache_dir: Optional[str],
    running_agy: Optional[int],
    quit_running: bool,
) -> Tuple[int, dict]:
    def _ok_result() -> Tuple[int, dict]:
        return 0, {
            "status": "ok",
            "account": target,
            "note": _SWITCH_NOTE,
            "running_agy": _running_agy_field(running_agy),
            **({"quit_agy": quit_count} if quit_count is not None else {}),
        }

    def _no_saved_login() -> Tuple[int, dict]:
        return 1, {
            "status": "error",
            "error": "no_saved_login",
            "message": f"no saved login for {target}",
        }

    def _refusal(slot_bytes: Optional[bytes], target_bytes: Optional[bytes]) -> Optional[Tuple[int, dict]]:
        """Why the slot must not be overwritten with the target's copy, if it must not."""
        if slot_bytes is not None and not backend.is_login(slot_bytes):
            return _error("unrecognized_login",
                          "current login is not in a format Kanjo recognizes; nothing was changed")
        if target_bytes and not backend.is_login(target_bytes):
            return _error("unrecognized_login",
                          f"saved login for {target} is not in a format Kanjo recognizes; nothing was changed")
        # if slot owner is unknown and slot is non-empty and differs from every saved copy, refuse
        if slot_bytes:
            owner = get_slot_owner(backend, index, slot_bytes=slot_bytes, cache_dir=cache_dir)
            if not owner:
                matches_any = False
                for saved_email in backend.list_saved():
                    if backend.read_saved(saved_email) == slot_bytes:
                        matches_any = True
                        break
                if not matches_any:
                    return _error("unsaved_login",
                                  "current login is not saved yet; run agy once and refresh Kanjo")
        return None

    quit_count = None
    if quit_running:
        target_bytes = backend.read_saved(target)
        if not target_bytes:
            return _no_saved_login()
        if backend.read_slot() == target_bytes:
            _record_slot_write(target_bytes, target, cache_dir=cache_dir)
            quit_count = 0
            return _ok_result()
        if backend.strict:
            # Quitting cannot be undone, so every refusal comes first.
            _sync(backend, index, cache_dir)
            refused = _refusal(backend.read_slot(), target_bytes)
            if refused:
                return refused
        before = list_running_agy_pids()
        if before is None and backend.strict:
            return _error("agy_list_unavailable", "cannot list running processes; nothing was changed")
        survivors = quit_running_agy()
        if survivors:
            ended = len(set(before or []) - set(survivors))
            result = {
                "status": "error",
                "error": "agy_still_running",
                "message": f"{len(survivors)} agy session(s) did not exit; nothing was changed",
                "running_agy": len(survivors),
            }
            # Windows ends sessions at once: say which are gone although the login stayed.
            if backend.strict and ended:
                result["message"] = (f"{ended} agy session(s) were ended but {len(survivors)} did not exit; "
                                     "the login was not switched")
                result["quit_agy"] = ended
            return 1, result
        quit_count = len(before or [])
        if not backend.strict:
            running_agy = 0

    # 1. run sync first (keeps the outgoing account's refreshed token)
    _sync(backend, index, cache_dir)

    # After step 1 sync, if slot bytes equal target's saved copy already, return ok without writing
    target_bytes = backend.read_saved(target)
    slot_bytes = backend.read_slot()
    if target_bytes and slot_bytes == target_bytes:
        _record_slot_write(target_bytes, target, cache_dir=cache_dir)
        return _ok_result()

    # 2. refuse to overwrite a login that would be lost or that Kanjo cannot read
    slot_bytes = backend.read_slot()
    refused = _refusal(slot_bytes, target_bytes)
    if refused:
        return refused

    # 3. require a saved copy for EMAIL, else error no_saved_login
    target_bytes = backend.read_saved(target)
    if not target_bytes:
        return _no_saved_login()

    # 4. write saved bytes into the slot, read back and compare; on mismatch restore
    prev_bytes = slot_bytes
    backend.write_slot(target_bytes)
    try:
        readback = backend.read_slot()
    except _REFUSALS:
        readback = None
    if readback != target_bytes:
        if prev_bytes is not None:
            backend.write_slot(prev_bytes)
        return 1, {
            "status": "error",
            "error": "verification_failed",
            "message": "read-back mismatch after writing slot; restored previous login",
        }

    _record_slot_write(target_bytes, target, cache_dir=cache_dir)

    # 5. output
    return _ok_result()


def list_accounts_login(backend: Optional[KeychainBackend] = None, index=None) -> Tuple[int, dict]:
    """List all seen and saved accounts with saved_login and current status."""
    backend = backend or get_backend()
    if backend is None:
        return 1, {"status": "error", "message": unavailable_message()}

    if index is None:
        from .antigravity_accounts import get_account_index
        index = get_account_index()

    try:
        saved_accounts = set(backend.list_saved())
    except _REFUSALS as exc:
        return 1, _failure(exc)
    log_accounts = {em for span in index.spans for em in span.emails}
    all_emails = sorted(saved_accounts.union(log_accounts))

    current_account = index.get_current_account()

    accounts = []
    for em in all_emails:
        accounts.append({
            "email": em,
            "saved_login": em in saved_accounts,
            "current": em == current_account,
        })

    return 0, {
        "status": "ok",
        "current": current_account,
        "running_agy": count_running_agy(),
        "accounts": accounts,
    }


def forget(email: str, backend: Optional[KeychainBackend] = None, cache_dir: Optional[str] = None) -> Tuple[int, dict]:
    """Remove saved login for email."""
    backend = backend or get_backend()
    if backend is None:
        return 1, {"status": "error", "message": unavailable_message()}

    target = email.strip().lower()
    try:
        backend.delete_saved(target)
    except _REFUSALS as exc:
        return 1, _failure(exc)
    try:
        record = _read_slot_write_record(cache_dir)
        if record and str(record.get("email")).strip().lower() == target:
            path = _slot_write_state_path(cache_dir)
            if os.path.exists(path):
                os.unlink(path)
    except OSError:
        pass
    return 0, {"status": "ok", "account": target, "action": "forgotten"}
