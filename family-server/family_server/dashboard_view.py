"""HTML for the family dashboard page (v2): range tabs, overview, pool, trend, ranking, analysis.

The range-dependent sections are rendered here for the requested range and again in the
browser by ``static/dashboard.js`` from the same range dicts (embedded as JSON), so the
two must produce the same markup; only the trend chart differs on a phone, where the script
redraws it to the screen width. The phone layout itself is CSS, in ``phone_view.py``. Every client-supplied string goes through
``html.escape`` here and ``textContent`` in the script.
"""

from datetime import datetime, timezone
import functools
import hashlib
import html
import json
import math
import os
from typing import List, Optional

from . import phone_view, ranges
from .dashboard import COST_NOTE, fixed, format_cost, format_dt, format_os, format_tokens, parse_iso
from .pages_view import THEME_TOKENS_CSS, favicon_link_tag, kanjo_mark_svg

STATUS_TEXT = {"ok": "正常", "stale": "超过 2 小时未上报", "never": "从未上报"}
STATUS_CLASS = {"ok": "badge badge-active", "stale": "badge badge-stale", "never": "badge badge-stale badge-never"}
TREND_MODES = (("person", "按人"), ("model", "按模型"), ("agent", "按代理"))

CSS = THEME_TOKENS_CSS + """
        * { box-sizing: border-box; margin: 0; padding: 0; }
        [hidden] { display: none !important; }
        html { -webkit-text-size-adjust: 100%; }
        body {
          font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", sans-serif;
          background: var(--bg);
          color: var(--text-primary);
          line-height: 1.5;
          padding: 1.5rem 1rem 3rem 1rem;
          overflow-x: hidden;
        }
        .container { max-width: 1100px; margin: 0 auto; }
        header { margin-bottom: 1rem; }
        .header-title-row { display: flex; justify-content: space-between; align-items: flex-start; flex-wrap: wrap; gap: 0.75rem 1rem; }
        .header-left { min-width: 0; flex: 1 1 360px; }
        .title-wrap { display: flex; align-items: center; gap: 0.6rem; margin-bottom: 0.35rem; }
        .header-logo { border-radius: 7px; flex-shrink: 0; }
        h1 { font-size: 1.7rem; font-weight: 700; line-height: 1.2; letter-spacing: -0.01em; }
        .header-meta-row { display: flex; align-items: center; flex-wrap: wrap; gap: 0.35rem 0.75rem; }
        .meta-time { font-size: 0.8rem; color: var(--text-muted); }
        .cost-notice, .scope-notice { font-size: 0.82rem; color: var(--text-muted); margin-top: 0.35rem; }
        .cost-notice { margin-top: 0.65rem; }
        .header-right { display: flex; align-items: center; gap: 0.5rem; flex-wrap: wrap; padding-top: 0.2rem; }
        .user-email { font-size: 0.8rem; color: var(--text-secondary); background: var(--badge-bg); border: 1px solid var(--card-border); padding: 0.25rem 0.55rem; border-radius: 6px; overflow-wrap: anywhere; }
        .logout-form { margin: 0; display: inline; }
        .logout-btn { background: var(--card-bg); border: 1px solid var(--card-border); color: var(--text-secondary); padding: 0.28rem 0.65rem; border-radius: 6px; font-size: 0.8rem; cursor: pointer; transition: background 0.15s, color 0.15s; }
        .logout-btn:hover { background: var(--badge-bg); color: var(--text-primary); }
        .settings-btn {
          background: var(--card-bg); border: 1px solid var(--card-border); color: var(--text-secondary);
          padding: 0.28rem 0.65rem; border-radius: 6px; font-size: 0.8rem; text-decoration: none;
          display: inline-flex; align-items: center; transition: background 0.15s, color 0.15s;
        }
        .settings-btn:hover { background: var(--badge-bg); color: var(--text-primary); }
        .logout-btn:focus-visible, .settings-btn:focus-visible, .range-tab:focus-visible, .settings-prompt-link:focus-visible {
          outline: 2px solid var(--accent); outline-offset: 2px;
        }
        .cycle-pill {
          display: inline-block; font-size: 0.8rem; font-weight: 500; color: var(--text-secondary);
          background: var(--panel); padding: 0.2rem 0.6rem; border-radius: 6px;
          border: 1px solid var(--card-border); font-variant-numeric: tabular-nums;
        }
        .settings-prompt-banner {
          background: var(--card-bg); border: 1px solid var(--card-border); border-left: 4px solid var(--amber);
          border-radius: 12px; padding: 0.9rem 1.25rem; margin-bottom: 1rem;
          display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 0.75rem;
          box-shadow: var(--shadow);
        }
        .settings-prompt-link {
          background: var(--accent); color: #ffffff; padding: 0.38rem 0.85rem; border-radius: 6px;
          font-size: 0.82rem; font-weight: 600; text-decoration: none; white-space: nowrap;
        }
        .settings-prompt-link:hover { background: var(--accent-hover); }

        /* Range tabs */
        .range-tabs-wrap {
          position: sticky; top: 0; z-index: 5;
          background: var(--bg);
          background: color-mix(in srgb, var(--bg) 90%, transparent);
          backdrop-filter: blur(8px);
          -webkit-backdrop-filter: blur(8px);
          padding: 0.5rem 0;
          margin-bottom: 0.9rem;
        }
        .range-tabs {
          display: inline-flex; flex-wrap: wrap; align-items: center; gap: 2px;
          background: var(--panel); border: 1px solid var(--card-border);
          border-radius: 10px; padding: 3px;
        }
        .range-tab {
          font-size: 0.82rem; font-weight: 500; text-decoration: none; color: var(--text-secondary);
          background: transparent; border: 1px solid transparent;
          padding: 0.32rem 0.78rem; border-radius: 7px; white-space: nowrap;
          transition: color 0.15s, background 0.15s, box-shadow 0.15s;
        }
        .range-tab:hover { color: var(--text-primary); }
        .range-tab[aria-current="page"] {
          background: var(--card-bg); color: var(--text-primary); font-weight: 600;
          box-shadow: 0 1px 2px rgb(0 0 0 / 0.06), 0 0 0 1px var(--card-border);
        }

        .card {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 12px;
          padding: 1.25rem 1.45rem; margin-bottom: 1.25rem; box-shadow: var(--shadow); min-width: 0;
        }
        .section-head { display: flex; justify-content: space-between; align-items: baseline; flex-wrap: wrap; gap: 0.4rem 1rem; margin-bottom: 0.95rem; }
        .section-title { font-size: 1.05rem; font-weight: 600; letter-spacing: -0.01em; }
        .section-sub { font-size: 0.8rem; color: var(--text-muted); }
        .sub-title { font-size: 0.9rem; font-weight: 600; margin: 1.1rem 0 0.6rem 0; }
        .empty-state { text-align: center; color: var(--text-muted); padding: 1.5rem 1rem; font-size: 0.9rem; }
        .onboarding-card {
          background: var(--panel); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 1.15rem 1.25rem;
        }
        .onboarding-head { margin-bottom: 0.95rem; }
        .onboarding-title { font-size: 0.96rem; font-weight: 700; color: var(--text-primary); }
        .onboarding-sub { font-size: 0.82rem; color: var(--text-muted); margin-top: 0.2rem; }
        .onboarding-steps {
          display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0.85rem;
        }
        .onboarding-step {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.95rem 1rem; display: flex; flex-direction: column; gap: 0.45rem;
          box-shadow: var(--shadow);
        }
        .onboarding-step-head { display: flex; align-items: center; gap: 0.5rem; }
        .onboarding-num {
          width: 22px; height: 22px; border-radius: 999px; flex-shrink: 0;
          display: inline-flex; align-items: center; justify-content: center;
          background: var(--accent-soft); color: var(--accent);
          font-family: var(--font-mono); font-size: 0.76rem; font-weight: 700;
        }
        .onboarding-step-title { font-size: 0.86rem; font-weight: 600; color: var(--text-primary); }
        .onboarding-step-desc { font-size: 0.78rem; color: var(--text-secondary); line-height: 1.55; }
        .onboarding-cta {
          display: inline-flex; align-items: center; justify-content: center; align-self: flex-start;
          margin-top: auto; padding: 0.38rem 0.8rem; border-radius: 7px;
          background: var(--accent); color: #ffffff; text-decoration: none;
          font-size: 0.78rem; font-weight: 600; transition: background 0.15s;
        }
        .onboarding-cta:hover { background: var(--accent-hover); }
        .onboarding-cta:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
        .onboarding-cmd {
          display: block; margin-top: auto; padding: 0.4rem 0.55rem; border-radius: 6px;
          background: var(--panel); border: 1px solid var(--card-border);
          font-family: var(--font-mono); font-size: 0.72rem; color: var(--text-primary);
          overflow-x: auto; white-space: pre-wrap; word-break: break-all;
        }
        @media (max-width: 760px) {
          .onboarding-steps { grid-template-columns: 1fr; }
        }
        .muted { color: var(--text-muted); }
        .num { font-variant-numeric: tabular-nums; }
        .color-dot { width: 10px; height: 10px; border-radius: 50%; display: inline-block; flex-shrink: 0; }

        /* Overview */
        .overview-card { margin-bottom: 1.25rem; }
        .overview-card .section-head { margin-bottom: 0.75rem; }
        .stat-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(175px, 1fr)); gap: 0.85rem; }
        .stat {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 12px;
          padding: 0.95rem 1.15rem; box-shadow: var(--shadow); min-width: 0;
        }
        .stat-label { font-size: 0.78rem; font-weight: 500; color: var(--text-muted); margin-bottom: 0.35rem; }
        .stat-value {
          font-family: var(--font-mono); font-size: 1.52rem; font-weight: 700; line-height: 1.2;
          letter-spacing: -0.02em; font-variant-numeric: tabular-nums; overflow-wrap: anywhere;
        }
        .stat-sub { font-size: 0.78rem; color: var(--text-muted); margin-top: 0.32rem; overflow-wrap: anywhere; }
        .up { color: var(--red); }
        .down { color: var(--green); }
        .warn { color: var(--amber); }
        .stat-value.up::before, .c-change.up::before { content: "▲ "; font-size: 0.68em; vertical-align: 0.06em; }
        .stat-value.down::before, .c-change.down::before { content: "▼ "; font-size: 0.68em; vertical-align: 0.06em; }
        .range-note { font-size: 0.78rem; color: var(--amber); }

        /* Breakdown (Agents & Providers — cv.paytonpei.top style) */
        .breakdown-group { margin-bottom: 1.25rem; }
        .dist-card { padding: 1.1rem 1.35rem; margin-bottom: 0.65rem; }
        .breakdown-empty { padding: 1.1rem 1.35rem; margin-bottom: 1.25rem; }
        .dist-head { display: flex; justify-content: space-between; align-items: baseline; gap: 0.75rem; margin-bottom: 0.75rem; }
        .dist-head-left { display: flex; align-items: baseline; gap: 0.55rem; flex-wrap: wrap; min-width: 0; }
        .dist-title { font-size: 0.88rem; font-weight: 600; color: var(--text-secondary); }
        .dist-hint { font-size: 0.74rem; color: var(--text-muted); font-weight: 400; }
        .dist-total {
          font-size: 0.84rem; color: var(--text-muted); font-family: var(--font-mono);
          font-variant-numeric: tabular-nums; white-space: nowrap;
        }
        .dist-bar { height: 13px; border-radius: 7px; background: var(--track-bg); }
        .dist-bar .seg.filter-dimmed { opacity: 0.35; }
        .dist-bar .seg.filter-active { filter: brightness(1.06); box-shadow: inset 0 0 0 1.5px var(--card-bg); }
        .dist-legend { display: flex; flex-wrap: wrap; gap: 0.35rem 0.6rem; margin-top: 0.72rem; font-size: 0.82rem; align-items: center; }
        .dist-legend-item {
          display: inline-flex; align-items: center; gap: 0.38rem; white-space: nowrap;
          background: transparent; border: 1px solid transparent; border-radius: 6px;
          padding: 0.16rem 0.45rem; font: inherit; color: inherit; cursor: pointer;
          transition: background 0.12s, border-color 0.12s, opacity 0.12s;
        }
        .dist-legend-item:hover { background: var(--panel); border-color: var(--card-border); }
        .dist-legend-item:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; }
        .dist-legend-item[aria-pressed="true"] {
          background: var(--panel); border-color: var(--text-muted); box-shadow: var(--shadow);
        }
        .dist-legend-item.filter-dimmed { opacity: 0.45; }
        .dist-legend-name { font-weight: 500; color: var(--text-primary); }
        .dist-legend-pct { color: var(--text-muted); font-family: var(--font-mono); font-variant-numeric: tabular-nums; }
        .bd-dot { width: 8px; height: 8px; }
        .bd-card { padding: 0.3rem 1.35rem; margin-bottom: 0; }
        .bd-table { display: flex; flex-direction: column; }
        .bd-item { border-bottom: 1px solid var(--card-border); }
        .bd-item:last-child { border-bottom: none; }
        .bd-row {
          display: grid; align-items: center; gap: 0.5rem 0.9rem;
          grid-template-columns: minmax(128px, 172px) minmax(175px, 1fr) minmax(90px, 128px) 54px 82px 92px;
          padding: 0.72rem 0.45rem 0.72rem 0.55rem; margin: 0 -0.45rem;
          border-left: 3px solid transparent; border-radius: 7px;
          cursor: pointer; transition: background 0.12s, border-color 0.12s, opacity 0.12s;
        }
        .bd-row:hover { background: var(--panel); }
        .bd-row:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
        .bd-row.bd-row-active {
          background: color-mix(in srgb, var(--filter-color, var(--accent)) 8%, var(--card-bg));
          border-left-color: var(--filter-color, var(--accent));
        }
        .bd-row.filter-dimmed { opacity: 0.55; }
        .bd-row.filter-dimmed:hover { opacity: 0.9; }
        .bd-name { display: flex; align-items: center; gap: 0.48rem; min-width: 0; }
        .bd-chevron {
          font-size: 0.68rem; color: var(--text-muted); display: inline-block; flex-shrink: 0;
          width: 0.8em; text-align: center; transition: transform 0.15s ease, color 0.15s ease;
        }
        .bd-row.bd-row-active .bd-chevron { transform: rotate(90deg); color: var(--text-primary); }
        .bd-label {
          font-size: 0.88rem; font-weight: 600; color: var(--text-primary);
          overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
        }
        .bd-pills { display: flex; flex-wrap: wrap; gap: 0.3rem 0.38rem; align-items: center; min-width: 0; }
        .bd-pill {
          display: inline-block; background: var(--pill-bg); color: var(--pill-text);
          font-family: var(--font-mono); font-size: 11.5px; line-height: 1.4;
          border-radius: 5px; padding: 2px 7px; white-space: nowrap;
          max-width: 100%; overflow: hidden; text-overflow: ellipsis;
        }
        .bd-pill-more { color: var(--text-muted); font-weight: 500; }
        .bd-bar-wrap { display: flex; align-items: center; }
        .bd-bar-track { width: 100%; height: 6px; background: var(--track-bg); border-radius: 999px; overflow: hidden; }
        .bd-bar-fill { height: 100%; border-radius: 999px; }
        .bd-pct {
          text-align: right; font-size: 0.82rem; color: var(--text-muted);
          font-family: var(--font-mono); font-variant-numeric: tabular-nums; white-space: nowrap;
        }
        .bd-tokens {
          text-align: right; font-size: 0.86rem; font-weight: 600; color: var(--text-primary);
          font-family: var(--font-mono); font-variant-numeric: tabular-nums; white-space: nowrap;
        }
        .bd-cost {
          text-align: right; font-size: 0.82rem; color: var(--text-muted);
          font-family: var(--font-mono); font-variant-numeric: tabular-nums; white-space: nowrap;
        }

        /* Inline per-user drill-down drawer & dismissible filter bar */
        .bd-drilldown {
          margin: 0.1rem 0 0.78rem 0.55rem;
          padding: 0.65rem 0.9rem 0.4rem 0.9rem;
          background: var(--panel);
          border: 1px solid var(--card-border);
          border-left: 3px solid var(--filter-color, var(--accent));
          border-radius: 10px;
        }
        .bd-drill-head {
          display: flex; justify-content: space-between; align-items: baseline; gap: 0.5rem;
          padding-bottom: 0.45rem; margin-bottom: 0.15rem;
          border-bottom: 1px solid var(--card-border);
          font-size: 0.76rem; color: var(--text-muted);
        }
        .bd-drill-title { font-weight: 600; color: var(--text-secondary); }
        .bd-drill-count { font-family: var(--font-mono); font-variant-numeric: tabular-nums; }
        .bd-drill-table { display: flex; flex-direction: column; }
        .bd-drill-row {
          display: grid; align-items: center; gap: 0.45rem 0.85rem;
          grid-template-columns: minmax(110px, 155px) minmax(150px, 1fr) minmax(80px, 118px) 52px 78px 86px;
          padding: 0.52rem 0.1rem;
          border-bottom: 1px solid var(--card-border);
        }
        .bd-drill-row:last-child { border-bottom: none; }
        .bd-drill-empty { padding: 0.65rem 0.15rem; font-size: 0.8rem; color: var(--text-muted); }
        .filter-bar {
          display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 0.6rem 1rem;
          background: var(--card-bg); border: 1px solid var(--card-border);
          border-left: 3.5px solid var(--filter-color, var(--accent));
          border-radius: 10px; padding: 0.68rem 1.05rem; margin-bottom: 1.1rem;
          box-shadow: var(--shadow);
        }
        .filter-bar-info {
          display: flex; align-items: center; flex-wrap: wrap; gap: 0.3rem 0.45rem;
          font-size: 0.84rem; color: var(--text-secondary); min-width: 0;
        }
        .filter-bar-prefix { color: var(--text-muted); font-weight: 500; }
        .filter-bar-name { font-weight: 600; color: var(--text-primary); }
        .filter-bar-kind { color: var(--text-muted); font-size: 0.8rem; }
        .filter-bar-stats {
          font-family: var(--font-mono); font-size: 0.8rem; color: var(--text-secondary);
          font-variant-numeric: tabular-nums;
        }
        .filter-clear-btn {
          background: var(--panel); border: 1px solid var(--card-border); color: var(--text-primary);
          border-radius: 7px; padding: 0.3rem 0.75rem; font-size: 0.8rem; font-weight: 500;
          cursor: pointer; white-space: nowrap; transition: background 0.12s, border-color 0.12s;
        }
        .filter-clear-btn:hover { background: var(--badge-bg); border-color: var(--text-muted); }
        .filter-clear-btn:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
        .section-filter-pill {
          display: inline-flex; align-items: center; gap: 0.35rem;
          font-size: 0.74rem; font-weight: 500; color: var(--text-secondary);
          background: var(--pill-bg); border: 1px solid var(--card-border);
          border-radius: 999px; padding: 0.12rem 0.55rem; margin-left: 0.45rem;
          vertical-align: middle;
        }
        .section-filter-pill .color-dot { width: 7px; height: 7px; }

        /* Pool */
        .pool-source { font-size: 0.78rem; color: var(--text-secondary); margin-bottom: 0.5rem; overflow-wrap: anywhere; }
        .pool-source-head { margin-bottom: 0; color: var(--text-muted); }
        .pool-groups { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 360px), 1fr)); gap: 0.85rem; }
        .pool-group-title { font-size: 0.82rem; font-weight: 600; color: var(--text-secondary); margin-bottom: 0.4rem; }
        .pool-windows { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 135px), 1fr)); gap: 0.6rem; }
        .pool-window { padding: 0.65rem 0.75rem; background: var(--panel); border: 1px solid var(--card-border); border-radius: 8px; min-width: 0; }
        .pool-window .pool-source { margin: 0.35rem 0 0; }
        .quota-value { display: flex; align-items: baseline; flex-wrap: wrap; gap: 0.15rem 0.4rem; margin-bottom: 0.35rem; }
        .quota-value strong { font-family: var(--font-mono); font-size: clamp(1.25rem, 4vw, 1.85rem); line-height: 1.2; letter-spacing: -0.02em; font-variant-numeric: tabular-nums; }
        .quota-value span { font-size: 0.75rem; color: var(--text-secondary); }
        .quota-stale { display: none; }
        .quota-expired .quota-fresh { display: none; }
        .quota-expired .quota-stale { display: block; color: var(--text-muted); }
        .quota-stale strong { font-size: 1.15rem; color: var(--text-primary); }
        .quota-reset-time { display: block; color: var(--text-muted); font-size: 0.75rem; margin-top: 0.15rem; }
        .quota-header { display: flex; justify-content: space-between; align-items: baseline; gap: 0.5rem; flex-wrap: wrap; margin-bottom: 0.4rem; }
        .quota-user { font-weight: 600; font-size: 0.88rem; }
        .quota-plan { font-size: 0.78rem; color: var(--text-secondary); }
        .progress-bar { width: 100%; height: 8px; background: var(--badge-bg); border-radius: 4px; overflow: hidden; margin-bottom: 0.4rem; }
        .progress-fill { height: 100%; border-radius: 4px; }
        .reset-countdown { display: flex; align-items: baseline; gap: 0.5rem; flex-wrap: wrap; margin-top: 0.15rem; }
        .cd-label { font-size: 0.78rem; color: var(--text-secondary); }
        .cd-value { font-size: 0.82rem; font-weight: 600; color: var(--text-primary); font-variant-numeric: tabular-nums; }
        .quota-footer { display: flex; justify-content: space-between; gap: 0.5rem; flex-wrap: wrap; font-size: 0.78rem; color: var(--text-secondary); }
        .seg-bar { display: flex; width: 100%; height: 14px; border-radius: 7px; overflow: hidden; background: var(--badge-bg); }
        .seg { height: 100%; min-width: 2px; cursor: pointer; transition: filter 0.12s; }
        .seg + .seg { border-left: 2px solid var(--card-bg); }
        .seg:hover, .seg:focus-visible, .seg.on { filter: brightness(1.12); outline: none; }
        .seg:focus-visible { box-shadow: inset 0 0 0 2px var(--text-primary); }
        .seg-legend { display: flex; flex-wrap: wrap; gap: 0.35rem 1.1rem; margin-top: 0.55rem; font-size: 0.82rem; }
        .seg-legend span { display: inline-flex; align-items: center; gap: 0.35rem; }
        .pool-note { font-size: 0.75rem; color: var(--text-muted); margin-top: 0.4rem; }
        .pool-disagree { margin-top: 0.85rem; font-size: 0.8rem; }
        .pool-disagree > summary { cursor: pointer; color: var(--amber); }
        .quota-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); gap: 0.6rem; margin-top: 0.6rem; }
        .quota-item { background: var(--panel); border: 1px solid var(--card-border); border-left-width: 4px; border-radius: 8px; padding: 0.65rem 0.75rem; }

        /* Member quotas (individual non-Antigravity subscriptions) */
        .mq-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 300px), 1fr)); gap: 0.85rem; }
        .mq-card {
          background: var(--panel); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.85rem 0.95rem; display: flex; flex-direction: column; gap: 0.65rem; min-width: 0;
        }
        .mq-head { display: flex; justify-content: space-between; align-items: center; gap: 0.45rem 0.7rem; flex-wrap: wrap; }
        .mq-agent { display: flex; align-items: center; gap: 0.42rem; flex-wrap: wrap; min-width: 0; }
        .mq-dot { width: 9px; height: 9px; }
        .mq-agent-name { font-size: 0.9rem; font-weight: 600; color: var(--text-primary); }
        .mq-plan-pill {
          display: inline-block; background: var(--pill-bg); color: var(--pill-text);
          border: 1px solid var(--card-border); font-size: 0.72rem; font-weight: 500;
          line-height: 1.35; padding: 0.1rem 0.48rem; border-radius: 999px;
          white-space: nowrap; max-width: 100%; overflow: hidden; text-overflow: ellipsis;
        }
        .mq-member {
          display: inline-flex; align-items: center; gap: 0.35rem; font-size: 0.8rem;
          color: var(--text-secondary); white-space: nowrap; margin-left: auto;
        }
        .mq-member-dot { width: 7px; height: 7px; }
        .mq-member-name { font-weight: 500; }
        .mq-windows { display: flex; flex-direction: column; gap: 0.55rem; }
        .mq-window {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 8px;
          padding: 0.58rem 0.72rem; min-width: 0;
        }
        .mq-window.quota-expired .quota-stale { display: inline; }
        .mq-win-top { display: flex; justify-content: space-between; align-items: baseline; gap: 0.5rem; margin-bottom: 0.32rem; }
        .mq-win-label { font-size: 0.8rem; font-weight: 600; color: var(--text-secondary); overflow-wrap: anywhere; }
        .mq-win-rem { font-size: 0.75rem; color: var(--text-secondary); white-space: nowrap; font-variant-numeric: tabular-nums; }
        .mq-win-rem strong { font-family: var(--font-mono); font-size: 0.95rem; font-weight: 700; color: var(--text-primary); }
        .mq-bar { height: 6px; margin-bottom: 0.35rem; }
        .mq-win-meta {
          display: flex; justify-content: space-between; align-items: baseline; gap: 0.3rem 0.65rem;
          flex-wrap: wrap; font-size: 0.74rem; color: var(--text-muted);
        }
        .mq-win-used strong { color: var(--text-secondary); font-family: var(--font-mono); font-variant-numeric: tabular-nums; }
        .mq-win-reset { font-variant-numeric: tabular-nums; }
        .mq-win-reset .cd-value { font-size: 0.74rem; font-weight: 600; color: var(--text-secondary); }
        .mq-foot {
          display: flex; justify-content: space-between; align-items: center; gap: 0.35rem 0.75rem;
          flex-wrap: wrap; font-size: 0.72rem; color: var(--text-muted); margin-top: auto;
        }

        /* Trend */
        .mode-radio { position: absolute; opacity: 0; pointer-events: none; }
        .mode-switch {
          display: inline-flex; align-items: center; gap: 2px;
          background: var(--panel); border: 1px solid var(--card-border);
          border-radius: 9px; padding: 3px;
        }
        .mode-switch label {
          font-size: 0.78rem; font-weight: 500; padding: 0.24rem 0.7rem;
          border-radius: 6px; cursor: pointer; color: var(--text-secondary);
          transition: color 0.15s, background 0.15s, box-shadow 0.15s;
        }
        .mode-switch label:hover { color: var(--text-primary); }
        #tm-person:checked ~ .section-head label[for="tm-person"],
        #tm-model:checked ~ .section-head label[for="tm-model"],
        #tm-agent:checked ~ .section-head label[for="tm-agent"] {
          background: var(--card-bg); color: var(--text-primary); font-weight: 600;
          box-shadow: 0 1px 2px rgb(0 0 0 / 0.06), 0 0 0 1px var(--card-border);
        }
        #tm-person:focus-visible ~ .section-head label[for="tm-person"],
        #tm-model:focus-visible ~ .section-head label[for="tm-model"],
        #tm-agent:focus-visible ~ .section-head label[for="tm-agent"] { outline: 2px solid var(--accent); outline-offset: 1px; }
        .trend-panel { display: none; }
        #tm-person:checked ~ .trend-person, #tm-model:checked ~ .trend-model, #tm-agent:checked ~ .trend-agent { display: block; }
        .chart-legend { display: flex; flex-wrap: wrap; gap: 0.35rem 1.15rem; margin-bottom: 0.7rem; font-size: 0.8rem; color: var(--text-secondary); }
        .legend-item { display: inline-flex; align-items: center; gap: 0.38rem; min-width: 0; overflow-wrap: break-word; }
        .legend-item .color-dot { width: 8px; height: 8px; }
        .chart-scroll { overflow-x: auto; -webkit-overflow-scrolling: touch; }
        .chart-svg { display: block; width: 100%; height: auto; }
        .chart-svg text { font-family: var(--font-mono); }
        .chart-svg .hit { fill: transparent; cursor: pointer; }
        .chart-svg .hit:focus { outline: none; }
        .chart-svg .hit:hover, .chart-svg .hit.on, .chart-svg .hit:focus-visible { fill: var(--text-muted); fill-opacity: 0.12; }
        .chart-svg .hit:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
        .chart-tooltip {
          position: fixed; z-index: 20; pointer-events: none;
          min-width: 15.5rem; width: max-content; max-width: min(26rem, calc(100vw - 1.5rem));
          padding: 0.7rem 0.85rem; border: 1px solid var(--card-border); border-radius: 10px;
          background: var(--card-bg); color: var(--text-primary); box-shadow: var(--shadow-lg);
          font-size: 0.8rem; line-height: 1.45; word-break: normal; overflow-wrap: break-word;
        }
        .tooltip-date { font-weight: 600; color: var(--text-secondary); margin-bottom: 0.12rem; }
        .tooltip-row {
          display: flex; align-items: baseline; justify-content: space-between;
          flex-wrap: wrap; gap: 0.2rem 1rem; margin-top: 0.3rem;
        }
        .tooltip-row strong {
          white-space: nowrap; font-family: var(--font-mono); font-variant-numeric: tabular-nums;
          margin-left: auto;
        }
        .tooltip-total { margin-bottom: 0.4rem; padding-bottom: 0.4rem; border-bottom: 1px solid var(--card-border); }
        .tooltip-label {
          display: inline-flex; align-items: center; gap: 0.4rem;
          flex: 1 1 auto; min-width: 6.5rem; word-break: normal; overflow-wrap: break-word;
        }
        .tooltip-label .color-dot { width: 7px; height: 7px; flex-shrink: 0; }

        /* Ranking */
        .rank-mobile-sort { display: none; align-items: center; justify-content: flex-end; gap: 0.45rem; margin-bottom: 0.5rem; font-size: 0.78rem; color: var(--text-muted); }
        .mobile-sort-select {
          background: var(--panel); border: 1px solid var(--card-border); color: var(--text-primary);
          border-radius: 6px; padding: 0.25rem 0.5rem; font-size: 0.78rem;
        }
        .rank-table { font-size: 0.86rem; }
        .rank-line, .rank-head {
          display: grid; align-items: center; gap: 0.5rem 0.7rem;
          grid-template-columns: minmax(125px, 1.4fr) 82px 92px minmax(118px, 1fr) 74px minmax(105px, 1.15fr) 112px 124px;
          padding: 0.65rem 0.5rem;
        }
        .rank-head { font-size: 0.74rem; font-weight: 500; color: var(--text-muted); border-bottom: 1px solid var(--card-border); padding-top: 0; padding-bottom: 0.5rem; }
        .rank-head .c-share, .rank-line .c-share,
        .rank-head .c-model, .rank-line .c-model { padding-left: 0.35rem; }
        .sort-btn { all: unset; cursor: pointer; white-space: nowrap; }
        .sort-btn:hover, .sort-btn[aria-sort] { color: var(--text-primary); }
        .sort-btn:focus-visible { outline: 2px solid var(--accent); border-radius: 3px; }
        .sort-btn[aria-sort="descending"]::after { content: " ↓"; }
        .sort-btn[aria-sort="ascending"]::after { content: " ↑"; }
        .rank-row { border-bottom: 1px solid var(--card-border); }
        .rank-row:last-child { border-bottom: none; }
        .rank-row > summary { list-style: none; cursor: pointer; border-radius: 6px; transition: background 0.12s; }
        .rank-row > summary::-webkit-details-marker { display: none; }
        .rank-row > summary:hover, .rank-row[open] > summary { background: var(--panel); }
        .rank-row > summary:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
        .row-chevron {
          font-size: 0.72rem; color: var(--text-muted); display: inline-block; flex-shrink: 0;
          width: 0.85em; text-align: center; transition: transform 0.15s ease, color 0.15s ease;
        }
        .rank-row[open] > summary .row-chevron { transform: rotate(90deg); color: var(--text-primary); }
        .cell { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .cell.share-cell { overflow: visible; }
        .cell-name { display: flex; align-items: center; gap: 0.45rem; }
        .member-title { font-weight: 600; color: var(--text-primary); overflow: hidden; text-overflow: ellipsis; }
        .member-label { font-size: 0.75rem; color: var(--text-muted); overflow: hidden; text-overflow: ellipsis; }
        .cell-num { text-align: right; font-family: var(--font-mono); font-variant-numeric: tabular-nums; }
        .rank-line .c-tokens { font-weight: 600; color: var(--text-primary); }
        .rank-line .c-cost { color: var(--text-muted); font-size: 0.82rem; }
        .rank-line .c-change { font-size: 0.82rem; }
        .rank-line .c-model { font-family: var(--font-mono); font-size: 0.77rem; color: var(--text-secondary); }
        .share-cell { display: flex; align-items: center; gap: 0.45rem; }
        .share-bar-bg { flex: 1; height: 6px; background: var(--track-bg); border-radius: 999px; overflow: hidden; min-width: 34px; }
        .share-bar-fill { height: 100%; border-radius: 999px; }
        .share-pct {
          font-family: var(--font-mono); font-size: 0.78rem; color: var(--text-muted);
          min-width: 3.6em; flex-shrink: 0; white-space: nowrap; text-align: right; font-variant-numeric: tabular-nums;
        }
        .cell-small { font-size: 0.78rem; color: var(--text-secondary); }
        .badge { font-size: 0.72rem; padding: 0.16rem 0.5rem; border-radius: 5px; font-weight: 500; white-space: nowrap; }
        .badge-active { background: var(--green-bg); color: var(--green-text); }
        .badge-stale { background: var(--red-bg); color: var(--red-text); }
        .badge-never { background: var(--badge-bg); color: var(--text-muted); }
        .rank-zero { border-top: 1px solid var(--card-border); }
        .rank-zero > summary { cursor: pointer; padding: 0.65rem 0.5rem; font-size: 0.82rem; color: var(--text-muted); }
        .rank-zero .rank-row:last-child { border-bottom: none; }
        .rank-detail {
          padding: 0.75rem 0.9rem 1.05rem 1.85rem;
          background: color-mix(in srgb, var(--panel) 42%, var(--card-bg));
          border-top: 1px solid var(--card-border);
        }
        .detail-meta { display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; font-size: 0.78rem; color: var(--text-muted); margin-bottom: 0.65rem; }
        .detail-plans {
          display: flex; flex-wrap: wrap; align-items: center; gap: 0.45rem 1rem;
          margin-bottom: 0.8rem; padding: 0.52rem 0.72rem;
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
        }
        .detail-strip-group { display: flex; align-items: center; flex-wrap: wrap; gap: 0.35rem 0.5rem; min-width: 0; }
        .detail-plans-label { font-size: 0.74rem; font-weight: 600; color: var(--text-muted); white-space: nowrap; }
        .detail-plan-pills { display: flex; flex-wrap: wrap; gap: 0.32rem 0.4rem; align-items: center; min-width: 0; }
        .plan-pill, .quota-pill {
          display: inline-flex; align-items: center; gap: 0.34rem; flex-wrap: wrap;
          background: var(--panel); border: 1px solid var(--card-border); color: var(--text-primary);
          font-size: 0.74rem; line-height: 1.35; border-radius: 999px; padding: 0.14rem 0.55rem;
          max-width: 100%;
        }
        .plan-dot { width: 7px; height: 7px; }
        .plan-agent, .quota-pill-agent { color: var(--text-secondary); font-weight: 500; }
        .plan-name { font-weight: 600; color: var(--text-primary); }
        .quota-pill-win { color: var(--text-muted); font-family: var(--font-mono); font-size: 0.72rem; font-variant-numeric: tabular-nums; }
        .quota-pill-win strong { font-weight: 600; }
        .member-scope { overflow-wrap: anywhere; }
        .legacy-note { color: var(--amber); }
        .detail-grid { display: grid; grid-template-columns: minmax(0, 1.45fr) minmax(0, 1fr); gap: 1.15rem; }
        .detail-block h4 { font-size: 0.78rem; font-weight: 600; color: var(--text-secondary); margin-bottom: 0.5rem; }
        .detail-wide { grid-column: 1 / -1; }
        .detail-table-card {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.25rem 0.8rem; box-shadow: var(--shadow);
        }
        .mini-table { width: 100%; border-collapse: collapse; font-size: 0.8rem; table-layout: fixed; }
        .mini-table td, .mini-table th {
          padding: 0.48rem 0.3rem; text-align: left; border-bottom: 1px solid var(--card-border);
          overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
        }
        .mini-table th { font-size: 0.73rem; color: var(--text-muted); font-weight: 500; padding-top: 0.4rem; padding-bottom: 0.4rem; }
        .mini-table tr:last-child td { border-bottom: none; }
        .mini-table .detail-model-cell { display: flex; align-items: center; gap: 0.45rem; min-width: 0; }
        .mini-table .detail-model-dot { width: 7px; height: 7px; }
        .mini-table .detail-model-name {
          font-family: var(--font-mono); font-size: 0.79rem; font-weight: 500; color: var(--text-primary);
          overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
        }
        .mini-table .detail-bar-col { width: 72px; }
        .detail-mini-track { width: 100%; height: 5px; background: var(--track-bg); border-radius: 999px; overflow: hidden; }
        .detail-mini-fill { height: 100%; border-radius: 999px; }
        .mini-table .text-right { text-align: right; width: 6.2em; font-family: var(--font-mono); font-variant-numeric: tabular-nums; }
        .mini-table td.detail-tok { font-weight: 600; color: var(--text-primary); }
        .mini-table td.detail-cost { color: var(--text-muted); }
        .other-row td, .other-row .detail-model-name { color: var(--text-muted); }
        .device-list { display: flex; flex-direction: column; gap: 0.55rem; }
        .device-item {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.65rem 0.8rem; font-size: 0.78rem; box-shadow: var(--shadow);
        }
        .device-item-top { display: flex; justify-content: space-between; align-items: baseline; gap: 0.5rem; flex-wrap: wrap; }
        .device-name { font-weight: 600; color: var(--text-primary); overflow-wrap: break-word; }
        .device-totals {
          font-family: var(--font-mono); font-weight: 600; color: var(--text-primary);
          white-space: nowrap; font-variant-numeric: tabular-nums;
        }
        .device-pills { display: flex; flex-wrap: wrap; gap: 0.3rem; margin-top: 0.38rem; }
        .device-pill {
          display: inline-block; background: var(--pill-bg); color: var(--pill-text);
          font-family: var(--font-mono); font-size: 11px; line-height: 1.35;
          border-radius: 5px; padding: 1.5px 6px; white-space: nowrap;
        }
        .device-item-meta {
          color: var(--text-muted); margin-top: 0.35rem; display: flex; flex-wrap: wrap;
          gap: 0.15rem 0.75rem; font-size: 0.73rem; font-family: var(--font-mono);
          font-variant-numeric: tabular-nums; overflow-wrap: break-word;
        }
        .mini-chart-panel {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.65rem 0.85rem; box-shadow: var(--shadow);
        }
        .mini-svg { display: block; width: 100%; height: 48px; }
        .mini-axis {
          display: flex; justify-content: space-between; gap: 0.5rem;
          font-family: var(--font-mono); font-size: 0.71rem; color: var(--text-muted);
          margin-top: 0.3rem; font-variant-numeric: tabular-nums;
        }

        /* Analysis */
        .insight-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(175px, 1fr)); gap: 0.75rem; margin-bottom: 0.5rem; }
        .insight-grid-3 { grid-template-columns: repeat(3, minmax(0, 1fr)); }
        .insight {
          background: var(--card-bg); border: 1px solid var(--card-border); border-radius: 10px;
          padding: 0.85rem 1rem; box-shadow: var(--shadow); min-width: 0;
        }
        .insight-label { font-size: 0.76rem; font-weight: 500; color: var(--text-muted); margin-bottom: 0.25rem; }
        .insight-value {
          font-family: var(--font-mono); font-size: 1.18rem; font-weight: 700; line-height: 1.25;
          letter-spacing: -0.02em; overflow-wrap: anywhere; font-variant-numeric: tabular-nums;
        }
        .insight-detail { font-size: 0.74rem; color: var(--text-muted); margin-top: 0.25rem; }
        .model-rank-table { display: flex; flex-direction: column; }
        .mr-head, .mr-row {
          display: grid; align-items: center; gap: 0.45rem 0.8rem;
          grid-template-columns: minmax(165px, 1.45fr) minmax(72px, 108px) minmax(88px, 128px) 52px 80px 88px 54px;
          padding: 0.66rem 0.35rem;
        }
        .mr-head {
          font-size: 0.73rem; font-weight: 500; color: var(--text-muted);
          border-bottom: 1px solid var(--card-border); padding-top: 0; padding-bottom: 0.45rem;
        }
        .mr-head .mr-h-right { text-align: right; }
        .mr-row { border-bottom: 1px solid var(--card-border); border-radius: 6px; transition: background 0.12s; }
        .mr-row:last-child { border-bottom: none; }
        .mr-row:hover { background: var(--panel); }
        .mr-row.other-row, .mr-row.other-row .mr-model-name { color: var(--text-muted); }
        .mr-name { display: flex; align-items: center; gap: 0.5rem; min-width: 0; }
        .mr-model-name {
          font-family: var(--font-mono); font-size: 0.83rem; font-weight: 600; color: var(--text-primary);
          overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
        }
        .mr-provider { display: flex; align-items: center; min-width: 0; }
        .model-provider-pill { font-size: 11px; padding: 2px 7px; }
        .mr-users { text-align: right; white-space: nowrap; }
        .model-users-pill {
          display: inline-block; background: var(--pill-bg); color: var(--text-muted);
          font-family: var(--font-mono); font-size: 11px; line-height: 1.35;
          border-radius: 5px; padding: 1.5px 6px; font-variant-numeric: tabular-nums;
        }

        /* Heatmap */
        .heat-wrap { max-width: 580px; }
        .heat { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: 5px 8px; }
        .heat-months { display: grid; gap: 5px; font-family: var(--font-mono); font-size: 0.72rem; color: var(--text-muted); }
        .heat-months span { white-space: nowrap; }
        .heat-days { display: grid; align-items: center; grid-template-rows: repeat(7, 30px); gap: 5px; font-size: 0.68rem; color: var(--text-muted); }
        .heat-grid { display: grid; grid-template-rows: repeat(7, 30px); grid-auto-flow: column; gap: 5px; }
        .heat-cell {
          border-radius: 5px; background: var(--heat-0);
          border: 1px solid color-mix(in srgb, var(--card-border) 60%, transparent);
          cursor: pointer; transition: transform 0.1s ease, border-color 0.12s ease;
        }
        .heat-cell:not(.blank):hover, .heat-cell:not(.blank):focus-visible, .heat-cell.on { transform: scale(1.06); outline: none; }
        .heat-cell:not(.blank):focus-visible { box-shadow: 0 0 0 2px var(--accent); }
        .heat-cell.l1 { background: var(--heat-1); }
        .heat-cell.l2 { background: var(--heat-2); }
        .heat-cell.l3 { background: var(--heat-3); }
        .heat-cell.l4 { background: var(--heat-4); }
        .heat-cell.blank { background: transparent; border-color: transparent; cursor: default; }
        .heat-cell.today { box-shadow: 0 0 0 2px var(--card-bg), 0 0 0 4px var(--text-primary); }
        .heat-foot { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 0.4rem 1rem; margin-top: 0.8rem; }
        .heat-legend { display: flex; align-items: center; gap: 4px; font-size: 0.72rem; color: var(--text-muted); }
        .heat-summary { font-family: var(--font-mono); font-size: 0.77rem; color: var(--text-secondary); font-variant-numeric: tabular-nums; }
        .heat-legend .heat-cell { width: 12px; height: 12px; display: inline-block; cursor: default; border-radius: 3px; }

        @media (max-width: 760px) {
          body { padding: 1rem 0.75rem 2.5rem 0.75rem; }
          h1 { font-size: 1.35rem; }
          .header-right { width: 100%; justify-content: flex-start; padding-top: 0; }
          .range-tabs-wrap { margin-left: -0.75rem; margin-right: -0.75rem; padding-left: 0.75rem; padding-right: 0.75rem; position: sticky; }
          .range-tabs-wrap::after {
            content: ""; position: absolute; right: 0; top: 0; bottom: 0; width: 28px;
            background: linear-gradient(to right, transparent, var(--bg)); pointer-events: none;
          }
          .range-tabs { display: flex; max-width: 100%; flex-wrap: nowrap; overflow-x: auto; scrollbar-width: none; }
          .range-tabs::-webkit-scrollbar { display: none; }
          .card { padding: 1rem; }
          .dist-card { padding: 0.95rem 1rem; }
          .bd-card { padding: 0.25rem 0.95rem; }
          .bd-row {
            grid-template-columns: minmax(0, 1fr) auto auto;
            grid-template-areas:
              "name tokens cost"
              "bar bar pct"
              "pills pills pills";
            gap: 0.4rem 0.55rem; padding: 0.78rem 0.25rem; margin: 0 -0.25rem;
          }
          .bd-name { grid-area: name; }
          .bd-tokens { grid-area: tokens; font-size: 0.84rem; }
          .bd-cost { grid-area: cost; font-size: 0.78rem; }
          .bd-bar-wrap { grid-area: bar; }
          .bd-pct { grid-area: pct; font-size: 0.78rem; }
          .bd-pills { grid-area: pills; }
          .bd-pills:empty { display: none; }
          .bd-drilldown { margin-left: 0; padding: 0.55rem 0.65rem 0.35rem 0.65rem; }
          .bd-drill-row {
            grid-template-columns: minmax(0, 1fr) auto auto;
            grid-template-areas:
              "name tokens cost"
              "bar bar pct"
              "pills pills pills";
            gap: 0.35rem 0.5rem; padding: 0.6rem 0.05rem;
          }
          .filter-bar { padding: 0.6rem 0.8rem; }
          .stat-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0.6rem; }
          .stat-grid .stat:first-child { grid-column: 1 / -1; }
          .stat { padding: 0.8rem 0.9rem; }
          .stat-value { font-size: 1.25rem; }
          .pool-window { padding: 0.55rem 0.65rem; }
          .mq-grid { grid-template-columns: minmax(0, 1fr); gap: 0.65rem; }
          .mq-card { padding: 0.75rem 0.8rem; }
          .reset-countdown { flex-wrap: nowrap; justify-content: space-between; gap: 0.35rem; }
          .insight-grid, .insight-grid-3 { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0.5rem; }
          .insight-value { font-size: 0.95rem; }
          .heat-wrap { max-width: 100%; }
          .heat-days, .heat-grid { grid-template-rows: repeat(7, 22px); gap: 3px; }
          .heat-months { gap: 3px; }
          .heat-cell { border-radius: 4px; }
          .rank-mobile-sort { display: flex; }
          .rank-head { display: none; }
          .rank-line {
            grid-template-columns: minmax(0, 1fr) auto auto;
            grid-template-areas: "name tokens cost" "share change status";
            column-gap: 0.55rem; row-gap: 0.35rem; padding: 0.65rem 0.25rem;
          }
          .c-name { grid-area: name; }
          .c-tokens { grid-area: tokens; font-weight: 600; }
          .c-cost { grid-area: cost; }
          .rank-line .c-cost::before { content: none; }
          .c-share { grid-area: share; padding-left: 0 !important; }
          .c-change { grid-area: change; }
          .c-status { grid-area: status; text-align: right; }
          .c-status .badge { font-size: 0.68rem; padding: 0.12rem 0.36rem; }
          .c-model, .c-last { display: none; }
          .rank-detail { padding: 0.45rem 0.45rem 0.9rem 0.45rem; }
          .detail-grid { grid-template-columns: minmax(0, 1fr); }
          .mini-table .detail-bar-col { display: none; }
          .mr-head { display: none; }
          .mr-row {
            grid-template-columns: minmax(0, 1fr) auto auto;
            grid-template-areas:
              "name tokens cost"
              "bar bar pct"
              "provider provider users";
            gap: 0.35rem 0.5rem; padding: 0.68rem 0.15rem;
          }
          .mr-name { grid-area: name; }
          .mr-row .bd-tokens { grid-area: tokens; font-size: 0.84rem; }
          .mr-row .bd-cost { grid-area: cost; font-size: 0.78rem; }
          .mr-row .bd-bar-wrap { grid-area: bar; }
          .mr-row .bd-pct { grid-area: pct; font-size: 0.78rem; }
          .mr-provider { grid-area: provider; }
          .mr-users { grid-area: users; }
        }
""" + phone_view.DASHBOARD_PHONE_CSS


