// Access-token login page interaction: show/hide toggle and POST /auth/session.
// Uses textContent and setAttribute only; never parses HTML strings.
(function () {
  "use strict";

  function init() {
    var form = document.getElementById("token-login-form");
    var input = document.getElementById("token-input");
    var toggleBtn = document.getElementById("toggle-token-vis");
    var eyeIcon = document.getElementById("icon-eye");
    var eyeOffIcon = document.getElementById("icon-eye-off");
    var submitBtn = document.getElementById("token-submit-btn");
    var btnText = document.getElementById("token-btn-text");
    var spinner = document.getElementById("token-btn-spinner");
    var errBox = document.getElementById("error-box");

    if (!form || !input) return;

    function showError(msg) {
      if (!errBox) return;
      errBox.textContent = msg;
      errBox.hidden = false;
    }

    function clearError() {
      if (!errBox) return;
      errBox.textContent = "";
      errBox.hidden = true;
    }

    if (toggleBtn) {
      toggleBtn.addEventListener("click", function () {
        var reveal = input.type === "password";
        input.type = reveal ? "text" : "password";
        toggleBtn.setAttribute("aria-pressed", reveal ? "true" : "false");
        toggleBtn.setAttribute("aria-label", reveal ? "隐藏访问令牌" : "显示访问令牌");
        if (eyeIcon) eyeIcon.hidden = reveal;
        if (eyeOffIcon) eyeOffIcon.hidden = !reveal;
      });
    }

    form.addEventListener("submit", async function (ev) {
      ev.preventDefault();
      clearError();

      var token = input.value;
      if (!token || !token.trim()) {
        showError("请输入访问令牌");
        input.focus();
        return;
      }

      if (submitBtn) {
        submitBtn.disabled = true;
        submitBtn.setAttribute("aria-busy", "true");
      }
      if (btnText) btnText.textContent = "正在验证...";
      if (spinner) spinner.hidden = false;

      try {
        var resp = await fetch("/auth/session", {
          method: "POST",
          headers: {
            "Content-Type": "application/json",
            "Accept": "application/json",
          },
          body: JSON.stringify({ token: token }),
        });

        if (resp.ok) {
          window.location.href = "/";
          return;
        }

        var msg = "登录失败，请重试";
        if (resp.status === 401) {
          msg = "访问令牌无效，请检查后重试";
        } else if (resp.status === 429) {
          msg = "登录请求过于频繁，请稍后 1 分钟后再试";
        } else if (resp.status === 403) {
          msg = "请求被拒绝，请刷新页面后重试";
        }
        showError(msg);
        input.focus();
        input.select();
      } catch (e) {
        showError("网络连接失败，请检查网络后重试");
      } finally {
        if (submitBtn) {
          submitBtn.disabled = false;
          submitBtn.removeAttribute("aria-busy");
        }
        if (btnText) btnText.textContent = "验证并登录";
        if (spinner) spinner.hidden = true;
      }
    });
  }

  document.addEventListener("DOMContentLoaded", init);
})();
