// Local checks for the monitoring pages. No network and no browser.
// Run: node --test deploy/postgresql/monitoring-ui-tests/monitor-ui.test.mjs

import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import vm from "node:vm";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../..");
const web = path.join(root, "dotnet/src/Pencil2.Server/Monitoring/Web");
const NOW = new Date("2026-12-12T12:30:00.000Z");

function readWeb(name) {
  return fs.readFileSync(path.join(web, name), "utf8");
}

function load(name) {
  const sandbox = {};
  vm.createContext(sandbox);
  vm.runInContext(readWeb(name), sandbox, { filename: name });
  return sandbox;
}

function element(tag) {
  const el = {
    tagName: tag,
    text: "",
    children: [],
    attrs: {},
    dataset: {},
    hidden: false,
    disabled: false,
    checked: false,
    value: "",
    className: "",
    listeners: {},
    append(...nodes) {
      el.children.push(...nodes);
    },
    replaceChildren(...nodes) {
      el.text = "";
      el.children = nodes;
    },
    setAttribute(name, value) {
      el.attrs[name] = String(value);
    },
    getAttribute(name) {
      return Object.prototype.hasOwnProperty.call(el.attrs, name) ? el.attrs[name] : null;
    },
    removeAttribute(name) {
      delete el.attrs[name];
    },
    addEventListener(type, fn) {
      (el.listeners[type] ||= []).push(fn);
    },
    focus() {
      el.focused = true;
    },
    click() {
      el.clicked = (el.clicked || 0) + 1;
    },
    remove() {
      el.removed = true;
    }
  };
  Object.defineProperty(el, "textContent", {
    get() {
      if (el.children.length) return el.children.map((child) => child.textContent ?? "").join("");
      return el.text;
    },
    set(value) {
      el.text = String(value);
      el.children = [];
    }
  });
  return el;
}

function createDocument(ids) {
  const nodes = new Map(ids.map((id) => [id, element(id)]));
  const doc = element("#document");
  doc.visibilityState = "visible";
  doc.title = "";
  doc.body = element("body");
  doc.getElementById = (id) => nodes.get(id) || null;
  doc.createElement = (tag) => element(tag);
  return doc;
}

async function dispatch(el, type, event = {}) {
  event.preventDefault = () => {
    event.defaultPrevented = true;
  };
  for (const fn of el.listeners[type] || []) await fn(event);
}

function headerBag(headers = {}) {
  const map = new Map(Object.entries(headers).map(([key, value]) => [key.toLowerCase(), String(value)]));
  return {
    get(name) {
      const value = map.get(String(name).toLowerCase());
      return value === undefined ? null : value;
    }
  };
}

function http(status, extra = {}) {
  return {
    status,
    ok: status >= 200 && status < 300,
    type: extra.type || "basic",
    headers: headerBag(extra.headers),
    json: async () => extra.json,
    blob: async () => extra.blob ?? { saved: true }
  };
}

function snapshot(overrides = {}) {
  return {
    measuredAtUtc: "2026-12-12T12:00:00.000Z",
    serviceAvailable: true,
    databaseReady: true,
    responseMs: 12.5,
    storageUsedPercent: 40,
    errorCount: 0,
    startedAtUtc: "2026-12-12T08:00:00.000Z",
    localBackup: { status: "ok", measuredAtUtc: "2026-12-12T02:20:00.000Z" },
    externalBackup: { status: "ok", measuredAtUtc: "2026-12-12T02:25:00.000Z" },
    restoreDrill: { status: "ok", measuredAtUtc: "2026-11-01T10:00:00.000Z" },
    ...overrides
  };
}

function jsonResponse(payload, status = 200) {
  return http(status, { headers: { "content-type": "application/json" }, json: payload });
}

const loginApi = load("login.js").NibrasMonitorLogin;
const dashboardApi = load("dashboard.js").NibrasMonitorDashboard;

function pageText(doc) {
  return ["status-sentence", "alert-banner", "evidence-log", "readings-log", "measured-at", "started-at", "login-status", "username-error", "password-error", "code-error"]
    .map((id) => doc.getElementById(id)?.textContent || "")
    .join("\n");
}

