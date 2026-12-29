"""Report family usage command: ``kanjo report-family``.

POSTs JSON family report document to family server /api/report (CONTRACT.md section 13).
"""

from __future__ import annotations

import ipaddress
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from typing import Optional, Tuple

from . import __version__, winsupport
from .device import build_device_info
from .net import cert_hint, open_url, ssl_context
from .config import Config, ConfigError, apply_family_cli_overrides, family_scope, load as load_config
from .export import (
    build_family_report,
    load_fast_family_report,
    save_fast_family_report,
    source_fingerprint,
)
from .quota_fetch import is_network_disabled


def _config(args) -> Config:
    return load_config(getattr(args, "config", None))


def _cache(args):
    if getattr(args, "no_cache", False):
        return None
    from .cache import SessionCache
    return SessionCache()


def _with_hint(message: str, exc: BaseException) -> str:
    hint = cert_hint(exc)
    return f"{message} {hint}" if hint else message


_LOOPBACK_IPV4_NET = ipaddress.IPv4Network("127.0.0.0/8")
_LAN_IPV4_NETWORKS = (
    ipaddress.IPv4Network("10.0.0.0/8"),
    ipaddress.IPv4Network("172.16.0.0/12"),
    ipaddress.IPv4Network("192.168.0.0/16"),
    ipaddress.IPv4Network("100.64.0.0/10"),
)
_LOOPBACK_IPV6_ADDR = ipaddress.IPv6Address("::1")
_LAN_IPV6_NETWORKS = (
    ipaddress.IPv6Network("fe80::/10"),
    ipaddress.IPv6Network("fc00::/7"),
)
_LOCAL_HOST_SUFFIXES = (
    ".local",
    ".lan",
    ".internal",
    ".home.arpa",
    ".ts.net",
)
_HOST_LABEL_RE = re.compile(r"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")
_HEX_INT_RE = re.compile(r"^0x[0-9a-f]+$")

_INVALID_URL_MSG = (
    "Invalid URL: only HTTPS or local/private LAN/Tailscale HTTP URLs are allowed"
)
_PUBLIC_HTTP_MSG = (
    "Invalid URL: public-internet HTTP is not allowed; "
    "use HTTPS or a local/private LAN/Tailscale HTTP address"
)


_BAD_TOKEN_MSG = "The family token contains a space, a line break or another invalid character; copy it again"
_MOVED_MSG = "The server redirects to %s, so the report was not sent; use that address as the server URL"
_NOT_KANJO_MSG = "The reply did not come from a Kanjo family server; check the URL and the network sign-in"


def _classify_ipv4(ip: ipaddress.IPv4Address) -> Tuple[bool, bool]:
    """Return (allowed, is_lan_http) for an IPv4 address under http://."""
    if ip in _LOOPBACK_IPV4_NET:
        return True, False
    if any(ip in net for net in _LAN_IPV4_NETWORKS):
        return True, True
    return False, False


def _classify_family_url(raw_url: str) -> Tuple[bool, bool, Optional[str]]:
    """Classify a family server URL as (allowed, is_lan_http, error_message)."""
    cleaned = (raw_url or "").strip()
    if not cleaned or any(ch.isspace() for ch in cleaned):
        return False, False, _INVALID_URL_MSG

    try:
        parsed = urllib.parse.urlsplit(cleaned)
        _ = parsed.port
    except ValueError:
        return False, False, _INVALID_URL_MSG

    scheme = (parsed.scheme or "").lower()
    host = parsed.hostname
    if scheme not in ("https", "http") or not host:
        return False, False, _INVALID_URL_MSG

    host = host.lower()
    norm = host[:-1] if host.endswith(".") else host
    if not norm or norm.startswith(".") or norm.endswith(".") or ".." in norm:
        return False, False, _INVALID_URL_MSG

    if scheme == "https":
        return True, False, None

    # scheme == "http": allow only loopback, private RFC 1918, Tailscale/CGNAT,
    # IPv6 link-local/ULA, and local/intranet/Tailscale hostnames.
    ip_candidate = norm.split("%", 1)[0] if ":" in norm else norm
    try:
        ip = ipaddress.ip_address(ip_candidate)
    except ValueError:
        ip = None

    if ip is not None:
        if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped is not None:
            allowed, is_lan = _classify_ipv4(ip.ipv4_mapped)
            return (allowed, is_lan, None if allowed else _PUBLIC_HTTP_MSG)
        if isinstance(ip, ipaddress.IPv4Address):
            allowed, is_lan = _classify_ipv4(ip)
            return (allowed, is_lan, None if allowed else _PUBLIC_HTTP_MSG)
        if ip == _LOOPBACK_IPV6_ADDR:
            return True, False, None
        if any(ip in net for net in _LAN_IPV6_NETWORKS):
            return True, True, None
        return False, False, _PUBLIC_HTTP_MSG

    if ":" in norm or "%" in norm:
        return False, False, _INVALID_URL_MSG

    if norm == "localhost":
        return True, False, None

    for suffix in _LOCAL_HOST_SUFFIXES:
        if norm.endswith(suffix) and len(norm) > len(suffix):
            prefix = norm[: -len(suffix)]
            if prefix and not prefix.endswith(".") and all(_HOST_LABEL_RE.match(lbl) for lbl in prefix.split(".")):
                return True, True, None
            return False, False, _INVALID_URL_MSG

    if "." not in norm:
        if _HOST_LABEL_RE.match(norm) and any("a" <= ch <= "z" for ch in norm) and not _HEX_INT_RE.match(norm):
            return True, True, None
        return False, False, _PUBLIC_HTTP_MSG

    return False, False, _PUBLIC_HTTP_MSG


