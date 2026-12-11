"""Shared HTML pages for Kanjo Family Server: /login and /settings.

Extracted so both ``dashboard.py`` and ``dashboard_view.py`` share the same
design tokens, Kanjo mark, and CSP-compatible external scripts.
"""

from __future__ import annotations

import functools
import hashlib
import html
import json
import os
from typing import Dict, Optional

# Unified design-system tokens shared across dashboard, /login, and /settings.
THEME_TOKENS_CSS = """
        :root {
          --bg: #fafafa;
          --card-bg: #ffffff;
          --card-border: #e4e4e7;
          --panel: #f4f4f5;
          --text-primary: #09090b;
          --text-secondary: #52525b;
          --text-muted: #71717a;
          --pill-bg: #f4f4f5;
          --pill-text: #3f3f46;
          --track-bg: #f4f4f5;
          --accent: #2563eb;
          --accent-hover: #1d4ed8;
          --accent-soft: #dbeafe;
          --bar-grid: #e4e4e7;
          --badge-bg: #f4f4f5;
          --green: #16a34a;
          --green-bg: #dcfce7;
          --green-text: #15803d;
          --amber: #d97706;
          --red: #dc2626;
          --red-bg: #fee2e2;
          --red-text: #b91c1c;
          --red-border: #fecaca;
          --heat-0: #f4f4f5;
          --heat-1: #bfdbfe;
          --heat-2: #60a5fa;
          --heat-3: #2563eb;
          --heat-4: #1e3a8a;
          --font-mono: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", monospace;
          --shadow: 0 1px 2px rgb(0 0 0 / 0.04);
          --shadow-lg: 0 12px 28px -6px rgb(9 9 11 / 0.1), 0 4px 10px -4px rgb(9 9 11 / 0.05);
        }
        @media (prefers-color-scheme: dark) {
          :root {
            --bg: #09090b;
            --card-bg: #111114;
            --card-border: #27272a;
            --panel: #18181b;
            --text-primary: #fafafa;
            --text-secondary: #a1a1aa;
            --text-muted: #8b9ab3;
            --pill-bg: #1f1f23;
            --pill-text: #d4d4d8;
            --track-bg: #1f1f23;
            --accent: #60a5fa;
            --accent-hover: #3b82f6;
            --accent-soft: #1e3a5f;
            --bar-grid: #27272a;
            --badge-bg: #1f1f23;
            --green: #22c55e;
            --green-bg: #14532d;
            --green-text: #86efac;
            --amber: #f59e0b;
            --red: #f87171;
            --red-bg: #7f1d1d;
            --red-text: #fca5a5;
            --red-border: #991b1b;
            --heat-0: #18181b;
            --heat-1: #1e3a8a;
            --heat-2: #2563eb;
            --heat-3: #60a5fa;
            --heat-4: #bfdbfe;
            --shadow: none;
            --shadow-lg: 0 16px 36px -8px rgb(0 0 0 / 0.5);
          }
        }
"""

COMMON_TIMEZONES = (
    "America/Toronto",
    "America/New_York",
    "America/Chicago",
    "America/Los_Angeles",
    "America/Vancouver",
    "Asia/Shanghai",
    "Asia/Tokyo",
    "Asia/Hong_Kong",
    "Asia/Singapore",
    "Europe/London",
    "Europe/Paris",
    "Europe/Berlin",
    "Australia/Sydney",
    "UTC",
)


