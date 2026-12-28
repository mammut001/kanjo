"""TLS trust for Kanjo's outbound HTTPS calls.

A python.org build of Python on macOS ships an OpenSSL with no CA bundle until
"Install Certificates.command" is run, so the default context cannot verify
public servers. On macOS this module also trusts the system root certificates
(exported read-only from Apple's SystemRootCertificates keychain, cached in the
Kanjo cache dir for 7 days) and ``/etc/ssl/cert.pem``.

Windows stores only some of the root certificates it trusts and downloads another one the
first time one of its own programs meets it. OpenSSL reads the stored ones and cannot ask
for more, so on a new PC a server can be trusted by every browser and still fail here.
``open_url`` then lets Windows check that server and tries once more.

Verification is never disabled; every extra step is best-effort.
"""

from __future__ import annotations

import copy
import os
import ssl
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from typing import Optional, Set

from .atomic_io import replace_with_retry

_SECURITY = "/usr/bin/security"
_SYSTEM_ROOTS_KEYCHAIN = "/System/Library/Keychains/SystemRootCertificates.keychain"
_LOCAL_CA_BUNDLE = "/etc/ssl/cert.pem"
_ROOTS_CACHE_NAME = "macos-system-roots.pem"
_ROOTS_MAX_AGE = 7 * 24 * 3600.0
_SECURITY_TIMEOUT = 10

# OpenSSL's codes for "the chain ends at a root I do not have".
_UNKNOWN_ROOT = (2, 19, 20, 21)

# Seconds Windows gets to answer; downloading a root certificate takes one or two.
_WINDOWS_TIMEOUT = 10

_context: Optional[ssl.SSLContext] = None
# Servers Windows was already asked about in this run.
_asked_windows: Set[str] = set()


def ssl_context() -> ssl.SSLContext:
    """Return the process-wide verifying TLS context (built once)."""
    global _context
    if _context is None:
        _context = _build_context()
    return _context


def open_url(request, timeout: float, context: ssl.SSLContext):
    """``urllib.request.urlopen``; on Windows it gets one more try after an unknown root."""
    again = copy.copy(request)  # urlopen rewrites the one it gets when there is a proxy
    try:
        return urllib.request.urlopen(request, timeout=timeout, context=context)
    except urllib.error.URLError as exc:
        # The handshake failed, so nothing was sent yet and sending again is safe. After a
        # redirect that is not true any more: the first server already has the request.
        if (not _unknown_root(exc) or hasattr(request, "redirect_dict")
                or not _windows_added_root(request, timeout)):
            raise
    return urllib.request.urlopen(again, timeout=timeout, context=ssl_context())


def _unknown_root(exc: BaseException) -> bool:
    return getattr(getattr(exc, "reason", None), "verify_code", None) in _UNKNOWN_ROOT


def _windows_added_root(request, timeout: float) -> bool:
    """Whether Windows trusts the server of ``request``. If it does, its root certificate is
    stored now and the next ``ssl_context()`` contains it."""
    global _context
    if not _on_windows():
        return False
    parts = urllib.parse.urlsplit(getattr(request, "full_url", request))
    server = parts.netloc.rpartition("@")[2]
    if parts.scheme != "https" or server in _asked_windows or _environment_proxy(server):
        return False
    _asked_windows.add(server)
    trusted = []

    def ask() -> None:
        try:
            trusted.append(_windows_opens("https://%s/" % server, limit))
        except Exception:
            pass

    # WinINet's timeouts count per step and per address, so the thread is what keeps the limit.
    limit = min(timeout, _WINDOWS_TIMEOUT)
    thread = threading.Thread(target=ask, daemon=True)
    thread.start()
    thread.join(limit)
    if trusted != [True]:
        return False
    _context = None
    return True


def _environment_proxy(server: str) -> bool:
    """Whether ``HTTPS_PROXY`` applies to ``server``. Windows' own programs do not know that
    variable and would connect around the proxy."""
    return ("https" in urllib.request.getproxies_environment()
            and not urllib.request.proxy_bypass_environment(server))