def _e(value) -> str:
    return html.escape(str(value), quote=True)


def _md(iso: Optional[str]) -> str:
    """'2026-11-20' -> '11/20'; '2026-11' -> '2026-11'."""
    if not iso:
        return ""
    if len(iso) == 10:
        return iso[5:7] + "/" + iso[8:10]
    return iso


def format_change(change_pct: Optional[float], cur: int, prev: Optional[int]) -> tuple:
    """(text, css class) for a ±% comparison."""
    if prev is None:
        return "—", ""
    if prev <= 0:
        return ("新增", "up") if cur > 0 else ("—", "")
    if change_pct is None or abs(change_pct) < 0.05:
        return "0.0%", ""
    return f"{change_pct:+.1f}%", "up" if change_pct > 0 else "down"


def range_title(rng: dict) -> str:
    label = rng["label"]
    if rng["key"] == "all":
        return label
    start, end = rng.get("start"), rng.get("end")
    if start == end:
        return f"{label} · {_md(start)}"
    return f"{label} · {_md(start)} – {_md(end)}"


@functools.lru_cache(maxsize=1)
def dashboard_js_version() -> str:
    """Content hash for the script URL, so a CDN never serves a stale or cached-404 copy."""
    path = os.path.join(os.path.dirname(__file__), "static", "dashboard.js")
    try:
        with open(path, "rb") as fh:
            return hashlib.sha256(fh.read()).hexdigest()[:12]
    except OSError:
        return "0"


