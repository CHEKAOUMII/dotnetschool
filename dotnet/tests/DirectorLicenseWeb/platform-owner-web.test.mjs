// Local checks for the platform owner web UI. No network and no browser.
// Run: node --test dotnet/tests/DirectorLicenseWeb/platform-owner-web.test.mjs

import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import vm from "node:vm";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../..");
const web = path.join(root, "dotnet/src/Pencil2.Server/DirectorLicensing/Web");

function readWeb(name) {
  return fs.readFileSync(path.join(web, name), "utf8");
}

function load(name) {
  const sandbox = {
    setTimeout,
    clearTimeout,
    AbortController
  };
  vm.createContext(sandbox);
  vm.runInContext(readWeb(name), sandbox, { filename: name });
  return sandbox;
}

const api = load("app.js").NibrasPlatformOwner;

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
    listeners: {}
  };
  el.classList = {
    add(name) { el.className = (el.className + " " + name).trim(); },
    remove(name) {
      el.className = el.className.split(/\s+/).filter((part) => part && part !== name).join(" ");
    },
    toggle(name, force) {
      if (force === undefined ? !el.className.split(/\s+/).includes(name) : force) this.add(name);
      else this.remove(name);
    },
    contains(name) { return el.className.split(/\s+/).includes(name); }
  };
  el.appendChild = (child) => { el.append(child); return child; };
  el.append = (...nodes) => { el.children.push(...nodes); };
  el.replaceChildren = (...nodes) => {
    el.text = "";
    el.children = nodes;
  };
  el.setAttribute = (name, value) => { el.attrs[name] = String(value); };
  el.getAttribute = (name) => (Object.prototype.hasOwnProperty.call(el.attrs, name) ? el.attrs[name] : null);
  el.removeAttribute = (name) => { delete el.attrs[name]; };
  el.addEventListener = (type, fn) => { (el.listeners[type] ||= []).push(fn); };
  el.focus = () => { el.focused = true; };
  el.click = () => { el.clicked = (el.clicked || 0) + 1; };
  el.remove = () => { el.removed = true; };
  Object.defineProperty(el, "textContent", {
    get() {
      if (el.children.length) {
        return el.children.map((child) => (typeof child === "string" ? child : child.textContent ?? "")).join("");
      }
      return el.text;
    },
    set(value) {
      el.text = String(value ?? "");
      el.children = [];
    }
  });
  return el;
}

const IDS = [
  "login-view", "owner-login-form", "workspace-view", "contact", "contact-error", "password",
  "password-error", "code", "code-error", "login-submit", "login-status", "workspace-title",
  "queue-title", "queue-intro", "refresh-button", "logout-button", "logout-status", "session-notice",
  "nav-school-requests", "nav-subscription-requests", "nav-transfers", "nav-trial-reviews",
  "nav-merge-approvals", "nav-beneficiaries", "pending-school-count", "pending-subscription-count",
  "pending-merge-count", "status-field", "kind-field", "merge-approval-note", "message-field", "requests-view",
  "filters-form", "search-input", "status-filter", "kind-filter", "from-date", "to-date",
  "clear-filters", "list-status", "list-alert", "list-alert-text", "retry-button", "list-loading",
  "list-empty", "request-list", "transfers-view", "transfer-lookup-form", "transfer-id-input",
  "transfer-status", "trial-reviews-view", "trial-lookup-form", "trial-id-input", "trial-status",
  "detail-view", "detail-title", "detail-retry", "detail-note", "detail-fields", "detail-status",
  "decision-form", "decision-fields", "action-approve", "action-reject", "action-needsinfo",
  "action-error", "action-approve-label", "action-reject-label", "action-needsinfo-label",
  "message-input", "message-error", "message-label", "message-hint",
  "payment-input", "payment-error", "payment-label", "payment-field",
  "note-input", "note-error", "note-label", "note-field",
  "cutoff-input", "cutoff-error", "cutoff-label", "cutoff-field",
  "decision-code", "decision-code-error",
  "note-error", "decision-summary", "review-decision", "decision-confirm", "confirm-title",
  "confirm-summary", "confirm-decision", "cancel-confirm", "decision-status"
];

function createDocument() {
  const nodes = new Map(IDS.map((id) => [id, element(id.startsWith("action-") ? "input" : "div")]));
  const doc = element("#document");
  doc.getElementById = (id) => nodes.get(id) || null;
  doc.createElement = (tag) => element(tag);
  doc._nodes = nodes;
  for (const id of [
    "workspace-view", "detail-view", "decision-confirm", "transfers-view", "trial-reviews-view",
    "list-alert", "list-empty", "list-loading", "detail-retry", "cutoff-field", "session-notice",
    "merge-approval-note"
  ]) {
    nodes.get(id).hidden = true;
  }
  nodes.get("action-approve").value = "Approve";
  nodes.get("action-reject").value = "Reject";
  nodes.get("action-needsinfo").value = "NeedsInfo";
  return doc;
}

async function dispatch(el, type, event = {}) {
  event.preventDefault = () => { event.defaultPrevented = true; };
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
    headers: headerBag(extra.headers),
    json: async () => extra.json
  };
}

function jsonResponse(payload, status = 200) {
  return http(status, { headers: { "content-type": "application/json" }, json: payload });
}

function pageText(doc) {
  return [...doc._nodes.values()].map((node) => node.textContent || "").join("\n");
}

function findAll(el, predicate, found = []) {
  if (predicate(el)) found.push(el);
  for (const child of el.children || []) findAll(child, predicate, found);
  return found;
}

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
  return { promise, resolve, reject };
}