def kanjo_mark_svg(size: int = 28, cls: str = "kanjo-mark") -> str:
    """Inline Kanjo bento-grid SVG mark matching static/kanjo-favicon.svg."""
    safe_cls = html.escape(cls, quote=True)
    return (
        f'<svg class="{safe_cls}" width="{size}" height="{size}" viewBox="0 0 100 100" aria-hidden="true">'
        '<rect x="2" y="2" width="96" height="96" rx="22" fill="#1C1C1E"/>'
        '<rect x="2.75" y="2.75" width="94.5" height="94.5" rx="21.25" fill="none" stroke="rgba(255,255,255,0.14)" stroke-width="1.5"/>'
        '<rect x="15" y="15" width="37.8" height="70" rx="4" fill="#D97757"/>'
        '<rect x="56.1" y="15" width="28.9" height="36.9" rx="4" fill="#3E79D6"/>'
        '<rect x="56.1" y="55.1" width="15.4" height="29.9" rx="3.2" fill="#7A6AD8"/>'
        '<rect x="74.7" y="55.1" width="10.3" height="12.8" rx="2.2" fill="#D97757"/>'
        '<rect x="74.7" y="71.2" width="10.3" height="13.8" rx="2.2" fill="#3E79D6"/>'
        '</svg>'
    )


def favicon_link_tag(favicon_href: str) -> str:
    """Render <link rel="icon"> for SVG or PNG favicon."""
    escaped = html.escape(favicon_href, quote=True)
    if favicon_href.split("?")[0].endswith(".svg"):
        return f'<link rel="icon" type="image/svg+xml" href="{escaped}">'
    return f'<link rel="icon" type="image/png" sizes="276x276" href="{escaped}">'


@functools.lru_cache(maxsize=8)
def static_asset_version(filename: str) -> str:
    """Content hash for a file in static/ so browsers/CDNs refresh cleanly."""
    path = os.path.join(os.path.dirname(__file__), "static", filename)
    try:
        with open(path, "rb") as fh:
            return hashlib.sha256(fh.read()).hexdigest()[:12]
    except OSError:
        return "0"