def embed_json(obj) -> str:
    """JSON safe inside <script type="application/json">: no '<', '>' or '&' survive."""
    text = json.dumps(obj, ensure_ascii=False, separators=(",", ":"))
    return (text.replace("&", "\\u0026").replace("<", "\\u003c").replace(">", "\\u003e")
            .replace("\u2028", "\\u2028").replace("\u2029", "\\u2029"))


def format_approx_cost(cost: float) -> str:
    """Compact estimated API cost like '≈ $1,220', '≈ $3.50', or '≈ $0'."""
    val = float(cost or 0.0)
    if val <= 0:
        return "≈ $0"
    if val >= 10:
        return f"≈ ${int(fixed(val, 0)):,}"
    return f"≈ ${val:,.2f}"


# ---------------------------------------------------------------- range view

def render_overview(rng: Optional[dict], key: str, antigravity_enabled: bool = True) -> str:
    if rng is None:
        empty_msg = (
            "暂无 Google AI Ultra 额度重置时间，无法计算「重置以来」。"
            if antigravity_enabled
            else "暂无额度重置时间，无法计算「重置以来」。"
        )
        return ('<section class="card"><div class="section-head"><h2 class="section-title">'
                f'{_e(ranges.RANGE_LABELS[key])}</h2></div>'
                f'<div class="empty-state">{empty_msg}</div></section>')
    tot = rng["total"]
    tokens = tot["tokens"]["total"]
    out = ['<section class="overview-card water-hero">', '<div class="section-head">',
           f'<h2 class="section-title">{_e(range_title(rng))}</h2>']
    if rng.get("note"):
        out.append(f'<span class="range-note">{_e(rng["note"])}</span>')
    out.append('</div><div class="stat-grid">')

    def stat(label, value, sub, cls=""):
        cls_attr = f' {cls}' if cls else ""
        out.append(f'<div class="stat"><div class="stat-label">{_e(label)}</div>'
                   f'<div class="stat-value{cls_attr}">{_e(value)}</div>'
                   f'<div class="stat-sub">{_e(sub)}</div></div>')

    stat("总 token", format_tokens(tokens), "API 估算 " + format_cost(tot["cost"]))
    if rng.get("compare_label") and tot.get("prev_tokens") is not None:
        if rng.get("compare_mode") == "reference":
            stat(rng["compare_label"], format_tokens(tot["prev_tokens"]), "API 估算 " + format_cost(tot["prev_cost"] or 0.0))
        else:
            text, cls = format_change(tot["change_pct"], tokens, tot["prev_tokens"])
            stat(rng["compare_label"], text, f'{rng["compare_label"][1:]} {format_tokens(tot["prev_tokens"])}', cls)
    stat("活跃成员", f'{rng["active_members"]}/{rng["member_count"]}', "该时段有用量")
    if rng["elapsed_days"] > 1:
        stat("日均 token", format_tokens(rng["daily_avg"]), f'按 {rng["elapsed_days"]} 天')
    # The peak only says something when usage is spread over more than one day/month.
    if rng.get("peak") and rng["elapsed_days"] > 1 and rng["peak"]["tokens"] < tokens:
        peak = rng["peak"]
        stat("峰值日" if rng["bucket"] == "day" else "峰值月", format_tokens(peak["tokens"]), _md(peak["key"]))
    out.append(f'</div><p class="cost-notice">{_e(COST_NOTE)}</p></section>')
    return "".join(out)


