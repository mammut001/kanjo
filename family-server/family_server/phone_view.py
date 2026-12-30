"""Phone layout (720px and below) shared by the dashboard, sign-in, settings and error pages.

Everything visual here sits inside ``@media (max-width: 720px)``, so wider windows keep the
layout defined in ``dashboard_view.py`` and ``pages_view.py``. The colours, radii and the water
come from the iPhone app (``ios/Shared/Tide.swift``); keep the two in step.

Elements that only make sense on a phone (tab bar, section heading, water) are always in the
markup and hidden elsewhere by ``PHONE_ONLY_CSS``.
"""

import html
import math

PHONE_MAX_WIDTH = 720
PHONE_MEDIA = f"@media (max-width: {PHONE_MAX_WIDTH}px)"

VIEWPORT_TAG = '<meta name="viewport" content="width=device-width, initial-scale=1.0, viewport-fit=cover">'
CANVAS_LIGHT = "#E9F2F1"
CANVAS_DARK = "#071317"


def head_tags() -> str:
    """Viewport, install manifest and browser bar colours, on one line."""
    return (
        VIEWPORT_TAG
        + '<link rel="manifest" href="/static/manifest.webmanifest">'
        + f'<meta name="theme-color" media="(max-width: {PHONE_MAX_WIDTH}px) and (prefers-color-scheme: light)" content="{CANVAS_LIGHT}">'
        + f'<meta name="theme-color" media="(max-width: {PHONE_MAX_WIDTH}px) and (prefers-color-scheme: dark)" content="{CANVAS_DARK}">'
    )


def _wave(shift: float) -> str:
    """CSS image: one sine period, filled below. Stretched to the tank width as a mask."""
    points = " ".join(
        f"{x},{5 + 4 * math.sin((x / 100 + shift) * 2 * math.pi):.2f}" for x in range(0, 101, 4)
    )
    return (
        "url(\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 10' "
        f"preserveAspectRatio='none'%3E%3Cpath d='M0,10 L{points} L100,10 Z'/%3E%3C/svg%3E\")"
    )


# The mono stack stays for commands and tokens, where it helps reading character by character.
_MONO = 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", monospace'

PHONE_ONLY_CSS = """
        .phone-only { display: none; }
        @media (min-width: 721px) {
          /* viewport-fit=cover: keep a phone held sideways clear of the camera cutout. */
          html { padding-left: env(safe-area-inset-left); padding-right: env(safe-area-inset-right); }
        }
"""

# Tokens and the few rules every page needs. Must come after the desktop rules.
PHONE_BASE_CSS = PHONE_ONLY_CSS + PHONE_MEDIA + """ {
          :root {
            --bg: #E9F2F1; --card-bg: #FFFFFF; --panel: #F1F7F6; --badge-bg: #F1F7F6; --pill-bg: #F1F7F6;
            --card-border: rgb(8 33 40 / 0.09); --bar-grid: rgb(8 33 40 / 0.12); --track-bg: rgb(8 33 40 / 0.12);
            --text-primary: #082128; --text-secondary: #37545C; --text-muted: #526F76; --pill-text: #37545C;
            --ink: #082B34; --on-ink: #FFFFFF;
            --accent: #8C5CED; --accent-hover: #7C4BE0; --accent-soft: #E6E0FB;
            --spend: #8C5CED; --spend-wash: #E6E0FB;
            --quota: #007AFF; --quota-wash: #D8EAFC;
            --warning: #C77800; --warning-wash: #FDECCF;
            --critical: #E03A48; --critical-wash: #FEE1E0;
            --green: #1F805C; --green-bg: #CEEDDE; --green-text: #17654A;
            --amber: #A75600; --red: #C62B3A; --red-bg: #FEE1E0; --red-text: #A82330; --red-border: #F3B9BB;
            --heat-0: var(--track-bg);
            --heat-1: rgb(140 92 237 / 0.32); --heat-2: rgb(140 92 237 / 0.52);
            --heat-3: rgb(140 92 237 / 0.76); --heat-4: #8C5CED;
            --rounded: ui-rounded, "SF Pro Rounded", "Nunito", system-ui, Roboto, "PingFang SC", "Noto Sans SC", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
            --font-mono: var(--rounded);
            --shadow: none;
            --shadow-lg: 0 10px 30px rgb(8 33 40 / 0.16);
            --gutter: 1rem;
            --wave-a: WAVE_A;
            --wave-b: WAVE_B;
          }
          html { -webkit-text-size-adjust: auto; text-size-adjust: auto; }
          body {
            font-family: var(--rounded); line-height: 1.45;
            padding: calc(0.75rem + env(safe-area-inset-top)) max(var(--gutter), env(safe-area-inset-right))
              calc(2rem + env(safe-area-inset-bottom)) max(var(--gutter), env(safe-area-inset-left));
          }
          button, input, select { font-family: inherit; }
          a, button, summary, label, [role="button"] { -webkit-tap-highlight-color: transparent; touch-action: manipulation; }

          /* A wash with two layers of water. --left is what remains, 0 to 1. */
          .tank-water { --tone: var(--quota); display: block; position: absolute; inset: 0; z-index: -1; background: var(--quota-wash); }
          .tank-water[data-level="warning"] { --tone: var(--warning); background: var(--warning-wash); }
          .tank-water[data-level="critical"] { --tone: var(--critical); background: var(--critical-wash); }
          .tank-water::before, .tank-water::after, .water-hero::before, .water-hero::after {
            content: ""; position: absolute; left: 0; right: 0; bottom: 0;
            height: calc(6% + 88% * var(--left, 0) + 5px);
            background: var(--tone); opacity: 0.11; pointer-events: none;
            -webkit-mask: var(--wave-a) top / 100% 10px no-repeat, linear-gradient(#000, #000) 0 9.5px / 100% calc(100% - 9.5px) no-repeat;
            mask: var(--wave-a) top / 100% 10px no-repeat, linear-gradient(#000, #000) 0 9.5px / 100% calc(100% - 9.5px) no-repeat;
          }
          .tank-water::after, .water-hero::after {
            -webkit-mask-image: var(--wave-b), linear-gradient(#000, #000); mask-image: var(--wave-b), linear-gradient(#000, #000);
          }
          .water-hero { --tone: var(--spend); --left: 0.42; position: relative; isolation: isolate; overflow: hidden; background: var(--spend-wash); border-radius: 32px; }
          .water-hero::before, .water-hero::after { z-index: -1; }
        }
        @media (max-width: 720px) and (prefers-color-scheme: dark) {
          :root {
            --bg: #071317; --card-bg: #0E2126; --panel: #162D33; --badge-bg: #162D33; --pill-bg: #162D33;
            --card-border: rgb(234 245 243 / 0.09); --bar-grid: rgb(234 245 243 / 0.12); --track-bg: rgb(234 245 243 / 0.12);
            --text-primary: #EAF5F3; --text-secondary: #B0C8CB; --text-muted: #92ADB1; --pill-text: #B0C8CB;
            --ink: #DDF1EE; --on-ink: #071317;
            --accent: #AD8BFF; --accent-hover: #BFA4FF; --accent-soft: #252040;
            --spend: #AD8BFF; --spend-wash: #252040;
            --quota: #5AAEFF; --quota-wash: #10283F;
            --warning: #FFB050; --warning-wash: #33260F;
            --critical: #FF7882; --critical-wash: #3A1C21;
            --green: #4DC78C; --green-bg: #112E25; --green-text: #7ADBAC;
            --amber: #FFB050; --red: #FF7882; --red-bg: #3A1C21; --red-text: #FF9BA2; --red-border: #6B3238;
            --heat-1: rgb(173 139 255 / 0.32); --heat-2: rgb(173 139 255 / 0.52);
            --heat-3: rgb(173 139 255 / 0.76); --heat-4: #AD8BFF;
            --shadow-lg: 0 10px 30px rgb(0 0 0 / 0.5);
          }
        }
        @media (max-width: 720px) and (prefers-reduced-motion: reduce) {
          *, *::before, *::after { animation: none !important; transition: none !important; scroll-behavior: auto !important; }
        }
""".replace("WAVE_A", _wave(0.0)).replace("WAVE_B", _wave(0.42))