async function flush(times = 4) {
  for (let i = 0; i < times; i += 1) {
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

function subscriptionItem(overrides = {}) {
  return {
    id: "11111111-1111-4111-8111-111111111111",
    directorId: "22222222-2222-4222-8222-222222222222",
    fullName: "مدير اختبار",
    schoolName: "مؤسسة اختبار",
    schoolCode: "ORG-001",
    kind: "Renewal",
    status: "Pending",
    revision: 3,
    createdAt: "2026-12-10T09:00:00.000Z",
    currentLicenseRevision: 0,
    currentLicenseKind: null,
    currentLicenseStartsAt: null,
    currentLicenseEndsAt: null,
    expectedLicenseStartsAt: "2026-12-15T10:00:00.000Z",
    expectedLicenseEndsAt: "2027-12-15T10:00:00.000Z",
    ...overrides
  };
}

function secondItem(overrides = {}) {
  return {
    id: "33333333-3333-4333-8333-333333333333",
    directorId: "44444444-4444-4444-8444-444444444444",
    fullName: "مديرة ثانية",
    schoolName: "مؤسسة ثانية",
    schoolCode: "ORG-002",
    kind: "Purchase",
    status: "Approved",
    revision: 1,
    createdAt: "2026-12-11T09:00:00.000Z",
    ...overrides
  };
}

function schoolItem(overrides = {}) {
  return {
    id: "55555555-5555-4555-8555-555555555555",
    directorId: "66666666-6666-4666-8666-666666666666",
    fullName: "مدير مؤسسة",
    schoolName: "مؤسسة جديدة",
    schoolCode: "ORG-003",
    kind: "Create",
    status: "Pending",
    revision: 2,
    createdAt: "2026-12-12T09:00:00.000Z",
    ...overrides
  };
}

function transferItem(overrides = {}) {
  return {
    id: "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
    directorId: "22222222-2222-4222-8222-222222222222",
    sourceAssignmentId: "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb",
    sourceTenantId: "cccccccc-cccc-4ccc-8ccc-cccccccccccc",
    targetTenantId: null,
    targetAssignmentId: null,
    status: "Requested",
    effectiveStatus: "Requested",
    revision: 2,
    cutoffUtc: null,
    purgeAtUtc: null,
    archiveId: null,
    archiveGeneration: null,
    reason: null,
    createdAt: "2026-12-12T09:00:00.000Z",
    updatedAt: "2026-12-12T10:00:00.000Z",
    ...overrides
  };
}

function trialReviewItem(overrides = {}) {
  return {
    reviewId: "dddddddd-dddd-4ddd-8ddd-dddddddddddd",
    directorId: "22222222-2222-4222-8222-222222222222",
    tenantId: "cccccccc-cccc-4ccc-8ccc-cccccccccccc",
    status: "Pending",
    reason: "suspected_prior_benefit",
    ownerMessage: null,
    revision: 1,
    createdAt: "2026-12-12T09:00:00.000Z",
    decidedAt: null,
    ...overrides
  };
}

function mergeItem(overrides = {}) {
  return {
    id: "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee",
    fullName: "مدير تجربة",
    schoolName: "مؤسسة تجريبية",
    schoolCode: "ORG-TRIAL",
    status: "Pending",
    revision: 2,
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff",
    trialRevision: 5,
    tenantId: "cccccccc-cccc-4ccc-8ccc-cccccccccccc",
    createdAt: "2026-12-01T09:00:00.000Z",
    ...overrides
  };
}

function localInputValue(date) {
  const pad = (n) => String(n).padStart(2, "0");
  return date.getFullYear() + "-" + pad(date.getMonth() + 1) + "-" + pad(date.getDate())
    + "T" + pad(date.getHours()) + ":" + pad(date.getMinutes()) + ":" + pad(date.getSeconds());
}

// Builds a recording fetch. overrides may supply handlers per route kind.
function platformFetch(calls, overrides = {}) {
  const state = {
    loggedIn: overrides.authed === true,
    decided: false,
    ...overrides.state
  };
  return (url, options) => {
    calls.push({ url, options });
    if (url.startsWith("/api/v1/platform/owner/login")) {
      if (overrides.login) return overrides.login(url, options, state);
      state.loggedIn = true;
      return Promise.resolve(jsonResponse({
        ownerId: "99999999-9999-4999-8999-999999999999",
        csrfToken: "csrf-test-token",
        expiresAtUtc: "2026-12-15T12:00:00.000Z"
      }));
    }
    if (url === "/api/v1/platform/owner/me") {
      if (overrides.me) return overrides.me(url, options, state);
      if (!state.loggedIn) return Promise.resolve(http(401));
      // The real /me body has no csrfToken; the stub returns one only to model
      // a session established by login in this same page lifetime (the login
      // response above already proved that shape). Dedicated tests override
      // `me` with the tokenless real shape.
      return Promise.resolve(jsonResponse({
        ownerId: "99999999-9999-4999-8999-999999999999",
        expiresAtUtc: "2026-12-15T12:00:00.000Z",
        csrfToken: "csrf-test-token"
      }));
    }
    if (url === "/api/v1/platform/owner/logout") {
      if (overrides.logout) return overrides.logout(url, options, state);
      state.loggedIn = false;
      return Promise.resolve(http(204));
    }
    if (url === "/api/v1/platform/subscription-requests") {
      if (overrides.subscriptionList) return overrides.subscriptionList(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      return Promise.resolve(jsonResponse({ items: overrides.subscriptionItems ?? [subscriptionItem(), secondItem()] }));
    }
    if (url === "/api/v1/platform/school-requests") {
      if (overrides.schoolList) return overrides.schoolList(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      return Promise.resolve(jsonResponse({ items: overrides.schoolItems ?? [schoolItem()] }));
    }
    if (url.startsWith("/api/v1/platform/subscription-requests/") && !url.endsWith("/decision")) {
      if (overrides.detail) return overrides.detail(url, options, state);
      return Promise.resolve(jsonResponse(subscriptionItem(state.decided ? { status: "Approved", revision: 4 } : {})));
    }
    if (url.startsWith("/api/v1/platform/school-requests/") && !url.endsWith("/decision")) {
      if (overrides.detail) return overrides.detail(url, options, state);
      return Promise.resolve(jsonResponse(schoolItem(state.decided ? { status: "Approved", revision: 3 } : {})));
    }
    if (url.startsWith("/api/v1/platform/transfers/") && !url.endsWith("/confirm")) {
      if (overrides.transferDetail) return overrides.transferDetail(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      return Promise.resolve(jsonResponse(transferItem(state.decided ? { status: "Scheduled", effectiveStatus: "Scheduled", revision: 3 } : {})));
    }
    if (url.startsWith("/api/v1/platform/trial-reviews/") && !url.endsWith("/decision")) {
      if (overrides.trialDetail) return overrides.trialDetail(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      return Promise.resolve(jsonResponse(trialReviewItem(state.decided ? { status: "Suspended", revision: 2 } : {})));
    }
    if (url === "/api/v1/platform/merge-approvals") {
      if (overrides.mergeList) return overrides.mergeList(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      return Promise.resolve(jsonResponse({
        items: overrides.mergeItems ?? [
          mergeItem(),
          mergeItem({
            id: "77777777-7777-4777-8777-777777777777", fullName: "مديرة معتمدة",
            schoolName: "مؤسسة معتمدة", schoolCode: "ORG-TRIAL-2", status: "Approved", revision: 4, trialRevision: 7
          })
        ]
      }));
    }
    if (url.startsWith("/api/v1/platform/merge-approvals/") && !url.endsWith("/decision")) {
      if (overrides.mergeDetail) return overrides.mergeDetail(url, options, state);
      if (!state.loggedIn && overrides.authed !== true) return Promise.resolve(http(401));
      const detailId = decodeURIComponent(url.split("/").pop());
      const approvedSeed = detailId === "77777777-7777-4777-8777-777777777777";
      return Promise.resolve(jsonResponse(mergeItem({
        id: detailId,
        status: state.decided || approvedSeed ? "Approved" : "Pending",
        revision: state.decided ? 3 : approvedSeed ? 4 : 2,
        trialRevision: approvedSeed ? 7 : 5
      })));
    }
    if (url === "/api/v1/platform/decision-challenges") {
      if (overrides.challenge) return overrides.challenge(url, options, state);
      return Promise.resolve(jsonResponse({
        challengeId: "11111111-2222-4333-8444-555555555555",
        proof: "proof-1",
        expiresAtUtc: "2026-12-15T12:05:00.000Z"
      }));
    }
    if (url.endsWith("/confirm")) {
      if (overrides.transferDecision) return overrides.transferDecision(url, options, state);
      state.decided = true;
      return Promise.resolve(jsonResponse(transferItem({ status: "Scheduled", effectiveStatus: "Scheduled", revision: 3 })));
    }
    if (url.endsWith("/decision")) {
      if (overrides.decision) return overrides.decision(url, options, state);
      state.decided = true;
      return Promise.resolve(jsonResponse({ id: "ok", status: "Approved" }));
    }
    return Promise.resolve(http(404));
  };
}

function bindApp({ pathname = "/platform/subscription-requests", fetchImpl, timeoutMs = 5000 } = {}) {
  const doc = createDocument();
  const location = {
    pathname,
    assigned: "",
    assign(url) { this.assigned = url; }
  };
  const historyCalls = [];
  const windowListeners = {};
  const fakeWindow = {
    addEventListener(type, fn) { (windowListeners[type] ||= []).push(fn); }
  };
  const bound = api.bind({
    document: doc,
    fetch: fetchImpl,
    location,
    history: {
      pushState(_state, _title, url) {
        historyCalls.push(url);
        location.pathname = url;
      }
    },
    window: fakeWindow,
    setTimeout,
    clearTimeout,
    AbortController,
    timeoutMs
  });
  return { doc, location, historyCalls, windowListeners, bound };
}

async function login(doc, { contact = "owner@example.test", password = "secret-word", code = "123456" } = {}) {
  doc.getElementById("contact").value = contact;
  doc.getElementById("password").value = password;
  doc.getElementById("code").value = code;
  await dispatch(doc.getElementById("owner-login-form"), "submit");
  await flush();
}

test("static page is an independent Arabic RTL platform document with real nav links and no fake rows", () => {
  const html = readWeb("index.html");
  const css = readWeb("styles.css");
  const js = readWeb("app.js");
  for (const source of [html, css, js]) {
    assert.doesNotMatch(source, /https?:\/\//i);
    assert.doesNotMatch(source, /\/monitor\//i);
    for (const token of [
      "localStorage", "sessionStorage", "indexedDB", "document.cookie", "serviceWorker",
      "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function",
      "WebSocket", "EventSource"
    ]) {
      assert.equal(source.includes(token), false, token);
    }
  }
  assert.match(html, /<html lang="ar" dir="rtl">/);
  assert.match(html, /href="\/platform\/styles\.css"/);
  assert.match(html, /src="\/platform\/app\.js"/);
  assert.match(html, /href="\/platform\/school-requests"/);
  assert.match(html, /href="\/platform\/subscription-requests"/);
  assert.match(html, /href="\/platform\/transfers"/);
  assert.match(html, /href="\/platform\/trial-reviews"/);
  assert.match(html, /href="\/platform\/merge-approvals"/);
  assert.match(html, /href="\/platform\/beneficiaries"/);
  assert.match(html, /id="merge-approval-note"[^>]*hidden/);
  assert.match(html, /يعاين المدير النقل ويؤكّد النقل الفعلي منفصلًا في تطبيق Windows/);
  assert.match(html, /لا يُعتمد أي طلب تلقائيًا/);
  assert.match(html, /لا يوجد رفض في هذه الصفحة/);
  // Beneficiaries is the separate server page, never an SPA section here.
  assert.doesNotMatch(html, /id="beneficiaries-view"/);
  assert.doesNotMatch(js, /\/api\/v1\/platform\/beneficiaries/);
  assert.doesNotMatch(js, /beneficiaries-list/);
  assert.doesNotMatch(html, /<li[\s>]/i);
  assert.doesNotMatch(html, /<style[\s>]/i);
  assert.doesNotMatch(html, /\sstyle\s*=/i);
  assert.doesNotMatch(html, /tabindex="[1-9]/);
  for (const id of [
    "contact", "password", "code", "search-input", "status-filter", "kind-filter",
    "message-input", "payment-input", "note-input", "cutoff-input", "decision-code",
    "logout-button", "transfer-id-input", "trial-id-input",
    "decision-form", "decision-confirm"
  ]) {
    assert.match(html, new RegExp("id=\"" + id + "\""), id);
  }
  for (const id of [
    "contact", "password", "code", "search-input", "status-filter", "kind-filter",
    "message-input", "payment-input", "note-input", "cutoff-input", "decision-code",
    "transfer-id-input", "trial-id-input"
  ]) {
    assert.match(html, new RegExp("for=\"" + id + "\""), "label for " + id);
  }
  assert.match(html, /id="payment-input"[^>]*maxlength="200"/);
  assert.match(html, /id="cutoff-input"[^>]*type="datetime-local"/);
  for (const value of ["Approve", "Reject", "NeedsInfo"]) {
    assert.match(html, new RegExp("value=\"" + value + "\""), value);
  }
  assert.match(html, /aria-live="polite"/);
  assert.match(html, /aria-live="assertive"/);
  assert.match(html, /role="status"/);
  assert.match(css, /:focus-visible/);
  assert.match(css, /prefers-reduced-motion/);
  assert.match(css, /forced-colors/);
  assert.match(css, /@media \(max-width: 40rem\)/);
  assert.match(js, /\/api\/v1\/platform\/owner\/login/);
  assert.match(js, /\/api\/v1\/platform\/owner\/logout/);
  assert.match(js, /\/api\/v1\/platform\/owner\/me/);
  assert.match(js, /\/api\/v1\/platform\/decision-challenges/);
  assert.match(js, /X-CSRF-Token/);
  assert.match(js, /Idempotency-Key/);
  assert.match(js, /AbortController/);
  assert.match(css, /\.lookup-form/);
  assert.match(css, /\.workspace-actions/);
  assert.match(css, /\.merge-note/);
  assert.match(js, /"merge-approvals"/);
  assert.doesNotMatch(js, /merge-approvals[^"'\n]*\/reject/i);
});

test("pure helpers validate login, routes, items, filters and decision payloads exactly", () => {
  assert.equal(api.normalizeCode("123 456"), "123456");
  assert.equal(api.normalizeCode("١٢٣ ۴۵۶"), "123456");
  assert.equal(api.validateOwnerLogin(" ", "x", "123456").field, "contact");
  assert.equal(api.validateOwnerLogin("a@b.test", "", "123456").field, "password");
  assert.equal(api.validateOwnerLogin("a@b.test", "x", "12345").field, "code");
  const validLogin = api.validateOwnerLogin("  a@b.test ", " pw ", "12-34-56");
  assert.deepEqual({ ...validLogin.body }, { contact: "a@b.test", password: " pw ", code: "123456" });

  assert.equal(api.interpretLogin(200, { csrfToken: "tok-1" }).csrfToken, "tok-1");
  assert.equal(api.interpretLogin(200, {}).ok, false);
  // The real login contract is 200 {ownerId, csrfToken, expiresAtUtc}; a
  // tokenless 204 can never authorize a decision.
  assert.equal(api.interpretLogin(204, null).ok, false);
  assert.equal(api.interpretLogin(204, null).kind, "shape");
  assert.equal(api.interpretLogin(401, null).kind, "denied");
  assert.equal(api.interpretLogin(429, null, "30").retryAfterSeconds, 30);
  assert.equal(api.interpretLogin(429, null, "soon").retryAfterSeconds, null);

  assert.deepEqual({ ...api.interpretMe({ ownerId: "o-1", expiresAtUtc: "2026-12-15T12:00:00Z" }) }, {
    ownerId: "o-1", expiresAtUtc: "2026-12-15T12:00:00Z", csrfToken: ""
  });
  assert.equal(api.interpretMe(200, { ownerId: "o-1", expiresAtUtc: "2026-12-15T12:00:00Z", csrfToken: "t" }).csrfToken, "t");
  assert.equal(api.interpretMe(401, { ownerId: "o-1", expiresAtUtc: "2026-12-15T12:00:00Z" }), null);
  assert.equal(api.interpretMe({ ownerId: "o-1" }), null);
  assert.equal(api.interpretMe(null), null);
  assert.equal(api.interpretLogout(204).clearSession, true);
  assert.equal(api.interpretLogout(401).clearSession, true);
  assert.equal(api.interpretLogout(500).clearSession, false);
  assert.equal(api.isGuidText("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), true);
  assert.equal(api.isGuidText("ليس-معرفًا"), false);
  assert.equal(api.validateDecisionCode("654 321").code, "654321");
  assert.equal(api.validateDecisionCode("12345").ok, false);
  assert.equal(api.validateDecisionCode("").field, "code");

  assert.deepEqual({ ...api.routeFromPath("/platform/") }, {
    view: "requests", resource: "subscription-requests", path: "/platform/subscription-requests"
  });
  assert.equal(api.routeFromPath("/platform/school-requests").resource, "school-requests");
  assert.deepEqual({ ...api.routeFromPath("/platform/beneficiaries") }, {
    view: "external", resource: "beneficiaries", path: "/platform/beneficiaries"
  });
  assert.equal(api.routeFromPath("/platform/transfers").resource, "transfers");
  assert.equal(api.routeFromPath("/platform/transfers").view, "transfers");
  assert.equal(api.routeFromPath("/platform/trial-reviews").resource, "trial-reviews");
  assert.equal(api.routeFromPath("/platform/trial-reviews").view, "trial-reviews");
  assert.equal(api.routeFromPath("/platform/unknown").resource, "subscription-requests");

  const secret = "سر-لا-يظهر";
  const interpreted = api.interpretItems({
    items: [
      { ...subscriptionItem(), internalNote: secret, passwordHash: secret },
      { id: "", status: "Pending", kind: "Renewal", revision: 1, createdAt: "2026-12-10T00:00:00Z" },
      { ...secondItem(), revision: "ليس-رقمًا" },
      null
    ]
  });
  assert.equal(interpreted.items.length, 1);
  assert.equal(interpreted.dropped, 3);
  assert.equal(JSON.stringify(interpreted).includes(secret), false);
  assert.deepEqual(Object.keys(interpreted.items[0]), [
    "id", "directorId", "fullName", "schoolName", "schoolCode", "kind", "status", "revision", "createdAt"
  ]);
  assert.equal(api.interpretItems({ items: "x" }), null);
  assert.equal(api.interpretItems(null), null);

  const detail = api.interpretDetail({ item: { ...subscriptionItem(), message: "رسالة" } });
  assert.equal(detail.message, "رسالة");
  assert.equal(api.interpretDetail(subscriptionItem(), "معرف-آخر"), null);
  const schoolDetail = api.interpretDetail({
    ...schoolItem(), kind: "NewSchool", tenantId: null, academy: "الدار البيضاء",
    directorate: "مديرية", commune: "جماعة", cycles: ["ابتدائي", 42, "ثانوي"], message: "أهلًا"
  });
  assert.equal(schoolDetail.academy, "الدار البيضاء");
  assert.deepEqual(schoolDetail.cycles, ["ابتدائي", "ثانوي"]);

  const transfer = api.interpretTransfer(transferItem());
  assert.equal(transfer.id, "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
  assert.equal(transfer.sourceTenantId, "cccccccc-cccc-4ccc-8ccc-cccccccccccc");
  assert.equal(transfer.effectiveStatus, "Requested");
  assert.equal(api.interpretTransfer({ id: "x", status: "Requested", revision: 0, createdAt: "2026-12-12T09:00:00Z" }), null);
  const trial = api.interpretTrialReview(trialReviewItem());
  assert.equal(trial.id, "dddddddd-dddd-4ddd-8ddd-dddddddddddd");
  assert.equal(trial.ownerMessage, "");
  assert.equal(api.interpretTrialReview({ status: "Pending", revision: 1, createdAt: "2026-12-12T09:00:00Z" }), null);

  const pool = [subscriptionItem(), secondItem(), schoolItem()];
  assert.equal(api.filterItems(pool, { query: "org-002" }).length, 1);
  assert.equal(api.filterItems(pool, { status: "Pending" }).length, 2);
  assert.equal(api.filterItems(pool, { kind: "Create" }).length, 1);
  assert.equal(api.filterItems(pool, { from: "2026-12-11", to: "2026-12-11" }).length, 1);
  assert.equal(api.filterItems(pool, { from: "2026-12-12", to: "2026-12-10" }).length, 0);
  assert.equal(api.countPending(pool), 2);

  assert.equal(
    api.buildPayload({ message: "  أ ", paymentRef: " ب ", internalNote: " ج " }),
    "{\"message\":\"أ\",\"paymentRef\":\"ب\",\"internalNote\":\"ج\"}"
  );
  const approvePreview = {
    licenseRevision: 2,
    expectedLicenseStartsAt: "2026-12-15T10:00:00.000Z",
    expectedLicenseEndsAt: "2027-12-15T10:00:00.000Z"
  };
  assert.equal(api.validateDecision("subscription-requests", "Approve", { ...approvePreview, paymentRef: "" }).field, "paymentRef");
  assert.equal(api.validateDecision("subscription-requests", "Approve", { paymentRef: "PAY-1" }).field, "action");
  assert.equal(api.validateDecision("school-requests", "Approve", {}).ok, true);
  assert.equal(api.validateDecision("subscription-requests", "Reject", {}).field, "message");
  assert.equal(api.validateDecision("subscription-requests", "NeedsInfo", { message: "ناقص" }).ok, true);
  assert.equal(api.validateDecision("subscription-requests", "Maybe", {}).field, "action");
  // Server payload shapes differ per module.
  const schoolDecision = api.validateDecision("school-requests", "Reject", {
    message: " ناقص ", paymentRef: "لا-يجب", internalNote: "لا-يجب"
  });
  assert.equal(schoolDecision.payload, "{\"message\":\"ناقص\"}");
  assert.equal(
    api.validateDecision("subscription-requests", "Approve", { ...approvePreview, paymentRef: "x".repeat(201) }).field,
    "paymentRef"
  );
  assert.equal(api.validateDecision("subscription-requests", "Approve", { ...approvePreview, paymentRef: "x".repeat(200) }).ok, true);
  const transferConfirm = api.validateDecision("transfers", "Confirm", {
    cutoffUtc: localInputValue(new Date(Date.now() + 3600000)), reason: " مغادرة "
  });
  assert.equal(transferConfirm.ok, true);
  assert.deepEqual(Object.keys(JSON.parse(transferConfirm.payload)), ["cutoffUtc", "reason"]);
  assert.equal(JSON.parse(transferConfirm.payload).reason, "مغادرة");
  assert.equal(api.validateDecision("transfers", "Confirm", {}).field, "cutoffUtc");
  assert.equal(api.validateDecision("transfers", "Confirm", { cutoffUtc: "2020-01-01T00:00:00" }).field, "cutoffUtc");
  assert.equal(api.validateDecision("transfers", "Reject", {}).field, "message");
  assert.equal(
    api.validateDecision("transfers", "Reject", { message: "سبب" }).payload,
    "{\"reason\":\"سبب\"}"
  );
  assert.equal(api.validateDecision("transfers", "Approve", {}).field, "action");
  const trialDenied = api.validateDecision("trial-reviews", "Denied", { message: "منع" });
  assert.equal(trialDenied.payload, "{\"outcome\":\"Denied\",\"message\":\"منع\"}");
  assert.equal(api.validateDecision("trial-reviews", "Suspended", {}).field, "message");
  assert.equal(
    api.validateDecision("trial-reviews", "Eligible", {}).payload,
    "{\"outcome\":\"Eligible\"}"
  );
  assert.equal(api.validateDecision("trial-reviews", "Denied", { message: "x".repeat(1001) }).field, "message");
  assert.deepEqual([...api.decisionActionsFor("transfers")], ["Confirm", "Reject"]);
  assert.deepEqual([...api.decisionActionsFor("trial-reviews")], ["Eligible", "Denied", "Suspended"]);
  assert.equal(api.decisionUrl("transfers", "id-1"), "/api/v1/platform/transfers/id-1/confirm");
  assert.equal(api.decisionUrl("trial-reviews", "id-1"), "/api/v1/platform/trial-reviews/id-1/decision");
  assert.equal(api.detailUrl("transfers", "id-1"), "/api/v1/platform/transfers/id-1");
  assert.equal(typeof api.newIdempotencyKey(), "string");
  assert.match(api.newIdempotencyKey(), /^[0-9a-f-]{36}$/);

  assert.deepEqual(
    { ...api.buildChallengeBody("subscription-requests", "id-1", 3, "Approve", "{}", "654 321") },
    { resource: "subscription-requests", resourceId: "id-1", revision: 3, action: "Approve", payload: "{}", code: "654321" }
  );
  assert.deepEqual(
    { ...api.buildDecisionBody(3, "ch-1", "proof-1", "Reject", "{}") },
    { revision: 3, challengeId: "ch-1", proof: "proof-1", action: "Reject", payload: "{}" }
  );
  assert.deepEqual(
    { ...api.interpretChallenge({ challengeId: "ch", proof: "pr", expiresAtUtc: "2026-12-15T12:05:00Z" }) },
    { challengeId: "ch", proof: "pr", expiresAtUtc: "2026-12-15T12:05:00Z" }
  );
  assert.equal(api.interpretChallenge({ challengeId: "ch" }), null);

  assert.equal(api.interpretDecisionError(409).kind, "conflict");
  assert.equal(api.interpretDecisionError(409).unknownOutcome, false);
  assert.equal(api.interpretDecisionError(503).unknownOutcome, true);
  assert.equal(api.interpretDecisionError(401).clearSession, true);
  assert.match(api.decisionEffectText("school-requests", "Approve", schoolItem()), /لن يُنشئ/);
  assert.match(api.decisionEffectText("subscription-requests", "Approve", subscriptionItem()), /سيُفعّل الاشتراك/);
  assert.match(api.decisionEffectText("transfers", "Confirm", transferItem()), /وقت القطع/);
  assert.match(api.decisionEffectText("trial-reviews", "Suspended", trialReviewItem()), /تعليق المنحة/);
  assert.equal(api.formatDate("ليس-تاريخًا"), "غير محدد");
  assert.match(api.formatDate("2026-12-10T09:00:00.000Z"), /2026|٢٠٢٦/);
});

test("login posts the exact owner body, keeps the CSRF token for later calls and clears secrets", async () => {
  const calls = [];
  const env = bindApp({ fetchImpl: platformFetch(calls) });
  await env.bound;
  assert.equal(env.doc.getElementById("login-view").hidden, false);
  assert.equal(env.doc.getElementById("workspace-view").hidden, true);

  await login(env.doc, { contact: "", password: "secret-word", code: "123456" });
  assert.equal(calls.filter((call) => call.url.includes("/owner/login")).length, 0);
  assert.match(env.doc.getElementById("login-status").textContent, /وسيلة الاتصال/);
  assert.equal(env.doc.getElementById("contact").focused, true);

  await login(env.doc, { password: "secret-word" });
  const loginCall = calls.find((call) => call.url === "/api/v1/platform/owner/login");
  assert.ok(loginCall);
  assert.equal(loginCall.options.method, "POST");
  assert.equal(loginCall.options.credentials, "same-origin");
  assert.equal(loginCall.options.headers["X-CSRF-Token"], undefined);
  assert.deepEqual(JSON.parse(loginCall.options.body), {
    contact: "owner@example.test", password: "secret-word", code: "123456"
  });
  assert.equal(env.doc.getElementById("password").value, "");
  assert.equal(env.doc.getElementById("code").value, "");
  assert.equal(pageText(env.doc).includes("secret-word"), false);
  assert.equal(env.doc.getElementById("workspace-view").hidden, false);
  assert.equal(env.doc.getElementById("request-list").children.length, 2);
});

test("a denied login stays on the login view and never echoes server text or the password", async () => {
  const calls = [];
  const env = bindApp({
    fetchImpl: platformFetch(calls, {
      login: () => Promise.resolve(http(401, { json: { detail: "تلميذ-سري-99" } }))
    })
  });
  await env.bound;
  await login(env.doc, { password: "secret-word" });
  assert.match(env.doc.getElementById("login-status").textContent, /رُفض الدخول/);
  assert.equal(env.doc.getElementById("workspace-view").hidden, true);
  assert.equal(pageText(env.doc).includes("secret-word"), false);
  assert.equal(pageText(env.doc).includes("تلميذ-سري-99"), false);
});

test("lists render only server items, pending counts and client filters; empty state is honest", async () => {
  const calls = [];
  const env = bindApp({ fetchImpl: platformFetch(calls, { authed: true }) });
  await env.bound;
  const doc = env.doc;
  assert.equal(doc.getElementById("workspace-view").hidden, false);
  assert.match(doc.getElementById("queue-title").textContent, /الاشتراكات/);
  assert.equal(doc.getElementById("nav-subscription-requests").attrs["aria-current"], "page");

  await flush();
  const cards = doc.getElementById("request-list").children;
  assert.equal(cards.length, 2);
  assert.match(pageText(doc), /مؤسسة اختبار/);
  assert.match(pageText(doc), /ORG-002/);
  assert.equal(doc.getElementById("pending-subscription-count").textContent, "1");
  assert.equal(doc.getElementById("pending-school-count").textContent, "1");
  assert.match(doc.getElementById("list-status").textContent, /تم تحميل 2 طلبًا/);

  const kindOptions = doc.getElementById("kind-filter").children.map((node) => node.value);
  assert.deepEqual(kindOptions, ["", "Renewal", "Purchase"]);

  doc.getElementById("search-input").value = "org-002";
  await dispatch(doc.getElementById("search-input"), "input");
  assert.equal(doc.getElementById("request-list").children.length, 1);
  assert.equal(doc.getElementById("list-empty").hidden, true);

  doc.getElementById("search-input").value = "لا-يوجد";
  await dispatch(doc.getElementById("search-input"), "input");
  assert.equal(doc.getElementById("request-list").children.length, 0);
  assert.equal(doc.getElementById("list-empty").hidden, false);

  await dispatch(doc.getElementById("clear-filters"), "click");
  assert.equal(doc.getElementById("request-list").children.length, 2);

  doc.getElementById("status-filter").value = "Pending";
  await dispatch(doc.getElementById("status-filter"), "change");
  assert.equal(doc.getElementById("request-list").children.length, 1);
});

test("the school-requests route loads its own queue", async () => {
  const calls = [];
  const env = bindApp({
    pathname: "/platform/school-requests",
    fetchImpl: platformFetch(calls, { authed: true })
  });
  await env.bound;
  assert.match(env.doc.getElementById("queue-title").textContent, /المؤسسات/);
  assert.equal(env.doc.getElementById("nav-school-requests").attrs["aria-current"], "page");
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/school-requests"));
  assert.match(pageText(env.doc), /مؤسسة جديدة/);
});

test("a failed first load shows an alert with retry and no rows; retry then renders server data", async () => {
  const calls = [];
  let broken = true;
  const env = bindApp({
    fetchImpl: platformFetch(calls, {
      authed: true,
      subscriptionList: () => broken
        ? Promise.resolve(http(500, { json: { detail: "سر-خادم" } }))
        : Promise.resolve(jsonResponse({ items: [subscriptionItem()] }))
    })
  });
  await env.bound;
  assert.equal(env.doc.getElementById("request-list").children.length, 0);
  assert.equal(env.doc.getElementById("list-alert").hidden, false);
  assert.equal(pageText(env.doc).includes("سر-خادم"), false);

  broken = false;
  await dispatch(env.doc.getElementById("retry-button"), "click");
  await flush();
  assert.equal(env.doc.getElementById("request-list").children.length, 1);
  assert.match(env.doc.getElementById("list-status").textContent, /تم تحميل 1 طلبًا/);
});

test("a malformed list payload is an error state, never a crash or invented rows", async () => {
  const calls = [];
  const env = bindApp({
    fetchImpl: platformFetch(calls, {
      authed: true,
      subscriptionList: () => Promise.resolve(jsonResponse({ items: "ليست-قائمة" }))
    })
  });
  await env.bound;
  assert.equal(env.doc.getElementById("request-list").children.length, 0);
  assert.equal(env.doc.getElementById("list-alert").hidden, false);
  assert.match(env.doc.getElementById("list-alert-text").textContent, /لا يمكن قراءتها/);
});

async function openDetail(env) {
  const cards = env.doc.getElementById("request-list").children;
  // First pending card is the subscription sample.
  const pendingCard = cards.find((card) => /مؤسسة اختبار/.test(card.textContent)) || cards[0];
  const button = findAll(pendingCard, (node) => node.tagName === "button")[0];
  await dispatch(button, "click");
  await flush();
}

function setDecisionCode(doc, code = "654321") {
  doc.getElementById("decision-code").value = code;
}

async function freshAuthedEnv(overrides = {}, pathname = "/platform/subscription-requests") {
  const calls = [];
  const env = bindApp({ pathname, fetchImpl: platformFetch(calls, { authed: true, ...overrides }) });
  await env.bound;
  return { env, calls, doc: env.doc };
}

test("detail loads by id and the decision flow challenges then posts the exact payload once", async () => {
  const { env, calls, doc } = await freshAuthedEnv();
  await login(doc);
  await openDetail(env);
  const detailCall = calls.find((call) => call.url === "/api/v1/platform/subscription-requests/11111111-1111-4111-8111-111111111111");
  assert.ok(detailCall);
  assert.match(doc.getElementById("detail-fields").textContent, /مؤسسة اختبار/);
  assert.equal(doc.getElementById("decision-form").hidden, false);

  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "   ";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.match(doc.getElementById("payment-error").textContent, /مرجع التسوية/);

  doc.getElementById("payment-input").value = "PAY-99";
  doc.getElementById("message-input").value = "تم التحقق";
  doc.getElementById("note-input").value = "ملاحظة-داخلية";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.match(doc.getElementById("confirm-summary").textContent, /PAY-99/);
  assert.equal(doc.getElementById("confirm-summary").textContent.includes("ملاحظة-داخلية"), false);

  // No fresh TOTP code yet: no challenge may be created.
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(3);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.match(doc.getElementById("decision-code-error").textContent, /رمز التحقق/);
  assert.equal(doc.getElementById("decision-confirm").hidden, false);

  setDecisionCode(doc, "654 321");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  const challengeCall = calls.find((call) => call.url === "/api/v1/platform/decision-challenges");
  const decisionCall = calls.find((call) => call.url.endsWith("/decision"));
  assert.ok(challengeCall);
  assert.ok(decisionCall);
  assert.equal(challengeCall.options.headers["X-CSRF-Token"], "csrf-test-token");
  assert.equal(decisionCall.options.headers["X-CSRF-Token"], "csrf-test-token");
  assert.equal(typeof decisionCall.options.headers["Idempotency-Key"], "string");
  assert.match(decisionCall.options.headers["Idempotency-Key"], /^[0-9a-f-]{36}$/);
  const expectedPayload = JSON.stringify({ message: "تم التحقق", paymentRef: "PAY-99", internalNote: "ملاحظة-داخلية", licenseRevision: 0 });
  assert.deepEqual(JSON.parse(challengeCall.options.body), {
    resource: "subscription-requests",
    resourceId: "11111111-1111-4111-8111-111111111111",
    revision: 3,
    action: "Approve",
    payload: expectedPayload,
    code: "654321"
  });
  assert.deepEqual(JSON.parse(decisionCall.options.body), {
    revision: 3,
    challengeId: "11111111-2222-4333-8444-555555555555",
    proof: "proof-1",
    action: "Approve",
    payload: expectedPayload
  });
  assert.equal(doc.getElementById("decision-code").value, "");
  assert.match(doc.getElementById("decision-status").textContent, /تم حفظ قرار/);
  assert.equal(doc.getElementById("decision-form").hidden, true);
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.ok(calls.filter((call) => call.url.endsWith("/decision")).length === 1);
});

test("double-clicking confirm cannot create a second challenge or decision", async () => {
  const gate = deferred();
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    decision: (url, options, state) => {
      state.decided = true;
      return gate.promise;
    }
  });
  await openDetail(env);
  doc.getElementById("action-reject").checked = true;
  doc.getElementById("message-input").value = "سبب واضح";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);

  const first = dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(3);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(2);
  assert.equal(calls.filter((call) => call.url.includes("decision-challenges")).length, 1);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
  gate.resolve(jsonResponse({ status: "Rejected" }));
  await first;
  await flush(4);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
});

test("reject without a message is blocked before any challenge is requested", async () => {
  const { env, calls, doc } = await freshAuthedEnv();
  await openDetail(env);
  doc.getElementById("action-reject").checked = true;
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.match(doc.getElementById("message-error").textContent, /سبب الرفض/);
  assert.equal(doc.getElementById("message-input").focused, true);

  doc.getElementById("message-input").value = "معلومات غير مكتملة";
  doc.getElementById("action-needsinfo").checked = true;
  doc.getElementById("action-reject").checked = false;
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.match(doc.getElementById("confirm-summary").textContent, /طلب استكمال|استكمال/);
});

test("a 409 decision response reloads server state instead of resending the old decision", async () => {
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    decision: (url, options, state) => {
      state.decided = true;
      return Promise.resolve(http(409, { json: { detail: "سر-تعارض" } }));
    }
  });
  await openDetail(env);
  const detailCallsBefore = calls.filter((call) => /subscription-requests\/1111/.test(call.url)).length;
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-1";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  assert.match(doc.getElementById("decision-status").textContent, /تغيّرت نسخة الطلب|سبق اتخاذ قرار/);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
  assert.ok(calls.filter((call) => /subscription-requests\/1111/.test(call.url)).length > detailCallsBefore);
  assert.equal(doc.getElementById("decision-form").hidden, true);
  assert.equal(pageText(doc).includes("سر-تعارض"), false);
});

test("a decision timeout is treated as unknown: confirm is discarded and state is reloaded", async () => {
  const calls = [];
  const env = bindApp({
    timeoutMs: 30,
    fetchImpl: platformFetch(calls, {
      authed: true,
      decision: () => new Promise(() => { /* never resolves */ })
    })
  });
  await env.bound;
  const doc = env.doc;
  await openDetail(env);
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-TIMEOUT";
  await dispatch(doc.getElementById("decision-form"), "submit");
  const detailCallsBefore = calls.filter((call) => /subscription-requests\/1111/.test(call.url)).length;
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(4);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
  assert.match(doc.getElementById("decision-status").textContent, /انتهى زمن|قد يكون القرار حُفظ/);
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.ok(calls.filter((call) => /subscription-requests\/1111/.test(call.url)).length > detailCallsBefore);
  // The discarded confirmation cannot resend the consumed proof.
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(3);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
});

test("a failed challenge keeps the confirmation and never sends a decision", async () => {
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    challenge: () => Promise.resolve(http(503))
  });
  await openDetail(env);
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-503";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(4);
  assert.equal(calls.some((call) => call.url.endsWith("/decision")), false);
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.equal(doc.getElementById("confirm-decision").disabled, false);
  assert.match(doc.getElementById("decision-status").textContent, /لم يُرسل القرار بعد/);
});

test("session loss during detail clears every rendered detail and returns to login", async () => {
  const { env, doc } = await freshAuthedEnv({
    authed: true,
    detail: () => Promise.resolve(http(403))
  });
  await openDetail(env);
  assert.equal(doc.getElementById("workspace-view").hidden, true);
  assert.equal(doc.getElementById("login-view").hidden, false);
  assert.equal(doc.getElementById("request-list").children.length, 0);
  assert.equal(doc.getElementById("detail-fields").children.length, 0);
  assert.equal(pageText(doc).includes("مؤسسة اختبار"), false);
  assert.match(doc.getElementById("login-status").textContent, /انتهت جلسة/);
});

test("beneficiaries is a plain external link to the separate server page, never intercepted", async () => {
  const { env, calls, doc } = await freshAuthedEnv({}, "/platform/beneficiaries");
  // The SPA page is never served there by the server; if it somehow loads,
  // it hands off with a plain navigation and fetches nothing at all.
  assert.equal(env.location.assigned, "/platform/beneficiaries");
  assert.equal(calls.length, 0);
  assert.equal(doc.getElementById("workspace-view").hidden, true);

  const authed = await freshAuthedEnv();
  const event = {};
  await dispatch(authed.doc.getElementById("nav-beneficiaries"), "click", event);
  assert.equal(event.defaultPrevented, undefined);
  assert.equal(authed.calls.some((call) => call.url.includes("beneficiaries")), false);
  assert.equal(authed.env.location.assigned, "");
  assert.equal(authed.doc.getElementById("nav-beneficiaries").attrs["aria-current"], undefined);
  void env;
});

test("explicit logout posts with the CSRF token and clears the workspace back to login", async () => {
  const calls = [];
  const env = bindApp({ fetchImpl: platformFetch(calls) });
  await env.bound;
  await login(env.doc);
  const doc = env.doc;
  assert.equal(doc.getElementById("request-list").children.length, 2);

  await dispatch(doc.getElementById("logout-button"), "click");
  await flush(5);
  const logoutCall = calls.find((call) => call.url === "/api/v1/platform/owner/logout");
  assert.ok(logoutCall);
  assert.equal(logoutCall.options.method, "POST");
  assert.equal(logoutCall.options.headers["X-CSRF-Token"], "csrf-test-token");
  assert.equal(doc.getElementById("workspace-view").hidden, true);
  assert.equal(doc.getElementById("login-view").hidden, false);
  assert.match(doc.getElementById("login-status").textContent, /تم تسجيل الخروج/);
  assert.equal(doc.getElementById("request-list").children.length, 0);
  assert.equal(doc.getElementById("pending-subscription-count").textContent, "");
  assert.equal(pageText(doc).includes("مؤسسة اختبار"), false);
});

test("a failed logout stays in the workspace and reports the failure", async () => {
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    logout: () => Promise.resolve(http(503))
  });
  void env;
  await dispatch(doc.getElementById("logout-button"), "click");
  await flush(4);
  assert.equal(calls.some((call) => call.url === "/api/v1/platform/owner/logout"), true);
  assert.equal(doc.getElementById("workspace-view").hidden, false);
  assert.match(doc.getElementById("logout-status").textContent, /تعذر|محاولات|إتمام الاتصال/);
  assert.equal(doc.getElementById("logout-button").disabled, false);
});

test("session refresh via /owner/me without a CSRF token is read-only for decisions", async () => {
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    me: () => Promise.resolve(jsonResponse({
      ownerId: "99999999-9999-4999-8999-999999999999",
      expiresAtUtc: "2026-12-15T12:00:00.000Z"
    }))
  });
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/owner/me"));
  assert.equal(doc.getElementById("workspace-view").hidden, false);
  assert.match(doc.getElementById("session-notice").textContent, /رمز الحماية/);
  await openDetail(env);
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-RO";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(4);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.equal(doc.getElementById("workspace-view").hidden, true);
  assert.equal(doc.getElementById("login-view").hidden, false);
  assert.match(doc.getElementById("login-status").textContent, /رمز الحماية/);
});

test("a rejected decision code (401) with a live session keeps the confirmation for a fresh code", async () => {
  let challengeAttempts = 0;
  const { env, calls, doc } = await freshAuthedEnv({
    authed: true,
    challenge: () => {
      challengeAttempts += 1;
      return challengeAttempts === 1
        ? Promise.resolve(http(401))
        : Promise.resolve(jsonResponse({
          challengeId: "11111111-2222-4333-8444-555555555555",
          proof: "proof-1",
          expiresAtUtc: "2026-12-15T12:05:00.000Z"
        }));
    }
  });
  await openDetail(env);
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-RETRY";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc, "000000");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  assert.equal(calls.some((call) => call.url.endsWith("/decision")), false);
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.equal(doc.getElementById("workspace-view").hidden, false);
  assert.match(doc.getElementById("decision-code-error").textContent, /رمز التحقق/);
  assert.equal(doc.getElementById("decision-code").value, "");

  setDecisionCode(doc, "111111");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  assert.equal(calls.filter((call) => call.url.includes("decision-challenges")).length, 2);
  assert.equal(calls.filter((call) => call.url.endsWith("/decision")).length, 1);
  assert.match(doc.getElementById("decision-status").textContent, /تم حفظ قرار/);
});

test("school decisions send only the server message payload, never payment or internal note", async () => {
  const { env, calls, doc } = await freshAuthedEnv({}, "/platform/school-requests");
  await openDetail(env);
  assert.equal(doc.getElementById("payment-field").hidden, true);
  assert.equal(doc.getElementById("note-field").hidden, true);
  doc.getElementById("action-reject").checked = true;
  doc.getElementById("message-input").value = "رمز غير مطابق";
  doc.getElementById("payment-input").value = "PAY-SHOULD-NOT-SEND";
  doc.getElementById("note-input").value = "NOTE-SHOULD-NOT-SEND";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  const challengeCall = calls.find((call) => call.url === "/api/v1/platform/decision-challenges");
  assert.ok(challengeCall);
  const body = JSON.parse(challengeCall.options.body);
  assert.equal(body.resource, "school-requests");
  assert.equal(body.payload, JSON.stringify({ message: "رمز غير مطابق" }));
  assert.equal(calls.some((call) => call.url.endsWith("/school-requests/55555555-5555-4555-8555-555555555555/decision")), true);
});

test("owner transfers load by id and confirm with cutoffUtc, reason, fresh code and idempotency key", async () => {
  const { calls, doc } = await freshAuthedEnv({}, "/platform/transfers");
  assert.equal(doc.getElementById("transfers-view").hidden, false);
  assert.equal(doc.getElementById("nav-transfers").attrs["aria-current"], "page");
  assert.equal(doc.getElementById("detail-view").hidden, true);

  doc.getElementById("transfer-id-input").value = "ليس-معرفًا";
  await dispatch(doc.getElementById("transfer-lookup-form"), "submit");
  assert.match(doc.getElementById("transfer-status").textContent, /معرّفًا صالحًا/);
  assert.equal(calls.some((call) => call.url.includes("/transfers/")), false);

  doc.getElementById("transfer-id-input").value = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
  await dispatch(doc.getElementById("transfer-lookup-form"), "submit");
  await flush(4);
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/transfers/aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"));
  assert.match(doc.getElementById("detail-fields").textContent, /cccccccc-cccc-4ccc-8ccc-cccccccccccc/);
  assert.equal(doc.getElementById("decision-form").hidden, false);
  assert.equal(doc.getElementById("cutoff-field").hidden, false);
  assert.equal(doc.getElementById("payment-field").hidden, true);
  assert.equal(doc.getElementById("action-approve").value, "Confirm");
  assert.equal(doc.getElementById("action-reject").value, "Reject");
  assert.equal(doc.getElementById("action-needsinfo").hidden, true);

  const cutoffLocal = localInputValue(new Date(Date.now() + 3600000));
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("cutoff-input").value = cutoffLocal;
  doc.getElementById("message-input").value = "مغادرة مؤكدة";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  setDecisionCode(doc, "222222");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);

  const challengeCall = calls.find((call) => call.url === "/api/v1/platform/decision-challenges");
  const confirmCall = calls.find((call) => call.url.endsWith("/confirm"));
  assert.ok(challengeCall);
  assert.ok(confirmCall);
  const challengeBody = JSON.parse(challengeCall.options.body);
  assert.equal(challengeBody.resource, "transfers");
  assert.equal(challengeBody.resourceId, "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
  assert.equal(challengeBody.action, "Confirm");
  assert.equal(challengeBody.code, "222222");
  const payload = JSON.parse(challengeBody.payload);
  assert.equal(payload.reason, "مغادرة مؤكدة");
  assert.equal(Math.abs(Date.parse(payload.cutoffUtc) - Date.parse(cutoffLocal)), 0);
  assert.match(confirmCall.options.headers["Idempotency-Key"], /^[0-9a-f-]{36}$/);
  assert.deepEqual(JSON.parse(confirmCall.options.body).payload, challengeBody.payload);
  assert.match(doc.getElementById("decision-status").textContent, /تم حفظ قرار/);
});

test("trial reviews load by id and suspend with outcome payload, fresh code and /decision route", async () => {
  const { calls, doc } = await freshAuthedEnv({}, "/platform/trial-reviews");
  assert.equal(doc.getElementById("trial-reviews-view").hidden, false);
  assert.equal(doc.getElementById("nav-trial-reviews").attrs["aria-current"], "page");

  doc.getElementById("trial-id-input").value = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
  await dispatch(doc.getElementById("trial-lookup-form"), "submit");
  await flush(4);
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/trial-reviews/dddddddd-dddd-4ddd-8ddd-dddddddddddd"));
  assert.match(doc.getElementById("detail-fields").textContent, /suspected_prior_benefit/);
  assert.equal(doc.getElementById("action-approve").value, "Eligible");
  assert.equal(doc.getElementById("action-reject").value, "Denied");
  assert.equal(doc.getElementById("action-needsinfo").value, "Suspended");

  doc.getElementById("action-needsinfo").checked = true;
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.match(doc.getElementById("message-error").textContent, /المعلنة/);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);

  doc.getElementById("message-input").value = "بانتظار إثبات إضافي";
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc, "333333");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);

  const challengeCall = calls.find((call) => call.url === "/api/v1/platform/decision-challenges");
  const decisionCall = calls.find((call) => call.url.endsWith("/trial-reviews/dddddddd-dddd-4ddd-8ddd-dddddddddddd/decision"));
  assert.ok(challengeCall);
  assert.ok(decisionCall);
  const challengeBody = JSON.parse(challengeCall.options.body);
  assert.equal(challengeBody.resource, "trial-reviews");
  assert.equal(challengeBody.resourceId, "dddddddd-dddd-4ddd-8ddd-dddddddddddd");
  assert.equal(challengeBody.action, "Suspended");
  assert.equal(challengeBody.payload, JSON.stringify({ outcome: "Suspended", message: "بانتظار إثبات إضافي" }));
  assert.equal(challengeBody.code, "333333");
  assert.match(doc.getElementById("decision-status").textContent, /تم حفظ قرار/);
});

test("merge approval pure helpers bind Approve only and the exact workspace payload", () => {
  assert.deepEqual({ ...api.routeFromPath("/platform/merge-approvals") }, {
    view: "requests", resource: "merge-approvals", path: "/platform/merge-approvals"
  });
  assert.deepEqual([...api.decisionActionsFor("merge-approvals")], ["Approve"]);
  assert.equal(api.listUrl("merge-approvals"), "/api/v1/platform/merge-approvals");
  assert.equal(api.decisionUrl("merge-approvals", "id-1"), "/api/v1/platform/merge-approvals/id-1/decision");
  assert.equal(api.detailUrl("merge-approvals", "id-1"), "/api/v1/platform/merge-approvals/id-1");

  const secret = "سر-وجهة-لا-يظهر";
  const parsed = api.interpretMergeApproval({ ...mergeItem(), internalNote: secret, tenantId: null });
  assert.deepEqual(Object.keys(parsed), [
    "id", "fullName", "schoolName", "schoolCode", "status", "revision",
    "workspaceId", "trialRevision", "tenantId", "createdAt"
  ]);
  assert.equal(parsed.tenantId, "");
  assert.equal(JSON.stringify(parsed).includes(secret), false);
  assert.equal(api.interpretMergeApproval(mergeItem({ status: "Approved" })).status, "Approved");
  assert.equal(api.interpretMergeApproval(mergeItem({ status: "Rejected" })), null);
  assert.equal(api.interpretMergeApproval(mergeItem({ workspaceId: "  " })), null);
  assert.equal(api.interpretMergeApproval(mergeItem({ trialRevision: 0 })), null);
  assert.equal(api.interpretMergeApproval(mergeItem({ revision: 0 })), null);
  assert.equal(api.interpretMergeApproval(mergeItem({ createdAt: "ليس-تاريخًا" })), null);
  assert.equal(api.interpretMergeApproval(null), null);
  assert.equal(api.interpretMergeApproval(mergeItem({ trialRevision: "5" })).trialRevision, 5);

  const listed = api.interpretMergeItems({
    items: [mergeItem(), mergeItem({ status: "Rejected" }), null]
  });
  assert.equal(listed.items.length, 1);
  assert.equal(listed.dropped, 2);
  assert.equal(api.interpretMergeItems({ items: "x" }), null);
  assert.equal(api.interpretMergeItems(null), null);

  const expectedPayload = JSON.stringify({
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 5
  });
  assert.equal(
    api.buildPayloadForResource("merge-approvals", "Approve", {
      workspaceId: " ffffffff-ffff-4fff-8fff-ffffffffffff ", trialRevision: 5,
      message: "لا-يجب", paymentRef: "لا-يجب"
    }),
    expectedPayload
  );
  const approved = api.validateDecision("merge-approvals", "Approve", {
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 5,
    message: "نص حر لا يجب إرساله", paymentRef: "لا-يجب", internalNote: "لا-يجب"
  });
  assert.equal(approved.ok, true);
  assert.equal(approved.payload, expectedPayload);
  assert.deepEqual(Object.keys(JSON.parse(approved.payload)), ["workspaceId", "trialRevision"]);
  assert.equal(api.validateDecision("merge-approvals", "Reject", {
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 5
  }).field, "action");
  assert.equal(api.validateDecision("merge-approvals", "NeedsInfo", {
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 5
  }).field, "action");
  assert.equal(api.validateDecision("merge-approvals", "Approve", { workspaceId: "", trialRevision: 5 }).ok, false);
  assert.equal(api.validateDecision("merge-approvals", "Approve", {
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 0
  }).ok, false);
  assert.match(
    api.decisionEffectText("merge-approvals", "Approve", mergeItem()),
    /تطبيق Windows/
  );
  assert.match(
    api.decisionEffectText("merge-approvals", "Approve", mergeItem()),
    /لا ينقل البيانات/
  );
  assert.match(
    api.decisionEffectText("merge-approvals", "Approve", mergeItem()),
    /لا يُعتمد أي طلب تلقائيًا/
  );
});

test("merge approvals queue loads server rows and opening a row never auto-approves", async () => {
  const { calls, doc } = await freshAuthedEnv({}, "/platform/merge-approvals");
  assert.equal(doc.getElementById("nav-merge-approvals").attrs["aria-current"], "page");
  assert.match(doc.getElementById("queue-title").textContent, /اعتماد وجهة النقل من التجربة/);
  assert.match(doc.getElementById("queue-intro").textContent, /تطبيق Windows/);
  assert.equal(doc.getElementById("kind-field").hidden, true);
  assert.equal(doc.getElementById("status-field").hidden, true);
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/merge-approvals" && call.options.method === "GET"));
  assert.equal(doc.getElementById("request-list").children.length, 2);
  assert.match(pageText(doc), /مؤسسة تجريبية/);
  assert.match(pageText(doc), /ffffffff-ffff-4fff-8fff-ffffffffffff/);
  assert.equal(doc.getElementById("pending-merge-count").textContent, "1");
  assert.equal(calls.some((call) => call.options.method === "POST"), false);

  const firstCard = doc.getElementById("request-list").children[0];
  await dispatch(findAll(firstCard, (node) => node.tagName === "button")[0], "click");
  await flush(4);
  assert.ok(calls.some((call) => call.url === "/api/v1/platform/merge-approvals/eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"));
  assert.match(doc.getElementById("detail-fields").textContent, /ffffffff-ffff-4fff-8fff-ffffffffffff/);
  assert.match(doc.getElementById("detail-fields").textContent, /بداية التجربة/);
  // Opening the detail chooses nothing and sends nothing.
  assert.equal(doc.getElementById("action-approve").checked, false);
  assert.equal(doc.getElementById("action-approve").value, "Approve");
  assert.equal(doc.getElementById("action-reject").value, "");
  assert.equal(doc.getElementById("action-reject").hidden, true);
  assert.equal(doc.getElementById("action-needsinfo").value, "");
  assert.equal(doc.getElementById("action-needsinfo").hidden, true);
  assert.equal(doc.getElementById("action-approve-label").textContent, "اعتماد مساحة الوجهة");
  assert.equal(doc.getElementById("decision-form").hidden, false);
  assert.equal(doc.getElementById("message-field").hidden, true);
  assert.equal(doc.getElementById("payment-field").hidden, true);
  assert.equal(doc.getElementById("note-field").hidden, true);
  assert.equal(doc.getElementById("cutoff-field").hidden, true);
  assert.equal(doc.getElementById("merge-approval-note").hidden, false);
  assert.match(doc.getElementById("review-decision").textContent, /مراجعة اعتماد الوجهة/);
  assert.equal(doc.getElementById("cancel-confirm").textContent, "إلغاء التأكيد");
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.equal(calls.some((call) => call.options.method === "POST"), false);
});

test("merge approval challenges as merge-approvals with CSRF + fresh code and posts the exact payload once; cancel sends nothing", async () => {
  const { env, calls, doc } = await freshAuthedEnv({}, "/platform/merge-approvals");
  void env;
  const firstCard = doc.getElementById("request-list").children[0];
  await dispatch(findAll(firstCard, (node) => node.tagName === "button")[0], "click");
  await flush(4);

  // Nothing selected: no challenge may be created.
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.match(doc.getElementById("action-error").textContent, /اختر إجراء/);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);

  doc.getElementById("action-approve").checked = true;
  doc.getElementById("message-input").value = "نص حر لا يجب إرساله";
  doc.getElementById("payment-input").value = "PAY-SHOULD-NOT-SEND";
  doc.getElementById("note-input").value = "NOTE-SHOULD-NOT-SEND";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.match(doc.getElementById("confirm-summary").textContent, /اعتماد مساحة الوجهة/);
  assert.match(doc.getElementById("confirm-summary").textContent, /تطبيق Windows/);
  assert.equal(doc.getElementById("confirm-summary").textContent.includes("نص حر لا يجب إرساله"), false);

  // Cancel before confirming: nothing is sent and the form is editable again.
  await dispatch(doc.getElementById("cancel-confirm"), "click");
  await flush(3);
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.equal(doc.getElementById("decision-fields").disabled, false);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.equal(calls.some((call) => call.options.method === "POST"), false);

  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);

  // No fresh code yet: still nothing sent.
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(3);
  assert.equal(calls.some((call) => call.url.includes("decision-challenges")), false);
  assert.match(doc.getElementById("decision-code-error").textContent, /رمز التحقق/);

  setDecisionCode(doc, "654 321");
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(7);

  const challengeCall = calls.find((call) => call.url === "/api/v1/platform/decision-challenges");
  const decisionCall = calls.find((call) => call.url === "/api/v1/platform/merge-approvals/eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee/decision");
  assert.ok(challengeCall);
  assert.ok(decisionCall);
  assert.equal(challengeCall.options.headers["X-CSRF-Token"], "csrf-test-token");
  assert.equal(decisionCall.options.headers["X-CSRF-Token"], "csrf-test-token");
  assert.match(decisionCall.options.headers["Idempotency-Key"], /^[0-9a-f-]{36}$/);
  const expectedPayload = JSON.stringify({
    workspaceId: "ffffffff-ffff-4fff-8fff-ffffffffffff", trialRevision: 5
  });
  assert.deepEqual(JSON.parse(challengeCall.options.body), {
    resource: "merge-approvals",
    resourceId: "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee",
    revision: 2,
    action: "Approve",
    payload: expectedPayload,
    code: "654321"
  });
  assert.deepEqual(JSON.parse(decisionCall.options.body), {
    revision: 2,
    challengeId: "11111111-2222-4333-8444-555555555555",
    proof: "proof-1",
    action: "Approve",
    payload: expectedPayload
  });
  assert.equal(calls.some((call) => /reject/i.test(call.url) || /reject/i.test(call.options.body || "")), false);
  assert.equal(calls.filter((call) => call.url.endsWith("/merge-approvals/eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee/decision")).length, 1);
  assert.equal(doc.getElementById("decision-code").value, "");
  assert.match(doc.getElementById("decision-status").textContent, /اعتماد مساحة الوجهة/);
  // Server now reports Approved: the decision form closes for this row.
  assert.equal(doc.getElementById("decision-form").hidden, true);
});