PROVIDER_DISPLAY_NAMES = {
    "anthropic": "Anthropic",
    "openai": "OpenAI",
    "google": "Google",
    "xai": "xAI",
    "deepseek": "DeepSeek",
    "minimax": "MiniMax",
    "qwen": "Qwen",
    "moonshot": "Moonshot",
    "kimi": "Kimi",
    "zhipu": "Zhipu",
    "glm": "GLM",
    "alibaba": "Alibaba",
    "bytedance": "ByteDance",
    "volcengine": "Volcengine",
    "mistral": "Mistral",
    "cohere": "Cohere",
    "meta": "Meta",
    "groq": "Groq",
    "perplexity": "Perplexity",
    "together": "Together",
    "openrouter": "OpenRouter",
    "github": "GitHub",
    "cursor": "Cursor",
    "trae": "Trae",
    "qoder": "Qoder",
    "other": "Other",
}


def _infer_provider_key(model: str) -> str:
    m = (model or "").strip().lower()
    if not m:
        return ""
    if "claude" in m:
        return "anthropic"
    if m.startswith(("gpt", "o1", "o3", "o4", "codex")) or "chatgpt" in m:
        return "openai"
    if "gemini" in m or "gemma" in m:
        return "google"
    if "grok" in m:
        return "xai"
    if "deepseek" in m:
        return "deepseek"
    if "minimax" in m:
        return "minimax"
    if "qwen" in m:
        return "qwen"
    if "kimi" in m or "moonshot" in m:
        return "moonshot"
    if "glm" in m or "zhipu" in m:
        return "zhipu"
    if "mistral" in m or "codestral" in m:
        return "mistral"
    return ""