DASHBOARD_PHONE_CSS = PHONE_BASE_CSS + PHONE_MEDIA + """ {
          body { padding-bottom: calc(7.5rem + env(safe-area-inset-bottom)); }
          .phone-head { display: flex; }
          .container { display: flex; flex-direction: column; gap: 0.85rem; }
          .container > script { display: none; }

          /* Reading order on a phone. dashboard.js moves the nodes to match, for screen readers and Tab. */
          #view-main { display: contents; }
          .settings-prompt-banner { order: 1; }
          .range-tabs-wrap { order: 2; }
          #view-overview { order: 3; }
          #quota { order: 4; }
          .pool { order: 5; }
          .member-quotas { order: 6; }
          .ranking { order: 7; }
          .trend { order: 8; }
          .heatmap-card { order: 9; }
          .analysis { order: 10; }
          [data-breakdown="agents"] { order: 11; }
          [data-breakdown="providers"] { order: 12; }
          #view-overview, #quota, .ranking, .trend, .analysis { scroll-margin-top: calc(4.4rem + env(safe-area-inset-top)); }

          /* Header */
          header { margin: 0; }
          .header-title-row { display: grid; grid-template-columns: minmax(0, 1fr) auto auto; align-items: center; gap: 0.35rem 0.5rem; }
          .header-left, .header-right { display: contents; }
          .title-wrap { grid-column: 1; grid-row: 1; margin: 0; }
          .header-logo { display: none; }
          h1 { font-size: 1.75rem; font-weight: 800; }
          .settings-btn, .logout-btn {
            grid-row: 1; min-width: 46px; min-height: 46px; border: 0; border-radius: 999px;
            background: var(--card-bg); color: var(--text-primary); font-size: 0.88rem; font-weight: 700;
          }
          .settings-btn { grid-column: 2; padding: 0 1rem; justify-content: center; }
          .logout-form { grid-column: 3; grid-row: 1; }
          .logout-btn { padding: 0 1rem; }
          .header-meta-row, .scope-notice, .user-email { grid-column: 1 / -1; }
          .header-meta-row { gap: 0.1rem 0.75rem; }
          .cycle-pill { background: none; border: 0; padding: 0; border-radius: 0; font-size: 0.82rem; font-weight: 600; }
          .scope-notice { margin: 0; overflow-wrap: anywhere; }
          .user-email { justify-self: start; background: none; border: 0; padding: 0; color: var(--text-muted); }
          .settings-prompt-banner { background: var(--warning-wash); border: 0; border-radius: 24px; padding: 1rem; margin: 0; font-size: 0.88rem; }
          .settings-prompt-link, .onboarding-cta {
            display: inline-flex; align-items: center; min-height: 46px; padding: 0 1.1rem; border-radius: 14px;
            background: var(--ink); color: var(--on-ink); font-size: 0.88rem; font-weight: 700;
          }

          /* Range chips */
          .range-tabs-wrap {
            margin: 0 calc(-1 * var(--gutter)); z-index: 6;
            padding: calc(0.4rem + env(safe-area-inset-top)) 0 0.4rem;
          }
          .range-tabs-wrap::after { display: none; }
          .range-tabs {
            gap: 0.45rem; background: none; border: 0; border-radius: 0; padding: 0 var(--gutter);
            -webkit-mask: linear-gradient(to right, transparent, #000 var(--gutter), #000 calc(100% - 1.75rem), transparent);
            mask: linear-gradient(to right, transparent, #000 var(--gutter), #000 calc(100% - 1.75rem), transparent);
          }
          .range-tab {
            display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0;
            min-width: 44px; scroll-margin: 0 2rem; min-height: 46px; padding: 0 0.95rem; border: 0; border-radius: 14px;
            background: var(--card-bg); color: var(--text-primary); font-size: 0.92rem; font-weight: 600;
          }
          .range-tab[aria-current="page"] { background: var(--ink); color: var(--on-ink); font-weight: 700; box-shadow: none; }

          /* Cards and headings */
          .card { border: 0; border-radius: 24px; padding: 1.1rem 1rem; margin: 0; box-shadow: none; }
          .ranking, .trend, .analysis, .member-quotas, .heatmap-card { background: none; border-radius: 0; padding: 0; }
          .section-head { margin: 0.9rem 0.25rem 0.7rem; }
          .section-title, .phone-head h2 { font-size: 1.35rem; font-weight: 800; line-height: 1.25; }
          .phone-head { justify-content: space-between; align-items: baseline; flex-wrap: wrap; gap: 0.2rem 1rem; margin: 0.9rem 0.25rem -0.15rem; }
          .phone-head span { font-size: 0.82rem; font-weight: 600; color: var(--text-secondary); }
          .section-sub { font-size: 0.82rem; }
          .sub-title { font-size: 1.1rem; font-weight: 800; margin: 1.2rem 0 0.7rem; }
          .empty-state, .breakdown-empty { background: var(--card-bg); border-radius: 24px; }
          .breakdown-empty .empty-state { padding: 0.75rem 0; }
          .section-filter-pill { font-size: 0.78rem; border: 0; background: var(--card-bg); padding: 0.2rem 0.65rem; overflow-wrap: anywhere; }

          /* Total */
          .overview-card { margin: 0; padding: 1.25rem 1.25rem 1.1rem; border-radius: 32px; }
          .overview-card .section-head { margin: 0 0 0.6rem; }
          .overview-card .section-title { font-size: 0.95rem; font-weight: 700; color: var(--text-secondary); }
          .range-note { flex-basis: 100%; font-size: 0.8rem; }
          .stat-grid { grid-template-columns: repeat(auto-fit, minmax(min(100%, 7.6rem), 1fr)); gap: 0.85rem 1rem; }
          .stat { background: none; border: 0; padding: 0; box-shadow: none; }
          .stat-label { font-size: 0.82rem; font-weight: 600; color: var(--text-secondary); margin: 0; }
          .stat-value { font-size: 1.25rem; font-weight: 800; }
          .stat-sub { font-size: 0.8rem; color: var(--text-secondary); margin: 0.1rem 0 0; }
          .stat:first-child .stat-value { font-size: clamp(2.6rem, 15vw, 3.4rem); line-height: 1.1; letter-spacing: -0.03em; }
          .stat:first-child .stat-sub { font-size: 1.05rem; font-weight: 700; color: var(--text-primary); }
          .cost-notice { margin-top: 0.9rem; font-size: 0.78rem; color: var(--text-secondary); }

          /* Quota tanks */
          .pool .section-head { margin: 0 0 0.8rem; }
          .pool .section-title, .member-quotas .section-title { font-size: 1.05rem; font-weight: 700; }
          .pool-group-title { font-size: 0.88rem; font-weight: 700; }
          .pool-groups { gap: 1.1rem; }
          .pool-windows, .mq-windows { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 8.2rem), 1fr)); gap: 0.55rem; }
          .pool-window, .mq-window {
            position: relative; isolation: isolate; overflow: hidden; border: 0; border-radius: 18px;
            background: var(--quota-wash); padding: 0.75rem 0.85rem; min-height: 7.25rem;
          }
          .quota-expired .tank-water { background: var(--quota-wash); }
          .quota-expired .tank-water::before, .quota-expired .tank-water::after, .quota-expired .tank-flag { display: none; }
          .tank-flag {
            display: inline-block; position: absolute; top: 0.65rem; right: 0.65rem; padding: 0.1rem 0.45rem; border-radius: 7px;
            background: var(--critical); color: var(--card-bg); font-size: 0.72rem; font-weight: 700;
          }
          .quota-user, .mq-win-label { font-size: 0.82rem; font-weight: 700; color: var(--text-secondary); }
          .quota-value { margin: 0; }
          .quota-value strong, .mq-win-rem strong { font-size: 1.7rem; font-weight: 800; line-height: 1.2; letter-spacing: -0.02em; }
          .quota-value span, .mq-win-rem { font-size: 0.8rem; font-weight: 600; color: var(--text-secondary); }
          .pool-window .progress-bar, .mq-window .progress-bar { display: none; }
          .pool-window .quota-plan, .mq-win-meta, .cd-label, .cd-value, .mq-win-reset .cd-value, .quota-reset-time { font-size: 0.8rem; color: var(--text-secondary); }
          .reset-countdown { display: flex; flex-wrap: wrap; justify-content: flex-start; gap: 0 0.3rem; }
          .cd-value, .cd-at { display: inline-block; }
          .cd-label { white-space: nowrap; }
          .quota-expired .reset-countdown.quota-fresh { display: none; }
          .seg-bar { height: 16px; border-radius: 8px; }
          .seg-legend { flex-direction: column; gap: 0.45rem; }
          .seg-legend > span { flex-wrap: wrap; overflow-wrap: anywhere; min-width: 0; }
          .pool-note, .pool-source { font-size: 0.8rem; }
          .pool-disagree > summary, .rank-zero > summary { padding: 0.8rem 0; min-height: 46px; font-size: 0.88rem; font-weight: 600; }
          .quota-item { border: 0; border-left: 4px solid; border-radius: 14px; }
          .mq-grid { gap: 0.85rem; }
          .mq-card { background: var(--card-bg); border: 0; border-radius: 24px; padding: 1rem; gap: 0.8rem; }
          .mq-dot { width: 12px; height: 12px; border-radius: 4px; }
          .mq-agent-name { font-size: 1.05rem; font-weight: 700; }
          .mq-plan-pill { border: 0; background: var(--quota-wash); color: var(--text-primary); border-radius: 9px; font-size: 0.78rem; font-weight: 600; padding: 0.2rem 0.6rem; white-space: normal; }
          .mq-member { margin-left: 0; min-width: 0; font-size: 0.88rem; white-space: normal; overflow-wrap: anywhere; }
          .mq-win-top { display: block; margin: 0; }
          .mq-win-label { display: block; padding-right: 3.4rem; }
          .mq-window:not(:has(.tank-flag)) .mq-win-label { padding-right: 0; }
          .mq-window:not(.quota-expired) .quota-stale { display: none; }
          .mq-window.quota-expired .quota-stale { display: block; }
          .mq-win-rem { white-space: normal; }
          .quota-expired .mq-win-rem.quota-fresh { display: none; }
          .quota-stale strong, .mq-win-rem.quota-stale strong { font-size: 1.15rem; }
          .mq-win-meta { flex-direction: column; gap: 0; }
          .mq-window.quota-expired .mq-win-used.quota-fresh { display: none; }
          .mq-foot { font-size: 0.78rem; overflow-wrap: anywhere; }

          /* Members */
          .rank-mobile-sort { justify-content: space-between; margin: 0 0.25rem 0.7rem; font-size: 0.88rem; font-weight: 600; }
          .mobile-sort-select { min-height: 46px; padding: 0 0.85rem; border: 0; border-radius: 14px; background: var(--card-bg); font-size: 0.92rem; font-weight: 600; max-width: 75%; }
          .rank-table, .model-rank-table { background: var(--card-bg); border-radius: 24px; padding: 0.25rem 1rem; }
          .rank-line {
            grid-template-columns: auto minmax(0, 1fr) auto;
            grid-template-areas: "name name tokens" "status change cost" "share share share";
            gap: 0.3rem 0.6rem; padding: 0.95rem 0;
          }
          .rank-row > summary:hover, .rank-row[open] > summary { background: none; }
          .cell { white-space: normal; overflow-wrap: anywhere; }
          .cell-name .color-dot { width: 12px; height: 12px; border-radius: 4px; }
          .member-title { font-size: 1.02rem; font-weight: 700; line-height: 1.3; }
          .member-label { font-size: 0.8rem; }
          .rank-line .c-tokens { font-size: 1.05rem; font-weight: 800; align-self: start; white-space: nowrap; }
          .rank-line .c-cost { font-size: 0.86rem; white-space: nowrap; }
          .rank-line .c-change { font-size: 0.86rem; font-weight: 700; text-align: left; }
          .rank-line .c-status { margin-left: 2.35rem; text-align: left; }
          .c-status .badge { display: inline-block; white-space: normal; font-size: 0.76rem; font-weight: 600; border-radius: 8px; padding: 0.12rem 0.5rem; }
          .share-bar-bg { height: 8px; }
          .share-pct { font-size: 0.82rem; font-weight: 600; min-width: 3.4em; }
          .rank-detail { background: none; border: 0; padding: 0 0 1.1rem; }
          .detail-meta { font-size: 0.82rem; }
          .detail-plans, .detail-table-card, .device-item, .mini-chart-panel { background: var(--panel); border: 0; border-radius: 18px; box-shadow: none; padding: 0.8rem 0.9rem; }
          .detail-block h4 { font-size: 0.88rem; font-weight: 700; margin-bottom: 0.45rem; }
          .detail-plans-label { font-size: 0.82rem; flex-basis: 100%; }
          .plan-pill, .quota-pill { background: var(--card-bg); border: 0; border-radius: 10px; font-size: 0.82rem; padding: 0.3rem 0.65rem; overflow-wrap: anywhere; }
          .quota-pill-win { font-size: 0.8rem; }
          .mini-table, .mini-table tbody { display: block; }
          .mini-table thead { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
          .mini-table tr { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 0 0.75rem; align-items: center; padding: 0.5rem 0; border-bottom: 1px solid var(--card-border); }
          .mini-table tr:last-child { border-bottom: 0; }
          .mini-table td { padding: 0; border: 0; white-space: normal; }
          .mini-table td:first-child { grid-row: 1 / 3; }
          .mini-table .detail-model-name, .mr-model-name, .bd-label { white-space: normal; overflow-wrap: anywhere; }
          .mini-table .detail-model-name { font-size: 0.86rem; font-weight: 600; }
          .mini-table .text-right { width: auto; font-size: 0.86rem; }
          .device-item { font-size: 0.86rem; }
          .device-name { overflow-wrap: anywhere; }
          .device-pill { background: var(--card-bg); font-size: 0.76rem; padding: 0.15rem 0.5rem; border-radius: 7px; }
          .device-item-meta, .mini-axis { font-size: 0.78rem; }

          /* Trend */
          .mode-switch { background: none; border: 0; padding: 0; gap: 0.4rem; }
          .mode-switch label {
            display: inline-flex; align-items: center; justify-content: center; min-height: 46px; padding: 0 0.95rem;
            border-radius: 14px; background: var(--card-bg); color: var(--text-primary); font-size: 0.9rem; font-weight: 600;
          }
          #tm-person:checked ~ .section-head label[for="tm-person"],
          #tm-model:checked ~ .section-head label[for="tm-model"],
          #tm-agent:checked ~ .section-head label[for="tm-agent"] { background: var(--ink); color: var(--on-ink); font-weight: 700; box-shadow: none; }
          .trend-panel, .trend-filtered { background: var(--card-bg); border-radius: 24px; padding: 1rem; }
          .trend-panel .empty-state { padding: 0.5rem; }
          .chart-legend { font-size: 0.84rem; gap: 0.4rem 1rem; }
          .legend-item { overflow-wrap: anywhere; }
          .legend-item .color-dot { width: 10px; height: 10px; border-radius: 3px; }
          .chart-scroll { min-height: 200px; }
          .chart-svg.fits { touch-action: pan-y; }
          .chart-tooltip { border: 0; border-radius: 18px; padding: 0.85rem 1rem; font-size: 0.88rem; min-width: min(15.5rem, calc(100vw - 1.5rem)); }
          .heat-wrap { background: var(--card-bg); border-radius: 24px; padding: 1rem; }
          .heat-days, .heat-grid { grid-template-rows: repeat(7, 28px); gap: 4px; }
          .heat-months { gap: 4px; }
          .heat-cell { border: 0; border-radius: 7px; }
          .heat-days, .heat-months, .heat-legend, .heat-summary { font-size: 0.78rem; }

          /* Analysis */
          .insight-grid, .insight-grid-3 { grid-template-columns: repeat(auto-fit, minmax(min(100%, 8.5rem), 1fr)); gap: 0.6rem; margin: 0; }
          .insight { border: 0; border-radius: 18px; padding: 0.85rem 0.95rem; }
          .insight-label { font-size: 0.82rem; font-weight: 600; color: var(--text-secondary); }
          .insight-value { font-size: 1.15rem; font-weight: 800; }
          .insight-detail { font-size: 0.8rem; }
          .analysis .sub-title { margin: 1.3rem 0.25rem 0.7rem; }
          .mr-row {
            grid-template-columns: auto auto minmax(0, 1fr) auto;
            grid-template-areas: "name name name tokens" "provider users pct cost" "bar bar bar bar";
            gap: 0.35rem 0.5rem; padding: 0.85rem 0; border-radius: 0;
          }
          .mr-row:hover, .bd-row:hover { background: none; }
          .mr-row .bd-tokens, .bd-tokens { font-size: 1rem; font-weight: 800; align-self: start; }
          .mr-row .bd-cost, .bd-cost, .mr-row .bd-pct, .bd-pct { font-size: 0.84rem; }
          .mr-model-name { font-size: 0.94rem; font-weight: 700; line-height: 1.3; }
          .mr-provider:empty { display: none; }
          .bd-dot { width: 10px; height: 10px; border-radius: 3px; }
          .bd-bar-track { height: 8px; }
          .bd-pill, .model-users-pill { font-size: 0.76rem; border-radius: 7px; padding: 0.15rem 0.5rem; }

          /* By agent, by provider: one card each. The rows repeat the legend, so the legend goes. */
          .breakdown-group { background: var(--card-bg); border-radius: 24px; padding: 1.1rem 1rem 0.35rem; margin: 0; }
          .breakdown-group .card { background: none; padding: 0; margin: 0; }
          .dist-title { font-size: 1.05rem; font-weight: 800; color: var(--text-primary); }
          .dist-head { flex-wrap: wrap; gap: 0.1rem 0.75rem; }
          .dist-hint, .dist-total { font-size: 0.8rem; }
          .dist-bar { height: 16px; border-radius: 8px; }
          .dist-legend { display: none; }
          .bd-row {
            grid-template-columns: minmax(0, 1fr) auto; grid-template-areas: "name tokens" "pct cost" "bar bar" "pills pills";
            gap: 0.35rem 0.6rem; padding: 0.9rem 0; margin: 0; border-left: 0; border-radius: 0;
          }
          .bd-row.bd-row-active { background: none; }
          .bd-row.bd-row-active .bd-label { text-decoration: underline; text-decoration-color: var(--filter-color); text-decoration-thickness: 3px; text-underline-offset: 4px; }
          .bd-label { font-size: 0.98rem; font-weight: 700; }
          .bd-pct { text-align: left; }
          .bd-row > .bd-pct { padding-left: 2.1rem; }
          .bd-drilldown { background: var(--panel); border: 0; border-radius: 18px; margin: 0 0 0.9rem; padding: 0.8rem 0.9rem 0.3rem; }
          .bd-drill-head, .bd-drill-empty { font-size: 0.82rem; }
          .bd-drill-row { grid-template-columns: minmax(0, 1fr) auto; grid-template-areas: "name tokens" "pct cost" "bar bar" "pills pills"; padding: 0.7rem 0; }
          .bd-drill-row .bd-pill { background: var(--card-bg); }

          /* Active filter: floats above the tab bar, because it changes sections the reader has scrolled past. */
          .filter-bar {
            position: fixed; z-index: 8; margin: 0; border: 0; border-radius: 18px; flex-wrap: nowrap;
            left: max(var(--gutter), env(safe-area-inset-left)); right: max(var(--gutter), env(safe-area-inset-right));
            bottom: calc(5.4rem + env(safe-area-inset-bottom));
            background: var(--ink); padding: 0.4rem 0.4rem 0.4rem 0.95rem; box-shadow: var(--shadow-lg);
          }
          .filter-bar-info, .filter-bar-name, .filter-bar-prefix, .filter-bar-kind, .filter-bar-stats { color: var(--on-ink); font-size: 0.82rem; overflow-wrap: anywhere; }
          .filter-bar-info { gap: 0 0.35rem; }
          .filter-clear-btn { flex-shrink: 0; min-height: 46px; border: 0; border-radius: 14px; background: var(--card-bg); color: var(--text-primary); font-weight: 700; padding: 0 0.85rem; }
          body:has(.filter-bar) { padding-bottom: calc(12rem + env(safe-area-inset-bottom)); }

          /* First-run steps */
          .onboarding-card { background: none; border: 0; padding: 0; }
          .onboarding-head { margin: 0 0.25rem 0.7rem; }
          .onboarding-step { border: 0; border-radius: 24px; padding: 1rem; }
          .onboarding-sub, .onboarding-step-desc { font-size: 0.86rem; }
          .onboarding-title, .onboarding-step-title { font-size: 1rem; font-weight: 700; }
          .onboarding-num { width: 1.8rem; height: 1.8rem; font-size: 0.88rem; color: var(--text-primary); }
          .onboarding-cmd { font-family: MONO; font-size: 0.8rem; border: 0; }

          /* Tab bar */
          .tab-bar {
            display: flex; position: fixed; z-index: 9; left: 50%; transform: translateX(-50%);
            bottom: calc(0.75rem + env(safe-area-inset-bottom)); width: min(calc(100% - 2 * var(--gutter)), 27rem);
            padding: 5px; border-radius: 999px; background: var(--card-bg); box-shadow: 0 8px 28px rgb(8 33 40 / 0.16);
          }
          .tab-bar a {
            flex: 1 1 0; min-width: 0; min-height: 54px; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 0.1rem;
            border-radius: 999px; color: var(--text-secondary); text-decoration: none; font-size: 0.74rem; font-weight: 700; line-height: 1.2; white-space: nowrap;
          }
          .tab-bar a[aria-current] { background: var(--track-bg); color: var(--text-primary); }
          .tab-bar svg { width: 22px; height: 22px; }
          :is(.tab-bar a, .bd-row, .rank-row > summary, .filter-clear-btn, .mobile-sort-select):focus-visible { outline: 3px solid var(--quota); outline-offset: -3px; }
        }
        @media (max-width: 720px) and (prefers-color-scheme: dark) {
          .tab-bar { background: #162D33; box-shadow: 0 8px 28px rgb(0 0 0 / 0.5); }
        }
        /* Very large text or page zoom: em here follows the reader's own text size. Rows stack. */
        @media (max-width: 17em) {
          :root { --gutter: 0.5rem; }
          h1 { font-size: 1.4rem; }
          .title-wrap { grid-column: 1 / -1; }
          .settings-btn { grid-row: 2; grid-column: 1; justify-self: start; }
          .logout-form { grid-row: 2; grid-column: 2; }
          .stat:first-child .stat-value { font-size: 1.9rem; }
          .card, .overview-card, .mq-card, .heat-wrap, .trend-panel, .trend-filtered, .breakdown-group { padding-left: 0.75rem; padding-right: 0.75rem; }
          .ranking, .trend, .analysis, .member-quotas, .heatmap-card { padding: 0; }
          .rank-table, .model-rank-table { padding: 0.25rem 0.75rem; }
          .rank-line { grid-template-columns: auto minmax(0, 1fr); grid-template-areas: "name name" "tokens cost" "status status" "change change" "share share"; }
          .rank-line .c-status { margin-left: 0; }
          .bd-row, .bd-drill-row { grid-template-areas: "name name" "tokens cost" "pct pct" "bar bar" "pills pills"; }
          .bd-row .bd-tokens, .bd-drill-row .bd-tokens, .mr-row .bd-tokens { text-align: left; }
          .bd-row > .bd-pct { padding-left: 0; }
          .mr-row { grid-template-columns: auto minmax(0, 1fr); grid-template-areas: "name name" "tokens cost" "provider users" "pct pct" "bar bar"; }
          .mr-row .mr-users, .mr-row .bd-pct { text-align: left; }
          .mini-table tr { grid-template-columns: auto minmax(0, 1fr); }
          .mini-table td:first-child { grid-row: auto; grid-column: 1 / -1; }
          .rank-mobile-sort { flex-direction: column; align-items: stretch; }
          .mobile-sort-select { max-width: 100%; }
          .mode-switch { flex-wrap: wrap; }
          .filter-bar { flex-wrap: wrap; }
          .filter-bar-prefix, .filter-bar-kind { display: none; }
          .tab-bar a { font-size: min(0.74rem, 5.2vw); }
          .tab-bar svg { width: 18px; height: 18px; }
        }
""".replace("MONO", _MONO)