test("an already approved merge row is read-only and a malformed merge list shows an honest error", async () => {
  const approved = mergeItem({ status: "Approved", revision: 3 });
  const { calls, doc } = await freshAuthedEnv({
    mergeItems: [approved],
    mergeDetail: () => Promise.resolve(jsonResponse(approved))
  }, "/platform/merge-approvals");
  const card = doc.getElementById("request-list").children[0];
  await dispatch(findAll(card, (node) => node.tagName === "button")[0], "click");
  await flush(4);
  assert.match(doc.getElementById("detail-fields").textContent, /معتمد/);
  assert.equal(doc.getElementById("decision-form").hidden, true);
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.equal(calls.some((call) => call.options.method === "POST"), false);

  const broken = await freshAuthedEnv({
    mergeList: () => Promise.resolve(jsonResponse({ items: "ليست-قائمة" }))
  }, "/platform/merge-approvals");
  assert.equal(broken.doc.getElementById("request-list").children.length, 0);
  assert.equal(broken.doc.getElementById("list-alert").hidden, false);
  assert.match(broken.doc.getElementById("list-alert-text").textContent, /لا يمكن قراءتها/);
});

test("D3 / V14: owner detail renders expected dates and binds licenseRevision into Approve proof; 409 reloads updated revision", async () => {
  let licenseRev = 1;
  let bumpDone = false;
  const { env, calls, doc } = await freshAuthedEnv({
    detail: () => Promise.resolve(jsonResponse(subscriptionItem({
      currentLicenseRevision: licenseRev,
      currentLicenseKind: "Paid",
      currentLicenseStartsAt: "2025-12-15T10:00:00.000Z",
      currentLicenseEndsAt: licenseRev === 1 ? "2026-12-15T10:00:00.000Z" : "2027-12-15T10:00:00.000Z",
      expectedLicenseStartsAt: licenseRev === 1 ? "2026-12-15T10:00:00.000Z" : "2027-12-15T10:00:00.000Z",
      expectedLicenseEndsAt: licenseRev === 1 ? "2027-12-15T10:00:00.000Z" : "2028-12-15T10:00:00.000Z"
    }))),
    decision: () => {
      if (!bumpDone) {
        bumpDone = true;
        licenseRev = 2;
        return Promise.resolve(http(409, { json: { error: "license_revision_changed" } }));
      }
      return Promise.resolve(jsonResponse({ status: "Approved", revision: 4 }));
    }
  });

  await openDetail(env);
  const detailText = doc.getElementById("detail-fields").textContent;
  assert.match(detailText, /نسخة الرصيد الحالي/);
  assert.match(detailText, /1/);
  assert.match(detailText, /البداية المتوقعة عند القبول/);
  assert.match(detailText, /2026/);
  assert.match(detailText, /النهاية المتوقعة عند القبول/);
  assert.match(detailText, /2027/);

  doc.getElementById("action-approve").checked = true;
  await dispatch(doc.getElementById("action-approve"), "change");
  doc.getElementById("payment-input").value = "PAY-D3-1";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, false);
  assert.match(doc.getElementById("decision-summary").textContent, /نسخة الرصيد: 1/);
  assert.match(doc.getElementById("confirm-summary").textContent, /PAY-D3-1/);
  assert.match(doc.getElementById("confirm-summary").textContent, /2026/);
  assert.match(doc.getElementById("confirm-summary").textContent, /2027/);

  // Escape cancels confirmation cleanly and returns focus to #review-decision.
  await dispatch(doc.getElementById("decision-confirm"), "keydown", { key: "Escape" });
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.equal(doc.getElementById("review-decision").focused, true);

  // Re-open confirm and submit stale revision -> 409 license_revision_changed reloads rev 2 + new dates.
  await dispatch(doc.getElementById("decision-form"), "submit");
  setDecisionCode(doc);
  await dispatch(doc.getElementById("confirm-decision"), "click");
  await flush(6);
  const firstChallenge = calls.find((c) => c.url === "/api/v1/platform/decision-challenges");
  assert.equal(JSON.parse(JSON.parse(firstChallenge.options.body).payload).licenseRevision, 1);
  assert.match(doc.getElementById("decision-status").textContent, /نسخة الطلب|الترخيص/);
  assert.match(doc.getElementById("detail-fields").textContent, /2028/);
  assert.equal(doc.getElementById("decision-form").hidden, false);
});

test("D3 / V14: Approve fails closed when server preview dates or licenseRevision are absent", async () => {
  const { env, calls, doc } = await freshAuthedEnv({
    detail: () => Promise.resolve(jsonResponse({
      id: "11111111-1111-4111-8111-111111111111",
      directorId: "22222222-2222-4222-8222-222222222222",
      fullName: "مدير اختبار",
      schoolName: "مؤسسة اختبار",
      schoolCode: "ORG-001",
      kind: "Renewal",
      status: "Pending",
      revision: 3,
      createdAt: "2026-12-10T09:00:00.000Z"
    }))
  });

  await openDetail(env);
  doc.getElementById("action-approve").checked = true;
  doc.getElementById("payment-input").value = "PAY-NO-PREVIEW";
  await dispatch(doc.getElementById("decision-form"), "submit");
  assert.equal(doc.getElementById("decision-confirm").hidden, true);
  assert.equal(calls.some((c) => c.url.includes("decision-challenges")), false);
  assert.match(doc.getElementById("decision-status").textContent, /نسخة الرصيد وتواريخ السريان/);
});
