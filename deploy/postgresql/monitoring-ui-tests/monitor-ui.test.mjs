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
  const sandbox = { AbortController, AbortSignal };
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
    classList: { add(name) { el.className += " " + name; } },
    appendChild(child) { el.append(child); return child; },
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
      if (el.children.length) return el.children.map((child) => typeof child === "string" ? child : child.textContent ?? "").join("");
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
  doc.documentElement = element("html");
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
  return ["status-sentence", "alert-banner", "evidence-log", "readings-log", "measured-at", "started-at", "priorities-log", "storage-gauge", "server-log", "database-log", "insights-log", "performance-log", "backup-extra-log", "events-log", "offices-log", "incidents-log", "incidents-summary", "jobs-log", "storage-trend-log", "releases-log", "chart-stats", "chart-description", "metric-response", "metric-errors", "metric-uptime", "login-status", "username-error", "password-error", "code-error"]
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
  const doc = createDocument(["status-sentence", "alert-banner", "refresh-button", "auto-refresh", "export-link", "logout-button", "evidence-log", "readings-log", "measured-at", "started-at", "main", "theme-button", "zone-button", "priorities-log", "priority-filter-issues", "priority-filter-all", "storage-gauge", "server-log", "database-log", "insights-log", "insights-filter", "performance-log", "backup-extra-log", "events-log", "offices-log", "incidents-log", "incidents-summary", "jobs-log", "jobs-filter-issues", "jobs-filter-all", "office-filter-issues", "office-filter-all", "incident-status-filter", "incident-component-filter", "incident-duration-filter", "metric-response", "metric-errors", "metric-uptime", "section-button-overview", "section-button-server", "section-button-database", "section-button-charts", "section-button-performance", "section-button-offices", "section-button-jobs", "section-button-backup", "section-button-releases", "section-button-events", "section-overview", "section-server", "section-database", "section-charts", "section-performance", "section-offices", "section-jobs", "section-backup", "section-releases", "section-events", "storage-trend-log", "releases-log", "chart-window", "chart-metric", "chart-plot", "chart-stats", "chart-description"]);
  if (options.charts) {
    const get = doc.getElementById;
    const extra = new Map(["storage-window", "history-window", "brand-mark", "chart-inspector", "chart-index", "chart-reading", "health-summary", "health-symbol", "overview-heading", "database-state", "external-state", "issue-total", "summary-time", "response-scale", "history-plot"].map(id => [id, element(id)]));
    doc.getElementById = id => get(id) || extra.get(id) || null;
    if (options.omitBrand) extra.delete("brand-mark");
    else doc.getElementById("brand-mark").namespaceURI = "http://www.w3.org/2000/svg";
    doc.createElementNS = (ns, tag) => element(tag);
    for (const id of ["storage-window", "chart-window", "history-window"]) doc.getElementById(id).value = "60";
    if (options.pulse) {
      const html = readWeb("dashboard.html");
      const outputs = [...html.matchAll(/id="(pulse-[\w-]+)" data-pulse-output/g)].map(m => m[1]);
      for (const id of [...outputs, "pulse-title", "pulse-window"]) extra.set(id, element(id));
      extra.get("pulse-window").value = "60";
      doc.querySelectorAll = selector => selector === "[data-pulse-output]" ? outputs.map(id => extra.get(id)) : [];
      const ui = { document: doc, console: { error(message, error) { throw error || Error(message); } } };
      ui.window = ui;
      Object.assign(ui, element("window"));
      doc.defaultView = ui;
      vm.createContext(ui);
      for (const [,file] of html.matchAll(/src="\/monitor\/(pulse-[\w-]+\.js)"/g)) {
        vm.runInContext(readWeb(file), ui, {filename: file});
      }
    }
  }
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
    now: options.now || (() => NOW),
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
  for (const source of [login, dashboard, css.replace(/url\("\/monitor\/(regular|semibold)\.ttf"\)/g, "")]) {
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

function detailsSample(overrides = {}) {
  return {
    cpuPercent: 42.5,
    memoryUsedBytes: 3221225472,
    memoryLimitBytes: 8589934592,
    diskFreeBytes: 53687091200,
    diskTotalBytes: 107374182400,
    dbSizeBytes: 2147483648,
    dbConnections: 12,
    dbMaxConnections: 100,
    dbActive: 3,
    dbWaiting: 0,
    dbDeadlocks: 0,
    dbCacheHitPercent: 99.5,
    dbLongestQueryMs: 850,
    dbBlocked: false,
    dbLastAutovacuumUtc: "2026-12-12T10:00:00.000Z",
    lastExternalSuccessUtc: "2026-12-12T02:25:00.000Z",
    jobStatus: "ok",
    jobStartedAtUtc: "2026-12-12T02:00:00.000Z",
    snapshotAtUtc: "2026-12-12T02:20:00.000Z",
    backupSizeBytes: 1073741824,
    backupDurationSeconds: 125,
    restoreDurationSeconds: 3600,
    ...overrides
  };
}

function performanceSample(overrides = {}) {
  return {
    windowMinutes: 60,
    requestCount: 2400,
    errorCount: 12,
    inFlight: 2,
    timeoutCount: 0,
    p50Ms: 8,
    p95Ms: 42,
    p99Ms: 120,
    meanMs: 15.5,
    modules: [
      { name: "absences", requestCount: 100, errorCount: 0, p95Ms: 30 },
      { name: "grades", requestCount: null, errorCount: 1, p95Ms: 99 }
    ],
    ...overrides
  };
}

function historySample(overrides = {}) {
  return {
    points: [
      { measuredAtUtc: "2026-12-12T11:58:00.000Z", serviceAvailable: true, databaseReady: true, responseMs: 10, storageUsedPercent: 40, errorCount: 0, startedAtUtc: "2026-12-12T08:00:00.000Z", cpuPercent: 12.5, memoryUsedBytes: 1000, dbSizeBytes: 2000, dbConnections: 4, dbActive: 1, dbWaiting: 0, dbBlocked: 0, diskFreeBytes: 700, diskTotalBytes: 1000, networkReceiveBytesPerSecond: 50, networkSendBytesPerSecond: 25, httpRequestCount: 90, httpErrorCount: 1, httpP95Ms: 44, officeConnections: 2 },
      { measuredAtUtc: "2026-12-12T12:00:00.000Z", serviceAvailable: false, databaseReady: false, responseMs: null, storageUsedPercent: null, errorCount: 2, startedAtUtc: "2026-12-12T08:00:00.000Z" },
      { measuredAtUtc: "ليس-وقتًا", serviceAvailable: true, databaseReady: true, responseMs: 1, storageUsedPercent: 1, errorCount: 0, startedAtUtc: "2026-12-12T08:00:00.000Z" }
    ],
    events: [
      { atUtc: "2026-12-12T11:59:00.000Z", kind: "database", status: "failed" },
      { atUtc: "bad", kind: "service", status: "ok" },
      { atUtc: "2026-12-12T11:59:30.000Z", kind: "", status: "ok" }
    ],
    ...overrides
  };
}

function officesSample(overrides = {}) {
  return {
    measuredAtUtc: "2026-12-12T12:29:00.000Z",
    activeOffices: 2,
    activeSessions: 3,
    peakOffices: 3,
    rejectedVersions: 0,
    versions: [{ version: "1.2.0", count: 2 }],
    reconnections: 1,
    screens: [{ screen: "DailyAbsences", confirmed: 3, unconfirmed: 0, conflicts: 0, failed: 0, saveP95Ms: 200, changes: 3, syncP95Ms: 500, editingP95Ms: null }],
    ...overrides
  };
}

function incidentsSample(overrides = {}) {
  return {
    schema: 1,
    measuredAtUtc: "2026-12-12T12:25:00.000Z",
    completed: 280,
    expected: 288,
    longestGapSeconds: 900,
    coverageAvailable: true,
    truncated: false,
    stale: false,
    incidents: [{
      incident: "service", stage: "healthz,readyz", reason: "unreachable", severity: "failure",
      openedAtUtc: "2026-12-12T10:00:00.000Z", lastSeenAtUtc: "2026-12-12T10:06:00.000Z",
      recoveredAtUtc: "2026-12-12T10:06:00.000Z", ackedAtUtc: null, delivery: "accepted",
      attempts: 2, lastAttemptAtUtc: "2026-12-12T10:06:00.000Z", notice: "recovery"
    }],
    ...overrides
  };
}

function recoverySample(overrides = {}) {
  return {
    measuredAtUtc: "2026-12-12T12:25:00.000Z",
    lastExternalSuccessUtc: "2026-12-12T10:00:00.000Z",
    jobStatus: "ok",
    jobStartedAtUtc: "2026-12-12T02:15:00.000Z",
    backupStartedAtUtc: "2026-12-12T08:30:00.000Z",
    snapshotAtUtc: "2026-12-12T09:00:00.000Z",
    backupSizeBytes: 1073741824,
    backupDurationSeconds: 120,
    retentionDays: 14,
    encryption: "age",
    checksum: "sha256",
    policyMeasuredAtUtc: "2026-12-12T10:00:00.000Z",
    nextBackupWindowStartUtc: "2026-12-13T02:15:00.000Z",
    nextBackupWindowEndUtc: "2026-12-13T02:35:00.000Z",
    scheduleSource: "timer-template",
    dataAgeSeconds: 12600,
    dataAgeBasis: "snapshot",
    rpoTargetHours: 24,
    rtoTargetMinutes: 120,
    rpoExceeded: false,
    drill: {
      measuredAtUtc: "2026-12-11T06:00:00.000Z",
      outageAtUtc: "2026-12-11T04:00:00.000Z",
      snapshotAtUtc: "2026-12-11T02:00:00.000Z",
      verifiedAtUtc: "2026-12-11T03:30:00.000Z",
      officesReadyAtUtc: "2026-12-11T05:30:00.000Z",
      rpoSeconds: 7200,
      rtoSeconds: 5400,
      rpoTargetHours: 24,
      rtoTargetMinutes: 120,
      rpoMet: true,
      rtoMet: true
    },
    ...overrides
  };
}

function jobsSample(overrides = {}) {
  return {
    measuredAtUtc: "2026-12-12T12:25:00.000Z",
    purge: {
      status: "succeeded", lastOutcome: "succeeded", attempts: 1,
      lastStartedAtUtc: "2026-12-12T12:00:00.000Z", lastFinishedAtUtc: "2026-12-12T12:00:30.000Z",
      lastDurationSeconds: 30, nextExpectedAtUtc: "2026-12-12T12:15:30.000Z",
      scannedCount: 10, purgedCount: 7, alreadyPurgedCount: 1, missingFileCount: 1,
      deletedFileCount: 6, bytesReclaimed: 1234, fileDeleteFailureCount: 0,
      rowDeleteFailureCount: 0, invalidExpiryCount: 0, notYetDueCount: 0,
      invalidPathCount: 0, batchCount: 2
    },
    officeQueue: {
      reportingOffices: 2, pending: 3, previewing: 0, awaitingReview: 1, blocked: 0,
      uncertain: 0, failed: 0, committed: 4, cancelled: 0, skipped: 1
    },
    ...overrides
  };
}

function releasesSample(overrides = {}) {
  return {
    serverVersion: "1.2.3.0",
    minClientVersion: "0.2.0",
    startedAtUtc: "2026-12-12T08:00:00.000Z",
    events: [
      { atUtc: "2026-12-12T03:00:00.000Z", action: "activate", outcome: "healthy", fromImage: "0123456789ab", toImage: "fedcba987654" },
      { atUtc: "2026-12-11T03:00:00.000Z", action: "rollback", outcome: "restored", fromImage: "fedcba987654", toImage: "0123456789ab" }
    ],
    ...overrides
  };
}

function insightsSample(overrides = {}) {
  return {
    queries: [
      { queryId: "101", calls: 2500, totalMs: 12500, meanMs: 5, maxMs: 900 },
      { queryId: "202", calls: 40, totalMs: 800, meanMs: 20, maxMs: 60 }
    ],
    tables: [
      { table: "students", seqScans: 900, indexScans: 12, seqRows: 720000 },
      { table: "grades", seqScans: 30, indexScans: 0, seqRows: 4500 }
    ],
    locks: [
      { waitingPid: 41, blockingPid: 17, waitMs: 2500 }
    ],
    transactions: [
      { pid: 55, ageMs: 125000, idle: true },
      { pid: 56, ageMs: 45000, idle: false }
    ],
    apm: {
      windowMinutes: 60,
      modules: [
        { name: "grades", requests: 300, commands: 900, dbMs: 4000, requestMs: 5000 },
        { name: "absences", requests: 100, commands: 150, dbMs: 100, requestMs: 2000 }
      ]
    },
    plans: [
      { name: "grade-sheet", seqScans: 3, indexScans: 0, totalCost: 28700.5 },
      { name: "roster", seqScans: 0, indexScans: 5, totalCost: 120 }
    ],
    ...overrides
  };
}

function routedFetch(routes, calls = []) {
  return (url, options) => {
    calls.push({ url, options });
    if (url === "/monitor/snapshot") return Promise.resolve(jsonResponse(routes.snapshot ?? snapshot()));
    if (url === "/monitor/details") return Promise.resolve(routes.details ?? jsonResponse(detailsSample()));
    if (url === "/monitor/performance") return Promise.resolve(routes.performance ?? jsonResponse(performanceSample()));
    if (url === "/monitor/offices") return Promise.resolve(routes.offices ?? jsonResponse(officesSample()));
    if (url === "/monitor/incidents") return Promise.resolve(routes.incidents ?? jsonResponse(incidentsSample()));
    if (url === "/monitor/recovery") return Promise.resolve(routes.recovery ?? jsonResponse(recoverySample()));
    if (url === "/monitor/jobs") return Promise.resolve(routes.jobs ?? jsonResponse(jobsSample()));
    if (url === "/monitor/releases") return Promise.resolve(routes.releases ?? jsonResponse(releasesSample()));
    if (url === "/monitor/insights") return Promise.resolve(routes.insights ?? jsonResponse(insightsSample()));
    if (url.startsWith("/monitor/history")) return Promise.resolve(routes.history ?? jsonResponse(historySample()));
    if (url === "/monitor/export") return Promise.resolve(http(200, { headers: { "content-type": "application/json" } }));
    if (url === "/monitor/logout") return Promise.resolve(http(204));
    return Promise.resolve(http(404));
  };
}

test("Pulse draws validated readings, synchronizes periods and clears all panels on session loss", async () => {
  const calls = [];
  const routes = {};
  const env = bindDashboard(routedFetch(routes, calls), {charts:true, pulse:true});
  await env.bound;
  const get = env.doc.getElementById;
  const panels = env.doc.querySelectorAll("[data-pulse-output]");
  for (const panel of panels) {
    assert.ok(panel.textContent, panel.tagName);
    assert.doesNotMatch(panel.textContent, /NaN|undefined|Infinity|تعذّر عرض الملخص/);
  }
  assert.match(get("pulse-meters").textContent, /42\.5/);
  assert.match(get("pulse-database").textContent, /99\.5/);
  assert.match(get("pulse-performance").textContent, /الغياب/);
  assert.match(get("pulse-releases").textContent, /1\.2\.3\.0/);
  assert.match(get("pulse-values").textContent, /15\.5 ms/);
  get("pulse-window").value = "1440";
  await dispatch(get("pulse-window"), "change");
  assert.equal(get("chart-window").value, "1440");
  assert.ok(calls.some(c => c.url === "/monitor/history?minutes=1440"));
  routes.history = http(401);
  await dispatch(get("refresh-button"), "click");
  assert.equal(env.location.assigned, "/monitor/login");
  for (const panel of panels) assert.equal(panel.textContent, "", panel.tagName);
});

test("Pulse distinguishes missing data, no requests and disabled recording", async () => {
  const missing = { status:"unknown", measuredAtUtc:null };
  const env = bindDashboard(routedFetch({
    snapshot:snapshot({localBackup:missing, externalBackup:missing, restoreDrill:missing, storageUsedPercent:null, startedAtUtc:"2026-12-12T11:57:28Z"}),
    history:jsonResponse({state:"disabled",points:[],events:[]}),
    performance:jsonResponse({requestCount:0, errorCount:0, windowMinutes:60}),
    details:jsonResponse({memoryUsedBytes:187170816, memoryLimitBytes:null, cpuPercent:1.8}),
    jobs:http(503), offices:http(503), incidents:http(503), recovery:http(503)
  }), {charts:true, pulse:true});
  await env.bound;
  const get = env.doc.getElementById;
  assert.equal(get("pulse-strip").textContent, "");
  assert.match(get("pulse-trace").textContent, /غير مفعّل/);
  assert.match(get("pulse-meters").textContent, /178\.5 MiB/);
  assert.match(get("pulse-meters").textContent, /مسار التخزين/);
  assert.match(get("pulse-values").textContent, /منذ بدء العملية.*00:02:32/);
  assert.match(get("pulse-backup-mini").textContent, /مجلد الأدلة/);
  assert.equal(get("health-summary").dataset.status, "unknown");
  assert.match(get("pulse-backup-mini").textContent, /لا دليل/);
  assert.match(get("pulse-performance").textContent, /لا طلبات/);
  assert.doesNotMatch(get("pulse-values").textContent, /0 ms/);
  assert.doesNotMatch(get("pulse-events").textContent, /لا حوادث/);
});

test("Pulse breaks each series on missing values and restarts and labels P95 overflow", async () => {
  const points = [1,null,3,4,5].map((value,i) => ({
    measuredAtUtc: new Date(+NOW-(4-i)*60000).toISOString(), serviceAvailable:true, databaseReady:i!==2,
    startedAtUtc: i < 3 ? "2026-12-12T08:00:00Z" : "2026-12-12T12:28:15Z",
    httpMeanMs:value, httpP95Ms:60000
  }));
  const env = bindDashboard(routedFetch({snapshot: snapshot({ measuredAtUtc: NOW.toISOString() }), history:jsonResponse({points,events:[]})}), {charts:true,pulse:true});
  await env.bound;
  const trace = env.doc.getElementById("pulse-trace");
  const paths = trace.children[0].children[1].children.filter(e => e.attrs.class?.startsWith("ph-line"));
  assert.equal(paths.length, 2);
  assert.equal(paths[0].attrs.d.match(/M/g).length, 3);
  assert.equal(paths[1].attrs.d.match(/M/g).length, 2);
  assert.match(trace.children[2].textContent, /≥60 s/);
  assert.match(env.doc.getElementById("pulse-strip").textContent, /4 \/ 5/);
  const parsed = dashboardApi.interpretHistory({points,events:[]}, NOW);
  assert.equal(dashboardApi.buildChartSummary(parsed,"httpMeanMs").count, 4);
});

test("the approved dark design, ten sections, and toggles are present in the page", () => {
  const dashboard = readWeb("dashboard.html");
  const css = readWeb("styles.css");
  const js = readWeb("dashboard.js");
  assert.match(css, /#101a26/i);
  assert.match(css, /#162330/i);
  assert.match(css, /#60dfcd/i);
  assert.match(css, /data-theme="light"/);
  assert.match(css, /IBM Plex Sans Arabic/);
  for (const label of ["نظرة عامة", "الخادم", "التخزين وPostgreSQL", "الرسوم التاريخية", "أداء التطبيق", "المكاتب المتصلة", "المهام الخلفية", "النسخ والاستعادة", "الإصدارات والنشر", "التنبيهات والحوادث"]) {
    assert.match(dashboard, new RegExp(label));
  }
  for (const id of ["theme-button", "zone-button", "priority-filter-issues", "priority-filter-all", "priorities-log", "storage-gauge", "metric-response", "metric-errors", "metric-uptime", "section-server", "section-database", "section-charts", "section-performance", "section-offices", "section-jobs", "section-backup", "section-releases", "section-events", "offices-log", "incidents-log", "jobs-log", "storage-trend-log", "releases-log", "chart-window", "chart-metric", "chart-plot", "office-filter-issues", "office-filter-all", "incident-status-filter", "incident-component-filter", "incident-duration-filter"]) {
    assert.match(dashboard, new RegExp("id=\"" + id + "\""));
  }
  assert.match(js, /\/monitor\/details/);
  assert.match(js, /\/monitor\/performance/);
  assert.match(js, /\/monitor\/offices/);
  assert.match(js, /\/monitor\/incidents/);
  assert.match(js, /\/monitor\/recovery/);
  assert.match(js, /\/monitor\/jobs/);
  assert.match(js, /\/monitor\/releases/);
  assert.match(js, /\/monitor\/history\?minutes=60/);
});

test("details, performance, and history interpreters keep real values and drop invalid ones", () => {
  const details = dashboardApi.interpretDetails(detailsSample(), NOW);
  assert.equal(details.cpuPercent, 42.5);
  assert.equal(dashboardApi.formatBytes(details.dbSizeBytes), "2 غيغابايت");
  assert.equal(details.dbBlocked.blocked, false);
  assert.equal(details.dbLastAutovacuumUtc.utc, "2026-12-12 10:00:00 UTC");
  assert.equal(dashboardApi.interpretDetails(detailsSample({ dbBlocked: true }), NOW).dbBlocked.blocked, true);
  assert.equal(dashboardApi.interpretDetails(detailsSample({ dbBlocked: 3 }), NOW).dbBlocked.count, 3);

  const invalid = dashboardApi.interpretDetails({
    cpuPercent: "high", dbCacheHitPercent: 150, dbBlocked: "yes", jobStatus: 42,
    dbLastAutovacuumUtc: "2026-12-12", backupSizeBytes: -1
  }, NOW);
  assert.equal(invalid.cpuPercent, null);
  assert.equal(invalid.dbCacheHitPercent, null);
  assert.equal(invalid.dbBlocked, null);
  assert.equal(invalid.jobStatus, null);
  assert.equal(invalid.dbLastAutovacuumUtc, null);
  assert.equal(invalid.backupSizeBytes, null);

  const leaked = detailsSample({ studentName: "تلميذ-سري-99" });
  assert.equal(JSON.stringify(dashboardApi.interpretDetails(leaked, NOW)).includes("تلميذ-سري-99"), false);
  assert.equal(dashboardApi.interpretDetails(null, NOW), null);
  assert.equal(dashboardApi.interpretDetails(snapshot(), NOW), null);
  assert.equal(dashboardApi.interpretDetails(detailsSample({ cpuPercent: null, dbSizeBytes: null }), NOW).cpuPercent, null);

  const performance = dashboardApi.interpretPerformance(performanceSample({
    modules: [{ name: "absences", requestCount: 100, errorCount: 0, p95Ms: 30 }, { requestCount: 5 }, "x", null]
  }));
  assert.equal(performance.errorRatePercent, 0.5);
  assert.equal(performance.modules.length, 1);
  assert.equal(performance.modules[0].name, "absences");
  assert.equal(dashboardApi.interpretPerformance(performanceSample({ requestCount: 0, errorCount: 0 })).errorRatePercent, null);
  assert.equal(dashboardApi.interpretPerformance(null), null);
  assert.equal(dashboardApi.interpretPerformance(snapshot()), null);

  const history = dashboardApi.interpretHistory(historySample(), NOW);
  assert.equal(history.pointCount, 2);
  assert.equal(history.events.length, 1);
  assert.equal(history.readinessPercent, 50);
  assert.equal(history.events[0].kind, "database");
  assert.equal(dashboardApi.interpretHistory(null, NOW), null);
  assert.equal(dashboardApi.interpretHistory(snapshot(), NOW), null);
  const emptyHistory = dashboardApi.interpretHistory({ points: [], events: [] }, NOW);
  assert.equal(emptyHistory.pointCount, 0);
  assert.equal(emptyHistory.readinessPercent, null);
});

test("internal readiness excludes unknown probes and never substitutes for external availability", async () => {
  const points = [true, false, null].map((databaseReady, i) => ({
    measuredAtUtc: new Date(+NOW-i*60000).toISOString(), serviceAvailable:true, databaseReady
  }));
  const history = dashboardApi.interpretHistory({points}, NOW);
  assert.equal(history.measuredCount, 2);
  assert.equal(history.readinessPercent, 50);
  for (const [stale, healthOk, status] of [[false,false,"failed"], [true,true,"unknown"], [false,true,"ok"]]) {
    const externalProbes = {measuredAtUtc:NOW.toISOString(), completed:10, healthSuccess:9,
      readySuccess:9, healthOk, readyOk:healthOk, stale};
    const env = bindDashboard(routedFetch({snapshot: snapshot({ measuredAtUtc: NOW.toISOString() }), details:jsonResponse(detailsSample({externalProbes})),
      history:jsonResponse({points,events:[]})}), {charts:true,pulse:true});
    await env.bound;
    const get = env.doc.getElementById;
    assert.equal(get("health-summary").dataset.status, status);
    assert.match(get("pulse-strip").textContent, /1 \/ 2/);
    assert.equal(get("external-state").textContent.includes("9 من 10"), !stale);
  }
});

test("priorities are sorted failed, caution, stale, unknown and are not duplicated", () => {
  const view = dashboardApi.interpretSnapshot(snapshot({
    databaseReady: false,
    responseMs: null,
    storageUsedPercent: 90,
    errorCount: 2,
    externalBackup: { status: "failed", measuredAtUtc: "2026-12-12T02:25:00.000Z" },
    restoreDrill: { status: "stale", measuredAtUtc: "2026-09-04T07:00:00.000Z" }
  }), NOW);
  const details = dashboardApi.interpretDetails(detailsSample({ dbBlocked: 2, jobStatus: "failed" }), NOW);
  const priorities = dashboardApi.buildPriorities(view, { details, performance: dashboardApi.interpretPerformance(performanceSample({ timeoutCount: 4 })) });
  const ids = priorities.map((item) => item.id);
  assert.equal(new Set(ids).size, ids.length);
  assert.ok(ids.indexOf("evidence-external") < ids.indexOf("reading-database"));
  assert.ok(ids.indexOf("reading-database") < ids.indexOf("reading-errors"));
  assert.ok(ids.indexOf("reading-errors") < ids.indexOf("evidence-restore"));
  assert.ok(ids.indexOf("evidence-restore") < ids.indexOf("reading-response"));
  assert.equal(priorities.filter(item => item.status !== "ok" && !item.id.startsWith("source-")).length, 9);
  assert.equal(priorities.filter(item => item.id.startsWith("source-")).length, 6);
  assert.ok(priorities.some((item) => item.id === "source-offices" && item.status === "unknown"));
  assert.ok(priorities.some((item) => item.id === "source-incidents" && item.status === "unknown"));
  assert.equal(priorities.find((item) => item.id === "details-db-blocked").status, "caution");
  assert.equal(priorities.find((item) => item.id === "details-job").status, "failed");

  const serverRows = dashboardApi.buildServerRows(view, null, "unavailable");
  assert.match(serverRows.map((row) => row.value).join(" "), /90٪/);
  assert.match(serverRows.map((row) => row.label).join(" "), /بيانات الخادم التفصيلية/);
  const eventRows = dashboardApi.buildEventsRows(null, "pending");
  assert.equal(eventRows[0].value, "بانتظار القراءة");
});

test("external probes keep freshness and two independent success rates, with no credit for missing checks", () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const probe = { measuredAtUtc: "2026-12-12T02:25:00Z", completed: 250, healthSuccess: 249,
    readySuccess: 240, healthOk: true, readyOk: false, stale: false };
  const details = (fields) => dashboardApi.interpretDetails(detailsSample({ externalProbes: { ...probe, ...fields } }), NOW);
  const rows = dashboardApi.buildServerRows(view, details({}), "ok");
  assert.equal(rows.find(row => row.key === "external-uptime").value, "99.60٪");
  assert.equal(rows.find(row => row.key === "external-ready").value, "96.00٪");
  assert.equal(details({}).external.status, "failed");
  assert.equal(details({ stale: true }).external.status, "stale");
  assert.equal(details({ completed: 0 }).external, null);
  assert.equal(details({ readySuccess: 251 }).external, null);
  assert.equal(dashboardApi.buildPriorities(view, { details: details({}) }).filter(row => row.id === "external-probe").length, 1);
});

test("open office connections, conflicts, cancellations and timeouts remain separate counters", () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const perf = dashboardApi.interpretPerformance(performanceSample({
    officeConnections: 4, conflictCount: 3, cancelledCount: 2, timeoutCount: 1
  }));
  const rows = dashboardApi.buildPerformanceRows(view, perf, "ok");
  for (const [key, value] of Object.entries({ offices: "4", conflicts: "3", cancelled: "2", "perf-timeouts": "1" })) {
    assert.equal(rows.find(row => row.key === key).value, value);
  }
});

test("extras load lazily after the snapshot and fill server, database, performance, backup, and events", async () => {
  const calls = [];
  const env = bindDashboard(routedFetch({}, calls));
  await env.bound;
  assert.equal(calls[0].url, "/monitor/snapshot");
  assert.deepEqual(calls.slice(1).map((call) => call.url), ["/monitor/details", "/monitor/performance", "/monitor/offices", "/monitor/incidents", "/monitor/recovery", "/monitor/jobs", "/monitor/releases", "/monitor/history?minutes=60"]);
  assert.match(env.doc.getElementById("metric-response").textContent, /12\.5 مللي ثانية/);
  assert.match(env.doc.getElementById("metric-uptime").textContent, /04:00:00/);
  assert.match(env.doc.getElementById("storage-gauge").textContent, /40٪/);
  assert.match(env.doc.getElementById("server-log").textContent, /42\.5٪/);
  assert.match(env.doc.getElementById("server-log").textContent, /3 غيغابايت \/ 8 غيغابايت/);
  assert.match(env.doc.getElementById("database-log").textContent, /2 غيغابايت/);
  assert.match(env.doc.getElementById("database-log").textContent, /12 \/ 100/);
  assert.match(env.doc.getElementById("database-log").textContent, /99\.5٪/);
  assert.match(env.doc.getElementById("performance-log").textContent, /2400/);
  assert.match(env.doc.getElementById("performance-log").textContent, /0\.5٪/);
  assert.match(env.doc.getElementById("performance-log").textContent, /absences/);
  assert.match(env.doc.getElementById("performance-log").textContent, /P95 30 مللي ثانية/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /1 غيغابايت/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /قالب المؤقت/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /14 يوم/);
  assert.match(env.doc.getElementById("jobs-log").textContent, /نجحت آخر دورة/);
  assert.match(env.doc.getElementById("jobs-log").textContent, /في الانتظار/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /دقيقتين/);
  assert.match(env.doc.getElementById("events-log").textContent, /50٪/);
  assert.match(env.doc.getElementById("events-log").textContent, /قاعدة البيانات/);
  assert.match(env.doc.getElementById("events-log").textContent, /failed/);
  assert.match(env.doc.getElementById("incidents-log").textContent, /280 من 288/);
  assert.match(env.doc.getElementById("incidents-log").textContent, /متعافية/);
  assert.match(env.doc.getElementById("incidents-log").textContent, /قبلت القناة/);
  assert.match(env.doc.getElementById("offices-log").textContent, /الجلسات النشطة/);
  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.equal(env.doc.getElementById("priority-filter-issues").textContent, "للمراجعة 0");
  assert.match(env.doc.getElementById("priorities-log").textContent, /لا شيء يحتاج إلى مراجعة/);
});

test("unavailable or rejected extras never break the snapshot, but unauthorized extras return to login", async () => {
  const missing = bindDashboard(routedFetch({
    details: http(404, { headers: { "content-type": "application/json" }, json: {} }),
    performance: Promise.reject(new Error("offline")),
    history: http(500, { headers: { "content-type": "application/json" }, json: {} })
  }));
  await missing.bound;
  assert.match(missing.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.equal(missing.location.assigned, "");
  assert.match(missing.doc.getElementById("server-log").textContent, /غير متوفر/);
  assert.match(missing.doc.getElementById("events-log").textContent, /غير متوفر/);
  assert.match(missing.doc.getElementById("incidents-log").textContent, /280 من 288/);
  assert.equal(missing.location.assigned, "");

  const deniedCalls = [];
  const deniedFetch = (url) => {
    deniedCalls.push(url);
    if (url === "/monitor/snapshot") return Promise.resolve(jsonResponse(snapshot()));
    if (url === "/monitor/details") return Promise.resolve(http(401));
    return Promise.resolve(http(404));
  };
  const denied = bindDashboard(deniedFetch);
  await denied.bound;
  assert.equal(denied.location.assigned, "/monitor/login");
  assert.equal(denied.doc.getElementById("readings-log").textContent, "");
  assert.ok(deniedCalls.includes("/monitor/details"));
});

test("priority filter, theme, zone, and section navigation keep state across controls", async () => {
  const env = bindDashboard(routedFetch({
    snapshot: snapshot({
      databaseReady: false,
      storageUsedPercent: 90,
      errorCount: 2,
      externalBackup: { status: "failed", measuredAtUtc: "2026-12-12T02:25:00.000Z" }
    }),
    details: jsonResponse(detailsSample({ dbBlocked: 2 }))
  }));
  await env.bound;
  const priorities = env.doc.getElementById("priorities-log");
  assert.match(env.doc.getElementById("priority-filter-issues").textContent, /للمراجعة 5/);
  assert.match(env.doc.getElementById("priority-filter-all").textContent, /الكل 9/);
  assert.ok(priorities.textContent.indexOf("النسخة الخارجية") < priorities.textContent.indexOf("جاهزية قاعدة البيانات"));
  assert.ok(priorities.textContent.indexOf("جاهزية قاعدة البيانات") < priorities.textContent.indexOf("التخزين المستخدم"));
  assert.doesNotMatch(priorities.textContent, /توافر الخدمة/);

  await dispatch(env.doc.getElementById("priority-filter-all"), "click");
  assert.equal(env.doc.getElementById("priority-filter-all").attrs["aria-pressed"], "true");
  assert.equal(env.doc.getElementById("priority-filter-issues").attrs["aria-pressed"], "false");
  assert.match(priorities.textContent, /توافر الخدمة/);
  await dispatch(env.doc.getElementById("priority-filter-issues"), "click");
  assert.doesNotMatch(priorities.textContent, /توافر الخدمة/);

  await dispatch(env.doc.getElementById("theme-button"), "click");
  assert.equal(env.doc.documentElement.dataset.theme, "light");
  assert.match(env.doc.getElementById("theme-button").textContent, /فاتح/);
  assert.equal(env.doc.getElementById("theme-button").attrs["aria-pressed"], "true");
  await dispatch(env.doc.getElementById("theme-button"), "click");
  assert.equal(env.doc.documentElement.dataset.theme, "dark");

  await dispatch(env.doc.getElementById("zone-button"), "click");
  assert.equal(env.doc.getElementById("zone-button").textContent, "الدار البيضاء");
  assert.equal(env.doc.getElementById("zone-button").attrs["aria-pressed"], "true");
  assert.match(env.doc.getElementById("measured-at").textContent, /UTC/);
  assert.match(env.doc.getElementById("measured-at").textContent, /بتوقيت الدار البيضاء/);
  await dispatch(env.doc.getElementById("zone-button"), "click");
  assert.equal(env.doc.getElementById("zone-button").textContent, "UTC");

  await dispatch(env.doc.getElementById("section-button-server"), "click");
  assert.equal(env.doc.getElementById("section-server").hidden, false);
  assert.equal(env.doc.getElementById("section-overview").hidden, true);
  assert.equal(env.doc.getElementById("section-button-server").attrs["aria-pressed"], "true");
  await dispatch(env.doc.getElementById("section-button-overview"), "click");
  assert.equal(env.doc.getElementById("section-overview").hidden, false);
  assert.equal(env.doc.getElementById("section-server").hidden, true);
});

test("offices interpreter separates unknown presence from zero and drops invalid versions and screens", () => {
  const offices = dashboardApi.interpretOffices(officesSample({
    versions: [{ version: "x1", count: 2 }, { version: "1.0.0", count: -1 }, { version: "1.0.0", count: 2 }],
    screens: [
      { screen: "Grades", confirmed: 5, unconfirmed: 2, conflicts: 1, failed: 1, saveP95Ms: 300, changes: 4, syncP95Ms: null, editingP95Ms: 120 },
      { screen: "DailyAbsences", confirmed: "3", unconfirmed: 0, conflicts: 0, failed: 0, saveP95Ms: 1, changes: 0, syncP95Ms: 1, editingP95Ms: 1 },
      { person: "تلميذ-سري-99" }
    ]
  }), NOW);
  assert.equal(offices.activeOffices, 2);
  assert.equal(offices.activeSessions, 3);
  assert.equal(offices.versions.length, 1);
  assert.equal(offices.versions[0].version, "1.0.0");
  assert.equal(offices.versions[0].count, 2);
  assert.equal(offices.screens.length, 1);
  assert.equal(offices.screens[0].screen, "Grades");
  assert.equal(offices.screens[0].syncP95Ms, null);
  assert.equal(JSON.stringify(offices).includes("تلميذ-سري-99"), false);
  assert.equal(dashboardApi.interpretOffices(null, NOW), null);
  assert.equal(dashboardApi.interpretOffices(snapshot(), NOW), null);
  assert.equal(dashboardApi.interpretOffices(officesSample({ measuredAtUtc: "2026-12-12" }), NOW), null);

  const unknown = dashboardApi.interpretOffices(officesSample({
    activeOffices: null, activeSessions: null, peakOffices: null,
    rejectedVersions: null, reconnections: null, versions: [], screens: []
  }), NOW);
  const unknownRows = dashboardApi.buildOfficeRows(unknown, null, "ok");
  assert.equal(unknownRows.find((row) => row.key === "offices-active").value, "غير متوفر");
  assert.equal(unknownRows.find((row) => row.key === "offices-active").status, "unknown");

  const perf = dashboardApi.interpretPerformance(performanceSample({ officeConnections: 4 }));
  const withIssues = dashboardApi.interpretOffices(officesSample({
    rejectedVersions: 2,
    screens: [{ screen: "Grades", confirmed: 5, unconfirmed: 2, conflicts: 1, failed: 1, saveP95Ms: 300, changes: 4, syncP95Ms: null, editingP95Ms: 120 }]
  }), NOW);
  const rows = dashboardApi.buildOfficeRows(withIssues, perf, "ok");
  assert.equal(rows.find((row) => row.key === "offices-connections-now").value, "4");
  assert.match(rows.find((row) => row.key === "offices-connections-now").note, /لا يساوي/);
  assert.equal(rows.find((row) => row.key === "offices-rejected").status, "caution");
  const screenRow = rows.find((row) => row.key === "office-screen-Grades");
  assert.equal(screenRow.status, "failed");
  assert.match(screenRow.label, /شاشة النقط/);
  assert.match(screenRow.note, /P95 تأكيد الحفظ 300 مللي ثانية/);
  assert.match(screenRow.note, /P95 انتظار التحرير 120 مللي ثانية/);
  assert.doesNotMatch(screenRow.note, /P95 المزامنة/);
  assert.equal(dashboardApi.buildOfficeRows(null, null, "unavailable")[0].value, "غير متوفر");
});

test("waiting preserves a failed purge, zero failures stay neutral, and review survives refresh", async () => {
  const source = jobsSample();
  source.purge = { ...source.purge, status: "waiting", lastOutcome: "failed" };
  source.officeQueue.blocked = 1;
  const jobs = dashboardApi.interpretJobs(source, NOW);
  const rows = dashboardApi.buildJobRows(jobs, "ok");
  assert.equal(rows.find(row => row.key === "jobs-purge").status, "failed");
  assert.equal(rows.find(row => row.key === "jobs-queue-uncertain").status, "plain");
  const env = bindDashboard(routedFetch({ jobs: jsonResponse(source) }));
  await env.bound;
  const byId = id => env.doc.getElementById(id);
  assert.match(byId("priorities-log").textContent, /فشلت آخر دورة/);
  assert.match(byId("priorities-log").textContent, /ملفات محجوبة/);
  await dispatch(byId("section-button-jobs"), "click");
  await dispatch(byId("jobs-filter-issues"), "click");
  await dispatch(byId("refresh-button"), "click");
  assert.equal(byId("jobs-filter-issues").attrs["aria-pressed"], "true");
  assert.match(byId("jobs-log").textContent, /فشلت آخر دورة/);
  assert.doesNotMatch(byId("jobs-log").textContent, /بانتظار المراجعة|غير مؤكد/);
  await dispatch(byId("jobs-filter-all"), "click");
  assert.match(byId("jobs-log").textContent, /بانتظار المراجعة/);
  const backup = byId("backup-extra-log");
  assert.match(backup.textContent, /2026-12-13 02:15:00 UTC/);
  assert.doesNotMatch(backup.textContent, /يسبق ساعة الجهاز/);
  await dispatch(byId("zone-button"), "click");
  assert.doesNotMatch(backup.textContent, /2026-12-13 02:15:00 UTC/);
});

test("failed supplemental reads remain independent and require a valid technical session", async () => {
  const env = bindDashboard(routedFetch({ jobs: http(503), recovery: http(404) }));
  await env.bound;
  assert.match(env.doc.getElementById("jobs-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("backup-extra-log").textContent, /1 غيغابايت/);
  for (const field of ["jobs", "recovery"]) {
    const denied = bindDashboard(routedFetch({ [field]: http(401) }));
    await denied.bound;
    assert.equal(denied.location.assigned, "/monitor/login");
  }
});

test("recovery and jobs interpreters keep drill, targets, purge outcome, and queue states separate", () => {
  const recovery = dashboardApi.interpretRecovery(recoverySample(), NOW);
  assert.equal(recovery.retentionDays, 14);
  assert.equal(recovery.encryption, "age");
  assert.equal(recovery.scheduleSource, "timer-template");
  assert.equal(recovery.dataAgeBasis, "snapshot");
  assert.equal(recovery.drill.rpoSeconds, 7200);
  assert.equal(recovery.drill.rpoMet, true);
  assert.equal(recovery.drill.rtoMet, true);
  assert.equal(dashboardApi.interpretRecovery(null, NOW), null);
  const unmatched = dashboardApi.interpretRecovery(recoverySample({ policyMeasuredAtUtc: NOW.toISOString() }), NOW);
  assert.equal(unmatched.retentionDays, null);
  assert.equal(unmatched.encryption, null);
  assert.ok(unmatched.lastExternalSuccessUtc);
  const lateCopy = { ...recoverySample().drill, verifiedAtUtc: "2026-12-11T04:01:00Z" };
  assert.equal(dashboardApi.interpretRecovery(recoverySample({ drill: lateCopy }), NOW), null);
  assert.equal(dashboardApi.interpretRecovery(recoverySample({ drill: { measuredAtUtc: "2026-12-11" } }), NOW), null);

  const noTarget = dashboardApi.interpretRecovery(recoverySample({
    rpoTargetHours: null, rtoTargetMinutes: null, rpoExceeded: null,
    drill: { ...recoverySample().drill, rpoTargetHours: null, rtoTargetMinutes: null, rpoMet: null, rtoMet: null }
  }), NOW);
  assert.equal(noTarget.rpoTargetHours, null);
  assert.equal(noTarget.drill.rpoMet, null);
  const noTargetRows = dashboardApi.buildBackupExtraRows(null, "ok", noTarget);
  assert.match(noTargetRows.find((row) => row.key === "backup-data-age").note, /لا هدف RPO/);
  assert.match(noTargetRows.find((row) => row.key === "drill-rto").note, /نجاح العمل في المكتبين/);

  const jobs = dashboardApi.interpretJobs(jobsSample({
    purge: { ...jobsSample().purge, status: "partial", lastOutcome: "partial", attempts: 2, fileDeleteFailureCount: 1 },
    officeQueue: { ...jobsSample().officeQueue, uncertain: 1 }
  }), NOW);
  assert.equal(jobs.purge.status, "partial");
  assert.equal(jobs.purge.lastOutcome, "partial");
  assert.equal(jobs.officeQueue.pending, 3);
  assert.equal(jobs.officeQueue.uncertain, 1);
  assert.equal(dashboardApi.interpretJobs(null, NOW), null);
  assert.equal(dashboardApi.interpretJobs(jobsSample({ purge: { status: "exploded" } }), NOW), null);

  const jobRows = dashboardApi.buildJobRows(jobs, "ok");
  assert.equal(jobRows.find((row) => row.key === "jobs-purge").status, "caution");
  assert.match(jobRows.find((row) => row.key === "jobs-purge-counts").value, /حُذف 7 من 10/);
  assert.equal(jobRows.find((row) => row.key === "jobs-queue-pending").value, "3");
  assert.equal(jobRows.find((row) => row.key === "jobs-queue-uncertain").status, "failed");

  const unknownPurge = dashboardApi.interpretJobs(jobsSample({
    purge: { status: "unknown", lastOutcome: null, attempts: 0 }, officeQueue: null
  }), NOW);
  const unknownRows = dashboardApi.buildJobRows(unknownPurge, "ok");
  assert.equal(unknownRows.find((row) => row.key === "jobs-purge").status, "unknown");
  assert.match(unknownRows.find((row) => row.key === "jobs-purge").note, /غياب قياس وليس خمولًا/);
  assert.equal(unknownRows.find((row) => row.key === "jobs-office-queue").value, "غير متوفر");
  assert.equal(dashboardApi.buildJobRows(null, "unavailable")[0].value, "غير متوفر");

  const snapshotView = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const missedDrill = dashboardApi.interpretRecovery(recoverySample({
    drill: { ...recoverySample().drill, rpoMet: false }
  }), NOW);
  const priorities = dashboardApi.buildPriorities(snapshotView, { recovery: missedDrill, jobs });
  assert.ok(priorities.some((item) => item.id === "recovery-drill"));
  assert.ok(priorities.some((item) => item.id === "jobs-purge"));
  assert.ok(priorities.some((item) => item.id === "jobs-office-queue"));
});

test("history details, storage forecast gates, chart summary, and releases stay honest", () => {
  const history = dashboardApi.interpretHistory(historySample(), NOW);
  const first = history.points[0];
  assert.equal(first.cpuPercent, 12.5);
  assert.equal(first.dbSizeBytes, 2000);
  assert.equal(first.diskUsedBytes, 300);
  assert.equal(first.networkReceiveBytesPerSecond, 50);
  assert.equal(first.httpP95Ms, 44);
  assert.equal(history.points[1].cpuPercent, null);

  const cpuSummary = dashboardApi.buildChartSummary(history, "cpuPercent");
  assert.equal(cpuSummary.count, 1);
  assert.equal(cpuSummary.last, 12.5);
  const readySummary = dashboardApi.buildChartSummary(history, "databaseReady");
  assert.equal(readySummary.count, 2);
  assert.equal(readySummary.min, 0);
  assert.equal(readySummary.max, 1);
  assert.equal(dashboardApi.buildChartSummary(history, "unknownMetric"), null);

  function diskPoint(at, used, total = 10000, dbSize = 1000) {
    return {
      measuredAtUtc: at, serviceAvailable: true, databaseReady: true, responseMs: 10,
      storageUsedPercent: null, errorCount: 0, startedAtUtc: "2026-12-10T00:00:00.000Z",
      diskFreeBytes: total - used, diskTotalBytes: total, dbSizeBytes: dbSize
    };
  }
  const diskSeries = (shrinking) => dashboardApi.interpretHistory({
    sampleIntervalSeconds: 3600,
    maxPoints: 2000,
    points: Array.from({length: 49}, (_, i) => {
      const time = new Date(Date.parse("2026-12-10T12:00:00Z") + i * 3600000).toISOString();
      const used = 1000 + Math.round(1000 * (shrinking ? 48 - i : i) / 24);
      return diskPoint(time, used, 10000, used);
    }),
    events: []
  }, NOW);
  const trend = diskSeries(false);
  const trendRows = dashboardApi.buildStorageTrendRows(trend, null, "ok", undefined, Date.parse("2026-12-12T12:00:00.000Z"));
  assert.match(trendRows.find((row) => row.key === "storage-current").value, /متاح من/);
  assert.equal(trendRows.find((row) => row.key === "storage-db-growth").value, "+2 كيلوبايت · +1000 بايت/يوم");
  // 1000 bytes/day growth, 7000 free -> exactly 7 days.
  assert.match(trendRows.find((row) => row.key === "storage-forecast").value, /7 يوم/);

  const shortTrend = dashboardApi.interpretHistory({
    points: [diskPoint("2026-12-12T11:00:00.000Z", 1000), diskPoint("2026-12-12T12:00:00.000Z", 2000)],
    events: []
  }, NOW);
  const shortRows = dashboardApi.buildStorageTrendRows(shortTrend, null, "ok", undefined, Date.parse("2026-12-12T12:00:00.000Z"));
  assert.equal(shortRows.find((row) => row.key === "storage-forecast").value, "غير متوفر");
  assert.match(shortRows.find((row) => row.key === "storage-forecast").note, /ثلاث عينات/);

  const shrinking = diskSeries(true);
  const shrinkingRows = dashboardApi.buildStorageTrendRows(shrinking, null, "ok", undefined, Date.parse("2026-12-12T12:00:00.000Z"));
  assert.match(shrinkingRows.find((row) => row.key === "storage-forecast").note, /تناقصت/);
  assert.equal(dashboardApi.buildStorageTrendRows(null, null, "unavailable")[0].value, "غير متوفر");

  const releases = dashboardApi.interpretReleases(releasesSample(), NOW);
  assert.equal(releases.serverVersion, "1.2.3.0");
  assert.equal(releases.events.length, 2);
  assert.equal(dashboardApi.interpretReleases(releasesSample({ events: null }), NOW).events, null);
  assert.equal(dashboardApi.interpretReleases(releasesSample({ events: [{ atUtc: "bad" }] }), NOW), null);
  assert.equal(dashboardApi.interpretReleases(null, NOW), null);
  const releaseRows = dashboardApi.buildReleaseRows(releases, dashboardApi.interpretOffices(officesSample(), NOW), "ok");
  assert.equal(releaseRows.find((row) => row.key === "release-server-version").value, "1.2.3.0");
  assert.match(releaseRows.find((row) => row.key === "release-event-0").value, /تأكدت/);
  const noEvidenceRows = dashboardApi.buildReleaseRows(
    dashboardApi.interpretReleases(releasesSample({ events: null }), NOW), null, "ok");
  assert.equal(noEvidenceRows.find((row) => row.key === "release-history").value, "غير متوفر");
});

test("incidents interpreter keeps coverage honest, drops invalid incidents, and filters by status component and duration", () => {
  const recovered = {
    incident: "service", stage: "healthz,readyz", reason: "unreachable", severity: "failure",
    openedAtUtc: "2026-12-12T10:00:00.000Z", lastSeenAtUtc: "2026-12-12T10:06:00.000Z",
    recoveredAtUtc: "2026-12-12T10:06:00.000Z", ackedAtUtc: null, delivery: "accepted",
    attempts: 2, lastAttemptAtUtc: "2026-12-12T10:06:00.000Z", notice: "recovery"
  };
  const openDatabase = {
    incident: "database", stage: "", reason: "not-ready", severity: "warning",
    openedAtUtc: "2026-12-12T08:00:00.000Z", lastSeenAtUtc: "2026-12-12T09:30:00.000Z",
    recoveredAtUtc: null, ackedAtUtc: "2026-12-12T09:40:00.000Z", delivery: "failed",
    attempts: 3, lastAttemptAtUtc: "2026-12-12T09:30:00.000Z", notice: "repeat", person: "تلميذ-سري-99"
  };
  const view = dashboardApi.interpretIncidents(incidentsSample({
    incidents: [openDatabase, recovered, { ...recovered, severity: "critical" }, { ...recovered, attempts: undefined }]
  }), NOW);
  assert.equal(view.completed, 280);
  assert.equal(view.expected, 288);
  assert.equal(view.stale, false);
  assert.equal(view.incidents.length, 2);
  assert.equal(view.incidents[0].status, "open");
  assert.equal(view.incidents[1].status, "recovered");
  assert.equal(JSON.stringify(view).includes("تلميذ-سري-99"), false);

  const rows = dashboardApi.buildIncidentRows(view, "ok");
  const coverage = rows.find((row) => row.key === "incidents-coverage");
  assert.equal(coverage.value, "280 من 288 فحصا متوقعا تقريبا");
  assert.match(coverage.note, /97\.2٪/);
  assert.match(coverage.note, /أطول فاصل بين القياسات 15 دقيقة/);
  const databaseRow = rows.find((row) => row.label.includes("قاعدة البيانات") && row.value.includes("جارية"));
  assert.match(databaseRow.value, /أقرت محليا/);
  assert.match(databaseRow.note, /المدة التقديرية ساعة و30 دقيقة/);
  assert.match(databaseRow.note, /فشل الإرسال/);
  const serviceRow = rows.find((row) => row.label.includes("الخدمة") && row.value === "متعافية");
  assert.match(serviceRow.note, /المدة التقديرية 6 دقائق/);
  assert.match(serviceRow.note, /قبلت القناة/);
  assert.match(serviceRow.note, /لا يضمن وصول/);

  const openOnly = dashboardApi.buildIncidentRows(view, "ok", { status: "open" });
  assert.ok(openOnly.some((row) => row.label.includes("قاعدة البيانات")));
  assert.equal(openOnly.some((row) => row.label.includes("الخدمة")), false);
  const databaseOnly = dashboardApi.buildIncidentRows(view, "ok", { component: "database" });
  assert.equal(databaseOnly.some((row) => row.label.includes("الخدمة")), false);
  const overHour = dashboardApi.buildIncidentRows(view, "ok", { duration: "over-hour" });
  assert.ok(overHour.some((row) => row.label.includes("قاعدة البيانات")));
  assert.equal(overHour.some((row) => row.label.includes("الخدمة")), false);
  const underHour = dashboardApi.buildIncidentRows(view, "ok", { duration: "under-hour" });
  assert.ok(underHour.some((row) => row.label.includes("الخدمة")));

  const staleView = dashboardApi.interpretIncidents(incidentsSample({
    stale: true, coverageAvailable: false, truncated: true, expected: null, longestGapSeconds: null
  }), NOW);
  const staleRows = dashboardApi.buildIncidentRows(staleView, "ok");
  assert.equal(staleRows.find((row) => row.key === "incidents-summary-state").value, "قديم");
  assert.equal(staleRows.find((row) => row.key === "incidents-summary-state").status, "stale");
  assert.equal(staleRows.find((row) => row.key === "incidents-coverage").status, "unknown");
  assert.equal(staleRows.find((row) => row.key === "incidents-truncated").status, "caution");

  const emptyRows = dashboardApi.buildIncidentRows(dashboardApi.interpretIncidents(incidentsSample({ incidents: [] }), NOW), "ok");
  assert.equal(emptyRows.find((row) => row.key === "incidents-none").value, "لا حوادث");
  assert.equal(emptyRows.find((row) => row.key === "incidents-none").status, "ok");
  assert.equal(dashboardApi.interpretIncidents(null, NOW), null);
  assert.equal(dashboardApi.interpretIncidents(snapshot(), NOW), null);
  assert.equal(dashboardApi.interpretIncidents(incidentsSample({ schema: 2 }), NOW), null);
  assert.equal(dashboardApi.interpretIncidents(incidentsSample({ coverageAvailable: "yes" }), NOW), null);
  assert.equal(dashboardApi.buildIncidentRows(null, "unavailable")[0].value, "غير متوفر");
});

test("office and incident priorities are deduplicated against the external probe", () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const probe = { measuredAtUtc: "2026-12-12T02:25:00Z", completed: 250, healthSuccess: 249,
    readySuccess: 240, healthOk: true, readyOk: false, stale: false };
  const details = dashboardApi.interpretDetails(detailsSample({ externalProbes: probe }), NOW);
  const offices = dashboardApi.interpretOffices(officesSample({
    rejectedVersions: 2,
    screens: [{ screen: "DailyAbsences", confirmed: 3, unconfirmed: 1, conflicts: 0, failed: 0, saveP95Ms: 200, changes: 3, syncP95Ms: 500, editingP95Ms: null }]
  }), NOW);
  const incidents = dashboardApi.interpretIncidents(incidentsSample({
    incidents: [{
      incident: "service", stage: "healthz", reason: "unreachable", severity: "failure",
      openedAtUtc: "2026-12-12T11:00:00.000Z", lastSeenAtUtc: "2026-12-12T12:00:00.000Z",
      recoveredAtUtc: null, ackedAtUtc: null, delivery: "pending", attempts: 1,
      lastAttemptAtUtc: null, notice: "failure"
    }]
  }), NOW);
  const priorities = dashboardApi.buildPriorities(view, { details, offices, incidents });
  const ids = priorities.map((item) => item.id);
  assert.equal(new Set(ids).size, ids.length);
  assert.equal(ids.includes("external-probe"), false);
  assert.equal(priorities.filter((item) => item.id.startsWith("incident-")).length, 1);
  assert.equal(priorities.find((item) => item.id.startsWith("incident-")).status, "failed");
  assert.equal(priorities.find((item) => item.id === "office-rejected-versions").status, "caution");
  assert.equal(priorities.find((item) => item.id === "office-screen-DailyAbsences").status, "caution");
  const withoutIncidents = dashboardApi.buildPriorities(view, { details, offices });
  assert.ok(withoutIncidents.some((item) => item.id === "external-probe"));
});

test("recovery delivery failures stay visible and stale incidents never mask newer probes", () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const details = dashboardApi.interpretDetails(detailsSample({ externalProbes: {
    measuredAtUtc: "2026-12-12T11:55:00Z", completed: 1, healthSuccess: 0, readySuccess: 0,
    healthOk: false, readyOk: false, stale: false
  }}), NOW);
  const sample = incidentsSample();
  const failed = { ...sample.incidents[0], incident: "backup-external", stage: "external-copy",
    reason: "status-failed", delivery: "failed", notice: "recovery" };
  const incidents = dashboardApi.interpretIncidents({ ...sample, incidents: [failed] }, NOW);
  const priorities = dashboardApi.buildPriorities(view, { details, incidents });
  assert.ok(priorities.some(item => item.label.includes("فشل الإرسال") && item.name.includes("النسخة الخارجية")));
  const stale = dashboardApi.interpretIncidents({ ...sample, stale: true,
    incidents: [{ ...sample.incidents[0], recoveredAtUtc: null }] }, NOW);
  assert.ok(dashboardApi.buildPriorities(view, { details, incidents: stale }).some(item => item.id === "external-probe"));
});

test("office and incident sections render and keep their filters and navigation", async () => {
  const env = bindDashboard(routedFetch({}, []));
  await env.bound;
  assert.match(env.doc.getElementById("offices-log").textContent, /مكاتب أبلغت مؤخرا/);
  await dispatch(env.doc.getElementById("office-filter-issues"), "click");
  assert.match(env.doc.getElementById("offices-log").textContent, /لا شيء للمراجعة/);
  await dispatch(env.doc.getElementById("office-filter-all"), "click");
  assert.equal(env.doc.getElementById("priority-filter-issues").attrs["aria-pressed"], "true");
  assert.match(env.doc.getElementById("offices-log").textContent, /مكاتب أبلغت مؤخرا/);
  assert.match(env.doc.getElementById("offices-log").textContent, /إصدار التطبيق 1\.2\.0/);
  assert.match(env.doc.getElementById("offices-log").textContent, /شاشة الغياب اليومي/);

  const component = env.doc.getElementById("incident-component-filter");
  assert.ok(component.children.some((child) => child.value === "service"));
  component.value = "service";
  await dispatch(component, "change");
  await dispatch(env.doc.getElementById("refresh-button"), "click");
  assert.equal(component.value, "service");
  assert.match(env.doc.getElementById("incidents-log").textContent, /متعافية/);

  const status = env.doc.getElementById("incident-status-filter");
  status.value = "open";
  await dispatch(status, "change");
  assert.match(env.doc.getElementById("incidents-log").textContent, /لا مطابق/);
  status.value = "all";
  await dispatch(status, "change");
  const duration = env.doc.getElementById("incident-duration-filter");
  duration.value = "under-hour";
  await dispatch(duration, "change");
  assert.match(env.doc.getElementById("incidents-log").textContent, /متعافية/);
  duration.value = "over-hour";
  await dispatch(duration, "change");
  assert.match(env.doc.getElementById("incidents-log").textContent, /لا مطابق/);

  await dispatch(env.doc.getElementById("section-button-offices"), "click");
  assert.equal(env.doc.getElementById("section-offices").hidden, false);
  assert.equal(env.doc.getElementById("section-overview").hidden, true);
  assert.equal(env.doc.getElementById("section-button-offices").attrs["aria-pressed"], "true");
});

test("unavailable offices and incidents readings are explicit and do not break the snapshot", async () => {
  const env = bindDashboard(routedFetch({
    offices: http(404, { headers: { "content-type": "application/json" }, json: {} }),
    incidents: jsonResponse(null)
  }));
  await env.bound;
  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.match(env.doc.getElementById("offices-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("incidents-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("incidents-summary").textContent, /غير متوفر/);
  assert.equal(env.location.assigned, "");
});

test("chart preserves isolated points, separates gaps and restarts, and synchronizes periods", async () => {
  const calls = [];
  const times = [0, 1, 2, 3, 12, 13, 14];
  const points = times.map((minute, index) => ({
    measuredAtUtc: new Date(NOW.getTime() - (15 - minute) * 60000).toISOString(),
    startedAtUtc: index < 5 ? "2026-12-12T10:00:00Z" : "2026-12-12T12:27:30Z",
    serviceAvailable: true, responseMs: index === 2 ? null : index + 1,
    cpuPercent: index === 0 ? 14 : null, storageUsedPercent: 15
  }));
  const env = bindDashboard(routedFetch({ snapshot: snapshot({ measuredAtUtc: NOW.toISOString() }), history: jsonResponse({points, events: []}) }, calls), { charts: true });
  await env.bound;
  const get = env.doc.getElementById;
  await dispatch(get("section-button-charts"), "click");
  const line = () => get("chart-plot").children[0].children[1].attrs.d;
  assert.equal((line().match(/M/g) || []).length, 4);
  assert.equal((line().match(/L/g) || []).length, 2);
  assert.equal(get("chart-index").max, "5");
  get("chart-index").value = "0";
  get("chart-index").oninput();
  assert.match(get("chart-reading").textContent, /12:15:00 UTC/);
  get("chart-metric").value = "cpuPercent";
  await dispatch(get("chart-metric"), "change");
  assert.match(line(), /h0\.01/);
  assert.match(get("chart-stats").textContent, /14/);
  assert.equal(get("chart-index").disabled, true);
  get("storage-window").value = "10080";
  await dispatch(get("storage-window"), "change");
  assert.equal(get("chart-window").value, "10080");
  assert.equal(get("history-window").value, "10080");
  assert.ok(calls.some(call => call.url === "/monitor/history?minutes=10080"));
  get("chart-window").value = "43200";
  await dispatch(get("chart-window"), "change");
  assert.equal(get("storage-window").value, "43200");
  assert.ok(calls.some(call => call.url === "/monitor/history?minutes=43200"));
  get("chart-metric").value = "dbSizeBytes";
  await dispatch(get("chart-metric"), "change");
  assert.equal(get("chart-inspector").hidden, true);
  assert.equal(get("chart-plot").children.length, 0);
});

test("forecast rejects old, resized and sparse disks and does not infer disk usage from database growth", () => {
  const points = Array.from({length: 25}, (_, i) => ({
    measuredAtUtc: new Date(NOW.getTime() - (24 - i) * 3600000).toISOString(),
    serviceAvailable: true, diskFreeBytes: 9400 - 100 * i, diskTotalBytes: 10000,
    dbSizeBytes: 5000 - i
  }));
  const forecast = (data, now = NOW, details = null) => {
    const history = dashboardApi.interpretHistory({points:data, events:[], sampleIntervalSeconds:3600}, NOW);
    const rows = dashboardApi.buildStorageTrendRows(history, details, "ok", undefined, now.getTime());
    return rows.find(row => row.key === "storage-forecast").value;
  };
  assert.match(forecast(points), /2.9/);
  assert.equal(forecast(points, new Date(NOW.getTime() + 4 * 3600000)), "غير متوفر");
  assert.equal(forecast(points.filter((_, i) => i < 10 || i > 18)), "غير متوفر");
  assert.equal(forecast(points, NOW, {diskTotalBytes: 20000, diskFreeBytes: 15000}), "غير متوفر");
  assert.equal(forecast(points.map(p => ({...p, diskFreeBytes: 5000}))), "غير متوفر");
  assert.equal(forecast(points.map((p,i) => i === 4 ? {...p, diskTotalBytes:15000} : p)), "غير متوفر");
});

test("latest failed release is actionable and release authorization is independent", async () => {
  const failed = releasesSample();
  failed.events[0].outcome = "recovery-required";
  const env = bindDashboard(routedFetch({ releases: jsonResponse(failed) }));
  await env.bound;
  assert.match(env.doc.getElementById("priorities-log").textContent, /آخر تبديل/);
  assert.match(env.doc.getElementById("releases-log").textContent, /الحالة غير مؤكدة/);
  const denied = bindDashboard(routedFetch({ releases: http(403) }));
  await denied.bound;
  assert.equal(denied.location.assigned, "/monitor/login");
});

test("pending and unavailable supplemental sources show partial coverage while the healthy snapshot stays", async () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const okStates = { details: "ok", performance: "ok", offices: "ok", incidents: "ok", recovery: "ok", jobs: "ok", releases: "ok", history: "ok" };
  const pending = dashboardApi.buildPriorities(view, {},
    { ...okStates, offices: "pending", incidents: "pending" });
  assert.equal(pending.find((item) => item.id === "source-offices").label, "بانتظار القراءة");
  assert.equal(pending.find((item) => item.id === "source-offices").status, "unknown");
  assert.equal(pending.find((item) => item.id === "source-incidents").label, "بانتظار القراءة");
  const unavailable = dashboardApi.buildPriorities(view, {},
    { ...okStates, offices: "unavailable", incidents: "unavailable" });
  assert.equal(unavailable.find((item) => item.id === "source-offices").label, "غير متوفر");
  assert.equal(unavailable.find((item) => item.id === "source-incidents").label, "غير متوفر");

  const env = bindDashboard(routedFetch({
    offices: http(404, { headers: { "content-type": "application/json" }, json: {} }),
    incidents: jsonResponse(null)
  }), { charts: true });
  await env.bound;
  // The core snapshot remains readable and healthy on its own terms...
  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.equal(env.doc.getElementById("status-sentence").dataset.tone, "clear");
  // ...but the overview must not claim there is nothing to review.
  assert.match(env.doc.getElementById("priorities-log").textContent, /المكاتب المتصلة/);
  assert.match(env.doc.getElementById("priorities-log").textContent, /الحوادث المستقل/);
  assert.doesNotMatch(env.doc.getElementById("priorities-log").textContent, /لا شيء يحتاج إلى مراجعة/);
  assert.match(env.doc.getElementById("priority-filter-issues").textContent, /للمراجعة [1-9]/);
  assert.match(env.doc.getElementById("issue-total").textContent, /تغطية جزئية/);
});

test("history states distinguish disabled, unavailable with a safe type, empty, and ok", async () => {
  const disabled = dashboardApi.interpretHistory({ state: "disabled", points: [], events: [] }, NOW);
  assert.equal(disabled.state, "disabled");
  const disabledRows = dashboardApi.buildEventsRows(disabled, "ok");
  assert.equal(disabledRows[0].value, "غير مفعّل");
  assert.match(disabledRows[0].note, /غير مفعّل في إعدادات الخادم/);

  const unavailable = dashboardApi.interpretHistory({ state: "unavailable", errorType: "NpgsqlException", points: [], events: [] }, NOW);
  assert.equal(unavailable.state, "unavailable");
  assert.equal(unavailable.errorType, "NpgsqlException");
  const unavailableRows = dashboardApi.buildEventsRows(unavailable, "ok");
  assert.equal(unavailableRows[0].value, "غير متوفر");
  assert.match(unavailableRows[0].note, /NpgsqlException/);

  const evil = dashboardApi.interpretHistory({ state: "unavailable", errorType: "x; DROP TABLE", points: [], events: [] }, NOW);
  assert.equal(evil.errorType, null);

  const empty = dashboardApi.interpretHistory({ state: "empty", points: [], events: [] }, NOW);
  assert.equal(empty.state, "empty");
  assert.equal(dashboardApi.buildEventsRows(empty, "ok")[0].value, "لا نقاط");
  assert.equal(dashboardApi.interpretHistory(historySample(), NOW).state, "ok");
  assert.equal(dashboardApi.interpretHistory({ points: [], events: [] }, NOW).state, "empty");

  const disabledEnv = bindDashboard(routedFetch({
    history: jsonResponse({ state: "disabled", points: [], events: [] })
  }), { charts: true });
  await disabledEnv.bound;
  assert.match(disabledEnv.doc.getElementById("events-log").textContent, /غير مفعّل/);
  assert.match(disabledEnv.doc.getElementById("chart-stats").textContent, /غير مفعّل/);

  const unavailableEnv = bindDashboard(routedFetch({
    history: jsonResponse({ state: "unavailable", errorType: "NpgsqlException", points: [], events: [] })
  }), { charts: true });
  await unavailableEnv.bound;
  assert.match(unavailableEnv.doc.getElementById("issue-total").textContent, /تغطية جزئية/);
  assert.match(unavailableEnv.doc.getElementById("priorities-log").textContent, /التاريخ الداخلي/);
  assert.match(unavailableEnv.doc.getElementById("events-log").textContent, /NpgsqlException/);
  assert.match(unavailableEnv.doc.getElementById("chart-stats").textContent, /غير متوفر/);
  assert.match(unavailableEnv.doc.getElementById("storage-trend-log").textContent, /NpgsqlException/);
});

test("approximate percentiles are labelled and the 60 second overflow is never an exact reading", async () => {
  assert.equal(dashboardApi.formatApproxMs(60000), "60 ثانية فأكثر");
  assert.equal(dashboardApi.formatApproxMs(90000), "60 ثانية فأكثر");
  assert.match(dashboardApi.formatApproxMs(42), /42 مللي ثانية تقريبًا/);

  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const performance = dashboardApi.interpretPerformance(performanceSample({
    p50Ms: 8, p95Ms: 60000, p99Ms: 70000,
    modules: [{ name: "absences", requestCount: 10, errorCount: 0, p95Ms: 65000 }]
  }));
  const rows = dashboardApi.buildPerformanceRows(view, performance, "ok");
  assert.equal(rows.find((row) => row.key === "perf-p95").value, "60 ثانية فأكثر");
  assert.match(rows.find((row) => row.key === "perf-p95").label, /تقديري/);
  assert.equal(rows.find((row) => row.key === "perf-p99").value, "60 ثانية فأكثر");
  assert.match(rows.find((row) => row.key === "module-absences").note, /60 ثانية فأكثر/);

  const offices = dashboardApi.interpretOffices(officesSample({
    screens: [{ screen: "Grades", confirmed: 5, unconfirmed: 0, conflicts: 0, failed: 0, saveP95Ms: 60000, changes: 4, syncP95Ms: null, editingP95Ms: 120 }]
  }), NOW);
  const officeRows = dashboardApi.buildOfficeRows(offices, null, "ok");
  const screenRow = officeRows.find((row) => row.key === "office-screen-Grades");
  assert.match(screenRow.note, /P95 تأكيد الحفظ 60 ثانية فأكثر/);
  assert.doesNotMatch(screenRow.note, /60000/);

  const point = { measuredAtUtc: "2026-12-12T12:00:00.000Z", serviceAvailable: true, databaseReady: true, responseMs: 10, storageUsedPercent: 40, errorCount: 0, startedAtUtc: "2026-12-12T08:00:00.000Z", httpP95Ms: 60000 };
  const env = bindDashboard(routedFetch({ history: jsonResponse({ points: [point], events: [] }) }), { charts: true });
  await env.bound;
  const get = env.doc.getElementById;
  get("chart-metric").value = "httpP95Ms";
  await dispatch(get("chart-metric"), "change");
  assert.match(get("chart-stats").textContent, /60 ثانية فأكثر/);
  assert.doesNotMatch(get("chart-stats").textContent, /60000/);
  assert.match(get("chart-reading").textContent, /60 ثانية فأكثر/);
});

test("paused auto-refresh and a failed refresh drop frozen relative phrases but keep absolute times", async () => {
  const paused = bindDashboard(routedFetch({}), { auto: false });
  await paused.bound;
  const pausedMeasured = paused.doc.getElementById("measured-at");
  assert.match(pausedMeasured.textContent, /2026-12-12 12:00:00 UTC/);
  assert.doesNotMatch(pausedMeasured.textContent, /قبل/);
  assert.doesNotMatch(paused.doc.getElementById("offices-log").textContent, /قبل دقيقة/);
  assert.doesNotMatch(paused.doc.getElementById("evidence-log").textContent, /قبل/);

  const running = bindDashboard(routedFetch({}));
  await running.bound;
  assert.match(running.doc.getElementById("measured-at").textContent, /قبل 30 دقيقة/);

  const base = routedFetch({});
  let failSnapshot = false;
  const env = bindDashboard((url, options) =>
    failSnapshot && url === "/monitor/snapshot" ? Promise.reject(new Error("offline")) : base(url, options));
  await env.bound;
  assert.match(env.doc.getElementById("measured-at").textContent, /قبل 30 دقيقة/);
  failSnapshot = true;
  await dispatch(env.doc.getElementById("refresh-button"), "click");
  assert.equal(env.doc.getElementById("status-sentence").dataset.tone, "blocked");
  assert.match(env.doc.getElementById("measured-at").textContent, /2026-12-12 12:00:00 UTC/);
  assert.doesNotMatch(env.doc.getElementById("measured-at").textContent, /قبل/);
  assert.doesNotMatch(env.doc.getElementById("evidence-log").textContent, /قبل/);
  await dispatch(env.doc.getElementById("zone-button"), "click");
  assert.match(env.doc.getElementById("status-sentence").textContent, /بتوقيت الدار البيضاء/);
  assert.equal(env.doc.getElementById("status-sentence").dataset.tone, "blocked");
});

test("Casablanca toggle applies to server, database, backup, and chart timestamps", async () => {
  const env = bindDashboard(routedFetch({}), { charts: true });
  await env.bound;
  const get = env.doc.getElementById;
  assert.match(get("server-log").textContent, /2026-12-12 08:00:00 UTC/);
  await dispatch(get("zone-button"), "click");
  assert.doesNotMatch(get("server-log").textContent, /2026-12-12 08:00:00 UTC/);
  assert.match(get("server-log").textContent, /بتوقيت الدار البيضاء/);
  assert.match(get("database-log").textContent, /بتوقيت الدار البيضاء/);
  assert.doesNotMatch(get("database-log").textContent, /2026-12-12 10:00:00 UTC/);
  assert.match(get("backup-extra-log").textContent, /بتوقيت الدار البيضاء/);
  assert.match(get("chart-plot").textContent, /بتوقيت الدار البيضاء/);
  assert.match(get("measured-at").textContent, /بتوقيت الدار البيضاء/);
});

test("one supplemental response repaints only its own sections", async () => {
  const tick = () => new Promise((resolve) => setImmediate(resolve));
  let resolveJobs;
  let resolveReleases;
  const jobsGate = new Promise((resolve) => { resolveJobs = resolve; });
  const releasesGate = new Promise((resolve) => { resolveReleases = resolve; });
  const base = routedFetch({});
  const env = bindDashboard((url, options) => {
    if (url === "/monitor/jobs") return jobsGate;
    if (url === "/monitor/releases") return releasesGate;
    return base(url, options);
  });
  await tick();
  await tick();
  assert.match(env.doc.getElementById("server-log").textContent, /42\.5٪/);
  const jobsLog = env.doc.getElementById("jobs-log");
  const pendingJobsNode = jobsLog.children[0];
  assert.ok(pendingJobsNode);
  assert.match(pendingJobsNode.textContent, /بانتظار القراءة/);
  resolveReleases(jsonResponse(releasesSample()));
  await tick();
  await tick();
  assert.match(env.doc.getElementById("releases-log").textContent, /1\.2\.3\.0/);
  assert.equal(jobsLog.children[0], pendingJobsNode);
  resolveJobs(jsonResponse(jobsSample()));
  await env.bound;
  assert.match(jobsLog.textContent, /نجحت آخر دورة/);
  assert.notEqual(jobsLog.children[0], pendingJobsNode);
});

test("the purge outcome reading is shared by the priorities queue and the job rows", () => {
  const view = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const okStates = { details: "ok", performance: "ok", offices: "ok", incidents: "ok", recovery: "ok", jobs: "ok", releases: "ok", history: "ok" };
  const waitingFailed = dashboardApi.interpretJobs(jobsSample({
    purge: { ...jobsSample().purge, status: "waiting", lastOutcome: "failed" }
  }), NOW);
  assert.equal(dashboardApi.buildJobRows(waitingFailed, "ok").find((row) => row.key === "jobs-purge").status, "failed");
  const failedPriorities = dashboardApi.buildPriorities(view, { jobs: waitingFailed }, okStates);
  assert.equal(failedPriorities.find((item) => item.id === "jobs-purge").status, "failed");

  const waitingPartial = dashboardApi.interpretJobs(jobsSample({
    purge: { ...jobsSample().purge, status: "waiting", lastOutcome: "partial" }
  }), NOW);
  assert.equal(dashboardApi.buildJobRows(waitingPartial, "ok").find((row) => row.key === "jobs-purge").status, "caution");
  const partialPriorities = dashboardApi.buildPriorities(view, { jobs: waitingPartial }, okStates);
  assert.equal(partialPriorities.find((item) => item.id === "jobs-purge").status, "caution");
});

test("late server details replace the historical disk reading without rebuilding the chart", async () => {
  let deliverDetails;
  const details = new Promise(resolve => { deliverDetails = resolve; });
  const env = bindDashboard(routedFetch({ details }), { charts: true });
  const get = env.doc.getElementById;
  await new Promise(resolve => setImmediate(resolve));
  const chart = get("chart-plot").children[0];
  assert.ok(chart);
  assert.match(get("storage-trend-log").textContent, /آخر عينة محفوظة/);
  deliverDetails(jsonResponse(detailsSample()));
  await env.bound;
  assert.match(get("storage-trend-log").textContent, /قرص البيانات الآن/);
  assert.equal(get("chart-plot").children[0], chart);
});

test("insights interpreter keeps unavailable distinct from empty and drops invalid or leaked fields", () => {
  const view = dashboardApi.interpretInsights(insightsSample());
  assert.equal(view.queries[0].queryId, "101");
  assert.equal(view.queries[0].calls, 2500);
  assert.equal(view.tables[0].table, "students");
  assert.equal(view.locks[0].waitMs, 2500);
  assert.equal(view.transactions[0].idle, true);
  assert.equal(view.apm.windowMinutes, 60);
  assert.equal(view.apm.modules[0].dbMs, 4000);
  assert.equal(view.plans[0].name, "grade-sheet");

  const split = dashboardApi.interpretInsights({
    queries: null, tables: [], locks: null, transactions: [], apm: null, plans: []
  });
  assert.equal(split.queries, null);
  assert.equal(Array.isArray(split.tables), true);
  assert.equal(split.tables.length, 0);
  assert.equal(split.locks, null);
  assert.equal(Array.isArray(split.transactions), true);
  assert.equal(split.transactions.length, 0);
  assert.equal(split.apm, null);
  assert.equal(Array.isArray(split.plans), true);
  assert.equal(split.plans.length, 0);
  assert.equal(dashboardApi.interpretInsights({ queries: [] }).tables, null);
  assert.equal(dashboardApi.interpretInsights({ apm: { windowMinutes: 60, modules: [] } }).apm.modules.length, 0);

  const messy = dashboardApi.interpretInsights({
    queries: [
      { queryId: "101", calls: 10, totalMs: 100, meanMs: 10, maxMs: 20, queryText: "SELECT * FROM students", person: "تلميذ-سري-99" },
      { queryId: "abc", calls: 1, totalMs: 1, meanMs: 1, maxMs: 1 },
      { queryId: "202", calls: "10", totalMs: 1, meanMs: 1, maxMs: 1 },
      "x", null
    ],
    tables: [
      { table: "students; DROP TABLE students", seqScans: 1, indexScans: 0, seqRows: 1 },
      { table: "bad-name", seqScans: 1, indexScans: 0, seqRows: 1 },
      { table: "public.grades", seqScans: 2, indexScans: 3, seqRows: 4 }
    ],
    locks: [
      { waitingPid: 41, blockingPid: 17, waitMs: null },
      { waitingPid: 1, blockingPid: 2, waitMs: "soon" },
      { waitingPid: -1, blockingPid: 2, waitMs: 5 }
    ],
    transactions: [
      { pid: 55, ageMs: 40000, idle: true },
      { pid: 56, ageMs: 40000, idle: "yes" }
    ],
    apm: { windowMinutes: 60, modules: [
      { name: "grades", requests: null, commands: 5, dbMs: null, requestMs: 100 },
      { requests: 1, commands: 1, dbMs: 1, requestMs: 1 }
    ]},
    plans: [
      { name: "ok-plan", seqScans: 1, indexScans: 0, totalCost: 42.5 },
      { name: "bad-plan", seqScans: 1, indexScans: 0, totalCost: -1 }
    ]
  });
  assert.equal(messy.queries.length, 1);
  assert.equal(messy.tables.length, 1);
  assert.equal(messy.tables[0].table, "public.grades");
  assert.equal(messy.locks.length, 1);
  assert.equal(messy.locks[0].waitMs, null);
  assert.equal(messy.transactions.length, 1);
  assert.equal(messy.apm.modules.length, 1);
  assert.equal(messy.apm.modules[0].requests, null);
  assert.equal(messy.plans.length, 1);
  const serialized = JSON.stringify(messy);
  assert.equal(serialized.includes("تلميذ-سري-99"), false);
  assert.equal(serialized.includes("SELECT"), false);
  assert.equal(serialized.includes("DROP"), false);

  const negative = { queryId: "-9223372036854775808", calls: 1, totalMs: 1, meanMs: 1, maxMs: 1 };
  assert.equal(dashboardApi.interpretInsights({ queries: [negative] }).queries[0].queryId, negative.queryId);
  assert.equal(dashboardApi.interpretInsights({ queries: [{ queryId: "x" }] }).queries, null);
  const many = dashboardApi.interpretInsights({
    queries: Array.from({ length: 12 }, (_, i) => ({ queryId: String(100 + i), calls: 1, totalMs: 1, meanMs: 1, maxMs: 1 }))
  });
  assert.equal(many.queries.length, 10);
  assert.equal(dashboardApi.interpretInsights(null), null);
  assert.equal(dashboardApi.interpretInsights({}), null);
  assert.equal(dashboardApi.interpretInsights(snapshot()), null);
});

test("insights rows state units and limits, advise only on evidence, and never fake zero for missing", () => {
  assert.equal(dashboardApi.buildInsightsRows(null, "pending")[0].value, "بانتظار القراءة");
  assert.match(dashboardApi.buildInsightsRows(null, "pending")[0].note, /فتح قسم التخزين/);
  assert.equal(dashboardApi.buildInsightsRows(null, "unavailable")[0].value, "غير متوفر");

  const rows = dashboardApi.buildInsightsRows(dashboardApi.interpretInsights(insightsSample()), "ok");
  const byKey = (key) => rows.find((row) => row.key === key);
  assert.match(byKey("insights-limits").note, /تراكمية منذ آخر إعادة ضبط/);
  assert.match(byKey("insights-limits").note, /لقطة حالية/);
  assert.match(byKey("insights-limits").note, /النافذة المبلّغة/);
  assert.equal(byKey("insights-query-101").value, "12500 مللي ثانية");
  assert.match(byKey("insights-query-101").note, /الأعلى زمنًا تراكميًا/);
  assert.match(byKey("insights-query-101").note, /مكالمات 2500/);
  assert.match(byKey("insights-query-101").note, /دون نص الاستعلام/);
  assert.doesNotMatch(byKey("insights-query-202").note, /الأعلى زمنًا/);
  assert.equal(byKey("insights-table-students").value, "مسح متسلسل 900");
  assert.match(byKey("insights-table-students").note, /لا يثبت الحاجة إلى فهرس/);
  assert.doesNotMatch(byKey("insights-table-students").note, /كل الوصول المبلّغ لهذا الجدول متسلسل/);
  assert.match(byKey("insights-table-grades").note, /كل الوصول المبلّغ لهذا الجدول متسلسل/);
  assert.equal(byKey("insights-lock-0").status, "caution");
  assert.match(byKey("insights-lock-0").label, /تنتظر عملية 17/);
  assert.match(byKey("insights-lock-0").note, /دون نص استعلام أو هوية جلسة/);
  assert.match(byKey("insights-transaction-0").value, /خاملة/);
  assert.match(byKey("insights-transaction-0").note, /خاملة أقدم من 30 ثانية/);
  assert.match(byKey("insights-transaction-1").note, /غير خاملة أقدم من 30 ثانية/);
  assert.equal(byKey("insights-apm-window").value, "60 دقيقة");
  assert.match(byKey("insights-apm-window").note, /لا يُقاس زمن الشبكة بشكل منفصل/);
  assert.equal(byKey("insights-apm-grades").status, "caution");
  assert.match(byKey("insights-apm-grades").note, /نصف زمن الطلبات على الأقل/);
  assert.equal(byKey("insights-apm-absences").status, "plain");
  assert.doesNotMatch(byKey("insights-apm-absences").note, /نصف زمن الطلبات على الأقل/);
  assert.equal(byKey("insights-plan-0").value, "تكلفة 28700.5");
  assert.match(byKey("insights-plan-0").note, /لا يكفي وحده لإثبات الحاجة إلى فهرس/);
  assert.doesNotMatch(byKey("insights-plan-1").note, /تتضمن مسحًا متسلسلًا/);

  const noWait = dashboardApi.buildInsightsRows(dashboardApi.interpretInsights({
    locks: [{ waitingPid: 41, blockingPid: 17, waitMs: null }]
  }), "ok");
  assert.equal(noWait.find((row) => row.key === "insights-lock-0").value, "مدة الانتظار غير متوفرة");

  const missing = dashboardApi.buildInsightsRows(dashboardApi.interpretInsights({
    queries: null, tables: null, locks: null, transactions: null, apm: null, plans: null
  }), "ok");
  for (const key of ["insights-queries", "insights-tables", "insights-locks", "insights-transactions", "insights-apm", "insights-plans"]) {
    assert.equal(missing.find((row) => row.key === key).value, "غير متوفر", key);
    assert.equal(missing.find((row) => row.key === key).status, "unknown", key);
  }
  assert.equal(missing.some((row) => /^0( |$| مللي)/.test(row.value)), false);

  const empty = dashboardApi.buildInsightsRows(dashboardApi.interpretInsights({
    queries: [], tables: [], locks: [], transactions: [],
    apm: { windowMinutes: 60, modules: [] }, plans: []
  }), "ok");
  const emptyByKey = (key) => empty.find((row) => row.key === key);
  assert.equal(emptyByKey("insights-queries").value, "لا بيانات");
  assert.equal(emptyByKey("insights-tables").value, "لا بيانات");
  assert.equal(emptyByKey("insights-locks").value, "لا انتظار حالي");
  assert.equal(emptyByKey("insights-locks").status, "ok");
  assert.equal(emptyByKey("insights-transactions").value, "لا معاملات قديمة مبلغة");
  assert.equal(emptyByKey("insights-apm-modules").value, "لا وحدات مبلغة");
  assert.equal(emptyByKey("insights-plans").value, "لا خطط مبلغة");

  const snapshotView = dashboardApi.interpretSnapshot(snapshot(), NOW);
  const priorities = dashboardApi.buildPriorities(snapshotView, {
    insights: dashboardApi.interpretInsights(insightsSample())
  });
  assert.equal(priorities.find((item) => item.id === "insights-locks").status, "caution");
  assert.match(priorities.find((item) => item.id === "insights-transactions").note, /منها 1 خاملة/);
  const emptyPriorities = dashboardApi.buildPriorities(snapshotView, {
    insights: dashboardApi.interpretInsights({ locks: [], transactions: [] })
  });
  assert.equal(emptyPriorities.some((item) => item.id.startsWith("insights-")), false);
  assert.equal(dashboardApi.buildPriorities(snapshotView, {}).some((item) => item.id.startsWith("insights-")), false);
});

test("insights load lazily only while the database section is open and stay independent of the snapshot", async () => {
  const html = readWeb("dashboard.html");
  const css = readWeb("styles.css");
  const js = readWeb("dashboard.js");
  assert.match(html, /id="insights-heading"/);
  assert.match(html, /id="insights-log"/);
  assert.ok(html.indexOf('id="section-database"') < html.indexOf('id="insights-log"'));
  assert.ok(html.indexOf('id="insights-log"') < html.indexOf('id="section-charts"'));
  assert.match(html, /تراكمية منذ آخر إعادة ضبط لإحصاءات PostgreSQL/);
  assert.match(html, /غياب القياس لا صفرًا/);
  assert.match(html, /المسح المتسلسل وحده لا يثبت الحاجة إلى فهرس/);
  assert.match(js, /\/monitor\/insights/);
  assert.match(css, /\.insights-heading/);
  assert.match(css, /\.insights-log/);

  const calls = [];
  const env = bindDashboard(routedFetch({}, calls));
  await env.bound;
  const insightsCalls = () => calls.filter((call) => call.url === "/monitor/insights");
  assert.equal(insightsCalls().length, 0);
  assert.match(env.doc.getElementById("insights-log").textContent, /بانتظار القراءة/);

  await dispatch(env.doc.getElementById("section-button-database"), "click");
  assert.equal(insightsCalls().length, 1);
  assert.equal(insightsCalls()[0].options.method, "GET");
  assert.equal(insightsCalls()[0].options.credentials, "same-origin");
  assert.equal(insightsCalls()[0].options.cache, "no-store");
  assert.equal(env.doc.getElementById("section-database").hidden, false);
  const log = env.doc.getElementById("insights-log").textContent;
  assert.match(log, /استعلام 101/);
  assert.match(log, /12500 مللي ثانية/);
  assert.match(log, /جدول students/);
  assert.match(log, /مسح متسلسل 900/);
  assert.match(log, /تنتظر عملية 17/);
  assert.match(log, /خاملة/);
  assert.match(log, /وحدة النقط/);
  assert.match(log, /متوسط الأوامر لكل طلب/);
  assert.match(log, /خطة grade-sheet/);
  assert.match(log, /28700\.5/);
  assert.match(env.doc.getElementById("priorities-log").textContent, /انتظار أقفال PostgreSQL/);
  const filter = env.doc.getElementById("insights-filter");
  filter.value = "locks";
  await dispatch(filter, "change");
  const filtered = env.doc.getElementById("insights-log").textContent;
  assert.match(filtered, /تنتظر عملية 17/);
  assert.match(filtered, /خاملة/);
  assert.doesNotMatch(filtered, /جدول students|استعلام 101|وحدة النقط/);
  assert.equal(insightsCalls().length, 1);

  await dispatch(env.doc.getElementById("refresh-button"), "click");
  assert.equal(insightsCalls().length, 2);

  await dispatch(env.doc.getElementById("section-button-overview"), "click");
  await dispatch(env.doc.getElementById("refresh-button"), "click");
  assert.equal(insightsCalls().length, 2);

  await dispatch(env.doc.getElementById("section-button-database"), "click");
  assert.equal(insightsCalls().length, 3);
  assert.equal(pageText(env.doc).includes("تلميذ-سري-99"), false);
});

test("a missing insights endpoint is explicit, and an unauthorized one returns to login", async () => {
  const missing = bindDashboard(routedFetch({
    insights: http(404, { headers: { "content-type": "application/json" }, json: {} })
  }));
  await missing.bound;
  await dispatch(missing.doc.getElementById("section-button-database"), "click");
  assert.match(missing.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.match(missing.doc.getElementById("insights-log").textContent, /غير متوفر/);
  assert.doesNotMatch(missing.doc.getElementById("priorities-log").textContent, /انتظار أقفال PostgreSQL/);
  assert.equal(missing.location.assigned, "");

  const denied = bindDashboard(routedFetch({ insights: http(401) }));
  await denied.bound;
  await dispatch(denied.doc.getElementById("section-button-database"), "click");
  assert.equal(denied.location.assigned, "/monitor/login");
  assert.equal(denied.doc.getElementById("insights-log").textContent, "");
  assert.equal(denied.doc.getElementById("readings-log").textContent, "");
});

test("login page locks dark semantic tokens and supports forced-colors without light-mode contrast washout", () => {
  const login = readWeb("login.html");
  const css = readWeb("styles.css");

  assert.match(login, /<meta name="color-scheme" content="dark">/);
  assert.match(login, /<meta name="theme-color" content="#071722">/);
  assert.match(login, /class="access-signals"[^>]*role="list"/);
  const listItems = login.match(/<span\s+role="listitem">/g) || [];
  assert.equal(listItems.length, 3);

  const blockMatch = css.match(/\.page-login\s*\{[\s\S]*?\}/);
  assert.ok(blockMatch, "missing .page-login rule");
  const block = blockMatch[0];
  assert.match(block, /color-scheme:\s*dark/);
  for (const token of ["--ground:", "--surface:", "--ink:", "--muted:", "--line:", "--line-strong:", "--accent:", "--accent-strong:", "--on-accent:", "--focus:", "--failed:", "--failed-wash:", "--scroll:"]) {
    assert.ok(block.includes(token), `missing ${token} in .page-login`);
  }

  assert.match(css, /\.page-login\s+input\[type="text"\],\s*\.page-login\s+input\[type="password"\]\s*\{[\s\S]*?border-color:\s*#527e94/);
  assert.match(css, /\.page-login\s+input\[aria-invalid="true"\]\s*\{[\s\S]*?color:\s*#f4fbff/);
  assert.match(css, /\.page-login\s+\.button\.primary:hover:not\(:disabled\)/);
  assert.match(css, /\.page-login\s+\.button\.primary:disabled/);
  assert.match(css, /@media\s*\(forced-colors:\s*active\)[\s\S]*?\.page-login\s+\.button\.primary:disabled/);
  assert.match(css, /@media\s*\(forced-colors:\s*active\)[\s\S]*?\.access-signals\s+i/);
});

test("styles.css elevates skip link, preserves chart-index and coarse touch targets, and keeps desktop pulse-menu visible without open attribute", () => {
  const css = readWeb("styles.css");
  const dash = readWeb("dashboard.html");

  assert.match(css, /\.skip\s*\{[\s\S]*?position:\s*fixed[\s\S]*?z-index:\s*20/);
  assert.match(css, /#chart-index\s*\{[^}]*min-height:\s*28px/);

  assert.match(dash, /<details class="pulse-menu">/);
  assert.doesNotMatch(dash, /<details class="pulse-menu"\s+open\b/);
  assert.match(readWeb("pulse-shell.css"), /@media\s*\(width\s*>\s*62rem\)[\s\S]*?\.pulse-menu::details-content[\s\S]*?content-visibility:\s*visible/);
});

test("dashboard.html updates theme-color, fixes ARIA landmarks/labels, and uses RTL logout/bidi attributes while keeping all IDs", () => {
  const dash = readWeb("dashboard.html");

  assert.match(dash, /<meta name="color-scheme" content="light dark">/);
  assert.match(dash, /<meta name="theme-color" content="#eef2f8" media="\(prefers-color-scheme: light\)">/);
  assert.match(dash, /<meta name="theme-color" content="#0b111c" media="\(prefers-color-scheme: dark\)">/);

  assert.match(dash, /<aside class="pulse-sidebar" aria-label="/);
  assert.match(dash, /<section id="section-overview" aria-label="نظرة عامة">/);
  assert.match(dash, /id="overview-heading"/);
  assert.match(dash, /id="pulse-snapshot"[^>]*role="region"[^>]*aria-label="مؤشرات رئيسية"/);
  assert.doesNotMatch(dash, /id="metric-uptime"[^>]*(?:dir="ltr"|lang="en")[^>]*>بانتظار القراءة/);
  assert.match(dash, /<label class="period" for="history-window">/);
  assert.match(dash, /id="zone-button"[^>]*><span dir="ltr" lang="en">UTC<\/span><\/button>/);
  assert.match(dash, /id="logout-button"[\s\S]*?M15 21h4a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2h-4M8 17l-5-5 5-5M3 12h12/);
});

test("pulse-shell preserves dark/light/pre-JS token authority, compact status, disabled controls, status colors, and Arabic letter-spacing", () => {
  const shell = readWeb("pulse-shell.css");
  const activity = readWeb("pulse-activity.css");

  // CSP invariants on edited CSS files
  for (const css of [shell, activity]) {
    assert.doesNotMatch(css, /@import/i);
    assert.doesNotMatch(css, /https?:\/\//i);
    assert.doesNotMatch(css, /url\s*\(/i);
  }

  // dark & light & pre-JS token authority
  assert.match(shell, /body\.page-dashboard,\s*:root\[data-theme="dark"\]\s+body\.page-dashboard\s*\{[\s\S]*?background-image:\s*none/);
  assert.match(shell, /:root\[data-theme="light"\]\s+body\.page-dashboard,\s*:root:not\(\[data-theme\]\)\s+body\.page-dashboard\s*\{[\s\S]*?--pulse-line:\s*#c7d2e6[\s\S]*?--pulse-accent:\s*#08685d[\s\S]*?--ok:\s*#06674a[\s\S]*?background-image:\s*none/);
  assert.match(shell, /@media\s*\(prefers-color-scheme:\s*dark\)\s*\{\s*:root:not\(\[data-theme\]\)\s+body\.page-dashboard\s*\{[\s\S]*?--line-strong:\s*#556d86[\s\S]*?--failed:\s*#ff9696/);

  // pulse-activity unified purple across dark, light, and pre-JS
  assert.match(activity, /\.pa\s*\{[\s\S]*?--pulse-purple:\s*var\(--secondary,\s*#a694ff\)/);
  assert.match(activity, /:root\[data-theme="light"\]\s+\.pa,\s*:root:not\(\[data-theme\]\)\s+\.pa\s*\{\s*--pulse-purple:\s*#5b54d6;/i);
  assert.match(activity, /@media\s*\(prefers-color-scheme:\s*dark\)\s*\{\s*:root:not\(\[data-theme\]\)\s+\.pa\s*\{\s*--pulse-purple:\s*var\(--secondary,\s*#a694ff\);/);
  assert.doesNotMatch(activity, /#6d4fc2/i);

  // top-row desktop space-between and mobile flex-start
  assert.match(shell, /body\.page-dashboard\s+\.pulse-stage\s+\.top-row\s*\{[\s\S]*?justify-content:\s*space-between/);
  assert.match(shell, /@media\s*\(max-width:\s*62rem\)[\s\S]*?body\.page-dashboard\s+\.pulse-stage\s+\.top-row\s*\{[\s\S]*?justify-content:\s*flex-start/);

  // disabled buttons & auto-refresh unchecked knob contrast
  assert.match(shell, /\.actions [^{]*:disabled\s*\{[^}]*cursor:\s*not-allowed/);
  assert.match(shell, /body\.page-dashboard\s+\.pulse-stage\s+\.actions\s+\.auto\s+input\s*\{\s*background:\s*var\(--line-strong\)/);
  assert.match(shell, /body\.page-dashboard\s+\.pulse-stage\s+\.actions\s+\.auto\s+input:not\(:checked\)::before\s*\{\s*background:\s*var\(--pulse-panel\)/);

  // compact status banner stays visible for attention/outage on Overview while clear stays hidden
  assert.match(shell, /body\.page-dashboard\s+\.pulse-stage\s+\.status\[data-compact="true"\]:is\(\[data-tone="attention"\],\s*\[data-tone="outage"\]\)\s*\{[\s\S]*?position:\s*static[\s\S]*?clip-path:\s*none[\s\S]*?overflow:\s*visible[\s\S]*?width:\s*auto[\s\S]*?height:\s*auto/);
  assert.match(shell, /body\.page-dashboard\s+\.pulse-stage\s+\.status\[data-tone="clear"\]\s*\{[\s\S]*?clip-path:\s*inset\(50%\)/);

  // health summary states, untimed wash, entry values/states, status-indicator, metric-value letter-spacing
  assert.match(shell, /body\.page-dashboard\s+#database-state\[data-status="failed"\]/);
  assert.match(shell, /body\.page-dashboard\s+#external-state\[data-status="failed"\]/);
  assert.match(shell, /body\.page-dashboard\s+#external-state\[data-status="stale"\]/);
  assert.match(shell, /body\.page-dashboard\s+#issue-total\[data-status="failed"\]/);
  assert.match(shell, /body\.page-dashboard\s+\.metric-value\s*\{[\s\S]*?letter-spacing:\s*0/);
  assert.match(shell, /body\.page-dashboard\s+\.log-evidence\s+\.entry\[data-status="ok"\]\[data-untimed="true"\]\s*\{[\s\S]*?background:\s*var\(--stale-wash\)[\s\S]*?border-inline-start:\s*3px solid var\(--stale\)/);
  assert.match(shell, /body\.page-dashboard\s+\.entry\[data-status="failed"\]\s*>\s*\.value/);
  assert.match(shell, /body\.page-dashboard\s+\.status-indicator\[data-status="failed"\]/);
  assert.match(shell, /body\.page-dashboard\s+\.status-indicator\[data-status="ok"\]/);

  // duplicate mobile .evidence-entry rule removed
  const mobile42 = shell.match(/@media\s*\(max-width:\s*42rem\)\s*\{[\s\S]*?\n\}/);
  assert.ok(mobile42, "missing @media (max-width: 42rem) block");
  assert.doesNotMatch(mobile42[0], /grid-template-columns:\s*0\.6rem\s+minmax\(0,\s*1fr\)\s+auto;/);
});

test("pulse-shell print overrides dark/pre-JS tokens to dark ink on white paper for legacy and pulse panels", () => {
  const shell = readWeb("pulse-shell.css");
  const printMatch = shell.match(/@media\s+print\s*\{[\s\S]*$/);
  assert.ok(printMatch, "missing @media print block");
  const printBlock = printMatch[0];

  assert.match(printBlock, /:root\[data-theme="dark"\]\s+body\.page-dashboard/);
  assert.match(printBlock, /:root\[data-theme="light"\]\s+body\.page-dashboard/);
  assert.match(printBlock, /:root:not\(\[data-theme\]\)\s+body\.page-dashboard/);
  assert.match(printBlock, /--pulse-panel:\s*#fff/);
  assert.match(printBlock, /--pulse-text:\s*#000/);
  assert.match(printBlock, /--pulse-muted:\s*#333/);
  assert.match(printBlock, /--pulse-accent:\s*#065249/);
  assert.match(printBlock, /--pulse-purple:\s*#3f38a8/);
  assert.match(printBlock, /--failed:\s*#8f1d2c/);
  assert.match(printBlock, /\.pr-panel/);
  assert.match(printBlock, /\.pa-panel/);
  assert.match(printBlock, /\.pb-panel/);
  assert.match(printBlock, /\.ph-chart/);
  assert.match(printBlock, /color:\s*#000/);
});

test("pulse-shell closes 62rem breakpoint gap, prevents mobile menu focus clipping, and enforces 44px coarse targets on chart-index and fact-note", () => {
  const shell = readWeb("pulse-shell.css");

  assert.doesNotMatch(shell, /min-width:\s*62\.01rem/);
  assert.match(shell, /@media\s*\(width\s*>\s*62rem\)/);
  assert.match(shell, /body\.page-dashboard\s+\.pulse-menu\[open\]\s+\.sections-nav\s*\{[\s\S]*?padding:\s*0\.35rem/);

  const coarseMatch = shell.match(/@media\s*\(pointer:\s*coarse\)\s*\{[\s\S]*?\n\}/);
  assert.ok(coarseMatch, "missing @media (pointer: coarse) block in pulse-shell.css");
  const coarseBlock = coarseMatch[0];
  assert.match(coarseBlock, /body\.page-dashboard\s+\.fact-note\s*>\s*summary/);
  assert.match(coarseBlock, /body\.page-dashboard\s+#chart-index/);
  assert.match(coarseBlock, /min-height:\s*44px/);
});

function findNodes(node, predicate = () => true, out = []) {
  if (!node || typeof node === "string") return out;
  if (predicate(node)) out.push(node);
  for (const child of node.children || []) findNodes(child, predicate, out);
  return out;
}

function nodeClass(node) {
  return String(node?.attrs?.class || node?.className || "");
}

function hasClass(node, token) {
  return nodeClass(node).split(/\s+/).includes(token);
}

test("pulse-activity clamps error-free requests to zero, computes mini fallback rate, and guards negative counts", async () => {
  const env = bindDashboard(routedFetch({
    performance: jsonResponse(performanceSample({ requestCount: 10, errorCount: 15 }))
  }), { charts: true, pulse: true });
  await env.bound;
  const get = env.doc.getElementById;

  // 1. No negative error-free count when errors > requests
  assert.doesNotMatch(get("pulse-performance").textContent, /-\s*5/);
  assert.match(get("pulse-performance").textContent, /دون خطأ.*0/);
  assert.match(get("pulse-performance").textContent, /عدد الأخطاء يتجاوز عدد الطلبات/);

  // 2. Direct renderPulseActivity with errorRatePercent: null and negative values
  const ui = env.doc.defaultView;
  ui.renderPulseActivity({
    performance: { requestCount: 10, errorCount: 15, errorRatePercent: null, p95Ms: 40, inFlight: 1, modules: [] },
    offices: null,
    jobs: null
  });
  assert.match(get("pulse-perf-mini").textContent, /150٪/);
  assert.doesNotMatch(get("pulse-performance").textContent, /-\s*5/);

  ui.renderPulseActivity({
    performance: { requestCount: -3, errorCount: -1, errorRatePercent: null, p50Ms: -5, p95Ms: null, modules: [] },
    offices: { activeOffices: -2, peakOffices: -5, activeSessions: -1 },
    jobs: null
  });
  assert.doesNotMatch(get("pulse-performance").textContent, /-3|-1|-5/);
  assert.match(get("pulse-performance").textContent, /غير متوفر/);
  assert.match(get("pulse-offices").textContent, /غير متوفر/);
});

test("pulse-activity scales large office matrices and overview dots proportionally", async () => {
  const env = bindDashboard(routedFetch({
    offices: jsonResponse(officesSample({ activeOffices: 60, peakOffices: 100 }))
  }), { charts: true, pulse: true });
  await env.bound;
  const get = env.doc.getElementById;

  const officeCells = findNodes(get("pulse-offices")).filter(n => (n.className || "").includes("pa-cell"));
  const onCells = officeCells.filter(n => n.className.includes("is-on"));
  assert.equal(officeCells.length, 60);
  assert.equal(onCells.length, 36);

  const miniDots = findNodes(get("pulse-office-mini")).filter(n => {
    const c = n.className || "";
    return c.includes("pa-dot") && !c.includes("pa-dots");
  });
  const onDots = miniDots.filter(n => n.className.includes("is-on"));
  assert.equal(miniDots.length, 32);
  assert.equal(onDots.length, 19);

  // Edge cases: 1 of 1000 stays >= 1; 999 of 1000 stays <= slots - 1; 0 stays 0; null stays unknown
  const ui = env.doc.defaultView;
  ui.renderPulseActivity({ offices: { activeOffices: 1, peakOffices: 1000 } });
  assert.equal(findNodes(get("pulse-offices")).filter(n => (n.className || "").includes("is-on")).length, 1);
  assert.equal(findNodes(get("pulse-office-mini")).filter(n => (n.className || "").includes("is-on")).length, 1);

  ui.renderPulseActivity({ offices: { activeOffices: 999, peakOffices: 1000 } });
  assert.equal(findNodes(get("pulse-offices")).filter(n => (n.className || "").includes("is-on")).length, 59);
  assert.equal(findNodes(get("pulse-office-mini")).filter(n => (n.className || "").includes("is-on")).length, 31);

  ui.renderPulseActivity({ offices: { activeOffices: 0, peakOffices: 100 } });
  assert.equal(findNodes(get("pulse-offices")).filter(n => (n.className || "").includes("is-on")).length, 0);
  assert.equal(findNodes(get("pulse-office-mini")).filter(n => (n.className || "").includes("is-on")).length, 0);

  ui.renderPulseActivity({ offices: { activeOffices: null, peakOffices: 15 } });
  const dotsBox = findNodes(get("pulse-office-mini")).find(n => (n.className || "").includes("pa-dots"));
  assert.match(dotsBox.getAttribute("aria-label"), /15 مكتبًا/);
  assert.equal(findNodes(get("pulse-office-mini")).filter(n => (n.className || "").includes("is-unknown")).length, 15);
});

test("pulse-activity styles cancelled purge status with warn tag and guards prototype keys", async () => {
  const env = bindDashboard(routedFetch({
    jobs: jsonResponse(jobsSample({ purge: { ...jobsSample().purge, status: "waiting", lastOutcome: "cancelled" } }))
  }), { charts: true, pulse: true });
  await env.bound;

  const tag = findNodes(env.doc.getElementById("pulse-jobs"), n => nodeClass(n).includes("pa-tag"))[0];
  assert.ok(tag);
  assert.match(tag.textContent, /أُلغيت آخر دورة/);
  assert.match(tag.className, /\bpa-tag-warn\b/);
  const iconPath = tag.children[0].children[0].getAttribute("d");
  assert.match(iconPath, /^M12 4L2\.8 19\.5/); // warn icon, not unknown

  // Prototype property names must not leak Object.prototype methods
  const ui = env.doc.defaultView;
  ui.renderPulseActivity({
    jobs: { purge: { status: "waiting", lastOutcome: "toString" }, officeQueue: null }
  });
  const safeTag = findNodes(env.doc.getElementById("pulse-jobs"), n => nodeClass(n).includes("pa-tag"))[0];
  assert.doesNotMatch(safeTag.textContent, /function/);
  assert.match(safeTag.textContent, /بانتظار الدورة التالية/);
});

test("pulse-activity uses valid Arabic spelling, count plurals, and RTL SVG bar segments", async () => {
  const activity = readWeb("pulse-activity.js");
  assert.doesNotMatch(activity, /رسُمت/);
  assert.doesNotMatch(activity, /مكتبا(?![ًتن])/);

  const env = bindDashboard(routedFetch({
    performance: jsonResponse(performanceSample({
      requestCount: 100,
      errorCount: 25,
      p95Ms: 60000,
      modules: [
        { name: "absences", requestCount: 1, errorCount: 0, p95Ms: 10 },
        { name: "grades", requestCount: 2, errorCount: 0, p95Ms: 10 },
        { name: "students", requestCount: 3, errorCount: 0, p95Ms: 10 },
        { name: "timetable", requestCount: 11, errorCount: 0, p95Ms: 10 },
        { name: "imports", requestCount: 101, errorCount: 0, p95Ms: 10 },
        { name: "auth", requestCount: 102, errorCount: 0, p95Ms: 10 }
      ]
    })),
    jobs: jsonResponse(jobsSample({ officeQueue: { ...jobsSample().officeQueue, reportingOffices: 1 } }))
  }), { charts: true, pulse: true });
  await env.bound;

  const get = env.doc.getElementById;
  const perfText = get("pulse-performance").textContent;
  assert.match(perfText, /رُسمت الأشرطة/);
  assert.match(perfText, /طلب واحد/);
  assert.match(perfText, /طلبان/);
  assert.match(perfText, /3 طلبات/);
  assert.match(perfText, /11 طلبًا/);
  assert.match(perfText, /101 طلب/);
  assert.match(perfText, /102 طلب/);

  assert.doesNotMatch(get("pulse-jobs").textContent, /من 1 مكاتب/);
  assert.match(get("pulse-jobs").textContent, /من مكتب يبلّغ/);

  // RTL SVG bar segments fill from right (x + width = 1000) leftward
  const outcomeSvg = findNodes(get("pulse-performance"), n => nodeClass(n).includes("pa-bar-svg"))[0];
  const segRects = outcomeSvg.children.slice(1); // skip background track
  assert.equal(segRects.length, 2);
  assert.equal(segRects[0].getAttribute("class"), "pa-fill-good");
  assert.equal(segRects[0].getAttribute("x"), "250.00");
  assert.equal(segRects[0].getAttribute("width"), "750.00");
  assert.equal(segRects[1].getAttribute("class"), "pa-fill-warn");
  assert.equal(segRects[1].getAttribute("x"), "0.00");
  assert.equal(segRects[1].getAttribute("width"), "250.00");

  const ui = env.doc.defaultView;
  ui.renderPulseActivity({
    jobs: {
      purge: { status: "succeeded", scannedCount: 100, purgedCount: 25 },
      officeQueue: { reportingOffices: 2, pending: 1, committed: 3 }
    }
  });
  assert.match(get("pulse-jobs").textContent, /من مكتبين يبلّغان/);
  const jobSvgs = findNodes(get("pulse-jobs"), n => nodeClass(n).includes("pa-bar-svg"));
  const queueRects = jobSvgs[0].children.slice(1);
  assert.equal(queueRects[0].getAttribute("x"), "750.00");
  assert.equal(queueRects[0].getAttribute("width"), "250.00");
  assert.equal(queueRects[1].getAttribute("x"), "0.00");
  assert.equal(queueRects[1].getAttribute("width"), "750.00");
  const purgeRect = jobSvgs[1].children[1];
  assert.equal(purgeRect.getAttribute("x"), "750.00");
  assert.equal(purgeRect.getAttribute("width"), "250.00");

  for (const [count, expected] of [[3, /من 3 مكاتب تبلّغ/], [11, /من 11 مكتبًا يبلّغ/], [100, /من 100 مكتب يبلّغ/], [101, /من 101 مكتب يبلّغ/], [102, /من 102 مكتب يبلّغ/]]) {
    ui.renderPulseActivity({ jobs: { purge: { status: "unknown" }, officeQueue: { reportingOffices: count } } });
    assert.match(get("pulse-jobs").textContent, expected);
  }
});

test("pulse-recovery.css preserves strict CSP, repairs forced-colors donut/bar fills, and uses RTL-safe logical connector geometry", () => {
  const css = readWeb("pulse-recovery.css");
  assert.doesNotMatch(css, /https?:\/\//i);
  assert.doesNotMatch(css, /@import/i);
  assert.doesNotMatch(css, /url\s*\(/i);

  // forced-colors keeps donut interiors unfilled and bar track distinct
  const fcBlock = css.match(/@media\s*\(forced-colors:\s*active\)\s*\{[\s\S]*$/);
  assert.ok(fcBlock, "missing forced-colors block");
  assert.match(fcBlock[0], /\.pb-donut-track\s*\{[^}]*fill:\s*none/);
  assert.match(fcBlock[0], /\.pb-donut-track\s*\{[^}]*stroke:\s*GrayText/);
  assert.match(fcBlock[0], /\.pb-seg-failed[\s\S]*?\{[^}]*fill:\s*none[^}]*stroke:\s*CanvasText/);
  assert.match(fcBlock[0], /\.pb-bar-track\s*\{[^}]*fill:\s*Canvas[^}]*stroke:\s*CanvasText/);
  assert.match(fcBlock[0], /\.pb-bar-fill\s*\{[^}]*fill:\s*CanvasText/);
  assert.match(fcBlock[0], /\.pb-sw\s*\{[^}]*background:\s*CanvasText[^}]*border:\s*1px solid CanvasText/);

  // logical connector geometry instead of physical left: calc(-50% ...)
  assert.doesNotMatch(css, /\bleft:\s*calc\(-50%/);
  assert.match(css, /\.pb-step:not\(:last-child\)::after\s*\{[^}]*inset-inline-start:\s*calc\(50%\s*\+/);
  assert.match(css, /\.pb-step:not\(:last-child\)::after\s*\{[^}]*width:\s*calc\(100%\s*\+\s*0\.5rem\s*-/);
});

test("pulse-recovery.js handles stale failure severity, sub-minute/fractional RPO, tiny donut segments, release outcomes, and coverage null guards", async () => {
  // Real server shape for stale incidents with an open failure (IncidentSummaryReader contract)
  const staleFailureIncidents = incidentsSample({
    measuredAtUtc: "2026-12-12T10:00:00.000Z",
    stale: true,
    incidents: [
      {
        incident: "service",
        stage: "healthz,readyz",
        reason: "unreachable",
        severity: "failure",
        openedAtUtc: "2026-12-12T09:50:00.000Z",
        lastSeenAtUtc: "2026-12-12T09:58:00.000Z",
        recoveredAtUtc: null,
        ackedAtUtc: null,
        delivery: "accepted",
        attempts: 1,
        lastAttemptAtUtc: "2026-12-12T09:50:00.000Z",
        notice: "failure"
      }
    ]
  });

  const env = bindDashboard(routedFetch({
    incidents: jsonResponse(staleFailureIncidents),
    recovery: jsonResponse(recoverySample({
      backupDurationSeconds: 59.6,
      dataAgeSeconds: 89940, // 24h 59m
      rpoTargetHours: 24.5,
      rpoExceeded: true
    })),
    offices: jsonResponse(officesSample({
      versions: [
        { version: "1.2.0", count: 1000 },
        { version: "1.1.9", count: 1 }
      ]
    }))
  }), { charts: true, pulse: true });
  await env.bound;
  const get = env.doc.getElementById;

  // 1. Stale summary with open failure must keep failed tone on header tag, open stat, and donut segment
  const eventsEl = get("pulse-events");
  const headerTag = findNodes(eventsEl, n => nodeClass(n).includes("pb-tag"))[0];
  assert.ok(headerTag, "missing events header tag");
  assert.equal(headerTag.dataset.tone, "failed");
  assert.match(headerTag.textContent, /الملخص قديم/);
  assert.match(headerTag.textContent, /حادثة جارية/);

  const openStat = findNodes(eventsEl, n => hasClass(n, "pb-stat") && n.textContent.includes("جارية"))[0];
  const openValue = findNodes(openStat, n => hasClass(n, "pb-stat-value"))[0];
  assert.equal(openValue.dataset.tone, "failed");

  const failedSeg = findNodes(eventsEl, n => nodeClass(n).includes("pb-seg-failed"));
  assert.equal(failedSeg.length, 1, "open failure donut slice must use pb-seg-failed");

  // 2. Duration shows hours + minutes (no 24h vs 24h contradiction), rounds 59.6s to 1 minute, preserves 24.5 RPO
  const backupText = get("pulse-backup").textContent;
  assert.match(backupText, /24 ساعة و59 دقيقة/);
  assert.match(backupText, /24\.5/);
  assert.doesNotMatch(backupText, /60 ثانية/);
  assert.match(backupText, /دقيقة/);

  // 3. Tiny donut segment (1/1001 = 0.1%) stays visible instead of clamping to 0
  const releaseSegs = findNodes(get("pulse-releases"), n => nodeClass(n).includes("pb-seg-"));
  assert.equal(releaseSegs.length, 2);
  for (const seg of releaseSegs) {
    const dash = parseFloat(seg.attrs["stroke-dasharray"]);
    assert.ok(dash >= 0.6, `expected visible donut segment >= 0.6, got ${dash}`);
  }

  // 4. Direct renderPulseRecovery checks: unknown release outcome, null coverage completed, missing data.relative
  const recoveryApi = load("pulse-recovery.js");
  const directDoc = createDocument(["pulse-backup", "pulse-releases", "pulse-events"]);
  directDoc.createElementNS = (ns, tag) => element(tag);
  const stamp = p => (p && (p.utc || p.casablancaClock)) || "";

  recoveryApi.renderPulseRecovery({
    document: directDoc,
    zone: "utc",
    stamp,
    releases: {
      serverVersion: "1.2.3.0",
      minClientVersion: "0.2.0",
      started: { utc: "2026-12-12 08:00:00 UTC" },
      events: [{ at: { utc: "2026-12-12 03:00:00 UTC" }, action: "activate", outcome: "unexpected-state", fromImage: "0123456789ab", toImage: "fedcba987654" }]
    },
    incidents: {
      measured: { utc: "2026-12-12 10:00:00 UTC", relative: "قبل ساعتين" },
      completed: null,
      expected: 288,
      longestGapSeconds: 900,
      coverageAvailable: true,
      truncated: false,
      stale: false,
      incidents: []
    }
  });

  const relTag = findNodes(directDoc.getElementById("pulse-releases"), n => nodeClass(n).includes("pb-tag"))[0];
  assert.equal(relTag.dataset.tone, "unknown");
  assert.match(relTag.textContent, /غير معروفة/);
  assert.doesNotMatch(directDoc.getElementById("pulse-releases").textContent, /آخر نشر مؤكّد/);

  const covText = findNodes(directDoc.getElementById("pulse-events"), n => nodeClass(n).includes("pb-coverage-text"))[0].textContent;
  assert.doesNotMatch(covText, /0٪/);
  assert.doesNotMatch(covText, /المنجزة فوق التقدير المتوقع/);
  assert.match(covText, /غير متوفرة/);
});

test("pulse-recovery.js uses grammatical Arabic plurals, RTL coverage bar alignment, and zone-aware Bidi <bdi> timestamp isolation", async () => {
  const recoveryApi = load("pulse-recovery.js");
  const doc = createDocument(["pulse-backup", "pulse-releases", "pulse-events"]);
  doc.createElementNS = (ns, tag) => element(tag);

  function makeEvents(count) {
    return Array.from({ length: count }, (_, i) => ({
      at: { utc: `2026-12-12 0${i % 10}:00:00 UTC`, casablancaClock: `12/12/2026, 0${i % 10}:00:00` },
      action: "activate",
      outcome: "healthy",
      fromImage: "0123456789ab",
      toImage: "fedcba987654"
    }));
  }

  function makeOpenIncidents(count) {
    return Array.from({ length: count }, (_, i) => ({
      incident: "service", stage: "healthz", reason: "unreachable", severity: "warning",
      status: "open", delivery: "accepted", notice: "failure"
    }));
  }

  // 1. Arabic plural forms for retentionDays (101 -> يوم not يومًا), older events (1, 2, 3, 11), and open incidents (1, 2, 3, 12)
  const cases = [
    { days: 101, daysRe: /101 يوم(?!ًا)/, evCount: 9, evRe: /وحدث أقدم في التفاصيل/, incCount: 1, incRe: /^حادثة جارية$/ },
    { days: 11, daysRe: /11 يومًا/, evCount: 10, evRe: /وحدثان أقدم في التفاصيل/, incCount: 2, incRe: /^حادثتان جاريتان$/ },
    { days: 2, daysRe: /^يومان$/, evCount: 11, evRe: /و3 أحداث أقدم في التفاصيل/, incCount: 3, incRe: /^3 حوادث جارية$/ },
    { days: 14, daysRe: /14 يومًا/, evCount: 19, evRe: /و11 حدثًا أقدم في التفاصيل/, incCount: 12, incRe: /^12 حادثة جارية$/ }
  ];

  for (const c of cases) {
    recoveryApi.renderPulseRecovery({
      document: doc,
      zone: "utc",
      stamp: p => p.utc,
      relative: () => "",
      recovery: {
        retentionDays: c.days,
        nextWindowStart: { utc: "2026-12-13 02:15:00 UTC" },
        nextWindowEnd: { utc: "2026-12-13 02:35:00 UTC" }
      },
      releases: {
        serverVersion: "1.2.3.0",
        minClientVersion: "0.2.0",
        started: { utc: "2026-12-12 08:00:00 UTC" },
        events: makeEvents(c.evCount)
      },
      incidents: {
        measured: { utc: "2026-12-12 12:25:00 UTC" },
        completed: 144,
        expected: 288,
        coverageAvailable: true,
        truncated: false,
        stale: false,
        incidents: makeOpenIncidents(c.incCount)
      }
    });

    const retentionVal = findNodes(doc.getElementById("pulse-backup"), n => nodeClass(n).includes("pb-stat") && n.textContent.includes("الاحتفاظ بالنسخ"))[0];
    assert.match(findNodes(retentionVal, n => nodeClass(n).includes("pb-stat-value"))[0].textContent, c.daysRe);

    const moreText = findNodes(doc.getElementById("pulse-releases"), n => nodeClass(n).includes("pb-tl-more"))[0].textContent;
    assert.match(moreText, c.evRe);

    const incTagText = findNodes(doc.getElementById("pulse-events"), n => nodeClass(n).includes("pb-tag"))[0].textContent;
    assert.match(incTagText, c.incRe);
  }

  // 2. RTL coverage bar fills from right edge (x = 300 - width = 150.00 for 50% in viewBox 0 0 300 14)
  const barFill = findNodes(doc.getElementById("pulse-events"), n => nodeClass(n).includes("pb-bar-fill"))[0];
  assert.equal(barFill.attrs.width, "150.00");
  assert.equal(barFill.attrs.x, "150.00");

  // 3. Zone-aware Bidi timestamp isolation through full dashboard binding
  const env = bindDashboard(routedFetch({}), { charts: true, pulse: true });
  await env.bound;
  const fullPanels = ["pulse-backup", "pulse-releases", "pulse-events"].map(id => env.doc.getElementById(id));

  // In UTC mode, all timestamps are in <bdi dir="ltr" lang="en">
  for (const panel of fullPanels) {
    const bdis = findNodes(panel, n => n.tagName === "bdi" && n.textContent.includes("UTC"));
    assert.ok(bdis.length > 0, `expected <bdi> UTC timestamps in ${panel.tagName}`);
    for (const bdi of bdis) {
      assert.equal(bdi.attrs.dir, "ltr");
      assert.equal(bdi.attrs.lang, "en");
    }
  }
  const miniBdis = findNodes(env.doc.getElementById("pulse-backup-mini"), n => n.tagName === "bdi" && /\d{2}\/\d{2} · \d{2}:\d{2}/.test(n.textContent));
  assert.ok(miniBdis.length >= 4, "expected compact <bdi> timestamps in pulse-backup-mini");
  for (const bdi of miniBdis) {
    assert.equal(bdi.attrs.dir, "ltr");
    assert.equal(bdi.attrs.lang, "en");
  }

  // Toggle to Casablanca: Arabic timestamps stay in <bdi> WITHOUT dir="ltr" or lang="en"
  await dispatch(env.doc.getElementById("zone-button"), "click");
  for (const panel of fullPanels) {
    const casaBdis = findNodes(panel, n => n.tagName === "bdi" && n.textContent.includes("بتوقيت الدار البيضاء"));
    assert.ok(casaBdis.length > 0, `expected <bdi> Casablanca timestamps in ${panel.tagName}`);
    for (const bdi of casaBdis) {
      assert.equal(bdi.attrs.dir, undefined, "Casablanca Arabic timestamp must not force dir=ltr");
      assert.equal(bdi.attrs.lang, undefined, "Casablanca Arabic timestamp must not force lang=en");
    }
  }
  const miniCasaBdis = findNodes(env.doc.getElementById("pulse-backup-mini"), n => n.tagName === "bdi" && /\d{2}\/\d{2} · \d{2}:\d{2}/.test(n.textContent));
  assert.ok(miniCasaBdis.length >= 4);
  for (const bdi of miniCasaBdis) {
    assert.equal(bdi.attrs.dir, "ltr", "numeric compact dd/mm · hh:mm keeps dir=ltr against RTL flipping");
    assert.equal(bdi.attrs.lang, undefined, "Casablanca compact numeric timestamp must not tag lang=en");
  }
  const tlMetaLtr = findNodes(env.doc.getElementById("pulse-releases"), n => nodeClass(n).includes("pb-ltr") && n.textContent.includes("بتوقيت الدار البيضاء"));
  assert.equal(tlMetaLtr.length, 0, "release timeline Arabic timestamp must not use .pb-ltr");
});

test("pulse-history and pulse-resources CSS enforce layering, forced-colors, 360px dials, caution visibility, and coarse touch targets", () => {
  const historyCss = readWeb("pulse-history.css");
  const resourcesCss = readWeb("pulse-resources.css");

  // top-row specificity conflict removed from pulse-history.css
  assert.doesNotMatch(historyCss, /body\.page-dashboard\s+\.pulse-stage\s+\.top-row\s*\{/);

  // forced-colors distinguishes down strip and grid/p95 in history, and dial track in resources
  const historyFc = historyCss.match(/@media\s*\(forced-colors:\s*active\)\s*\{[\s\S]*?\n\}/);
  assert.ok(historyFc, "missing forced-colors block in pulse-history.css");
  assert.match(historyFc[0], /\.ph-strip\s+\.down[\s\S]*?border/);
  assert.match(historyFc[0], /\.ph-grid\s*\{[\s\S]*?GrayText/);
  assert.match(historyFc[0], /\.ph-p95/);

  const resourcesFc = resourcesCss.match(/@media\s*\(forced-colors:\s*active\)\s*\{[\s\S]*?\n\}/);
  assert.ok(resourcesFc, "missing forced-colors block in pulse-resources.css");
  assert.match(resourcesFc[0], /\.pr-dial-track\s*\{[\s\S]*?GrayText/);

  // 30rem mobile breakpoint comes after 49rem and resets #pulse-meters .pr-dials and .pr-waffle
  const idx49 = resourcesCss.search(/@media\s*\(\s*max-width:\s*49rem\s*\)/);
  const idx30 = resourcesCss.search(/@media\s*\(\s*max-width:\s*30rem\s*\)/);
  assert.ok(idx49 > -1 && idx30 > idx49, "30rem mobile breakpoint must come after 49rem");
  const mobileBlock = resourcesCss.slice(idx30);
  assert.match(mobileBlock, /#pulse-meters\s+\.pr-dials\s*\{[\s\S]*?grid-template-columns:\s*minmax\(0,\s*1fr\)/);
  assert.match(mobileBlock, /\.pr-waffle\s*\{[\s\S]*?repeat\(10,\s*minmax\(0,\s*1fr\)\)/);

  // disk caution uses amber (--stale) and keeps warning text visible in #pulse-meters
  assert.match(resourcesCss, /\.pr-dial--caution\s+\.pr-dial-value[\s\S]*?var\(--stale/);
  assert.match(resourcesCss, /#pulse-meters\s+\.pr-dial--caution\s+\.pr-dial-sub\s*\{[\s\S]*?display:\s*block[\s\S]*?color:\s*var\(--stale/);

  // touch targets for ph-slider and pr-details (>=24px base, >=44px coarse pointer)
  assert.match(historyCss, /\.ph-slider\s*\{[\s\S]*?min-height:\s*(?:1\.75rem|28px)/);
  const historyCoarse = historyCss.match(/@media\s*\(pointer:\s*coarse\)\s*\{[\s\S]*?\n\}/);
  assert.ok(historyCoarse, "missing coarse pointer media query in pulse-history.css");
  assert.match(historyCoarse[0], /\.ph-slider[\s\S]*?min-height:\s*44px/);

  const resourcesCoarse = resourcesCss.match(/@media\s*\(pointer:\s*coarse\)\s*\{[\s\S]*?\n\}/);
  assert.ok(resourcesCoarse, "missing coarse pointer media query in pulse-resources.css");
  assert.match(resourcesCoarse[0], /\.pr-head\s+\.pr-details[\s\S]*?min-height:\s*44px/);
});

test("pulse-history omits failed DB probe latency, labels sample readout series, and survives invalid data", async () => {
  // 1. Failed DB probe latency must be omitted in #pulse-values (both with points and without)
  const dbOnlyPoints = [
    { measuredAtUtc: "2026-12-12T12:25:00.000Z", serviceAvailable: true, databaseReady: true, responseMs: 12, startedAtUtc: "2026-12-12T08:00:00Z" },
    { measuredAtUtc: "2026-12-12T12:28:00.000Z", serviceAvailable: true, databaseReady: false, responseMs: 2, startedAtUtc: "2026-12-12T08:00:00Z" }
  ];
  const env = bindDashboard(routedFetch({
    snapshot: snapshot({ measuredAtUtc: NOW.toISOString(), databaseReady: false, responseMs: 2 }),
    performance: jsonResponse({ requestCount: 0, errorCount: 0, windowMinutes: 60 }),
    history: jsonResponse({ state: "ok", points: dbOnlyPoints, events: [], sampleIntervalSeconds: 60 })
  }), { charts: true, pulse: true });
  await env.bound;
  const valuesText = env.doc.getElementById("pulse-values").textContent;
  assert.match(env.doc.getElementById("pulse-trace").textContent, /فحص القاعدة.*12 ms/);
  assert.doesNotMatch(env.doc.getElementById("metric-response").textContent, /2 مللي/);
  assert.doesNotMatch(valuesText, /2 ms/);
  assert.match(valuesText, /غير متوفر/);

  // 2. Multi-series readout labels, output/slider linkage, and pointer guard
  const httpEnv = bindDashboard(routedFetch({
    history: jsonResponse(historySample({
      points: [
        { measuredAtUtc: "2026-12-12T11:58:00.000Z", serviceAvailable: true, databaseReady: true, httpMeanMs: 12, httpP95Ms: 44, startedAtUtc: "2026-12-12T08:00:00.000Z" }
      ]
    }))
  }), { charts: true, pulse: true });
  await httpEnv.bound;
  const trace = httpEnv.doc.getElementById("pulse-trace");
  assert.match(trace.textContent, /المتوسط/);
  assert.match(trace.textContent, /P95 تقديري/);
  const slider = trace.children[1];
  const readout = trace.children[2];
  assert.equal(slider.getAttribute("id"), "pulse-trace-index");
  assert.equal(readout.getAttribute("for"), "pulse-trace-index");
  assert.match(slider.getAttribute("aria-valuetext") || "", /المتوسط/);

  // Zero-width bounding box on pointer move must not throw or produce NaN
  const svg = trace.children[0].children[1];
  svg.getBoundingClientRect = () => ({ left: 0, width: 0 });
  svg.onpointermove({ clientX: 50 });
  svg.getBoundingClientRect = () => null;
  svg.onpointerdown({ clientX: 50 });

  // 3. Direct renderPulseHistory call with missing optional metadata, NaN/negative values, and missing observation
  const ui = httpEnv.doc.defaultView;
  const badPoints = Array.from({ length: 12 }, (_, idx) => ({
    measuredAt: new Date(+NOW - (12 - idx) * 60000),
    time: { utc: "invalid-stamp" },
    ready: idx % 2 === 0,
    databaseReady: idx % 2 === 0,
    responseMs: idx === 0 ? NaN : idx === 1 ? -5 : 10 + idx,
    httpMeanMs: idx === 2 ? Infinity : 10 + idx,
    httpP95Ms: idx === 3 ? -1 : 20 + idx
  }));
  assert.doesNotThrow(() => {
    ui.renderPulseHistory({
      now: NOW,
      zone: "utc",
      historyState: "ok",
      history: { state: "ok", points: badPoints },
      performance: { requestCount: 0, meanMs: NaN, p95Ms: -1 },
      view: { databaseReady: false, responseMs: 2 }
    });
  });
  assert.doesNotMatch(httpEnv.doc.getElementById("pulse-trace").textContent, /NaN|undefined|Infinity/);
  assert.doesNotMatch(httpEnv.doc.getElementById("pulse-values").textContent, /NaN|undefined|Infinity/);
});

test("pulse-resources and pulse-history isolate timestamps by zone, guard invalid disk totals, and obey CSP", async () => {
  // 1. UTC vs Casablanca <bdi> wrapping and dir/lang attributes in pulse-resources & pulse-history
  const env = bindDashboard(routedFetch({
    details: jsonResponse(detailsSample({
      externalProbes: { measuredAtUtc: "2026-12-12T12:25:00.000Z", completed: 10, healthSuccess: 10, readySuccess: 10, healthOk: true, readyOk: true, stale: false }
    }))
  }), { charts: true, pulse: true });
  await env.bound;


  const serverUtcBdis = findNodes(env.doc.getElementById("pulse-server"), n => n.tagName === "bdi" && /UTC/.test(n.textContent));
  assert.ok(serverUtcBdis.length >= 2, "expected UTC timestamps wrapped in <bdi> in pulse-server");
  for (const node of serverUtcBdis) {
    assert.equal(node.getAttribute("dir"), "ltr");
    assert.equal(node.getAttribute("lang"), "en");
  }
  const dbUtcBdis = findNodes(env.doc.getElementById("pulse-database"), n => n.tagName === "bdi" && /UTC/.test(n.textContent));
  assert.ok(dbUtcBdis.length >= 1, "expected UTC autovacuum timestamp wrapped in <bdi> in pulse-database");
  for (const node of dbUtcBdis) {
    assert.equal(node.getAttribute("dir"), "ltr");
    assert.equal(node.getAttribute("lang"), "en");
  }

  const traceUtcBdis = findNodes(env.doc.getElementById("pulse-trace"), n => n.tagName === "bdi" && /UTC/.test(n.textContent));
  assert.ok(traceUtcBdis.length >= 1, "expected trace readout UTC timestamp wrapped in <bdi>");
  assert.equal(traceUtcBdis[0].getAttribute("dir"), "ltr");
  assert.equal(traceUtcBdis[0].getAttribute("lang"), "en");

  // Switch to Casablanca: Arabic timestamps stay inside <bdi> WITHOUT dir="ltr" or lang="en"
  await dispatch(env.doc.getElementById("zone-button"), "click");
  const serverCasaBdis = findNodes(env.doc.getElementById("pulse-server"), n => n.tagName === "bdi" && /الدار البيضاء/.test(n.textContent));
  assert.ok(serverCasaBdis.length >= 2, "expected Casablanca timestamps wrapped in <bdi>");
  for (const node of serverCasaBdis) {
    assert.equal(node.getAttribute("dir"), null);
    assert.equal(node.getAttribute("lang"), null);
  }
  const dbCasaBdis = findNodes(env.doc.getElementById("pulse-database"), n => n.tagName === "bdi" && /الدار البيضاء/.test(n.textContent));
  assert.ok(dbCasaBdis.length >= 1, "expected autovacuum Casablanca timestamp wrapped in <bdi>");
  assert.equal(dbCasaBdis[0].getAttribute("dir"), null);
  assert.equal(dbCasaBdis[0].getAttribute("lang"), null);

  const traceCasaBdis = findNodes(env.doc.getElementById("pulse-trace"), n => n.tagName === "bdi" && /الدار البيضاء/.test(n.textContent));
  assert.ok(traceCasaBdis.length >= 1, "expected trace readout Casablanca timestamp wrapped in <bdi>");
  assert.equal(traceCasaBdis[0].getAttribute("dir"), null);
  assert.equal(traceCasaBdis[0].getAttribute("lang"), null);

  // 2. diskTotalBytes === 0 guard and missing stamp guard in pulse-resources.js
  const zeroDiskEnv = bindDashboard(routedFetch({
    snapshot: snapshot({ storageUsedPercent: null }),
    details: jsonResponse(detailsSample({ diskFreeBytes: 0, diskTotalBytes: 0 }))
  }), { charts: true, pulse: true });
  await zeroDiskEnv.bound;
  assert.doesNotMatch(zeroDiskEnv.doc.getElementById("pulse-server").textContent, /0 بايت متاح من 0 بايت/);

  const ui = zeroDiskEnv.doc.defaultView;
  assert.doesNotThrow(() => {
    ui.renderPulseResources(null);
    ui.renderPulseResources({ view: { started: {} }, details: { diskTotalBytes: 0, diskFreeBytes: 0 } });
  });

});

test("Pulse scripts and styles use only local assets and safe DOM operations", () => {
  for (const file of fs.readdirSync(web).filter(name => /^pulse-.*\.(js|css)$/.test(name))) {
    const src = readWeb(file);
    assert.doesNotMatch(src.replace(/http:\/\/www\.w3\.org\/2000\/svg/g, ""), /https?:\/\//i, file);
    assert.doesNotMatch(src.replace(/url\(#ph-/g, ""), /url\s*\(/i, file);
    assert.doesNotMatch(src, /@import/i, file);
    for (const token of ["localStorage", "sessionStorage", "indexedDB", "document.cookie", "serviceWorker", "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function", ".style.", "WebSocket", "EventSource"]) {
      assert.equal(src.includes(token), false, `${file} contains forbidden ${token}`);
    }
  }
});

const tick = () => new Promise(resolve => setImmediate(resolve));

test("dashboard formatDurationSeconds avoids 60s rounding, shows hours+minutes under 48h, and handles 101+ Arabic plurals", () => {
  const recovery = dashboardApi.interpretRecovery(recoverySample({
    dataAgeSeconds: 59.6,
    backupDurationSeconds: 89940,
    rpoTargetHours: 24.5,
    rpoExceeded: true
  }), NOW);
  const rows = dashboardApi.buildBackupExtraRows(null, "ok", recovery);
  const ageRow = rows.find((r) => r.key === "backup-data-age");
  assert.doesNotMatch(ageRow.value, /60 ثانية/);
  assert.equal(ageRow.value, "دقيقة");
  assert.match(ageRow.note, /24\.5/);
  assert.equal(rows.find((r) => r.key === "backup-duration").value, "24 ساعة و59 دقيقة");

  const longIncident = dashboardApi.interpretIncidents(incidentsSample({
    incidents: [{
      incident: "service", stage: "healthz", reason: "unreachable", severity: "failure",
      openedAtUtc: "2026-09-02T10:00:00.000Z", lastSeenAtUtc: "2026-12-12T10:00:00.000Z",
      recoveredAtUtc: null, ackedAtUtc: null, delivery: "accepted",
      attempts: 1, lastAttemptAtUtc: null, notice: "failure"
    }]
  }), NOW);
  const incRows = dashboardApi.buildIncidentRows(longIncident, "ok");
  const incRow = incRows.find((r) => r.key.startsWith("incident-0-"));
  assert.match(incRow.note, /101 يوم(?:\s|·|$)/);
  assert.doesNotMatch(incRow.note, /101 يومًا/);
});

test("interpretSnapshot includes measuredAtMs and databaseReady without leaking extra fields", () => {
  const view = dashboardApi.interpretSnapshot(snapshot({ databaseReady: false, studentName: "تلميذ-سري-99" }), NOW);
  assert.equal(view.measuredAtMs, Date.parse("2026-12-12T12:00:00.000Z"));
  assert.equal(view.databaseReady, false);
  assert.equal(JSON.stringify(view).includes("تلميذ-سري-99"), false);
  assert.equal(dashboardApi.interpretSnapshot(snapshot({ databaseReady: null }), NOW).databaseReady, null);
});

test("subsequent refreshes avoid pending flash, manual refresh resets timer, and period change fetches history only", async () => {
  const calls = [];
  let holdSupplemental = false;
  let releaseHistory;
  let releaseDetails;
  const base = routedFetch({}, calls);
  const env = bindDashboard((url, options) => {
    if (holdSupplemental && url.startsWith("/monitor/history")) {
      calls.push({ url, options });
      return new Promise((resolve) => { releaseHistory = () => resolve(jsonResponse(historySample())); });
    }
    if (holdSupplemental && url === "/monitor/details") {
      calls.push({ url, options });
      return new Promise((resolve) => { releaseDetails = () => resolve(jsonResponse(detailsSample())); });
    }
    return base(url, options);
  }, { charts: true, pulse: true });
  await env.bound;

  const initialScheduled = env.scheduled.length;
  holdSupplemental = true;
  const secondRefresh = dispatch(env.doc.getElementById("refresh-button"), "click");
  await tick();

  assert.ok(env.canceled.length >= 1, "manual refresh must reset auto-refresh schedule");
  assert.ok(env.scheduled.length > initialScheduled);
  assert.doesNotMatch(env.doc.getElementById("pulse-trace").textContent, /بانتظار عينات التاريخ/);
  assert.match(env.doc.getElementById("pulse-meters").textContent, /42\.5/);
  assert.match(env.doc.getElementById("server-log").textContent, /42\.5٪/);
  assert.match(env.doc.getElementById("events-log").textContent, /50٪/);

  releaseHistory();
  releaseDetails();
  await secondRefresh;

  holdSupplemental = false;
  const beforeCount = calls.length;
  env.doc.getElementById("pulse-window").value = "1440";
  await dispatch(env.doc.getElementById("pulse-window"), "change");
  const deltaUrls = calls.slice(beforeCount).map((c) => c.url);
  assert.deepEqual(deltaUrls, ["/monitor/history?minutes=1440"]);
  assert.equal(env.doc.getElementById("chart-window").value, "1440");
  assert.equal(env.doc.getElementById("history-window").value, "1440");
  assert.equal(env.doc.getElementById("storage-window").value, "1440");
});

test("stale supplemental history cannot overwrite a newer window changed mid-refresh or rapid window switches", async () => {
  let holdCycle2 = false;
  let staleHistorySignal = null;
  let resolveStaleHistory;
  let resolveJobs;
  let hold1440 = false;
  let signal1440 = null;
  let resolve1440;
  const base = routedFetch({ snapshot: snapshot({ measuredAtUtc: NOW.toISOString() }) });

  const env = bindDashboard((url, options) => {
    if (holdCycle2 && url === "/monitor/history?minutes=60") {
      staleHistorySignal = options?.signal || null;
      return new Promise((resolve) => { resolveStaleHistory = resolve; });
    }
    if (holdCycle2 && url === "/monitor/jobs") {
      return new Promise((resolve) => { resolveJobs = resolve; });
    }
    if (url === "/monitor/history?minutes=1440") {
      if (hold1440) {
        signal1440 = options?.signal || null;
        return new Promise((resolve) => { resolve1440 = resolve; });
      }
      return Promise.resolve(jsonResponse({
        state: "ok",
        points: [{ measuredAtUtc: NOW.toISOString(), serviceAvailable: true, databaseReady: true, responseMs: 77, startedAtUtc: "2026-12-12T08:00:00Z" }],
        events: []
      }));
    }
    if (url === "/monitor/history?minutes=10080") {
      return Promise.resolve(jsonResponse({
        state: "ok",
        points: [{ measuredAtUtc: NOW.toISOString(), serviceAvailable: true, databaseReady: true, responseMs: 99, startedAtUtc: "2026-12-12T08:00:00Z" }],
        events: []
      }));
    }
    return base(url, options);
  }, { charts: true });
  await env.bound;

  // Start cycle 2 with /monitor/history?minutes=60 and /monitor/jobs held open
  holdCycle2 = true;
  const refreshPromise = dispatch(env.doc.getElementById("refresh-button"), "click");
  await tick();

  // User switches window to 1440 mid-refresh while supplemental 60m history is still in-flight
  env.doc.getElementById("chart-window").value = "1440";
  await dispatch(env.doc.getElementById("chart-window"), "change");
  assert.equal(staleHistorySignal?.aborted, true);
  assert.match(env.doc.getElementById("chart-stats").textContent, /77 مللي ثانية/);

  // Even if the transport ignores abort and resolves stale 60m history with an error or old payload later, 1440 must stay
  resolveStaleHistory(http(500, { headers: { "content-type": "application/json" }, json: {} }));
  resolveJobs(jsonResponse(jobsSample()));
  await refreshPromise;
  assert.match(env.doc.getElementById("chart-stats").textContent, /77 مللي ثانية/);
  assert.match(env.doc.getElementById("jobs-log").textContent, /نجحت آخر دورة/);

  // Rapid consecutive window change: 1440 held, then 10080 resolves first, then 1440 resolves late
  holdCycle2 = false;
  hold1440 = true;
  env.doc.getElementById("chart-window").value = "1440";
  const p1440 = dispatch(env.doc.getElementById("chart-window"), "change");
  await tick();
  env.doc.getElementById("chart-window").value = "10080";
  await dispatch(env.doc.getElementById("chart-window"), "change");
  assert.equal(signal1440?.aborted, true);
  assert.match(env.doc.getElementById("chart-stats").textContent, /99 مللي ثانية/);
  resolve1440(jsonResponse({
    state: "ok",
    points: [{ measuredAtUtc: NOW.toISOString(), serviceAvailable: true, databaseReady: true, responseMs: 22, startedAtUtc: "2026-12-12T08:00:00Z" }],
    events: []
  }));
  await p1440;
  assert.match(env.doc.getElementById("chart-stats").textContent, /99 مللي ثانية/);
});

test("loadInsights is not duplicated even when resolved before loadExtras finishes, nor wiped by pre-snapshot resetSources", async () => {
  const calls = [];
  let holdSnapshot = true;
  let releaseSnapshot;
  let holdJobs = true;
  let releaseJobs;
  let releaseInsights;
  const base = routedFetch({}, calls);

  const env = bindDashboard((url, options) => {
    if (holdSnapshot && url === "/monitor/snapshot") {
      calls.push({ url, options });
      return new Promise((resolve) => { releaseSnapshot = () => resolve(jsonResponse(snapshot())); });
    }
    if (holdJobs && url === "/monitor/jobs") {
      calls.push({ url, options });
      return new Promise((resolve) => { releaseJobs = () => resolve(jsonResponse(jobsSample())); });
    }
    if (url === "/monitor/insights") {
      calls.push({ url, options });
      return new Promise((resolve) => { releaseInsights = () => resolve(jsonResponse(insightsSample())); });
    }
    return base(url, options);
  }, { charts: true });

  const insightsCalls = () => calls.filter((c) => c.url === "/monitor/insights");

  // Part A: click database BEFORE initial snapshot resolves, and resolve insights BEFORE snapshot
  await tick();
  const dbClick1 = dispatch(env.doc.getElementById("section-button-database"), "click");
  await tick();
  assert.equal(insightsCalls().length, 1);
  releaseInsights();
  await dbClick1;
  assert.match(env.doc.getElementById("insights-log").textContent, /استعلام 101/);

  holdSnapshot = false;
  releaseSnapshot();
  await tick();
  releaseJobs();
  await env.bound;
  assert.equal(insightsCalls().length, 1);
  assert.match(env.doc.getElementById("insights-log").textContent, /استعلام 101/);

  // Part B: switch to overview, start a new refresh with /monitor/jobs held, switch to database mid-refresh,
  // resolve insights BEFORE /monitor/jobs resolves, then resolve /monitor/jobs -> still only 1 insights call for this cycle
  await dispatch(env.doc.getElementById("section-button-overview"), "click");
  const refreshPromise = dispatch(env.doc.getElementById("refresh-button"), "click");
  await tick();
  const dbClick2 = dispatch(env.doc.getElementById("section-button-database"), "click");
  await tick();
  assert.equal(insightsCalls().length, 2);
  releaseInsights();
  await dbClick2;
  releaseJobs();
  await refreshPromise;
  assert.equal(insightsCalls().length, 2, "must not re-fetch insights after extras finish when already resolved in same cycle");

  // Clicking database again when already on database does not duplicate
  await dispatch(env.doc.getElementById("section-button-database"), "click");
  assert.equal(insightsCalls().length, 2);
});

test("TimeoutError / DOMException failures in extras, insights, or reloadHistory stay isolated and never break snapshot", async () => {
  const base = routedFetch({});
  let failHistory = false;
  const env = bindDashboard((url, options) => {
    if (url === "/monitor/details") return Promise.reject(new DOMException("Timed out", "TimeoutError"));
    if (url === "/monitor/jobs") return Promise.reject(new DOMException("Custom failure", "SecurityError"));
    if (url === "/monitor/insights") return Promise.reject(new DOMException("Timed out", "TimeoutError"));
    if (failHistory && url.startsWith("/monitor/history")) return Promise.reject(new DOMException("Timed out", "TimeoutError"));
    return base(url, options);
  }, { charts: true });
  await env.bound;

  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);
  assert.match(env.doc.getElementById("server-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("jobs-log").textContent, /غير متوفر/);

  await dispatch(env.doc.getElementById("section-button-database"), "click");
  assert.match(env.doc.getElementById("insights-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);

  failHistory = true;
  env.doc.getElementById("chart-window").value = "1440";
  await dispatch(env.doc.getElementById("chart-window"), "change");
  assert.match(env.doc.getElementById("events-log").textContent, /غير متوفر/);
  assert.match(env.doc.getElementById("status-sentence").textContent, /سليمة/);
});

test("clearReading resets incident filter options and openPriorities, and aborts in-flight insights and history", async () => {
  let insightsSignal = null;
  let historySignal = null;
  const base = routedFetch({});
  const env = bindDashboard((url, options) => {
    if (url === "/monitor/insights") {
      insightsSignal = options?.signal || null;
      return new Promise(() => {});
    }
    if (url === "/monitor/history?minutes=1440") {
      historySignal = options?.signal || null;
      return new Promise(() => {});
    }
    return base(url, options);
  }, { charts: true });
  await env.bound;

  const compFilter = env.doc.getElementById("incident-component-filter");
  assert.ok(compFilter.children.length > 1);

  // Trigger pending insights and pending reloadHistory, then logout
  dispatch(env.doc.getElementById("section-button-database"), "click");
  env.doc.getElementById("chart-window").value = "1440";
  dispatch(env.doc.getElementById("chart-window"), "change");
  await tick();

  await dispatch(env.doc.getElementById("logout-button"), "click");
  assert.equal(insightsSignal?.aborted, true);
  assert.equal(historySignal?.aborted, true);
  assert.equal(compFilter.children.length, 1);
  assert.equal(compFilter.children[0].value, "all");
});

test("MODULE_LABELS localize performance rows while preserving keys, referenceNow resists clock skew, and renderPlot clamps x", async () => {
  const perf = dashboardApi.interpretPerformance(performanceSample({
    modules: [{ name: "absences", requestCount: 10, errorCount: 0, p95Ms: 25 }]
  }));
  const perfRows = dashboardApi.buildPerformanceRows(dashboardApi.interpretSnapshot(snapshot(), NOW), perf, "ok");
  const absRow = perfRows.find((r) => r.key === "module-absences");
  assert.ok(absRow, "module-absences key must be preserved");
  assert.ok(absRow.label.includes("الغياب"), "module label must be localized");
  assert.ok(absRow.label.includes("absences"), "module slug must remain searchable");

  // Client clock 60s behind server UTC (snapshot measuredAtUtc === NOW, client now === NOW - 60s)
  const skewedNow = new Date(NOW.getTime() - 60000);
  const env = bindDashboard(routedFetch({
    snapshot: snapshot({ measuredAtUtc: NOW.toISOString() }),
    history: jsonResponse({
      state: "ok",
      points: [
        { measuredAtUtc: new Date(NOW.getTime() - 70 * 60000).toISOString(), serviceAvailable: true, databaseReady: true, responseMs: 5, startedAtUtc: "2026-12-12T08:00:00Z" },
        { measuredAtUtc: NOW.toISOString(), serviceAvailable: true, databaseReady: true, responseMs: 11, startedAtUtc: "2026-12-12T08:00:00Z" }
      ],
      events: []
    })
  }), { charts: true, now: () => skewedNow });
  await env.bound;
  assert.match(env.doc.getElementById("chart-stats").textContent, /11 مللي ثانية/);
  assert.match(env.doc.getElementById("events-log").textContent, /12:30:00 UTC/);

  // Verify history-plot SVG path x coordinates are clamped within [0, 760]
  const plotSvg = env.doc.getElementById("history-plot").children[1];
  const pathEl = plotSvg.children[0];
  const coords = [...pathEl.attrs.d.matchAll(/[ML](-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)/g)].map((m) => Number(m[1]));
  assert.ok(coords.length >= 2);
  for (const x of coords) {
    assert.ok(x >= 0 && x <= 760, `x coordinate ${x} out of [0, 760]`);
  }
});

test("missing brand-mark/title never throws, export blocks double-click, setZone preserves alert, logout failure refreshes aborted sources, and metric-uptime uses bdi", async () => {
  const calls = [];
  let holdExport = false;
  let releaseExport;
  let logoutMode = "ok";
  let holdDetails = false;
  let detailsSignal = null;
  let releaseDetails;
  const base = routedFetch({}, calls);

  const env = bindDashboard((url, options) => {
    calls.push({ url, options });
    if (url === "/monitor/export" && holdExport) {
      return new Promise((resolve) => { releaseExport = () => resolve(http(200, { headers: { "content-type": "application/json" }, blob: { ok: 1 } })); });
    }
    if (url === "/monitor/details" && holdDetails) {
      detailsSignal = options?.signal || null;
      return new Promise((resolve) => { releaseDetails = () => resolve(jsonResponse(detailsSample())); });
    }
    if (url === "/monitor/logout") {
      return Promise.resolve(http(logoutMode === "fail" ? 500 : 204));
    }
    return base(url, options);
  }, { charts: true, omitBrand: true });
  await env.bound;

  // Missing brand-mark & pulse-page-title did not crash summary, priorities, gauge, or navigation
  await dispatch(env.doc.getElementById("section-button-server"), "click");
  assert.equal(env.doc.getElementById("section-server").hidden, false);

  // metric-uptime wraps uptimeClock inside <bdi dir="ltr" lang="en">
  const uptime = env.doc.getElementById("metric-uptime");
  assert.equal(uptime.getAttribute("dir"), null);
  assert.equal(uptime.getAttribute("lang"), null);
  assert.equal(uptime.children[0].tagName, "bdi");
  assert.equal(uptime.children[0].attrs.dir, "ltr");
  assert.equal(uptime.children[0].attrs.lang, "en");
  assert.equal(uptime.children[0].textContent, "04:00:00");

  // export double-click prevention
  holdExport = true;
  const exp1 = dispatch(env.doc.getElementById("export-link"), "click");
  const exp2 = dispatch(env.doc.getElementById("export-link"), "click");
  await tick();
  assert.equal(calls.filter((c) => c.url === "/monitor/export").length, 1);
  releaseExport();
  await Promise.all([exp1, exp2]);
  assert.equal(env.downloads.length, 1);

  // setZone preserves alert banner
  const env2 = bindDashboard((url) => {
    if (url === "/monitor/export") return Promise.resolve(http(500));
    return base(url);
  });
  await env2.bound;
  await dispatch(env2.doc.getElementById("export-link"), "click");
  assert.match(env2.doc.getElementById("alert-banner").textContent, /تعذر تنزيل/);
  await dispatch(env2.doc.getElementById("zone-button"), "click");
  assert.match(env2.doc.getElementById("alert-banner").textContent, /تعذر تنزيل/);

  // logout failure recovers aborted in-flight refresh and keeps logout failure alert
  holdDetails = true;
  logoutMode = "fail";
  const pendingRefresh = dispatch(env.doc.getElementById("refresh-button"), "click");
  await tick();
  holdDetails = false;
  const logoutPromise = dispatch(env.doc.getElementById("logout-button"), "click");
  assert.equal(detailsSignal?.aborted, true);
  releaseDetails();
  await Promise.all([logoutPromise, pendingRefresh]);
  assert.equal(env.doc.getElementById("logout-button").disabled, false);
  assert.match(env.doc.getElementById("alert-banner").textContent, /لم يتم الخروج/);
  assert.match(env.doc.getElementById("server-log").textContent, /42\.5٪/);
});

test("a fast client clock cannot move the server's latest measurements off the timeline", async () => {
  const env = bindDashboard(routedFetch({}), { charts: true, pulse: true, now: () => new Date(+NOW + 7200000) });
  await env.bound;
  assert.match(env.doc.getElementById("pulse-trace").textContent, /44 ms/);
  assert.match(env.doc.getElementById("history-plot").textContent, /12:00:00 UTC/);
});

test("changing period during a snapshot request reads the selected history once", async () => {
  const calls = [];
  const base = routedFetch({}, calls);
  let hold = false;
  let release;
  const env = bindDashboard((url, options) => {
    if (hold && url === "/monitor/snapshot") return new Promise(resolve => { release = resolve; });
    return base(url, options);
  }, { charts: true });
  await env.bound;
  hold = true;
  const refresh = dispatch(env.doc.getElementById("refresh-button"), "click");
  const period = env.doc.getElementById("chart-window");
  period.value = "1440";
  const change = dispatch(period, "change");
  release(jsonResponse(snapshot()));
  await Promise.all([change, refresh]);
  assert.equal(calls.filter(c => c.url === "/monitor/history?minutes=1440").length, 1);
});

test("late logout failure and export cannot restore data after the page is hidden", async () => {
  const base = routedFetch({});
  let releaseLogout, releaseExport;
  const env = bindDashboard((url, options) => {
    if (url === "/monitor/logout") return new Promise(resolve => { releaseLogout = resolve; });
    if (url === "/monitor/export") return new Promise(resolve => { releaseExport = resolve; });
    return base(url, options);
  }, { charts: true, pulse: true });
  await env.bound;
  const scheduled = env.scheduled.length;
  const download = dispatch(env.doc.getElementById("export-link"), "click");
  const logout = dispatch(env.doc.getElementById("logout-button"), "click");
  await dispatch(env.doc.defaultView, "pagehide");
  releaseLogout(http(500));
  await logout;
  releaseExport(jsonResponse({}));
  await download;
  assert.equal(env.doc.getElementById("server-log").textContent, "");
  assert.equal(env.scheduled.length, scheduled);
  assert.equal(env.downloads.length, 0);
});

test("snapshot, supplemental reads, insights, export and logout have independent deadlines", async () => {
  const calls = [];
  const env = bindDashboard(routedFetch({}, calls));
  await env.bound;
  await dispatch(env.doc.getElementById("section-button-database"), "click");
  await dispatch(env.doc.getElementById("export-link"), "click");
  await dispatch(env.doc.getElementById("logout-button"), "click");
  const signals = calls.map(call => call.options.signal);
  assert.ok(signals.every(signal => signal instanceof AbortSignal));
  assert.equal(new Set(signals).size, calls.length);
});