LOGIN_PHONE_CSS = PHONE_BASE_CSS + PHONE_MEDIA + """ {
          body { min-height: 100vh; min-height: 100dvh; }
          .login-card { --left: 0.3; border: 0; border-radius: 32px; padding: 2.25rem 1.25rem 1.75rem; box-shadow: none; }
          .brand-mark { width: 64px; height: 64px; border-radius: 16px; box-shadow: none; }
          h1 { font-size: 1.6rem; font-weight: 800; }
          p.subtitle { font-size: 0.95rem; color: var(--text-secondary); }
          .btn-google, .btn-primary { min-height: 52px; border: 0; border-radius: 14px; font-size: 1rem; font-weight: 700; }
          .btn-primary, .btn-primary:hover:not(:disabled) { background: var(--ink); color: var(--on-ink); }
          .input-text { min-height: 52px; border: 0; border-radius: 14px; background: var(--card-bg); font-size: 1rem; padding-right: 3.4rem; }
          .input-text::placeholder { color: var(--text-muted); opacity: 1; }
          .input-text:focus { box-shadow: 0 0 0 3px var(--spend); }
          .btn-icon-toggle { right: 4px; width: 44px; height: 44px; padding: 0; border-radius: 12px; color: var(--text-secondary); }
          .error-box { border: 0; border-radius: 14px; font-size: 0.9rem; }
          .token-hint { background: none; border: 0; padding: 0; color: var(--text-secondary); font-size: 0.84rem; overflow-wrap: anywhere; }
          .token-hint code { font-family: MONO; font-size: 0.8rem; border: 0; }
          .footer-note { font-size: 0.82rem; color: var(--text-secondary); }
        }
""".replace("MONO", _MONO)


