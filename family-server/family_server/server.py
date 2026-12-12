"""HTTP server manager running both API and Dashboard listeners in one process."""

from http.server import ThreadingHTTPServer
import logging
import os
import threading
from typing import Optional, Sequence, Set, Tuple

from . import auth
from .api import make_api_handler
from .dashboard import make_dashboard_handler
from .db import init_db
from .rate_limit import RateLimiter
from .validation import (
    normalize_antigravity_mode,
    normalize_auth_mode,
    parse_bool_flag,
    parse_dashboard_tokens,
)

logger = logging.getLogger("family_server.server")


def start_servers(
    db_path: str,
    api_host: str = "127.0.0.1",
    api_port: int = 8788,
    dashboard_host: str = "127.0.0.1",
    dashboard_port: int = 8787,
    rate_limiter: Optional[RateLimiter] = None,
    session_rate_limiter: Optional[RateLimiter] = None,
    firebase_config: Optional[dict] = None,
    project_id: Optional[str] = None,
    admin_emails: Optional[Set[str]] = None,
    public_origin: Optional[str] = None,
    jwk_manager: Optional[auth.JWKManager] = None,
    auth_mode: Optional[str] = None,
    dashboard_tokens: Optional[Sequence[str]] = None,
    allow_anonymous_settings: Optional[bool] = None,
    antigravity_mode: Optional[str] = None,
) -> Tuple[ThreadingHTTPServer, ThreadingHTTPServer, int, int]:
    """Initialize DB and start both API and Dashboard servers in background threads."""
    init_db(db_path)

    if rate_limiter is None:
        rate_limiter = RateLimiter(window_seconds=60.0, max_requests=1)

    raw_auth_mode = auth_mode if auth_mode is not None else os.environ.get("FAMILY_AUTH_MODE")
    eff_auth_mode = normalize_auth_mode(raw_auth_mode)
    if eff_auth_mode is None:
        raise ValueError(f"Invalid auth_mode: {raw_auth_mode!r}")

    raw_agy_mode = antigravity_mode if antigravity_mode is not None else os.environ.get("FAMILY_ANTIGRAVITY")
    eff_agy_mode = normalize_antigravity_mode(raw_agy_mode)
    if eff_agy_mode is None:
        raise ValueError(f"Invalid antigravity_mode: {raw_agy_mode!r}")

    if dashboard_tokens is None:
        eff_tokens = parse_dashboard_tokens(os.environ.get("FAMILY_DASHBOARD_TOKEN"))
    else:
        eff_tokens = [t.strip() for t in dashboard_tokens if isinstance(t, str) and t.strip()]

    if allow_anonymous_settings is None:
        raw_anon = os.environ.get("FAMILY_ALLOW_ANONYMOUS_SETTINGS")
        eff_anon = parse_bool_flag(raw_anon, default=False)
        if eff_anon is None:
            raise ValueError(f"Invalid FAMILY_ALLOW_ANONYMOUS_SETTINGS: {raw_anon!r}")
    else:
        eff_anon = bool(allow_anonymous_settings)

    api_handler_cls = make_api_handler(db_path, rate_limiter)
    dashboard_handler_cls = make_dashboard_handler(
        db_path=db_path,
        firebase_config=firebase_config,
        project_id=project_id,
        admin_emails=admin_emails,
        public_origin=public_origin,
        session_rate_limiter=session_rate_limiter,
        jwk_manager=jwk_manager,
        auth_mode=eff_auth_mode,
        dashboard_tokens=eff_tokens,
        allow_anonymous_settings=eff_anon,
        antigravity_mode=eff_agy_mode,
    )

    api_server = ThreadingHTTPServer((api_host, api_port), api_handler_cls)
    dash_server = ThreadingHTTPServer((dashboard_host, dashboard_port), dashboard_handler_cls)

    actual_api_port = api_server.server_address[1]
    actual_dash_port = dash_server.server_address[1]

    logger.info("Starting API server on %s:%d", api_host, actual_api_port)
    logger.info(
        "Starting Dashboard server on %s:%d (auth_mode=%s, antigravity=%s)",
        dashboard_host,
        actual_dash_port,
        eff_auth_mode,
        eff_agy_mode,
    )

    if eff_auth_mode == "token":
        if any(len(tok) < 16 for tok in eff_tokens):
            logger.warning(
                "FAMILY_DASHBOARD_TOKEN contains a short token (<16 chars); "
                "consider using a longer random secret."
            )
    elif eff_auth_mode == "none":
        if dashboard_host not in ("127.0.0.1", "localhost", "::1"):
            logger.warning(
                "SECURITY WARNING: Dashboard authentication is DISABLED (auth_mode=none) "
                "on non-loopback host %s:%d! Anyone who can reach this port can view usage data.",
                dashboard_host,
                actual_dash_port,
            )
        else:
            logger.warning(
                "SECURITY WARNING: Dashboard authentication is DISABLED (auth_mode=none)."
            )

    t_api = threading.Thread(target=api_server.serve_forever, daemon=True, name="api-server")
    t_dash = threading.Thread(target=dash_server.serve_forever, daemon=True, name="dashboard-server")

    t_api.start()
    t_dash.start()

    return api_server, dash_server, actual_api_port, actual_dash_port


def stop_servers(api_server: ThreadingHTTPServer, dash_server: ThreadingHTTPServer) -> None:
    """Shutdown and close both servers."""
    try:
        api_server.shutdown()
        api_server.server_close()
    except Exception as e:
        logger.warning("Error shutting down API server: %s", e)

    try:
        dash_server.shutdown()
        dash_server.server_close()
    except Exception as e:
        logger.warning("Error shutting down Dashboard server: %s", e)