def is_allowed_family_url(raw_url: str) -> Tuple[bool, Optional[str]]:
    """Validate whether a family server URL is allowed (HTTPS or private LAN/Tailscale HTTP)."""
    allowed, _, err = _classify_family_url(raw_url)
    return allowed, err


def is_lan_http_url(raw_url: str) -> bool:
    """Return True if raw_url is an allowed non-loopback plaintext LAN/Tailscale HTTP URL."""
    allowed, is_lan, _ = _classify_family_url(raw_url)
    return allowed and is_lan


def _report_request(endpoint: str, data: bytes, token: str):
    req = urllib.request.Request(
        endpoint, data=data,
        headers={"Content-Type": "application/json; charset=utf-8",
                 "User-Agent": f"kanjo/{__version__}"},
        method="POST",
    )
    # urllib otherwise forwards regular headers to redirect destinations.
    req.add_unredirected_header("Authorization", f"Bearer {token}")
    return req


def _redirected_to(response, endpoint: str) -> Optional[str]:
    """``https://host`` when the server sent the request elsewhere, else None."""
    url = getattr(response, "url", None)
    if url == endpoint and getattr(response, "code", None) in (301, 302, 303, 307, 308):
        url = urllib.parse.urljoin(endpoint, response.headers.get("Location") or "")
    if not isinstance(url, str) or url == endpoint:
        return None
    parts = urllib.parse.urlsplit(url)
    return "%s://%s" % (parts.scheme, parts.netloc.rsplit("@", 1)[-1])


def cmd_report_family(args) -> int:
    # 1. Token must come strictly from environment variable or Windows Credential Manager
    token = os.environ.get("KANJO_FAMILY_TOKEN")
    if not token or not token.strip():
        if winsupport.is_windows():
            token = winsupport.cred_read("KanjoFamilyReport")
    if not token or not token.strip():
        output = {"status": "error", "message": "KANJO_FAMILY_TOKEN environment variable is not set"}
        print(json.dumps(output))
        return 1
    # A BOM from a PowerShell 5.1 pipe may already be stored with the token
    # (family-token set before this fix); it must not reach the header.
    token = token.lstrip("\ufeff").strip()
    # http.client quotes the whole header, token included, when it refuses one.
    if not all("!" <= ch <= "~" for ch in token):
        output = {"status": "error", "message": _BAD_TOKEN_MSG}
        print(json.dumps(output))
        return 1

    # 2. Validate URL (HTTPS or loopback / private LAN / Tailscale HTTP)
    raw_url = getattr(args, "url", "") or ""
    allowed_url, url_error = is_allowed_family_url(raw_url)
    if not allowed_url:
        output = {
            "status": "error",
            "message": url_error or _INVALID_URL_MSG,
        }
        print(json.dumps(output))
        return 1

    # 3. Build family report document
    cfg = _config(args)
    if is_network_disabled() or cfg.no_network:
        output = {"status": "error",
                  "message": "Nothing was sent: network access is turned off (KANJO_NO_NETWORK or no_network)"}
        print(json.dumps(output))
        return 1
    apply_family_cli_overrides(cfg, args)

    doc = None
    fp = None
    member_label = getattr(args, "member_label", None)
    device_name = getattr(args, "device_name", None)
    use_cache = not getattr(args, "no_cache", False)
    expected_scope = family_scope(cfg)
    expected_device = build_device_info(device_name=device_name, config=cfg) if use_cache else None
    if use_cache:
        fp = source_fingerprint(config=cfg)
        doc = load_fast_family_report(
            fp, member_label=member_label, scope=expected_scope, device=expected_device,
        )
    if doc is None:
        doc = build_family_report(
            config=cfg, cache=_cache(args), member_label=member_label, device_name=device_name,
        )
        if use_cache:
            if fp is None:
                fp = source_fingerprint(config=cfg)
            save_fast_family_report(
                fp, doc, member_label=member_label, scope=expected_scope, device=expected_device,
            )

    # 4. Prepare HTTP request
    endpoint = raw_url.strip().rstrip("/") + "/api/report"
    req_data = json.dumps(doc, ensure_ascii=False).encode("utf-8")
    req = _report_request(endpoint, req_data, token)

    # 5. POST to server with 30s timeout, no retries
    try:
        with open_url(req, timeout=30, context=ssl_context()) as resp:
            moved = _redirected_to(resp, endpoint)
            if moved:  # urllib followed it with an empty GET: nothing was sent
                print(json.dumps({"status": "error", "message": _MOVED_MSG % moved}))
                return 1
            resp_body = resp.read().decode("utf-8")
            try:
                resp_json = json.loads(resp_body) if resp_body else {}
            except ValueError:
                resp_json = None
            if not isinstance(resp_json, dict):
                print(json.dumps({"status": "error", "message": _NOT_KANJO_MSG}))
                return 1
            output = {"status": "sent"}
            if "received_at" in resp_json:
                output["received_at"] = resp_json["received_at"]
            print(json.dumps(output))
            return 0
    except urllib.error.HTTPError as exc:
        err_msg = None
        try:
            err_body = exc.read().decode("utf-8")
            err_json = json.loads(err_body)
            err_msg = err_json.get("error") or err_json.get("message")
        except Exception:
            pass
        moved = _redirected_to(exc, endpoint)
        if moved:
            err_msg = _MOVED_MSG % moved
        if not err_msg:
            err_msg = exc.reason if exc.reason else f"HTTP {exc.code}"
        output = {"status": "error", "http_status": exc.code, "message": str(err_msg)}
        print(json.dumps(output))
        return 1
    except urllib.error.URLError as exc:
        output = {"status": "error", "message": _with_hint(str(exc.reason), exc)}
        print(json.dumps(output))
        return 1
    except Exception as exc:
        output = {"status": "error", "message": _with_hint(str(exc), exc)}
        print(json.dumps(output))
        return 1