function bindLogin(fetchImpl) {
  const doc = createDocument(["login-form", "username", "password", "code", "login-submit", "login-status", "username-error", "password-error", "code-error"]);
  const location = { assigned: "", assign(url) { this.assigned = url; } };
  const countdowns = [];
  const canceled = [];
  loginApi.bind({
    document: doc,
    fetch: fetchImpl,
    location,
    scheduleCountdown(fn, ms) {
      countdowns.push({ fn, ms });
      return countdowns.length;
    },
    cancelCountdown(id) {
      canceled.push(id);
    }
  });
  return { doc, location, countdowns, canceled };
}

async function submitLogin(env, fields) {
  const doc = env.doc;
  doc.getElementById("username").value = fields.username ?? "";
  doc.getElementById("password").value = fields.password ?? "";
  doc.getElementById("code").value = fields.code ?? "";
  await dispatch(doc.getElementById("login-form"), "submit");
}

function bindDashboard(fetchImpl, options = {}) {
  const doc = createDocument(["status-sentence", "alert-banner", "refresh-button", "auto-refresh", "export-link", "logout-button", "evidence-log", "readings-log", "measured-at", "started-at", "main"]);
  doc.getElementById("auto-refresh").checked = options.auto !== false;
  doc.getElementById("refresh-button").textContent = "تحديث";
  const location = { assigned: "", assign(url) { this.assigned = url; } };
  const scheduled = [];
  const canceled = [];
  const downloads = [];
  const anchors = [];
  const originalCreate = doc.createElement;
  doc.createElement = (tag) => {
    const node = originalCreate(tag);
    if (tag === "a") anchors.push(node);
    return node;
  };
  const bound = dashboardApi.bind({
    document: doc,
    fetch: fetchImpl,
    location,
    now: () => NOW,
    motion: false,
    schedule(fn, ms) {
      scheduled.push({ fn, ms, id: scheduled.length + 1 });
      return scheduled.length;
    },
    cancelSchedule(id) {
      canceled.push(id);
    },
    createObjectUrl(blob) {
      downloads.push(blob);
      return "blob:monitor";
    },
    revokeObjectUrl() {}
  });
  return { doc, location, scheduled, canceled, downloads, anchors, bound };
}