SETTINGS_PHONE_CSS = PHONE_BASE_CSS + PHONE_MEDIA + """ {
          .top-bar { margin-bottom: 0.9rem; }
          .back-link { min-height: 46px; padding: 0 1.1rem; border-radius: 999px; background: var(--card-bg); color: var(--text-primary); font-size: 0.92rem; font-weight: 700; }
          .back-link:hover { text-decoration: none; }
          .user-badge { background: none; border: 0; padding: 0; color: var(--text-muted); overflow-wrap: anywhere; }
          .card { border: 0; border-radius: 24px; padding: 1.25rem 1rem; box-shadow: none; margin-bottom: 0.9rem; }
          .title-row .header-logo { display: none; }
          h1, h2 { font-size: 1.35rem; font-weight: 800; }
          .page-desc, .section-desc { font-size: 0.9rem; }
          label { font-size: 0.95rem; font-weight: 700; }
          .field-desc { font-size: 0.84rem; }
          .alert { border: 0; border-radius: 14px; font-size: 0.9rem; }
          .input-text { min-width: 0; max-width: 100%; min-height: 50px; border: 0; border-radius: 14px; font-size: 1rem; }
          .input-text:focus, .token-output:focus { box-shadow: 0 0 0 3px var(--spend); }
          .btn-row { gap: 0.6rem; }
          .btn-submit, .btn-cancel {
            flex: 1 1 0; display: inline-flex; align-items: center; justify-content: center; min-height: 50px;
            border: 0; border-radius: 14px; font-size: 0.98rem; font-weight: 700;
          }
          .btn-submit, .btn-submit:hover { background: var(--ink); color: var(--on-ink); }
          .btn-cancel { background: var(--track-bg); color: var(--text-primary); }
          .add-member-form, .token-copy-row, .cmd-row { flex-direction: column; align-items: stretch; }
          .add-member-form .btn-submit { flex: none; }
          .members-count { border: 0; font-size: 0.84rem; }
          .token-banner { background: var(--warning-wash); border: 0; border-radius: 18px; padding: 1rem; }
          .token-banner-title { font-size: 1rem; overflow-wrap: anywhere; }
          .token-banner-warn { font-size: 0.88rem; }
          .token-output { flex: none; min-height: 50px; border: 0; border-radius: 14px; font-family: MONO; font-size: 0.9rem; }
          .btn-copy { min-height: 46px; border: 0; border-radius: 14px; background: var(--track-bg); font-size: 0.9rem; font-weight: 700; }
          .btn-copy-primary, .btn-copy-primary:hover { background: var(--ink); color: var(--on-ink); }
          .btn-copy.is-copied { background: var(--green-bg); color: var(--green-text); }
          .guide-item { border: 0; border-radius: 18px; padding: 0.9rem; }
          .guide-heading, .guide-item-title { font-size: 0.94rem; font-weight: 700; }
          .guide-item-note { font-size: 0.86rem; }
          .cmd-code { flex: none; border: 0; border-radius: 12px; padding: 0.7rem 0.8rem; font-family: MONO; font-size: 0.8rem; }
          .member-table-wrap { border: 0; border-radius: 0; overflow: visible; }
          .member-head { display: none; }
          .member-row { grid-template-columns: auto minmax(0, 1fr) auto; gap: 0.3rem 0.75rem; padding: 1rem 0; }
          .member-row > :nth-child(1) { grid-column: 1 / 3; grid-row: 1; }
          .member-row > :nth-child(2) { grid-column: 3; grid-row: 1; }
          .member-row > :nth-child(4) { grid-column: 2 / 4; }
          .member-row > .member-actions { grid-column: 1 / -1; justify-content: stretch; gap: 0.6rem; margin-top: 0.45rem; }
          .member-name { white-space: normal; overflow-wrap: anywhere; font-size: 1.02rem; font-weight: 700; }
          .member-mono { font-size: 0.86rem; white-space: normal; }
          .status-badge { font-size: 0.78rem; border-radius: 8px; }
          .inline-form { flex: 1 1 0; }
          .btn-secondary, .btn-danger { width: 100%; min-height: 46px; border: 0; border-radius: 14px; font-size: 0.9rem; font-weight: 700; }
          .btn-secondary { background: var(--panel); }
          .btn-danger { background: var(--red-bg); }
          .members-empty { border: 0; border-radius: 18px; }
        }
        @media (max-width: 17em) {
          .btn-row, .member-row > .member-actions { flex-direction: column; align-items: stretch; }
          .btn-row > *, .inline-form { flex: none; }
        }
""".replace("MONO", _MONO)


