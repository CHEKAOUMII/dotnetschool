"use strict";

(function () {
  function normalizeCode(value) {
    return String(value ?? "").replace(/[\s-]/g, "")
      .replace(/[٠-٩۰-۹]/g, function (digit) { return String(digit.charCodeAt(0) & 15); });
  }

  function retrySeconds(header) {
    if (header == null) return null;
    var text = String(header).trim();
    if (!/^\d+$/.test(text)) return null;
    var value = Number(text);
    if (!Number.isSafeInteger(value) || value < 1) return null;
    return value;
  }

  function validateLogin(usernameRaw, passwordRaw, codeRaw) {
    var username = String(usernameRaw ?? "").trim();
    var password = String(passwordRaw ?? "");
    var code = normalizeCode(codeRaw);
    if (!username) {
      return { ok: false, field: "username", message: "أدخل اسم المستخدم." };
    }
    if (username.length > 128) {
      return { ok: false, field: "username", message: "اسم المستخدم أطول من الحد المقبول." };
    }
    if (!password) {
      return { ok: false, field: "password", message: "أدخل كلمة المرور." };
    }
    if (password.length > 512) {
      return { ok: false, field: "password", message: "كلمة المرور أطول من الحد المقبول." };
    }
    if (!/^\d{6}$/.test(code)) {
      return { ok: false, field: "code", message: "أدخل رمز التحقق من ستة أرقام." };
    }
    return { ok: true, body: { username: username, password: password, code: code } };
  }

  function loginResult(status, retryAfterHeader) {
    if (status === 204) {
      return { navigate: "/monitor/", message: "", retryAfterSeconds: null, clearSecrets: true };
    }
    if (status === 401) {
      return {
        navigate: "",
        message: "رُفض الدخول. راجع الاسم وكلمة المرور ورمز التحقق ثم أعد المحاولة.",
        retryAfterSeconds: null,
        clearSecrets: false
      };
    }
    if (status === 403) {
      return {
        navigate: "",
        message: "رُفض الدخول من هذا الاتصال. افتح اللوحة من عنوانها الآمن ثم أعد المحاولة.",
        retryAfterSeconds: null,
        clearSecrets: false
      };
    }
    if (status === 429) {
      var seconds = retrySeconds(retryAfterHeader);
      var wait = seconds === null
        ? "انتظر ثم أعد المحاولة."
        : "انتظر " + seconds + " ثانية ثم أعد المحاولة.";
      return {
        navigate: "",
        message: "محاولات كثيرة. " + wait,
        retryAfterSeconds: seconds,
        clearSecrets: false
      };
    }
    return {
      navigate: "",
      message: "تعذر إتمام الدخول. لم تُفتح اللوحة. أعد المحاولة بعد لحظة.",
      retryAfterSeconds: null,
      clearSecrets: false
    };
  }

  function bind(options) {
    var doc = options.document;
    var form = doc.getElementById("login-form");
    var username = doc.getElementById("username");
    var password = doc.getElementById("password");
    var code = doc.getElementById("code");
    var submit = doc.getElementById("login-submit");
    var status = doc.getElementById("login-status");
    if (!form || !username || !password || !code || !submit || !status) return;

    var fetchImpl = options.fetch;
    var location = options.location;
    var scheduleCountdown = options.scheduleCountdown || function (fn, ms) { return setInterval(fn, ms); };
    var cancelCountdown = options.cancelCountdown || function (id) { clearInterval(id); };
    var retryTimer = 0;
    var retrying = false;

    function clearRetry() {
      if (retryTimer) cancelCountdown(retryTimer);
      retryTimer = 0;
      retrying = false;
    }

    function armRetry(seconds) {
      clearRetry();
      if (!seconds || seconds > 3600) return;
      var left = seconds;
      retrying = true;
      submit.disabled = true;
      retryTimer = scheduleCountdown(function () {
        left -= 1;
        if (left <= 0) {
          clearRetry();
          submit.disabled = false;
          status.textContent = "يمكنك المحاولة الآن.";
          return;
        }
        status.textContent = "محاولات كثيرة. انتظر " + left + " ثانية ثم أعد المحاولة.";
      }, 1000);
    }

    function clearField(field) {
      var input = doc.getElementById(field);
      var error = doc.getElementById(field + "-error");
      if (error) error.textContent = "";
      if (!input) return;
      input.removeAttribute("aria-invalid");
      if (field === "code") input.setAttribute("aria-describedby", "code-hint");
      else input.removeAttribute("aria-describedby");
    }

    function clearErrors() {
      clearField("username");
      clearField("password");
      clearField("code");
      status.textContent = "";
    }

    function showFieldError(field, message) {
      status.textContent = message;
      var input = doc.getElementById(field);
      var error = doc.getElementById(field + "-error");
      if (error) error.textContent = message;
      if (!input) return;
      input.setAttribute("aria-invalid", "true");
      var described = field === "code" ? "code-hint " + field + "-error" : field + "-error";
      input.setAttribute("aria-describedby", described);
      if (typeof input.focus === "function") input.focus();
    }

    form.addEventListener("submit", function (event) {
      if (event && typeof event.preventDefault === "function") event.preventDefault();
      if (submit.disabled) return;
      clearRetry();
      clearErrors();
      var result = validateLogin(username.value, password.value, code.value);
      if (!result.ok) {
        showFieldError(result.field, result.message);
        return;
      }

      submit.disabled = true;
      submit.textContent = "جارٍ التحقق";
      return fetchImpl("/monitor/login", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: {
          Accept: "application/json",
          "Content-Type": "application/json"
        },
        body: JSON.stringify(result.body)
      }).then(function (response) {
        var retryAfter = response.headers && typeof response.headers.get === "function"
          ? response.headers.get("Retry-After")
          : null;
        var outcome = loginResult(response.status, retryAfter);
        if (outcome.clearSecrets) {
          password.value = "";
          code.value = "";
        }
        if (outcome.navigate) {
          location.assign(outcome.navigate);
          return;
        }
        status.textContent = outcome.message;
        if (outcome.retryAfterSeconds) armRetry(outcome.retryAfterSeconds);
      }).catch(function () {
        status.textContent = "تعذر الاتصال بالخادم. لم تُفتح اللوحة. تحقق من الشبكة ثم أعد المحاولة.";
      }).then(function () {
        submit.textContent = "دخول";
        if (!retrying) submit.disabled = false;
      });
    });
  }

  globalThis.NibrasMonitorLogin = {
    normalizeCode: normalizeCode,
    validateLogin: validateLogin,
    loginResult: loginResult,
    bind: bind
  };

  if (typeof document !== "undefined" && document.getElementById && document.getElementById("login-form")) {
    var boot = function () {
      bind({
        document: document,
        fetch: globalThis.fetch.bind(globalThis),
        location: globalThis.location
      });
    };
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
    else boot();
  }
})();
