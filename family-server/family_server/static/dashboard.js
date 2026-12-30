// Family dashboard v2: switches time ranges without a reload, sorts the ranking,
// and shows chart/pool/heatmap readouts. Data comes from <script type="application/json" id="dash-data">
// (never executed). The server already rendered the requested range; this file
// re-renders the range-dependent sections with the same markup as dashboard_view.py.
// All data is inserted with textContent / setAttribute, never parsed as HTML.
(function () {
  "use strict";

  // Reset countdowns tick even if the data block is missing; same text as countdown_text() in Python.
  function countdownText(ms) {
    var secs = Math.floor(ms / 1000);
    if (secs <= 0) return "已到重置时间";
    var days = Math.floor(secs / 86400);
    var hours = Math.floor((secs % 86400) / 3600);
    var minutes = Math.floor((secs % 3600) / 60);
    if (days > 0) return days + " 天 " + hours + " 小时 " + minutes + " 分";
    if (hours > 0) return hours + " 小时 " + minutes + " 分";
    if (minutes > 0) return minutes + " 分钟";
    return "不到 1 分钟";
  }
  function tickCountdowns() {
    var now = Date.now();
    var els = document.querySelectorAll("[data-reset-at]");
    for (var i = 0; i < els.length; i++) {
      var at = Date.parse(els[i].getAttribute("data-reset-at"));
      if (isNaN(at)) continue;
      els[i].textContent = countdownText(at - now);
      var quota = els[i].closest(".pool-window, .mq-window");
      if (quota) quota.classList.toggle("quota-expired", at <= now);
    }
  }
  tickCountdowns();
  setInterval(tickCountdowns, 15000);

  var dataEl = document.getElementById("dash-data");
  if (!dataEl) return;
  var DATA;
  try {
    DATA = JSON.parse(dataEl.textContent);
  } catch (e) {
    return;
  }

  var SVG_NS = "http://www.w3.org/2000/svg";
  var FEATURES = DATA.features || {};
  var AGY_ENABLED = FEATURES.antigravity_enabled !== false;
  var LABELS = {};
  DATA.order.forEach(function (pair) { LABELS[pair[0]] = pair[1]; });
  var MEMBERS = {};
  DATA.members.forEach(function (m) { MEMBERS[m.id] = m; });
  var STATUS_TEXT = { ok: "正常", stale: "超过 2 小时未上报", never: "从未上报" };
  var STATUS_CLASS = { ok: "badge badge-active", stale: "badge badge-stale", never: "badge badge-stale badge-never" };
  var MODES = [["person", "按人"], ["model", "按模型"], ["agent", "按代理"]];
  var MOBILE_SORT_OPTIONS = [
    ["tokens:descending", "Token ↓"],
    ["cost:descending", "API 估算 ↓"],
    ["change:descending", "变化 ↓"],
    ["name:ascending", "成员 A–Z"],
    ["last:descending", "最近上报 ↓"]
  ];

  // Drawn by the server with the right link or command; kept for when a range is redrawn.
  var onboardingCard = document.querySelector(".onboarding-card");
  if (onboardingCard) onboardingCard = onboardingCard.cloneNode(true);
  var state = { range: DATA.range, sortKey: "tokens", sortDir: "descending", filter: null };
  var activeTrendChart = null;
  var activeTrendFilteredSeries = null;
  var tooltip = h("div", "chart-tooltip");
  tooltip.setAttribute("role", "tooltip");
  tooltip.hidden = true;
  document.body.appendChild(tooltip);
  var activeTarget = null;
  var tooltipPinned = false;

  // ------------------------------------------------------------ phone layout
  // Same limit as phone_view.py. On a phone the page is one column in a different order.
  var PHONE = window.matchMedia("(max-width: 720px)");
  var STILL = window.matchMedia("(prefers-reduced-motion: reduce)");
  var tabBar = document.querySelector(".tab-bar");
  var container = document.querySelector(".container");
  var viewMain = document.getElementById("view-main");
  var heatmap = document.querySelector(".heatmap-card");  // kept: a redraw empties #view-main around it

  // Drawn 1:1 so the axis text keeps its size; 2rem is the padding inside the chart card.
  function phoneChartWidth() {
    var rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
    return Math.max(120, Math.floor(viewMain.parentNode.clientWidth - 2 * rem));
  }

  // The style sheet already shows this order. Moving the nodes too keeps Tab and screen readers in step.
  function arrange() {
    var rangeWrap = document.querySelector(".range-tabs-wrap");
    var overview = document.getElementById("view-overview");
    var quota = ["#quota", ".pool", ".member-quotas"].map(function (sel) {
      return container.querySelector(":scope > " + sel);
    }).filter(Boolean);
    var parts = PHONE.matches ? [rangeWrap, overview].concat(quota) : quota.concat([rangeWrap, overview]);
    parts.forEach(function (el) { container.insertBefore(el, viewMain); });

    var phoneOrder = ["#ranking", "#trend", ".heatmap-card", "#analysis", '[data-breakdown="agents"]', '[data-breakdown="providers"]', ".filter-bar"];
    var wideOrder = ['[data-breakdown="agents"]', '[data-breakdown="providers"]', ".filter-bar", "#trend", "#ranking", "#analysis"];
    if (PHONE.matches) viewMain.appendChild(heatmap);
    else container.insertBefore(heatmap, viewMain.nextSibling);
    (PHONE.matches ? phoneOrder : wideOrder).forEach(function (sel) {
      var el = viewMain.querySelector(":scope > " + sel);
      if (el) viewMain.appendChild(el);
    });
    syncTabs();
  }

  function tabLinks() {
    return tabBar ? Array.prototype.slice.call(tabBar.querySelectorAll("[data-tab]")) : [];
  }
  function markTab(id) {
    tabLinks().forEach(function (a) {
      if (a.getAttribute("data-tab") === id) a.setAttribute("aria-current", "true");
      else a.removeAttribute("aria-current");
    });
  }
  function currentTab() {
    var active = tabBar && tabBar.querySelector("[aria-current]");
    return active ? active.getAttribute("data-tab") : "view-overview";
  }
  // A tab disappears with its section, e.g. when a range has nothing to show.
  function syncTabs() {
    tabLinks().forEach(function (a) { a.hidden = !document.getElementById(a.getAttribute("data-tab")); });
    spyTabs();
  }
  var jumpingUntil = 0;
  function spyTabs() {
    if (!PHONE.matches || Date.now() < jumpingUntil) return;
    var line = window.innerHeight * 0.4;
    var atEnd = window.scrollY > 0 && window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 2;
    var current = "view-overview";
    tabLinks().forEach(function (a) {
      var id = a.getAttribute("data-tab");
      var el = document.getElementById(id);
      if (el && (atEnd || el.getBoundingClientRect().top <= line)) current = id;
    });
    markTab(current);
  }
  function jumpTo(id) {
    var el = document.getElementById(id);
    if (!el) return;
    markTab(id);
    jumpingUntil = Date.now() + (STILL.matches ? 80 : 900);
    var behavior = STILL.matches ? "auto" : "smooth";
    if (id === "view-overview") window.scrollTo({ top: 0, behavior: behavior });
    else el.scrollIntoView({ block: "start", behavior: behavior });
  }
  // Redrawing changes heights above the reader's thumb; put what they were looking at back in place.
  function keepInPlace(find, change) {
    var before = PHONE.matches && window.scrollY > 0 ? find() : null;
    var top = before ? before.getBoundingClientRect().top : 0;
    change();
    var after = before ? find() : null;
    if (after) window.scrollBy({ top: after.getBoundingClientRect().top - top, behavior: "instant" });
    spyTabs();
  }

  // ------------------------------------------------------------ formatting
  function fmtTokens(n) {
    if (n >= 1e9) return (n / 1e9).toFixed(2) + "B";
    if (n >= 1e6) return (n / 1e6).toFixed(2) + "M";
    if (n >= 1e3) return (n / 1e3).toFixed(1) + "k";
    return String(n);
  }
  function fmtCost(c) {
    return "$" + Number(c).toLocaleString("en-US", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }
  function fmtApproxCost(c) {
    var val = Number(c) || 0;
    if (val <= 0) return "≈ $0";
    if (val >= 10) return "≈ $" + Math.round(val).toLocaleString("en-US");
    return "≈ $" + val.toLocaleString("en-US", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }
  function md(iso) {
    if (!iso) return "";
    if (iso.length === 10) return iso.slice(5, 7) + "/" + iso.slice(8, 10);
    return iso;
  }
  function signed(p) {
    return (p > 0 ? "+" : p < 0 ? "-" : "+") + Math.abs(p).toFixed(1) + "%";
  }
  function formatChange(pct, cur, prev) {
    if (prev === null || prev === undefined) return ["—", ""];
    if (prev <= 0) return cur > 0 ? ["新增", "up"] : ["—", ""];
    if (pct === null || Math.abs(pct) < 0.05) return ["0.0%", ""];
    return [signed(pct), pct > 0 ? "up" : "down"];
  }
  function rangeTitle(r) {
    if (r.key === "all") return r.label;
    if (r.start === r.end) return r.label + " · " + md(r.start);
    return r.label + " · " + md(r.start) + " – " + md(r.end);
  }

  // ------------------------------------------------------------ DOM helpers
  function h(tag, cls, text) {
    var el = document.createElement(tag);
    if (cls) el.className = cls;
    if (text !== undefined && text !== null) el.textContent = String(text);
    return el;
  }
  function add(parent) {
    for (var i = 1; i < arguments.length; i++) {
      if (arguments[i]) parent.appendChild(arguments[i]);
    }
    return parent;
  }
  function svg(tag, attrs) {
    var el = document.createElementNS(SVG_NS, tag);
    for (var k in attrs) {
      if (Object.prototype.hasOwnProperty.call(attrs, k)) el.setAttribute(k, attrs[k]);
    }
    return el;
  }
  function dot(color) {
    var d = h("span", "color-dot");
    d.style.background = color;
    return d;
  }
  function shareCell(share, color, cls) {
    var cell = h("div", "share-cell" + (cls ? " " + cls : ""));
    var bg = h("div", "share-bar-bg");
    var fill = h("div", "share-bar-fill");
    fill.style.width = Math.min(100, share).toFixed(1) + "%";
    fill.style.background = color;
    add(cell, add(bg, fill), h("span", "share-pct", share.toFixed(1) + "%"));
    return cell;
  }

  // ------------------------------------------------------------ overview
  function renderOverview(r, key) {
    if (!r) {
      var emptySec = h("section", "card");
      var emptyHead = h("div", "section-head");
      emptyHead.appendChild(h("h2", "section-title", LABELS[key] || ""));
      emptySec.appendChild(emptyHead);
      var emptyMsg = AGY_ENABLED
        ? "暂无 Google AI Ultra 额度重置时间，无法计算「重置以来」。"
        : "暂无额度重置时间，无法计算「重置以来」。";
      emptySec.appendChild(h("div", "empty-state", emptyMsg));
      return emptySec;
    }
    var sec = h("section", "overview-card water-hero");
    var head = h("div", "section-head");
    sec.appendChild(head);
    head.appendChild(h("h2", "section-title", rangeTitle(r)));
    if (r.note) head.appendChild(h("span", "range-note", r.note));
    var grid = h("div", "stat-grid");
    sec.appendChild(grid);
    function stat(label, value, sub, cls) {
      add(grid, add(h("div", "stat"), h("div", "stat-label", label),
        h("div", "stat-value" + (cls ? " " + cls : ""), value), h("div", "stat-sub", sub)));
    }
    var tot = r.total;
    var tokens = tot.tokens.total;
    stat("总 token", fmtTokens(tokens), "API 估算 " + fmtCost(tot.cost));
    if (r.compare_label && tot.prev_tokens !== null) {
      if (r.compare_mode === "reference") {
        stat(r.compare_label, fmtTokens(tot.prev_tokens), "API 估算 " + fmtCost(tot.prev_cost || 0));
      } else {
        var ch = formatChange(tot.change_pct, tokens, tot.prev_tokens);
        stat(r.compare_label, ch[0], r.compare_label.slice(1) + " " + fmtTokens(tot.prev_tokens), ch[1]);
      }
    }
    stat("活跃成员", r.active_members + "/" + r.member_count, "该时段有用量");
    if (r.elapsed_days > 1) stat("日均 token", fmtTokens(r.daily_avg), "按 " + r.elapsed_days + " 天");
    if (r.peak && r.elapsed_days > 1 && r.peak.tokens < tokens) stat(r.bucket === "day" ? "峰值日" : "峰值月", fmtTokens(r.peak.tokens), md(r.peak.key));
    sec.appendChild(h("p", "cost-notice", DATA.cost_note));
    return sec;
  }

  // ------------------------------------------------------------ breakdown (agents & providers)
  var PROVIDER_COLORS = {
    anthropic: "#d97706", google: "#3b82f6", xai: "#8b5cf6", openai: "#10b981",
    deepseek: "#06b6d4", minimax: "#ec4899", qwen: "#6366f1", moonshot: "#f59e0b",
    kimi: "#f59e0b", zhipu: "#2563eb", glm: "#2563eb", alibaba: "#ea580c",
    bytedance: "#0284c7", volcengine: "#0284c7", mistral: "#f97316", cohere: "#14b8a6",
    meta: "#1d4ed8", groq: "#dc2626", perplexity: "#0d9488", together: "#4f46e5",
    openrouter: "#7c3aed", github: "#1f883d", cursor: "#334155", trae: "#22cc00",
    qoder: "#248bb2", other: "#64748b"
  };
  var AGENT_COLORS = {
    claude: "#d97757", codex: "#3e79d6", antigravity: "#7a6ad8", grok: "#0c7e86",
    minimax: "#d63a8a", qwen: "#082dff", commandcode: "#2e1b9c", opencode: "#b08a1e",
    copilot: "#1f883d", pi: "#c41e3a", workbuddy: "#b662ca", workbuddy_ai: "#005e52",
    grok_bot: "#dc3c00", qoderwork: "#823d44", qodercli: "#6e7f15", qodercli_cn: "#872b83",
    zcode: "#3c5a31", kimicode: "#985c26", musecode: "#c77c80", codebuddy: "#00a097",
    qoder_ide: "#248bb2", hermes: "#a2a600", openclaw: "#a8005c", devin: "#006694",
    mimocode: "#c27c38", prime_agent: "#8f32d0", omp: "#005462", deepseek_harness: "#0044a0",
    qwenwork: "#00a06b", trae: "#22cc00", trae_cn: "#ff88cc"
  };

  var PROVIDER_DISPLAY_NAMES = {
    anthropic: "Anthropic", openai: "OpenAI", google: "Google", xai: "xAI",
    deepseek: "DeepSeek", minimax: "MiniMax", qwen: "Qwen", moonshot: "Moonshot",
    kimi: "Kimi", zhipu: "Zhipu", glm: "GLM", alibaba: "Alibaba",
    bytedance: "ByteDance", volcengine: "Volcengine", mistral: "Mistral", cohere: "Cohere",
    meta: "Meta", groq: "Groq", perplexity: "Perplexity", together: "Together",
    openrouter: "OpenRouter", github: "GitHub", cursor: "Cursor", trae: "Trae",
    qoder: "Qoder", other: "Other"
  };

  function inferProviderKey(model) {
    var m = String(model || "").trim().toLowerCase();
    if (!m) return "";
    if (m.indexOf("claude") !== -1) return "anthropic";
    if (/^(gpt|o1|o3|o4|codex)/.test(m) || m.indexOf("chatgpt") !== -1) return "openai";
    if (m.indexOf("gemini") !== -1 || m.indexOf("gemma") !== -1) return "google";
    if (m.indexOf("grok") !== -1) return "xai";
    if (m.indexOf("deepseek") !== -1) return "deepseek";
    if (m.indexOf("minimax") !== -1) return "minimax";
    if (m.indexOf("qwen") !== -1) return "qwen";
    if (m.indexOf("kimi") !== -1 || m.indexOf("moonshot") !== -1) return "moonshot";
    if (m.indexOf("glm") !== -1 || m.indexOf("zhipu") !== -1) return "zhipu";
    if (m.indexOf("mistral") !== -1 || m.indexOf("codestral") !== -1) return "mistral";
    return "";
  }

  function providerDisplayName(provider, model) {
    var raw = String(provider || "").trim() || inferProviderKey(model);
    if (!raw) return "";
    var low = raw.toLowerCase();
    return Object.prototype.hasOwnProperty.call(PROVIDER_DISPLAY_NAMES, low) ? PROVIDER_DISPLAY_NAMES[low] : raw;
  }

  function providerColor(provider, fallbackIdx) {
    var key = String(provider || "").trim().toLowerCase();
    if (Object.prototype.hasOwnProperty.call(PROVIDER_COLORS, key)) return PROVIDER_COLORS[key];
    return DATA.palette[(fallbackIdx || 0) % DATA.palette.length] || "var(--heat-2)";
  }

  function modelProviderColor(row, fallbackIdx) {
    if (row && row.other) return "var(--text-muted)";
    if (row && row.provider_color) return String(row.provider_color);
    var prov = (row && row.provider) ? String(row.provider).trim() : inferProviderKey(row && row.model);
    if (prov) return providerColor(prov, fallbackIdx);
    return DATA.palette[(fallbackIdx || 0) % DATA.palette.length] || "var(--heat-2)";
  }

  function breakdownColor(kind, row, idx) {
    if (row.color) return row.color;
    var key = String(row.key || row.label || "").trim().toLowerCase();
    var map = (kind === "agents" || kind === "agent") ? AGENT_COLORS : PROVIDER_COLORS;
    if (Object.prototype.hasOwnProperty.call(map, key)) return map[key];
    return DATA.palette[idx % DATA.palette.length] || "var(--heat-2)";
  }

  function lookupCI(obj, key) {
    if (!obj || typeof obj !== "object") return null;
    if (Object.prototype.hasOwnProperty.call(obj, key)) return obj[key];
    var low = String(key || "").toLowerCase();
    for (var k in obj) {
      if (Object.prototype.hasOwnProperty.call(obj, k) && k.toLowerCase() === low) return obj[k];
    }
    return null;
  }

  function parseFilterParam(raw) {
    if (!raw || typeof raw !== "string") return null;
    var idx = raw.indexOf(":");
    if (idx <= 0) return null;
    var kind = raw.slice(0, idx).trim().toLowerCase();
    var key = raw.slice(idx + 1).trim();
    if ((kind !== "provider" && kind !== "agent") || !key) return null;
    return { kind: kind, key: key };
  }

  function filterMatches(filter, kind, key) {
    if (!filter) return false;
    return filter.kind === kind && String(filter.key || "").toLowerCase() === String(key || "").toLowerCase();
  }

  function findBreakdownRow(r, kind, key) {
    var list = (kind === "agent" ? r.agents : r.providers) || [];
    var low = String(key || "").toLowerCase();
    for (var i = 0; i < list.length; i++) {
      var rk = String(list[i].key || list[i].label || "");
      if (rk === key || rk.toLowerCase() === low) return { row: list[i], idx: i };
    }
    return null;
  }

  // One agent's own amounts. tokens is null where the reports do not say which agent used the model.
  function agentModelRows(source, allModels, totalTokens) {
    var info = {};
    (allModels || []).forEach(function (m) { info[String(m.model || "").toLowerCase()] = m; });
    return source.model_usage.map(function (u, idx) {
      var known = info[String(u.model).toLowerCase()] || {};
      var provider = known.provider || inferProviderKey(u.model);
      return {
        model: u.model,
        provider: provider,
        provider_color: known.provider_color || modelProviderColor({ model: u.model, provider: provider }, idx),
        tokens: u.tokens,
        cost: u.cost,
        share: totalTokens > 0 ? (Number(u.tokens || 0) / totalTokens * 100) : 0,
        users: u.users
      };
    });
  }

  function memberSliceForFilter(memberRow, kind, key, breakdownRow) {
    var raw = kind === "provider"
      ? lookupCI(memberRow.by_provider, key)
      : lookupCI(memberRow.by_agent, key);
    if (raw) {
      var rawModels = Array.isArray(raw.models) ? raw.models : [];
      var normModels = [];
      if (kind === "agent" && Array.isArray(raw.model_usage)) {
        normModels = agentModelRows(raw, memberRow.models, Number(raw.tokens || 0));
      } else if (rawModels.length && typeof rawModels[0] === "string") {
        var nameSet = {};
        rawModels.forEach(function (mn) { nameSet[String(mn).toLowerCase()] = true; });
        var matched = (memberRow.models || []).filter(function (mr) {
          return !mr.other && nameSet[String(mr.model || "").toLowerCase()];
        });
        var sumTok = 0;
        matched.forEach(function (mr) { sumTok += Number(mr.tokens || 0); });
        normModels = matched.map(function (mr) {
          return {
            model: mr.model,
            provider: mr.provider || "",
            provider_color: mr.provider_color || modelProviderColor(mr, 0),
            tokens: Number(mr.tokens || 0),
            cost: Number(mr.cost || 0),
            share: sumTok > 0 ? (Number(mr.tokens || 0) / sumTok * 100) : 0
          };
        });
        if (!normModels.length) {
          normModels = rawModels.map(function (mn, idx) {
            return {
              model: String(mn),
              provider: inferProviderKey(mn),
              provider_color: modelProviderColor({ model: mn }, idx),
              tokens: null,
              cost: null,
              share: 0
            };
          });
        }
      } else {
        normModels = rawModels.map(function (mr, idx) {
          return {
            model: String(mr.model || ""),
            provider: mr.provider || "",
            provider_color: mr.provider_color || modelProviderColor(mr, idx),
            tokens: Number(mr.tokens || 0),
            cost: Number(mr.cost || 0),
            share: Number(mr.share || 0),
            other: Boolean(mr.other)
          };
        });
      }
      return {
        tokens: Number(raw.tokens || 0),
        cost: Number(raw.cost || 0),
        models: normModels,
        modelNames: rawModels.map(function (item) {
          return typeof item === "string" ? item : String(item.model || "");
        }).filter(Boolean),
        series: Array.isArray(raw.series) ? raw.series.map(Number) : []
      };
    }

    // Defensive fallback when backend by_provider/by_agent fields are absent.
    if (kind === "provider") {
      var low = String(key || "").toLowerCase();
      var pModels = (memberRow.models || []).filter(function (mr) {
        if (mr.other) return false;
        var p = String(mr.provider || inferProviderKey(mr.model) || "").toLowerCase();
        return p === low;
      });
      var pTok = 0, pCost = 0;
      pModels.forEach(function (mr) {
        pTok += Number(mr.tokens || 0);
        pCost += Number(mr.cost || 0);
      });
      return {
        tokens: pTok,
        cost: pCost,
        models: pModels.map(function (mr, idx) {
          return {
            model: mr.model,
            provider: mr.provider || key,
            provider_color: mr.provider_color || modelProviderColor(mr, idx),
            tokens: Number(mr.tokens || 0),
            cost: Number(mr.cost || 0),
            share: pTok > 0 ? (Number(mr.tokens || 0) / pTok * 100) : 0
          };
        }),
        modelNames: pModels.map(function (mr) { return String(mr.model || ""); }).filter(Boolean),
        series: []
      };
    }

    if (breakdownRow && Array.isArray(breakdownRow.member_rows)) {
      for (var j = 0; j < breakdownRow.member_rows.length; j++) {
        var bm = breakdownRow.member_rows[j];
        if (bm.id === memberRow.id) {
          var bmModels = Array.isArray(bm.models) ? bm.models : [];
          return {
            tokens: Number(bm.tokens || 0),
            cost: Number(bm.cost || 0),
            models: [],
            modelNames: bmModels.map(String),
            series: []
          };
        }
      }
    }
    return { tokens: 0, cost: 0, models: [], modelNames: [], series: [] };
  }

  function resolveFilterContext(r, filter) {
    if (!r || !filter) return null;
    var found = findBreakdownRow(r, filter.kind, filter.key);
    var row = found ? found.row : null;
    var idx = found ? found.idx : 0;
    var key = row ? String(row.key || row.label || filter.key) : filter.key;
    var label = row ? String(row.label || row.key || filter.key) : (
      filter.kind === "provider" ? providerDisplayName(filter.key, "") : filter.key
    );
    var color = row ? breakdownColor(filter.kind, row, idx) : breakdownColor(filter.kind, { key: key }, 0);
    var memberRows = [];
    if (row && Array.isArray(row.member_rows)) {
      memberRows = row.member_rows.slice();
    } else {
      var derived = [];
      var sumTok = 0;
      (r.members || []).forEach(function (mRow) {
        var sl = memberSliceForFilter(mRow, filter.kind, key, row);
        if (sl.tokens <= 0 && sl.cost <= 0) return;
        sumTok += sl.tokens;
        var meta = MEMBERS[mRow.id] || {};
        derived.push({
          id: mRow.id,
          name: meta.name || String(mRow.id),
          color: meta.color || "var(--accent)",
          tokens: sl.tokens,
          cost: sl.cost,
          share: 0,
          models: sl.modelNames
        });
      });
      derived.forEach(function (d) { d.share = sumTok > 0 ? (d.tokens / sumTok * 100) : 0; });
      derived.sort(function (a, b) { return (b.tokens - a.tokens) || (b.cost - a.cost) || (a.id - b.id); });
      memberRows = derived;
    }
    var totalTokens = row ? Number(row.tokens || 0) : memberRows.reduce(function (acc, m) { return acc + Number(m.tokens || 0); }, 0);
    var totalCost = row ? Number(row.cost || 0) : memberRows.reduce(function (acc, m) { return acc + Number(m.cost || 0); }, 0);
    return {
      kind: filter.kind,
      kindLabel: filter.kind === "provider" ? "服务商" : "代理",
      key: key,
      label: label,
      color: color,
      row: row,
      tokens: totalTokens,
      cost: totalCost,
      memberRows: memberRows
    };
  }

  function breakdownPills(kind, row) {
    var models = Array.isArray(row.models) ? row.models : [];
    if (kind === "providers" || models.length) {
      var totalCount = (row.models_total !== undefined && row.models_total !== null) ? Number(row.models_total) : models.length;
      var shown = models.slice(0, 4).map(String);
      return [shown, Math.max(0, totalCount - shown.length), ""];
    }
    var members = Array.isArray(row.members) ? row.members : [];
    if (members.length) {
      var shownM = members.slice(0, 4).map(String);
      return [shownM, Math.max(0, members.length - shownM.length), " bd-pill-member"];
    }
    var users = Number(row.users || 0);
    if (users > 0) return [[users + " 人"], 0, " bd-pill-member"];
    return [[], 0, ""];
  }

  function renderDrilldownDrawer(filterCtx) {
    var drawer = h("div", "bd-drilldown");
    drawer.setAttribute("role", "region");
    drawer.setAttribute("aria-label", filterCtx.label + " 成员用量分布");
    drawer.style.setProperty("--filter-color", filterCtx.color);
    var members = filterCtx.memberRows || [];
    add(drawer, add(h("div", "bd-drill-head"),
      h("span", "bd-drill-title", "成员用量分布"),
      h("span", "bd-drill-count", members.length + " 位成员")));
    if (!members.length) {
      drawer.appendChild(h("div", "bd-drill-empty", "该时段暂无成员使用明细"));
      return drawer;
    }
    var tbl = h("div", "bd-drill-table");
    members.forEach(function (m) {
      var meta = MEMBERS[m.id] || {};
      var mColor = m.color || meta.color || "var(--accent)";
      var mName = String(m.name || meta.name || "");
      var tok = Number(m.tokens || 0);
      var share = Number(m.share || 0);
      var costStr = fmtApproxCost(m.cost || 0);
      var models = Array.isArray(m.models) ? m.models : [];

      var rowEl = h("div", "bd-drill-row");
      var d = h("span", "color-dot bd-dot");
      d.style.background = mColor;
      var lblEl = h("span", "bd-label", mName);
      lblEl.title = mName;
      rowEl.appendChild(add(h("div", "bd-name"), d, lblEl));

      var pillsEl = h("div", "bd-pills");
      models.slice(0, 4).forEach(function (mn) {
        var pe = h("span", "bd-pill", String(mn));
        pe.title = String(mn);
        pillsEl.appendChild(pe);
      });
      if (models.length > 4) {
        pillsEl.appendChild(h("span", "bd-pill bd-pill-more", "+" + (models.length - 4)));
      }
      rowEl.appendChild(pillsEl);

      var barWrap = h("div", "bd-bar-wrap");
      barWrap.setAttribute("aria-hidden", "true");
      var track = h("div", "bd-bar-track");
      var fill = h("div", "bd-bar-fill");
      fill.style.width = Math.min(100, share).toFixed(1) + "%";
      fill.style.background = mColor;
      if (tok > 0) fill.style.minWidth = "3px";
      add(rowEl, add(barWrap, add(track, fill)),
        h("div", "bd-pct", share.toFixed(1) + "%"),
        h("div", "bd-tokens", fmtTokens(tok)),
        h("div", "bd-cost", costStr));
      tbl.appendChild(rowEl);
    });
    drawer.appendChild(tbl);
    return drawer;
  }

  function renderFilterBar(filterCtx) {
    var bar = h("div", "filter-bar");
    bar.setAttribute("role", "status");
    bar.setAttribute("aria-live", "polite");
    bar.style.setProperty("--filter-color", filterCtx.color);
    var info = h("div", "filter-bar-info");
    var d = h("span", "color-dot bd-dot");
    d.style.background = filterCtx.color;
    var stats = " · " + fmtTokens(filterCtx.tokens) + " tokens · " + fmtApproxCost(filterCtx.cost) +
      " · " + (filterCtx.memberRows ? filterCtx.memberRows.length : 0) + " 位成员";
    add(info,
      h("span", "filter-bar-prefix", "当前筛选："),
      d,
      h("span", "filter-bar-name", filterCtx.label),
      h("span", "filter-bar-kind", "（" + filterCtx.kindLabel + "）"),
      h("span", "filter-bar-stats", stats));
    var btn = h("button", "filter-clear-btn", "显示全部 ×");
    btn.type = "button";
    btn.setAttribute("data-action", "clear-filter");
    add(bar, info, btn);
    return bar;
  }

  function renderBreakdown(r, kind, filterCtx) {
    var isAgents = kind === "agents";
    var filterKind = isAgents ? "agent" : "provider";
    var rows = (isAgents ? r.agents : r.providers) || [];
    var title = isAgents ? "按代理 Token 分布" : "按服务商 Token 分布";
    var emptyMsg = isAgents ? "该时段暂无代理用量明细" : "该时段暂无服务商用量明细";
    var totalTokens = (r.total && r.total.tokens && r.total.tokens.total) ? r.total.tokens.total : 0;
    if (totalTokens <= 0 && rows.length) {
      rows.forEach(function (row) { totalTokens += Number(row.tokens || 0); });
    }

    if (!rows.length) {
      var emptySec = h("section", "card breakdown-empty");
      emptySec.setAttribute("data-breakdown", kind);
      add(emptySec,
        add(h("div", "dist-head"), h("h2", "dist-title", title), h("span", "dist-total", "0 tokens")),
        h("div", "empty-state", emptyMsg));
      return emptySec;
    }

    var groupHasActive = Boolean(filterCtx && filterCtx.kind === filterKind);
    var sec = h("section", "breakdown-group");
    sec.setAttribute("data-breakdown", kind);
    sec.setAttribute("aria-label", title);

    var distCard = h("div", "card dist-card");
    add(distCard, add(h("div", "dist-head"),
      add(h("div", "dist-head-left"), h("h2", "dist-title", title), h("span", "dist-hint", "点击筛选成员与明细")),
      h("span", "dist-total", fmtTokens(totalTokens) + " tokens")));

    var bar = h("div", "seg-bar dist-bar");
    bar.setAttribute("role", "group");
    bar.setAttribute("aria-label", title);
    rows.forEach(function (row, idx) {
      var tok = Number(row.tokens || 0);
      if (tok <= 0) return;
      var color = breakdownColor(kind, row, idx);
      var rowKey = String(row.key || row.label || "");
      var label = String(row.label || row.key || "");
      var share = Number(row.share || 0);
      var costStr = fmtApproxCost(row.cost || 0);
      var tokStr = fmtTokens(tok);
      var isActive = filterMatches(filterCtx, filterKind, rowKey);
      var segCls = "seg" + (isActive ? " filter-active" : (groupHasActive ? " filter-dimmed" : ""));
      var seg = h("div", segCls);
      seg.setAttribute("role", "button");
      seg.tabIndex = 0;
      seg.setAttribute("aria-pressed", isActive ? "true" : "false");
      seg.setAttribute("data-filter-kind", filterKind);
      seg.setAttribute("data-filter-key", rowKey);
      seg.style.width = Math.min(100, share).toFixed(2) + "%";
      seg.style.background = color;
      seg.setAttribute("aria-label", label + " " + share.toFixed(1) + "% · " + tokStr + " · " + costStr);
      seg.setAttribute("data-tip-header", title);
      seg.setAttribute("data-tip-title", label);
      seg.setAttribute("data-tip-share", share.toFixed(1) + "%");
      seg.setAttribute("data-tip-tokens", tokStr);
      seg.setAttribute("data-tip-cost", costStr);
      seg.setAttribute("data-tip-color", color);
      bar.appendChild(seg);
    });
    distCard.appendChild(bar);

    var legend = h("div", "dist-legend");
    rows.forEach(function (row, idx) {
      var color = breakdownColor(kind, row, idx);
      var rowKey = String(row.key || row.label || "");
      var label = String(row.label || row.key || "");
      var share = Number(row.share || 0);
      var isActive = filterMatches(filterCtx, filterKind, rowKey);
      var itemCls = "dist-legend-item" + (groupHasActive && !isActive ? " filter-dimmed" : "");
      var btn = h("button", itemCls);
      btn.type = "button";
      btn.setAttribute("aria-pressed", isActive ? "true" : "false");
      btn.setAttribute("data-filter-kind", filterKind);
      btn.setAttribute("data-filter-key", rowKey);
      var d = h("span", "color-dot bd-dot");
      d.style.background = color;
      add(legend, add(btn,
        d,
        h("span", "dist-legend-name", label),
        h("span", "dist-legend-pct", share.toFixed(1) + "%")));
    });
    distCard.appendChild(legend);
    sec.appendChild(distCard);

    var tableCard = h("div", "card bd-card");
    var table = h("div", "bd-table");
    rows.forEach(function (row, idx) {
      var color = breakdownColor(kind, row, idx);
      var rowKey = String(row.key || row.label || "");
      var label = String(row.label || row.key || "");
      var tok = Number(row.tokens || 0);
      var share = Number(row.share || 0);
      var costStr = fmtApproxCost(row.cost || 0);
      var pillInfo = breakdownPills(kind, row);
      var isActive = filterMatches(filterCtx, filterKind, rowKey);

      var item = h("div", "bd-item");
      var bdCls = "bd-row" + (isActive ? " bd-row-active" : (groupHasActive ? " filter-dimmed" : ""));
      var bdRow = h("div", bdCls);
      bdRow.setAttribute("role", "button");
      bdRow.tabIndex = 0;
      bdRow.setAttribute("aria-pressed", isActive ? "true" : "false");
      bdRow.setAttribute("aria-expanded", isActive ? "true" : "false");
      bdRow.setAttribute("data-filter-kind", filterKind);
      bdRow.setAttribute("data-filter-key", rowKey);
      bdRow.style.setProperty("--filter-color", color);

      var chev = h("span", "bd-chevron", "▸");
      chev.setAttribute("aria-hidden", "true");
      var d = h("span", "color-dot bd-dot");
      d.style.background = color;
      var lblEl = h("span", "bd-label", label);
      lblEl.title = label;
      bdRow.appendChild(add(h("div", "bd-name"), chev, d, lblEl));

      var pillsEl = h("div", "bd-pills");
      pillInfo[0].forEach(function (p) {
        var pe = h("span", "bd-pill" + pillInfo[2], p);
        pe.title = p;
        pillsEl.appendChild(pe);
      });
      if (pillInfo[1] > 0) {
        pillsEl.appendChild(h("span", "bd-pill bd-pill-more", "+" + pillInfo[1]));
      }
      bdRow.appendChild(pillsEl);

      var barWrap = h("div", "bd-bar-wrap");
      barWrap.setAttribute("aria-hidden", "true");
      var track = h("div", "bd-bar-track");
      var fill = h("div", "bd-bar-fill");
      fill.style.width = Math.min(100, share).toFixed(1) + "%";
      fill.style.background = color;
      if (tok > 0) fill.style.minWidth = "3px";
      add(bdRow, add(barWrap, add(track, fill)),
        h("div", "bd-pct", share.toFixed(1) + "%"),
        h("div", "bd-tokens", fmtTokens(tok)),
        h("div", "bd-cost", costStr));
      item.appendChild(bdRow);
      if (isActive) {
        item.appendChild(renderDrilldownDrawer(filterCtx));
      }
      table.appendChild(item);
    });
    tableCard.appendChild(table);
    sec.appendChild(tableCard);
    return sec;
  }

  // ------------------------------------------------------------ trend
  function niceMax(v) {
    if (v <= 0) return 1000;
    var mag = Math.pow(10, Math.max(0, String(Math.floor(v)).length - 1));
    return Math.ceil(v / mag) * mag;
  }

  function topRoundedClipPath(x, topY, botY, bw, totalH) {
    var r = Math.min(3, bw / 2, totalH);
    return "M" + x.toFixed(1) + "," + botY.toFixed(1) +
      " L" + x.toFixed(1) + "," + (topY + r).toFixed(1) +
      " A" + r.toFixed(1) + "," + r.toFixed(1) + " 0 0 1 " + (x + r).toFixed(1) + "," + topY.toFixed(1) +
      " L" + (x + bw - r).toFixed(1) + "," + topY.toFixed(1) +
      " A" + r.toFixed(1) + "," + r.toFixed(1) + " 0 0 1 " + (x + bw).toFixed(1) + "," + (topY + r).toFixed(1) +
      " L" + (x + bw).toFixed(1) + "," + botY.toFixed(1) + " Z";
  }

  function trendSvg(chart, series, mode, rangeKey) {
    var buckets = chart.buckets;
    var n = Math.max(1, buckets.length);
    var phoneWidth = PHONE.matches ? phoneChartWidth() : 0;
    var width = phoneWidth ? Math.max(phoneWidth, 52 + n * 7) : Math.max(720, 70 + n * 24);
    var height = phoneWidth ? 200 : 220;
    var ml = phoneWidth ? 48 : 56, mr = 12, mt = 14, mb = 28;
    var pw = width - ml - mr, ph = height - mt - mb;
    var slot = pw / n, bw = Math.min(slot * 0.7, 48);
    var yMax = niceMax(Math.max.apply(null, chart.totals.concat([0])));
    var root = svg("svg", { "class": "chart-svg", viewBox: "0 0 " + width + " " + height, role: "group", "aria-label": "用量趋势图" });
    if (phoneWidth) {
      root.style.width = width + "px";
      if (width <= phoneWidth) root.classList.add("fits");
    } else {
      root.style.minWidth = Math.max(520, n * 18 + 70) + "px";
    }

    var defs = svg("defs", {});
    var barNodes = [];
    var labelNodes = [];
    var step = Math.max(1, Math.ceil(n / (phoneWidth ? Math.max(2, Math.floor(pw / 44)) : 12)));
    var botY = mt + ph;

    buckets.forEach(function (b, i) {
      var x = ml + i * slot + (slot - bw) / 2;
      var isFuture = rangeKey === "this_week" && DATA.today && b > DATA.today;
      var segments = [];
      var yCur = botY;
      var totalH = 0;
      series.forEach(function (s) {
        var v = s.values[i];
        if (v <= 0) return;
        var hgt = v / yMax * ph;
        yCur -= hgt;
        totalH += hgt;
        segments.push([yCur, hgt, s.color]);
      });

      if (segments.length && totalH > 0) {
        var clipId = "clip-" + mode + "-" + i;
        var cp = svg("clipPath", { id: clipId });
        cp.appendChild(svg("path", { d: topRoundedClipPath(x, botY - totalH, botY, bw, totalH) }));
        defs.appendChild(cp);
        var g = svg("g", { "clip-path": "url(#" + clipId + ")" });
        segments.forEach(function (seg) {
          g.appendChild(svg("rect", {
            x: x.toFixed(1), y: seg[0].toFixed(1),
            width: bw.toFixed(1), height: (seg[1] + 0.4).toFixed(1), fill: seg[2]
          }));
        });
        barNodes.push(g);
      } else if (isFuture) {
        barNodes.push(svg("line", {
          x1: (x + bw * 0.25).toFixed(1), y1: (botY - 1).toFixed(1),
          x2: (x + bw * 0.75).toFixed(1), y2: (botY - 1).toFixed(1),
          stroke: "var(--bar-grid)", "stroke-width": "1.5", "stroke-dasharray": "2,2"
        }));
      }

      // A phone drops the label before the last one instead of printing both on top of each other.
      if (phoneWidth ? (n - 1 - i) % step === 0 : (i % step === 0 || i === n - 1)) {
        var attrs = { x: (x + bw / 2).toFixed(1), y: height - 9, "text-anchor": "middle", fill: "var(--text-muted)", "font-size": "10" };
        if (isFuture) attrs["fill-opacity"] = "0.42";
        var t = svg("text", attrs);
        t.textContent = md(b);
        labelNodes.push(t);
      }
    });

    if (defs.childNodes.length) root.appendChild(defs);
    [0, 0.5, 1].forEach(function (f) {
      var y = mt + ph * (1 - f);
      root.appendChild(svg("line", { x1: ml, y1: y.toFixed(1), x2: width - mr, y2: y.toFixed(1), stroke: "var(--bar-grid)", "stroke-dasharray": "3,3" }));
      var t = svg("text", { x: ml - 8, y: (y + 4).toFixed(1), "text-anchor": "end", fill: "var(--text-muted)", "font-size": "11" });
      t.textContent = fmtTokens(Math.floor(yMax * f));
      root.appendChild(t);
    });
    barNodes.forEach(function (node) { root.appendChild(node); });
    labelNodes.forEach(function (node) { root.appendChild(node); });

    buckets.forEach(function (b, i) {
      root.appendChild(svg("rect", {
        "class": "hit", "data-i": i, "data-bar-width": bw.toFixed(1),
        tabindex: i === buckets.length - 1 ? "0" : "-1", role: "img",
        "aria-label": readoutLines(chart, series, i).join(" · "),
        x: (ml + i * slot).toFixed(1), y: mt, width: slot.toFixed(1), height: ph
      }));
    });
    return root;
  }

  function readoutLines(chart, series, i) {
    var lines = [chart.buckets[i] + " 合计 " + fmtTokens(chart.totals[i]) + " Token"];
    series.forEach(function (s) {
      if (s.values[i] > 0) lines.push(s.label + " " + fmtTokens(s.values[i]));
    });
    return lines;
  }

  function filterBadgePill(filterCtx, suffix) {
    var pill = h("span", "section-filter-pill");
    pill.appendChild(dot(filterCtx.color));
    pill.appendChild(document.createTextNode(filterCtx.label + (suffix ? " · " + suffix : "")));
    return pill;
  }

  function renderTrend(r, mode, filterCtx) {
    var sec = h("section", "card trend");
    sec.id = "trend";
    if (filterCtx) {
      var buckets = (r.chart && r.chart.buckets) || [];
      var totals = buckets.map(function () { return 0; });
      var personSeries = [];
      (r.members || []).forEach(function (mRow) {
        var meta = MEMBERS[mRow.id];
        if (!meta) return;
        var sl = memberSliceForFilter(mRow, filterCtx.kind, filterCtx.key, filterCtx.row);
        var vals = buckets.map(function (_, i) { return Number(sl.series[i] || 0); });
        var hasAny = vals.some(function (v) { return v > 0; });
        if (!hasAny) return;
        vals.forEach(function (v, i) { totals[i] += v; });
        personSeries.push({ key: String(meta.id), label: meta.name, color: meta.color, values: vals });
      });
      var filteredChart = { buckets: buckets, totals: totals, person: personSeries };
      activeTrendChart = filteredChart;
      activeTrendFilteredSeries = personSeries;

      var fHead = h("div", "section-head");
      var fTitleWrap = h("h2", "section-title", r.bucket === "day" ? "每日用量趋势" : "每月用量趋势");
      fTitleWrap.appendChild(filterBadgePill(filterCtx, "按人"));
      add(sec, add(fHead, fTitleWrap, h("span", "section-sub", "仅显示所选" + filterCtx.kindLabel + "的成员趋势")));
      if (!personSeries.length) {
        sec.appendChild(h("div", "empty-state", "该时段暂无此筛选条件下的分日用量"));
        return sec;
      }
      var fLegend = h("div", "chart-legend");
      personSeries.forEach(function (s) {
        add(fLegend, add(h("span", "legend-item"), dot(s.color), document.createTextNode(s.label)));
      });
      add(sec, add(h("div", "trend-filtered"), fLegend,
        add(h("div", "chart-scroll"), trendSvg(filteredChart, personSeries, "filtered", r.key))));
      return sec;
    }

    activeTrendChart = r.chart;
    activeTrendFilteredSeries = null;
    MODES.forEach(function (m) {
      var input = h("input", "mode-radio");
      input.type = "radio";
      input.name = "trend-mode";
      input.id = "tm-" + m[0];
      input.value = m[0];
      if (m[0] === mode) input.checked = true;
      sec.appendChild(input);
    });
    var head = h("div", "section-head");
    var title = h("h2", "section-title", r.bucket === "day" ? "每日用量趋势" : "每月用量趋势");
    var sw = h("div", "mode-switch");
    sw.setAttribute("role", "radiogroup");
    sw.setAttribute("aria-label", "趋势分组");
    MODES.forEach(function (m) {
      var lab = h("label", null, m[1]);
      lab.htmlFor = "tm-" + m[0];
      sw.appendChild(lab);
    });
    add(sec, add(head, title, sw));
    MODES.forEach(function (m) {
      var series = r.chart[m[0]];
      var panel = h("div", "trend-panel trend-" + m[0]);
      sec.appendChild(panel);
      if (!series.length) {
        panel.appendChild(h("div", "empty-state", "该时段暂无用量"));
        return;
      }
      var legend = h("div", "chart-legend");
      series.forEach(function (s) {
        add(legend, add(h("span", "legend-item"), dot(s.color), document.createTextNode(s.label)));
      });
      add(panel, legend, add(h("div", "chart-scroll"), trendSvg(r.chart, series, m[0], r.key)));
    });
    return sec;
  }

  // ------------------------------------------------------------ ranking
  function miniSvg(values, color, buckets) {
    var wrap = document.createDocumentFragment();
    var n = Math.max(1, values.length);
    var vmax = Math.max.apply(null, values.concat([0]));
    var denom = vmax || 1;
    var root = svg("svg", { "class": "mini-svg", viewBox: "0 0 " + (n * 10) + " 48", preserveAspectRatio: "none", role: "img", "aria-label": "每日用量" });
    values.forEach(function (v, i) {
      if (v <= 0) return;
      var hgt = Math.max(1.5, v / denom * 46);
      root.appendChild(svg("rect", { x: i * 10 + 1, y: (48 - hgt).toFixed(1), width: 8, height: hgt.toFixed(1), fill: color, rx: "1" }));
    });
    wrap.appendChild(root);
    if (buckets && buckets.length) {
      wrap.appendChild(add(h("div", "mini-axis"),
        h("span", null, md(buckets[0])),
        h("span", null, "峰值 " + fmtTokens(vmax)),
        h("span", null, md(buckets[buckets.length - 1]))));
    }
    return wrap;
  }

  function pctColor(pct) {
    if (pct === null || pct === undefined || isNaN(pct)) return "var(--text-muted)";
    if (pct >= 95) return "var(--red)";
    if (pct >= 80) return "var(--amber)";
    return "var(--green)";
  }

  function shortWindowLabel(label) {
    if (label === "5 小时额度") return "5h";
    if (label === "周额度") return "周";
    return String(label || "");
  }

  function rankRow(row, meta, r) {
    var ch = formatChange(row.change_pct, row.tokens, row.prev_tokens);
    var changeSort = row.change_pct !== null ? row.change_pct : (ch[0] === "新增" ? 1e12 : -1e12);
    var det = h("details", "rank-row");
    det.setAttribute("data-name", meta.name);
    det.setAttribute("data-tokens", row.tokens);
    det.setAttribute("data-cost", row.cost);
    det.setAttribute("data-change", changeSort);
    det.setAttribute("data-model", row.top_model || "");
    det.setAttribute("data-last", meta.received_ts);

    var sum = h("summary", "rank-line");
    var chev = h("span", "row-chevron", "▸");
    chev.setAttribute("aria-hidden", "true");
    var nameBox = h("div", "cell");
    nameBox.appendChild(h("div", "member-title", meta.name));
    if (meta.label) nameBox.appendChild(h("div", "member-label", meta.label));
    add(sum,
      add(h("div", "cell cell-name c-name"), chev, dot(meta.color), nameBox),
      h("div", "cell cell-num c-tokens", fmtTokens(row.tokens)),
      h("div", "cell cell-num c-cost", fmtApproxCost(row.cost)),
      shareCell(row.share, meta.color, "cell c-share"),
      h("div", "cell cell-num c-change" + (ch[1] ? " " + ch[1] : ""), ch[0]),
      h("div", "cell cell-small c-model", row.top_model || "—"),
      h("div", "cell cell-small c-last", meta.received),
      add(h("div", "cell c-status"), h("span", STATUS_CLASS[meta.status], STATUS_TEXT[meta.status])));
    det.appendChild(sum);

    var detail = h("div", "rank-detail");
    var metaLine = h("div", "detail-meta");
    metaLine.appendChild(h("span", null, "上次上报：" + meta.received));
    if (meta.scope) metaLine.appendChild(h("span", "member-scope", meta.scope));
    if (meta.legacy) metaLine.appendChild(h("span", "legacy-note", meta.legacy + " 台电脑使用旧版 Kanjo 未计入 — 请更新客户端以合并统计"));
    detail.appendChild(metaLine);

    var plans = Array.isArray(meta.plans) ? meta.plans : [];
    var quotas = Array.isArray(meta.quotas) ? meta.quotas : [];
    if (plans.length || quotas.length) {
      var strip = h("div", "detail-plans");
      if (plans.length) {
        var planGroup = h("div", "detail-strip-group");
        planGroup.appendChild(h("span", "detail-plans-label", "订阅方案"));
        var planPills = h("div", "detail-plan-pills");
        plans.forEach(function (p) {
          var pd = h("span", "color-dot plan-dot");
          pd.style.background = p.color;
          add(planPills, add(h("span", "plan-pill"), pd, h("span", "plan-agent", p.label), h("span", "plan-name", p.plan)));
        });
        planGroup.appendChild(planPills);
        strip.appendChild(planGroup);
      }
      if (quotas.length) {
        var quotaGroup = h("div", "detail-strip-group");
        quotaGroup.appendChild(h("span", "detail-plans-label", "实时配额"));
        var quotaPills = h("div", "detail-plan-pills");
        quotas.forEach(function (q) {
          var tipParts = [q.agent_label || q.agent || ""];
          if (q.plan_label) tipParts.push(q.plan_label);
          if (q.device_name) tipParts.push(q.device_name);
          var pill = h("span", "quota-pill");
          pill.title = tipParts.join(" · ");
          var qd = h("span", "color-dot plan-dot");
          qd.style.background = q.agent_color || "var(--accent)";
          add(pill, qd, h("span", "quota-pill-agent", q.agent_label || q.agent || ""));
          (q.windows || []).forEach(function (w) {
            var used = Math.max(0, Math.min(100, Number(w.used_percent || 0)));
            var rem = 100 - used;
            var winEl = h("span", "quota-pill-win");
            winEl.appendChild(document.createTextNode(shortWindowLabel(w.label) + " "));
            var strong = h("strong", null, "余 " + rem.toFixed(0) + "%");
            strong.style.color = pctColor(used);
            winEl.appendChild(strong);
            pill.appendChild(winEl);
          });
          quotaPills.appendChild(pill);
        });
        quotaGroup.appendChild(quotaPills);
        strip.appendChild(quotaGroup);
      }
      detail.appendChild(strip);
    }

    var grid = h("div", "detail-grid");
    var models = add(h("div", "detail-block"), h("h4", null, "模型明细"));
    if (row.models.length) {
      var tableCard = h("div", "detail-table-card");
      var table = h("table", "mini-table detail-table");
      var thead = h("thead");
      var barTh = h("th", "detail-bar-col");
      barTh.setAttribute("aria-label", "占比");
      add(thead, add(h("tr"), h("th", null, "模型"), barTh, h("th", "text-right", "Token"), h("th", "text-right", "API 估算")));
      var tbody = h("tbody");
      row.models.forEach(function (mr, mIdx) {
        var tr = h("tr", mr.other ? "other-row" : null);
        var mColor = modelProviderColor(mr, mIdx);
        var mShare = Number(mr.share || 0);
        var nameTd = h("td");
        nameTd.title = mr.model;
        var mDot = h("span", "color-dot detail-model-dot");
        mDot.style.background = mColor;
        nameTd.appendChild(add(h("div", "detail-model-cell"), mDot, h("span", "detail-model-name", mr.model)));

        var barTd = h("td", "detail-bar-col");
        barTd.setAttribute("aria-hidden", "true");
        var miniTrack = h("div", "detail-mini-track");
        var miniFill = h("div", "detail-mini-fill");
        miniFill.style.width = Math.min(100, mShare).toFixed(1) + "%";
        miniFill.style.background = mColor;
        if (mr.tokens !== null && mr.tokens > 0) miniFill.style.minWidth = "2px";
        barTd.appendChild(add(miniTrack, miniFill));

        add(tbody, add(tr, nameTd, barTd,
          h("td", "text-right detail-tok", mr.tokens === null ? "—" : fmtTokens(mr.tokens)),
          h("td", "text-right detail-cost", mr.cost === null ? "—" : fmtApproxCost(mr.cost))));
      });
      add(models, add(tableCard, add(table, thead, tbody)));
    } else {
      models.appendChild(h("div", "muted", "该时段暂无模型用量明细"));
    }
    grid.appendChild(models);

    var devBlock = h("div", "detail-block");
    var devices = meta.devices || [];
    if (devices.length) {
      devBlock.appendChild(h("h4", null, devices.length + " 台电脑"));
      var list = h("div", "device-list");
      devices.forEach(function (dev, i) {
        var dr = (row.devices && row.devices[i]) || { tokens: 0, cost: 0 };
        var item = h("div", "device-item");
        add(item,
          add(h("div", "device-item-top"), h("span", "device-name", dev.name),
            h("span", "device-totals", fmtTokens(dr.tokens) + " (" + fmtCost(dr.cost) + ")")),
          add(h("div", "device-pills"), h("span", "device-pill", dev.os), h("span", "device-pill", dev.version), h("span", "device-pill", dev.tz)),
          add(h("div", "device-item-meta"),
            h("span", null, "上次上报：" + dev.received),
            h("span", null, "累计 " + fmtTokens(dev.all_tokens) + " (" + fmtCost(dev.all_cost) + ")")));
        list.appendChild(item);
      });
      devBlock.appendChild(list);
    } else {
      add(devBlock, h("h4", null, "电脑"), h("div", "muted", "从未上报"));
    }
    grid.appendChild(devBlock);
    if (r.chart.buckets.length) {
      grid.appendChild(add(h("div", "detail-block detail-wide"),
        h("h4", null, (r.bucket === "day" ? "每日" : "每月") + "用量"),
        add(h("div", "mini-chart-panel"), miniSvg(row.series || [], meta.color, r.chart.buckets))));
    }
    detail.appendChild(grid);
    det.appendChild(detail);
    return det;
  }

  var RANK_COLUMNS = [
    ["name", "成员", "c-name"], ["tokens", "Token", "c-tokens cell-num"], ["cost", "API 估算", "c-cost cell-num"],
    ["tokens", "占比", "c-share"], ["change", "变化", "c-change cell-num"], ["model", "常用模型", "c-model"],
    ["last", "最后上报", "c-last"], [null, "状态", "c-status"]
  ];

  function renderRanking(r, filterCtx) {
    var sec = h("section", "card ranking");
    sec.id = "ranking";
    var titleEl = h("h2", "section-title", "成员排行");
    if (filterCtx) titleEl.appendChild(filterBadgePill(filterCtx));
    add(sec, add(h("div", "section-head"), titleEl,
      h("span", "section-sub", "点一行展开模型、电脑和每日用量")));
    if (!r.members.length) {
      sec.appendChild(onboardingCard ? onboardingCard.cloneNode(true) : h("div", "empty-state", "尚未添加任何成员"));
      return sec;
    }

    var mobileSort = h("div", "rank-mobile-sort");
    var sortLab = h("label", null, "排序");
    sortLab.htmlFor = "mobile-sort-select";
    var sortSel = h("select", "mobile-sort-select");
    sortSel.id = "mobile-sort-select";
    sortSel.setAttribute("aria-label", "排序方式");
    MOBILE_SORT_OPTIONS.forEach(function (opt) {
      var o = h("option", null, opt[1]);
      o.value = opt[0];
      sortSel.appendChild(o);
    });
    add(mobileSort, sortLab, sortSel);
    sec.appendChild(mobileSort);

    var table = h("div", "rank-table");
    var head = h("div", "rank-head");
    RANK_COLUMNS.forEach(function (col) {
      var cell = h("div", col[2]);
      if (col[0] === null) {
        cell.textContent = col[1];
      } else {
        var btn = h("button", "sort-btn", col[1]);
        btn.type = "button";
        btn.setAttribute("data-sort", col[0]);
        if (col[0] === "tokens" && col[1] === "Token") btn.setAttribute("aria-sort", "descending");
        cell.appendChild(btn);
      }
      head.appendChild(cell);
    });
    var body = h("div", "rank-body");
    var rows = r.members;
    if (filterCtx) {
      var bucketsLen = (r.chart && r.chart.buckets) ? r.chart.buckets.length : 0;
      var filteredRows = r.members.map(function (orig) {
        var sl = memberSliceForFilter(orig, filterCtx.kind, filterCtx.key, filterCtx.row);
        var topModel = null;
        for (var mi = 0; mi < sl.models.length; mi++) {
          if (!sl.models[mi].other && sl.models[mi].model) { topModel = sl.models[mi].model; break; }
        }
        if (!topModel && sl.modelNames.length) topModel = sl.modelNames[0];
        var series = sl.series.length ? sl.series : (bucketsLen ? new Array(bucketsLen).fill(0) : []);
        return {
          id: orig.id,
          tokens: sl.tokens,
          cost: sl.cost,
          share: filterCtx.tokens > 0 ? (sl.tokens / filterCtx.tokens * 100) : 0,
          prev_tokens: null,
          change_pct: null,
          top_model: topModel,
          models: sl.models,
          devices: orig.devices || [],
          series: series
        };
      });
      var sumTok = filteredRows.reduce(function (a, item) { return a + item.tokens; }, 0);
      if (sumTok > 0 && filterCtx.tokens <= 0) {
        filteredRows.forEach(function (item) { item.share = item.tokens / sumTok * 100; });
      }
      filteredRows.sort(function (a, b) { return (b.tokens - a.tokens) || (b.cost - a.cost) || (a.id - b.id); });
      rows = filteredRows;
    }

    var zero = [];
    rows.forEach(function (row) {
      var meta = MEMBERS[row.id];
      if (!meta) return;
      if (row.tokens <= 0 && row.cost <= 0) zero.push([row, meta]);
      else body.appendChild(rankRow(row, meta, r));
    });
    add(table, head, body);
    if (filterCtx && !body.children.length) {
      table.appendChild(h("div", "empty-state", "该时段无成员使用所选" + filterCtx.kindLabel));
    }
    if (zero.length) {
      var z = h("details", "rank-zero");
      var zeroText = filterCtx
        ? ("另有 " + zero.length + " 人无该项用量")
        : ("另有 " + zero.length + " 人无用量");
      z.appendChild(h("summary", null, zeroText));
      zero.forEach(function (p) { z.appendChild(rankRow(p[0], p[1], r)); });
      table.appendChild(z);
    }
    sec.appendChild(table);
    return sec;
  }

  // ------------------------------------------------------------ analysis
  function barList(rows) {
    var list = h("div", "model-rank-table");
    add(list, add(h("div", "mr-head"),
      h("div", null, "模型"),
      h("div", null, "服务商"),
      h("div", null, "占比"),
      h("div", "mr-h-right", "%"),
      h("div", "mr-h-right", "Token"),
      h("div", "mr-h-right", "API 估算"),
      h("div", "mr-h-right", "人数")));
    rows.forEach(function (row, i) {
      var other = Boolean(row.other);
      var color = modelProviderColor(row, i);
      var name = String(row.model !== undefined ? row.model : (row.label || ""));
      var provLabel = other ? "" : providerDisplayName(row.provider, name);
      var tok = Number(row.tokens || 0);
      var share = Number(row.share || 0);

      var el = h("div", "mr-row" + (other ? " other-row" : ""));
      var d = h("span", "color-dot bd-dot");
      d.style.background = color;
      var nm = h("span", "mr-model-name", name);
      nm.title = name;
      el.appendChild(add(h("div", "mr-name"), d, nm));

      var provBox = h("div", "mr-provider");
      if (provLabel) provBox.appendChild(h("span", "bd-pill model-provider-pill", provLabel));
      el.appendChild(provBox);

      var barWrap = h("div", "bd-bar-wrap");
      barWrap.setAttribute("aria-hidden", "true");
      var track = h("div", "bd-bar-track");
      var fill = h("div", "bd-bar-fill");
      fill.style.width = Math.min(100, share).toFixed(1) + "%";
      fill.style.background = color;
      if (tok > 0) fill.style.minWidth = "3px";
      add(el, add(barWrap, add(track, fill)),
        h("div", "bd-pct", row.tokens === null ? "—" : share.toFixed(1) + "%"),
        h("div", "bd-tokens", row.tokens === null ? "—" : fmtTokens(tok)),
        h("div", "bd-cost", row.cost === null ? "—" : fmtApproxCost(row.cost || 0)));

      var usersBox = h("div", "mr-users");
      if (row.users !== null && row.users !== undefined) {
        usersBox.appendChild(h("span", "model-users-pill", row.users + " 人"));
      }
      el.appendChild(usersBox);
      list.appendChild(el);
    });
    return list;
  }

  function insightValueClass(ins) {
    if (ins.key !== "projection") return "";
    var pct = parseFloat(String(ins.value || "").replace("%", ""));
    if (isNaN(pct)) return "";
    if (pct >= 100) return " up";
    if (pct >= 85) return " warn";
    return "";
  }

  function filteredModelsForAnalysis(r, filterCtx) {
    var all = r.models || [];
    if (!filterCtx) return all;
    var filtered = [];
    if (filterCtx.kind === "provider") {
      var low = String(filterCtx.key || "").toLowerCase();
      filtered = all.filter(function (m) {
        if (m.other) return false;
        var prov = String(m.provider || inferProviderKey(m.model) || "").toLowerCase();
        return prov === low;
      });
    } else if (filterCtx.kind === "agent") {
      if (filterCtx.row && Array.isArray(filterCtx.row.model_usage)) {
        return agentModelRows(filterCtx.row, all, Number(filterCtx.row.tokens || 0));
      }
      var agentModels = (filterCtx.row && Array.isArray(filterCtx.row.models)) ? filterCtx.row.models : [];
      if (!agentModels.length) return [];
      var set = {};
      agentModels.forEach(function (mn) { set[String(mn).toLowerCase()] = true; });
      filtered = all.filter(function (m) {
        return !m.other && set[String(m.model || "").toLowerCase()];
      });
    }
    var sumTok = filtered.reduce(function (acc, m) { return acc + Number(m.tokens || 0); }, 0);
    return filtered.map(function (m) {
      return {
        model: m.model,
        provider: m.provider,
        provider_color: m.provider_color,
        tokens: m.tokens,
        cost: m.cost,
        share: sumTok > 0 ? (Number(m.tokens || 0) / sumTok * 100) : 0,
        users: m.users
      };
    });
  }

  function renderAnalysis(r, filterCtx) {
    var sec = h("section", "card analysis");
    sec.id = "analysis";
    add(sec, add(h("div", "section-head"), h("h2", "section-title", "分析")));
    var insights = (r.insights || []).filter(function (ins) {
      return AGY_ENABLED || ins.key !== "projection";
    });
    if (insights.length) {
      var cls = (insights.length >= 6 && insights.length % 3 === 0) ? "insight-grid insight-grid-3" : "insight-grid";
      var grid = h("div", cls);
      insights.forEach(function (ins) {
        var value = ins.key === "peak" ? md(ins.value) : ins.value;
        var detail = ins.key === "peak" ? fmtTokens(ins.tokens) : (ins.detail || "");
        var v = h("div", "insight-value" + insightValueClass(ins), value);
        v.title = value;
        add(grid, add(h("div", "insight"), h("div", "insight-label", ins.label), v, h("div", "insight-detail", detail)));
      });
      sec.appendChild(grid);
    }
    var subTitle = h("h3", "sub-title", "模型排行");
    if (filterCtx) subTitle.appendChild(filterBadgePill(filterCtx));
    sec.appendChild(subTitle);
    var models = filteredModelsForAnalysis(r, filterCtx);
    sec.appendChild(models.length ? barList(models) : h("div", "empty-state", filterCtx ? "该筛选条件下暂无模型用量明细" : "该时段暂无模型用量明细"));
    return sec;
  }

  // ------------------------------------------------------------ wiring
  function currentMode() {
    var checked = document.querySelector('input[name="trend-mode"]:checked');
    return checked ? checked.value : "person";
  }

  // Long charts scroll inside their box; start at the most recent end.
  function scrollChartsToEnd() {
    document.querySelectorAll("#view-main .chart-scroll").forEach(function (box) {
      box.scrollLeft = box.scrollWidth;
    });
  }

  function buildUrl(rangeKey, filter) {
    var params = new URLSearchParams();
    params.set("range", rangeKey);
    if (filter && filter.kind && filter.key) {
      params.set("filter", filter.kind + ":" + filter.key);
    }
    return "?" + params.toString();
  }

  function syncUrl(push) {
    var url = buildUrl(state.range, state.filter);
    var historyState = { range: state.range, filter: state.filter };
    if (push) history.pushState(historyState, "", url);
    else history.replaceState(historyState, "", url);
  }

  function render(key) {
    hideTooltip();
    var r = DATA.ranges[key] || null;
    var mode = currentMode();
    var ov = document.getElementById("view-overview");
    var main = document.getElementById("view-main");
    var filterCtx = resolveFilterContext(r, state.filter);
    ov.replaceChildren(renderOverview(r, key));
    if (r) {
      var nodes = [
        renderBreakdown(r, "agents", filterCtx),
        renderBreakdown(r, "providers", filterCtx)
      ];
      if (filterCtx) nodes.push(renderFilterBar(filterCtx));
      nodes.push(
        renderTrend(r, mode, filterCtx),
        renderRanking(r, filterCtx),
        renderAnalysis(r, filterCtx)
      );
      main.replaceChildren.apply(main, nodes);
    } else {
      activeTrendChart = null;
      activeTrendFilteredSeries = null;
      main.replaceChildren();
    }
    arrange();
    scrollChartsToEnd();
    state.range = key;
    state.sortKey = "tokens";
    state.sortDir = "descending";
    document.querySelectorAll(".range-tab").forEach(function (a) {
      if (a.getAttribute("data-range") === key) {
        a.setAttribute("aria-current", "page");
        if (a.scrollIntoView) a.scrollIntoView({ inline: "nearest", block: "nearest" });
      } else {
        a.removeAttribute("aria-current");
      }
    });
  }

  function toggleFilter(kind, key) {
    if (!kind || !key) return;
    if (filterMatches(state.filter, kind, key)) {
      state.filter = null;
    } else {
      state.filter = { kind: kind, key: key };
    }
    keepInPlace(function () {
      return Array.prototype.filter.call(document.querySelectorAll(".bd-row"), function (el) {
        return el.getAttribute("data-filter-kind") === kind && el.getAttribute("data-filter-key") === key;
      })[0];
    }, function () { render(state.range); });
    syncUrl(false);
  }

  function clearFilter() {
    if (!state.filter) return;
    state.filter = null;
    var section = currentTab();
    keepInPlace(function () { return document.getElementById(section); }, function () { render(state.range); });
    syncUrl(false);
  }

  function sortRows(key, explicitDir) {
    var body = document.querySelector("#view-main .rank-body");
    if (!body) return;
    if (explicitDir) {
      state.sortKey = key;
      state.sortDir = explicitDir;
    } else if (state.sortKey === key) {
      state.sortDir = state.sortDir === "descending" ? "ascending" : "descending";
    } else {
      state.sortKey = key;
      state.sortDir = (key === "name" || key === "model") ? "ascending" : "descending";
    }
    var dir = state.sortDir === "ascending" ? 1 : -1;
    var attr = "data-" + key;
    var rows = Array.prototype.slice.call(body.children).filter(function (el) {
      return el.classList && el.classList.contains("rank-row");
    });
    if (!rows.length) return;
    rows.sort(function (a, b) {
      var va = a.getAttribute(attr), vb = b.getAttribute(attr);
      var c;
      if (key === "name" || key === "model") {
        if (!va && vb) return 1;
        if (va && !vb) return -1;
        c = va.localeCompare(vb, "zh-CN");
      } else {
        c = Number(va) - Number(vb);
      }
      if (c === 0) c = Number(b.getAttribute("data-tokens")) - Number(a.getAttribute("data-tokens"));
      else c = c * dir;
      return c;
    });
    rows.forEach(function (row) { body.appendChild(row); });
    document.querySelectorAll("#view-main .sort-btn").forEach(function (btn) {
      var isLabel = btn.getAttribute("data-sort") === key && (key !== "tokens" || btn.textContent === "Token");
      if (isLabel) btn.setAttribute("aria-sort", state.sortDir);
      else btn.removeAttribute("aria-sort");
    });
    var sel = document.getElementById("mobile-sort-select");
    if (sel) {
      var pair = key + ":" + state.sortDir;
      for (var i = 0; i < sel.options.length; i++) {
        if (sel.options[i].value === pair) {
          sel.selectedIndex = i;
          break;
        }
      }
    }
  }

  // ------------------------------------------------------------ unified tooltip
  function tipTarget(node) {
    if (!node || !node.closest) return null;
    return node.closest(".hit, .seg[data-tip-title], .heat-cell[data-tip-date]");
  }

  function hideTooltip() {
    if (activeTarget) activeTarget.classList.remove("on");
    activeTarget = null;
    tooltipPinned = false;
    tooltip.hidden = true;
  }

  function positionHitTooltip(hit, pointerY) {
    var slot = hit.getBoundingClientRect();
    var plot = hit.closest(".chart-scroll").getBoundingClientRect();
    var viewportWidth = document.documentElement.clientWidth;
    var viewportHeight = document.documentElement.clientHeight;
    var visibleLeft = Math.max(0, slot.left, plot.left);
    var visibleRight = Math.min(viewportWidth, slot.right, plot.right);
    if (visibleLeft >= visibleRight || slot.bottom <= 0 || slot.top >= viewportHeight) {
      hideTooltip();
      return;
    }
    var center = Math.min(visibleRight, Math.max(visibleLeft, slot.left + slot.width / 2));
    var halfBar = slot.width * Number(hit.getAttribute("data-bar-width")) /
      Number(hit.getAttribute("width")) / 2;
    var anchorY = pointerY === undefined ? slot.top + slot.height / 2 : pointerY;
    var gap = 10, edge = 8;
    var width = tooltip.offsetWidth, height = tooltip.offsetHeight;
    var left = Math.min(visibleRight, center + halfBar) + gap;
    var top = anchorY - height / 2;
    if (left + width > viewportWidth - edge) {
      left = Math.max(visibleLeft, center - halfBar) - width - gap;
      if (left < edge) {
        left = center - width / 2;
        top = anchorY - height - gap;
        if (top < edge) top = anchorY + gap;
      }
    }
    // On a phone the finger covers the bars, so the readout sits above the chart when it fits.
    if (PHONE.matches && plot.top - height - gap > edge) {
      left = center - width / 2;
      top = plot.top - height - gap;
    }
    tooltip.style.left = Math.max(edge, Math.min(viewportWidth - width - edge, left)) + "px";
    tooltip.style.top = Math.max(edge, Math.min(viewportHeight - height - edge, top)) + "px";
  }

  function positionBoxTooltip(el) {
    var rect = el.getBoundingClientRect();
    var viewportWidth = document.documentElement.clientWidth;
    var viewportHeight = document.documentElement.clientHeight;
    if (rect.bottom <= 0 || rect.top >= viewportHeight || rect.right <= 0 || rect.left >= viewportWidth) {
      hideTooltip();
      return;
    }
    var gap = 8, edge = 8;
    var width = tooltip.offsetWidth, height = tooltip.offsetHeight;
    var left = rect.left + rect.width / 2 - width / 2;
    var top = rect.top - height - gap;
    if (top < edge) top = rect.bottom + gap;
    tooltip.style.left = Math.max(edge, Math.min(viewportWidth - width - edge, left)) + "px";
    tooltip.style.top = Math.max(edge, Math.min(viewportHeight - height - edge, top)) + "px";
  }

  function positionTooltip(pointerY) {
    if (!activeTarget) return;
    if (activeTarget.classList.contains("hit")) positionHitTooltip(activeTarget, pointerY);
    else positionBoxTooltip(activeTarget);
  }

  function showTooltip(target, pointerY) {
    if (target !== activeTarget) {
      hideTooltip();
      if (target.classList.contains("hit")) {
        var chart = activeTrendChart || (DATA.ranges[state.range] && DATA.ranges[state.range].chart);
        if (!chart) return;
        var i = Number(target.getAttribute("data-i"));
        var date = h("div", "tooltip-date", chart.buckets[i]);
        var total = add(h("div", "tooltip-row tooltip-total"),
          h("span", null, "合计 Token"), h("strong", null, fmtTokens(chart.totals[i])));
        tooltip.replaceChildren(date, total);
        var seriesList = activeTrendFilteredSeries || chart[currentMode()] || [];
        seriesList.forEach(function (series) {
          var tokens = series.values[i];
          if (tokens <= 0) return;
          var label = add(h("span", "tooltip-label"), dot(series.color), h("span", null, series.label));
          add(tooltip, add(h("div", "tooltip-row"), label, h("strong", null, fmtTokens(tokens))));
        });
      } else if (target.classList.contains("seg")) {
        var title = target.getAttribute("data-tip-title") || "";
        var color = target.getAttribute("data-tip-color") || "var(--accent)";
        var segLabel = add(h("span", "tooltip-label"), dot(color), h("span", null, title));
        if (target.hasAttribute("data-tip-share")) {
          var header = target.getAttribute("data-tip-header") || "";
          var share = target.getAttribute("data-tip-share") || "";
          var tokTip = target.getAttribute("data-tip-tokens") || "";
          var costTip = target.getAttribute("data-tip-cost") || "";
          tooltip.replaceChildren(
            h("div", "tooltip-date", header),
            add(h("div", "tooltip-row tooltip-total"), segLabel, h("strong", null, share)),
            add(h("div", "tooltip-row"), h("span", null, "Token"), h("strong", null, tokTip)),
            add(h("div", "tooltip-row"), h("span", null, "API 估算"), h("strong", null, costTip))
          );
        } else {
          var val = target.getAttribute("data-tip-value") || "";
          tooltip.replaceChildren(
            h("div", "tooltip-date", "本额度周成员占比"),
            add(h("div", "tooltip-row"), segLabel, h("strong", null, val))
          );
        }
      } else if (target.classList.contains("heat-cell")) {
        var hd = target.getAttribute("data-tip-date") || "";
        var ht = target.getAttribute("data-tip-tokens") || "0";
        var hc = target.getAttribute("data-tip-cost") || "$0.00";
        tooltip.replaceChildren(
          h("div", "tooltip-date", hd),
          add(h("div", "tooltip-row"), h("span", null, "Token"), h("strong", null, ht)),
          add(h("div", "tooltip-row"), h("span", null, "API 估算"), h("strong", null, hc))
        );
      }
      activeTarget = target;
      activeTarget.classList.add("on");
      tooltip.style.left = "0px";
      tooltip.style.top = "0px";
      tooltip.hidden = false;
    }
    positionTooltip(pointerY);
  }

  document.addEventListener("click", function (ev) {
    var tab = ev.target.closest(".range-tab");
    if (tab && !ev.metaKey && !ev.ctrlKey && !ev.shiftKey && ev.button === 0) {
      var key = tab.getAttribute("data-range");
      if (LABELS[key] !== undefined) {
        ev.preventDefault();
        if (key !== state.range) {
          var section = currentTab();
          keepInPlace(function () { return document.getElementById(section); }, function () { render(key); });
          syncUrl(true);
        }
      }
      return;
    }
    var pageTab = ev.target.closest(".tab-bar [data-tab]");
    if (pageTab) {
      ev.preventDefault();
      hideTooltip();
      jumpTo(pageTab.getAttribute("data-tab"));
      return;
    }
    var clearBtn = ev.target.closest('[data-action="clear-filter"]');
    if (clearBtn) {
      clearFilter();
      return;
    }
    var filterEl = ev.target.closest("[data-filter-kind][data-filter-key]");
    if (filterEl) {
      toggleFilter(filterEl.getAttribute("data-filter-kind"), filterEl.getAttribute("data-filter-key"));
      return;
    }
    var btn = ev.target.closest(".sort-btn");
    if (btn) {
      sortRows(btn.getAttribute("data-sort"));
      return;
    }
    var target = tipTarget(ev.target);
    if (!target || (target === activeTarget && tooltipPinned)) hideTooltip();
    else {
      showTooltip(target, ev.clientY);
      tooltipPinned = activeTarget !== null;
    }
  });
  document.addEventListener("pointerover", function (ev) {
    var target = tipTarget(ev.target);
    if (target && !tooltipPinned && ev.pointerType !== "touch") showTooltip(target, ev.clientY);
  });
  document.addEventListener("pointerout", function (ev) {
    if (activeTarget && ev.target === activeTarget && !tooltipPinned && document.activeElement !== activeTarget) hideTooltip();
  });
  document.addEventListener("focusin", function (ev) {
    var target = tipTarget(ev.target);
    if (target && target.matches(":focus-visible")) showTooltip(target);
  });
  document.addEventListener("focusout", function (ev) {
    if (ev.target === activeTarget && !tooltipPinned) hideTooltip();
  });
  document.addEventListener("keydown", function (ev) {
    if (ev.key === "Escape") {
      hideTooltip();
      if (state.filter) clearFilter();
      return;
    }
    if ((ev.key === "Enter" || ev.key === " ") && ev.target && ev.target.matches && ev.target.matches("[data-filter-kind][data-filter-key]") && ev.target.tagName !== "BUTTON") {
      ev.preventDefault();
      toggleFilter(ev.target.getAttribute("data-filter-kind"), ev.target.getAttribute("data-filter-key"));
      return;
    }
    var hit = ev.target;
    if (!hit.matches || !hit.matches(".hit") || (ev.key !== "ArrowLeft" && ev.key !== "ArrowRight")) return;
    ev.preventDefault();
    var next = ev.key === "ArrowLeft" ? hit.previousElementSibling : hit.nextElementSibling;
    if (next && next.matches(".hit")) {
      hit.setAttribute("tabindex", "-1");
      next.setAttribute("tabindex", "0");
      next.focus();
    }
  });
  document.addEventListener("scroll", function () {
    if (!activeTarget) return;
    if (tooltipPinned || document.activeElement === activeTarget) positionTooltip();
    else hideTooltip();
  }, { capture: true, passive: true });
  window.addEventListener("resize", function () {
    if (activeTarget) positionTooltip();
  });
  window.addEventListener("popstate", function () {
    var params = new URLSearchParams(window.location.search);
    var key = params.get("range");
    if (LABELS[key] === undefined) key = DATA.range;
    var nextFilter = parseFilterParam(params.get("filter"));
    var sameFilter = (!state.filter && !nextFilter) ||
      (state.filter && nextFilter && state.filter.kind === nextFilter.kind && state.filter.key === nextFilter.key);
    state.filter = nextFilter;
    if (key !== state.range || !sameFilter) render(key);
  });
  var initParams = new URLSearchParams(window.location.search);
  var initFilter = parseFilterParam(initParams.get("filter"));
  if (initFilter) {
    state.filter = initFilter;
    render(state.range);
  }
  history.replaceState({ range: state.range, filter: state.filter }, "", window.location.href);

  // Redraw only the chart: the rows above may be open, and rebuilding them would close them.
  function redrawTrend() {
    var old = document.getElementById("trend");
    var r = DATA.ranges[state.range];
    if (!old || !r) return;
    hideTooltip();
    old.replaceWith(renderTrend(r, currentMode(), resolveFilterContext(r, state.filter)));
    scrollChartsToEnd();
  }
  var drawnWidth = 0;
  function fitPhone() {
    var width = PHONE.matches ? phoneChartWidth() : 0;
    if (width === drawnWidth) return;
    var crossed = !width || !drawnWidth;
    drawnWidth = width;
    redrawTrend();
    if (crossed) arrange();
  }
  fitPhone();
  window.addEventListener("resize", fitPhone);
  // A range opened by its address may start past the edge of the chip row.
  var chip = document.querySelector('.range-tab[aria-current="page"]');
  if (PHONE.matches && chip) chip.parentNode.scrollLeft = chip.offsetLeft - (chip.parentNode.clientWidth - chip.offsetWidth) / 2;
  var spyQueued = false;
  window.addEventListener("scroll", function () {
    if (spyQueued) return;
    spyQueued = true;
    requestAnimationFrame(function () { spyQueued = false; spyTabs(); });
  }, { passive: true });

  // Slide a finger along the chart to read day by day; the bars are too thin to tap one exactly.
  document.addEventListener("pointermove", function (ev) {
    if (ev.pointerType !== "touch" || !ev.target.closest || !ev.target.closest(".chart-svg.fits")) return;
    var box = ev.target.closest(".chart-svg").getBoundingClientRect();
    var hit = document.elementFromPoint(ev.clientX, box.top + box.height / 2);
    if (hit && hit.matches(".hit")) {
      showTooltip(hit, ev.clientY);
      tooltipPinned = activeTarget !== null;
    }
  });
  scrollChartsToEnd();
  document.addEventListener("change", function (ev) {
    if (!ev.target) return;
    if (ev.target.name === "trend-mode") {
      hideTooltip();
      scrollChartsToEnd();
    } else if (ev.target.id === "mobile-sort-select") {
      var parts = String(ev.target.value || "").split(":");
      if (parts.length === 2) sortRows(parts[0], parts[1]);
    }
  });
})();