def _provider_display_name(provider: str, model: str = "") -> str:
    raw = (provider or "").strip() or _infer_provider_key(model)
    if not raw:
        return ""
    return PROVIDER_DISPLAY_NAMES.get(raw.lower(), raw)


def _model_provider_color(row: dict, fallback_idx: int = 0) -> str:
    if row.get("other"):
        return "var(--text-muted)"
    if row.get("provider_color"):
        return str(row["provider_color"])
    provider = str(row.get("provider") or "").strip() or _infer_provider_key(str(row.get("model") or ""))
    if provider:
        return ranges.provider_color(provider, fallback_idx)
    return ranges.SERIES_PALETTE[fallback_idx % len(ranges.SERIES_PALETTE)]


def _breakdown_color(kind: str, row: dict, idx: int) -> str:
    if row.get("color"):
        return str(row["color"])
    key = row.get("key") or row.get("label") or ""
    if kind == "agents":
        return ranges.agent_color(str(key), idx)
    return ranges.provider_color(str(key), idx)


def _breakdown_pills(kind: str, row: dict) -> tuple:
    """Return (displayed_pills, overflow_count, pill_extra_class)."""
    models = row.get("models") or []
    if kind == "providers":
        total = row.get("models_total")
        total_count = int(total) if total is not None else len(models)
        shown = [str(m) for m in models[:4]]
        return shown, max(0, total_count - len(shown)), ""
    if models:
        total = row.get("models_total")
        total_count = int(total) if total is not None else len(models)
        shown = [str(m) for m in models[:4]]
        return shown, max(0, total_count - len(shown)), ""
    members = row.get("members") or []
    if members:
        shown = [str(m) for m in members[:4]]
        return shown, max(0, len(members) - len(shown)), " bd-pill-member"
    users = int(row.get("users") or 0)
    if users > 0:
        return [f"{users} 人"], 0, " bd-pill-member"
    return [], 0, ""


def render_breakdown(rng: dict, kind: str) -> str:
    """Full-width cv.paytonpei.top-style distribution bar + detailed table."""
    is_agents = kind == "agents"
    filter_kind = "agent" if is_agents else "provider"
    rows = rng.get("agents") if is_agents else rng.get("providers")
    rows = rows or []
    title = "按代理 Token 分布" if is_agents else "按服务商 Token 分布"
    empty_msg = "该时段暂无代理用量明细" if is_agents else "该时段暂无服务商用量明细"
    total_tokens = (rng.get("total") or {}).get("tokens", {}).get("total", 0)
    if total_tokens <= 0 and rows:
        total_tokens = sum(int(r.get("tokens") or 0) for r in rows)

    if not rows:
        return (
            f'<section class="card breakdown-empty" data-breakdown="{kind}">'
            f'<div class="dist-head"><h2 class="dist-title">{title}</h2>'
            f'<span class="dist-total">0 tokens</span></div>'
            f'<div class="empty-state">{empty_msg}</div></section>'
        )

    out = [f'<section class="breakdown-group" data-breakdown="{kind}" aria-label="{title}">']
    out.append('<div class="card dist-card">')
    out.append(
        f'<div class="dist-head"><div class="dist-head-left"><h2 class="dist-title">{title}</h2>'
        '<span class="dist-hint">点击筛选成员与明细</span></div>'
        f'<span class="dist-total">{_e(format_tokens(total_tokens))} tokens</span></div>'
    )
    out.append(f'<div class="seg-bar dist-bar" role="group" aria-label="{title}">')
    for idx, row in enumerate(rows):
        tok = int(row.get("tokens") or 0)
        if tok <= 0:
            continue
        color = _breakdown_color(kind, row, idx)
        row_key = str(row.get("key") or row.get("label") or "")
        label = str(row.get("label") or row.get("key") or "")
        share = float(row.get("share") or 0.0)
        cost_str = format_approx_cost(row.get("cost") or 0.0)
        tok_str = format_tokens(tok)
        aria = f"{label} {share:.1f}% · {tok_str} · {cost_str}"
        out.append(
            f'<div class="seg" role="button" tabindex="0" aria-pressed="false" '
            f'data-filter-kind="{filter_kind}" data-filter-key="{_e(row_key)}" '
            f'style="width: {min(100.0, share):.2f}%; background: {_e(color)};" '
            f'aria-label="{_e(aria)}" '
            f'data-tip-header="{_e(title)}" data-tip-title="{_e(label)}" '
            f'data-tip-share="{share:.1f}%" data-tip-tokens="{_e(tok_str)}" '
            f'data-tip-cost="{_e(cost_str)}" data-tip-color="{_e(color)}"></div>'
        )
    out.append('</div><div class="dist-legend">')
    for idx, row in enumerate(rows):
        color = _breakdown_color(kind, row, idx)
        row_key = str(row.get("key") or row.get("label") or "")
        label = str(row.get("label") or row.get("key") or "")
        share = float(row.get("share") or 0.0)
        out.append(
            f'<button type="button" class="dist-legend-item" aria-pressed="false" '
            f'data-filter-kind="{filter_kind}" data-filter-key="{_e(row_key)}">'
            f'<span class="color-dot bd-dot" style="background: {_e(color)};"></span>'
            f'<span class="dist-legend-name">{_e(label)}</span>'
            f'<span class="dist-legend-pct">{share:.1f}%</span></button>'
        )
    out.append('</div></div>')

    out.append('<div class="card bd-card"><div class="bd-table">')
    for idx, row in enumerate(rows):
        color = _breakdown_color(kind, row, idx)
        row_key = str(row.get("key") or row.get("label") or "")
        label = str(row.get("label") or row.get("key") or "")
        tok = int(row.get("tokens") or 0)
        share = float(row.get("share") or 0.0)
        cost_str = format_approx_cost(row.get("cost") or 0.0)
        pills, overflow, pill_extra = _breakdown_pills(kind, row)

        out.append('<div class="bd-item">')
        out.append(
            f'<div class="bd-row" role="button" tabindex="0" aria-pressed="false" aria-expanded="false" '
            f'data-filter-kind="{filter_kind}" data-filter-key="{_e(row_key)}" '
            f'style="--filter-color: {_e(color)};">'
        )
        out.append(
            f'<div class="bd-name"><span class="bd-chevron" aria-hidden="true">▸</span>'
            f'<span class="color-dot bd-dot" style="background: {_e(color)};"></span>'
            f'<span class="bd-label" title="{_e(label)}">{_e(label)}</span></div>'
        )
        out.append('<div class="bd-pills">')
        for pill in pills:
            out.append(f'<span class="bd-pill{pill_extra}" title="{_e(pill)}">{_e(pill)}</span>')
        if overflow > 0:
            out.append(f'<span class="bd-pill bd-pill-more">+{overflow}</span>')
        out.append('</div>')
        min_w = " min-width: 3px;" if tok > 0 else ""
        out.append(
            '<div class="bd-bar-wrap" aria-hidden="true"><div class="bd-bar-track">'
            f'<div class="bd-bar-fill" style="width: {min(100.0, share):.1f}%; background: {_e(color)};{min_w}"></div>'
            '</div></div>'
        )
        out.append(f'<div class="bd-pct">{share:.1f}%</div>')
        out.append(f'<div class="bd-tokens">{_e(format_tokens(tok))}</div>')
        out.append(f'<div class="bd-cost">{_e(cost_str)}</div>')
        out.append('</div></div>')
    out.append('</div></div></section>')
    return "".join(out)