ERROR_PHONE_CSS = PHONE_BASE_CSS + PHONE_MEDIA + """ {
          * { box-sizing: border-box; margin: 0; padding: 0; }
          body { min-height: 100vh; min-height: 100dvh; display: flex; flex-direction: column; justify-content: center; background: var(--bg); color: var(--text-primary); }
          h1 { font-size: 0.95rem; font-weight: 600; color: var(--text-muted); text-align: center; overflow-wrap: anywhere; }
          .wide-only { display: none; }
          .error-card { display: block; margin-top: 1rem; padding: 1.75rem 1.25rem 1.25rem; border-radius: 32px; background: var(--card-bg); text-align: center; }
          .error-card p { font-size: 1.2rem; font-weight: 800; line-height: 1.4; }
          .error-card a {
            display: flex; align-items: center; justify-content: center; min-height: 50px; margin-top: 1.4rem;
            border-radius: 14px; background: var(--ink); color: var(--on-ink); font-weight: 700; text-decoration: none;
          }
        }
        @media (prefers-color-scheme: dark) and (max-width: 720px) { html { color-scheme: dark; } }
"""


def render_error_html(
    heading: str,
    message: str,
    *,
    link: str = "/",
    link_text: str = "返回看板",
    wide_html: str = "",
) -> bytes:
    """A plain error page. Wide windows show the bare heading (and ``wide_html``, trusted markup);
    phones add what happened and a way back, because an installed app has no address bar."""
    wide = f'<div class="wide-only">{wide_html}</div>' if wide_html else ""
    return (
        '<!DOCTYPE html><html><head><meta charset="utf-8">'
        f"{head_tags()}<style>{ERROR_PHONE_CSS}</style></head><body>"
        f"<h1>{html.escape(heading)}</h1>{wide}"
        f'<div class="phone-only error-card" lang="zh-CN"><p>{html.escape(message)}</p>'
        f'<a href="{html.escape(link, quote=True)}">{html.escape(link_text)}</a></div>'
        "</body></html>"
    ).encode("utf-8")