def _windows_opens(url: str, timeout: float) -> bool:
    """Open ``url`` with Windows' own HTTP client: it verifies the certificate as browsers do
    and uses the system proxy. The request carries no credentials, cookies or usage data."""
    import ctypes
    from ctypes import wintypes

    wininet = ctypes.WinDLL("wininet", use_last_error=True)
    handle = ctypes.c_void_p
    wininet.InternetOpenW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.LPCWSTR,
                                      wintypes.LPCWSTR, wintypes.DWORD]
    wininet.InternetOpenW.restype = handle
    wininet.InternetSetOptionW.argtypes = [handle, wintypes.DWORD, ctypes.c_void_p, wintypes.DWORD]
    wininet.InternetOpenUrlW.argtypes = [handle, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
                                         wintypes.DWORD, ctypes.c_void_p]
    wininet.InternetOpenUrlW.restype = handle
    wininet.InternetCloseHandle.argtypes = [handle]

    # RELOAD | NO_CACHE_WRITE | NO_AUTO_REDIRECT | NO_COOKIES | NO_AUTH | NO_UI
    flags = 0x80000000 | 0x04000000 | 0x00200000 | 0x00080000 | 0x00040000 | 0x00000200
    session = wininet.InternetOpenW("Kanjo", 0, None, None, 0)  # 0: the system's proxy settings
    if not session:
        return False
    try:
        limit = wintypes.DWORD(int(timeout * 1000))
        for option in (2, 5, 6):  # connect, send and receive timeouts
            wininet.InternetSetOptionW(session, option, ctypes.byref(limit), ctypes.sizeof(limit))
        page = wininet.InternetOpenUrlW(session, url, None, 0, flags, None)
        if not page:
            return False
        wininet.InternetCloseHandle(page)
        return True
    finally:
        wininet.InternetCloseHandle(session)


def _on_windows() -> bool:
    return sys.platform == "win32"


def _on_macos() -> bool:
    return sys.platform == "darwin"


def _python_org_build() -> bool:
    prefixes = ("/Library/Frameworks/Python.framework/",)
    return any(sys.executable.startswith(p) or sys.prefix.startswith(p) for p in prefixes)


def _build_context() -> ssl.SSLContext:
    ctx = ssl.create_default_context()
    if not _on_macos():
        return ctx  # Windows and Linux already use the system store (see open_url for Windows)
    for step in (_load_local_bundle, _load_system_roots, _load_certifi):
        try:
            step(ctx)
        except Exception:
            pass  # best-effort: keep whatever loaded so far
    return ctx


def _load_local_bundle(ctx: ssl.SSLContext) -> None:
    if os.path.isfile(_LOCAL_CA_BUNDLE):
        ctx.load_verify_locations(cafile=_LOCAL_CA_BUNDLE)


def _load_system_roots(ctx: ssl.SSLContext) -> None:
    path = _roots_cache_path()
    if path is None:
        return
    if not _roots_cache_fresh(path):
        _refresh_roots_cache(path)  # on failure a stale copy, if any, is still used
    if os.path.isfile(path):
        ctx.load_verify_locations(cafile=path)


def _load_certifi(ctx: ssl.SSLContext) -> None:
    import certifi  # optional; not a dependency
    ctx.load_verify_locations(cafile=certifi.where())


def _roots_cache_path() -> Optional[str]:
    try:
        from .cache import _cache_dir
        return os.path.join(_cache_dir(), _ROOTS_CACHE_NAME)
    except Exception:
        return None


def _roots_cache_fresh(path: str) -> bool:
    try:
        return os.path.isfile(path) and time.time() - os.path.getmtime(path) < _ROOTS_MAX_AGE
    except OSError:
        return False


def _refresh_roots_cache(path: str) -> None:
    try:
        proc = subprocess.run(
            [_SECURITY, "find-certificate", "-a", "-p", _SYSTEM_ROOTS_KEYCHAIN],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            timeout=_SECURITY_TIMEOUT,
            check=False,
        )
    except Exception:
        return
    pem = proc.stdout or b""
    if proc.returncode != 0 or b"BEGIN CERTIFICATE" not in pem:
        return
    directory = os.path.dirname(path)
    tmp = None
    try:
        os.makedirs(directory, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".macos-roots-", dir=directory)
        with os.fdopen(fd, "wb") as fh:
            fh.write(pem)
        replace_with_retry(tmp, path)
        tmp = None
    except OSError:
        pass
    finally:
        if tmp is not None:
            try:
                os.remove(tmp)
            except OSError:
                pass


def is_cert_error(exc: BaseException) -> bool:
    """True when ``exc`` (or the reason inside a URLError) is a TLS verification failure."""
    reason = getattr(exc, "reason", None)
    for candidate in (exc, reason):
        if candidate is None:
            continue
        if isinstance(candidate, ssl.SSLError) or "CERTIFICATE_VERIFY_FAILED" in str(candidate):
            return True
    return False


def cert_hint(exc: BaseException) -> str:
    """Extra advice for a certificate error from a python.org build on macOS, else ''."""
    if not is_cert_error(exc) or not _on_macos() or not _python_org_build():
        return ""
    return ('This Python (from python.org) has no certificate bundle yet; run "Install Certificates.command" '
            "in its folder under /Applications, then try again.")