def _nice_max(value: int) -> int:
    if value <= 0:
        return 1000
    magnitude = 10 ** max(0, len(str(int(value))) - 1)
    return int(((value + magnitude - 1) // magnitude) * magnitude)


def _top_rounded_clip_path(x: float, top_y: float, bot_y: float, bw: float, total_h: float) -> str:
    r = min(3.0, bw / 2.0, total_h)
    return (
        f"M{x:.1f},{bot_y:.1f} L{x:.1f},{top_y + r:.1f} "
        f"A{r:.1f},{r:.1f} 0 0 1 {x + r:.1f},{top_y:.1f} "
        f"L{x + bw - r:.1f},{top_y:.1f} "
        f"A{r:.1f},{r:.1f} 0 0 1 {x + bw:.1f},{top_y + r:.1f} "
        f"L{x + bw:.1f},{bot_y:.1f} Z"
    )


def render_trend_svg(
    chart: dict,
    series: List[dict],
    bucket: str,
    mode: str = "person",
    range_key: str = "",
    today_iso: Optional[str] = None,
) -> str:
    buckets = chart["buckets"]
    n = max(1, len(buckets))
    width = max(720, 70 + n * 24)
    height = 220
    ml, mr, mt, mb = 56, 12, 14, 28
    pw, ph = width - ml - mr, height - mt - mb
    slot = pw / n
    bw = min(slot * 0.7, 48.0)
    y_max = _nice_max(max(chart["totals"] or [0]))
    min_w = f' style="min-width: {max(520, n * 18 + 70)}px;"'

    defs = []
    bars = []
    labels = []
    step = max(1, math.ceil(n / 12))
    bot_y = mt + ph

    for i, b in enumerate(buckets):
        x = ml + i * slot + (slot - bw) / 2
        is_future = range_key == "this_week" and today_iso is not None and b > today_iso
        segments = []
        y_cur = bot_y
        total_h = 0.0
        for s in series:
            v = s["values"][i]
            if v <= 0:
                continue
            h = v / y_max * ph
            y_cur -= h
            total_h += h
            segments.append((y_cur, h, s["color"]))
        if segments and total_h > 0:
            clip_id = f"clip-{mode}-{i}"
            d = _top_rounded_clip_path(x, bot_y - total_h, bot_y, bw, total_h)
            defs.append(f'<clipPath id="{clip_id}"><path d="{d}"/></clipPath>')
            bars.append(f'<g clip-path="url(#{clip_id})">')
            for seg_y, seg_h, seg_color in segments:
                bars.append(
                    f'<rect x="{x:.1f}" y="{seg_y:.1f}" width="{bw:.1f}" height="{seg_h + 0.4:.1f}" fill="{_e(seg_color)}"/>'
                )
            bars.append('</g>')
        elif is_future:
            bars.append(
                f'<line x1="{x + bw * 0.25:.1f}" y1="{bot_y - 1:.1f}" x2="{x + bw * 0.75:.1f}" '
                f'y2="{bot_y - 1:.1f}" stroke="var(--bar-grid)" stroke-width="1.5" stroke-dasharray="2,2"/>'
            )

        if i % step == 0 or i == n - 1:
            op = ' fill-opacity="0.42"' if is_future else ""
            labels.append(
                f'<text x="{x + bw / 2:.1f}" y="{height - 9}" text-anchor="middle" '
                f'fill="var(--text-muted)" font-size="10"{op}>{_e(_md(b))}</text>'
            )

    out = [f'<svg class="chart-svg" viewBox="0 0 {width} {height}" role="group" aria-label="用量趋势图"{min_w}>']
    if defs:
        out.append('<defs>' + "".join(defs) + '</defs>')
    for frac in (0.0, 0.5, 1.0):
        y = mt + ph * (1 - frac)
        out.append(f'<line x1="{ml}" y1="{y:.1f}" x2="{width - mr}" y2="{y:.1f}" stroke="var(--bar-grid)" stroke-dasharray="3,3"/>')
        out.append(f'<text x="{ml - 8}" y="{y + 4:.1f}" text-anchor="end" fill="var(--text-muted)" font-size="11">{_e(format_tokens(int(y_max * frac)))}</text>')
    out.extend(bars)
    out.extend(labels)
    for i, b in enumerate(buckets):
        lines = [f'{b} 合计 {format_tokens(chart["totals"][i])} Token']
        for s in series:
            if s["values"][i] > 0:
                lines.append(f'{s["label"]} {format_tokens(s["values"][i])}')
        tab_index = 0 if i == len(buckets) - 1 else -1
        out.append(f'<rect class="hit" data-i="{i}" data-bar-width="{bw:.1f}" tabindex="{tab_index}" role="img" '
                   f'aria-label="{_e(" · ".join(lines))}" x="{ml + i * slot:.1f}" y="{mt}" width="{slot:.1f}" height="{ph}"/>')
    out.append('</svg>')
    return "".join(out)


def render_trend(rng: dict, mode: str = "person", today_iso: Optional[str] = None) -> str:
    chart = rng["chart"]
    out = ['<section class="card trend" id="trend">']
    for m, _ in TREND_MODES:
        checked = " checked" if m == mode else ""
        out.append(f'<input type="radio" class="mode-radio" name="trend-mode" id="tm-{m}" value="{m}"{checked}>')
    title = "每日用量趋势" if rng["bucket"] == "day" else "每月用量趋势"
    out.append(f'<div class="section-head"><h2 class="section-title">{title}</h2>'
               '<div class="mode-switch" role="radiogroup" aria-label="趋势分组">')
    for m, label in TREND_MODES:
        out.append(f'<label for="tm-{m}">{label}</label>')
    out.append('</div></div>')
    for m, _ in TREND_MODES:
        series = chart[m]
        out.append(f'<div class="trend-panel trend-{m}">')
        if not series:
            out.append('<div class="empty-state">该时段暂无用量</div></div>')
            continue
        out.append('<div class="chart-legend">')
        for s in series:
            out.append(f'<span class="legend-item"><span class="color-dot" style="background: {_e(s["color"])};"></span>{_e(s["label"])}</span>')
        out.append('</div><div class="chart-scroll">')
        out.append(render_trend_svg(chart, series, rng["bucket"], mode=m, range_key=rng.get("key", ""), today_iso=today_iso))
        out.append('</div></div>')
    out.append('</section>')
    return "".join(out)


def render_mini_svg(values: List[int], color: str, buckets: Optional[List[str]] = None) -> str:
    n = max(1, len(values))
    vmax = max(values or [0])
    denom = vmax or 1
    w = n * 10
    out = [f'<svg class="mini-svg" viewBox="0 0 {w} 48" preserveAspectRatio="none" role="img" aria-label="每日用量">']
    for i, v in enumerate(values):
        if v <= 0:
            continue
        h = max(1.5, v / denom * 46)
        out.append(f'<rect x="{i * 10 + 1}" y="{48 - h:.1f}" width="8" height="{h:.1f}" fill="{_e(color)}" rx="1"/>')
    out.append('</svg>')
    if buckets:
        out.append(
            f'<div class="mini-axis"><span>{_e(_md(buckets[0]))}</span>'
            f'<span>峰值 {_e(format_tokens(vmax))}</span>'
            f'<span>{_e(_md(buckets[-1]))}</span></div>'
        )
    return "".join(out)


def _short_window_label(label: str) -> str:
    if label == "5 小时额度":
        return "5h"
    if label == "周额度":
        return "周"
    return label


def _rank_row(row: dict, meta: dict, rng: dict) -> str:
    text, cls = format_change(row["change_pct"], row["tokens"], row["prev_tokens"])
    change_sort = row["change_pct"] if row["change_pct"] is not None else (1e12 if text == "新增" else -1e12)
    out = [f'<details class="rank-row" data-name="{_e(meta["name"])}" data-tokens="{row["tokens"]}" '
           f'data-cost="{row["cost"]}" data-change="{change_sort}" data-model="{_e(row["top_model"] or "")}" '
           f'data-last="{meta["received_ts"]}">',
           '<summary class="rank-line">',
           f'<div class="cell cell-name c-name"><span class="row-chevron" aria-hidden="true">▸</span>'
           f'<span class="color-dot" style="background: {_e(meta["color"])};"></span>'
           f'<div class="cell"><div class="member-title">{_e(meta["name"])}</div>']
    if meta.get("label"):
        out.append(f'<div class="member-label">{_e(meta["label"])}</div>')
    out.append('</div></div>')
    out.append(f'<div class="cell cell-num c-tokens">{_e(format_tokens(row["tokens"]))}</div>')
    out.append(f'<div class="cell cell-num c-cost">{_e(format_approx_cost(row["cost"]))}</div>')
    out.append(f'<div class="share-cell cell c-share"><div class="share-bar-bg"><div class="share-bar-fill" '
               f'style="width: {min(100.0, row["share"]):.1f}%; background: {_e(meta["color"])};"></div></div>'
               f'<span class="share-pct">{row["share"]:.1f}%</span></div>')
    cls_attr = f' {cls}' if cls else ""
    out.append(f'<div class="cell cell-num c-change{cls_attr}">{_e(text)}</div>')
    out.append(f'<div class="cell cell-small c-model">{_e(row["top_model"] or "—")}</div>')
    out.append(f'<div class="cell cell-small c-last">{_e(meta["received"])}</div>')
    out.append(f'<div class="cell c-status"><span class="{STATUS_CLASS[meta["status"]]}">{_e(STATUS_TEXT[meta["status"]])}</span></div>')
    out.append('</summary><div class="rank-detail"><div class="detail-meta">')
    out.append(f'<span>上次上报：{_e(meta["received"])}</span>')
    if meta.get("scope"):
        out.append(f'<span class="member-scope">{_e(meta["scope"])}</span>')
    if meta.get("legacy"):
        out.append(f'<span class="legacy-note">{meta["legacy"]} 台电脑使用旧版 Kanjo 未计入 — 请更新客户端以合并统计</span>')
    out.append('</div>')
    plans = meta.get("plans") or []
    quotas = meta.get("quotas") or []
    if plans or quotas:
        out.append('<div class="detail-plans">')
        if plans:
            out.append('<div class="detail-strip-group"><span class="detail-plans-label">订阅方案</span><div class="detail-plan-pills">')
            for p in plans:
                out.append(
                    f'<span class="plan-pill"><span class="color-dot plan-dot" style="background: {_e(p["color"])};"></span>'
                    f'<span class="plan-agent">{_e(p["label"])}</span>'
                    f'<span class="plan-name">{_e(p["plan"])}</span></span>'
                )
            out.append('</div></div>')
        if quotas:
            out.append('<div class="detail-strip-group"><span class="detail-plans-label">实时配额</span><div class="detail-plan-pills">')
            for q in quotas:
                tip_parts = [q["agent_label"]]
                if q.get("plan_label"):
                    tip_parts.append(q["plan_label"])
                if q.get("device_name"):
                    tip_parts.append(q["device_name"])
                out.append(
                    f'<span class="quota-pill" title="{_e(" · ".join(tip_parts))}">'
                    f'<span class="color-dot plan-dot" style="background: {_e(q["agent_color"])};"></span>'
                    f'<span class="quota-pill-agent">{_e(q["agent_label"])}</span>'
                )
                for w in q.get("windows") or ():
                    used = max(0.0, min(100.0, float(w["used_percent"])))
                    rem = 100.0 - used
                    short_lbl = _short_window_label(str(w["label"]))
                    out.append(
                        f'<span class="quota-pill-win">{_e(short_lbl)} '
                        f'<strong style="color: {_pct_color(used)};">余 {fixed(rem, 0)}%</strong></span>'
                    )
                out.append('</span>')
            out.append('</div></div>')
        out.append('</div>')
    out.append('<div class="detail-grid"><div class="detail-block"><h4>模型明细</h4>')
    if row["models"]:
        out.append('<div class="detail-table-card"><table class="mini-table detail-table"><thead><tr>'
                   '<th>模型</th><th class="detail-bar-col" aria-label="占比"></th>'
                   '<th class="text-right">Token</th><th class="text-right">API 估算</th></tr></thead><tbody>')
        for m_idx, mr in enumerate(row["models"]):
            other = ' class="other-row"' if mr.get("other") else ""
            m_color = _model_provider_color(mr, m_idx)
            m_share = float(mr.get("share") or 0.0)
            min_w = " min-width: 2px;" if mr.get("tokens", 0) > 0 else ""
            out.append(
                f'<tr{other}>'
                f'<td title="{_e(mr["model"])}"><div class="detail-model-cell">'
                f'<span class="color-dot detail-model-dot" style="background: {_e(m_color)};"></span>'
                f'<span class="detail-model-name">{_e(mr["model"])}</span></div></td>'
                f'<td class="detail-bar-col" aria-hidden="true"><div class="detail-mini-track">'
                f'<div class="detail-mini-fill" style="width: {min(100.0, m_share):.1f}%; background: {_e(m_color)};{min_w}"></div>'
                f'</div></td>'
                f'<td class="text-right detail-tok">{_e(format_tokens(mr["tokens"]))}</td>'
                f'<td class="text-right detail-cost">{_e(format_approx_cost(mr["cost"]))}</td></tr>'
            )
        out.append('</tbody></table></div>')
    else:
        out.append('<div class="muted">该时段暂无模型用量明细</div>')
    out.append('</div><div class="detail-block">')
    devices = meta.get("devices") or []
    if devices:
        out.append(f'<h4>{len(devices)} 台电脑</h4><div class="device-list">')
        for i, dev in enumerate(devices):
            dr = row["devices"][i] if i < len(row["devices"]) else {"tokens": 0, "cost": 0.0}
            out.append('<div class="device-item"><div class="device-item-top">'
                       f'<span class="device-name">{_e(dev["name"])}</span>'
                       f'<span class="device-totals">{_e(format_tokens(dr["tokens"]))} ({_e(format_cost(dr["cost"]))})</span>'
                       '</div><div class="device-pills">'
                       f'<span class="device-pill">{_e(dev["os"])}</span>'
                       f'<span class="device-pill">{_e(dev["version"])}</span>'
                       f'<span class="device-pill">{_e(dev["tz"])}</span>'
                       '</div><div class="device-item-meta">'
                       f'<span>上次上报：{_e(dev["received"])}</span>'
                       f'<span>累计 {_e(format_tokens(dev["all_tokens"]))} ({_e(format_cost(dev["all_cost"]))})</span>'
                       '</div></div>')
        out.append('</div>')
    else:
        out.append('<h4>电脑</h4><div class="muted">从未上报</div>')
    out.append('</div>')
    if rng["chart"]["buckets"]:
        out.append(f'<div class="detail-block detail-wide"><h4>{"每日" if rng["bucket"] == "day" else "每月"}用量</h4>'
                   '<div class="mini-chart-panel">')
        out.append(render_mini_svg(row["series"], meta["color"], rng["chart"]["buckets"]))
        out.append('</div></div>')
    out.append('</div></div></details>')
    return "".join(out)


RANK_COLUMNS = (
    ("name", "成员", "c-name"),
    ("tokens", "Token", "c-tokens cell-num"),
    ("cost", "API 估算", "c-cost cell-num"),
    ("tokens", "占比", "c-share"),
    ("change", "变化", "c-change cell-num"),
    ("model", "常用模型", "c-model"),
    ("last", "最后上报", "c-last"),
    (None, "状态", "c-status"),
)

MOBILE_SORT_OPTIONS = (
    ("tokens:descending", "Token ↓"),
    ("cost:descending", "API 估算 ↓"),
    ("change:descending", "变化 ↓"),
    ("name:ascending", "成员 A–Z"),
    ("last:descending", "最近上报 ↓"),
)


def render_ranking(rng: dict, member_meta: dict, *, settings_enabled: bool = True) -> str:
    out = ['<section class="card ranking" id="ranking"><div class="section-head"><h2 class="section-title">成员排行</h2>'
           '<span class="section-sub">点一行展开模型、电脑和每日用量</span></div>']
    rows = rng["members"]
    if not rows:
        if settings_enabled:
            step1_action = '<a href="/settings#members" class="onboarding-cta">前往添加成员 →</a>'
        else:
            step1_action = '<code class="onboarding-cmd">python -m family_server member add "成员名"</code>'
        out.append(
            '<div class="onboarding-card" role="region" aria-label="3 步快速开始">'
            '<div class="onboarding-head">'
            '<h3 class="onboarding-title">3 步快速开始</h3>'
            '<p class="onboarding-sub">尚未添加任何成员，按以下步骤即可接入全家设备并开始统计。</p>'
            '</div>'
            '<div class="onboarding-steps">'
            '<div class="onboarding-step">'
            '<div class="onboarding-step-head"><span class="onboarding-num">1</span>'
            '<div class="onboarding-step-title">添加成员并生成上报令牌</div></div>'
            '<p class="onboarding-step-desc">为每位家庭成员创建独立的上报令牌，用于标识设备和加密上报。</p>'
            f'{step1_action}'
            '</div>'
            '<div class="onboarding-step">'
            '<div class="onboarding-step-head"><span class="onboarding-num">2</span>'
            '<div class="onboarding-step-title">在成员设备上配置地址与令牌</div></div>'
            '<p class="onboarding-step-desc">在 Kanjo Mac / Windows 应用或 CLI 脚本中粘贴服务器地址与令牌，内网可直接使用局域网或 Tailscale 地址。</p>'
            '</div>'
            '<div class="onboarding-step">'
            '<div class="onboarding-step-head"><span class="onboarding-num">3</span>'
            '<div class="onboarding-step-title">完成上报并刷新看板</div></div>'
            '<p class="onboarding-step-desc">首次上报完成后刷新本页，即可查看全家按代理、服务商、模型与成员维度的用量和实时配额。</p>'
            '</div>'
            '</div></div></section>'
        )
        return "".join(out)
    out.append('<div class="rank-mobile-sort"><label for="mobile-sort-select">排序</label>'
               '<select id="mobile-sort-select" class="mobile-sort-select" aria-label="排序方式">')
    for val, lbl in MOBILE_SORT_OPTIONS:
        out.append(f'<option value="{val}">{lbl}</option>')
    out.append('</select></div>')
    out.append('<div class="rank-table"><div class="rank-head">')
    for sort_key, label, cls in RANK_COLUMNS:
        if sort_key is None:
            out.append(f'<div class="{cls}">{label}</div>')
        else:
            current = ' aria-sort="descending"' if (sort_key == "tokens" and label == "Token") else ""
            out.append(f'<div class="{cls}"><button type="button" class="sort-btn" data-sort="{sort_key}"{current}>{label}</button></div>')
    out.append('</div><div class="rank-body">')
    zero = []
    for row in rows:
        meta = member_meta[row["id"]]
        if row["tokens"] <= 0 and row["cost"] <= 0:
            zero.append((row, meta))
            continue
        out.append(_rank_row(row, meta, rng))
    out.append('</div>')
    if zero:
        out.append(f'<details class="rank-zero"><summary>另有 {len(zero)} 人无用量</summary>')
        for row, meta in zero:
            out.append(_rank_row(row, meta, rng))
        out.append('</details>')
    out.append('</div></section>')
    return "".join(out)


def _bar_list(rows: List[dict], compact: bool = False, colors: Optional[List[str]] = None) -> str:
    """Model ranking rendered in cv.paytonpei.top breakdown table style."""
    out = ['<div class="model-rank-table">',
           '<div class="mr-head"><div>模型</div><div>服务商</div><div>占比</div>'
           '<div class="mr-h-right">%</div><div class="mr-h-right">Token</div>'
           '<div class="mr-h-right">API 估算</div><div class="mr-h-right">人数</div></div>']
    for i, r in enumerate(rows):
        other = bool(r.get("other"))
        color = _model_provider_color(r, i)
        name = str(r.get("model") if "model" in r else r.get("label") or "")
        provider_label = "" if other else _provider_display_name(str(r.get("provider") or ""), name)
        tok = int(r.get("tokens") or 0)
        share = float(r.get("share") or 0.0)
        cost_str = format_approx_cost(r.get("cost") or 0.0)
        min_w = " min-width: 3px;" if tok > 0 else ""

        out.append(f'<div class="mr-row{" other-row" if other else ""}">')
        out.append(
            f'<div class="mr-name"><span class="color-dot bd-dot" style="background: {_e(color)};"></span>'
            f'<span class="mr-model-name" title="{_e(name)}">{_e(name)}</span></div>'
        )
        out.append('<div class="mr-provider">')
        if provider_label:
            out.append(f'<span class="bd-pill model-provider-pill">{_e(provider_label)}</span>')
        out.append('</div>')
        out.append(
            '<div class="bd-bar-wrap" aria-hidden="true"><div class="bd-bar-track">'
            f'<div class="bd-bar-fill" style="width: {min(100.0, share):.1f}%; background: {_e(color)};{min_w}"></div>'
            '</div></div>'
        )
        out.append(f'<div class="bd-pct">{share:.1f}%</div>')
        out.append(f'<div class="bd-tokens">{_e(format_tokens(tok))}</div>')
        out.append(f'<div class="bd-cost">{_e(cost_str)}</div>')
        users = r.get("users")
        if users is None:
            out.append('<div class="mr-users"></div>')
        else:
            out.append(f'<div class="mr-users"><span class="model-users-pill">{_e(users)} 人</span></div>')
        out.append('</div>')
    out.append('</div>')
    return "".join(out)


def _insight_value(ins: dict) -> tuple:
    if ins["key"] == "peak":
        return _md(ins["value"]), format_tokens(ins["tokens"])
    return ins["value"], ins.get("detail") or ""


def _insight_value_cls(ins: dict) -> str:
    if ins.get("key") != "projection":
        return ""
    raw = str(ins.get("value") or "").rstrip("%").strip()
    try:
        pct = float(raw)
    except ValueError:
        return ""
    if pct >= 100.0:
        return " up"
    if pct >= 85.0:
        return " warn"
    return ""


def render_analysis(rng: dict, antigravity_enabled: bool = True) -> str:
    out = ['<section class="card analysis" id="analysis"><div class="section-head"><h2 class="section-title">分析</h2></div>']
    insights = [ins for ins in rng["insights"] if antigravity_enabled or ins.get("key") != "projection"]
    if insights:
        grid_cls = "insight-grid insight-grid-3" if (len(insights) >= 6 and len(insights) % 3 == 0) else "insight-grid"
        out.append(f'<div class="{grid_cls}">')
        for ins in insights:
            value, detail = _insight_value(ins)
            v_cls = _insight_value_cls(ins)
            out.append(f'<div class="insight"><div class="insight-label">{_e(ins["label"])}</div>'
                       f'<div class="insight-value{v_cls}" title="{_e(value)}">{_e(value)}</div>'
                       f'<div class="insight-detail">{_e(detail)}</div></div>')
        out.append('</div>')
    out.append('<h3 class="sub-title">模型排行</h3>')
    if rng["models"]:
        out.append(_bar_list(rng["models"], compact=False, colors=ranges.SERIES_PALETTE))
    else:
        out.append('<div class="empty-state">该时段暂无模型用量明细</div>')
    out.append('</section>')
    return "".join(out)


def render_main(
    rng: Optional[dict],
    member_meta: dict,
    mode: str = "person",
    antigravity_enabled: bool = True,
    today_iso: Optional[str] = None,
    settings_enabled: bool = True,
) -> str:
    if rng is None:
        return ""
    return (
        render_breakdown(rng, "agents")
        + render_breakdown(rng, "providers")
        + render_trend(rng, mode, today_iso=today_iso)
        + render_ranking(rng, member_meta, settings_enabled=settings_enabled)
        + render_analysis(rng, antigravity_enabled=antigravity_enabled)
    )


# ---------------------------------------------------------------- static sections

def countdown_text(target: datetime, now: datetime) -> str:
    """Time left until ``target``; mirrored by countdownText() in static/dashboard.js."""
    secs = int((target - now).total_seconds())
    if secs <= 0:
        return "已到重置时间"
    days, rem = divmod(secs, 86400)
    hours, rem = divmod(rem, 3600)
    minutes = rem // 60
    if days > 0:
        return f"{days} 天 {hours} 小时 {minutes} 分"
    if hours > 0:
        return f"{hours} 小时 {minutes} 分"
    if minutes > 0:
        return f"{minutes} 分钟"
    return "不到 1 分钟"


def _countdown_html(target: datetime, now: datetime, cls: str) -> str:
    """A countdown the script keeps ticking; the server-rendered text is right at page load."""
    iso = target.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return f'<span class="{cls}" data-reset-at="{_e(iso)}">{_e(countdown_text(target, now))}</span>'


def _window_reset(w: dict) -> Optional[datetime]:
    reset_dt = parse_iso(w.get("resets_at"))
    if reset_dt is not None and reset_dt.tzinfo is None:
        reset_dt = reset_dt.replace(tzinfo=timezone.utc)
    return reset_dt


def _pct_color(pct: Optional[float]) -> str:
    if pct is None:
        return "var(--text-muted)"
    if pct >= 95.0:
        return "var(--red)"
    if pct >= 80.0:
        return "var(--amber)"
    return "var(--green)"


def _quota_source_text(source: dict, tz) -> str:
    device = f'（{source["device_name"]}）' if source.get("device_name") else ""
    received = format_dt(source["received_at"], tz) if source.get("received_at") else "—"
    return f'数据来自 {source["member_name"]} 的最新上报{device} · {received}'


def _render_quota_window(window: dict, period: str, tz, now: datetime, show_source: bool = False) -> str:
    used = max(0.0, min(100.0, window["used_percent"]))
    remaining = 100.0 - used
    reset = _window_reset(window)
    expired = " quota-expired" if reset is not None and reset <= now else ""
    if reset is None:
        reset_info = '<span class="quota-reset-time">重置时间未知</span>'
    else:
        reset_info = (
            '<div class="reset-countdown quota-fresh"><span class="cd-label">距下次重置</span>'
            + _countdown_html(reset, now, "cd-value")
            + '</div><div class="quota-reset-time">重置时间 '
            + f'<span class="cd-at">{_e(format_dt(reset, tz))}</span></div>'
        )
    source_html = ""
    if show_source:
        source_html = f'<div class="pool-source">{_e(_quota_source_text(window["source"], tz))}</div>'
    return (
        f'<article class="pool-window{expired}" aria-label="{_e(window["label"])}">'
        + phone_view.tank_water(used)
        + f'<h4 class="quota-user">{_e(period)}</h4>'
        '<div class="quota-fresh">'
        f'<div class="quota-value"><strong>{remaining:.1f}%</strong><span>剩余</span></div>'
        '<div class="progress-bar" aria-hidden="true">'
        f'<div class="progress-fill" style="width: {remaining:.1f}%; background: {_pct_color(used)};"></div></div>'
        f'<div class="quota-plan">已用 <strong>{used:.1f}%</strong></div></div>'
        '<div class="quota-stale"><strong>待更新</strong>'
        f'<div class="quota-plan">上次快照剩余 {remaining:.1f}%</div></div>'
        + reset_info + source_html + '</article>'
    )


def render_pool(ctx: dict) -> str:
    tz, now = ctx["tz"], ctx["now"]
    entries = ctx["pool_entries"]
    pool_windows = ctx["pool_windows"]
    if not pool_windows:
        return (
            '<section class="card pool"><div class="section-head">'
            '<h2 class="section-title">Google AI Ultra 额度池（全家共用）</h2></div>'
            '<div class="empty-state">暂无成员上报 Google AI Ultra 额度数据</div></section>'
        )

    source_texts = {_quota_source_text(w["source"], tz) for w in pool_windows}
    all_same_source = len(source_texts) == 1
    out = ['<section class="card pool"><div class="section-head">'
           '<h2 class="section-title">Google AI Ultra 额度池（全家共用）</h2>']
    if all_same_source:
        out.append(f'<span class="pool-source pool-source-head">{_e(next(iter(source_texts)))}</span>')
    out.append('</div>')

    groups = {}
    for w in pool_windows:
        group, _, period = w["label"].partition(" · ")
        group, period = (group, period) if period else ("其他额度", group)
        groups.setdefault(group, []).append((period, w))
    out.append('<div class="pool-groups">')
    for group, windows in sorted(groups.items(), key=lambda item: item[0] != "Gemini 模型"):
        source = windows[0][1]["source"]
        shared_source = all(window["source"] is source for _, window in windows)
        out.append(f'<div><h3 class="pool-group-title">{_e(group)}</h3>')
        if not all_same_source and shared_source:
            out.append(f'<div class="pool-source">{_e(_quota_source_text(source, tz))}</div>')
        out.append('<div class="pool-windows">')
        for period, window in sorted(windows, key=lambda item: item[0] != "5 小时"):
            out.append(_render_quota_window(window, period, tz, now, show_source=(not all_same_source and not shared_source)))
        out.append('</div></div>')
    out.append('</div>')

    week_start = ctx["pool_week_start"]
    if week_start is not None:
        users, total = ctx["pool_week_users"], ctx["pool_week_total"]
        out.append(f'<h3 class="sub-title">本额度周成员 Token 占比 <span class="section-sub">（{_e(week_start.strftime("%m/%d %H:%M"))} 起）</span></h3>')
        if not users:
            out.append('<div class="muted">本额度周暂无用量记录</div>')
        else:
            out.append('<div class="seg-bar" role="img" aria-label="本额度周成员 Token 占比">')
            for u in users:
                share = u["tokens"] / total * 100.0 if total > 0 else 0.0
                val_text = f'{format_tokens(u["tokens"])} tokens ({share:.1f}%)'
                name_text = f'{u["name"]} ({u["label"]})' if u.get("label") else u["name"]
                out.append(
                    f'<div class="seg" tabindex="0" style="width: {share:.2f}%; background: {_e(u["color"])};" '
                    f'aria-label="{_e(name_text)} {_e(val_text)}" '
                    f'data-tip-title="{_e(name_text)}" data-tip-value="{_e(val_text)}" '
                    f'data-tip-color="{_e(u["color"])}"></div>'
                )
            out.append('</div><div class="seg-legend">')
            for u in users:
                share = u["tokens"] / total * 100.0 if total > 0 else 0.0
                lbl = f" ({_e(u['label'])})" if u["label"] else ""
                out.append(f'<span><span class="color-dot" style="background: {_e(u["color"])};"></span>'
                           f'<strong>{_e(u["name"])}</strong>{lbl} {format_tokens(u["tokens"])} tokens ({share:.1f}%)</span>')
            out.append('</div><div class="pool-note">按各成员上报的 Token 统计，额度周起始当天整天计入。</div>')

    if ctx["show_per_member"]:
        out.append('<details class="pool-disagree"><summary>各台电脑上报的周额度数值不一致，额度可能并非共用 · 查看各台</summary>'
                   '<div class="quota-grid">')
        for q in entries:
            lbl = f" ({_e(q['member_label'])})" if q["member_label"] else ""
            pct = q["quota"]["weekly_used_percent"]
            reset_dt = parse_iso(q["quota"]["weekly_resets_at"])
            reset_str = format_dt(reset_dt, tz) if reset_dt else "—"
            out.append(f'<div class="quota-item" style="border-left-color: {_e(q["color"])};"><div class="quota-header">'
                       f'<span class="quota-user">{_e(q["member_name"])}{lbl}</span>'
                       f'<span class="quota-plan">{_e(q["quota"]["plan"])}</span></div>')
            if pct is not None:
                out.append(f'<div class="progress-bar"><div class="progress-fill" style="width: {min(100.0, pct):.1f}%; background: {_pct_color(pct)};"></div></div>')
            pct_str = "未知" if pct is None else f"{pct:.1f}%"
            out.append(f'<div class="quota-footer"><span>周额度已用：<strong>{pct_str}</strong></span>'
                       f'<span>重置时间：{_e(reset_str)}</span></div></div>')
        out.append('</div></details>')
    out.append('</section>')
    return "".join(out)


def render_member_quotas(ctx: dict) -> str:
    """Dedicated card for individual non-Antigravity member subscription quotas."""
    entries = ctx.get("member_quotas") or []
    if not entries:
        return ""
    tz, now = ctx["tz"], ctx["now"]
    out = [
        '<section class="card member-quotas" aria-label="成员配额">',
        '<div class="section-head"><h2 class="section-title">成员配额</h2>'
        '<span class="section-sub">各成员独立订阅的实时额度</span></div>',
        '<div class="mq-grid">',
    ]
    for q in entries:
        agent_label = str(q.get("agent_label") or q.get("agent") or "")
        agent_color = str(q.get("agent_color") or ranges.agent_color(str(q.get("agent") or "")))
        member_name = str(q.get("member_name") or "")
        member_color = str(q.get("member_color") or "var(--accent)")
        plan_label = q.get("plan_label")
        out.append(f'<article class="mq-card" aria-label="{_e(member_name)} · {_e(agent_label)}">')
        out.append('<div class="mq-head"><div class="mq-agent">')
        out.append(f'<span class="color-dot mq-dot" style="background: {_e(agent_color)};"></span>')
        out.append(f'<span class="mq-agent-name">{_e(agent_label)}</span>')
        if plan_label:
            out.append(f'<span class="mq-plan-pill" title="{_e(plan_label)}">{_e(plan_label)}</span>')
        out.append('</div><div class="mq-member">')
        out.append(f'<span class="color-dot mq-member-dot" style="background: {_e(member_color)};"></span>')
        out.append(f'<span class="mq-member-name">{_e(member_name)}</span>')
        out.append('</div></div><div class="mq-windows">')
        for w in q.get("windows") or ():
            used = max(0.0, min(100.0, float(w["used_percent"])))
            remaining = 100.0 - used
            reset = _window_reset(w)
            expired = " quota-expired" if reset is not None and reset <= now else ""
            if reset is None:
                reset_html = '<span>重置时间未知</span>'
            else:
                reset_str = format_dt(reset, tz)
                reset_html = (
                    f'<span class="quota-fresh" title="重置时间 {_e(reset_str)}">距重置 '
                    + _countdown_html(reset, now, "cd-value")
                    + '</span>'
                    + f'<span class="quota-stale">重置时间 {_e(reset_str)}</span>'
                )
            out.append(
                f'<div class="mq-window{expired}">'
                + phone_view.tank_water(used)
                + '<div class="mq-win-top">'
                f'<span class="mq-win-label">{_e(w["label"])}</span>'
                f'<span class="mq-win-rem quota-fresh"><strong>{remaining:.1f}%</strong> 剩余</span>'
                '<span class="mq-win-rem quota-stale"><strong>待更新</strong></span>'
                '</div>'
                '<div class="progress-bar mq-bar quota-fresh" aria-hidden="true">'
                f'<div class="progress-fill" style="width: {remaining:.1f}%; background: {_pct_color(used)};"></div>'
                '</div>'
                '<div class="mq-win-meta">'
                f'<span class="mq-win-used quota-fresh">已用 <strong>{used:.1f}%</strong></span>'
                f'<span class="mq-win-used quota-stale">上次剩余 {remaining:.1f}%</span>'
                f'<span class="mq-win-reset">{reset_html}</span>'
                '</div></div>'
            )
        out.append('</div><div class="mq-foot">')
        if q.get("device_name"):
            out.append(f'<span>{_e(q["device_name"])}</span>')
        rec_at = q.get("received_at")
        rec_str = format_dt(rec_at, tz) if isinstance(rec_at, datetime) else (str(rec_at) if rec_at else "—")
        out.append(f'<span>更新于 {_e(rec_str)}</span>')
        out.append('</div></article>')
    out.append('</div></section>')
    return "".join(out)


def render_heatmap(heatmap: dict, today_iso: str) -> str:
    """Week columns (Monday on top) stretched to the card width, month labels above."""
    from datetime import date as _date

    days = heatmap["days"]
    vmax = heatmap["max"]
    out = ['<section class="card heatmap-card"><div class="section-head"><h2 class="section-title">近 62 天热力日历</h2>'
           '<span class="section-sub">全家每日用量，颜色越深用得越多</span></div>']
    if not days:
        out.append('<div class="empty-state">暂无数据</div></section>')
        return "".join(out)
    first = _date.fromisoformat(days[0]["date"])
    lead = first.weekday()
    n_cols = (lead + len(days) + 6) // 7
    cols_style = f'grid-template-columns: repeat({n_cols}, minmax(0, 1fr));'

    months = []
    for i, d in enumerate(days):
        day = _date.fromisoformat(d["date"])
        col = (lead + i) // 7
        if i == 0 or day.day == 1:
            if months and months[-1][0] == col:
                months[-1] = (col, day.month)
            else:
                months.append((col, day.month))
    out.append('<div class="heat-wrap"><div class="heat"><div></div>')
    out.append(f'<div class="heat-months" style="{cols_style}">')
    for col, month in months:
        out.append(f'<span style="grid-column: {col + 1};">{month}月</span>')
    out.append('</div><div class="heat-days"><span>一</span><span></span><span>三</span><span></span>'
               '<span>五</span><span></span><span>日</span></div>')
    out.append(f'<div class="heat-grid" style="{cols_style}">')
    for _ in range(lead):
        out.append('<div class="heat-cell blank"></div>')
    total = 0
    active = 0
    for d in days:
        total += d["tokens"]
        level = 0
        if vmax > 0 and d["tokens"] > 0:
            active += 1
            level = min(4, max(1, math.ceil(d["tokens"] / vmax * 4)))
        cls = f"heat-cell l{level}" + (" today" if d["date"] == today_iso else "")
        tok_str = format_tokens(d["tokens"])
        cost_str = format_cost(d["cost"])
        aria = f'{d["date"]} · {tok_str} tokens · {cost_str}'
        out.append(
            f'<div class="{cls}" tabindex="0" role="img" aria-label="{_e(aria)}" '
            f'data-tip-date="{_e(d["date"])}" data-tip-tokens="{_e(tok_str)}" data-tip-cost="{_e(cost_str)}"></div>'
        )
    out.append('</div></div><div class="heat-foot"><div class="heat-legend">少')
    for lv in range(5):
        out.append(f'<span class="heat-cell l{lv}"></span>')
    out.append('多</div>')
    summary = f"合计 {format_tokens(total)} · {active} 天有用量"
    if vmax > 0:
        peak = max(days, key=lambda d: d["tokens"])
        summary += f' · 最高 {_md(peak["date"])} {format_tokens(peak["tokens"])}'
    out.append(f'<div class="heat-summary">{_e(summary)}</div></div></div></section>')
    return "".join(out)


def member_meta_for(members: List[dict], tz) -> dict:
    """Range-independent per-member info shared by the server render and the JSON block."""
    meta = {}
    for m in members:
        rec = m.get("received_at")
        meta[m["id"]] = {
            "id": m["id"],
            "name": m["name"],
            "label": m.get("label"),
            "color": m["color"],
            "status": m["status"],
            "received": format_dt(rec, tz) if rec else "从未上报",
            "received_ts": int(rec.timestamp()) if rec else 0,
            "scope": m.get("scope_str"),
            "legacy": m.get("legacy_excluded_count") or 0,
            "plans": [
                {
                    "agent": str(p["agent"]),
                    "label": str(p["label"]),
                    "plan": str(p["plan"]),
                    "color": str(p["color"]),
                }
                for p in (m.get("plans") or [])
            ],
            "quotas": [
                {
                    "agent": str(q["agent"]),
                    "agent_label": str(q.get("agent_label") or q["agent"]),
                    "agent_color": str(q.get("agent_color") or ranges.agent_color(str(q["agent"]))),
                    "plan_label": q.get("plan_label"),
                    "device_name": q.get("device_name"),
                    "received": format_dt(q["received_at"], tz) if isinstance(q.get("received_at"), datetime) else (str(q.get("received_at") or "—")),
                    "windows": [
                        {
                            "label": str(w["label"]),
                            "used_percent": float(w["used_percent"]),
                            "resets_at": w.get("resets_at"),
                        }
                        for w in (q.get("windows") or [])
                    ],
                }
                for q in (m.get("quotas") or [])
            ],
            "devices": [
                {
                    "name": str(d.get("device_name") or "—"),
                    "os": format_os(str(d.get("os") or "")),
                    "version": str(d.get("generated_by") or "—"),
                    "tz": str(d.get("timezone") or "—"),
                    "received": format_dt(d.get("received_at"), tz),
                    "all_tokens": int(d.get("all_time_tokens") or 0),
                    "all_cost": float(d.get("all_time_cost") or 0.0),
                }
                for d in (m.get("devices") or [])
            ],
        }
    return meta


def render_page(ctx: dict) -> str:
    features_in = ctx.get("features") or {}
    antigravity_enabled = bool(features_in.get("antigravity_enabled", True))
    auth_enabled = bool(features_in.get("auth_enabled", bool(ctx.get("user_email"))))
    settings_enabled = bool(features_in.get("settings_enabled", True))
    auth_mode = str(features_in.get("auth_mode") or "google")
    features = {
        "auth_mode": auth_mode,
        "auth_enabled": auth_enabled,
        "settings_enabled": settings_enabled,
        "antigravity_enabled": antigravity_enabled,
    }
    range_order = tuple(
        ctx.get("range_order")
        or (ranges.RANGE_ORDER if antigravity_enabled else tuple(k for k in ranges.RANGE_ORDER if k != "since_reset"))
    )
    favicon_href = ctx.get("favicon_href") or (
        "/static/antigravity-favicon.png" if antigravity_enabled else "/static/kanjo-favicon.svg"
    )

    key = ctx["range_key"]
    if key not in range_order and range_order:
        key = ranges.DEFAULT_RANGE if ranges.DEFAULT_RANGE in range_order else range_order[0]
    tz = ctx["tz"]
    member_meta = member_meta_for(ctx["members"], tz)
    rng = ctx["ranges"].get(key)
    today_iso = ctx["today"].isoformat()

    doc = [
        "<!DOCTYPE html>",
        '<html lang="zh-CN">',
        "<head>",
        '  <meta charset="utf-8">',
        '  ' + phone_view.head_tags(),
        '  <meta name="color-scheme" content="light dark">',
        "  <title>家庭用量面板 · Kanjo</title>",
        f"  {favicon_link_tag(favicon_href)}",
        "  <style>" + CSS + "  </style>",
        "</head>",
        "<body>",
        '  <div class="container">',
        "    <header>",
        '      <div class="header-title-row">',
        '        <div class="header-left">',
        '          <div class="title-wrap">',
        f'            {kanjo_mark_svg(28, "header-logo")}',
        "            <h1>家庭用量汇总</h1>",
        "          </div>",
        '          <div class="header-meta-row">',
        f'            <div class="cycle-pill">{_e(ctx["cycle_range_str"])} · 剩余 {ctx["days_remaining"]} 天 · 至 {ctx["next_start"].strftime("%m/%d")} 重置</div>',
        f'            <span class="meta-time">刷新：{_e(format_dt(ctx["local_now"]))} ({_e(ctx["tz_name"])})</span>',
        "          </div>",
    ]
    if ctx["top_scope_str"]:
        doc.append(f'          <div class="scope-notice">{_e(ctx["top_scope_str"])}</div>')
    doc.append("        </div>")

    if settings_enabled or auth_enabled:
        doc.append('        <div class="header-right">')
        if settings_enabled:
            doc.append('          <a href="/settings" class="settings-btn">设置</a>')
        if auth_enabled:
            if ctx.get("user_email"):
                doc.append(f'          <span class="user-email">{_e(ctx["user_email"])}</span>')
            doc.append('          <form method="POST" action="/auth/logout" class="logout-form">')
            doc.append('            <button type="submit" class="logout-btn">退出</button>')
            doc.append('          </form>')
        doc.append("        </div>")
    doc.extend(["      </div>", "    </header>"])

    if settings_enabled and not ctx["has_cycle_setting"]:
        cycle_prompt = (
            "尚未设置计费周期起始日，当前按自然月展示。请前往设置以匹配 Google AI Ultra 续费日。"
            if antigravity_enabled
            else "尚未设置计费周期起始日，当前按自然月展示。请前往设置以匹配订阅计费周期重置日。"
        )
        doc.append('    <div class="settings-prompt-banner">')
        doc.append(f'      <div class="prompt-text"><strong>提示：</strong>{cycle_prompt}</div>')
        doc.append('      <a href="/settings" class="settings-prompt-link">设置周期起始日 →</a>')
        doc.append('    </div>')

    member_quotas_html = render_member_quotas(ctx)
    has_quota = antigravity_enabled or bool(member_quotas_html)
    if has_quota:
        doc.append(phone_view.quota_heading())
    if antigravity_enabled:
        doc.append(render_pool(ctx))
    if member_quotas_html:
        doc.append(member_quotas_html)

    doc.append('    <div class="range-tabs-wrap"><nav class="range-tabs" aria-label="时间段">')
    for k in range_order:
        current = ' aria-current="page"' if k == key else ""
        doc.append(f'      <a class="range-tab" href="?range={k}" data-range="{k}"{current}>{_e(ranges.RANGE_LABELS[k])}</a>')
    doc.append('    </nav></div>')

    doc.append(f'    <div id="view-overview">{render_overview(rng, key, antigravity_enabled=antigravity_enabled)}</div>')
    doc.append(
        f'    <div id="view-main">{render_main(rng, member_meta, antigravity_enabled=antigravity_enabled, today_iso=today_iso, settings_enabled=settings_enabled)}</div>'
    )
    doc.append(render_heatmap(ctx["heatmap"], today_iso))

    payload = {
        "range": key,
        "order": [[k, ranges.RANGE_LABELS[k]] for k in range_order],
        "features": features,
        "members": [member_meta[m["id"]] for m in ctx["members"]],
        "ranges": ctx["ranges"],
        "palette": ranges.SERIES_PALETTE,
        "cost_note": COST_NOTE,
        "today": today_iso,
    }
    doc.append(f'    <script type="application/json" id="dash-data">{embed_json(payload)}</script>')
    doc.append('  </div>')
    doc.append(phone_view.render_tab_bar(has_quota, rng is not None))
    doc.append(f'  <script src="/static/dashboard.js?v={dashboard_js_version()}" defer></script>')
    doc.append('</body>')
    doc.append('</html>')
    return "\n".join(doc)
