// Settings page interactions: one-click copy (with HTTP LAN fallback),
// token selection, and rotate/revoke confirmation dialogs.
// Uses textContent and DOM APIs only; never parses HTML strings.
(function () {
  "use strict";

  function fallbackCopyText(text) {
    var area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.top = "-9999px";
    area.style.left = "-9999px";
    document.body.appendChild(area);
    area.focus();
    area.select();
    var ok = false;
    try {
      ok = document.execCommand("copy");
    } catch (e) {
      ok = false;
    }
    document.body.removeChild(area);
    return ok;
  }

  function copyText(text) {
    if (navigator.clipboard && typeof navigator.clipboard.writeText === "function" && window.isSecureContext) {
      return navigator.clipboard.writeText(text).then(
        function () {
          return true;
        },
        function () {
          return fallbackCopyText(text);
        }
      );
    }
    return Promise.resolve(fallbackCopyText(text));
  }

  function markCopied(btn, succeeded) {
    if (!btn.dataset.originalLabel) {
      btn.dataset.originalLabel = btn.textContent || "复制";
    }
    if (btn._copyTimer) {
      window.clearTimeout(btn._copyTimer);
    }
    btn.textContent = succeeded ? "已复制 ✓" : "复制失败";
    if (succeeded) {
      btn.classList.add("is-copied");
    }
    btn._copyTimer = window.setTimeout(function () {
      btn.textContent = btn.dataset.originalLabel;
      btn.classList.remove("is-copied");
      btn._copyTimer = null;
    }, 1800);
  }

  function init() {
    document.addEventListener("click", function (ev) {
      var target = ev.target;
      if (!target || typeof target.closest !== "function") return;

      var copyBtn = target.closest("[data-copy-text]");
      if (copyBtn) {
        var text = copyBtn.getAttribute("data-copy-text") || "";
        if (!text) return;
        copyText(text).then(function (ok) {
          markCopied(copyBtn, ok);
        });
        return;
      }

      var tokenInput = target.closest(".token-output");
      if (tokenInput && typeof tokenInput.select === "function") {
        tokenInput.select();
      }
    });

    document.addEventListener("submit", function (ev) {
      var form = ev.target;
      if (!form || form.tagName !== "FORM") return;
      var msg = "";
      if (ev.submitter && ev.submitter.getAttribute) {
        msg = ev.submitter.getAttribute("data-confirm") || "";
      }
      if (!msg && form.getAttribute) {
        msg = form.getAttribute("data-confirm") || "";
      }
      if (!msg && form.querySelector) {
        var btn = form.querySelector("button[data-confirm]");
        if (btn) {
          msg = btn.getAttribute("data-confirm") || "";
        }
      }
      if (msg && !window.confirm(msg)) {
        ev.preventDefault();
      }
    });
  }

  document.addEventListener("DOMContentLoaded", init);
})();