def render_login_html(
    firebase_config: dict,
    *,
    auth_mode: str = "google",
    antigravity_enabled: bool = False,
    favicon_href: str = "/static/kanjo-favicon.svg",
) -> str:
    """Render the sign-in page for ``google`` (Firebase OAuth) or ``token`` mode."""
    icon_link = favicon_link_tag(favicon_href)
    brand_svg = kanjo_mark_svg(48, "brand-mark")
    mode = (auth_mode or "google").strip().lower()

    if mode == "token":
        subtitle = "请输入家庭管理员提供的访问令牌查看面板"
        footer_note = "仅限持有有效访问令牌的家庭成员及管理员访问"
        body_inner = f"""    <form id="token-login-form" class="token-form" method="POST" action="/auth/session">
      <label class="sr-only" for="token-input">访问令牌</label>
      <div class="token-input-wrap">
        <input type="password" id="token-input" name="token" class="input-text input-token"
               placeholder="输入访问令牌" autocomplete="current-password" required autofocus>
        <button type="button" id="toggle-token-vis" class="btn-icon-toggle"
                aria-label="显示访问令牌" aria-pressed="false">
          <svg id="icon-eye" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7Z"/>
            <circle cx="12" cy="12" r="3"/>
          </svg>
          <svg id="icon-eye-off" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" hidden>
            <path d="M9.88 9.88a3 3 0 1 0 4.24 4.24"/>
            <path d="M10.73 5.08A10.43 10.43 0 0 1 12 5c7 0 10 7 10 7a13.16 13.16 0 0 1-1.67 2.68"/>
            <path d="M6.61 6.61A13.526 13.526 0 0 0 2 12s3 7 10 7a9.74 9.74 0 0 0 5.39-1.61"/>
            <line x1="2" y1="2" x2="22" y2="22"/>
          </svg>
        </button>
      </div>
      <button id="token-submit-btn" class="btn-primary" type="submit">
        <span id="token-btn-text">验证并登录</span>
        <span id="token-btn-spinner" class="spinner" aria-hidden="true" hidden></span>
      </button>
    </form>
    <div id="error-box" class="error-box" hidden role="alert"></div>"""
        script_tag = f'  <script src="/static/token-login.js?v={static_asset_version("token-login.js")}" defer></script>'
    else:
        cfg_json = json.dumps(firebase_config or {})
        escaped_cfg = html.escape(cfg_json, quote=True)
        subtitle = "请使用授权的 Google 账号登录查看面板"
        footer_note = "仅限预先登记的家庭成员及管理员访问"
        body_inner = f"""    <div id="firebase-config" data-config="{escaped_cfg}"></div>
    <button id="login-btn" class="btn-google" type="button">
      <svg width="18" height="18" viewBox="0 0 24 24" aria-hidden="true">
        <path fill="#4285F4" d="M22.56 12.25c0-.78-.07-1.53-.2-2.25H12v4.26h5.92c-.26 1.37-1.04 2.53-2.21 3.31v2.77h3.57c2.08-1.92 3.28-4.74 3.28-8.09z"/>
        <path fill="#34A853" d="M12 23c2.97 0 5.46-.98 7.28-2.66l-3.57-2.77c-.98.66-2.23 1.06-3.71 1.06-2.86 0-5.29-1.93-6.16-4.53H2.18v2.84C3.99 20.53 7.7 23 12 23z"/>
        <path fill="#FBBC05" d="M5.84 14.09c-.22-.66-.35-1.36-.35-2.09s.13-1.43.35-2.09V7.06H2.18C1.43 8.55 1 10.22 1 12s.43 3.45 1.18 4.94l2.85-2.22.81-.63z"/>
        <path fill="#EA4335" d="M12 5.38c1.62 0 3.06.56 4.21 1.64l3.15-3.15C17.45 2.09 14.97 1 12 1 7.7 1 3.99 3.47 2.18 7.06l3.66 2.84c.87-2.6 3.3-4.52 6.16-4.52z"/>
      </svg>
      <span id="login-btn-text">使用 Google 账号登录</span>
      <span id="login-btn-spinner" class="spinner" style="display:none;" aria-hidden="true"></span>
    </button>
    <div id="error-box" class="error-box" style="display:none;" role="alert"></div>"""
        script_tag = f'  <script type="module" src="/static/login.js?v={static_asset_version("login.js")}"></script>'

    return f"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <meta name="color-scheme" content="light dark">
  <title>Kanjo 家庭用量 - 登录</title>
  {icon_link}
  <style>
{THEME_TOKENS_CSS}
    * {{ box-sizing: border-box; margin: 0; padding: 0; }}
    [hidden] {{ display: none !important; }}
    body {{
      background: var(--bg);
      color: var(--text-primary);
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", sans-serif;
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 1.5rem;
      line-height: 1.5;
    }}
    .sr-only {{
      position: absolute;
      width: 1px;
      height: 1px;
      padding: 0;
      margin: -1px;
      overflow: hidden;
      clip: rect(0, 0, 0, 0);
      white-space: nowrap;
      border: 0;
    }}
    .login-card {{
      background: var(--card-bg);
      border: 1px solid var(--card-border);
      border-radius: 14px;
      padding: 2.25rem 2rem;
      width: 100%;
      max-width: 420px;
      box-shadow: var(--shadow-lg);
      text-align: center;
    }}
    .brand-mark {{
      display: block;
      margin: 0 auto 1.15rem;
      border-radius: 12px;
      box-shadow: 0 4px 12px rgb(0 0 0 / 0.14);
    }}
    h1 {{ font-size: 1.45rem; font-weight: 700; margin-bottom: 0.45rem; letter-spacing: -0.01em; }}
    p.subtitle {{ color: var(--text-muted); font-size: 0.875rem; margin-bottom: 1.75rem; }}
    .btn-google {{
      width: 100%;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 0.7rem;
      background: #ffffff;
      color: #1f2937;
      border: 1px solid #d1d5db;
      border-radius: 8px;
      padding: 0.72rem 1rem;
      font-size: 0.95rem;
      font-weight: 600;
      cursor: pointer;
      transition: background-color 0.15s, border-color 0.15s, box-shadow 0.15s;
    }}
    .btn-google:hover:not(:disabled) {{
      background: #f9fafb;
      border-color: #9ca3af;
      box-shadow: 0 1px 2px 0 rgba(0, 0, 0, 0.05);
    }}
    .btn-google:focus-visible,
    .btn-primary:focus-visible,
    .btn-icon-toggle:focus-visible {{
      outline: 2px solid var(--accent);
      outline-offset: 2px;
    }}
    .btn-google:disabled,
    .btn-primary:disabled {{
      opacity: 0.65;
      cursor: not-allowed;
    }}
    .token-form {{
      display: flex;
      flex-direction: column;
      gap: 0.85rem;
      text-align: left;
    }}
    .token-input-wrap {{
      position: relative;
      display: flex;
      align-items: center;
    }}
    .input-text {{
      width: 100%;
      padding: 0.68rem 2.75rem 0.68rem 0.85rem;
      border: 1px solid var(--card-border);
      border-radius: 8px;
      background: var(--panel);
      color: var(--text-primary);
      font-size: 0.95rem;
      transition: border-color 0.15s, box-shadow 0.15s;
    }}
    .input-text:focus {{
      outline: none;
      border-color: var(--accent);
      box-shadow: 0 0 0 3px var(--accent-soft);
    }}
    .btn-icon-toggle {{
      position: absolute;
      right: 0.45rem;
      background: transparent;
      border: none;
      color: var(--text-muted);
      cursor: pointer;
      padding: 0.35rem;
      border-radius: 6px;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }}
    .btn-icon-toggle:hover {{
      color: var(--text-primary);
      background: var(--badge-bg);
    }}
    .btn-primary {{
      width: 100%;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 0.55rem;
      background: var(--accent);
      color: #ffffff;
      border: none;
      border-radius: 8px;
      padding: 0.72rem 1rem;
      font-size: 0.95rem;
      font-weight: 600;
      cursor: pointer;
      transition: background-color 0.15s, box-shadow 0.15s;
    }}
    .btn-primary:hover:not(:disabled) {{
      background: var(--accent-hover);
    }}
    .spinner {{
      width: 15px;
      height: 15px;
      border: 2px solid currentColor;
      border-right-color: transparent;
      border-radius: 50%;
      display: inline-block;
      flex-shrink: 0;
      animation: kanjo-spin 0.75s linear infinite;
    }}
    .spinner[hidden] {{
      display: none;
    }}
    @keyframes kanjo-spin {{
      to {{ transform: rotate(360deg); }}
    }}
    .error-box {{
      margin-top: 1.15rem;
      padding: 0.72rem 0.95rem;
      border-radius: 8px;
      background: var(--red-bg);
      color: var(--red-text);
      border: 1px solid var(--red-border);
      font-size: 0.85rem;
      text-align: left;
      overflow-wrap: anywhere;
    }}
    .error-box:not([hidden])::before {{
      content: "!";
      display: inline-flex;
      align-items: center;
      justify-content: center;
      width: 16px;
      height: 16px;
      border-radius: 50%;
      background: var(--red-text);
      color: var(--red-bg);
      font-weight: 700;
      font-size: 0.72rem;
      margin-right: 0.5rem;
      vertical-align: text-bottom;
    }}
    .footer-note {{
      margin-top: 1.75rem;
      font-size: 0.75rem;
      color: var(--text-muted);
    }}
  </style>
