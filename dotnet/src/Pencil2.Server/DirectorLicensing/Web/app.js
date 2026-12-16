"use strict";

(function () {
  var LOGIN_URL = "/api/v1/platform/owner/login";
  var LOGOUT_URL = "/api/v1/platform/owner/logout";
  var ME_URL = "/api/v1/platform/owner/me";
  var CHALLENGE_URL = "/api/v1/platform/decision-challenges";
  var CSRF_HEADER = "X-CSRF-Token";
  var IDEMPOTENCY_HEADER = "Idempotency-Key";
  var DEFAULT_TIMEOUT_MS = 20000;
  var RESOURCES = ["school-requests", "subscription-requests", "transfers", "trial-reviews", "merge-approvals"];
  var QUEUE_RESOURCES = ["school-requests", "subscription-requests", "merge-approvals"];
  var ACTIONS = ["Approve", "Reject", "NeedsInfo"];
  var BENEFICIARIES_PATH = "/platform/beneficiaries";

  var STATUS_LABELS = {
    Pending: "قيد الانتظار",
    NeedsInfo: "مطلوب استكمال المعلومات",
    Approved: "مقبول",
    Rejected: "مرفوض",
    AwaitingHandover: "بانتظار التسليم",
    Provisioning: "قيد التجهيز",
    WaitingForCredential: "بانتظار بيانات الاعتماد",
    InvitationReady: "الدعوة جاهزة",
    Completed: "مكتمل",
    Requested: "مطلوب",
    Scheduled: "مجدول",
    CutoffEffective: "القطع سارٍ",
    SourceClosed: "المصدر مغلق",
    AwaitingDestination: "بانتظار الوجهة",
    Eligible: "مؤهل",
    Denied: "مرفوض",
    Suspended: "معلّق"
  };

  var ACTION_LABELS = {
    Approve: "قبول وتفعيل",
    Reject: "رفض",
    NeedsInfo: "طلب استكمال معلومات",
    Confirm: "تأكيد وجدولة القطع",
    Eligible: "مؤهل للتجربة",
    Denied: "منع التجربة",
    Suspended: "تعليق المنحة"
  };

  function trimText(value) {
    return String(value ?? "").trim();
  }

  function nonEmptyText(value) {
    if (typeof value !== "string") return null;
    var text = value.trim();
    return text ? text : null;
  }

  function stringOrEmpty(value) {
    return typeof value === "string" ? value : "";
  }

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

  function validateOwnerLogin(contactRaw, passwordRaw, codeRaw) {
    var contact = trimText(contactRaw);
    var password = String(passwordRaw ?? "");
    var code = normalizeCode(codeRaw);
    if (!contact) {
      return { ok: false, field: "contact", message: "أدخل وسيلة الاتصال الخاصة بمالك المنصة." };
    }
    if (contact.length > 254) {
      return { ok: false, field: "contact", message: "وسيلة الاتصال أطول من الحد المقبول." };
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
    return { ok: true, body: { contact: contact, password: password, code: code } };
  }

  function interpretLogin(status, body, retryAfterHeader) {
    if (status === 200 || status === 201) {
      var token = body && typeof body.csrfToken === "string" ? body.csrfToken.trim() : "";
      if (!token) {
        return {
          ok: false, kind: "shape", csrfToken: "",
          message: "أكمل الخادم الدخول دون رمز حماية صالح. لم تُفتح مساحة القرار. أعد المحاولة بعد لحظة."
        };
      }
      return {
        ok: true, kind: "ok", csrfToken: token, message: "",
        ownerId: typeof body.ownerId === "string" ? body.ownerId : "",
        expiresAtUtc: typeof body.expiresAtUtc === "string" ? body.expiresAtUtc : ""
      };
    }
    if (status === 204) {
      // The real login contract answers 200 {ownerId, csrfToken, expiresAtUtc};
      // a tokenless 204 can never authorize a decision, so it is not a login.
      return {
        ok: false, kind: "shape", csrfToken: "",
        message: "أكمل الخادم الدخول دون رمز حماية صالح. لم تُفتح مساحة القرار. أعد المحاولة بعد لحظة."
      };
    }
    if (status === 401) {
      return {
        ok: false, kind: "denied", csrfToken: "",
        message: "رُفض الدخول. راجع وسيلة الاتصال وكلمة المرور ورمز التحقق ثم أعد المحاولة."
      };
    }
    if (status === 403) {
      return {
        ok: false, kind: "forbidden", csrfToken: "",
        message: "رُفض الدخول من هذا الاتصال. افتح لوحة مالك المنصة من عنوانها الآمن ثم أعد المحاولة."
      };
    }
    if (status === 429) {
      var seconds = retrySeconds(retryAfterHeader);
      var wait = seconds === null ? "انتظر ثم أعد المحاولة." : "انتظر " + seconds + " ثانية ثم أعد المحاولة.";
      return { ok: false, kind: "limited", csrfToken: "", retryAfterSeconds: seconds, message: "محاولات كثيرة. " + wait };
    }
    return {
      ok: false, kind: "error", csrfToken: "",
      message: "تعذر إتمام الدخول. لم تُفتح مساحة القرار. أعد المحاولة بعد لحظة."
    };
  }

  // GET /owner/me answers {ownerId, expiresAtUtc} only — notably NO csrfToken,
  // so a session restored by a page reload is read-only for unsafe calls until
  // a fresh login in this page mints a new pair. A csrfToken is still picked
  // up when present so the client follows the server contract if it evolves.
  function interpretMe(statusOrBody, maybeBody) {
    var status = null;
    var body = statusOrBody;
    if (typeof statusOrBody === "number") {
      status = statusOrBody;
      body = maybeBody;
    }
    if (status !== null && (status < 200 || status >= 300)) return null;
    if (!body || typeof body !== "object" || Array.isArray(body)) return null;
    var ownerId = nonEmptyText(body.ownerId);
    var expiresAtUtc = validDateText(body.expiresAtUtc);
    if (!ownerId || !expiresAtUtc) return null;
    var csrfToken = typeof body.csrfToken === "string" && body.csrfToken.trim()
      ? body.csrfToken.trim() : "";
    return { ownerId: ownerId, expiresAtUtc: expiresAtUtc, csrfToken: csrfToken };
  }

  function interpretLogout(status) {
    if (status >= 200 && status < 300) return { ok: true, clearSession: true, kind: "ok" };
    if (status === 401 || status === 403) return { ok: false, clearSession: true, kind: "auth" };
    return { ok: false, clearSession: false, kind: "error" };
  }

  function isGuidText(value) {
    var text = trimText(value);
    if (/^\{[0-9a-fA-F-]{36}\}$/.test(text)) text = text.slice(1, -1);
    return /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/.test(text)
      || /^[0-9a-fA-F]{32}$/.test(text);
  }

  function isResource(value) {
    return RESOURCES.indexOf(value) !== -1;
  }

  function routeFromPath(pathname) {
    var text = String(pathname ?? "/").split("?")[0].split("#")[0];
    while (text.length > 1 && text.charAt(text.length - 1) === "/") {
      text = text.slice(0, -1);
    }
    var segments = text.split("/").filter(function (segment) { return segment.length > 0; });
    var name = segments[0] === "platform" ? (segments[1] || "") : "";
    if (name === "beneficiaries") {
      // /platform/beneficiaries is served by the separate beneficiaries.html
      // page on the server; this SPA must never intercept it.
      return { view: "external", resource: "beneficiaries", path: "/platform/beneficiaries" };
    }
    if (name === "school-requests") {
      return { view: "requests", resource: "school-requests", path: "/platform/school-requests" };
    }
    if (name === "transfers") {
      return { view: "transfers", resource: "transfers", path: "/platform/transfers" };
    }
    if (name === "trial-reviews") {
      return { view: "trial-reviews", resource: "trial-reviews", path: "/platform/trial-reviews" };
    }
    if (name === "merge-approvals") {
      return { view: "requests", resource: "merge-approvals", path: "/platform/merge-approvals" };
    }
    return { view: "requests", resource: "subscription-requests", path: "/platform/subscription-requests" };
  }

  function validRevision(value) {
    if (typeof value === "number" && Number.isSafeInteger(value) && value >= 1) return value;
    if (typeof value === "string" && /^\d+$/.test(value.trim())) {
      var parsed = Number(value.trim());
      if (Number.isSafeInteger(parsed) && parsed >= 1) return parsed;
    }
    return null;
  }

  function validLicenseRevision(value) {
    if (typeof value === "number" && Number.isSafeInteger(value) && value >= 0) return value;
    if (typeof value === "string" && /^\d+$/.test(value.trim())) {
      var parsed = Number(value.trim());
      if (Number.isSafeInteger(parsed) && parsed >= 0) return parsed;
    }
    return null;
  }

  function validDateText(value) {
    if (typeof value !== "string" || !value.trim()) return null;
    var time = Date.parse(value);
    if (Number.isNaN(time)) return null;
    return value.trim();
  }

  function interpretItem(raw) {
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) return null;
    var id = nonEmptyText(raw.id);
    var status = nonEmptyText(raw.status);
    var kind = nonEmptyText(raw.kind);
    var revision = validRevision(raw.revision);
    var createdAt = validDateText(raw.createdAt);
    if (!id || !status || !kind || revision === null || !createdAt) return null;
    return {
      id: id,
      directorId: stringOrEmpty(raw.directorId),
      fullName: stringOrEmpty(raw.fullName),
      schoolName: stringOrEmpty(raw.schoolName),
      schoolCode: stringOrEmpty(raw.schoolCode),
      kind: kind,
      status: status,
      revision: revision,
      createdAt: createdAt
    };
  }

  function interpretItems(payload) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    if (!Array.isArray(payload.items)) return null;
    var items = [];
    var dropped = 0;
    for (var i = 0; i < payload.items.length; i += 1) {
      var item = interpretItem(payload.items[i]);
      if (item) items.push(item);
      else dropped += 1;
    }
    return { items: items, dropped: dropped };
  }

  function interpretDetail(payload, expectedId) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    var candidate = payload;
    if (!interpretItem(payload)) {
      if (payload.item && typeof payload.item === "object") candidate = payload.item;
      else if (payload.request && typeof payload.request === "object") candidate = payload.request;
      else return null;
    }
    var item = interpretItem(candidate);
    if (!item) return null;
    if (expectedId && item.id !== String(expectedId)) return null;
    var extras = ["message", "paymentRef", "internalNote", "tenantId", "academy", "directorate", "commune", "decisionOperationId", "currentLicenseKind"];
    for (var i = 0; i < extras.length; i += 1) {
      if (typeof candidate[extras[i]] === "string") item[extras[i]] = candidate[extras[i]];
    }
    var licenseRevision = validLicenseRevision(candidate.currentLicenseRevision);
    if (licenseRevision !== null) item.currentLicenseRevision = licenseRevision;
    if (Array.isArray(candidate.cycles)) {
      item.cycles = candidate.cycles.filter(function (entry) { return typeof entry === "string"; });
    }
    var dateExtras = [
      "licenseStartsAt", "licenseEndsAt", "decidedAt", "updatedAt",
      "currentLicenseStartsAt", "currentLicenseEndsAt",
      "expectedLicenseStartsAt", "expectedLicenseEndsAt"
    ];
    for (var d = 0; d < dateExtras.length; d += 1) {
      var parsedDate = validDateText(candidate[dateExtras[d]]);
      if (parsedDate) item[dateExtras[d]] = parsedDate;
    }
    if (typeof candidate.decidedBy === "string") item.decidedBy = candidate.decidedBy;
    return item;
  }

  function optionalText(raw, key) {
    if (typeof raw[key] === "string") return raw[key];
    if (raw[key] === null || raw[key] === undefined) return "";
    return "";
  }

  function optionalDate(raw, key) {
    return validDateText(raw[key]) || "";
  }

  // GET /api/v1/platform/transfers/{id} (DirectorTransferResponse). There is
  // no owner list endpoint for transfers: the detail is fetched by id.
  function interpretTransfer(payload) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    var id = nonEmptyText(payload.id);
    var status = nonEmptyText(payload.status);
    var revision = validRevision(payload.revision);
    var createdAt = validDateText(payload.createdAt);
    if (!id || !status || revision === null || !createdAt) return null;
    var generation = typeof payload.archiveGeneration === "number" && Number.isSafeInteger(payload.archiveGeneration)
      ? payload.archiveGeneration : null;
    return {
      id: id,
      directorId: optionalText(payload, "directorId"),
      sourceAssignmentId: optionalText(payload, "sourceAssignmentId"),
      sourceTenantId: optionalText(payload, "sourceTenantId"),
      targetTenantId: optionalText(payload, "targetTenantId"),
      targetAssignmentId: optionalText(payload, "targetAssignmentId"),
      status: status,
      effectiveStatus: optionalText(payload, "effectiveStatus") || status,
      revision: revision,
      cutoffUtc: optionalDate(payload, "cutoffUtc"),
      purgeAtUtc: optionalDate(payload, "purgeAtUtc"),
      archiveId: optionalText(payload, "archiveId"),
      archiveGeneration: generation,
      reason: optionalText(payload, "reason"),
      createdAt: createdAt,
      updatedAt: optionalDate(payload, "updatedAt")
    };
  }

  // GET /api/v1/platform/trial-reviews/{id}. The wire id is `reviewId`, the
  // owner-declared text is `ownerMessage`, and there is no list endpoint.
  function interpretTrialReview(payload) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    var id = nonEmptyText(payload.reviewId) || nonEmptyText(payload.id);
    var status = nonEmptyText(payload.status);
    var revision = validRevision(payload.revision);
    var createdAt = validDateText(payload.createdAt);
    if (!id || !status || revision === null || !createdAt) return null;
    return {
      id: id,
      directorId: optionalText(payload, "directorId"),
      tenantId: optionalText(payload, "tenantId"),
      status: status,
      reason: optionalText(payload, "reason"),
      ownerMessage: optionalText(payload, "ownerMessage"),
      revision: revision,
      createdAt: createdAt,
      decidedAt: optionalDate(payload, "decidedAt")
    };
  }

  // GET /api/v1/platform/merge-approvals and /{id}: one assignment trying to
  // move from its trial workspace to the destination workspace. `id` and
  // `revision` are the assignment's, `createdAt` is the trial start, and
  // `workspaceId` + `trialRevision` are the exact decision payload inputs.
  // Only Pending (awaiting the owner's approval) and Approved exist here.
  function interpretMergeApproval(raw) {
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) return null;
    var id = nonEmptyText(raw.id);
    var status = nonEmptyText(raw.status);
    var revision = validRevision(raw.revision);
    var workspaceId = nonEmptyText(raw.workspaceId);
    var trialRevision = validRevision(raw.trialRevision);
    var createdAt = validDateText(raw.createdAt);
    if (!id || (status !== "Pending" && status !== "Approved") || revision === null
      || !workspaceId || trialRevision === null || !createdAt) return null;
    return {
      id: id,
      fullName: stringOrEmpty(raw.fullName),
      schoolName: stringOrEmpty(raw.schoolName),
      schoolCode: stringOrEmpty(raw.schoolCode),
      status: status,
      revision: revision,
      workspaceId: workspaceId,
      trialRevision: trialRevision,
      tenantId: stringOrEmpty(raw.tenantId),
      createdAt: createdAt
    };
  }

  function interpretMergeItems(payload) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    if (!Array.isArray(payload.items)) return null;
    var items = [];
    var dropped = 0;
    for (var i = 0; i < payload.items.length; i += 1) {
      var item = interpretMergeApproval(payload.items[i]);
      if (item) items.push(item);
      else dropped += 1;
    }
    return { items: items, dropped: dropped };
  }

  function interpretBeneficiaries(payload) {
    var list = null;
    if (Array.isArray(payload)) list = payload;
    else if (payload && typeof payload === "object" && Array.isArray(payload.items)) list = payload.items;
    else return null;
    var items = [];
    var dropped = 0;
    for (var i = 0; i < list.length; i += 1) {
      var raw = list[i];
      if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
        dropped += 1;
        continue;
      }
      var schoolName = stringOrEmpty(raw.schoolName || raw.name);
      var schoolCode = stringOrEmpty(raw.schoolCode || raw.code);
      var id = stringOrEmpty(raw.id);
      if (!schoolName.trim() && !schoolCode.trim() && !id.trim()) {
        dropped += 1;
        continue;
      }
      items.push({
        id: id,
        schoolName: schoolName,
        schoolCode: schoolCode,
        status: stringOrEmpty(raw.status),
        kind: stringOrEmpty(raw.kind || raw.type)
      });
    }
    return { items: items, dropped: dropped };
  }

  function itemDay(createdAt) {
    var match = /^(\d{4}-\d{2}-\d{2})/.exec(String(createdAt ?? ""));
    if (match) return match[1];
    var time = Date.parse(createdAt);
    if (Number.isNaN(time)) return "";
    return new Date(time).toISOString().slice(0, 10);
  }

  function isDateText(value) {
    return /^\d{4}-\d{2}-\d{2}$/.test(String(value ?? ""));
  }

  function filterItems(items, filters) {
    var query = trimText(filters && filters.query).toLowerCase();
    var status = trimText(filters && filters.status);
    var kind = trimText(filters && filters.kind);
    var from = filters && isDateText(filters.from) ? filters.from : "";
    var to = filters && isDateText(filters.to) ? filters.to : "";
    var source = Array.isArray(items) ? items : [];
    return source.filter(function (item) {
      if (status && item.status !== status) return false;
      if (kind && item.kind !== kind) return false;
      if (from || to) {
        var day = itemDay(item.createdAt);
        if (!day) return false;
        if (from && day < from) return false;
        if (to && day > to) return false;
      }
      if (!query) return true;
      var haystack = [item.fullName, item.schoolName, item.schoolCode, item.id, item.directorId, item.kind, item.status, item.workspaceId, item.tenantId]
        .join(" ").toLowerCase();
      return haystack.indexOf(query) !== -1;
    });
  }

  function countPending(items) {
    var source = Array.isArray(items) ? items : [];
    var count = 0;
    for (var i = 0; i < source.length; i += 1) {
      if (source[i] && source[i].status === "Pending") count += 1;
    }
    return count;
  }

  // The exact payload string bound into the decision challenge differs per
  // server module: school decisions carry only {message}; subscription
  // decisions carry {message, paymentRef, internalNote} (paymentRef max 200);
  // transfer confirmations carry {cutoffUtc, reason?} / {reason}; trial
  // reviews carry {outcome, message?} where outcome must equal the action;
  // merge approvals carry {workspaceId, trialRevision} from the server row.
  function buildPayload(inputs) {
    var source = inputs || {};
    return JSON.stringify({
      message: trimText(source.message),
      paymentRef: trimText(source.paymentRef),
      internalNote: trimText(source.internalNote)
    });
  }

  function buildPayloadForResource(resource, action, inputs) {
    var source = inputs || {};
    if (resource === "school-requests") {
      return JSON.stringify({ message: trimText(source.message) });
    }
    if (resource === "transfers") {
      var reason = trimText(source.reason ?? source.message);
      if (action === "Reject") return JSON.stringify({ reason: reason });
      var payload = { cutoffUtc: trimText(source.cutoffUtc) };
      if (reason) payload.reason = reason;
      return JSON.stringify(payload);
    }
    if (resource === "trial-reviews") {
      var trialPayload = { outcome: action };
      var trialMessage = trimText(source.message);
      if (trialMessage) trialPayload.message = trialMessage;
      return JSON.stringify(trialPayload);
    }
    if (resource === "merge-approvals") {
      return JSON.stringify({
        workspaceId: trimText(source.workspaceId),
        trialRevision: validRevision(source.trialRevision)
      });
    }
    if (resource === "subscription-requests" && action === "Approve") {
      return JSON.stringify({
        message: trimText(source.message),
        paymentRef: trimText(source.paymentRef),
        internalNote: trimText(source.internalNote),
        licenseRevision: validLicenseRevision(source.licenseRevision)
      });
    }
    return buildPayload(source);
  }

  var DECISION_ACTIONS = {
    "school-requests": ["Approve", "Reject", "NeedsInfo"],
    "subscription-requests": ["Approve", "Reject", "NeedsInfo"],
    "transfers": ["Confirm", "Reject"],
    "trial-reviews": ["Eligible", "Denied", "Suspended"],
    "merge-approvals": ["Approve"]
  };

  function decisionActionsFor(resource) {
    var actions = DECISION_ACTIONS[resource];
    return actions ? actions.slice() : ACTIONS.slice();
  }

  function validateDecisionCode(value) {
    var code = normalizeCode(value);
    if (!/^\d{6}$/.test(code)) {
      return {
        ok: false, field: "code",
        message: "أدخل رمز التحقق الجديد من ستة أرقام الخاص بهذا القرار قبل إنشاء التحدي."
      };
    }
    return { ok: true, code: code };
  }

  function validateDecision(resource, action, inputs) {
    var source = inputs || {};
    var allowed = decisionActionsFor(resource);
    if (allowed.indexOf(action) === -1) {
      return { ok: false, field: "action", message: "اختر إجراء القرار قبل المراجعة." };
    }
    var message = trimText(source.message);
    if (resource === "transfers") {
      var reason = trimText(source.reason ?? source.message);
      if (reason.length > 2000) {
        return { ok: false, field: "message", message: "سبب القرار أطول من الحد المقبول." };
      }
      if (action === "Reject" && !reason) {
        return { ok: false, field: "message", message: "اذكر سبب رفض النقل في الرسالة إلى المدير قبل تنفيذ القرار." };
      }
      var cutoffUtc = "";
      if (action === "Confirm") {
        var cutoffRaw = trimText(source.cutoffUtc);
        var cutoffTime = cutoffRaw ? Date.parse(cutoffRaw) : NaN;
        if (Number.isNaN(cutoffTime)) {
          return { ok: false, field: "cutoffUtc", message: "حدّد وقت قطع النقل عند التأكيد قبل تنفيذ القرار." };
        }
        if (cutoffTime < Date.now()) {
          return { ok: false, field: "cutoffUtc", message: "وقت القطع في الماضي. اختر وقتًا حاليًا أو مستقبليًا ثم راجع القرار من جديد." };
        }
        cutoffUtc = new Date(cutoffTime).toISOString();
      }
      return {
        ok: true,
        action: action,
        message: reason,
        reason: reason,
        cutoffUtc: cutoffUtc,
        payload: buildPayloadForResource(resource, action, { reason: reason, cutoffUtc: cutoffUtc })
      };
    }
    if (resource === "trial-reviews") {
      if (message.length > 1000) {
        return { ok: false, field: "message", message: "الرسالة المعلنة إلى المدير أطول من الحد المقبول." };
      }
      if ((action === "Denied" || action === "Suspended") && !message) {
        return {
          ok: false, field: "message",
          message: "اذكر الرسالة المعلنة إلى المدير قبل منع التجربة أو تعليق المنحة."
        };
      }
      return {
        ok: true,
        action: action,
        message: message,
        payload: buildPayloadForResource(resource, action, { message: message })
      };
    }
    if (resource === "merge-approvals") {
      // Approve only: the destination workspace and trial revision come from
      // the server row, never from free text. Any other action was already
      // rejected above; there is no reject path for this queue.
      var mergeWorkspaceId = trimText(source.workspaceId);
      var mergeTrialRevision = validRevision(source.trialRevision);
      if (!mergeWorkspaceId || mergeTrialRevision === null) {
        return {
          ok: false, field: "action",
          message: "بيانات مساحة الوجهة أو نسخة التجربة غير صالحة في هذا السجل. أعِد تحميل التفاصيل من الخادم قبل أي اعتماد."
        };
      }
      return {
        ok: true,
        action: action,
        message: "",
        workspaceId: mergeWorkspaceId,
        trialRevision: mergeTrialRevision,
        payload: buildPayloadForResource(resource, action, {
          workspaceId: mergeWorkspaceId, trialRevision: mergeTrialRevision
        })
      };
    }
    var paymentRef = trimText(source.paymentRef);
    var internalNote = trimText(source.internalNote);
    if (message.length > 2000) {
      return { ok: false, field: "message", message: "الرسالة إلى المدير أطول من الحد المقبول." };
    }
    if (resource === "subscription-requests" && paymentRef.length > 200) {
      return { ok: false, field: "paymentRef", message: "مرجع التسوية أطول من الحد المقبول." };
    }
    if (resource === "subscription-requests" && internalNote.length > 2000) {
      return { ok: false, field: "internalNote", message: "الملاحظة الداخلية أطول من الحد المقبول." };
    }
    if ((action === "Reject" || action === "NeedsInfo") && !message) {
      return {
        ok: false, field: "message",
        message: action === "Reject"
          ? "اذكر سبب الرفض في الرسالة إلى المدير قبل تنفيذ القرار."
          : "حدّد المعلومة الناقصة في الرسالة إلى المدير قبل طلب الاستكمال."
      };
    }
    if (action === "Approve" && resource === "subscription-requests" && !paymentRef) {
      return {
        ok: false, field: "paymentRef",
        message: "أدخل مرجع التسوية عند قبول طلب الاشتراك بعد التحقق اليدوي منه."
      };
    }
    if (action === "Approve" && resource === "subscription-requests") {
      var licenseRevision = validLicenseRevision(source.licenseRevision);
      var expectedStart = validDateText(source.expectedLicenseStartsAt);
      var expectedEnd = validDateText(source.expectedLicenseEndsAt);
      if (licenseRevision === null || !expectedStart || !expectedEnd) {
        return {
          ok: false, field: "action",
          message: "تعذر التحقق من نسخة الرصيد وتواريخ السريان المتوقعة من الخادم. أعِد تحميل تفاصيل الطلب قبل التأكيد."
        };
      }
      return {
        ok: true,
        action: action,
        message: message,
        paymentRef: paymentRef,
        internalNote: internalNote,
        licenseRevision: licenseRevision,
        expectedLicenseStartsAt: expectedStart,
        expectedLicenseEndsAt: expectedEnd,
        payload: buildPayloadForResource(resource, action, {
          message: message, paymentRef: paymentRef, internalNote: internalNote, licenseRevision: licenseRevision
        })
      };
    }
    return {
      ok: true,
      action: action,
      message: message,
      paymentRef: paymentRef,
      internalNote: internalNote,
      payload: buildPayloadForResource(resource, action, {
        message: message, paymentRef: paymentRef, internalNote: internalNote
      })
    };
  }

  // POST /decision-challenges requires a FRESH TOTP `code` (six digits) minted
  // for this one decision; a code already spent on login is rejected server-side.
  function buildChallengeBody(resource, resourceId, revision, action, payload, code) {
    return {
      resource: resource,
      resourceId: resourceId,
      revision: revision,
      action: action,
      payload: payload,
      code: normalizeCode(code)
    };
  }

  function newIdempotencyKey() {
    var cryptoObj = typeof globalThis !== "undefined" ? globalThis.crypto : null;
    if (cryptoObj && typeof cryptoObj.randomUUID === "function") return cryptoObj.randomUUID();
    var bytes = new Array(16).fill(0);
    if (cryptoObj && typeof cryptoObj.getRandomValues === "function") {
      cryptoObj.getRandomValues(new Uint8Array(bytes));
    } else {
      for (var i = 0; i < bytes.length; i += 1) bytes[i] = Math.floor(Math.random() * 256);
    }
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    var hex = bytes.map(function (byte) { return byte.toString(16).padStart(2, "0"); }).join("");
    return hex.slice(0, 8) + "-" + hex.slice(8, 12) + "-" + hex.slice(12, 16)
      + "-" + hex.slice(16, 20) + "-" + hex.slice(20);
  }

  function buildDecisionBody(revision, challengeId, proof, action, payload) {
    return {
      revision: revision,
      challengeId: challengeId,
      proof: proof,
      action: action,
      payload: payload
    };
  }

  function interpretChallenge(payload) {
    if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
    var challengeId = nonEmptyText(payload.challengeId);
    var proof = nonEmptyText(payload.proof);
    if (!challengeId || !proof) return null;
    var result = { challengeId: challengeId, proof: proof };
    var expiresAtUtc = validDateText(payload.expiresAtUtc);
    if (expiresAtUtc) result.expiresAtUtc = expiresAtUtc;
    return result;
  }

  function interpretDecisionError(status, retryAfterHeader) {
    if (status === 401 || status === 403) {
      return {
        kind: "auth", clearSession: true, reload: false, unknownOutcome: false,
        message: "انتهت جلسة مالك المنصة أو لم تعد صالحة. أُزيلت التفاصيل المعروضة. سجّل الدخول مجددًا قبل أي قرار."
      };
    }
    if (status === 409) {
      return {
        kind: "conflict", clearSession: false, reload: true, unknownOutcome: false,
        message: "تغيّرت نسخة الطلب أو سبق اتخاذ قرار بشأنه. أُعيد تحميل الحالة الفعلية من الخادم؛ لا تُعد إرسال القرار القديم."
      };
    }
    if (status === 422 || status === 400) {
      return {
        kind: "validation", clearSession: false, reload: false, unknownOutcome: false,
        message: "رفض الخادم مدخلات القرار كما هي. راجع الحقول المعلّمة وصحّحها ثم راجع القرار من جديد."
      };
    }
    if (status === 404) {
      return {
        kind: "notfound", clearSession: false, reload: true, unknownOutcome: false,
        message: "لم يعد هذا الطلب موجودًا على الخادم. حُدّثت القائمة من الخادم."
      };
    }
    if (status === 429) {
      var seconds = retrySeconds(retryAfterHeader);
      return {
        kind: "limited", clearSession: false, reload: false, unknownOutcome: false,
        retryAfterSeconds: seconds,
        message: seconds === null
          ? "محاولات كثيرة. انتظر ثم ارجع إلى مراجعة القرار."
          : "محاولات كثيرة. انتظر " + seconds + " ثانية ثم ارجع إلى مراجعة القرار."
      };
    }
    if (status === 0 || status >= 500) {
      return {
        kind: "unknown", clearSession: false, reload: true, unknownOutcome: true,
        message: "تعذر تأكيد نتيجة القرار من الخادم. قد يكون القرار حُفظ رغم هذا الخطأ. لا تعيد الإرسال قبل إعادة تحميل حالة الطلب من الخادم."
      };
    }
    return {
      kind: "error", clearSession: false, reload: false, unknownOutcome: false,
      message: "تعذر تنفيذ القرار. لم يؤكد الخادم النتيجة. راجع الحالة من الخادم قبل المحاولة من جديد."
    };
  }

  function statusLabel(status) {
    return STATUS_LABELS[status] || String(status ?? "");
  }

  function actionLabel(action) {
    return ACTION_LABELS[action] || String(action ?? "");
  }

  function decisionEffectText(resource, action, item) {
    var name = item && trimText(item.schoolName || item.fullName)
      ? trimText(item.schoolName || item.fullName)
      : "هذا الطلب";
    if (action === "Approve" && resource === "merge-approvals") {
      return "اعتماد مساحة الوجهة لطلب «" + name + "» يثبّت الوجهة المقترحة للنقل من التجربة فقط؛ لا ينقل البيانات ولا يبدّل التكليف بحدّ ذاته. يعاين المدير النقل ويؤكّد النقل الفعلي منفصلًا في تطبيق Windows. لا يُعتمد أي طلب تلقائيًا، ويمكنك إلغاء التأكيد قبل التنفيذ ولن يُرسل شيء.";
    }
    if (action === "Approve" && resource === "subscription-requests") {
      if (item && item.expectedLicenseStartsAt && item.expectedLicenseEndsAt) {
        var revPart = item.currentLicenseRevision !== null && item.currentLicenseRevision !== undefined
          ? " (نسخة الرصيد: " + item.currentLicenseRevision + ")" : "";
        return "قبول طلب «" + name + "» سيُفعّل الاشتراك من "
          + formatDate(item.expectedLicenseStartsAt) + " إلى " + formatDate(item.expectedLicenseEndsAt)
          + revPart + " بعد حفظ القرار على الخادم. لن يُفتح أي ملف مدرسي بهذه الخطوة.";
      }
      return "قبول طلب «" + name + "» سيُفعّل الاشتراك بعد حفظ القرار على الخادم. لن يُفتح أي ملف مدرسي بهذه الخطوة.";
    }
    if (action === "Approve") {
      return "قبول طلب «" + name + "» سيعتمد طلب المؤسسة أو التكليف فقط. لن يُنشئ هذا القبول رصيد اشتراك مدفوعًا.";
    }
    if (action === "Reject") {
      return "رفض طلب «" + name + "» سيصل بالسبب المعلن إلى المدير ولن يغيّر أي رصيد قائم.";
    }
    if (action === "NeedsInfo") {
      return "طلب الاستكمال لطلب «" + name + "» سيعيد الطلب إلى المدير لتصحيح المعلومة الناقصة دون تغيير الرصيد.";
    }
    if (resource === "transfers" && action === "Confirm") {
      return "تأكيد النقل سيثبّت وقت القطع ويجدول إغلاق المصدر؛ لن تتغير فترة رصيد المدير الشخصي بهذا القرار.";
    }
    if (resource === "transfers" && action === "Reject") {
      return "رفض النقل سيصل بالسبب المعلن إلى المدير ولن يغيّر التكليف الحالي.";
    }
    if (resource === "trial-reviews" && action === "Eligible") {
      return "قرار التأهيل سيجعل المدير مؤهلًا للتجربة وقد يخصص مساحة تجربة دون استهلاك أيام التجربة.";
    }
    if (resource === "trial-reviews" && action === "Denied") {
      return "منع التجربة سيصل بالرسالة المعلنة إلى المدير دون سحب أي تكليف قائم.";
    }
    if (resource === "trial-reviews" && action === "Suspended") {
      return "تعليق المنحة سيبقي المراجعة مفتوحة للمتابعة وسيصل بالرسالة المعلنة إلى المدير.";
    }
    return "";
  }

  function formatDate(value) {
    var time = Date.parse(value);
    if (Number.isNaN(time)) return "غير محدد";
    var date = new Date(time);
    try {
      return new Intl.DateTimeFormat("ar-MA-u-ca-gregory", {
        timeZone: "Africa/Casablanca",
        dateStyle: "medium",
        timeStyle: "short"
      }).format(date);
    } catch (ignored) {
      return date.toISOString();
    }
  }

  function listUrl(resource) {
    return "/api/v1/platform/" + resource;
  }

  function detailUrl(resource, id) {
    return listUrl(resource) + "/" + encodeURIComponent(String(id));
  }

  function decisionUrl(resource, id) {
    // Transfers confirm at /confirm; every other owner decision at /decision.
    return detailUrl(resource, id) + (resource === "transfers" ? "/confirm" : "/decision");
  }

  function bind(options) {
    var doc = options && options.document;
    if (!doc || typeof doc.getElementById !== "function" || typeof doc.createElement !== "function") return null;

    var loginView = doc.getElementById("login-view");
    var loginForm = doc.getElementById("owner-login-form");
    var workspaceView = doc.getElementById("workspace-view");
    if (!loginView || !loginForm || !workspaceView) return null;

    var fetchImpl = options.fetch;
    var locationObj = options.location || null;
    var historyObj = options.history || null;
    var windowObj = options.window || null;
    var setTimeoutImpl = options.setTimeout || function (fn, ms) { return setTimeout(fn, ms); };
    var clearTimeoutImpl = options.clearTimeout || function (id) { clearTimeout(id); };
    var AbortCtor = options.AbortController || globalThis.AbortController || null;
    var timeoutMs = options.timeoutMs && options.timeoutMs > 0 ? options.timeoutMs : DEFAULT_TIMEOUT_MS;

    var makeIdempotencyKey = typeof options.newIdempotencyKey === "function"
      ? options.newIdempotencyKey : newIdempotencyKey;

    var el = {};
    var ids = [
      "contact", "contact-error", "password", "password-error", "code", "code-error",
      "login-submit", "login-status", "workspace-title", "queue-title", "queue-intro",
      "refresh-button", "logout-button", "owner-logout-button", "logout-status", "session-notice",
      "nav-school-requests", "nav-subscription-requests", "nav-transfers", "nav-trial-reviews", "nav-merge-approvals", "nav-beneficiaries",
      "pending-school-count", "pending-subscription-count", "pending-merge-count", "status-field", "kind-field",
      "merge-approval-note", "message-field", "requests-view", "filters-form",
      "search-input", "status-filter", "kind-filter", "from-date", "to-date", "clear-filters",
      "list-status", "list-alert", "list-alert-text", "retry-button", "list-loading",
      "list-empty", "request-list", "transfers-view", "transfer-lookup-form", "transfer-id-input",
      "transfer-status", "trial-reviews-view", "trial-lookup-form", "trial-id-input", "trial-status",
      "detail-view", "detail-title",
      "detail-retry", "detail-note", "detail-fields", "detail-status", "decision-form",
      "decision-fields", "action-approve", "action-reject", "action-needsinfo", "action-error",
      "action-approve-label", "action-reject-label", "action-needsinfo-label",
      "message-input", "message-error", "message-label", "message-hint",
      "payment-input", "payment-error", "payment-label", "payment-field",
      "note-input", "note-error", "note-label", "note-field",
      "cutoff-input", "cutoff-error", "cutoff-label", "cutoff-field",
      "decision-code", "code-input", "decision-code-error",
      "decision-summary", "review-decision", "decision-confirm",
      "confirm-title", "confirm-summary", "confirm-decision", "cancel-confirm", "decision-status"
    ];
    for (var idIndex = 0; idIndex < ids.length; idIndex += 1) {
      el[ids[idIndex]] = doc.getElementById(ids[idIndex]);
    }
    // Aliases: the TOTP input and the logout button each have one obvious id
    // in the page; accept the alternate spelling if a host page provides it.
    if (!el["decision-code"]) el["decision-code"] = el["code-input"] || null;
    else el["code-input"] = el["decision-code"];
    if (!el["logout-button"]) el["logout-button"] = el["owner-logout-button"] || null;
    else el["owner-logout-button"] = el["logout-button"];

    var state = {
      route: routeFromPath(locationObj && locationObj.pathname),
      csrfToken: "",
      ownerId: "",
      sessionExpiresAtUtc: "",
      items: [],
      loadedOnce: false,
      stale: false,
      selected: null,
      loginInFlight: false,
      logoutInFlight: false,
      listInFlight: false,
      detailInFlight: false,
      decisionInFlight: false,
      pendingDecision: null,
      decisionLocked: false
    };
    var listSeq = 0;
    var detailSeq = 0;
    var countsSeq = 0;

    function setText(node, text) {
      if (node) node.textContent = text ?? "";
    }

    function focusNode(node) {
      if (node && typeof node.focus === "function") node.focus();
    }

    function clearFieldError(field) {
      var map = {
        contact: ["contact", "contact-error"],
        password: ["password", "password-error"],
        code: ["code", "code-error"],
        action: ["action-approve", "action-error"],
        message: ["message-input", "message-error"],
        paymentRef: ["payment-input", "payment-error"],
        internalNote: ["note-input", "note-error"],
        cutoffUtc: ["cutoff-input", "cutoff-error"],
        decisionCode: ["decision-code", "decision-code-error"]
      };
      var pair = map[field];
      if (!pair) return;
      var input = el[pair[0]];
      var error = el[pair[1]];
      setText(error, "");
      if (input && typeof input.removeAttribute === "function") input.removeAttribute("aria-invalid");
    }

    function showFieldError(field, message, statusNode) {
      setText(statusNode, message);
      var map = {
        contact: ["contact", "contact-error"],
        password: ["password", "password-error"],
        code: ["code", "code-error"],
        action: ["action-approve", "action-error"],
        message: ["message-input", "message-error"],
        paymentRef: ["payment-input", "payment-error"],
        internalNote: ["note-input", "note-error"],
        cutoffUtc: ["cutoff-input", "cutoff-error"],
        decisionCode: ["decision-code", "decision-code-error"]
      };
      var pair = map[field];
      if (!pair) return;
      var input = el[pair[0]];
      var error = el[pair[1]];
      setText(error, message);
      if (input && typeof input.setAttribute === "function") input.setAttribute("aria-invalid", "true");
      focusNode(input);
    }

    function makeTimeoutError() {
      var error = new Error("timeout");
      error.code = "timeout";
      error.isTimeout = true;
      return error;
    }

    function headerValue(response, name) {
      if (!response || !response.headers || typeof response.headers.get !== "function") return null;
      return response.headers.get(name);
    }

    function fetchJson(url, init) {
      var controller = null;
      var requestInit = init || {};
      if (AbortCtor) {
        try {
          controller = new AbortCtor();
          requestInit.signal = controller.signal;
        } catch (ignored) {
          controller = null;
        }
      }
      var timerId = null;
      var timedOut = false;
      var timeoutPromise = new Promise(function (resolve, reject) {
        timerId = setTimeoutImpl(function () {
          timedOut = true;
          if (controller && typeof controller.abort === "function") {
            try { controller.abort(); } catch (ignored) { /* already settled */ }
          }
          reject(makeTimeoutError());
        }, timeoutMs);
      });
      var fetchPromise = Promise.resolve().then(function () {
        return fetchImpl(url, requestInit);
      }).then(function (response) {
        return Promise.resolve()
          .then(function () {
            if (response && response.status !== 204 && typeof response.json === "function") {
              return response.json();
            }
            return null;
          })
          .catch(function () { return null; })
          .then(function (body) {
            return {
              status: response && typeof response.status === "number" ? response.status : 0,
              body: body,
              retryAfter: headerValue(response, "Retry-After")
            };
          });
      });
      // The losing branch of the race must never surface as an unhandled rejection.
      fetchPromise.catch(function () { /* raced result decides */ });
      timeoutPromise.catch(function () { /* raced result decides */ });
      return Promise.race([fetchPromise, timeoutPromise]).then(function (result) {
        if (timerId !== null) clearTimeoutImpl(timerId);
        return result;
      }, function (error) {
        if (timerId !== null) clearTimeoutImpl(timerId);
        if (timedOut || (error && error.isTimeout)) throw makeTimeoutError();
        throw error;
      });
    }

    function jsonHeaders(withBody, csrfToken) {
      var headers = { Accept: "application/json" };
      if (withBody) headers["Content-Type"] = "application/json";
      if (csrfToken) headers[CSRF_HEADER] = csrfToken;
      return headers;
    }

    function getJson(url) {
      return fetchJson(url, {
        method: "GET",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: jsonHeaders(false, "")
      });
    }

    function postJson(url, bodyObject, useCsrf, extraHeaders) {
      var headers = jsonHeaders(true, useCsrf ? state.csrfToken : "");
      if (extraHeaders) {
        for (var name in extraHeaders) {
          if (Object.prototype.hasOwnProperty.call(extraHeaders, name)) headers[name] = extraHeaders[name];
        }
      }
      // A null bodyObject sends a header-only POST (logout sends no JSON).
      var init = {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: headers
      };
      if (bodyObject !== null && bodyObject !== undefined) init.body = JSON.stringify(bodyObject);
      else delete headers["Content-Type"];
      return fetchJson(url, init);
    }

    // Re-probes GET /owner/me to tell a dead session (401/403) apart from a
    // rejected decision code/proof (also 401/403 on those endpoints) while the
    // session cookie is still live. Returns true/false, or null when the
    // probe itself is inconclusive. A live probe never replaces the in-memory
    // CSRF token, which /me does not return.
    function sessionStillAlive() {
      return getJson(ME_URL).then(function (result) {
        if (result.status >= 200 && result.status < 300) {
          var me = interpretMe(result.body);
          if (!me) return null;
          state.ownerId = me.ownerId;
          state.sessionExpiresAtUtc = me.expiresAtUtc;
          if (me.csrfToken) state.csrfToken = me.csrfToken;
          updateSessionNotice();
          return true;
        }
        if (isAuthStatus(result.status)) return false;
        return null;
      }).catch(function () { return null; });
    }

    function isAuthStatus(status) {
      return status === 401 || status === 403;
    }

    function httpFailureMessage(status, retryAfter, actionText) {
      var hint = actionText || "أعد المحاولة بعد لحظة.";
      if (status === 404) return "تعذر العثور على البيانات المطلوبة على الخادم. " + hint;
      if (status === 429) {
        var seconds = retrySeconds(retryAfter);
        return seconds === null
          ? "محاولات كثيرة. انتظر ثم " + hint
          : "محاولات كثيرة. انتظر " + seconds + " ثانية ثم " + hint;
      }
      if (status === 0 || status >= 500) {
        return "تعذر إتمام الاتصال بالخادم أو ردّ بخطأ. " + hint;
      }
      return "تعذر إتمام الطلب كما هو. " + hint;
    }

    function networkFailureMessage(error, isDecision) {
      if (error && error.isTimeout) {
        return isDecision
          ? "انتهى زمن انتظار رد الخادم أثناء تنفيذ القرار. قد يكون القرار حُفظ. لا تعيد الإرسال قبل إعادة تحميل حالة الطلب."
          : "انتهى زمن انتظار رد الخادم. لم يُؤكد إتمام الطلب. أعد المحاولة بعد لحظة.";
      }
      return isDecision
        ? "انقطع الاتصال أثناء تنفيذ القرار. قد يكون القرار حُفظ على الخادم. لا تعيد الإرسال قبل إعادة تحميل الحالة."
        : "تعذر الاتصال بالخادم. لم يُؤكد إتمام الطلب. تحقق من الشبكة ثم أعد المحاولة.";
    }

    function showLogin(message, moveFocus) {
      workspaceView.hidden = true;
      loginView.hidden = false;
      setText(el["login-status"], message || "");
      if (el.password) el.password.value = "";
      if (el.code) el.code.value = "";
      if (el["login-submit"]) {
        el["login-submit"].disabled = false;
        el["login-submit"].textContent = "دخول مالك المنصة";
      }
      state.loginInFlight = false;
      state.logoutInFlight = false;
      if (el["logout-button"]) {
        el["logout-button"].disabled = false;
        el["logout-button"].textContent = "تسجيل الخروج";
      }
      if (moveFocus) focusNode(el.contact);
    }

    function updateSessionNotice() {
      var notice = el["session-notice"];
      if (!notice) return;
      if (state.csrfToken) {
        notice.hidden = true;
        setText(notice, "");
        return;
      }
      notice.hidden = false;
      setText(notice, "أُعيدت جلسة سارية من الخادم للاطلاع فقط؛ لا يتضمن رد التحقق من الجلسة رمز الحماية اللازم للقرارات. سجّل الدخول مجددًا من هذه الصفحة قبل أي قرار أو خروج.");
    }

    function clearWorkspaceData() {
      state.csrfToken = "";
      state.ownerId = "";
      state.sessionExpiresAtUtc = "";
      state.items = [];
      state.loadedOnce = false;
      state.stale = false;
      state.selected = null;
      state.pendingDecision = null;
      state.decisionLocked = false;
      state.decisionInFlight = false;
      listSeq += 1;
      detailSeq += 1;
      countsSeq += 1;
      if (el["request-list"]) el["request-list"].replaceChildren();
      if (el["detail-fields"]) el["detail-fields"].replaceChildren();
      if (el["detail-view"]) el["detail-view"].hidden = true;
      if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
      if (el["decision-code"]) el["decision-code"].value = "";
      setText(el["pending-school-count"], "");
      setText(el["pending-subscription-count"], "");
      setText(el["pending-merge-count"], "");
      setText(el["list-status"], "");
      setText(el["detail-status"], "");
      setText(el["decision-status"], "");
      setText(el["logout-status"], "");
      setText(el["transfer-status"], "");
      setText(el["trial-status"], "");
      updateSessionNotice();
    }

    function expireSession(message, moveFocus) {
      clearWorkspaceData();
      showLogin(message || "انتهت جلسة مالك المنصة أو لم تعد صالحة. أُزيلت التفاصيل المعروضة. سجّل الدخول مجددًا.", moveFocus);
    }

    function showWorkspace() {
      workspaceView.hidden = false;
      loginView.hidden = true;
    }

    function queueTitles(resource) {
      if (resource === "merge-approvals") {
        return {
          title: "اعتماد وجهة النقل من التجربة",
          intro: "تكليفات تحاول الانتقال من مساحة التجربة إلى مساحة وجهة بانتظار اعتماد المالك. الاعتماد يثبّت الوجهة فقط ولا ينقل البيانات؛ يعاين المدير النقل ويؤكّده منفصلًا في تطبيق Windows. لا يوجد رفض هنا ولا اعتماد تلقائي."
        };
      }
      if (resource === "school-requests") {
        return {
          title: "طلبات المؤسسات",
          intro: "طلبات إنشاء مؤسسة أو التحاق أو انتقال بانتظار قرار المالك. قبول التكليف وحده لا يمنح رصيد اشتراك."
        };
      }
      return {
        title: "طلبات الاشتراكات",
        intro: "طلبات شراء أو تجديد بانتظار قرار المالك. لا تظهر إلا الطلبات التي يرجعها الخادم."
      };
    }

    function applyRoute(route) {
      state.route = route;
      var isRequests = route.view === "requests";
      var isTransfers = route.view === "transfers";
      var isTrialReviews = route.view === "trial-reviews";
      if (el["requests-view"]) el["requests-view"].hidden = !isRequests;
      if (el["transfers-view"]) el["transfers-view"].hidden = !isTransfers;
      if (el["trial-reviews-view"]) el["trial-reviews-view"].hidden = !isTrialReviews;
      var titles = queueTitles(route.resource);
      setText(el["queue-title"], titles.title);
      setText(el["queue-intro"], titles.intro);
      var isMergeApprovals = isRequests && route.resource === "merge-approvals";
      // Merge rows carry no kind and only Pending/Approved, so the generic
      // kind/status filters do not apply to this queue.
      if (el["kind-field"]) el["kind-field"].hidden = isMergeApprovals;
      if (el["status-field"]) el["status-field"].hidden = isMergeApprovals;
      if (el["request-list"] && typeof el["request-list"].setAttribute === "function") {
        el["request-list"].setAttribute("aria-label", isMergeApprovals
          ? "قائمة طلبات اعتماد وجهة النقل من التجربة"
          : "قائمة الطلبات");
      }
      var navMap = [
        [el["nav-school-requests"], isRequests && route.resource === "school-requests"],
        [el["nav-subscription-requests"], isRequests && route.resource === "subscription-requests"],
        [el["nav-transfers"], isTransfers],
        [el["nav-trial-reviews"], isTrialReviews],
        [el["nav-merge-approvals"], isMergeApprovals]
      ];
      for (var i = 0; i < navMap.length; i += 1) {
        var node = navMap[i][0];
        if (!node || typeof node.setAttribute !== "function") continue;
        if (navMap[i][1]) node.setAttribute("aria-current", "page");
        else if (typeof node.removeAttribute === "function") node.removeAttribute("aria-current");
      }
    }

    function resetDetail() {
      state.selected = null;
      state.pendingDecision = null;
      state.decisionLocked = false;
      if (el["detail-fields"]) el["detail-fields"].replaceChildren();
      if (el["detail-view"]) el["detail-view"].hidden = true;
      if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
      setText(el["detail-note"], "");
      setText(el["detail-status"], "");
      setText(el["decision-status"], "");
      setText(el["decision-summary"], "");
      setText(el["action-error"], "");
      clearFieldError("message");
      clearFieldError("paymentRef");
      clearFieldError("internalNote");
      clearFieldError("cutoffUtc");
      clearFieldError("decisionCode");
      if (el["message-input"]) el["message-input"].value = "";
      if (el["payment-input"]) el["payment-input"].value = "";
      if (el["note-input"]) el["note-input"].value = "";
      if (el["cutoff-input"]) el["cutoff-input"].value = "";
      if (el["decision-code"]) el["decision-code"].value = "";
      var radios = [el["action-approve"], el["action-reject"], el["action-needsinfo"]];
      for (var i = 0; i < radios.length; i += 1) {
        if (radios[i]) radios[i].checked = false;
      }
      setDecisionLocked(false);
    }

    function resetFilters() {
      if (el["search-input"]) el["search-input"].value = "";
      if (el["status-filter"]) el["status-filter"].value = "";
      if (el["kind-filter"]) el["kind-filter"].value = "";
      if (el["from-date"]) el["from-date"].value = "";
      if (el["to-date"]) el["to-date"].value = "";
    }

    function readFilters() {
      return {
        query: el["search-input"] ? el["search-input"].value : "",
        status: el["status-filter"] ? el["status-filter"].value : "",
        kind: el["kind-filter"] ? el["kind-filter"].value : "",
        from: el["from-date"] ? el["from-date"].value : "",
        to: el["to-date"] ? el["to-date"].value : ""
      };
    }

    function setListLoading(loading) {
      if (el["list-loading"]) el["list-loading"].hidden = !loading;
      if (el["request-list"] && typeof el["request-list"].setAttribute === "function") {
        if (loading) el["request-list"].setAttribute("aria-busy", "true");
        else if (typeof el["request-list"].removeAttribute === "function") el["request-list"].removeAttribute("aria-busy");
      }
      if (el["refresh-button"]) el["refresh-button"].disabled = loading;
    }

    function showListAlert(message) {
      setText(el["list-alert-text"], message);
      if (el["list-alert"]) el["list-alert"].hidden = false;
    }

    function hideListAlert() {
      if (el["list-alert"]) el["list-alert"].hidden = true;
      setText(el["list-alert-text"], "");
    }

    function populateKinds(items) {
      var select = el["kind-filter"];
      if (!select || typeof select.replaceChildren !== "function") return;
      var current = select.value || "";
      var seen = {};
      var kinds = [];
      var source = Array.isArray(items) ? items : [];
      for (var i = 0; i < source.length; i += 1) {
        var kind = source[i] && source[i].kind;
        if (kind && !seen[kind]) {
          seen[kind] = true;
          kinds.push(kind);
        }
      }
      var all = doc.createElement("option");
      all.value = "";
      all.textContent = "كل الأنواع";
      var nodes = [all];
      for (var j = 0; j < kinds.length; j += 1) {
        var option = doc.createElement("option");
        option.value = kinds[j];
        option.textContent = kinds[j];
        nodes.push(option);
      }
      select.replaceChildren.apply(select, nodes);
      select.value = seen[current] ? current : "";
    }

    function makeBadge(status) {
      var badge = doc.createElement("span");
      badge.className = "status-badge";
      badge.setAttribute("data-status", status);
      badge.textContent = state.route.resource === "merge-approvals" && status === "Approved"
        ? "معتمد" : statusLabel(status);
      return badge;
    }

    function metaEntry(termText, valueText, ltr) {
      var wrapper = doc.createElement("div");
      var term = doc.createElement("dt");
      term.textContent = termText;
      var value = doc.createElement("dd");
      value.textContent = valueText || "—";
      if (ltr) {
        value.setAttribute("dir", "ltr");
        value.setAttribute("lang", "en");
      }
      wrapper.appendChild(term);
      wrapper.appendChild(value);
      return wrapper;
    }

    function renderList() {
      var list = el["request-list"];
      if (!list) return;
      var filtered = filterItems(state.items, readFilters());
      var cards = [];
      for (var i = 0; i < filtered.length; i += 1) {
        (function (item) {
          var card = doc.createElement("li");
          card.className = "request-card";

          var head = doc.createElement("div");
          head.className = "request-card-head";
          var school = doc.createElement("span");
          school.className = "request-school";
          school.textContent = item.schoolName || item.fullName || "طلب دون اسم مؤسسة";
          head.appendChild(school);
          head.appendChild(makeBadge(item.status));
          card.appendChild(head);

          var meta = doc.createElement("dl");
          meta.className = "request-meta";
          meta.appendChild(metaEntry("اسم المدير", item.fullName || "—"));
          meta.appendChild(metaEntry("رمز المؤسسة", item.schoolCode || "—", true));
          if (state.route.resource === "merge-approvals") {
            meta.appendChild(metaEntry("بداية التجربة", formatDate(item.createdAt)));
            meta.appendChild(metaEntry("نسخة التكليف", String(item.revision)));
            meta.appendChild(metaEntry("مساحة الوجهة", item.workspaceId || "—", true));
            meta.appendChild(metaEntry("نسخة التجربة", String(item.trialRevision)));
            meta.appendChild(metaEntry("معرّف التكليف", item.id, true));
          } else {
            meta.appendChild(metaEntry("النوع", item.kind, true));
            meta.appendChild(metaEntry("تاريخ الطلب", formatDate(item.createdAt)));
            meta.appendChild(metaEntry("معرّف الطلب", item.id, true));
            meta.appendChild(metaEntry("نسخة الطلب", String(item.revision)));
          }
          card.appendChild(meta);

          var button = doc.createElement("button");
          button.className = "button";
          button.type = "button";
          var isMergeCard = state.route.resource === "merge-approvals";
          button.textContent = isMergeCard ? "عرض تفاصيل اعتماد الوجهة" : "عرض تفاصيل الطلب";
          button.setAttribute("aria-label", (isMergeCard ? "عرض تفاصيل اعتماد وجهة النقل من التجربة لـ" : "عرض تفاصيل طلب ")
            + (item.schoolName || item.fullName || item.id));
          button.dataset.id = item.id;
          button.addEventListener("click", function () {
            if (state.decisionInFlight) return;
            return loadDetail(item.id, true, false);
          });
          card.appendChild(button);
          cards.push(card);
        })(filtered[i]);
      }
      list.replaceChildren.apply(list, cards);
      var showEmpty = state.loadedOnce && filtered.length === 0 && state.items.length >= 0;
      if (el["list-empty"]) el["list-empty"].hidden = !showEmpty || !state.loadedOnce;
      if (state.loadedOnce && !state.stale) {
        setText(el["list-status"], "عرض " + filtered.length + " من " + state.items.length + " طلبًا.");
      }
      return filtered.length;
    }

    function setCount(resource, count) {
      var node = resource === "school-requests" ? el["pending-school-count"]
        : resource === "merge-approvals" ? el["pending-merge-count"]
        : el["pending-subscription-count"];
      setText(node, count === null || count === undefined ? "" : String(count));
    }

    function refreshCounts() {
      var seq = ++countsSeq;
      var jobs = [];
      var resources = ["school-requests", "subscription-requests", "merge-approvals"];
      for (var i = 0; i < resources.length; i += 1) {
        (function (resource) {
          if (state.route.view === "requests" && state.route.resource === resource && state.loadedOnce) {
            setCount(resource, countPending(state.items));
            return;
          }
          jobs.push(getJson(listUrl(resource)).then(function (result) {
            if (seq !== countsSeq) return;
            if (isAuthStatus(result.status)) {
              expireSession(null, true);
              return;
            }
            if (result.status < 200 || result.status >= 300) {
              setCount(resource, null);
              return;
            }
            var interpreted = resource === "merge-approvals"
              ? interpretMergeItems(result.body) : interpretItems(result.body);
            setCount(resource, interpreted ? countPending(interpreted.items) : null);
          }).catch(function () {
            if (seq === countsSeq) setCount(resource, null);
          }));
        })(resources[i]);
      }
      return Promise.all(jobs).then(function () { return undefined; });
    }

    function listFailureMessage(result, error) {
      if (error) return networkFailureMessage(error, false);
      if (result.status >= 200 && result.status < 300) {
        return "رجع الخادم ببيانات لا يمكن قراءتها كقائمة طلبات. لم تُعرض أي صفوف افتراضية. أعد المحاولة.";
      }
      return httpFailureMessage(result.status, result.retryAfter, "أعد تحميل القائمة من الخادم.");
    }

    function loadList() {
      if (state.route.view !== "requests") return Promise.resolve();
      var seq = ++listSeq;
      var resource = state.route.resource;
      setListLoading(true);
      hideListAlert();
      setText(el["list-status"], "جارٍ تحميل الطلبات من الخادم…");
      return getJson(listUrl(resource)).then(function (result) {
        if (seq !== listSeq) return undefined;
        setListLoading(false);
        if (isAuthStatus(result.status)) {
          expireSession(null, true);
          return undefined;
        }
        if (result.status >= 200 && result.status < 300) {
          var interpreted = resource === "merge-approvals"
            ? interpretMergeItems(result.body) : interpretItems(result.body);
          if (!interpreted) {
            state.stale = state.loadedOnce;
            showListAlert(listFailureMessage(result, null));
            if (!state.loadedOnce) {
              state.items = [];
              if (el["request-list"]) el["request-list"].replaceChildren();
              if (el["list-empty"]) el["list-empty"].hidden = true;
            }
            setText(el["list-status"], state.loadedOnce ? "البيانات المعروضة من آخر تحميل ناجح." : "تعذر تحميل القائمة.");
            return undefined;
          }
          state.items = interpreted.items;
          state.loadedOnce = true;
          state.stale = false;
          populateKinds(state.items);
          renderList();
          setCount(resource, countPending(state.items));
          var text = "تم تحميل " + state.items.length + " طلبًا. " + countPending(state.items) + " بانتظار القرار.";
          if (interpreted.dropped > 0) {
            text += " تُجاهل " + interpreted.dropped + " سجلًا غير صالح أعاده الخادم.";
          }
          setText(el["list-status"], text);
          refreshCounts();
          return undefined;
        }
        if (state.loadedOnce) {
          state.stale = true;
          showListAlert(listFailureMessage(result, null) + " البيانات المعروضة من آخر تحميل ناجح وقد تكون قديمة.");
          setText(el["list-status"], "تعذر التحديث. البيانات المعروضة قديمة.");
        } else {
          showListAlert(listFailureMessage(result, null));
          setText(el["list-status"], "تعذر تحميل القائمة.");
          if (el["list-empty"]) el["list-empty"].hidden = true;
        }
        return undefined;
      }).catch(function (error) {
        if (seq !== listSeq) return;
        setListLoading(false);
        if (state.loadedOnce) {
          state.stale = true;
          showListAlert(networkFailureMessage(error, false) + " البيانات المعروضة من آخر تحميل ناجح وقد تكون قديمة.");
          setText(el["list-status"], "تعذر التحديث. البيانات المعروضة قديمة.");
        } else {
          showListAlert(networkFailureMessage(error, false));
          setText(el["list-status"], "تعذر تحميل القائمة.");
          if (el["list-empty"]) el["list-empty"].hidden = true;
        }
      });
    }

    function loadCurrent() {
      if (state.route.view === "requests") {
        return loadList();
      }
      if (state.route.view === "transfers" || state.route.view === "trial-reviews") {
        // No owner list endpoint exists for either resource: refresh reloads
        // the detail already fetched by id, or asks for an id first.
        if (state.selected) {
          return loadDetail(state.selected.id, false, state.decisionLocked);
        }
        var statusNode = state.route.view === "transfers" ? el["transfer-status"] : el["trial-status"];
        setText(statusNode, "أدخل معرّف العنصر من الخادم ثم اختر «عرض التفاصيل».");
        return refreshCounts();
      }
      return Promise.resolve();
    }

    function setDecisionLocked(locked) {
      state.decisionLocked = !!locked;
      if (el["decision-fields"]) el["decision-fields"].disabled = !!locked;
      if (el["review-decision"]) el["review-decision"].disabled = !!locked;
    }

    function actionRadios() {
      return [el["action-approve"], el["action-reject"], el["action-needsinfo"]];
    }

    function currentAction() {
      var radios = actionRadios();
      for (var i = 0; i < radios.length; i += 1) {
        if (radios[i] && radios[i].checked) {
          return radios[i].value || ["Approve", "Reject", "NeedsInfo"][i] || "";
        }
      }
      return "";
    }

    function readDecisionInputs() {
      return {
        action: currentAction(),
        message: el["message-input"] ? el["message-input"].value : "",
        paymentRef: el["payment-input"] ? el["payment-input"].value : "",
        internalNote: el["note-input"] ? el["note-input"].value : "",
        reason: el["message-input"] ? el["message-input"].value : "",
        cutoffUtc: el["cutoff-input"] ? el["cutoff-input"].value : "",
        workspaceId: state.selected && typeof state.selected.workspaceId === "string" ? state.selected.workspaceId : "",
        trialRevision: state.selected ? state.selected.trialRevision : null,
        licenseRevision: state.selected ? state.selected.currentLicenseRevision : null,
        expectedLicenseStartsAt: state.selected ? state.selected.expectedLicenseStartsAt : "",
        expectedLicenseEndsAt: state.selected ? state.selected.expectedLicenseEndsAt : ""
      };
    }

    // Relabels the three decision radios and shows only the fields the
    // selected resource's server contract actually consumes.
    function configureDecisionForm(resource) {
      var actions = decisionActionsFor(resource);
      var radios = actionRadios();
      var labels = [el["action-approve-label"], el["action-reject-label"], el["action-needsinfo-label"]];
      var wrappers = [];
      for (var i = 0; i < radios.length; i += 1) {
        var wrap = radios[i] && radios[i].parentElement ? radios[i].parentElement : null;
        wrappers.push(wrap);
      }
      for (var j = 0; j < radios.length; j += 1) {
        if (radios[j]) radios[j].value = actions[j] || "";
        if (labels[j]) {
          setText(labels[j], !actions[j] ? ""
            : resource === "merge-approvals" && actions[j] === "Approve" ? "اعتماد مساحة الوجهة"
            : actionLabel(actions[j]));
        }
        if (wrappers[j]) wrappers[j].hidden = !actions[j];
        else if (radios[j]) radios[j].hidden = !actions[j];
      }
      var isSubscription = resource === "subscription-requests";
      var isTransfer = resource === "transfers";
      var isMergeApprovals = resource === "merge-approvals";
      if (el["payment-field"]) el["payment-field"].hidden = !isSubscription;
      if (el["note-field"]) el["note-field"].hidden = !isSubscription;
      if (el["cutoff-field"]) el["cutoff-field"].hidden = !isTransfer;
      if (el["message-field"]) el["message-field"].hidden = isMergeApprovals;
      if (el["merge-approval-note"]) el["merge-approval-note"].hidden = !isMergeApprovals;
      if (el["decision-title"]) {
        setText(el["decision-title"], isMergeApprovals ? "اعتماد وجهة النقل من التجربة" : "قرار المالك");
      }
      if (el["review-decision"]) {
        setText(el["review-decision"], isMergeApprovals ? "مراجعة اعتماد الوجهة قبل التأكيد" : "مراجعة القرار قبل التأكيد");
      }
      if (el["cancel-confirm"]) {
        setText(el["cancel-confirm"], isMergeApprovals ? "إلغاء التأكيد" : "رجوع إلى تعديل القرار");
      }
      if (el["message-label"]) {
        setText(el["message-label"], isTransfer
          ? "سبب القرار إلى المدير"
          : resource === "trial-reviews" ? "الرسالة المعلنة إلى المدير" : "الرسالة إلى المدير");
      }
      if (el["message-hint"]) {
        setText(el["message-hint"], isTransfer
          ? "سبب الرفض مطلوب. عند التأكيد يُحفظ السبب إن كُتب مع وقت القطع."
          : resource === "trial-reviews"
            ? "مطلوبة عند المنع أو التعليق (حتى 1000 حرف)، واختيارية عند التأهيل."
            : resource === "school-requests"
              ? "سبب الرفض أو تحديد المعلومة الناقصة. تصل هذه الرسالة إلى المدير صاحب الطلب."
              : "سبب الرفض أو تحديد المعلومة الناقصة. تصل هذه الرسالة إلى المدير صاحب الطلب.");
      }
    }

    function updateDecisionSummary() {
      var inputs = readDecisionInputs();
      if (!state.selected || !inputs.action) {
        setText(el["decision-summary"], "");
        return;
      }
      var resource = state.selected._resource || state.route.resource;
      setText(el["decision-summary"], decisionEffectText(resource, inputs.action, state.selected));
    }

    function detailEntry(termText, valueNode) {
      var term = doc.createElement("dt");
      term.textContent = termText;
      var value = doc.createElement("dd");
      if (typeof valueNode === "string") value.textContent = valueNode || "—";
      else if (valueNode) value.appendChild(valueNode);
      var wrapper = doc.createElement("div");
      wrapper.appendChild(term);
      wrapper.appendChild(value);
      return wrapper;
    }

    function renderDetail(item, note, keepLocked) {
      var resource = item._resource || state.route.resource;
      item._resource = resource;
      state.selected = item;
      configureDecisionForm(resource);
      // A radio checked for a previous resource must not leak into this one.
      // Merge approvals additionally start unselected on every detail render:
      // opening a row must never look like an approval already chosen.
      if (resource === "merge-approvals" || decisionActionsFor(resource).indexOf(currentAction()) === -1) {
        var allRadios = actionRadios();
        for (var r = 0; r < allRadios.length; r += 1) {
          if (allRadios[r]) allRadios[r].checked = false;
        }
      }
      if (el["detail-view"]) el["detail-view"].hidden = false;
      if (el["detail-retry"]) el["detail-retry"].hidden = true;
      setText(el["detail-note"], note || "");
      var fields = el["detail-fields"];
      if (fields) {
        var nodes = [];
        if (resource === "transfers") {
          nodes.push(detailEntry("معرّف المدير", item.directorId || "—"));
          nodes.push(detailEntry("معرّف تكليف المصدر", item.sourceAssignmentId || "—"));
          nodes.push(detailEntry("معرّف مؤسسة المصدر", item.sourceTenantId || "—"));
          nodes.push(detailEntry("معرّف مؤسسة الوجهة", item.targetTenantId || "—"));
          nodes.push(detailEntry("معرّف تكليف الوجهة", item.targetAssignmentId || "—"));
          var transferStatus = doc.createElement("span");
          transferStatus.appendChild(makeBadge(item.effectiveStatus || item.status));
          nodes.push(detailEntry("الحالة الفعلية", transferStatus));
          nodes.push(detailEntry("الحالة المخزنة", item.status || "—"));
          nodes.push(detailEntry("وقت القطع", item.cutoffUtc ? formatDate(item.cutoffUtc) : "—"));
          nodes.push(detailEntry("موعد الحذف", item.purgeAtUtc ? formatDate(item.purgeAtUtc) : "—"));
          if (item.archiveId) nodes.push(detailEntry("معرّف الأرشيف", item.archiveId));
          if (item.archiveGeneration !== null && item.archiveGeneration !== undefined) {
            nodes.push(detailEntry("جيل الأرشيف", String(item.archiveGeneration)));
          }
          if (item.reason) nodes.push(detailEntry("السبب المعلن", item.reason));
          nodes.push(detailEntry("تاريخ الطلب", formatDate(item.createdAt)));
          if (item.updatedAt) nodes.push(detailEntry("آخر تحديث", formatDate(item.updatedAt)));
          nodes.push(detailEntry("نسخة العملية", String(item.revision)));
          nodes.push(detailEntry("معرّف العملية", item.id || "—"));
        } else if (resource === "trial-reviews") {
          nodes.push(detailEntry("معرّف المدير", item.directorId || "—"));
          nodes.push(detailEntry("معرّف المؤسسة", item.tenantId || "—"));
          var trialStatus = doc.createElement("span");
          trialStatus.appendChild(makeBadge(item.status));
          nodes.push(detailEntry("الحالة", trialStatus));
          nodes.push(detailEntry("سبب المراجعة", item.reason || "—"));
          if (item.ownerMessage) nodes.push(detailEntry("رسالة المالك المعلنة", item.ownerMessage));
          nodes.push(detailEntry("تاريخ الطلب", formatDate(item.createdAt)));
          if (item.decidedAt) nodes.push(detailEntry("تاريخ القرار", formatDate(item.decidedAt)));
          nodes.push(detailEntry("نسخة المراجعة", String(item.revision)));
          nodes.push(detailEntry("معرّف المراجعة", item.id || "—"));
        } else if (resource === "merge-approvals") {
          nodes.push(detailEntry("اسم المدير", item.fullName || "—"));
          nodes.push(detailEntry("اسم المؤسسة", item.schoolName || "—"));
          nodes.push(detailEntry("رمز المؤسسة", item.schoolCode || "—"));
          var mergeStatus = doc.createElement("span");
          mergeStatus.appendChild(makeBadge(item.status));
          nodes.push(detailEntry("الحالة", mergeStatus));
          nodes.push(detailEntry("بداية التجربة", formatDate(item.createdAt)));
          nodes.push(detailEntry("نسخة التكليف", String(item.revision)));
          nodes.push(detailEntry("معرّف مساحة الوجهة", item.workspaceId || "—"));
          nodes.push(detailEntry("نسخة التجربة", String(item.trialRevision)));
          if (item.tenantId) nodes.push(detailEntry("معرّف مؤسسة التجربة", item.tenantId));
          nodes.push(detailEntry("معرّف التكليف", item.id || "—"));
        } else {
          nodes.push(detailEntry("اسم المدير", item.fullName || "—"));
          nodes.push(detailEntry("معرّف المدير", item.directorId || "—"));
          nodes.push(detailEntry("اسم المؤسسة", item.schoolName || "—"));
          nodes.push(detailEntry("رمز المؤسسة", item.schoolCode || "—"));
          nodes.push(detailEntry("نوع الطلب", item.kind || "—"));
          var statusWrap = doc.createElement("span");
          statusWrap.appendChild(makeBadge(item.status));
          nodes.push(detailEntry("الحالة", statusWrap));
          nodes.push(detailEntry("تاريخ الطلب", formatDate(item.createdAt)));
          nodes.push(detailEntry("نسخة الطلب", String(item.revision)));
          nodes.push(detailEntry("معرّف الطلب", item.id || "—"));
          if (item.tenantId) nodes.push(detailEntry("معرّف المؤسسة المرتبطة", item.tenantId));
          if (item.academy) nodes.push(detailEntry("الجهة", item.academy));
          if (item.directorate) nodes.push(detailEntry("المديرية", item.directorate));
          if (item.commune) nodes.push(detailEntry("الجماعة", item.commune));
          if (Array.isArray(item.cycles) && item.cycles.length) {
            nodes.push(detailEntry("الأسلاك التعليمية", item.cycles.join("، ")));
          }
          if (typeof item.message === "string" && item.message) {
            nodes.push(detailEntry("رسالة المدير المعلنة", item.message));
          }
          if (typeof item.paymentRef === "string" && item.paymentRef) {
            nodes.push(detailEntry("مرجع التسوية", item.paymentRef));
          }
          if (typeof item.internalNote === "string" && item.internalNote) {
            nodes.push(detailEntry("الملاحظة الداخلية", item.internalNote));
          }
          if (item.currentLicenseRevision !== null && item.currentLicenseRevision !== undefined) {
            nodes.push(detailEntry("نسخة الرصيد الحالي", String(item.currentLicenseRevision)));
          }
          if (item.currentLicenseKind) nodes.push(detailEntry("نوع الرخصة الحالية", item.currentLicenseKind));
          if (item.currentLicenseStartsAt) nodes.push(detailEntry("بداية الرصيد الحالي", formatDate(item.currentLicenseStartsAt)));
          if (item.currentLicenseEndsAt) nodes.push(detailEntry("نهاية الرصيد الحالي", formatDate(item.currentLicenseEndsAt)));
          if (item.expectedLicenseStartsAt) nodes.push(detailEntry("البداية المتوقعة عند القبول", formatDate(item.expectedLicenseStartsAt)));
          if (item.expectedLicenseEndsAt) nodes.push(detailEntry("النهاية المتوقعة عند القبول", formatDate(item.expectedLicenseEndsAt)));
          if (item.licenseStartsAt) nodes.push(detailEntry("بداية الرخصة", formatDate(item.licenseStartsAt)));
          if (item.licenseEndsAt) nodes.push(detailEntry("نهاية الرخصة", formatDate(item.licenseEndsAt)));
          if (item.decidedAt) nodes.push(detailEntry("تاريخ القرار", formatDate(item.decidedAt)));
          if (item.updatedAt) nodes.push(detailEntry("آخر تحديث", formatDate(item.updatedAt)));
        }
        fields.replaceChildren.apply(fields, nodes);
      }
      var actionable = resource === "transfers"
        ? item.status === "Requested"
        : item.status === "Pending";
      if (el["decision-form"]) el["decision-form"].hidden = !actionable;
      if (!actionable) {
        setText(el["decision-summary"], "الحالة الحالية «" + statusLabel(item.status) + "» لا تسمح بقرار جديد من هذه الصفحة.");
        if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
        state.pendingDecision = null;
        setDecisionLocked(true);
      } else if (keepLocked) {
        if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
        state.pendingDecision = null;
      } else {
        if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
        state.pendingDecision = null;
        setDecisionLocked(false);
      }
      updateDecisionSummary();
      setText(el["detail-status"], "");
      setText(el["decision-status"], "");
    }

    function syncListItem(detail) {
      for (var i = 0; i < state.items.length; i += 1) {
        if (state.items[i].id === detail.id) {
          state.items[i] = Object.assign({}, state.items[i], {
            status: detail.status,
            revision: detail.revision,
            kind: detail.kind,
            createdAt: detail.createdAt,
            fullName: detail.fullName || state.items[i].fullName,
            schoolName: detail.schoolName || state.items[i].schoolName,
            schoolCode: detail.schoolCode || state.items[i].schoolCode,
            directorId: detail.directorId || state.items[i].directorId,
            workspaceId: detail.workspaceId || state.items[i].workspaceId,
            trialRevision: detail.trialRevision !== null && detail.trialRevision !== undefined
              ? detail.trialRevision : state.items[i].trialRevision,
            tenantId: detail.tenantId || state.items[i].tenantId
          });
          break;
        }
      }
    }

    function fallbackItem(id) {
      for (var i = 0; i < state.items.length; i += 1) {
        if (state.items[i].id === id) return state.items[i];
      }
      return state.selected && state.selected.id === id ? state.selected : null;
    }

    function loadDetail(id, moveFocus, keepLocked) {
      var seq = ++detailSeq;
      var resource = state.route.resource;
      state.detailInFlight = true;
      setText(el["detail-status"], "جارٍ تحميل تفاصيل الطلب من الخادم…");
      return getJson(detailUrl(resource, id)).then(function (result) {
        if (seq !== detailSeq) return undefined;
        state.detailInFlight = false;
        if (isAuthStatus(result.status)) {
          expireSession(null, true);
          return undefined;
        }
        var detail = null;
        if (result.status >= 200 && result.status < 300) {
          if (resource === "transfers") {
            var transfer = interpretTransfer(result.body);
            detail = transfer && transfer.id === String(id) ? transfer : null;
          } else if (resource === "trial-reviews") {
            var trial = interpretTrialReview(result.body);
            detail = trial && trial.id === String(id) ? trial : null;
          } else if (resource === "merge-approvals") {
            var merge = interpretMergeApproval(result.body);
            detail = merge && merge.id === String(id) ? merge : null;
          } else {
            detail = interpretDetail(result.body, id);
          }
        }
        if (detail) {
          state.decisionLocked = !!keepLocked;
          syncListItem(detail);
          renderDetail(detail, keepLocked ? "أُعيد تحميل الحالة من الخادم. راجعها قبل أي قرار جديد." : "", keepLocked);
          if (state.loadedOnce) renderList();
          if (moveFocus) focusNode(el["detail-title"]);
          return undefined;
        }
        var fallback = fallbackItem(id);
        if (fallback) {
          renderDetail(Object.assign({}, fallback), "تعذر تحميل التفاصيل الحديثة من الخادم. المعروض هنا من القائمة وقد يكون قديمًا.", true);
          if (el["detail-retry"]) el["detail-retry"].hidden = false;
          setText(el["detail-status"], result.status === 404
            ? "لم يعد هذا الطلب موجودًا على الخادم."
            : "تعذر تحميل التفاصيل الحديثة. أعد المحاولة.");
          if (moveFocus) focusNode(el["detail-title"]);
          return undefined;
        }
        if (el["detail-view"]) el["detail-view"].hidden = false;
        setText(el["detail-note"], result.status === 404 ? "لم يعد هذا الطلب موجودًا على الخادم." : "تعذر تحميل تفاصيل هذا الطلب.");
        setText(el["detail-status"], "أعد تحميل القائمة ثم اختر الطلب مجددًا.");
        if (el["detail-retry"]) el["detail-retry"].hidden = false;
        return undefined;
      }).catch(function (error) {
        if (seq !== detailSeq) return;
        state.detailInFlight = false;
        var fallback = fallbackItem(id);
        if (fallback) {
          renderDetail(Object.assign({}, fallback), "تعذر تحميل التفاصيل الحديثة من الخادم. المعروض هنا من القائمة وقد يكون قديمًا.", true);
          if (el["detail-retry"]) el["detail-retry"].hidden = false;
          setText(el["detail-status"], networkFailureMessage(error, false));
          if (moveFocus) focusNode(el["detail-title"]);
        } else if (el["detail-view"]) {
          el["detail-view"].hidden = false;
          setText(el["detail-status"], networkFailureMessage(error, false));
          if (el["detail-retry"]) el["detail-retry"].hidden = false;
        }
      });
    }

    function switchRoute(route, push) {
      if (route.view === "external") {
        if (locationObj && typeof locationObj.assign === "function") {
          try { locationObj.assign(route.path); } catch (ignored) { /* keep current view */ }
        }
        return Promise.resolve();
      }
      var previousRoute = state.route;
      var changed = previousRoute.view !== route.view ||
        (route.view === "requests" && previousRoute.resource !== route.resource);
      applyRoute(route);
      if (push && historyObj && typeof historyObj.pushState === "function") {
        try { historyObj.pushState({}, "", route.path); } catch (ignored) { /* keep current URL */ }
      }
      if (changed) {
        resetFilters();
        resetDetail();
        state.items = [];
        state.loadedOnce = false;
      }
      showWorkspace();
      return loadCurrent();
    }

    function bindNav(node, route) {
      if (!node || typeof node.addEventListener !== "function") return;
      node.addEventListener("click", function (event) {
        if (!historyObj || typeof historyObj.pushState !== "function") return;
        if (event && typeof event.preventDefault === "function") event.preventDefault();
        return switchRoute(route, true);
      });
    }

    bindNav(el["nav-school-requests"], routeFromPath("/platform/school-requests"));
    bindNav(el["nav-subscription-requests"], routeFromPath("/platform/subscription-requests"));
    bindNav(el["nav-transfers"], routeFromPath("/platform/transfers"));
    bindNav(el["nav-trial-reviews"], routeFromPath("/platform/trial-reviews"));
    bindNav(el["nav-merge-approvals"], routeFromPath("/platform/merge-approvals"));
    // nav-beneficiaries is deliberately NOT intercepted: it is a plain link to
    // the separate server page at /platform/beneficiaries (beneficiaries.html).

    if (windowObj && typeof windowObj.addEventListener === "function") {
      windowObj.addEventListener("popstate", function () {
        var pathname = locationObj && locationObj.pathname;
        switchRoute(routeFromPath(pathname), false);
      });
    }

    if (loginForm) {
      loginForm.addEventListener("submit", function (event) {
        if (event && typeof event.preventDefault === "function") event.preventDefault();
        if (state.loginInFlight) return;
        clearFieldError("contact");
        clearFieldError("password");
        clearFieldError("code");
        setText(el["login-status"], "");
        var validation = validateOwnerLogin(
          el.contact ? el.contact.value : "",
          el.password ? el.password.value : "",
          el.code ? el.code.value : ""
        );
        if (!validation.ok) {
          showFieldError(validation.field, validation.message, el["login-status"]);
          return;
        }
        state.loginInFlight = true;
        if (el["login-submit"]) {
          el["login-submit"].disabled = true;
          el["login-submit"].textContent = "جارٍ التحقق";
        }
        return postJson(LOGIN_URL, validation.body, false).then(function (result) {
          var outcome = interpretLogin(result.status, result.body, result.retryAfter);
          state.loginInFlight = false;
          if (outcome.ok) {
            state.csrfToken = outcome.csrfToken;
            state.ownerId = outcome.ownerId || "";
            state.sessionExpiresAtUtc = outcome.expiresAtUtc || "";
            if (el.password) el.password.value = "";
            if (el.code) el.code.value = "";
            setText(el["login-status"], "");
            updateSessionNotice();
            showWorkspace();
            return loadCurrent();
          }
          setText(el["login-status"], outcome.message);
          if (el["login-submit"]) {
            el["login-submit"].disabled = false;
            el["login-submit"].textContent = "دخول مالك المنصة";
          }
          return undefined;
        }).catch(function (error) {
          state.loginInFlight = false;
          setText(el["login-status"], error && error.isTimeout
            ? "انتهى زمن انتظار رد الخادم أثناء الدخول. لم تُفتح مساحة القرار. أعد المحاولة."
            : "تعذر الاتصال بالخادم. لم تُفتح مساحة القرار. تحقق من الشبكة ثم أعد المحاولة.");
          if (el["login-submit"]) {
            el["login-submit"].disabled = false;
            el["login-submit"].textContent = "دخول مالك المنصة";
          }
        });
      });
    }

    if (el["refresh-button"]) {
      el["refresh-button"].addEventListener("click", function () {
        if (!el["refresh-button"].disabled) return loadCurrent();
        return undefined;
      });
    }

    if (el["retry-button"]) {
      el["retry-button"].addEventListener("click", function () { return loadList(); });
    }

    if (el["logout-button"]) {
      el["logout-button"].addEventListener("click", function () {
        if (state.logoutInFlight) return undefined;
        if (!state.csrfToken) {
          // A restored read-only session has no CSRF token for the unsafe
          // logout call (and /me returns none); end it locally and re-login.
          expireSession("انتهت الجلسة المستعادة محليًا. سجّل الدخول مجددًا من هذه الصفحة.", true);
          return undefined;
        }
        state.logoutInFlight = true;
        el["logout-button"].disabled = true;
        el["logout-button"].textContent = "جارٍ الخروج";
        setText(el["logout-status"], "");
        return postJson(LOGOUT_URL, null, true).then(function (result) {
          var outcome = interpretLogout(result.status);
          state.logoutInFlight = false;
          if (outcome.ok) {
            expireSession("تم تسجيل الخروج. أُزيلت التفاصيل المعروضة.", true);
            return undefined;
          }
          if (outcome.clearSession) {
            expireSession(null, true);
            return undefined;
          }
          if (el["logout-button"]) {
            el["logout-button"].disabled = false;
            el["logout-button"].textContent = "تسجيل الخروج";
          }
          setText(el["logout-status"], httpFailureMessage(result.status, result.retryAfter, "أعد محاولة تسجيل الخروج."));
          return undefined;
        }).catch(function (error) {
          state.logoutInFlight = false;
          if (el["logout-button"]) {
            el["logout-button"].disabled = false;
            el["logout-button"].textContent = "تسجيل الخروج";
          }
          setText(el["logout-status"], networkFailureMessage(error, false) + " لم يُؤكد تسجيل الخروج من الخادم.");
          return undefined;
        });
      });
    }

    function bindLookup(formId, inputId, statusId, resource) {
      var form = el[formId];
      if (!form || typeof form.addEventListener !== "function") return;
      form.addEventListener("submit", function (event) {
        if (event && typeof event.preventDefault === "function") event.preventDefault();
        if (state.decisionInFlight) return undefined;
        var rawId = el[inputId] ? el[inputId].value : "";
        if (!isGuidText(rawId)) {
          setText(el[statusId], "أدخل معرّفًا صالحًا من الخادم (36 حرفًا) ثم أعد المحاولة.");
          if (el[inputId] && typeof el[inputId].focus === "function") el[inputId].focus();
          return undefined;
        }
        setText(el[statusId], "جارٍ تحميل التفاصيل من الخادم…");
        resetDetail();
        return loadDetail(trimText(rawId), true, false).then(function () {
          setText(el[statusId], state.selected
            ? "حُمّلت التفاصيل من الخادم."
            : "تعذر تحميل التفاصيل. تحقق من المعرّف ثم أعد المحاولة.");
          return undefined;
        });
      });
    }
    bindLookup("transfer-lookup-form", "transfer-id-input", "transfer-status", "transfers");
    bindLookup("trial-lookup-form", "trial-id-input", "trial-status", "trial-reviews");

    if (el["detail-retry"]) {
      el["detail-retry"].addEventListener("click", function () {
        if (state.selected) return loadDetail(state.selected.id, false, state.decisionLocked);
        return loadList();
      });
    }

    if (el["filters-form"]) {
      el["filters-form"].addEventListener("submit", function (event) {
        if (event && typeof event.preventDefault === "function") event.preventDefault();
        renderList();
      });
    }

    var filterNodes = [el["search-input"], el["status-filter"], el["kind-filter"], el["from-date"], el["to-date"]];
    for (var filterIndex = 0; filterIndex < filterNodes.length; filterIndex += 1) {
      (function (node, isSearch) {
        if (!node || typeof node.addEventListener !== "function") return;
        node.addEventListener(isSearch ? "input" : "change", function () { renderList(); });
      })(filterNodes[filterIndex], filterIndex === 0);
    }

    if (el["clear-filters"]) {
      el["clear-filters"].addEventListener("click", function () {
        resetFilters();
        renderList();
        focusNode(el["search-input"]);
      });
    }

    var decisionInputNodes = [
      [el["action-approve"], "action"],
      [el["action-reject"], "action"],
      [el["action-needsinfo"], "action"],
      [el["message-input"], "message"],
      [el["payment-input"], "paymentRef"],
      [el["note-input"], "internalNote"],
      [el["cutoff-input"], "cutoffUtc"],
      [el["decision-code"], "decisionCode"]
    ];
    for (var decisionIndex = 0; decisionIndex < decisionInputNodes.length; decisionIndex += 1) {
      (function (node, field) {
        if (!node || typeof node.addEventListener !== "function") return;
        node.addEventListener("change", function () {
          clearFieldError(field);
          updateDecisionSummary();
        });
        node.addEventListener("input", function () {
          clearFieldError(field);
          updateDecisionSummary();
        });
      })(decisionInputNodes[decisionIndex][0], decisionInputNodes[decisionIndex][1]);
    }

    function setConfirmBusy(busy) {
      if (el["confirm-decision"]) el["confirm-decision"].disabled = !!busy;
      if (el["cancel-confirm"]) el["cancel-confirm"].disabled = !!busy;
      if (el["decision-code"]) el["decision-code"].disabled = !!busy;
    }

    function hideConfirm(restoreFocus) {
      if (el["decision-confirm"]) el["decision-confirm"].hidden = true;
      state.pendingDecision = null;
      if (el["decision-code"]) el["decision-code"].value = "";
      clearFieldError("decisionCode");
      setConfirmBusy(false);
      if (restoreFocus) focusNode(el["review-decision"]);
    }

    if (el["decision-form"]) {
      el["decision-form"].addEventListener("submit", function (event) {
        if (event && typeof event.preventDefault === "function") event.preventDefault();
        if (state.decisionInFlight || state.decisionLocked) return;
        if (!state.selected) return;
        var resource = state.selected._resource || state.route.resource;
        var actionableNow = resource === "transfers"
          ? state.selected.status === "Requested"
          : state.selected.status === "Pending";
        if (!actionableNow) return;
        clearFieldError("action");
        clearFieldError("message");
        clearFieldError("paymentRef");
        clearFieldError("internalNote");
        clearFieldError("cutoffUtc");
        setText(el["decision-status"], "");
        var inputs = readDecisionInputs();
        var validation = validateDecision(resource, inputs.action, inputs);
        if (!validation.ok) {
          showFieldError(validation.field, validation.message, el["decision-status"]);
          updateDecisionSummary();
          return;
        }
        state.pendingDecision = {
          resource: resource,
          resourceId: state.selected.id,
          revision: state.selected.revision,
          action: validation.action,
          payload: validation.payload,
          message: validation.message,
          paymentRef: validation.paymentRef,
          cutoffUtc: validation.cutoffUtc || "",
          workspaceId: validation.workspaceId || "",
          trialRevision: validation.trialRevision || null,
          idempotencyKey: makeIdempotencyKey()
        };
        var subjectName = state.selected.schoolName || state.selected.fullName || state.selected.id;
        var summaryAction = resource === "merge-approvals" ? "اعتماد مساحة الوجهة" : actionLabel(validation.action);
        var summary = summaryAction + " («" + subjectName + "») بنسخة " + state.selected.revision + ".";
        summary += " " + decisionEffectText(resource, validation.action, state.selected);
        if (validation.paymentRef) summary += " مرجع التسوية: " + validation.paymentRef + ".";
        if (validation.cutoffUtc) summary += " وقت القطع: " + formatDate(validation.cutoffUtc) + ".";
        if (validation.message) summary += " الرسالة إلى المدير: " + validation.message;
        setText(el["confirm-summary"], summary);
        setText(el["decision-status"], "");
        if (el["decision-confirm"]) el["decision-confirm"].hidden = false;
        setDecisionLocked(true);
        focusNode(el["confirm-title"]);
      });
    }

    if (el["cancel-confirm"]) {
      el["cancel-confirm"].addEventListener("click", function () {
        if (state.decisionInFlight) return;
        hideConfirm(false);
        setDecisionLocked(false);
        setText(el["decision-status"], "");
        focusNode(el["review-decision"]);
      });
    }

    function refreshAfterDecision(message) {
      var id = state.selected ? state.selected.id : null;
      var isQueue = state.route.view === "requests";
      var chain = Promise.resolve();
      if (id) {
        chain = chain.then(function () { return loadDetail(id, false, false); });
      }
      if (isQueue) {
        chain = chain.then(function () { return loadList(); });
      }
      return chain.then(function () {
        if (state.selected) {
          setText(el["decision-status"], message);
          setText(el["detail-status"], message);
        }
      });
    }

    function isActionable(item, resource) {
      if (!item) return false;
      var res = resource || item._resource || state.route.resource;
      return res === "transfers" ? item.status === "Requested" : item.status === "Pending";
    }

    async function handleUnknownDecisionOutcome(pending, message) {
      hideConfirm(false);
      setDecisionLocked(true);
      setText(el["decision-status"], message);
      if (el["detail-retry"]) el["detail-retry"].hidden = false;
      await loadDetail(pending.resourceId, false, true);
      setText(el["decision-status"], message);
      setText(el["detail-status"], message);
      if (el["detail-retry"]) el["detail-retry"].hidden = false;
      if (isActionable(state.selected, pending.resource)) {
        state.decisionLocked = false;
        setDecisionLocked(false);
      }
    }

    if (el["confirm-decision"]) {
      el["confirm-decision"].addEventListener("click", async function () {
        var pending = state.pendingDecision;
        if (!pending || state.decisionInFlight) return;
        clearFieldError("decisionCode");
        var codeValidation = validateDecisionCode(el["decision-code"] ? el["decision-code"].value : "");
        if (!codeValidation.ok) {
          showFieldError("decisionCode", codeValidation.message, el["decision-status"]);
          return;
        }
        if (!state.csrfToken) {
          // Restored read-only session: /me carries no CSRF token, so no
          // unsafe call can succeed. Force a fresh login in this page.
          expireSession("الجلسة المستعادة للاطلاع فقط ولا تحمل رمز الحماية اللازم للقرارات. أُزيلت التفاصيل المعروضة. سجّل الدخول مجددًا قبل أي قرار.", true);
          return;
        }
        state.decisionInFlight = true;
        setConfirmBusy(true);
        setText(el["decision-status"], "جارٍ إنشاء تحقق القرار على الخادم…");

        var challengeResult;
        try {
          challengeResult = await postJson(CHALLENGE_URL, buildChallengeBody(
            pending.resource, pending.resourceId, pending.revision, pending.action, pending.payload, codeValidation.code
          ), true);
        } catch (challengeError) {
          // The decision POST was not sent yet: a fresh challenge may be
          // created by confirming again. The confirmation stays visible.
          state.decisionInFlight = false;
          setConfirmBusy(false);
          if (el["decision-code"]) el["decision-code"].value = "";
          setText(el["decision-status"], networkFailureMessage(challengeError, false) + " لم يُرسل القرار بعد. يمكنك إعادة التأكيد برمز تحقق جديد لإنشاء تحقق جديد.");
          return;
        }
        // The entered code is spent (or counted as a failed attempt) either way.
        if (el["decision-code"]) el["decision-code"].value = "";

        if (isAuthStatus(challengeResult.status)) {
          // A rejected TOTP code is also 401 on this endpoint, exactly like a
          // dead session. Re-probe /owner/me to tell the two apart.
          var challengeAlive = await sessionStillAlive();
          state.decisionInFlight = false;
          setConfirmBusy(false);
          if (challengeAlive === true) {
            setText(el["decision-status"], "رفض الخادم رمز التحقق لهذا القرار أو انتهى. لم يُرسل القرار بعد. أدخل رمز تحقق جديدًا ثم أعد التأكيد.");
            showFieldError("decisionCode", "رمز التحقق غير صالح لهذا القرار. أدخل رمزًا جديدًا من ستة أرقام.", el["decision-status"]);
            focusNode(el["decision-code"]);
            return;
          }
          expireSession(null, true);
          return;
        }
        var challenge = challengeResult.status >= 200 && challengeResult.status < 300
          ? interpretChallenge(challengeResult.body)
          : null;
        if (!challenge) {
          state.decisionInFlight = false;
          setConfirmBusy(false);
          setText(el["decision-status"], challengeResult.status >= 200 && challengeResult.status < 300
            ? "رجع الخادم دون إثبات تحقق صالح لهذا القرار. لم يُرسل القرار. أعد المحاولة برمز جديد."
            : httpFailureMessage(challengeResult.status, challengeResult.retryAfter, "أعد تأكيد القرار برمز تحقق جديد لإنشاء تحقق جديد.") + " لم يُرسل القرار بعد.");
          focusNode(el["decision-code"]);
          return;
        }

        setText(el["decision-status"], "جارٍ تنفيذ القرار على الخادم…");
        var decisionResult;
        try {
          var idempotencyHeaders = {};
          idempotencyHeaders[IDEMPOTENCY_HEADER] = pending.idempotencyKey || makeIdempotencyKey();
          decisionResult = await postJson(decisionUrl(pending.resource, pending.resourceId), buildDecisionBody(
            pending.revision, challenge.challengeId, challenge.proof, pending.action, pending.payload
          ), true, idempotencyHeaders);
        } catch (decisionError) {
          // The decision may already be stored server-side. Never resend it
          // from this confirmation: discard the proof and reload the state.
          state.decisionInFlight = false;
          await handleUnknownDecisionOutcome(pending, networkFailureMessage(decisionError, true));
          return;
        }

        state.decisionInFlight = false;
        if (decisionResult.status >= 200 && decisionResult.status < 300) {
          hideConfirm(false);
          await refreshAfterDecision("تم حفظ قرار «" + (pending.resource === "merge-approvals" ? "اعتماد مساحة الوجهة" : actionLabel(pending.action)) + "» على الخادم وحُدّثت الحالة المعروضة منه.");
          return;
        }
        if (isAuthStatus(decisionResult.status)) {
          // ProofFailed is also 401 here. A live /me means the proof — not the
          // session — was rejected: discard this confirmation and re-review.
          var decisionAlive = await sessionStillAlive();
          if (decisionAlive === true) {
            await handleUnknownDecisionOutcome(pending, "رفض الخادم إثبات التحقق لهذا القرار أو انتهى. أُعيد تحميل الحالة من الخادم؛ راجع القرار من جديد برمز تحقق جديد قبل أي تنفيذ.");
            return;
          }
          expireSession(null, true);
          return;
        }
        var interpreted = interpretDecisionError(decisionResult.status, decisionResult.retryAfter);
        if (interpreted.clearSession) {
          expireSession(interpreted.message, true);
          return;
        }
        if (interpreted.unknownOutcome) {
          await handleUnknownDecisionOutcome(pending, interpreted.message);
          return;
        }
        hideConfirm(false);
        if (interpreted.kind === "conflict" || interpreted.kind === "notfound") {
          setDecisionLocked(true);
          await refreshAfterDecision(interpreted.message);
          if (isActionable(state.selected, pending.resource)) setDecisionLocked(false);
          if (el["decision-form"] && state.selected && !isActionable(state.selected, pending.resource)) {
            el["decision-form"].hidden = true;
          }
          return;
        }
        setDecisionLocked(false);
        setText(el["decision-status"], interpreted.message);
      });
    }

    // Escape cancels a pending confirmation when it is safe to do so.
    if (el["decision-confirm"] && typeof el["decision-confirm"].addEventListener === "function") {
      el["decision-confirm"].addEventListener("keydown", function (event) {
        if (event && event.key === "Escape" && !state.decisionInFlight) {
          hideConfirm(false);
          setDecisionLocked(false);
          focusNode(el["review-decision"]);
        }
      });
    }

    applyRoute(state.route);

    if (state.route.view === "external") {
      // This page is never served at /platform/beneficiaries by the server
      // (beneficiaries.html is); if it somehow loaded here, hand off plainly.
      if (locationObj && typeof locationObj.assign === "function") {
        try { locationObj.assign(state.route.path); } catch (ignored) { /* keep login view */ }
      }
      showLogin("", false);
      return Promise.resolve();
    }

    showLogin("", false);
    configureDecisionForm(state.route.resource);
    updateSessionNotice();

    function enterWorkspaceFromListProbe(result) {
      if (isAuthStatus(result.status)) {
        showLogin("", false);
        return undefined;
      }
      showWorkspace();
      updateSessionNotice();
      if (state.route.view !== "requests") {
        return loadCurrent();
      }
      if (result.status >= 200 && result.status < 300) {
        var interpreted = state.route.resource === "merge-approvals"
          ? interpretMergeItems(result.body) : interpretItems(result.body);
        if (interpreted) {
          state.items = interpreted.items;
          state.loadedOnce = true;
          state.stale = false;
          populateKinds(state.items);
          renderList();
          setCount(state.route.resource, countPending(state.items));
          var text = "تم تحميل " + state.items.length + " طلبًا. " + countPending(state.items) + " بانتظار القرار.";
          if (interpreted.dropped > 0) text += " تُجاهل " + interpreted.dropped + " سجلًا غير صالح أعاده الخادم.";
          setText(el["list-status"], text);
          refreshCounts();
          return undefined;
        }
      }
      showListAlert(listFailureMessage(result, null));
      setText(el["list-status"], "تعذر تحميل القائمة.");
      if (el["list-empty"]) el["list-empty"].hidden = true;
      return undefined;
    }

    // Session refresh: probe GET /owner/me first. /me carries no CSRF token,
    // so a restored session is read-only until a fresh login in this page;
    // updateSessionNotice() says so. Only a missing /me route (404/405/501)
    // falls back to probing the current queue list as before.
    var ready = getJson(ME_URL).then(function (result) {
      if (result.status >= 200 && result.status < 300) {
        var me = interpretMe(result.body);
        if (!me) {
          showLogin("تعذر التحقق من جلسة مالك المنصة من الخادم. لم تُفتح مساحة القرار. سجّل الدخول مجددًا.", false);
          return undefined;
        }
        state.ownerId = me.ownerId;
        state.sessionExpiresAtUtc = me.expiresAtUtc;
        state.csrfToken = me.csrfToken || "";
        updateSessionNotice();
        showWorkspace();
        return loadCurrent();
      }
      if (isAuthStatus(result.status)) {
        showLogin("", false);
        return undefined;
      }
      if (result.status === 404 || result.status === 405 || result.status === 501) {
        var probeResource = state.route.view === "requests" ? state.route.resource : "subscription-requests";
        return getJson(listUrl(probeResource)).then(function (listResult) {
          return enterWorkspaceFromListProbe(listResult);
        });
      }
      showLogin(httpFailureMessage(result.status, result.retryAfter, "سجّل الدخول مجددًا."), false);
      return undefined;
    }).catch(function (error) {
      showLogin(networkFailureMessage(error, false) + " لم تُفتح مساحة القرار. سجّل الدخول مجددًا.", false);
      return undefined;
    });

    return ready;
  }

  globalThis.NibrasPlatformOwner = {
    LOGIN_URL: LOGIN_URL,
    LOGOUT_URL: LOGOUT_URL,
    ME_URL: ME_URL,
    CHALLENGE_URL: CHALLENGE_URL,
    BENEFICIARIES_PATH: BENEFICIARIES_PATH,
    CSRF_HEADER: CSRF_HEADER,
    IDEMPOTENCY_HEADER: IDEMPOTENCY_HEADER,
    RESOURCES: RESOURCES,
    QUEUE_RESOURCES: QUEUE_RESOURCES,
    ACTIONS: ACTIONS,
    normalizeCode: normalizeCode,
    validateOwnerLogin: validateOwnerLogin,
    validateDecisionCode: validateDecisionCode,
    validateChallengeCode: validateDecisionCode,
    interpretLogin: interpretLogin,
    interpretMe: interpretMe,
    interpretLogout: interpretLogout,
    isGuidText: isGuidText,
    routeFromPath: routeFromPath,
    interpretItem: interpretItem,
    interpretItems: interpretItems,
    interpretDetail: interpretDetail,
    interpretTransfer: interpretTransfer,
    interpretTrialReview: interpretTrialReview,
    interpretMergeApproval: interpretMergeApproval,
    interpretMergeItems: interpretMergeItems,
    interpretBeneficiaries: interpretBeneficiaries,
    filterItems: filterItems,
    countPending: countPending,
    buildPayload: buildPayload,
    buildPayloadForResource: buildPayloadForResource,
    buildDecisionPayload: buildPayloadForResource,
    decisionActionsFor: decisionActionsFor,
    validateDecision: validateDecision,
    buildChallengeBody: buildChallengeBody,
    buildDecisionBody: buildDecisionBody,
    newIdempotencyKey: newIdempotencyKey,
    interpretChallenge: interpretChallenge,
    interpretDecisionError: interpretDecisionError,
    statusLabel: statusLabel,
    actionLabel: actionLabel,
    decisionEffectText: decisionEffectText,
    formatDate: formatDate,
    listUrl: listUrl,
    detailUrl: detailUrl,
    decisionUrl: decisionUrl,
    bind: bind
  };

  if (typeof document !== "undefined" && document.getElementById && document.getElementById("owner-login-form")) {
    var boot = function () {
      bind({
        document: document,
        fetch: typeof globalThis.fetch === "function" ? globalThis.fetch.bind(globalThis) : undefined,
        location: globalThis.location,
        history: globalThis.history,
        window: globalThis
      });
    };
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
    else boot();
  }
})();