# ---------------------------------------------------------------- dashboard markup

def tank_water(used_percent: float) -> str:
    """Water for one quota window: the level is what is left. Same limits as ``_pct_color``."""
    used = max(0.0, min(100.0, used_percent))
    level = "critical" if used >= 95.0 else "warning" if used >= 80.0 else "normal"
    flag = '<span class="phone-only tank-flag">快用完</span>' if level == "critical" else ""
    return (
        f'<span class="phone-only tank-water" data-level="{level}" style="--left: {(100.0 - used) / 100.0:.3f};" '
        f'aria-hidden="true"></span>{flag}'
    )


def quota_heading() -> str:
    return '<div class="phone-only phone-head" id="quota"><h2>额度</h2><span>水位 = 还剩多少</span></div>'


_TAB_ICONS = {
    "view-overview": '<path d="M4 11.5 12 4.5l8 7V19a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 19z"/><path d="M9.5 20.5v-6h5v6"/>',
    "quota": '<path d="M12 3.5c3.6 4.3 6 7.3 6 10.5a6 6 0 0 1-12 0c0-3.2 2.4-6.2 6-10.5z"/>',
    "ranking": '<circle cx="9" cy="8.5" r="3.5"/><path d="M3 19.5c.4-3.5 2.7-5.5 6-5.5s5.6 2 6 5.5"/><path d="M15.5 5.3a3.5 3.5 0 0 1 0 6.4M17.5 14.5c2 .7 3.2 2.4 3.5 5"/>',
    "trend": '<path d="M5 20v-6M10 20V9M15 20v-8M20 20V4"/>',
    "analysis": '<path d="M12 3.5a8.5 8.5 0 1 0 8.5 8.5H12z"/><path d="M16 3.8a8.5 8.5 0 0 1 4.3 4.4"/>',
}


def render_tab_bar(has_quota: bool, has_range: bool) -> str:
    """Bottom tabs. Plain anchors, so they work before (or without) the script."""
    out = ['<nav class="phone-only tab-bar" aria-label="页面分区">']
    for target, label, shown in (
        ("view-overview", "总览", True),
        ("quota", "额度", has_quota),
        ("ranking", "成员", has_range),
        ("trend", "趋势", has_range),
        ("analysis", "分析", has_range),
    ):
        current = ' aria-current="true"' if target == "view-overview" else ""
        hidden = "" if shown else " hidden"
        out.append(
            f'<a href="#{target}" data-tab="{target}"{current}{hidden}>'
            '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" '
            f'stroke-linejoin="round" aria-hidden="true">{_TAB_ICONS[target]}</svg><span>{label}</span></a>'
        )
    out.append("</nav>")
    return "".join(out)