</head>
<body>
  <main class="login-card">
    {brand_svg}
    <h1>Kanjo 家庭用量</h1>
    <p class="subtitle">{subtitle}</p>
{body_inner}
    <div class="footer-note">{footer_note}</div>
  </main>
{script_tag}
</body>
</html>
"""


def render_settings_html(
    settings: Dict[str, str],
    user_email: Optional[str] = None,
    error: Optional[str] = None,
    saved: bool = False,
    form_data: Optional[Dict[str, str]] = None,
    *,
    antigravity_enabled: bool = False,
    favicon_href: str = "/static/kanjo-favicon.svg",
) -> str:
    """Render the admin settings page HTML."""
    if form_data:
        cycle_anchor_day = form_data.get("cycle_anchor_day", "")
        tracking_start = form_data.get("tracking_start", "")
        tz_name = form_data.get("timezone", "")
    else:
        cycle_anchor_day = settings.get("cycle_anchor_day", "")
        tracking_start = settings.get("tracking_start", "")
        tz_name = settings.get("timezone") or os.environ.get("FAMILY_TIMEZONE", "America/Toronto")

    escaped_day = html.escape(str(cycle_anchor_day or ""), quote=True)
    escaped_start = html.escape(str(tracking_start or ""), quote=True)
    escaped_tz = html.escape(str(tz_name or ""), quote=True)

    icon_link = favicon_link_tag(favicon_href)
    brand_svg = kanjo_mark_svg(26, "header-logo")
    cycle_desc = (
        "Google AI Ultra 订阅每月续费日（1–31）。若遇较短月份（如 2 月遇 31 日），系统将自动使用该月最后一天。"
        if antigravity_enabled
        else "订阅计费周期每月重置日（1–31）。若遇较短月份（如 2 月遇 31 日），系统将自动使用该月最后一天。"
    )
    tz_options = "\n".join(
        f'          <option value="{html.escape(tz, quote=True)}"></option>'
        for tz in COMMON_TIMEZONES
    )

    doc = [
        "<!DOCTYPE html>",
        '<html lang="zh-CN">',
        "<head>",
        '  <meta charset="utf-8">',
        '  <meta name="viewport" content="width=device-width, initial-scale=1.0">',
        '  <meta name="color-scheme" content="light dark">',
        "  <title>计费周期与管理设置 · Kanjo</title>",
        f"  {icon_link}",
        "  <style>",
        THEME_TOKENS_CSS,
        """
        * { box-sizing: border-box; margin: 0; padding: 0; }
        body {
          font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", sans-serif;
          background: var(--bg);
          color: var(--text-primary);
          line-height: 1.5;
          padding: 2rem 1rem 3rem 1rem;
        }
        .container { max-width: 640px; margin: 0 auto; }
        .top-bar {
          display: flex;
          justify-content: space-between;
          align-items: center;
          gap: 0.75rem;
          flex-wrap: wrap;
          margin-bottom: 1.15rem;
        }
        .back-link {
          display: inline-flex;
          align-items: center;
          gap: 0.3rem;
          color: var(--accent);
          text-decoration: none;
          font-size: 0.88rem;
          font-weight: 500;
        }
        .back-link:hover { text-decoration: underline; }
        .back-link:focus-visible,
        .btn-submit:focus-visible,
        .btn-cancel:focus-visible {
          outline: 2px solid var(--accent);
          outline-offset: 2px;
        }
        .user-badge {
          font-size: 0.8rem;
          color: var(--text-secondary);
          background: var(--badge-bg);
          border: 1px solid var(--card-border);
          padding: 0.2rem 0.55rem;
          border-radius: 6px;
        }
        .card {
          background: var(--card-bg);
          border: 1px solid var(--card-border);
          border-radius: 12px;
          padding: 1.75rem 2rem;
          box-shadow: var(--shadow);
        }
        .title-row {
          display: flex;
          align-items: center;
          gap: 0.6rem;
          margin-bottom: 0.45rem;
        }
        .header-logo { border-radius: 6px; flex-shrink: 0; }
        h1 { font-size: 1.45rem; font-weight: 700; }
        .page-desc { font-size: 0.88rem; color: var(--text-secondary); margin-bottom: 1.6rem; }
        .alert {
          padding: 0.75rem 1rem;
          border-radius: 8px;
          font-size: 0.88rem;
          margin-bottom: 1.5rem;
          border: 1px solid transparent;
        }
        .alert-success { background: var(--green-bg); color: var(--green-text); border-color: var(--green); }
        .alert-error { background: var(--red-bg); color: var(--red-text); border-color: var(--red-border); }
        .form-group { margin-bottom: 1.4rem; }
        label {
          display: block;
          font-size: 0.9rem;
          font-weight: 600;
          margin-bottom: 0.35rem;
        }
        .field-desc { font-size: 0.8rem; color: var(--text-muted); margin-top: 0.3rem; }
        .input-text {
          width: 100%;
          padding: 0.6rem 0.75rem;
          border: 1px solid var(--card-border);
          border-radius: 8px;
          background: var(--panel);
          color: var(--text-primary);
          font-size: 0.95rem;
          transition: border-color 0.15s, box-shadow 0.15s;
        }
        .input-text:focus {
          outline: none;
          border-color: var(--accent);
          box-shadow: 0 0 0 3px var(--accent-soft);
        }
        .btn-row { display: flex; align-items: center; gap: 0.75rem; margin-top: 1.85rem; }
        .btn-submit {
          background: var(--accent);
          color: #ffffff;
          border: none;
          padding: 0.65rem 1.25rem;
          border-radius: 8px;
          font-size: 0.92rem;
          font-weight: 600;
          cursor: pointer;
          transition: background 0.15s;
        }
        .btn-submit:hover { background: var(--accent-hover); }
        .btn-cancel {
          background: transparent;
          color: var(--text-secondary);
          border: 1px solid var(--card-border);
          padding: 0.65rem 1.25rem;
          border-radius: 8px;
          font-size: 0.92rem;
          text-decoration: none;
        }
        .btn-cancel:hover { background: var(--badge-bg); color: var(--text-primary); }
        @media (max-width: 560px) {
          .card { padding: 1.35rem 1.15rem; }
        }
        </style>
        """,
        "</head>",
        "<body>",
        '  <div class="container">',
        '    <div class="top-bar">',
        '      <a href="/" class="back-link">← 返回看板</a>',
    ]
    if user_email:
        doc.append(f'      <span class="user-badge">{html.escape(user_email)}</span>')
    doc.extend([
        '    </div>',
        '    <main class="card">',
        f'      <div class="title-row">{brand_svg}<h1>计费周期与管理设置</h1></div>',
        '      <p class="page-desc">由家庭管理员设定计费周期起始日与统计范围，整个家庭看板将按该周期呈现用量。</p>',
    ])

    if saved:
        doc.append('      <div class="alert alert-success" role="status">✓ 设置已成功保存生效</div>')
    if error:
        doc.append(f'      <div class="alert alert-error" role="alert">{html.escape(error)}</div>')

    doc.extend([
        '      <form method="POST" action="/settings">',
        '        <div class="form-group">',
        '          <label for="cycle_anchor_day">计费周期起始日 (1–31)</label>',
        f'          <input type="number" id="cycle_anchor_day" name="cycle_anchor_day" min="1" max="31" value="{escaped_day}" required class="input-text" placeholder="例如 9">',
        f'          <div class="field-desc">{html.escape(cycle_desc)}</div>',
        '        </div>',
        '        <div class="form-group">',
        '          <label for="tracking_start">统计起始日期 (可选)</label>',
        f'          <input type="date" id="tracking_start" name="tracking_start" value="{escaped_start}" class="input-text" placeholder="YYYY-MM-DD">',
        '          <div class="field-desc">早于该日期的历史用量在看板各处均被完全忽略。留空则统计历史全部可用数据。</div>',
        '        </div>',
        '        <div class="form-group">',
        '          <label for="timezone">统计时区 (IANA 时区名称)</label>',
        f'          <input type="text" id="timezone" name="timezone" list="tz-suggestions" value="{escaped_tz}" required class="input-text" placeholder="America/Toronto">',
        '          <datalist id="tz-suggestions">',
        tz_options,
        '          </datalist>',
        '          <div class="field-desc">面板计算计费周期边界所采用的时区，默认从环境变量 FAMILY_TIMEZONE 读取，或 America/Toronto。</div>',
        '        </div>',
        '        <div class="btn-row">',
        '          <button type="submit" class="btn-submit">保存设置</button>',
        '          <a href="/" class="btn-cancel">取消</a>',
        '        </div>',
        '      </form>',
        '    </main>',
        '  </div>',
        '</body>',
        '</html>',
    ])
    return "\n".join(doc)