test("pages are standalone Arabic documents with local assets only", () => {
  const login = readWeb("login.html");
  const dashboard = readWeb("dashboard.html");
  const css = readWeb("styles.css");
  const loginJs = readWeb("login.js");
  const dashboardJs = readWeb("dashboard.js");
  for (const source of [login, dashboard, css, loginJs, dashboardJs]) {
    assert.doesNotMatch(source, /https?:\/\//i);
    for (const token of ["localStorage", "sessionStorage", "indexedDB", "document.cookie", "serviceWorker", "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function", "WebSocket", "EventSource"]) {
      assert.equal(source.includes(token), false, token);
    }
  }
  for (const source of [login, dashboard, css]) {
    assert.doesNotMatch(source, /url\s*\(/i);
  }

  for (const html of [login, dashboard]) {
    assert.match(html, /<html lang="ar" dir="rtl">/);
    assert.match(html, /<link rel="stylesheet" href="\/monitor\/styles\.css">/);
    assert.doesNotMatch(html, /<style[\s>]/i);
    assert.doesNotMatch(html, /\sstyle\s*=/i);
    assert.doesNotMatch(html, /\son[a-z]+\s*=/i);
    assert.doesNotMatch(html, /tabindex="[1-9]/);
    const scripts = [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script>/gi)];
    assert.ok(scripts.length >= 1);
    for (const match of scripts) {
      assert.match(match[1], /\bsrc="\/monitor\/[^"]+"/);
      assert.equal(match[2].trim(), "");
    }
  }

  assert.match(login, /src="\/monitor\/login\.js"/);
  assert.match(dashboard, /src="\/monitor\/dashboard\.js"/);
  assert.doesNotMatch(login, /dashboard\.js/);
  assert.doesNotMatch(dashboard, /login\.js/);
  assert.match(login, /id="username"/);
  assert.match(login, /id="password"/);
  assert.match(login, /id="code"/);
  assert.doesNotMatch(login, /الخادم الأساسي|قاعدة البيانات|النسخة الخارجية/);
  assert.match(dashboard, /الخادم الأساسي/);
  assert.match(dashboard, /نجاح النسخ المحلي لا يثبت النسخة الخارجية ولا تجربة الاستعادة/);
  assert.match(dashboard, /href="\/monitor\/export"/);
  assert.match(css, /:focus-visible/);
  assert.match(css, /prefers-reduced-motion/);
  assert.match(css, /prefers-color-scheme/);
  assert.match(css, /forced-colors/);
  assert.match(css, /max-width:\s*40rem/);
  assert.doesNotMatch(css, /@import/);
});

test("login validation sends only the three credentials and opens the console on 204", async () => {
  assert.equal(loginApi.normalizeCode("123 456"), "123456");
  assert.equal(loginApi.normalizeCode("12-34-56"), "123456");
  assert.equal(loginApi.normalizeCode("١٢٣ ۴۵۶"), "123456");
  const missing = loginApi.validateLogin("  ", "secret", "123456");
  assert.equal(missing.ok, false);
  assert.equal(missing.field, "username");
  const valid = loginApi.validateLogin("  dev  ", " secret ", "123 456");
  assert.deepEqual(Object.keys(valid.body), ["username", "password", "code"]);
  assert.equal(valid.body.username, "dev");
  assert.equal(valid.body.password, " secret ");
  assert.equal(valid.body.code, "123456");

  const calls = [];
  const env = bindLogin((url, options) => {
    calls.push({ url, options });
    return Promise.resolve(http(204));
  });
  await submitLogin(env, { username: "", password: "secret-word", code: "123456" });
  assert.equal(calls.length, 0);
  assert.match(env.doc.getElementById("login-status").textContent, /أدخل اسم المستخدم/);
  assert.equal(env.doc.getElementById("username").attrs["aria-invalid"], "true");
  assert.equal(env.doc.getElementById("username").focused, true);

  await submitLogin(env, { username: "dev", password: "secret-word", code: "123 456" });
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "/monitor/login");
  assert.equal(calls[0].options.method, "POST");
  assert.equal(calls[0].options.credentials, "same-origin");
  assert.equal(calls[0].options.redirect, "manual");
  assert.equal(calls[0].options.headers["Content-Type"], "application/json");
  assert.equal(calls[0].url.includes("?"), false);
  assert.deepEqual(JSON.parse(calls[0].options.body), { username: "dev", password: "secret-word", code: "123456" });
  assert.equal(env.location.assigned, "/monitor/");
  assert.equal(env.doc.getElementById("password").value, "");
  assert.equal(env.doc.getElementById("code").value, "");
  assert.equal(pageText(env.doc).includes("secret-word"), false);
});

test("login failures stay on the page and do not echo the password", async () => {
  assert.match(loginApi.loginResult(401).message, /رُفض الدخول/);
  assert.equal(loginApi.loginResult(401).navigate, "");
  assert.match(loginApi.loginResult(403).message, /الآمن/);
  assert.match(loginApi.loginResult(201).message, /لم تُفتح اللوحة/);
  assert.match(loginApi.loginResult(429, "30").message, /30/);
  assert.equal(loginApi.loginResult(429, "soon").retryAfterSeconds, null);

  async function attempt(response) {
    const env = bindLogin(() => Promise.resolve(response));
    await submitLogin(env, { username: "dev", password: "secret-word", code: "123456" });
    return env;
  }

  const denied = await attempt(http(401, { headers: { "content-type": "text/plain" }, json: "تلميذ-سري-99" }));
  assert.equal(denied.location.assigned, "");
  assert.match(denied.doc.getElementById("login-status").textContent, /رُفض الدخول/);
  assert.equal(pageText(denied.doc).includes("secret-word"), false);
  assert.equal(pageText(denied.doc).includes("تلميذ-سري-99"), false);

  const forbidden = await attempt(http(403));
  assert.match(forbidden.doc.getElementById("login-status").textContent, /الآمن/);
  assert.equal(forbidden.location.assigned, "");

  const limited = await attempt(http(429, { headers: { "Retry-After": "30" } }));
  assert.match(limited.doc.getElementById("login-status").textContent, /30/);
  assert.equal(limited.doc.getElementById("login-submit").disabled, true);
  assert.equal(limited.countdowns[0].ms, 1000);

  const huge = await attempt(http(429, { headers: { "Retry-After": "99999" } }));
  assert.match(huge.doc.getElementById("login-status").textContent, /99999/);
  assert.equal(huge.doc.getElementById("login-submit").disabled, false);
  assert.equal(huge.countdowns.length, 0);

  const offline = bindLogin(() => Promise.reject(new Error("offline")));
  await submitLogin(offline, { username: "dev", password: "secret-word", code: "123456" });
  assert.match(offline.doc.getElementById("login-status").textContent, /لم تُفتح اللوحة/);
  assert.match(offline.doc.getElementById("login-status").textContent, /الشبكة/);
  assert.equal(offline.location.assigned, "");
});

test("a complete snapshot is summarized without inventing health or copying extra fields", () => {
  const clear = dashboardApi.interpretSnapshot(snapshot(), NOW);
  assert.equal(clear.tone, "clear");
  assert.equal(clear.title, "مراقبة نبراس");
  assert.equal(clear.sentence, "الخدمة متاحة. قاعدة البيانات جاهزة. أدلة النسخ المحلي والنسخة الخارجية وتجربة الاستعادة سليمة، كل منها بحسب وقته.");
  assert.equal(clear.measured.utc, "2026-12-12 12:00:00 UTC");
  assert.equal(clear.measured.relative, "قبل 30 دقيقة");
  assert.equal(clear.started.relative, "قبل 4 ساعات و30 دقيقة");
  assert.equal(clear.evidence.map((item) => item.stateLabel).join(","), "سليم,سليم,سليم");
  assert.equal(clear.evidence[2].status, "ok");
  assert.equal(clear.readings[2].value, "12.5 مللي ثانية");
  assert.equal(clear.readings[3].value, "0");
  assert.equal(clear.readings[3].headingLtr, "5xx");
  assert.equal(clear.readings[4].value, "40٪");
  assert.equal(dashboardApi.interpretSnapshot(snapshot({
    measuredAtUtc: "2026-12-12T12:00:00.0000000+00:00",
    startedAtUtc: "2026-12-12T08:00:00+00:00"
  }), NOW).measured.utc, "2026-12-12 12:00:00 UTC");

  const stale = dashboardApi.interpretSnapshot(snapshot({
    externalBackup: { status: "stale", measuredAtUtc: "2026-12-12T12:00:00.000Z" }
  }), NOW);
  assert.equal(stale.evidence[1].stateLabel, "قديم");
  assert.match(stale.sentence, /النسخة الخارجية قديمة/);
  assert.doesNotMatch(stale.sentence, /سليمة/);

  const missingExternal = dashboardApi.interpretSnapshot(snapshot({
    externalBackup: { status: "unknown", measuredAtUtc: null }
  }), NOW);
  assert.match(missingExternal.sentence, /لا دليل على النسخة الخارجية/);
  assert.match(missingExternal.sentence, /نجاح النسخ المحلي لا يثبت النسخة الخارجية/);
  assert.doesNotMatch(missingExternal.sentence, /سليمة/);
  assert.match(missingExternal.evidence[1].note, /نجاح النسخ المحلي لا يثبت النسخة الخارجية/);
  assert.equal(missingExternal.evidence[1].time, null);

  const gaps = dashboardApi.interpretSnapshot(snapshot({
    databaseReady: null,
    responseMs: null,
    storageUsedPercent: null
  }), NOW);
  assert.equal(gaps.tone, "attention");
  assert.match(gaps.sentence, /غير مفحوصة/);
  assert.match(gaps.sentence, /زمن فحص قاعدة البيانات غير مقاس/);
  assert.match(gaps.sentence, /سعة التخزين غير مقاسة/);
  assert.equal(gaps.readings[1].value, "غير مفحوصة");
  assert.equal(gaps.readings[2].value, "غير مقاس");
  assert.equal(gaps.readings[4].value, "غير مقاس");
  assert.doesNotMatch(gaps.sentence, /قاعدة البيانات جاهزة/);

  const down = dashboardApi.interpretSnapshot(snapshot({ serviceAvailable: false, databaseReady: false }), NOW);
  assert.equal(down.tone, "outage");
  assert.match(down.sentence, /^الخدمة غير متاحة\./);
  assert.match(down.sentence, /قاعدة البيانات غير جاهزة/);
  assert.equal(down.readings[0].value, "غير متاحة");

  assert.equal(dashboardApi.interpretSnapshot(snapshot({ storageUsedPercent: 80 }), NOW).tone, "clear");
  const high = dashboardApi.interpretSnapshot(snapshot({ storageUsedPercent: 80.1, errorCount: 3 }), NOW);
  assert.equal(high.tone, "attention");
  assert.match(high.sentence, /تجاوز حد التنبيه 80٪/);
  assert.match(high.sentence, /منذ بدء العملية: 3/);
  assert.equal(high.readings[4].value, "80.1٪");

  const future = dashboardApi.interpretSnapshot(snapshot({
    localBackup: { status: "ok", measuredAtUtc: "2026-12-12T12:32:00.000Z" }
  }), NOW);
  assert.equal(future.evidence[0].status, "unknown");
  assert.equal(future.evidence[0].time, null);
  const untimed = dashboardApi.interpretSnapshot(snapshot({
    externalBackup: { status: "ok", measuredAtUtc: null }
  }), NOW);
  assert.equal(untimed.evidence[1].status, "unknown");
  assert.doesNotMatch(untimed.sentence, /سليمة/);

  const leaked = snapshot();
  leaked.studentName = "تلميذ-سري-99";
  leaked.localBackup = { status: "ok", measuredAtUtc: "2026-12-12T02:20:00.000Z", person: "تلميذ-سري-99" };
  assert.equal(JSON.stringify(dashboardApi.interpretSnapshot(leaked, NOW)).includes("تلميذ-سري-99"), false);

  assert.equal(dashboardApi.interpretSnapshot(snapshot({ externalBackup: { status: "OK", measuredAtUtc: "2026-12-12T02:25:00.000Z" } }), NOW), null);
  assert.equal(dashboardApi.interpretSnapshot(snapshot({ responseMs: -1 }), NOW), null);
  assert.equal(dashboardApi.interpretSnapshot(snapshot({ errorCount: 1.5 }), NOW), null);
  assert.equal(dashboardApi.interpretSnapshot(snapshot({ measuredAtUtc: "2026-12-12" }), NOW), null);
  const incomplete = snapshot();
  delete incomplete.databaseReady;
  assert.equal(dashboardApi.interpretSnapshot(incomplete, NOW), null);
});

test("the dashboard renders the snapshot, keeps failed refreshes honest, and redirects when unauthorized", async () => {
  let mode = "ok";
  const calls = [];
  const fetchImpl = (url, options) => {
    calls.push({ url, options });
    if (mode === "offline") return Promise.reject(new Error("offline"));
    if (mode === "denied") return Promise.resolve(http(401, { json: { studentName: "تلميذ-سري-99" } }));
    if (mode === "forbidden") return Promise.resolve(http(403));
    if (mode === "broken") return Promise.resolve(http(500, { json: { detail: "تلميذ-سري-99" } }));
    if (url === "/monitor/export") {
      return Promise.resolve(http(200, {
        headers: { "content-type": mode === "export-html" ? "text/html" : "application/json" },
        blob: { file: "nibras-monitor.json" }
      }));
    }
    if (url === "/monitor/logout") return Promise.resolve(http(mode === "logout-fail" ? 500 : 204));
    return Promise.resolve(jsonResponse(snapshot()));
  };

  const env = bindDashboard(fetchImpl);
  await env.bound;
  const sentence = env.doc.getElementById("status-sentence");
  assert.match(sentence.textContent, /سليمة، كل منها بحسب وقته/);
  assert.equal(sentence.dataset.tone, "clear");
  assert.equal(env.doc.title, "مراقبة نبراس");
  assert.match(env.doc.getElementById("measured-at").textContent, /2026-12-12 12:00:00 UTC/);
  assert.match(env.doc.getElementById("evidence-log").textContent, /النسخة الخارجية/);
  assert.match(env.doc.getElementById("evidence-log").textContent, /مستقل عن النسخ المحلي/);
  assert.match(env.doc.getElementById("readings-log").textContent, /5xx/);
  assert.equal(calls[0].url, "/monitor/snapshot");
  assert.equal(calls[0].options.method, "GET");
  assert.equal(calls[0].options.credentials, "same-origin");
  assert.equal(calls[0].options.cache, "no-store");
  assert.equal(calls[0].options.redirect, "manual");
  assert.equal(env.scheduled[0].ms, 60000);

  mode = "offline";
  await dispatch(env.doc.getElementById("refresh-button"), "click");
  assert.match(sentence.textContent, /ليست تأكيدًا للحظة الحالية/);
  assert.match(sentence.textContent, /2026-12-12 12:00:00 UTC/);
  assert.equal(sentence.dataset.tone, "blocked");
  assert.match(env.doc.getElementById("evidence-log").textContent, /سليم/);
  assert.equal(pageText(env.doc).includes("تلميذ-سري-99"), false);

  mode = "denied";
  const denied = bindDashboard(fetchImpl);
  await denied.bound;
  assert.equal(denied.location.assigned, "/monitor/login");
  assert.doesNotMatch(denied.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.equal(pageText(denied.doc).includes("تلميذ-سري-99"), false);

  mode = "forbidden";
  const forbidden = bindDashboard(fetchImpl);
  await forbidden.bound;
  assert.equal(forbidden.location.assigned, "/monitor/login");

  mode = "broken";
  const broken = bindDashboard(fetchImpl);
  await broken.bound;
  assert.match(broken.doc.getElementById("status-sentence").textContent, /تعذر قراءة المؤشرات/);
  assert.equal(pageText(broken.doc).includes("تلميذ-سري-99"), false);
  assert.equal(broken.location.assigned, "");

  mode = "ok";
  const saving = bindDashboard(fetchImpl);
  await saving.bound;
  await dispatch(saving.doc.getElementById("export-link"), "click");
  const exported = saving.anchors[saving.anchors.length - 1];
  assert.equal(exported.download, "nibras-monitor.json");
  assert.equal(exported.clicked, 1);
  assert.equal(saving.downloads.length, 1);
  const exportCall = calls[calls.length - 1];
  assert.equal(exportCall.url, "/monitor/export");
  assert.equal(exportCall.options.method, "GET");

  mode = "export-html";
  await dispatch(saving.doc.getElementById("export-link"), "click");
  assert.match(saving.doc.getElementById("alert-banner").textContent, /تعذر تنزيل/);
  assert.match(saving.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.equal(saving.downloads.length, 1);

  mode = "denied";
  await dispatch(saving.doc.getElementById("export-link"), "click");
  assert.equal(saving.location.assigned, "/monitor/login");
  assert.equal(saving.doc.getElementById("readings-log").textContent, "");
  assert.equal(saving.doc.getElementById("evidence-log").textContent, "");

  mode = "ok";
  const session = bindDashboard(fetchImpl);
  await session.bound;
  await dispatch(session.doc.getElementById("logout-button"), "click");
  const logoutCall = calls[calls.length - 1];
  assert.equal(logoutCall.url, "/monitor/logout");
  assert.equal(logoutCall.options.method, "POST");
  assert.equal(logoutCall.options.body, undefined);
  assert.equal(session.location.assigned, "/monitor/login");
  assert.equal(session.doc.getElementById("readings-log").textContent, "");
  assert.equal(session.doc.getElementById("evidence-log").textContent, "");

  mode = "logout-fail";
  const stayed = bindDashboard(fetchImpl);
  await stayed.bound;
  await dispatch(stayed.doc.getElementById("logout-button"), "click");
  assert.equal(stayed.location.assigned, "");
  assert.match(stayed.doc.getElementById("alert-banner").textContent, /لم يتم الخروج/);
  assert.equal(stayed.doc.getElementById("logout-button").disabled, false);
  mode = "forbidden";
  await dispatch(stayed.doc.getElementById("logout-button"), "click");
  assert.equal(stayed.location.assigned, "");
  assert.match(stayed.doc.getElementById("alert-banner").textContent, /لم يتم الخروج/);

  mode = "ok";
  const paused = bindDashboard(fetchImpl, { auto: false });
  await paused.bound;
  assert.equal(paused.scheduled.length, 0);

  mode = "ok";
  env.doc.visibilityState = "hidden";
  await dispatch(env.doc, "visibilitychange");
  env.doc.visibilityState = "visible";
  const callsBefore = calls.length;
  await dispatch(env.doc, "visibilitychange");
  assert.ok(calls.length > callsBefore);
  assert.ok(env.scheduled.length > 1);

  env.doc.getElementById("auto-refresh").checked = false;
  await dispatch(env.doc.getElementById("auto-refresh"), "change");
  assert.ok(env.canceled.length >= 1);
});
