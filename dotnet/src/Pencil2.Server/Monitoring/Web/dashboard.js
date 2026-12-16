"use strict";

(function () {
  var ISO_TIME = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$/;
  var EVIDENCE_KEYS = ["local", "external", "restore"];
  var EVIDENCE_FIELDS = { local: "localBackup", external: "externalBackup", restore: "restoreDrill" };
  var EVIDENCE_HEADINGS = {
    local: "النسخ المحلي",
    external: "النسخة الخارجية",
    restore: "تجربة الاستعادة"
  };
  var STATE_LABELS = { ok: "سليم", failed: "فشل", unknown: "لا دليل", stale: "قديم" };
  var MINUTE = { one: "دقيقة", two: "دقيقتين", few: "دقائق", many: "دقيقة", hundred: "دقيقة" };
  var HOUR = { one: "ساعة", two: "ساعتين", few: "ساعات", many: "ساعة", hundred: "ساعة" };
  var DAY = { one: "يوم", two: "يومين", few: "أيام", many: "يومًا", hundred: "يوم" };

  function parseIso(value) {
    if (typeof value !== "string" || !ISO_TIME.test(value)) return null;
    var time = Date.parse(value);
    if (!Number.isFinite(time)) return null;
    return new Date(time);
  }

  function pad(value) {
    return value < 10 ? "0" + value : String(value);
  }

  function formatUtc(date) {
    return date.getUTCFullYear() + "-" + pad(date.getUTCMonth() + 1) + "-" + pad(date.getUTCDate())
      + " " + pad(date.getUTCHours()) + ":" + pad(date.getUTCMinutes()) + ":" + pad(date.getUTCSeconds())
      + " UTC";
  }

  var casablancaFormatter;
  function casablancaClock(date) {
    try {
      casablancaFormatter = casablancaFormatter || new Intl.DateTimeFormat("en-GB", {
        timeZone: "Africa/Casablanca",
        year: "numeric",
        month: "2-digit",
        day: "2-digit",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hourCycle: "h23"
      });
      return casablancaFormatter.format(date);
    } catch (error) {
      return "";
    }
  }

  function countPhrase(count, forms) {
    if (count === 1) return forms.one;
    if (count === 2) return forms.two;
    var mod = count % 100;
    if (mod >= 3 && mod <= 10) return count + " " + forms.few;
    if (mod === 0 || mod === 1 || mod === 2) return count + " " + forms.hundred;
    return count + " " + forms.many;
  }

  function relativeAge(target, now) {
    var delta = now.getTime() - target.getTime();
    if (delta < -5000) return "الوقت المسجّل يسبق ساعة الجهاز";
    if (delta < 60000) return "قبل أقل من دقيقة";
    var totalMinutes = Math.floor(delta / 60000);
    if (totalMinutes < 60) return "قبل " + countPhrase(totalMinutes, MINUTE);
    var totalHours = Math.floor(totalMinutes / 60);
    var minutes = totalMinutes % 60;
    if (totalHours < 48) {
      var hours = countPhrase(totalHours, HOUR);
      if (minutes === 0) return "قبل " + hours;
      return "قبل " + hours + " و" + countPhrase(minutes, MINUTE);
    }
    return "قبل " + countPhrase(Math.floor(totalHours / 24), DAY);
  }

  function timeParts(date, now) {
    if (!date) return null;
    return {
      utc: formatUtc(date),
      casablancaClock: casablancaClock(date),
      relative: relativeAge(date, now)
    };
  }

  function formatDecimal(value) {
    var rounded = Math.round(value * 10) / 10;
    if (Object.is(rounded, -0)) rounded = 0;
    var text = rounded.toFixed(1);
    if (text.endsWith(".0")) text = text.slice(0, -2);
    return text;
  }

  function readOptionalNumber(value) {
    if (value === null) return { ok: true, value: null };
    if (typeof value !== "number" || !Number.isFinite(value)) return { ok: false };
    return { ok: true, value: value };
  }

  function readEvidence(value) {
    if (!value || typeof value !== "object" || Array.isArray(value)) return null;
    if (!Object.hasOwn(value, "status") || !Object.hasOwn(value, "measuredAtUtc")) return null;
    if (value.status !== "ok" && value.status !== "failed" && value.status !== "unknown" && value.status !== "stale") {
      return null;
    }
    if (value.measuredAtUtc === null) return { status: value.status, at: null };
    var at = parseIso(value.measuredAtUtc);
    if (!at) return null;
    return { status: value.status, at: at };
  }

  function problemPhrase(item) {
    if (item.status === "failed") {
      if (item.key === "local") return "فشل النسخ المحلي.";
      if (item.key === "external") return "فشل التحقق من النسخة الخارجية.";
      return "فشلت تجربة الاستعادة.";
    }
    if (item.status === "stale") {
      if (item.key === "local") return "النسخ المحلي قديم.";
      if (item.key === "external") return "النسخة الخارجية قديمة.";
      return "تجربة الاستعادة قديمة.";
    }
    if (item.key === "local") return "لا دليل على النسخ المحلي.";
    if (item.key === "external") return "لا دليل على النسخة الخارجية.";
    return "لا دليل على تجربة الاستعادة.";
  }

  function evidenceNote(item) {
    if (item.key === "external" && item.status !== "ok") {
      return "لا يُعتد بهذا الدليل. نجاح النسخ المحلي لا يثبت النسخة الخارجية.";
    }
    if (item.key === "restore" && item.status !== "ok") {
      return "نجاح النسخ لا يعني نجاح الاستعادة.";
    }
    if (!item.hasTime && item.status !== "unknown") {
      return "الحالة مسجّلة دون وقت قياس، فلا تُعامل كدليل حديث.";
    }
    if (item.status === "ok" && item.key === "external") return "مستقل عن النسخ المحلي، ومسجّل في الوقت الظاهر.";
    if (item.status === "ok" && item.key === "restore") return "مستقلة عن نجاح النسخ، ومسجّلة في الوقت الظاهر.";
    if (item.status === "ok") return "مسجّل في الوقت الظاهر، ولا يثبت النسخة الخارجية.";
    if (item.status === "failed") return "المهمة مسجّلة كفشل.";
    if (item.status === "stale") return "القياس موجود وأقدم من حد الخادم.";
    return "لا قياس يُعتد به.";
  }

  function evidenceSentence(items) {
    var problems = [];
    items.forEach(function (item) {
      if (item.status === "ok" && item.hasTime) return;
      problems.push(problemPhrase(item));
    });
    var local = items[0];
    var external = items[1];
    var text = problems.length === 0
      ? "أدلة النسخ المحلي والنسخة الخارجية وتجربة الاستعادة سليمة، كل منها بحسب وقته."
      : problems.join(" ");
    if (external.status !== "ok" && local.status === "ok") {
      text += " نجاح النسخ المحلي لا يثبت النسخة الخارجية.";
    }
    return text;
  }

  function pageTone(data, items) {
    if (!data.serviceAvailable || data.databaseReady === false || items.some(function (item) { return item.status === "failed"; })) {
      return "outage";
    }
    var gap = data.databaseReady === null
      || data.responseMs === null
      || data.storageUsedPercent === null
      || data.storageUsedPercent > 80
      || data.storageUsedPercent < 0
      || data.storageUsedPercent > 100
      || data.errorCount > 0
      || items.some(function (item) { return item.status !== "ok" || !item.hasTime; });
    return gap ? "attention" : "clear";
  }

  function storageNote(value) {
    if (value === null) return "لا قياس للسعة.";
    if (value > 80 && (value < 0 || value > 100)) return "تجاوز حد التنبيه 80٪، والقيمة خارج المدى المعتاد.";
    if (value > 80) return "تجاوز حد التنبيه 80٪.";
    if (value < 0 || value > 100) return "قيمة خارج المدى المعتاد بين 0 و100.";
    return "حد التنبيه عند تجاوز 80٪.";
  }

  function interpretSnapshot(data, now) {
    if (!data || typeof data !== "object" || Array.isArray(data)) return null;
    if (!now || typeof now.getTime !== "function" || !Number.isFinite(now.getTime())) return null;
    var fields = ["measuredAtUtc", "serviceAvailable", "databaseReady", "responseMs", "storageUsedPercent", "errorCount", "startedAtUtc", "localBackup", "externalBackup", "restoreDrill"];
    for (var index = 0; index < fields.length; index += 1) {
      if (!Object.hasOwn(data, fields[index])) return null;
    }
    if (typeof data.serviceAvailable !== "boolean") return null;
    if (data.databaseReady !== null && typeof data.databaseReady !== "boolean") return null;
    if (typeof data.errorCount !== "number" || !Number.isInteger(data.errorCount) || data.errorCount < 0) return null;
    var measuredAt = parseIso(data.measuredAtUtc);
    var startedAt = parseIso(data.startedAtUtc);
    if (!measuredAt || !startedAt) return null;
    var response = readOptionalNumber(data.responseMs);
    var storage = readOptionalNumber(data.storageUsedPercent);
    if (!response.ok || !storage.ok) return null;
    if (response.value !== null && response.value < 0) return null;

    var failedProbe = data.databaseReady === false && response.value !== null;

    var items = [];
    for (var keyIndex = 0; keyIndex < EVIDENCE_KEYS.length; keyIndex += 1) {
      var key = EVIDENCE_KEYS[keyIndex];
      var evidence = readEvidence(data[EVIDENCE_FIELDS[key]]);
      if (!evidence) return null;
      if (evidence.status === "ok" && (!evidence.at || evidence.at > measuredAt)) {
        evidence = { status: "unknown", at: null };
      }
      items.push({
        key: key,
        status: evidence.status,
        hasTime: evidence.at !== null,
        at: evidence.at
      });
    }

    var parts = [data.serviceAvailable ? "الخدمة متاحة." : "الخدمة غير متاحة."];
    if (data.databaseReady === true) parts.push("قاعدة البيانات جاهزة.");
    else if (data.databaseReady === false) parts.push("قاعدة البيانات غير جاهزة.");
    else parts.push("جاهزية قاعدة البيانات غير مفحوصة.");
    parts.push(evidenceSentence(items));
    if (response.value === null) parts.push("زمن فحص قاعدة البيانات غير مقاس.");
    if (storage.value === null) parts.push("سعة التخزين غير مقاسة.");
    else if (storage.value > 80) parts.push("استخدام التخزين تجاوز حد التنبيه 80٪.");
    else if (storage.value < 0 || storage.value > 100) parts.push("قراءة التخزين خارج المدى المعتاد.");
    if (data.errorCount > 0) {
      parts.push("سُجّلت أخطاء في استجابات الخادم منذ بدء العملية: " + data.errorCount + ".");
    }

    var tone = pageTone({
      serviceAvailable: data.serviceAvailable,
      databaseReady: data.databaseReady,
      responseMs: response.value,
      storageUsedPercent: storage.value,
      errorCount: data.errorCount
    }, items);

    var evidence = items.map(function (item) {
      return {
        key: item.key,
        heading: EVIDENCE_HEADINGS[item.key],
        status: item.status,
        stateLabel: STATE_LABELS[item.status],
        untimed: !item.hasTime && item.status !== "unknown",
        note: evidenceNote(item),
        time: timeParts(item.at, now)
      };
    });

    var storageStatus = "plain";
    if (storage.value === null) storageStatus = "unknown";
    else if (storage.value > 80 || storage.value < 0 || storage.value > 100) storageStatus = "caution";

    var uptimeSeconds = Math.max(0, Math.floor((measuredAt.getTime() - startedAt.getTime()) / 1000));
    var uptimeClock = pad(Math.floor(uptimeSeconds / 3600)) + ":" + pad(Math.floor(uptimeSeconds / 60) % 60) + ":" + pad(uptimeSeconds % 60);

    return {
      tone: tone,
      title: tone === "outage" ? "عطل — مراقبة نبراس" : tone === "attention" ? "تنبيه — مراقبة نبراس" : "مراقبة نبراس",
      sentence: parts.join(" "),
      measured: timeParts(measuredAt, now),
      measuredAtMs: measuredAt.getTime(),
      started: timeParts(startedAt, now),
      databaseReady: data.databaseReady,
      responseMs: failedProbe ? null : response.value,
      uptimeClock: uptimeClock,
      uptimeSeconds: uptimeSeconds,
      storageUsedPercent: storage.value,
      evidence: evidence,
      readings: [
        {
          key: "service",
          heading: "توافر الخدمة",
          status: data.serviceAvailable ? "ok" : "failed",
          valueKind: "state",
          value: data.serviceAvailable ? "متاحة" : "غير متاحة",
          note: data.serviceAvailable ? "الخدمة ترد على هذه القراءة." : "الخدمة تبلغ أنها غير متاحة."
        },
        {
          key: "database",
          heading: "جاهزية قاعدة البيانات",
          status: data.databaseReady === true ? "ok" : data.databaseReady === false ? "failed" : "unknown",
          valueKind: "state",
          value: data.databaseReady === true ? "جاهزة" : data.databaseReady === false ? "غير جاهزة" : "غير مفحوصة",
          note: data.databaseReady === true ? "نجح فحص الجاهزية." : data.databaseReady === false ? "فشل فحص الجاهزية." : "الفحص غير متاح في هذا التشغيل."
        },
        {
          key: "response",
          heading: "زمن فحص قاعدة البيانات",
          status: response.value === null ? "unknown" : "plain",
          valueKind: response.value === null ? "state" : "number",
          value: failedProbe ? "غير متوفر" : response.value === null ? "غير مقاس" : formatDecimal(response.value) + " مللي ثانية",
          note: failedProbe ? "فشل فحص الجاهزية، فلا يُعرض زمنه." : response.value === null ? "لم يُرجع الفحص مدة." : "مدة فحص قاعدة البيانات، لا زمن فتح الصفحة."
        },
        {
          key: "errors",
          heading: "أخطاء استجابات الخادم",
          headingLtr: "5xx",
          status: data.errorCount > 0 ? "caution" : "plain",
          valueKind: "number",
          value: String(data.errorCount),
          note: "منذ بدء هذه العملية فقط، وليس تاريخ الأعطال كله."
        },
        {
          key: "storage",
          heading: "التخزين المستخدم",
          status: storageStatus,
          valueKind: storage.value === null ? "state" : "number",
          value: storage.value === null ? "غير مقاس" : formatDecimal(storage.value) + "٪",
          note: storageNote(storage.value)
        }
      ]
    };
  }

  var SECOND = { one: "ثانية", two: "ثانيتين", few: "ثوانٍ", many: "ثانية", hundred: "ثانية" };
  var PRIORITY_RANK = { failed: 0, caution: 1, stale: 2, unknown: 3, ok: 4 };
  var STATUS_ICON = { ok: "✓", failed: "✕", caution: "!", stale: "!", unknown: "?" };

  function isPlainObject(value) {
    return !!value && typeof value === "object" && !Array.isArray(value);
  }

  function safeNow(now) {
    return now && typeof now.getTime === "function" && Number.isFinite(now.getTime()) ? now : new Date();
  }

  function countOrNull(value) {
    if (typeof value !== "number" || !Number.isFinite(value) || !Number.isInteger(value) || value < 0) return null;
    return value;
  }

  function nonnegOrNull(value) {
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0) return null;
    return value;
  }

  function percentOrNull(value) {
    var number = nonnegOrNull(value);
    if (number === null || number > 100) return null;
    return number;
  }

  function isoOrNull(value) {
    if (value === null || value === undefined) return null;
    return parseIso(value);
  }

  function safeLabel(value) {
    if (typeof value !== "string") return null;
    var text = value.trim();
    if (!text || text.length > 80) return null;
    return text;
  }

  function formatBytes(value) {
    if (value === null || value === undefined) return "غير متوفر";
    var units = ["بايت", "كيلوبايت", "ميغابايت", "غيغابايت", "تيرابايت"];
    var size = value;
    var unit = 0;
    while (size >= 1024 && unit < units.length - 1) {
      size = size / 1024;
      unit += 1;
    }
    return formatDecimal(size) + " " + units[unit];
  }

  function formatDurationSeconds(value) {
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0) return "غير متوفر";
    var roundedSeconds = Math.round(value);
    if (roundedSeconds < 60) return countPhrase(roundedSeconds, SECOND);
    var totalMinutes = Math.floor(roundedSeconds / 60);
    if (totalMinutes < 60) return countPhrase(totalMinutes, MINUTE);
    var hours = Math.floor(totalMinutes / 60);
    var minutes = totalMinutes % 60;
    if (hours < 48 && minutes > 0) {
      return countPhrase(hours, HOUR) + " و" + countPhrase(minutes, MINUTE);
    }
    return countPhrase(hours, HOUR);
  }

  function formatMs(value) {
    if (value === null || value === undefined) return "غير متوفر";
    return formatDecimal(value) + " مللي ثانية";
  }

  function formatPercent(value) {
    if (value === null || value === undefined) return "غير متوفر";
    return formatDecimal(value) + "٪";
  }

  // Builders normally embed the precomputed relative phrase. The binder may pass
  // relativeOf to suppress it (paused auto-refresh or a failed refresh), leaving
  // only the absolute timestamp rather than a phrase that silently freezes.
  function relativeTextOf(parts, relativeOf) {
    if (!parts) return "";
    if (typeof relativeOf === "function") return relativeOf(parts) || "";
    return parts.relative || "";
  }

  // HTTP and office-experience percentiles come from a fixed histogram, so they
  // are approximate; the top bucket (>= 60000 ms) has no upper bound and must
  // never be shown as an exact 60000 ms reading.
  function formatApproxMs(value) {
    if (value === null || value === undefined) return "غير متوفر";
    if (value >= 60000) return "60 ثانية فأكثر";
    return formatMs(value) + " تقريبًا";
  }

  function interpretDetails(payload, now) {
    if (!isPlainObject(payload)) return null;
    var fields = ["externalProbes", "cpuPercent", "memoryUsedBytes", "memoryLimitBytes", "diskFreeBytes", "diskTotalBytes", "dbSizeBytes", "dbConnections", "dbMaxConnections", "dbActive", "dbWaiting", "dbDeadlocks", "dbCacheHitPercent", "dbLongestQueryMs", "dbBlocked", "dbLastAutovacuumUtc", "lastExternalSuccessUtc", "jobStatus", "jobStartedAtUtc", "snapshotAtUtc", "backupSizeBytes", "backupDurationSeconds", "restoreDurationSeconds"];
    var any = false;
    for (var i = 0; i < fields.length; i += 1) {
      if (Object.hasOwn(payload, fields[i])) { any = true; break; }
    }
    if (!any) return null;
    var at = safeNow(now);
    function timeField(value) {
      var date = isoOrNull(value);
      return date ? timeParts(date, at) : null;
    }
    var probe = payload.externalProbes;
    var external = null;
    if (isPlainObject(probe) && timeField(probe.measuredAtUtc) && countOrNull(probe.completed) > 0 &&
        countOrNull(probe.healthSuccess) !== null && probe.healthSuccess <= probe.completed &&
        countOrNull(probe.readySuccess) !== null && probe.readySuccess <= probe.completed &&
        typeof probe.stale === "boolean" && typeof probe.healthOk === "boolean" && typeof probe.readyOk === "boolean") {
      external = {
        time:timeField(probe.measuredAtUtc), completed:probe.completed, health:probe.healthSuccess,
        ready:probe.readySuccess, status:probe.stale ? "stale" : probe.healthOk && probe.readyOk ? "ok" : "failed",
        label:probe.stale ? "قراءة قديمة" : !probe.healthOk ? "تعذّر الوصول" : !probe.readyOk ? "غير جاهز" : "سليم"
      };
    }
    var blocked = null;
    if (typeof payload.dbBlocked === "boolean") blocked = { blocked: payload.dbBlocked, count: null };
    else if (countOrNull(payload.dbBlocked) !== null) blocked = { blocked: payload.dbBlocked > 0, count: payload.dbBlocked };
    return {
      external:external,
      cpuPercent: nonnegOrNull(payload.cpuPercent),
      memoryUsedBytes: countOrNull(payload.memoryUsedBytes),
      memoryLimitBytes: countOrNull(payload.memoryLimitBytes),
      diskFreeBytes: countOrNull(payload.diskFreeBytes),
      diskTotalBytes: countOrNull(payload.diskTotalBytes),
      dbSizeBytes: countOrNull(payload.dbSizeBytes),
      dbConnections: countOrNull(payload.dbConnections),
      dbMaxConnections: countOrNull(payload.dbMaxConnections),
      dbActive: countOrNull(payload.dbActive),
      dbWaiting: countOrNull(payload.dbWaiting),
      dbDeadlocks: countOrNull(payload.dbDeadlocks),
      dbCacheHitPercent: percentOrNull(payload.dbCacheHitPercent),
      dbLongestQueryMs: nonnegOrNull(payload.dbLongestQueryMs),
      dbBlocked: blocked,
      dbLastAutovacuumUtc: timeField(payload.dbLastAutovacuumUtc),
      lastExternalSuccessUtc: timeField(payload.lastExternalSuccessUtc),
      jobStatus: safeLabel(payload.jobStatus),
      jobStartedAtUtc: timeField(payload.jobStartedAtUtc),
      backupStartedAtUtc: timeField(payload.backupStartedAtUtc),
      snapshotAtUtc: timeField(payload.snapshotAtUtc),
      backupSizeBytes: countOrNull(payload.backupSizeBytes),
      backupDurationSeconds: nonnegOrNull(payload.backupDurationSeconds),
      restoreDurationSeconds: nonnegOrNull(payload.restoreDurationSeconds)
    };
  }

  function interpretPerformance(payload) {
    if (!isPlainObject(payload)) return null;
    var fields = ["windowMinutes", "requestCount", "inFlight", "timeoutCount", "p50Ms", "p95Ms", "p99Ms", "meanMs", "modules"];
    var any = false;
    for (var i = 0; i < fields.length; i += 1) {
      if (Object.hasOwn(payload, fields[i])) { any = true; break; }
    }
    if (!any) return null;
    var modules = [];
    if (Array.isArray(payload.modules)) {
      payload.modules.forEach(function (item) {
        if (!isPlainObject(item)) return;
        var name = safeLabel(item.name);
        if (!name) return;
        modules.push({
          name: name,
          requestCount: countOrNull(item.requestCount),
          errorCount: countOrNull(item.errorCount),
          p95Ms: nonnegOrNull(item.p95Ms)
        });
      });
    }
    var requests = countOrNull(payload.requestCount);
    var errors = countOrNull(payload.errorCount);
    return {
      windowMinutes: countOrNull(payload.windowMinutes),
      requestCount: requests,
      errorCount: errors,
      inFlight: countOrNull(payload.inFlight),
      timeoutCount: countOrNull(payload.timeoutCount),
      officeConnections: countOrNull(payload.officeConnections),
      cancelledCount: countOrNull(payload.cancelledCount),
      conflictCount: countOrNull(payload.conflictCount),
      p50Ms: nonnegOrNull(payload.p50Ms),
      p95Ms: nonnegOrNull(payload.p95Ms),
      p99Ms: nonnegOrNull(payload.p99Ms),
      meanMs: nonnegOrNull(payload.meanMs),
      modules: modules,
      errorRatePercent: requests !== null && requests > 0 && errors !== null ? Math.round(errors / requests * 1000) / 10 : null
    };
  }

  var OFFICE_SCREEN_LABELS = {
    DailyAbsences: "شاشة الغياب اليومي",
    Grades: "شاشة النقط",
    StudentMovements: "شاشة حركات التلاميذ"
  };

  function interpretOffices(payload, now) {
    if (!isPlainObject(payload)) return null;
    var at = safeNow(now);
    var measuredAt = parseIso(payload.measuredAtUtc);
    if (!measuredAt) return null;
    var officeFields = ["activeOffices", "activeSessions", "peakOffices", "rejectedVersions", "versions", "reconnections", "screens"];
    var anyOfficeField = false;
    for (var fieldIndex = 0; fieldIndex < officeFields.length; fieldIndex += 1) {
      if (Object.hasOwn(payload, officeFields[fieldIndex])) { anyOfficeField = true; break; }
    }
    if (!anyOfficeField) return null;
    var versions = [];
    if (Array.isArray(payload.versions)) {
      payload.versions.forEach(function (item) {
        if (!isPlainObject(item)) return;
        var version = safeLabel(item.version);
        var count = countOrNull(item.count);
        if (!version || !/^\d+(\.\d+)*$/.test(version) || count === null) return;
        versions.push({ version: version, count: count });
      });
    }
    var screens = [];
    if (Array.isArray(payload.screens)) {
      payload.screens.forEach(function (item) {
        if (!isPlainObject(item)) return;
        var screen = safeLabel(item.screen);
        var confirmed = countOrNull(item.confirmed);
        var unconfirmed = countOrNull(item.unconfirmed);
        var conflicts = countOrNull(item.conflicts);
        var failed = countOrNull(item.failed);
        var changes = countOrNull(item.changes);
        if (!Object.hasOwn(OFFICE_SCREEN_LABELS, screen) || confirmed === null || unconfirmed === null || conflicts === null || failed === null || changes === null) return;
        screens.push({
          screen: screen, confirmed: confirmed, unconfirmed: unconfirmed,
          conflicts: conflicts, failed: failed, changes: changes,
          saveP95Ms: nonnegOrNull(item.saveP95Ms),
          syncP95Ms: nonnegOrNull(item.syncP95Ms),
          editingP95Ms: nonnegOrNull(item.editingP95Ms)
        });
      });
    }
    return {
      measured: timeParts(measuredAt, at),
      measuredAt: measuredAt,
      activeOffices: countOrNull(payload.activeOffices),
      activeSessions: countOrNull(payload.activeSessions),
      peakOffices: countOrNull(payload.peakOffices),
      rejectedVersions: countOrNull(payload.rejectedVersions),
      versions: versions,
      reconnections: countOrNull(payload.reconnections),
      screens: screens
    };
  }

  var INCIDENT_LABELS = {
    "backup-local": "النسخة المحلية", "backup-external": "النسخة الخارجية",
    "backup-job": "مهمة النسخ", "backup-schedule": "موعد النسخ",
    "backup-overrun": "مدة النسخ", "backup-age": "عمر النسخة الخارجية", disk: "مساحة القرص",
    service: "الخدمة", database: "قاعدة البيانات", storage: "التخزين",
    process: "العملية", backup: "النسخ الاحتياطي", external: "الفحص الخارجي", office: "المكاتب"
  };
  var INCIDENT_REASON_LABELS = {
    "not-ok": "أبلغ المسار عن خلل", "http-status": "استجابة HTTP غير ناجحة",
    "invalid-body": "تعذّرت قراءة الاستجابة", "evidence-missing": "الدليل مفقود",
    "evidence-invalid": "الدليل غير صالح", "evidence-stale": "الدليل قديم",
    "status-failed": "فشلت العملية", overrun: "تجاوزت المهمة المدة المحددة",
    "not-started": "لم تبدأ المهمة في موعدها", "too-old": "تجاوزت النسخة العمر المحدد",
    "disk-high": "تجاوز استخدام القرص حد التحذير",
    unreachable: "تعذر الوصول", "not-ready": "غير جاهز", timeout: "انتهاء المهلة",
    failed: "فشل", stale: "قراءة قديمة", unavailable: "غير متاح"
  };
  var INCIDENT_STAGE_LABELS = {
    healthz: "مسار الصحة", readyz: "مسار الجاهزية", "local-copy": "النسخ المحلي",
    "external-copy": "النقل والتحقق", "backup-job": "تنفيذ النسخ", "backup-schedule": "الجدولة",
    "external-age": "آخر نجاح", disk: "التخزين"
  };
  var INCIDENT_DELIVERY_LABELS = {
    pending: "بانتظار الإرسال", accepted: "قبلت القناة الإشعار",
    failed: "فشل الإرسال", unknown: "حالة الإرسال غير معروفة"
  };
  var INCIDENT_NOTICE_LABELS = { failure: "إشعار الفشل", repeat: "إشعار التكرار", recovery: "إشعار التعافي" };

  function incidentComponentLabel(name) {
    return Object.hasOwn(INCIDENT_LABELS, name) ? INCIDENT_LABELS[name] : name;
  }

  function incidentStageLabel(stage) {
    if (typeof stage !== "string") return "";
    var labels = [];
    stage.split(",").forEach(function (part) {
      var text = part.trim();
      if (!text) return;
      labels.push(Object.hasOwn(INCIDENT_STAGE_LABELS, text) ? INCIDENT_STAGE_LABELS[text] : text);
    });
    return labels.join(" و");
  }

  function incidentReasonLabel(reason) {
    return Object.hasOwn(INCIDENT_REASON_LABELS, reason) ? INCIDENT_REASON_LABELS[reason] : reason;
  }

  function incidentActionText(name) {
    if (name === "service") return "راجع وصول المراقب المستقل إلى مساري الصحة والجاهزية ثم حالة الخدمة على الخادم الأساسي";
    if (name === "database") return "راجع جاهزية قاعدة البيانات والاتصال بها في قسم قاعدة البيانات";
    if (name.startsWith("backup")) return "راجع مهمة النسخ وآخر نجاح مستقل ومسار نقل الدليل";
    if (name === "storage" || name === "disk") return "راجع المساحة المتبقية ونمو التخزين والقرص المقصود";
    if (name === "office") return "راجع اتصال المكاتب وإعادة الاشتراك في قسم المكاتب المتصلة";
    return "راجع المكون المذكور وتفاصيل الحادثة ثم أعد التحديث";
  }

  function incidentDurationMs(item) {
    var end = item.recoveredAt || item.lastSeenAt;
    if (!item.openedAt || !end) return null;
    var ms = end.getTime() - item.openedAt.getTime();
    return ms >= 0 ? ms : null;
  }

  function incidentDurationText(item) {
    var ms = incidentDurationMs(item);
    if (ms === null) return "غير معروف";
    var totalSeconds = Math.floor(ms / 1000);
    if (totalSeconds < 60) return countPhrase(totalSeconds, SECOND);
    var totalMinutes = Math.floor(totalSeconds / 60);
    if (totalMinutes < 60) return countPhrase(totalMinutes, MINUTE);
    var totalHours = Math.floor(totalMinutes / 60);
    if (totalHours < 48) {
      var minutes = totalMinutes % 60;
      return countPhrase(totalHours, HOUR) + (minutes ? " و" + countPhrase(minutes, MINUTE) : "");
    }
    return countPhrase(Math.floor(totalHours / 24), DAY);
  }

  function interpretIncidents(payload, now) {
    if (!isPlainObject(payload)) return null;
    if (payload.schema !== 1) return null;
    var at = safeNow(now);
    var measuredAt = parseIso(payload.measuredAtUtc);
    var completed = countOrNull(payload.completed);
    if (!measuredAt || completed === null) return null;
    if (typeof payload.coverageAvailable !== "boolean" || typeof payload.truncated !== "boolean" || !Array.isArray(payload.incidents)) return null;
    var incidents = [];
    payload.incidents.slice(0, 200).forEach(function (item) {
      if (!isPlainObject(item)) return;
      var name = safeLabel(item.incident);
      var reason = safeLabel(item.reason);
      var stage = typeof item.stage === "string" && item.stage.trim().length <= 80 ? item.stage.trim() : null;
      var attempts = countOrNull(item.attempts);
      var openedAt = parseIso(item.openedAtUtc);
      var lastSeenAt = parseIso(item.lastSeenAtUtc);
      if (!name || !reason || stage === null || attempts === null || !openedAt || !lastSeenAt) return;
      if (item.severity !== "failure" && item.severity !== "warning") return;
      if (["pending", "accepted", "failed", "unknown"].indexOf(item.delivery) < 0) return;
      if (["failure", "repeat", "recovery"].indexOf(item.notice) < 0) return;
      var recoveredAt = isoOrNull(item.recoveredAtUtc);
      if (item.recoveredAtUtc !== null && item.recoveredAtUtc !== undefined && !recoveredAt) return;
      var ackedAt = isoOrNull(item.ackedAtUtc);
      if (item.ackedAtUtc !== null && item.ackedAtUtc !== undefined && !ackedAt) return;
      var lastAttemptAt = isoOrNull(item.lastAttemptAtUtc);
      if (item.lastAttemptAtUtc !== null && item.lastAttemptAtUtc !== undefined && !lastAttemptAt) return;
      incidents.push({
        incident: name, stage: stage, reason: reason, severity: item.severity,
        delivery: item.delivery, notice: item.notice, attempts: attempts,
        openedAt: openedAt, lastSeenAt: lastSeenAt, recoveredAt: recoveredAt,
        ackedAt: ackedAt, lastAttemptAt: lastAttemptAt,
        openedTime: timeParts(openedAt, at), lastSeenTime: timeParts(lastSeenAt, at),
        recoveredTime: recoveredAt ? timeParts(recoveredAt, at) : null,
        ackedTime: ackedAt ? timeParts(ackedAt, at) : null,
        lastAttemptTime: lastAttemptAt ? timeParts(lastAttemptAt, at) : null,
        status: recoveredAt ? "recovered" : "open"
      });
    });
    return {
      measured: timeParts(measuredAt, at),
      measuredAt: measuredAt,
      completed: completed,
      expected: countOrNull(payload.expected),
      longestGapSeconds: countOrNull(payload.longestGapSeconds),
      coverageAvailable: payload.coverageAvailable,
      truncated: payload.truncated,
      stale: payload.stale === true,
      incidents: incidents
    };
  }

  function interpretHistory(payload, now) {
    if (!isPlainObject(payload)) return null;
    var hasPoints = Array.isArray(payload.points);
    var hasEvents = Array.isArray(payload.events);
    if (!hasPoints && !hasEvents) return null;
    var at = safeNow(now);
    var points = [];
    if (hasPoints) {
      payload.points.forEach(function (item) {
        if (!isPlainObject(item)) return;
        var measuredAt = parseIso(item.measuredAtUtc);
        if (!measuredAt || measuredAt.getTime() > at.getTime() + 5000 || typeof item.serviceAvailable !== "boolean") return;
        var diskFree = countOrNull(item.diskFreeBytes);
        var diskTotal = countOrNull(item.diskTotalBytes);
        points.push({
          measuredAt: measuredAt,
          time: timeParts(measuredAt, at),
          serviceAvailable: item.serviceAvailable,
          ready: item.serviceAvailable ? (typeof item.databaseReady === "boolean" ? item.databaseReady : null) : false,
          databaseReady: typeof item.databaseReady === "boolean" ? item.databaseReady : null,
          responseMs: nonnegOrNull(item.responseMs),
          storageUsedPercent: percentOrNull(item.storageUsedPercent),
          errorCount: countOrNull(item.errorCount),
          startedAt: isoOrNull(item.startedAtUtc),
          cpuPercent: nonnegOrNull(item.cpuPercent),
          memoryUsedBytes: countOrNull(item.memoryUsedBytes),
          memoryLimitBytes: countOrNull(item.memoryLimitBytes),
          dbSizeBytes: countOrNull(item.dbSizeBytes),
          dbConnections: countOrNull(item.dbConnections),
          dbActive: countOrNull(item.dbActive),
          dbWaiting: countOrNull(item.dbWaiting),
          dbBlocked: countOrNull(item.dbBlocked),
          diskFreeBytes: diskFree,
          diskTotalBytes: diskTotal,
          diskUsedBytes: diskFree !== null && diskTotal !== null && diskTotal >= diskFree ? diskTotal - diskFree : null,
          networkReceiveBytesPerSecond: nonnegOrNull(item.networkReceiveBytesPerSecond),
          networkSendBytesPerSecond: nonnegOrNull(item.networkSendBytesPerSecond),
          httpRequestCount: countOrNull(item.httpRequestCount),
          httpErrorCount: countOrNull(item.httpErrorCount),
          httpP95Ms: nonnegOrNull(item.httpP95Ms),
          httpMeanMs: nonnegOrNull(item.httpMeanMs),
          officeConnections: countOrNull(item.officeConnections)
        });
      });
    }
    var events = [];
    if (hasEvents) {
      payload.events.forEach(function (item) {
        if (!isPlainObject(item)) return;
        var eventAt = parseIso(item.atUtc);
        var kind = safeLabel(item.kind);
        var status = safeLabel(item.status);
        if (!eventAt || !kind || !status) return;
        events.push({ at: eventAt, time: timeParts(eventAt, at), kind: kind, status: status });
      });
    }
    points.sort(function (a, b) { return a.measuredAt - b.measuredAt; });
    var measured = points.filter(function (point) { return point.ready !== null; });
    var readyCount = measured.filter(function (point) { return point.ready; }).length;
    // The server distinguishes disabled / unavailable / empty / ok. Older
    // payloads without a state fall back to inference from the points received.
    var historyStates = ["disabled", "unavailable", "empty", "ok"];
    var state = historyStates.indexOf(payload.state) >= 0
      ? payload.state
      : points.length ? "ok" : "empty";
    var errorType = typeof payload.errorType === "string" && /^[A-Za-z][A-Za-z0-9]*$/.test(payload.errorType)
      ? payload.errorType
      : null;
    return {
      points: points,
      events: events,
      state: state,
      errorType: state === "unavailable" ? errorType : null,
      intervalMs: (countOrNull(payload.sampleIntervalSeconds) || 60) * 1000,
      limit: countOrNull(payload.maxPoints) || 2000,
      pointCount: points.length,
      readyCount: readyCount,
      measuredCount: measured.length,
      readinessPercent: measured.length ? Math.round(readyCount / measured.length * 1000) / 10 : null
    };
  }

  function evidenceHelp(item) {
    if (item.status === "ok") return "لا إجراء مطلوب لهذا الدليل في هذه القراءة.";
    if (item.key === "local") return "راجع مهمة النسخ المحلي ووقت آخر قياس، ثم أعد التحديث.";
    if (item.key === "external") return "راجع التحقق الخارجي ومسار نقل الدليل. نجاح النسخ المحلي لا يثبت النسخة الخارجية.";
    return "راجع تجربة الاستعادة. نجاح النسخ وحده لا يثبت الاستعادة.";
  }

  function readingHelp(key, status) {
    if (status === "ok" || status === "plain") return "لا إجراء مطلوب لهذه القراءة الآن.";
    if (key === "service") return "تحقق من تشغيل الخدمة على الخادم الأساسي ثم أعد التحديث.";
    if (key === "database") return "تحقق من جاهزية قاعدة البيانات والاتصال بها ثم أعد التحديث.";
    if (key === "response") return "أعد التحديث للتحقق من زمن فحص قاعدة البيانات.";
    if (key === "storage") return "راجع المساحة المتبقية ونمو التخزين قبل اتخاذ إجراء.";
    if (key === "errors") return "راجع أخطاء الاستجابات المسجلة منذ بدء العملية.";
    return "أعد تحديث القراءة للتحقق من الحالة.";
  }

  function interpretRecovery(payload, now) {
    if (!isPlainObject(payload)) return null;
    var at = safeNow(now);
    function timeField(value) { var date = isoOrNull(value); return date ? timeParts(date, at) : null; }
    var measured = timeField(payload.measuredAtUtc);
    var windowStart = timeField(payload.nextBackupWindowStartUtc);
    var windowEnd = timeField(payload.nextBackupWindowEndUtc);
    if (!measured || !windowStart || !windowEnd || payload.scheduleSource !== "timer-template" ||
        Date.parse(payload.nextBackupWindowStartUtc) > Date.parse(payload.nextBackupWindowEndUtc)) return null;
    var verified = timeField(payload.lastExternalSuccessUtc);
    var policyMatches = verified && payload.encryption === "age" && payload.checksum === "sha256" &&
      countOrNull(payload.retentionDays) > 0 && payload.retentionDays <= 3650 &&
      timeField(payload.policyMeasuredAtUtc) &&
      Date.parse(payload.policyMeasuredAtUtc) === Date.parse(payload.lastExternalSuccessUtc);
    var drill = null;
    if (isPlainObject(payload.drill)) {
      var d = payload.drill;
      var dMeasured = timeField(d.measuredAtUtc);
      var dOutage = timeField(d.outageAtUtc);
      var dSnapshot = timeField(d.snapshotAtUtc);
      var dVerified = timeField(d.verifiedAtUtc);
      var dReady = timeField(d.officesReadyAtUtc);
      var rpoSeconds = countOrNull(d.rpoSeconds);
      var rtoSeconds = countOrNull(d.rtoSeconds);
      if (!dMeasured || !dOutage || !dSnapshot || !dVerified || !dReady || rpoSeconds === null || rtoSeconds === null) return null;
      var times = [d.snapshotAtUtc, d.verifiedAtUtc, d.outageAtUtc, d.officesReadyAtUtc, d.measuredAtUtc, payload.measuredAtUtc].map(Date.parse);
      if (times.some(function (t, index) { return index > 0 && t < times[index - 1]; })) return null;
      drill = {
        measured: dMeasured, outage: dOutage, snapshot: dSnapshot, verified: dVerified, officesReady: dReady,
        rpoSeconds: rpoSeconds, rtoSeconds: rtoSeconds,
        rpoTargetHours: nonnegOrNull(d.rpoTargetHours), rtoTargetMinutes: nonnegOrNull(d.rtoTargetMinutes),
        rpoMet: typeof d.rpoMet === "boolean" ? d.rpoMet : null,
        rtoMet: typeof d.rtoMet === "boolean" ? d.rtoMet : null
      };
    }
    return {
      measured: measured,
      lastExternalSuccessUtc: verified,
      jobStatus: ["running", "ok", "failed"].indexOf(payload.jobStatus) >= 0 ? payload.jobStatus : null,
      jobStartedAtUtc: timeField(payload.jobStartedAtUtc),
      backupStartedAtUtc: timeField(payload.backupStartedAtUtc),
      snapshotAtUtc: timeField(payload.snapshotAtUtc),
      backupSizeBytes: countOrNull(payload.backupSizeBytes),
      backupDurationSeconds: nonnegOrNull(payload.backupDurationSeconds),
      retentionDays: policyMatches ? payload.retentionDays : null,
      encryption: policyMatches ? "age" : null,
      checksum: policyMatches ? "sha256" : null,
      policyMeasuredAtUtc: policyMatches ? timeField(payload.policyMeasuredAtUtc) : null,
      nextWindowStart: windowStart,
      nextWindowEnd: windowEnd,
      scheduleSource: safeLabel(payload.scheduleSource),
      dataAgeSeconds: nonnegOrNull(payload.dataAgeSeconds),
      dataAgeBasis: safeLabel(payload.dataAgeBasis),
      rpoTargetHours: nonnegOrNull(payload.rpoTargetHours),
      rtoTargetMinutes: nonnegOrNull(payload.rtoTargetMinutes),
      rpoExceeded: typeof payload.rpoExceeded === "boolean" ? payload.rpoExceeded : null,
      drill: drill
    };
  }

  var PURGE_STATUSES = ["unknown", "waiting", "running", "retrying", "succeeded", "partial", "failed", "cancelled"];
  var QUEUE_FIELDS = ["pending", "previewing", "awaitingReview", "blocked", "uncertain", "failed", "committed", "cancelled", "skipped"];

  function interpretJobs(payload, now) {
    if (!isPlainObject(payload)) return null;
    var at = safeNow(now);
    function timeField(value) { var date = isoOrNull(value); return date ? timeParts(date, at) : null; }
    var measured = timeField(payload.measuredAtUtc);
    if (!measured || !isPlainObject(payload.purge)) return null;
    var p = payload.purge;
    if (PURGE_STATUSES.indexOf(p.status) < 0) return null;
    var purge = {
      status: p.status,
      lastOutcome: ["succeeded", "partial", "failed", "cancelled"].indexOf(p.lastOutcome) >= 0 ? p.lastOutcome : null,
      attempts: countOrNull(p.attempts),
      lastStarted: timeField(p.lastStartedAtUtc),
      lastFinished: timeField(p.lastFinishedAtUtc),
      lastDurationSeconds: nonnegOrNull(p.lastDurationSeconds),
      nextExpected: timeField(p.nextExpectedAtUtc),
      scannedCount: countOrNull(p.scannedCount),
      purgedCount: countOrNull(p.purgedCount),
      alreadyPurgedCount: countOrNull(p.alreadyPurgedCount),
      missingFileCount: countOrNull(p.missingFileCount),
      deletedFileCount: countOrNull(p.deletedFileCount),
      bytesReclaimed: countOrNull(p.bytesReclaimed),
      fileDeleteFailureCount: countOrNull(p.fileDeleteFailureCount),
      rowDeleteFailureCount: countOrNull(p.rowDeleteFailureCount),
      invalidExpiryCount: countOrNull(p.invalidExpiryCount),
      notYetDueCount: countOrNull(p.notYetDueCount),
      invalidPathCount: countOrNull(p.invalidPathCount),
      batchCount: countOrNull(p.batchCount)
    };
    var queue = null;
    if (payload.officeQueue !== null && payload.officeQueue !== undefined) {
      if (!isPlainObject(payload.officeQueue)) return null;
      queue = { reportingOffices: countOrNull(payload.officeQueue.reportingOffices) };
      if (queue.reportingOffices === null) return null;
      QUEUE_FIELDS.forEach(function (field) { queue[field] = countOrNull(payload.officeQueue[field]); });
    }
    return { measured: measured, purge: purge, officeQueue: queue };
  }

  function insightQueryId(value) {
    if (typeof value !== "string") return null;
    var text = value.trim();
    return /^-?\d{1,19}$/.test(text) ? text : null;
  }

  function insightTable(value) {
    if (typeof value !== "string") return null;
    var text = value.trim();
    if (!text || text.length > 128) return null;
    return /^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)?$/.test(text) ? text : null;
  }

  // Every insights list is independently null (unavailable) or [] (a successful
  // empty reading). A non-empty list whose rows are all unreadable also stays
  // null, so missing evidence is never collapsed into a fake empty or zero.
  function readInsightList(value, limit, readItem) {
    if (value === null || value === undefined) return null;
    if (!Array.isArray(value)) return null;
    if (!value.length) return [];
    var items = [];
    value.forEach(function (item) {
      var read = readItem(item);
      if (read) items.push(read);
    });
    return items.length ? items.slice(0, limit) : null;
  }

  function interpretInsights(payload) {
    if (!isPlainObject(payload)) return null;
    var keys = ["queries", "tables", "locks", "transactions", "apm", "plans"];
    var any = false;
    for (var i = 0; i < keys.length; i += 1) {
      if (Object.hasOwn(payload, keys[i])) { any = true; break; }
    }
    if (!any) return null;
    var apm = null;
    if (isPlainObject(payload.apm)) {
      apm = {
        windowMinutes: countOrNull(payload.apm.windowMinutes),
        modules: readInsightList(payload.apm.modules, 50, function (item) {
          if (!isPlainObject(item)) return null;
          var name = safeLabel(item.name);
          if (!name) return null;
          return {
            name: name,
            requests: countOrNull(item.requests),
            commands: countOrNull(item.commands),
            dbMs: nonnegOrNull(item.dbMs),
            requestMs: nonnegOrNull(item.requestMs)
          };
        })
      };
    }
    return {
      queries: readInsightList(payload.queries, 10, function (item) {
        if (!isPlainObject(item)) return null;
        var queryId = insightQueryId(item.queryId);
        var calls = countOrNull(item.calls);
        var totalMs = nonnegOrNull(item.totalMs);
        var meanMs = nonnegOrNull(item.meanMs);
        var maxMs = nonnegOrNull(item.maxMs);
        if (!queryId || calls === null || totalMs === null || meanMs === null || maxMs === null) return null;
        return { queryId: queryId, calls: calls, totalMs: totalMs, meanMs: meanMs, maxMs: maxMs };
      }),
      tables: readInsightList(payload.tables, 10, function (item) {
        if (!isPlainObject(item)) return null;
        var table = insightTable(item.table);
        var seqScans = countOrNull(item.seqScans);
        var indexScans = countOrNull(item.indexScans);
        var seqRows = countOrNull(item.seqRows);
        if (!table || seqScans === null || indexScans === null || seqRows === null) return null;
        return { table: table, seqScans: seqScans, indexScans: indexScans, seqRows: seqRows };
      }),
      locks: readInsightList(payload.locks, 10, function (item) {
        if (!isPlainObject(item)) return null;
        var waitingPid = countOrNull(item.waitingPid);
        var blockingPid = countOrNull(item.blockingPid);
        var waitMs = item.waitMs === null ? null : nonnegOrNull(item.waitMs);
        if (waitingPid === null || blockingPid === null || waitMs === null && item.waitMs !== null) return null;
        return { waitingPid: waitingPid, blockingPid: blockingPid, waitMs: waitMs };
      }),
      transactions: readInsightList(payload.transactions, 10, function (item) {
        if (!isPlainObject(item)) return null;
        var pid = countOrNull(item.pid);
        var ageMs = nonnegOrNull(item.ageMs);
        if (pid === null || ageMs === null || typeof item.idle !== "boolean") return null;
        return { pid: pid, ageMs: ageMs, idle: item.idle };
      }),
      apm: apm,
      plans: readInsightList(payload.plans, 20, function (item) {
        if (!isPlainObject(item)) return null;
        var name = safeLabel(item.name);
        var seqScans = countOrNull(item.seqScans);
        var indexScans = countOrNull(item.indexScans);
        var totalCost = nonnegOrNull(item.totalCost);
        if (!name || seqScans === null || indexScans === null || totalCost === null) return null;
        return { name: name, seqScans: seqScans, indexScans: indexScans, totalCost: totalCost };
      })
    };
  }

  var CHART_METRICS = {
    responseMs: { label: "زمن فحص القاعدة", unit: "مللي ثانية", window: "فحص لحظي عند كل عينة" },
    databaseReady: { label: "جاهزية القاعدة الداخلية", unit: "جاهز / غير جاهز", window: "حالة لحظية عند كل عينة، منفصلة عن التوافر الخارجي" },
    storageUsedPercent: { label: "نسبة التخزين المستخدم", unit: "٪", window: "قراءة لحظية للمسار المضبوط" },
    cpuPercent: { label: "استهلاك المعالج", unit: "٪", window: "متوسط منذ القراءة السابقة للمصدر نفسه" },
    memoryUsedBytes: { label: "الذاكرة المستخدمة", unit: "بايت", window: "قراءة لحظية" },
    dbSizeBytes: { label: "حجم PostgreSQL", unit: "بايت", window: "حجم لحظي لقاعدة التطبيق" },
    dbConnections: { label: "اتصالات القاعدة", unit: "اتصال", window: "لقطة لحظية تشمل اتصال الفحص" },
    dbActive: { label: "اتصالات نشطة", unit: "اتصال", window: "لقطة لحظية" },
    dbWaiting: { label: "اتصالات منتظرة", unit: "اتصال", window: "لقطة لحظية" },
    dbBlocked: { label: "اتصالات محجوبة", unit: "اتصال", window: "لقطة لحظية" },
    diskFreeBytes: { label: "المساحة الحرة", unit: "بايت", window: "قراءة لحظية للمسار المضبوط" },
    diskUsedBytes: { label: "المساحة المستخدمة", unit: "بايت", window: "الكلية ناقص الحرة عند كل عينة" },
    networkReceiveBytesPerSecond: { label: "الشبكة الواردة", unit: "بايت/ثانية", window: "معدل منذ آخر عينة" },
    networkSendBytesPerSecond: { label: "الشبكة الصادرة", unit: "بايت/ثانية", window: "معدل منذ آخر عينة" },
    httpRequestCount: { label: "طلبات التطبيق", unit: "طلب", window: "مجموع آخر 60 دقيقة متحرك عند كل عينة؛ لا يُجمع عبر العينات" },
    httpErrorCount: { label: "أخطاء HTTP", unit: "خطأ", window: "مجموع آخر 60 دقيقة متحرك عند العينة؛ لا يُجمع عبر العينات" },
    httpMeanMs: { label: "متوسط زمن الطلب", unit: "مللي ثانية", window: "متوسط طلبات آخر 60 دقيقة عند كل عينة" },
    httpP95Ms: { label: "P95 زمن الطلب (تقديري)", unit: "مللي ثانية", window: "مئين تقديري لآخر 60 دقيقة متحرك عند العينة؛ 60 ثانية فأكثر تعني فئة التجاوز العليا للمخطط لا قراءة دقيقة" },
    officeConnections: { label: "اتصالات المكاتب المفتوحة", unit: "اتصال", window: "لقطة لحظية عند العينة" },
    errorCount: { label: "أخطاء العملية التراكمية", unit: "خطأ", window: "تراكمي منذ بدء العملية ويتصفر عند إعادة التشغيل" }
  };

  function chartValue(point, key) {
    if (key === "databaseReady") return point.databaseReady === null ? null : point.databaseReady ? 1 : 0;
    var value = point[key];
    return typeof value === "number" && Number.isFinite(value) ? value : null;
  }

  function buildChartSummary(history, key) {
    if (!history || !CHART_METRICS[key]) return null;
    var points = history.points;
    var values = [];
    points.forEach(function (point) {
      var value = chartValue(point, key);
      if (value !== null) values.push({ at: point.measuredAt, value: value, startedAt: point.startedAt });
    });
    if (!values.length) return { key: key, count: 0, last: null, min: null, max: null, firstAt: null, lastAt: null, restarts: 0 };
    var restarts = 0;
    for (var i = 1; i < values.length; i++) {
      if (values[i].startedAt && values[i - 1].startedAt && values[i].startedAt.getTime() !== values[i - 1].startedAt.getTime()) restarts++;
    }
    return {
      key: key,
      count: values.length,
      last: values[values.length - 1].value,
      min: Math.min.apply(null, values.map(function (v) { return v.value; })),
      max: Math.max.apply(null, values.map(function (v) { return v.value; })),
      firstAt: values[0].at,
      lastAt: values[values.length - 1].at,
      restarts: restarts
    };
  }

  function formatBytesPerDay(value) {
    var sign = value < 0 ? "−" : "+";
    return sign + formatBytes(Math.abs(value)) + "/يوم";
  }

  function buildStorageTrendRows(history, details, state, stamp, nowMs) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    var points = history ? history.points : [];
    var disk = points.filter(function (p) { return p.diskUsedBytes !== null && p.diskTotalBytes > 0; });
    var db = points.filter(function (p) { return p.dbSizeBytes !== null; });
    var latest = disk[disk.length - 1];
    var live = details && details.diskTotalBytes > 0 && details.diskFreeBytes !== null &&
      details.diskFreeBytes <= details.diskTotalBytes;
    var reading = live ? details : latest;
    if (reading) {
      var used = reading.diskTotalBytes - reading.diskFreeBytes;
      var percent = 100 * used / reading.diskTotalBytes;
      rows.push(factRow("storage-current", live ? "قرص البيانات الآن" : "قرص البيانات في آخر عينة محفوظة",
        formatBytes(reading.diskFreeBytes) + " متاح من " + formatBytes(reading.diskTotalBytes),
        percent > 80 ? "caution" : "plain", "المستخدم " + formatBytes(used) + " (" + formatPercent(percent) +
          "). القياس لنظام الملفات الذي يحتوي مسار التخزين المضبوط." + (live ? "" : " وقت العينة " + stamp(latest.time) + ".")));
    } else {
      var currentNote = "تحقّق من مسار التخزين المضبوط وصلاحية قراءته.";
      if (history && history.state === "disabled") currentNote = "التاريخ غير مفعّل في إعدادات الخادم، فلا نقاط قرص محفوظة للمقارنة.";
      else if (history && history.state === "unavailable") currentNote = "مخزن التاريخ غير متوفر" + (history.errorType ? " (" + history.errorType + ")" : "") + "، فلا نقاط قرص محفوظة للمقارنة.";
      else if (history && history.state === "empty") currentNote = "مخزن التاريخ متاح لكن لا عينات قرص في الفترة المختارة.";
      rows.push(factRow("storage-current", "قرص البيانات", "غير متوفر", "unknown", currentNote));
    }
    if (!history) {
      rows.push(factRow("storage-trend", "نمو التخزين والتوقع", stateWord(state), "unknown", "تحتاج المقارنة إلى نقاط تاريخية."));
      return rows;
    }
    var stableCapacity = disk.every(function (p) { return p.diskTotalBytes === latest.diskTotalBytes; }) &&
      !(live && latest && details.diskTotalBytes !== latest.diskTotalBytes);
    function growth(samples, key, id, title, stable) {
      var first = samples[0], last = samples[samples.length - 1];
      var days = samples.length >= 2 ? (last.measuredAt - first.measuredAt) / 86400000 : 0;
      if (days <= 0 || !stable) {
        rows.push(factRow(id, title, "غير متوفر", "unknown", stable ? "يلزم قياسان في وقتين مختلفين." : "تغيرت سعة القرص خلال الفترة."));
        return null;
      }
      var delta = last[key] - first[key];
      var signed = (delta < 0 ? "−" : delta > 0 ? "+" : "") + formatBytes(Math.abs(delta));
      rows.push(factRow(id, title, signed + " · " + formatBytesPerDay(delta / days), "plain",
        "تغيّر مرصود من " + stamp(first.time) + " إلى " + stamp(last.time) + " عبر " + samples.length + " عينة."));
      return delta / days;
    }
    growth(db, "dbSizeBytes", "storage-db-growth", "نمو حجم PostgreSQL المرصود", true);
    var rate = growth(disk, "diskUsedBytes", "storage-disk-growth", "نمو المساحة المستخدمة المرصود", stableCapacity);
    var reasons = [];
    if (history.state === "disabled") reasons.push("التاريخ غير مفعّل فلا نقاط نمو محفوظة");
    else if (history.state === "unavailable") reasons.push("مخزن التاريخ غير متوفر" + (history.errorType ? " (" + history.errorType + ")" : ""));
    else if (history.state === "empty") reasons.push("لا عينات قرص محفوظة في الفترة المختارة");
    if (disk.length < 3) reasons.push("أقل من ثلاث عينات صالحة للمساحة");
    if (!stableCapacity) reasons.push("تغيرت السعة الكلية خلال الفترة");
    if (disk.length >= 3) {
      var spanMs = latest.measuredAt - disk[0].measuredAt;
      var cadence = Math.max(history.intervalMs, (history.windowMs || spanMs) / Math.max(1, history.limit - 1));
      var age = (typeof nowMs === "number" ? nowMs : Date.now()) - latest.measuredAt;
      if (spanMs < 86400000) reasons.push("المدى أقل من 24 ساعة، اختر 7 أيام أو 30 يومًا");
      if (age < -5000 || age > 3 * history.intervalMs) reasons.push("وقت آخر قياس مستقبلي أو قديم");
      if (disk.some(function (p, i) { return i && p.measuredAt - disk[i - 1].measuredAt > 3 * cadence; })) {
        reasons.push("فجوة رصد كبيرة داخل الفترة");
      }
      if (rate !== null && rate <= 0) reasons.push(rate < 0 ? "المساحة المستخدمة تناقصت" : "لا نمو موجب في المساحة");
    }
    if (!reasons.length && rate > 0) {
      var daysLeft = latest.diskFreeBytes / rate;
      var daysText = !daysLeft ? "القرص ممتلئ في آخر عينة" : daysLeft < 0.1 ? "أقل من عُشر يوم" : "نحو " + formatDecimal(daysLeft) + " يومًا إلى الامتلاء";
      rows.push(factRow("storage-forecast", "توقع امتلاء القرص", daysText, "plain",
        "تقدير خطي من المساحة المتاحة عند " + stamp(latest.time) + " إذا استمر معدل نمو استخدام القرص في الفترة المختارة."));
    } else {
      rows.push(factRow("storage-forecast", "توقع امتلاء القرص", "غير متوفر", "unknown", reasons.join(" · ") + "."));
    }
    return rows;
  }

  function interpretReleases(payload, now) {
    if (!isPlainObject(payload)) return null;
    var at = safeNow(now);
    function timeField(value) { var date = isoOrNull(value); return date ? timeParts(date, at) : null; }
    var serverVersion = safeLabel(payload.serverVersion);
    var started = timeField(payload.startedAtUtc);
    if (!serverVersion || !started) return null;
    var events = null;
    if (Array.isArray(payload.events)) {
      if (payload.events.length > 50) return null;
      events = [];
      for (var i = 0; i < payload.events.length; i++) {
        var item = payload.events[i];
        if (!isPlainObject(item)) return null;
        var eventTime = timeField(item.atUtc);
        if (!eventTime || ["activate", "rollback"].indexOf(item.action) < 0 ||
            ["healthy", "restored", "recovery-required"].indexOf(item.outcome) < 0 ||
            !/^[0-9a-f]{12}$/.test(item.fromImage || "") || !/^[0-9a-f]{12}$/.test(item.toImage || "")) return null;
        events.push({ at: eventTime, action: item.action, outcome: item.outcome, fromImage: item.fromImage, toImage: item.toImage });
      }
    } else if (payload.events !== null) {
      return null;
    }
    return {
      serverVersion: serverVersion,
      minClientVersion: safeLabel(payload.minClientVersion),
      started: started,
      events: events
    };
  }

  var RELEASE_OUTCOME_TEXT = {
    healthy: "تأكدت الوجهة الجديدة", restored: "عادت الصورة السابقة", "recovery-required": "الحالة غير مؤكدة وتحتاج مراجعة"
  };

  function buildReleaseRows(releases, offices, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    if (!releases) {
      rows.push(factRow("releases-extra", "قراءة الإصدارات والنشر", stateWord(state), "unknown", "تأتي من قراءة الإصدارات المحمية عند توفرها."));
      return rows;
    }
    rows.push(factRow("release-server-version", "إصدار تجميعة الخادم", releases.serverVersion, "plain", "من تجميعة الخادم العاملة الآن."));
    var releaseRelative = relativeTextOf(releases.started, relativeOf);
    rows.push(factRow("release-started", "بدء العملية", stamp(releases.started), "plain", (releaseRelative ? releaseRelative + ". " : "") + "بدء العملية وحده لا يثبت نشرًا."));
    rows.push(factRow("release-min-client", "الحد الأدنى لإصدار العميل", releases.minClientVersion || "غير متوفر", releases.minClientVersion ? "plain" : "unknown", "الطلبات دون هذا الحد تُرفض. لا يُستنتج من إصدارات المكاتب المبلّغة."));
    if (offices) {
      var versionText = offices.versions && offices.versions.length
        ? offices.versions.map(function (v) { return v.version + " × " + v.count; }).join(" · ")
        : "غير متوفر";
      rows.push(factRow("release-office-versions", "إصدارات المكاتب المبلّغة", versionText, offices.versions && offices.versions.length ? "plain" : "unknown",
        "طلبات مرفوضة لإصدار قديم: " + (offices.rejectedVersions === null ? "غير متوفر" : offices.rejectedVersions) + " في نافذة آخر ساعة."));
    } else {
      rows.push(factRow("release-office-versions", "إصدارات المكاتب المبلّغة", "غير متوفر", "unknown", "لا قراءة مكاتب في هذه اللقطة."));
    }
    if (releases.events === null) {
      rows.push(factRow("release-history", "سجل النشر", "غير متوفر", "unknown", "دليل النشر غائب أو رفضته القراءة الصارمة. غيابه لا ينفي نشرًا سابقًا ولا يثبته."));
    } else if (!releases.events.length) {
      rows.push(factRow("release-history", "سجل النشر", "لا أحداث مسجلة", "plain", "الدليل صالح لكنه فارغ."));
    } else {
      releases.events.forEach(function (event, index) {
        rows.push(factRow("release-event-" + index, (index === 0 ? "آخر عملية · " : "") + (event.action === "rollback" ? "رجوع صورة" : "تفعيل صورة"),
          RELEASE_OUTCOME_TEXT[event.outcome] || event.outcome,
          event.outcome === "recovery-required" ? "failed" : "plain",
          stamp(event.at) + " · من " + event.fromImage + " إلى " + event.toImage + " (المطلوب، وتحدد النتيجة ما تأكد)."));
      });
    }
    return rows;
  }

  // One shared reading of a purge worker state for both the priorities queue
  // and the jobs rows: while waiting, the last finished outcome still applies.
  function purgeState(purge) {
    var outcome = purge.status === "waiting" ? purge.lastOutcome : purge.status;
    var tone;
    if (outcome === "failed" || outcome === "cancelled") tone = "failed";
    else if (purge.status === "partial" || purge.lastOutcome === "partial" || purge.status === "retrying") tone = "caution";
    else if (purge.status === "unknown") tone = "unknown";
    else if (outcome === "succeeded") tone = "ok";
    else tone = "plain";
    return { outcome: outcome, tone: tone };
  }

  var SUPPLEMENTAL_SOURCES = [
    { key: "details", name: "بيانات الخادم التفصيلية" },
    { key: "performance", name: "قياسات أداء التطبيق" },
    { key: "offices", name: "قياس المكاتب المتصلة" },
    { key: "incidents", name: "ملخص الحوادث المستقل" },
    { key: "recovery", name: "دليل النسخ والاستعادة الإضافي" },
    { key: "jobs", name: "قراءة المهام الخلفية" },
    { key: "releases", name: "سجل الإصدارات والنشر" },
    { key: "history", name: "التاريخ الداخلي" }
  ];

  function buildPriorities(view, views, states) {
    if (!view) return [];
    var readings = snapshotPriorities(view).concat(
      serverPriorities(views.details, views.incidents),
      backupJobPriorities(views.details, views.recovery),
      performancePriorities(views.performance),
      officePriorities(views.offices)
    );
    return rankPriorities(mergeIncidentPriorities(readings, views.incidents).concat(
      recoveryPriorities(views.recovery),
      jobPriorities(views.jobs),
      insightsPriorities(views.insights),
      releasePriorities(views.releases),
      coveragePriorities(views, states)
    ));
  }

  function snapshotPriorities(view) {
    var items = [];
    (view.evidence || []).forEach(function (item) {
      items.push({
        id: "evidence-" + item.key,
        name: item.heading,
        status: item.status,
        label: item.stateLabel,
        note: item.note,
        help: evidenceHelp(item),
        time: item.time || null
      });
    });
    (view.readings || []).forEach(function (item) {
      items.push({
        id: "reading-" + item.key,
        name: item.heading + (item.headingLtr ? " " + item.headingLtr : ""),
        status: item.status === "plain" ? "ok" : item.status,
        label: item.value,
        note: item.note,
        help: readingHelp(item.key, item.status),
        time: view.measured
      });
    });
    return items;
  }

  function serverPriorities(details, incidents) {
    var items = [];
    var openServiceIncident = !!(incidents && !incidents.stale && incidents.incidents && incidents.incidents.some(function (item) {
      return item.incident === "service" && item.status === "open";
    }));
    if (details && details.external && !openServiceIncident) {
      var probe = details.external;
      items.push({ id:"external-probe", name:"الفحص الخارجي", status:probe.status, label:probe.label,
        note:"فحص مستقل للخدمة والجاهزية.", time:probe.time,
        help:probe.status === "ok" ? "نجح آخر فحص." : "راجع المراقب المستقل وتوقيت نقل النتائج وحالة الاتصال بالخادم." });
    }
    if (details && details.dbBlocked && details.dbBlocked.blocked) {
      items.push({
        id: "details-db-blocked",
        name: "حظر قاعدة البيانات",
        status: "caution",
        label: details.dbBlocked.count !== null ? "محظور " + details.dbBlocked.count : "يوجد حظر",
        note: "أُبلِغ عن جلسات محظورة في قاعدة البيانات.",
        help: "راجع الجلسات المحظورة وأطول استعلام، ثم أعد التحديث.",
        time: null
      });
    }
    if (details && details.dbDeadlocks !== null && details.dbDeadlocks > 0) {
      items.push({
        id: "details-db-deadlocks",
        name: "تعارضات قاعدة البيانات",
        status: "caution",
        label: String(details.dbDeadlocks),
        note: "عدد التعارضات المتراكم منذ آخر إعادة ضبط للإحصاءات.",
        help: "راجع التعارضات وأثرها على العمليات، ثم أعد التحديث.",
        time: null
      });
    }
    return items;
  }

  function backupJobPriorities(details, recovery) {
    var items = [];
    var backupJob = recovery && recovery.jobStatus ? recovery : details;
    if (backupJob && backupJob.jobStatus) {
      var job = backupJob.jobStatus.toLowerCase();
      if (job === "failed" || job === "error" || backupJob.jobStatus === "فشل") {
        items.push({
          id: "details-job",
          name: "حالة المهمة",
          status: "failed",
          label: "فشل",
          note: "فشلت آخر محاولة للنسخ الاحتياطي.",
          help: "راجع سجل المهمة وآخر نجاح مستقل، ثم أعد التحديث.",
          time: backupJob.jobStartedAtUtc || null
        });
      }
    }
    return items;
  }

  function performancePriorities(performance) {
    var items = [];
    if (performance && performance.timeoutCount !== null && performance.timeoutCount > 0) {
      items.push({
        id: "performance-timeouts",
        name: "مهلات الطلبات",
        status: "caution",
        label: String(performance.timeoutCount),
        note: "سُجّلت مهلات في نافذة قياس الأداء.",
        help: "راجع أداء الوحدات المتأثرة في قسم أداء التطبيق.",
        time: null
      });
    }
    return items;
  }

  function officePriorities(offices) {
    var items = [];
    if (offices) {
      if (offices.activeOffices === null) {
        items.push({
          id: "office-active",
          name: "قياس المكاتب الحديث",
          status: "unknown",
          label: "غير متوفر",
          note: "لم تصل تقارير حديثة من المكاتب. غياب القياس لا يعني صفر مكاتب.",
          help: "راجع قسم المكاتب المتصلة ووصول تقارير التطبيق الحديثة، ولا تستنتج انقطاع مكتب من الغياب وحده.",
          time: offices.measured || null
        });
      }
      if (offices.rejectedVersions !== null && offices.rejectedVersions > 0) {
        items.push({
          id: "office-rejected-versions",
          name: "طلبات ترقية مرفوضة",
          status: "caution",
          label: String(offices.rejectedVersions),
          note: "سُجّلت طلبات بإصدار دون الحد الأدنى وبقيت خارج تقدير المكاتب المتصلة.",
          help: "راجع إصدار تطبيق المكاتب والحد الأدنى المعتمد في قسم المكاتب المتصلة.",
          time: offices.measured || null
        });
      }
      (offices.screens || []).forEach(function (screen) {
        var screenFailed = screen.failed > 0;
        var screenIssue = screen.unconfirmed > 0 || screen.conflicts > 0;
        if (!screenFailed && !screenIssue) return;
        items.push({
          id: "office-screen-" + screen.screen,
          name: officeScreenLabel(screen.screen),
          status: screenFailed ? "failed" : "caution",
          label: screenFailed ? "حفظ فاشل " + screen.failed : screen.unconfirmed ? "حفظ غير مؤكد " + screen.unconfirmed : "تعارضات " + screen.conflicts,
          note: "غير مؤكدة " + screen.unconfirmed + " · تعارضات " + screen.conflicts + " · فاشلة " + screen.failed + " في نافذة قياس المكاتب.",
          help: "راجع تأكيدات الحفظ والتعارضات لهذه الشاشة في قسم المكاتب المتصلة. تأكيد الحفظ كما تراه الشاشة منفصل عن زمن طلب الخادم.",
          time: offices.measured || null
        });
      });
    }
    return items;
  }

  function mergeIncidentPriorities(items, incidents) {
    if (incidents) {
      // A current external incident can describe the same backup or disk
      // condition as the snapshot. Keep both readings in their detail sections.
      var matchingReadings = { "backup-local": "evidence-local", "backup-external": "evidence-external",
        "backup-job": "details-job", disk: "reading-storage" };
      if (!incidents.stale) {
        var covered = new Set(incidents.incidents.filter(function (item) {
          return item.status === "open" && (item.reason === "status-failed" || item.reason === "disk-high");
        }).map(function (item) { return matchingReadings[item.incident]; }));
        items = items.filter(function (entry) {
          return !covered.has(entry.id) || (entry.status !== "failed" && entry.status !== "caution");
        });
      }
      if (incidents.stale) {
        items.push({
          id: "incident-summary",
          name: "ملخص الحوادث المستقل",
          status: "stale",
          label: "قديم",
          note: "ملخص المراقب المستقل أقدم من آخر قراءة متوقعة، فالوقائع الأحدث قد لا تظهر بعد.",
          help: "راجع نقل ملخص المراقب المستقل وتوقيت آخر قياس في قسم التنبيهات والحوادث.",
          time: incidents.measured || null
        });
      }
      (incidents.incidents || []).forEach(function (item) {
        if (item.status !== "open" && item.delivery !== "failed") return;
        var stageText = incidentStageLabel(item.stage);
        var deliveryFailed = item.delivery === "failed";
        items.push({
          id: "incident-" + item.openedAt.getTime() + "-" + item.incident,
          name: incidentComponentLabel(item.incident) + (stageText ? " — " + stageText : ""),
          status: incidents.stale ? "stale" : deliveryFailed || item.severity === "failure" ? "failed" : "caution",
          label: (item.status === "open" ? "جارية" : "متعافية") + (deliveryFailed ? " · فشل الإرسال" : "") + (incidents.stale ? " · قراءة قديمة" : ""),
          note: incidentReasonLabel(item.reason) + " · المدة التقديرية " + incidentDurationText(item),
          help: deliveryFailed ? "تحقق من قناة التنبيه وآخر محاولة إرسال في سجل الحوادث." : incidentActionText(item.incident) + ".",
          time: item.lastSeenTime || null
        });
      });
    }
    return items;
  }

  function recoveryPriorities(recovery) {
    var items = [];
    if (recovery && recovery.rpoExceeded === true) {
      items.push({
        id: "recovery-rpo",
        name: "عمر بيانات آخر نسخة خارجية",
        status: "caution",
        label: "تجاوز الهدف المعرّف",
        note: "عمر البيانات " + formatDurationSeconds(recovery.dataAgeSeconds) + " مقابل هدف RPO المعرّف " + recovery.rpoTargetHours + " ساعة.",
        help: "راجع موعد النسخ التالي وآخر نجاح خارجي ومسار نقل الدليل في قسم النسخ والاستعادة.",
        time: recovery.measured
      });
    }
    if (recovery && recovery.drill && (recovery.drill.rpoMet === false || recovery.drill.rtoMet === false)) {
      items.push({
        id: "recovery-drill",
        name: "تمرين الاستعادة الأخير",
        status: "caution",
        label: "هدف غير محقق",
        note: "فقد بيانات " + formatDurationSeconds(recovery.drill.rpoSeconds) + " وزمن عودة " + formatDurationSeconds(recovery.drill.rtoSeconds) + " مقابل الأهداف المعرّفة.",
        help: "راجع محضر التمرين المستقل في قسم النسخ والاستعادة؛ زمن استرجاع ملف وحده لا يساوي زمن عودة العمل.",
        time: recovery.drill.measured
      });
    }
    return items;
  }

  function jobPriorities(jobs) {
    var items = [];
    if (jobs && jobs.purge) {
      var purge = jobs.purge;
      var purgeInfo = purgeState(purge);
      if (purgeInfo.tone === "failed") {
        items.push({
          id: "jobs-purge",
          name: "عامل تنظيف الرفعات",
          status: "failed",
          label: purgeInfo.outcome === "failed" ? "فشلت آخر دورة" : "أُلغيت آخر دورة",
          note: "آخر محاولة انتهت دون اكتمال بعد " + (purge.attempts || 0) + " محاولة.",
          help: "راجع سجلات الخادم لعامل التنظيف؛ صفوف الرفعات المنتهية ستبقى حتى دورة تالية ناجحة.",
          time: purge.lastFinished || jobs.measured
        });
      } else if (purgeInfo.tone === "caution") {
        items.push({
          id: "jobs-purge",
          name: "عامل تنظيف الرفعات",
          status: "caution",
          label: purge.status === "retrying" ? "إعادة محاولة جارية" : "نتيجة جزئية",
          note: "بعض الصفوف لم تُنظّف في آخر دورة، وبقي الباقي لدورة لاحقة.",
          help: "راجع أعداد أخطاء آخر دورة في قسم المهام الخلفية وتابع الدورة التالية.",
          time: purge.lastFinished || jobs.measured
        });
      }
      var queue = jobs.officeQueue;
      if (queue && (queue.uncertain > 0 || queue.failed > 0 || queue.blocked > 0)) {
        items.push({
          id: "jobs-office-queue",
          name: "طابور استيراد المكاتب",
          status: (queue.uncertain || 0) > 0 ? "failed" : "caution",
          label: queue.uncertain > 0 ? "نتائج غير مؤكدة" : queue.failed > 0 ? "فشل في الطابور" : "ملفات محجوبة",
          note: ["uncertain", "failed", "blocked"].filter(function (key) { return queue[key] > 0; })
            .map(function (key) { return QUEUE_FIELD_LABELS[key] + " " + queue[key]; }).join(" · "),
          help: "راجع شاشة الاستيراد في المكتب المعني؛ المراقبة لا تعيد حفظًا ولا اعتمادًا.",
          time: jobs.measured
        });
      }
    }
    return items;
  }

  function releasePriorities(releases) {
    var items = [];
    var lastRelease = releases && releases.events && releases.events[0];
    if (lastRelease && lastRelease.outcome !== "healthy") {
      items.push({
        id: "release-switch", name: "آخر تبديل لصورة الخادم",
        status: lastRelease.outcome === "restored" ? "caution" : "failed",
        label: RELEASE_OUTCOME_TEXT[lastRelease.outcome],
        note: lastRelease.action === "rollback" ? "تعذّر إتمام الرجوع المطلوب." : "تعذّر تفعيل الصورة المطلوبة.",
        help: "راجع سجل النشر وتحقّق من الصورة العاملة وفحوص الجاهزية قبل أي محاولة جديدة.",
        time: lastRelease.at
      });
    }
    return items;
  }

  // Insights are fetched only while the database section is open, so they add
  // priorities only from evidence actually loaded, never from a missing read.
  function insightsPriorities(insights) {
    var items = [];
    if (!insights) return items;
    if (Array.isArray(insights.locks) && insights.locks.length) {
      items.push({
        id: "insights-locks",
        name: "انتظار أقفال PostgreSQL",
        status: "caution",
        label: insights.locks.length + " انتظار حالي",
        note: "توجد عمليات منتظرة لأقفال في لقطة التشخيص الحالية.",
        help: "راجع العملية الحاجبة في قسم التخزين وPostgreSQL ثم أعد التحديث.",
        time: null
      });
    }
    if (Array.isArray(insights.transactions) && insights.transactions.length) {
      var idleCount = insights.transactions.filter(function (item) { return item.idle; }).length;
      items.push({
        id: "insights-transactions",
        name: "معاملات أقدم من 30 ثانية",
        status: "caution",
        label: insights.transactions.length + " معاملة قديمة",
        note: "معاملات أقدم من 30 ثانية في اللقطة الحالية" + (idleCount ? "، منها " + idleCount + " خاملة" : "") + ".",
        help: "راجع المعاملات القديمة في قسم التخزين وPostgreSQL؛ الخاملة تحتاج سببًا لبقاء اتصالها مفتوحًا.",
        time: null
      });
    }
    return items;
  }

  function coveragePriorities(views, states) {
    var items = [];
    SUPPLEMENTAL_SOURCES.forEach(function (source) {
      var sourceState = states ? states[source.key] : views[source.key] ? "ok" : "unavailable";
      if (sourceState === "ok") return;
      var pending = sourceState === "pending";
      items.push({
        id: "source-" + source.key,
        name: source.name,
        status: "unknown",
        label: pending ? "بانتظار القراءة" : "غير متوفر",
        note: pending
          ? "لم تصل قراءة " + source.name + " بعد؛ التغطية جزئية ولا تُستنتج السلامة من غيابها."
          : "تعذّرت قراءة " + source.name + " في هذه اللقطة؛ غيابها لا يعني غياب المشاكل.",
        help: "أعد التحديث للتحقق من اكتمال القراءة. تبقى قراءة الخادم الأساسية ظاهرة كما هي دون إخفاء هذا النقص.",
        time: null
      });
    });
    return items;
  }

  function rankPriorities(items) {
    var seenPriorityIds = {};
    items = items.filter(function (item) {
      if (Object.hasOwn(seenPriorityIds, item.id)) return false;
      seenPriorityIds[item.id] = true;
      return true;
    });
    return items.map(function (item, index) {
      item.rank = PRIORITY_RANK[item.status] === undefined ? 3 : PRIORITY_RANK[item.status];
      item.icon = STATUS_ICON[item.status] || "?";
      item.order = index;
      return item;
    }).sort(function (a, b) {
      return a.rank - b.rank || a.order - b.order;
    });
  }

  function factRow(key, label, value, status, note) {
    return { key: key, label: label, value: value, status: status || "plain", note: note || "" };
  }

  function stateWord(state) {
    return state === "pending" ? "بانتظار القراءة" : "غير متوفر";
  }

  function readingByKey(view, key) {
    if (!view || !view.readings) return null;
    for (var i = 0; i < view.readings.length; i += 1) {
      if (view.readings[i].key === key) return view.readings[i];
    }
    return null;
  }

  function buildServerRows(view, details, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    var storage = readingByKey(view, "storage");
    if (storage) rows.push(factRow("storage", storage.heading, storage.value, storage.status, storage.note));
    var any = false;
    if (details) {
      var probe = details.external;
      if (probe) {
        var coverage = "من أصل " + probe.completed + " فحصًا منجزًا خلال آخر 30 يومًا. تُستبعد فترات غياب القياس.";
        var probeRelative = relativeTextOf(probe.time, relativeOf);
        rows.push(factRow("external-health", "آخر فحص خارجي", probe.label, probe.status, stamp(probe.time) + (probeRelative ? " · " + probeRelative : "")));
        rows.push(factRow("external-uptime", "توافر الخدمة من الخارج", (100*probe.health/probe.completed).toFixed(2)+"٪", "plain", coverage));
        rows.push(factRow("external-ready", "نجاح فحص الجاهزية من الخارج", (100*probe.ready/probe.completed).toFixed(2)+"٪", "plain", coverage));
      } else {
        rows.push(factRow("external-health", "الفحص الخارجي", "غير متوفر", "unknown", "لم يصل ملخص من المراقب المستقل."));
      }
      if (details.cpuPercent !== null) {
        any = true;
        rows.push(factRow("cpu", "استهلاك المعالج (CPU)", formatPercent(details.cpuPercent), "plain", "من القراءة التفصيلية؛ نطاقه الحاوية أو العملية بحسب مصدر القياس."));
      }
      if (details.memoryUsedBytes !== null || details.memoryLimitBytes !== null) {
        any = true;
        var memoryValue = formatBytes(details.memoryUsedBytes) + " / " + formatBytes(details.memoryLimitBytes);
        var memoryNote = "المستخدم من الحد المُبلّغ.";
        if (details.memoryUsedBytes !== null && details.memoryLimitBytes) {
          memoryNote += " النسبة " + formatPercent(Math.round(details.memoryUsedBytes / details.memoryLimitBytes * 1000) / 10) + ".";
        }
        rows.push(factRow("memory", "ذاكرة الخادم (RAM)", memoryValue, "plain", memoryNote));
      }
      if (details.diskFreeBytes !== null || details.diskTotalBytes !== null) {
        any = true;
        var diskNote = "نظام الملفات الحاوي لمسار التخزين المُعدّ، لا قرص المضيف بالضرورة.";
        if (details.diskFreeBytes !== null && details.diskTotalBytes !== null && details.diskTotalBytes >= details.diskFreeBytes) {
          diskNote += " المستخدم " + formatBytes(details.diskTotalBytes - details.diskFreeBytes) + ".";
        }
        rows.push(factRow("disk", "قرص البيانات", formatBytes(details.diskFreeBytes) + " متاح من " + formatBytes(details.diskTotalBytes), "plain", diskNote));
      }
      if (!any) {
        rows.push(factRow("server-extra", "بيانات الخادم التفصيلية", "غير متوفرة", "unknown", "لا قياس تفصيلي في القراءة المستلمة. قراءة التخزين أعلاه من اللقطة المحمية."));
      }
    } else {
      rows.push(factRow("server-extra", "بيانات الخادم التفصيلية", stateWord(state), "unknown", "تأتي من القراءة التفصيلية المحمية عند توفرها. قراءة التخزين أعلاه من اللقطة المحمية."));
    }
    if (view && view.started) {
      var startedRelative = relativeTextOf(view.started, relativeOf);
      rows.push(factRow("started", "بدء العملية", stamp(view.started), "plain", startedRelative ? startedRelative + "." : ""));
    }
    return rows;
  }

  function buildDatabaseRows(view, details, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    var database = readingByKey(view, "database");
    var response = readingByKey(view, "response");
    if (database) rows.push(factRow("database", database.heading, database.value, database.status, database.note));
    if (response) rows.push(factRow("response", response.heading, response.value, response.status, response.note));
    var any = false;
    if (details) {
      if (details.dbSizeBytes !== null) { any = true; rows.push(factRow("db-size", "حجم قاعدة البيانات", formatBytes(details.dbSizeBytes), "plain", "حسب القراءة التفصيلية لقاعدة البيانات.")); }
      if (details.dbConnections !== null || details.dbMaxConnections !== null) {
        any = true;
        rows.push(factRow("db-connections", "اتصالات قاعدة البيانات", (details.dbConnections === null ? "غير متوفر" : String(details.dbConnections)) + " / " + (details.dbMaxConnections === null ? "غير متوفر" : String(details.dbMaxConnections)), "plain", "الحالية من الحد الأقصى المُبلّغ، وتشمل اتصال الفحص نفسه."));
      }
      if (details.dbActive !== null) { any = true; rows.push(factRow("db-active", "اتصالات نشطة", String(details.dbActive), "plain", "")); }
      if (details.dbWaiting !== null) { any = true; rows.push(factRow("db-waiting", "اتصالات منتظرة", String(details.dbWaiting), details.dbWaiting > 0 ? "caution" : "plain", "")); }
      if (details.dbBlocked) {
        any = true;
        rows.push(factRow("db-blocked", "حظر قاعدة البيانات", details.dbBlocked.blocked ? (details.dbBlocked.count !== null ? "محظور " + details.dbBlocked.count : "يوجد حظر") : "لا حظر مُبلّغ", details.dbBlocked.blocked ? "caution" : "ok", ""));
      }
      if (details.dbDeadlocks !== null) { any = true; rows.push(factRow("db-deadlocks", "تعارضات قاعدة البيانات", String(details.dbDeadlocks), details.dbDeadlocks > 0 ? "caution" : "plain", "عدّاد تراكمي منذ آخر إعادة ضبط لإحصاءات قاعدة البيانات.")); }
      if (details.dbCacheHitPercent !== null) { any = true; rows.push(factRow("db-cache", "نسبة إصابة الكاش", formatPercent(details.dbCacheHitPercent), "plain", "تراكمية منذ آخر إعادة ضبط لإحصاءات قاعدة البيانات.")); }
      if (details.dbLongestQueryMs !== null) { any = true; rows.push(factRow("db-longest", "أطول استعلام", formatMs(details.dbLongestQueryMs), "plain", "")); }
      if (details.dbLastAutovacuumUtc) { any = true; var autovacuumRelative = relativeTextOf(details.dbLastAutovacuumUtc, relativeOf); rows.push(factRow("db-autovacuum", "آخر صيانة للجداول", stamp(details.dbLastAutovacuumUtc), "plain", (autovacuumRelative ? autovacuumRelative + ". " : "") + "Autovacuum كما يبلّغه PostgreSQL.")); }
      if (!any) rows.push(factRow("db-extra", "بيانات قاعدة البيانات التفصيلية", "غير متوفرة", "unknown", "لا قياس تفصيلي في القراءة المستلمة."));
    } else {
      rows.push(factRow("db-extra", "بيانات قاعدة البيانات التفصيلية", stateWord(state), "unknown", "تأتي من القراءة التفصيلية المحمية عند توفرها."));
    }
    return rows;
  }

  var MODULE_LABELS = {
    absences: "الغياب", "absences-save": "حفظ الغياب", grades: "النقط", "grades-save": "حفظ النقط",
    students: "التلاميذ", "students-save": "حفظ بيانات التلاميذ", timetable: "استعمال الزمن",
    "timetable-save": "حفظ استعمال الزمن", imports: "الاستيراد", "office-sync": "مزامنة المكاتب",
    correspondence: "المراسلات", councils: "المجالس", orientation: "التوجيه", staff: "الموظفون",
    reports: "التقارير", settings: "الإعدادات", admin: "الإدارة", auth: "المصادقة", drafts: "المسودات", other: "أخرى"
  };

  function buildInsightsRows(insights, state) {
    var rows = [];
    if (!insights) {
      rows.push(factRow("insights-extra", "تشخيص PostgreSQL وأداء الطلبات", stateWord(state), "unknown",
        state === "pending"
          ? "تُطلب قراءة التشخيص عند فتح قسم التخزين وPostgreSQL فقط، لأنها أثقل من بقية القراءات."
          : "تعذّرت قراءة التشخيص في هذه اللقطة. غيابها لا يعني صفر استعلامات أو صفر انتظار."));
      return rows;
    }
    rows.push(factRow("insights-limits", "حدود هذه القراءة", "تراكمي وحالي ونافذة متحركة", "plain",
      "الاستعلامات والجداول تراكمية منذ آخر إعادة ضبط لإحصاءات PostgreSQL. الأقفال والمعاملات لقطة حالية عند القراءة. قياسا الطلبات وقاعدة البيانات تراكم داخل النافذة المبلّغة للطلبات المكتملة. لا يُعرض نص SQL ولا قيم صفوف ولا معرّفات مستخدمين، وغير متوفر ليس صفرًا."));
    if (insights.queries === null) {
      rows.push(factRow("insights-queries", "الاستعلامات الأعلى زمنًا", "غير متوفر", "unknown",
        "تعذّرت قراءة الإحصاءات. تحقّق من تفعيل pg_stat_statements وصلاحية القراءة."));
    } else if (!insights.queries.length) {
      rows.push(factRow("insights-queries", "الاستعلامات الأعلى زمنًا", "لا بيانات", "plain",
        "قراءة ناجحة بلا استعلامات مبلغة. الأرقام تراكمية منذ آخر إعادة ضبط للإحصاءات عند ظهورها."));
    } else {
      insights.queries.forEach(function (query, index) {
        var note = "مكالمات " + query.calls + " · متوسط " + formatMs(query.meanMs) + " · أقصى " + formatMs(query.maxMs)
          + " · تراكمي منذ آخر إعادة ضبط لإحصاءات الاستعلامات لقاعدة البيانات الحالية. يُعرَف بالمعرّف فقط، دون نص الاستعلام.";
        if (index === 0) note = "الأعلى زمنًا تراكميًا في هذه القراءة. " + note;
        rows.push(factRow("insights-query-" + query.queryId, "استعلام " + query.queryId, formatMs(query.totalMs), "plain", note));
      });
    }
    if (insights.tables === null) {
      rows.push(factRow("insights-tables", "الجداول الأكثر مسحًا متسلسلًا", "غير متوفر", "unknown",
        "إحصاءات الجداول غير متوفرة في هذه القراءة. لا يُستنتج منها صفر مسحات."));
    } else if (!insights.tables.length) {
      rows.push(factRow("insights-tables", "الجداول الأكثر مسحًا متسلسلًا", "لا بيانات", "plain",
        "قراءة ناجحة بلا جداول مبلغة. الأرقام تراكمية منذ آخر إعادة ضبط للإحصاءات عند ظهورها."));
    } else {
      insights.tables.forEach(function (table) {
        var note = "مسحات فهرسية " + table.indexScans + " · صفوف قرأتها المسحات المتسلسلة " + table.seqRows
          + " · تراكمي منذ آخر إعادة ضبط لإحصاءات الجداول.";
        if (table.indexScans === 0 && table.seqScans > 0) note += " كل الوصول المبلّغ لهذا الجدول متسلسل.";
        note += " المسح المتسلسل وحده لا يثبت الحاجة إلى فهرس؛ راجِع خطة التنفيذ وتكلفتها قبل أي قرار.";
        rows.push(factRow("insights-table-" + table.table, "جدول " + table.table, "مسح متسلسل " + table.seqScans, "plain", note));
      });
    }
    if (insights.locks === null) {
      rows.push(factRow("insights-locks", "الأقفال الحالية", "غير متوفر", "unknown",
        "لقطة الأقفال الحالية غير متوفرة في هذه القراءة. لا يُستنتج منها غياب الانتظار."));
    } else if (!insights.locks.length) {
      rows.push(factRow("insights-locks", "الأقفال الحالية", "لا انتظار حالي", "ok",
        "لم يُرصد انتظار قفل عند أخذ العينة."));
    } else {
      insights.locks.forEach(function (lock, index) {
        rows.push(factRow("insights-lock-" + index, "عملية " + lock.waitingPid + " تنتظر عملية " + lock.blockingPid,
          lock.waitMs === null ? "مدة الانتظار غير متوفرة" : formatMs(lock.waitMs), "caution",
          "انتظار قفل حالي. تُعرَف العمليتان بالمعرّفين فقط، دون نص استعلام أو هوية جلسة. راجِع العملية الحاجبة وسبب الانتظار ثم أعد التحديث."));
      });
    }
    if (insights.transactions === null) {
      rows.push(factRow("insights-transactions", "المعاملات القديمة", "غير متوفر", "unknown",
        "لقطة المعاملات الحالية غير متوفرة في هذه القراءة. لا يُستنتج منها غياب معاملات قديمة."));
    } else if (!insights.transactions.length) {
      rows.push(factRow("insights-transactions", "المعاملات القديمة", "لا معاملات قديمة مبلغة", "ok",
        "المعروض فقط معاملات أقدم من 30 ثانية كما حدّده الخادم. غيابها هنا لا يصف المعاملات الأحدث."));
    } else {
      insights.transactions.forEach(function (transaction, index) {
        rows.push(factRow("insights-transaction-" + index, "عملية " + transaction.pid,
          formatMs(transaction.ageMs) + (transaction.idle ? " · خاملة" : " · نشطة"), "caution",
          (transaction.idle
            ? "معاملة خاملة أقدم من 30 ثانية. راجِع سبب بقاء اتصالها مفتوحًا دون نشاط."
            : "معاملة غير خاملة أقدم من 30 ثانية. راجِع العمل الطويل الجاري.")
          + " العمر لقطة حالية عند القراءة."));
      });
    }
    if (insights.apm === null) {
      rows.push(factRow("insights-apm", "زمن الطلبات وقاعدة البيانات", "غير متوفر", "unknown",
        "لم تصل قياسات الطلبات وأوامر قاعدة البيانات في هذه القراءة."));
    } else {
      var apm = insights.apm;
      rows.push(factRow("insights-apm-window", "نافذة قياس الطلبات وقاعدة البيانات",
        apm.windowMinutes === null ? "غير متوفر" : apm.windowMinutes + " دقيقة",
        apm.windowMinutes === null ? "unknown" : "plain",
        "تُجمع أزمنة الطلبات المكتملة وأوامر EF Core لكل وحدة. لا يُقاس زمن الشبكة بشكل منفصل."));
      if (apm.modules === null) {
        rows.push(factRow("insights-apm-modules", "وحدات التطبيق", "غير متوفر", "unknown",
          "لم تصل قياسات الوحدات داخل النافذة. غيابها ليس صفر طلبات."));
      } else if (!apm.modules.length) {
        rows.push(factRow("insights-apm-modules", "وحدات التطبيق", "لا وحدات مبلغة", "plain",
          "قراءة ناجحة بلا وحدات مبلغة في النافذة."));
      } else {
        apm.modules.forEach(function (moduleItem) {
          var parts = [
            "طلبات " + (moduleItem.requests === null ? "غير متوفر" : moduleItem.requests),
            "أوامر قاعدة بيانات " + (moduleItem.commands === null ? "غير متوفر" : moduleItem.commands),
            "زمن قاعدة البيانات التراكمي " + formatMs(moduleItem.dbMs),
            "زمن الطلبات التراكمي " + formatMs(moduleItem.requestMs)
          ];
          if (moduleItem.requests > 0 && moduleItem.commands !== null) {
            parts.push("متوسط الأوامر لكل طلب " + formatDecimal(moduleItem.commands / moduleItem.requests));
          }
          var dbDominant = moduleItem.dbMs !== null && moduleItem.requestMs !== null
            && moduleItem.dbMs > 0 && moduleItem.dbMs <= moduleItem.requestMs && moduleItem.dbMs * 2 >= moduleItem.requestMs;
          if (dbDominant) parts.push("بلغ مجموع أزمنة الأوامر نصف زمن الطلبات على الأقل. راجع عدد الأوامر واحتمال تداخلها");
          var label = Object.hasOwn(MODULE_LABELS, moduleItem.name) ? MODULE_LABELS[moduleItem.name] : moduleItem.name;
          rows.push(factRow("insights-apm-" + moduleItem.name, "وحدة " + label,
            moduleItem.dbMs === null ? "قاعدة البيانات غير متوفر" : "قاعدة البيانات " + formatMs(moduleItem.dbMs),
            dbDominant ? "caution" : "plain", parts.join(" · ") + "."));
        });
      }
    }
    if (insights.plans === null) {
      rows.push(factRow("insights-plans", "خطط تنفيذ الاستعلامات المحددة مسبقًا", "غير متوفر", "unknown",
        "ملخصات الخطط غير متوفرة في هذه القراءة. تُحسب على الخادم لاستعلامات محددة مسبقًا فقط، دون تشغيل أي SQL من هذه الصفحة."));
    } else if (!insights.plans.length) {
      rows.push(factRow("insights-plans", "خطط تنفيذ الاستعلامات المحددة مسبقًا", "لا خطط مبلغة", "plain",
        "قراءة ناجحة بلا خطط مبلغة."));
    } else {
      insights.plans.forEach(function (plan, index) {
        var note = "مسحات متسلسلة " + plan.seqScans + " · مسحات فهرسية " + plan.indexScans
          + " · التكلفة تقدير من PostgreSQL لخطة نموذجية وليست زمناً بالملّي ثانية.";
        if (plan.seqScans > 0) note += " الخطة تتضمن مسحًا متسلسلًا؛ لا يكفي وحده لإثبات الحاجة إلى فهرس، وقارِن التكلفة بحجم العمل المتوقع.";
        rows.push(factRow("insights-plan-" + index, "خطة " + plan.name, "تكلفة " + formatDecimal(plan.totalCost), "plain", note));
      });
    }
    return rows;
  }

  function buildPerformanceRows(view, performance, state) {
    var rows = [];
    var errors = readingByKey(view, "errors");
    if (errors) rows.push(factRow("errors-since-start", errors.heading, errors.value, errors.status, errors.note));
    if (performance) {
      var any = false;
      if (performance.officeConnections !== null) rows.push(factRow("offices", "اتصالات التحديث الفوري", String(performance.officeConnections), "plain", "اتصالات المكاتب المفتوحة الآن. قد يفتح المكتب أكثر من اتصال."));
      if (performance.conflictCount !== null) rows.push(factRow("conflicts", "تعارضات الطلبات", String(performance.conflictCount), performance.conflictCount ? "caution" : "plain", "استجابات HTTP 409 خلال الفترة."));
      if (performance.cancelledCount !== null) rows.push(factRow("cancelled", "طلبات أُلغيَت من جهة العميل", String(performance.cancelledCount), "plain", "تُسجّل منفصلة عن انتهاء المهلة."));
      if (performance.windowMinutes !== null) { any = true; rows.push(factRow("perf-window", "نافذة القياس", performance.windowMinutes + " دقيقة", "plain", "")); }
      if (performance.requestCount !== null) { any = true; rows.push(factRow("perf-requests", "الطلبات في النافذة", String(performance.requestCount), "plain", "")); }
      if (performance.errorCount !== null) { any = true; rows.push(factRow("perf-errors", "الأخطاء في النافذة", String(performance.errorCount), performance.errorCount > 0 ? "caution" : "plain", "أخطاء النافذة، منفصلة عن عدّاد العملية أعلاه.")); }
      if (performance.errorRatePercent !== null) { any = true; rows.push(factRow("perf-rate", "نسبة الأخطاء في النافذة", formatPercent(performance.errorRatePercent), performance.errorRatePercent > 0 ? "caution" : "plain", "الأخطاء مقسومة على الطلبات في النافذة نفسها.")); }
      else if (performance.requestCount === 0) { any = true; rows.push(factRow("perf-rate", "نسبة الأخطاء في النافذة", "لا نسبة", "plain", "عند انعدام الطلبات لا تُحسب نسبة.")); }
      if (performance.inFlight !== null) { any = true; rows.push(factRow("perf-inflight", "الطلبات الجارية الآن", String(performance.inFlight), "plain", "")); }
      if (performance.timeoutCount !== null) { any = true; rows.push(factRow("perf-timeouts", "مهلات في النافذة", String(performance.timeoutCount), performance.timeoutCount > 0 ? "caution" : "plain", "")); }
      if (performance.meanMs !== null) { any = true; rows.push(factRow("perf-mean", "متوسط زمن الاستجابة", formatMs(performance.meanMs), "plain", "")); }
      if (performance.p50Ms !== null) { any = true; rows.push(factRow("perf-p50", "P50 (تقديري)", formatApproxMs(performance.p50Ms), "plain", "مئين تقديري من مخطط أزمنة الطلبات.")); }
      if (performance.p95Ms !== null) { any = true; rows.push(factRow("perf-p95", "P95 (تقديري)", formatApproxMs(performance.p95Ms), "plain", "مئين تقديري من مخطط أزمنة الطلبات.")); }
      if (performance.p99Ms !== null) { any = true; rows.push(factRow("perf-p99", "P99 (تقديري)", formatApproxMs(performance.p99Ms), "plain", "مئين تقديري من مخطط أزمنة الطلبات.")); }
      performance.modules.forEach(function (moduleItem) {
        any = true;
        var parts = [];
        if (moduleItem.errorCount !== null) parts.push("أخطاء " + moduleItem.errorCount);
        if (moduleItem.p95Ms !== null) parts.push("P95 " + formatApproxMs(moduleItem.p95Ms));
        var translated = Object.hasOwn(MODULE_LABELS, moduleItem.name) ? MODULE_LABELS[moduleItem.name] : moduleItem.name;
        var moduleTitle = translated !== moduleItem.name ? "وحدة " + translated + " (" + moduleItem.name + ")" : "وحدة " + moduleItem.name;
        rows.push(factRow("module-" + moduleItem.name, moduleTitle, moduleItem.requestCount !== null ? moduleItem.requestCount + " طلب" : "غير متوفر", moduleItem.errorCount ? "caution" : "plain", parts.join(" · ")));
      });
      if (!any) rows.push(factRow("perf-extra", "قياسات الأداء التفصيلية", "غير متوفرة", "unknown", "لا قياس أداء في القراءة المستلمة."));
    } else {
      rows.push(factRow("perf-extra", "قياسات الأداء التفصيلية", stateWord(state), "unknown", "تأتي من قراءة الأداء المحمية عند توفرها."));
    }
    return rows;
  }

  function buildBackupExtraRows(details, state, recovery, stamp, recoverySourceState, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    if (recovery) {
      rows.push(factRow("backup-next", "النسخ اليومي التالي", stamp(recovery.nextWindowStart),
        "plain", "تنتهي النافذة عند " + stamp(recovery.nextWindowEnd) + ". يحدّد قالب المؤقت الساعة 02:15 UTC مع تأخير عشوائي حتى 20 دقيقة. يتبع الموعد الفعلي إعداد الخادم."));
      if (recovery.retentionDays !== null) {
        rows.push(factRow("backup-policy", "الاحتفاظ والحماية", recovery.retentionDays + " يوم · " + (recovery.encryption || "غير متوفر") + " · " + (recovery.checksum || "غير متوفر"),
          "plain", "من دليل السياسة المطابق لآخر نجاح خارجي" + (recovery.policyMeasuredAtUtc ? " (" + stamp(recovery.policyMeasuredAtUtc) + ")" : "") + "."));
      } else if (recovery.lastExternalSuccessUtc) {
        rows.push(factRow("backup-policy", "الاحتفاظ والحماية", "غير متوفر", "unknown", "لا يوجد دليل سياسة مطابق لآخر نجاح خارجي. إعداد الاحتفاظ الفعلي يبقى في سكربت النسخ على الخادم."));
      }
      if (recovery.dataAgeSeconds !== null) {
        var basisText = recovery.dataAgeBasis === "snapshot" ? "من وقت لقطة النسخة." : "تقدير محافظ من بدء النسخ عند غياب وقت اللقطة.";
        var ageNote = basisText + " يُفصل عن فقد البيانات المقاس في تمرين الاستعادة.";
        if (recovery.rpoTargetHours !== null) ageNote += " هدف RPO المعرّف " + recovery.rpoTargetHours + " ساعة" + (recovery.rpoExceeded === null ? "." : recovery.rpoExceeded ? " — تجاوزته القراءة الحالية." : " — لم تتجاوزه القراءة الحالية.");
        else ageNote += " لا هدف RPO معرّف في الإعدادات، فلا إعلان مخالفة.";
        rows.push(factRow("backup-data-age", "عمر بيانات آخر نسخة خارجية", formatDurationSeconds(recovery.dataAgeSeconds),
          recovery.rpoExceeded === true ? "caution" : "plain", ageNote));
      } else {
        rows.push(factRow("backup-data-age", "عمر بيانات آخر نسخة خارجية", "غير متوفر", "unknown", "يلزم توقيت اللقطة أو بدء النسخ المرتبط بالنجاح الخارجي."));
      }
      if (recovery.drill) {
        var drill = recovery.drill;
        rows.push(factRow("drill-times", "تمرين عودة العمل", stamp(drill.measured), "plain",
          "اللقطة " + stamp(drill.snapshot) + " · التحقق " + stamp(drill.verified) + " · العطل المفترض " + stamp(drill.outage) + " · عودة المكتبين " + stamp(drill.officesReady)));
        var rpoNote = "من لقطة النسخة المتاحة وقت العطل المفترض حتى العطل.";
        if (drill.rpoTargetHours !== null) rpoNote += " الهدف " + drill.rpoTargetHours + " ساعة" + (drill.rpoMet === null ? "." : drill.rpoMet ? " — محقق." : " — غير محقق.");
        else rpoNote += " لم يُحدّد هدف لفقد البيانات.";
        var rtoNote = "من العطل المفترض حتى نجاح العمل في المكتبين.";
        if (drill.rtoTargetMinutes !== null) rtoNote += " الهدف " + drill.rtoTargetMinutes + " دقيقة" + (drill.rtoMet === null ? "." : drill.rtoMet ? " — محقق." : " — غير محقق.");
        else rtoNote += " لم يُحدّد هدف للتعافي.";
        rows.push(factRow("drill-rpo", "فقد البيانات المحتمل في التمرين (RPO)", formatDurationSeconds(drill.rpoSeconds), drill.rpoMet === false ? "caution" : "plain", rpoNote));
        rows.push(factRow("drill-rto", "زمن عودة العمل في التمرين (RTO)", formatDurationSeconds(drill.rtoSeconds), drill.rtoMet === false ? "caution" : "plain", rtoNote));
      } else {
        rows.push(factRow("drill", "تمرين الاستعادة المستقل", "غير متوفر", "unknown", "لا يوجد محضر تمرين مطابق لنجاح استعادة موثّق بترتيب زمني سليم. نجاح التحقق من الأرشيف وحده لا يثبت عودة العمل من مكتبين."));
      }
    } else if (recoverySourceState) {
      rows.push(factRow("recovery-extra", "سياسة النسخ وتمرين الاستعادة", stateWord(recoverySourceState), "unknown", "تعذّر تأكيد موعد النسخ ومقاييس التمرين من القراءة الحالية."));
    }
    // Use one consistent set of timestamps and policy for the verified copy.
    if (recovery) {
      details = Object.assign({}, recovery, {
        restoreDurationSeconds: details && details.lastExternalSuccessUtc && recovery.lastExternalSuccessUtc &&
          details.lastExternalSuccessUtc.utc === recovery.lastExternalSuccessUtc.utc ? details.restoreDurationSeconds : null
      });
    }
    if (details) {
      if (details.snapshotAtUtc) { var snapshotRelative = relativeTextOf(details.snapshotAtUtc, relativeOf); rows.push(factRow("backup-snapshot", "وقت اللقطة", stamp(details.snapshotAtUtc), "plain", snapshotRelative ? snapshotRelative + "." : "")); }
      else if (details.backupStartedAtUtc) { var estimateRelative = relativeTextOf(details.backupStartedAtUtc, relativeOf); rows.push(factRow("backup-estimate", "بدء آخر نسخ خارجي مؤكّد", stamp(details.backupStartedAtUtc), "plain", (estimateRelative ? estimateRelative + " · " : "") + "تقدير محافظ لعمر البيانات عند غياب وقت اللقطة.")); }
      if (details.backupSizeBytes !== null) rows.push(factRow("backup-size", "حجم النسخة", formatBytes(details.backupSizeBytes), "plain", "كما يبلّغه مصدر النسخ."));
      if (details.backupDurationSeconds !== null) rows.push(factRow("backup-duration", "مدة النسخ", formatDurationSeconds(details.backupDurationSeconds), "plain", ""));
      if (details.restoreDurationSeconds !== null) rows.push(factRow("restore-duration", "مدة استرجاع النسخة", formatDurationSeconds(details.restoreDurationSeconds), "plain", "تُقاس عودة العمل في المكتبين في محضر التمرين المستقل."));
      if (details.lastExternalSuccessUtc) { var externalRelative = relativeTextOf(details.lastExternalSuccessUtc, relativeOf); rows.push(factRow("external-success", "آخر نجاح خارجي", stamp(details.lastExternalSuccessUtc), "plain", (externalRelative ? externalRelative + ". " : "") + "مستقل عن زمن لقطة النسخ المحلي.")); }
      if (details.jobStatus) rows.push(factRow("job-status", "آخر محاولة للنسخ", ({ running: "قيد التشغيل", ok: "نجحت", failed: "فشلت" })[details.jobStatus] || "غير معروف", details.jobStatus === "failed" ? "failed" : "plain", details.jobStartedAtUtc ? "بدأت في " + stamp(details.jobStartedAtUtc) + "." : ""));
    }
    if (!rows.length) {
      rows.push(factRow("backup-extra", "تفاصيل نسخ إضافية", stateWord(state), "unknown", "تأتي من القراءة التفصيلية المحمية عند توفرها. أدلة اللقطة أعلاه مستقلة بحسب وقت كل منها."));
    }
    return rows;
  }

  var PURGE_STATUS_TEXT = {
    unknown: "لا قياس بعد", waiting: "بانتظار الدورة التالية", running: "قيد التشغيل",
    retrying: "إعادة محاولة", succeeded: "نجحت آخر دورة", partial: "نتيجة جزئية",
    failed: "فشلت آخر دورة", cancelled: "أُلغيت آخر دورة"
  };
  var QUEUE_FIELD_LABELS = {
    pending: "في الانتظار", previewing: "قيد المعاينة", awaitingReview: "بانتظار المراجعة",
    blocked: "محجوب", uncertain: "غير مؤكد", failed: "فاشل", committed: "مُنجز",
    cancelled: "أُلغي", skipped: "متخطى"
  };

  function buildJobRows(jobs, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    if (!jobs) {
      rows.push(factRow("jobs-extra", "قراءة المهام الخلفية", stateWord(state), "unknown", "تأتي من قراءة المهام المحمية عند توفرها. غياب القراءة لا يعني خمول العامل ولا فراغ الطابور."));
      return rows;
    }
    var purge = jobs.purge;
    var purgeInfo = purgeState(purge);
    var outcome = purgeInfo.outcome;
    var purgeStatus = purgeInfo.tone;
    var purgeParts = ["المحاولات " + (purge.attempts || 0)];
    if (purge.status === "waiting" && PURGE_STATUS_TEXT[outcome]) purgeParts.unshift(PURGE_STATUS_TEXT[outcome]);
    if (purge.lastStarted) purgeParts.push("بدأت آخر دورة " + stamp(purge.lastStarted));
    if (purge.lastFinished) purgeParts.push("انتهت " + stamp(purge.lastFinished));
    if (purge.lastDurationSeconds !== null) purgeParts.push("المدة " + formatDurationSeconds(purge.lastDurationSeconds));
    if (purge.nextExpected) purgeParts.push("الدورة التالية المتوقعة " + stamp(purge.nextExpected));
    if (purge.status === "unknown") purgeParts.push("لم تُسجّل دورة منذ بدء العملية؛ هذا غياب قياس وليس خمولًا مثبتًا");
    rows.push(factRow("jobs-purge", "عامل تنظيف رفعات الخادم", PURGE_STATUS_TEXT[purge.status] || purge.status, purgeStatus, purgeParts.join(" · ") + "."));
    if (purge.scannedCount !== null) {
      var failureCount = (purge.fileDeleteFailureCount || 0) + (purge.rowDeleteFailureCount || 0) + (purge.invalidExpiryCount || 0) + (purge.invalidPathCount || 0);
      rows.push(factRow("jobs-purge-counts", "آخر دورة تنظيف", "حُذف " + (purge.purgedCount || 0) + " من " + purge.scannedCount,
        failureCount > 0 ? "caution" : "plain",
        "ملفات محذوفة " + (purge.deletedFileCount || 0) + " · مفقودة سلفًا " + (purge.missingFileCount || 0) + " · أُزيلت سلفًا " + (purge.alreadyPurgedCount || 0)
          + " · مستردة " + formatBytes(purge.bytesReclaimed || 0) + " · دفعات " + (purge.batchCount || 0)
          + " · أخطاء " + failureCount + ". الفشل الجزئي يبقى ظاهرًا ولا يلغي ما نُظّف."));
    }
    var queue = jobs.officeQueue;
    if (!queue) {
      rows.push(factRow("jobs-office-queue", "طابور استيراد المكاتب", "غير متوفر", "unknown", "لم يصل تقرير عن طابور خلال خمس دقائق. قد يكون مغلقًا أو قديم الإصدار أو انقطع الاتصال بالمكتب."));
    } else {
      rows.push(factRow("jobs-office-reporting", "مكاتب تبلّغ عن الطابور", String(queue.reportingOffices), "plain", "آخر قراءة لكل مكتب خلال خمس دقائق، دون تراكم عند تكرار التقرير."));
      QUEUE_FIELDS.forEach(function (field) {
        if (queue[field] === null) return;
        var status = queue[field] === 0 ? "plain" : field === "uncertain" ? "failed" : field === "failed" || field === "blocked" ? "caution" : "plain";
        rows.push(factRow("jobs-queue-" + field, "الطابور: " + QUEUE_FIELD_LABELS[field], String(queue[field]), status, "مجموع آخر قراءة من المكاتب المبلّغة."));
      });
    }
    var jobsRelative = relativeTextOf(jobs.measured, relativeOf);
    rows.push(factRow("jobs-measured", "وقت قياس المهام", stamp(jobs.measured), "plain", (jobsRelative ? jobsRelative + ". " : "") + "عامل الخادم وطابور المكتب مصدران مستقلان؛ لا يُستنتج أحدهما من الآخر."));
    return rows;
  }

  function officeScreenLabel(screen) {
    return Object.hasOwn(OFFICE_SCREEN_LABELS, screen) ? OFFICE_SCREEN_LABELS[screen] : screen;
  }

  function buildOfficeRows(offices, performance, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    if (!offices) {
      rows.push(factRow("offices-extra", "قياسات المكاتب التفصيلية", stateWord(state), "unknown", "تأتي من قراءة المكاتب المحمية عند توفرها. عدد اتصالات قراءة الأداء لا يثبت عدد المكاتب."));
      return rows;
    }
    rows.push(factRow("offices-active", "مكاتب أبلغت مؤخرا", offices.activeOffices === null ? "غير متوفر" : String(offices.activeOffices), offices.activeOffices === null ? "unknown" : "plain", offices.activeOffices === null ? "لم يصل تقرير من أي مكتب خلال آخر خمس دقائق." : "تُحتسب نسخ التطبيق حسب ملف مستخدم Windows، وقد توجد عدة نسخ على الجهاز نفسه."));
    rows.push(factRow("offices-sessions", "الجلسات النشطة", offices.activeSessions === null ? "غير متوفر" : String(offices.activeSessions), offices.activeSessions === null ? "unknown" : "plain", offices.activeSessions === null ? "لا جلسات مبلغة في قراءة المكاتب الحديثة." : "جلسات عمل مميزة في الفترة نفسها، وقد تتعدد للمكتب الواحد."));
    rows.push(factRow("offices-peak", "ذروة المكاتب", offices.peakOffices ? String(offices.peakOffices) : "غير متوفر", offices.peakOffices ? "plain" : "unknown", "أعلى عدد مكاتب أبلغت خلال فترة من خمس دقائق في آخر ساعة."));
    if (performance && performance.officeConnections !== null) {
      rows.push(factRow("offices-connections-now", "اتصالات التحديث المفتوحة الآن", String(performance.officeConnections), "plain", "من قراءة الأداء. قد يفتح المكتب أكثر من اتصال، فلا يساوي هذا العدد عدد المكاتب."));
    }
    rows.push(factRow("offices-reconnections", "إعادة الاتصال بعد فقدان اشتراك", offices.reconnections === null ? "غير متوفر" : String(offices.reconnections), offices.reconnections === null ? "unknown" : "plain", "في نافذة قياس المكاتب. لا يُستنتج انقطاع مكتب من انتهاء الدوام أو إغلاق الشاشة."));
    rows.push(factRow("offices-rejected", "طلبات بإصدار قديم", offices.rejectedVersions === null ? "غير متوفر" : String(offices.rejectedVersions), offices.rejectedVersions === null ? "unknown" : offices.rejectedVersions > 0 ? "caution" : "plain", "رفضها الخادم لأن الإصدار دون الحد الأدنى. قد يرسل المكتب الواحد عدة طلبات."));
    if (offices.versions.length) {
      offices.versions.forEach(function (version) {
        rows.push(factRow("office-version-" + version.version, "إصدار التطبيق " + version.version, String(version.count), "plain", "مكاتب أبلغت بهذا الإصدار المقبول في قراءة المكاتب الحديثة."));
      });
    } else {
      rows.push(factRow("offices-versions", "توزيع إصدارات التطبيق", "غير متوفر", "unknown", "لا توزيع إصدارات في التقارير الحديثة المستلمة."));
    }
    if (!offices.screens.length) {
      rows.push(factRow("office-samples", "الحفظ والمزامنة", "لا عيّنات", "plain", "لم تصل نتائج حفظ أو تحديث من الشاشات المشمولة خلال آخر ساعة."));
    }
    offices.screens.forEach(function (screen) {
      var parts = ["غير مؤكدة " + screen.unconfirmed, "تعارضات " + screen.conflicts, "فاشلة " + screen.failed, "تغيرات " + screen.changes];
      if (screen.saveP95Ms !== null) parts.push("P95 تأكيد الحفظ " + formatApproxMs(screen.saveP95Ms));
      if (screen.syncP95Ms !== null) parts.push("P95 المزامنة " + formatApproxMs(screen.syncP95Ms));
      if (screen.editingP95Ms !== null) parts.push("P95 انتظار التحرير " + formatApproxMs(screen.editingP95Ms));
      var status = screen.failed > 0 ? "failed" : screen.unconfirmed > 0 || screen.conflicts > 0 ? "caution" : "plain";
      rows.push(factRow("office-screen-" + screen.screen, officeScreenLabel(screen.screen), "حفظ مؤكد " + screen.confirmed, status, parts.join(" · ") + ". تأكيد الحفظ كما تراه الشاشة، منفصل عن زمن طلب الخادم."));
    });
    var officesRelative = relativeTextOf(offices.measured, relativeOf);
    rows.push(factRow("offices-measured", "وقت قياس المكاتب", stamp(offices.measured), "plain", officesRelative ? officesRelative + "." : ""));
    return rows;
  }

  function buildIncidentRows(incidents, state, filters, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    filters = filters || {};
    var statusFilter = filters.status || "all";
    var componentFilter = filters.component || "all";
    var durationFilter = filters.duration || "all";
    var rows = [];
    if (!incidents) {
      rows.push(factRow("incidents-extra", "ملخص الحوادث المستقل", stateWord(state), "unknown", "يأتي من قراءة الحوادث المحمية عند توفر ملخص المراقب المستقل. غياب الملخص لا يعني غياب الحوادث ولا يغلق حادثة مفتوحة."));
      return rows;
    }
    var incidentsRelative = relativeTextOf(incidents.measured, relativeOf);
    rows.push(factRow("incidents-summary-state", "ملخص المراقب المستقل", incidents.stale ? "قديم" : "حديث", incidents.stale ? "stale" : "ok", stamp(incidents.measured) + (incidentsRelative ? " · " + incidentsRelative : "") + "."));
    if (!incidents.coverageAvailable) {
      rows.push(factRow("incidents-coverage", "تغطية الفحوص الخارجية", "غير متوفر", "unknown", "تعذر قياس التغطية في الملخص المستلم. الفحوص المنجزة " + incidents.completed + " بلا تقدير متوقع موثوق."));
    } else {
      var coverageValue = incidents.expected !== null && incidents.expected > 0 ? incidents.completed + " من " + incidents.expected + " فحصا متوقعا تقريبا" : String(incidents.completed) + " فحصا منجزا";
      var coverageNote = "آخر 24 ساعة تقريبا. الفجوات لا تُحسب نجاحا.";
      if (incidents.expected !== null && incidents.expected > 0 && incidents.completed <= incidents.expected) {
        coverageNote += " النسبة " + formatPercent(Math.round(incidents.completed / incidents.expected * 1000) / 10) + ".";
      }
      if (incidents.longestGapSeconds !== null) coverageNote += " أطول فاصل بين القياسات " + formatDurationSeconds(incidents.longestGapSeconds) + ".";
      rows.push(factRow("incidents-coverage", "تغطية الفحوص الخارجية", coverageValue, "plain", coverageNote));
    }
    if (incidents.truncated) {
      rows.push(factRow("incidents-truncated", "سجل الحوادث", "مقتطع", "caution", "اقتطعت سجلات الحوادث عند حد الحجم أو العدد، فالحوادث الأقدم قد لا تظهر."));
    }
    if (!incidents.incidents.length) {
      var incomplete = incidents.stale || incidents.truncated || !incidents.coverageAvailable;
      rows.push(factRow("incidents-none", "الحوادث", incomplete ? "لا سجلات في الملخص" : "لا حوادث", incomplete ? "unknown" : "ok", "لا حوادث مفتوحة ولا مغلقة في الملخص المستلم من المراقب المستقل."));
      return rows;
    }
    var matched = incidents.incidents.filter(function (item) {
      if (statusFilter !== "all" && item.status !== statusFilter) return false;
      if (componentFilter !== "all" && item.incident !== componentFilter) return false;
      if (durationFilter !== "all") {
        var ms = incidentDurationMs(item);
        if (ms === null) return false;
        if (durationFilter === "under-hour" && ms >= 3600000) return false;
        if (durationFilter === "over-hour" && ms < 3600000) return false;
      }
      return true;
    });
    if (!matched.length) {
      rows.push(factRow("incidents-none", "الحوادث", "لا مطابق", "unknown", "لا حادثة تطابق الفلاتر الحالية في الملخص المستلم."));
      return rows;
    }
    matched.forEach(function (item, index) {
      var stageText = incidentStageLabel(item.stage);
      var label = incidentComponentLabel(item.incident) + (stageText ? " — " + stageText : "");
      var value = item.status === "recovered" ? "متعافية" : "جارية";
      if (item.ackedAt) value += " · أقرت محليا";
      var tone = item.delivery === "failed" ? "failed" : item.status === "recovered" ? "ok" : incidents.stale ? "stale" : item.severity === "failure" ? "failed" : "caution";
      var parts = [];
      function stamped(label, time) {
        var relative = relativeTextOf(time, relativeOf);
        return label + " " + stamp(time) + (relative ? " (" + relative + ")" : "");
      }
      parts.push(stamped("البداية", item.openedTime));
      if (item.recoveredAt) parts.push(stamped("التعافي", item.recoveredTime));
      else parts.push(stamped("آخر تحقق", item.lastSeenTime));
      parts.push("المدة التقديرية " + incidentDurationText(item));
      parts.push("السبب: " + incidentReasonLabel(item.reason));
      parts.push("الشدة: " + (item.severity === "failure" ? "فشل" : "تحذير"));
      parts.push("الإجراء: " + incidentActionText(item.incident));
      var deliveryText = Object.hasOwn(INCIDENT_DELIVERY_LABELS, item.delivery) ? INCIDENT_DELIVERY_LABELS[item.delivery] : item.delivery;
      if (item.delivery === "accepted") deliveryText += "؛ قبول القناة لا يضمن وصول الرسالة إلى المستقبل";
      var noticeText = Object.hasOwn(INCIDENT_NOTICE_LABELS, item.notice) ? INCIDENT_NOTICE_LABELS[item.notice] : item.notice;
      parts.push("الإرسال: " + deliveryText + " · آخر إشعار: " + noticeText);
      parts.push("المحاولات: " + item.attempts + (item.lastAttemptAt ? " · آخر محاولة " + stamp(item.lastAttemptTime) : ""));
      if (item.ackedAt) parts.push("الإقرار المحلي " + stamp(item.ackedTime));
      rows.push(factRow("incident-" + index + "-" + item.openedAt.getTime(), label, value, tone, parts.join(" · ") + "."));
    });
    return rows;
  }

  function eventStatusTone(status) {
    var text = String(status).toLowerCase();
    if (text === "not-ready" || text === "unavailable" || text === "failed" || text === "error" || text === "فشل") return "failed";
    if (text === "ready" || text === "available" || text === "ok" || text === "سليم" || text === "recovered") return "ok";
    if (text === "stale") return "stale";
    return "plain";
  }

  function buildEventsRows(history, state, stamp, relativeOf) {
    stamp = stamp || function (parts) { return parts.utc; };
    var rows = [];
    if (history && (history.state === "disabled" || history.state === "unavailable")) {
      if (history.state === "disabled") {
        rows.push(factRow("history-state", "التاريخ الداخلي", "غير مفعّل", "unknown", "التاريخ غير مفعّل في إعدادات الخادم؛ لا توقَّع نقاط لهذه الفترة ولا تُستنتج منها حالة سابقة."));
      } else {
        rows.push(factRow("history-state", "التاريخ الداخلي", "غير متوفر", "unknown", "تعذّرت قراءة مخزن التاريخ" + (history.errorType ? " (" + history.errorType + ")" : "") + ". لم تُستبدل بقياسات مخترعة؛ راجع توفر المخزن ثم أعد التحديث."));
      }
      return rows;
    }
    if (history) {
      if (history.readinessPercent !== null) {
        rows.push(factRow("readiness", "جاهزية الخدمة وقاعدة البيانات في العينات الداخلية", formatPercent(history.readinessPercent), history.readyCount < history.measuredCount ? "caution" : "plain", history.readyCount + " من " + history.measuredCount + " عينة معلومة. لا تشمل الفجوات ولا تقيس التوافر الخارجي."));
      }
      history.events.slice().reverse().forEach(function (event) {
        var kinds = {service:"الخدمة", database:"قاعدة البيانات", process:"العملية", storage:"التخزين"};
        var labels = {ready:"جاهزة", "not-ready":"غير جاهزة", available:"متاحة", unavailable:"غير متاحة", restarted:"إعادة تشغيل", unknown:"غير معروف"};
        var eventRelative = relativeTextOf(event.time, relativeOf);
        rows.push(factRow("event-" + event.kind + "-" + event.at.getTime(), Object.hasOwn(kinds,event.kind) ? kinds[event.kind] : event.kind, Object.hasOwn(labels,event.status) ? labels[event.status] : event.status, eventStatusTone(event.status), stamp(event.time) + (eventRelative ? " · " + eventRelative : "") + "."));
      });
      history.points.slice(-12).reverse().forEach(function (point) {
        var parts = [];
        var pointRelative = relativeTextOf(point.time, relativeOf);
        if (pointRelative) parts.push(pointRelative);
        parts.push(point.serviceAvailable ? "الخدمة متاحة" : "الخدمة غير متاحة");
        if (point.databaseReady === true) parts.push("قاعدة البيانات جاهزة");
        else if (point.databaseReady === false) parts.push("قاعدة البيانات غير جاهزة");
        if (point.responseMs !== null) parts.push(formatMs(point.responseMs));
        if (point.storageUsedPercent !== null) parts.push("تخزين " + formatPercent(point.storageUsedPercent));
        if (point.errorCount !== null) parts.push("أخطاء " + point.errorCount);
        rows.push(factRow("point-" + point.measuredAt.getTime(), "نقطة مقاسة", stamp(point.time), point.serviceAvailable ? "plain" : "failed", parts.join(" · ") + "."));
      });
      if (!rows.length) {
        if (history.state === "empty") {
          rows.push(factRow("events", "الأحداث والقياسات", "لا نقاط", "unknown", "مخزن التاريخ متاح لكن لا عينات في الفترة المختارة؛ جرّب فترة أطول بعد بدء التسجيل."));
        } else {
          rows.push(factRow("events", "الأحداث والقياسات", "غير متوفرة", "unknown", "لا أحداث ولا نقاط في السجل المستلم لهذه النافذة."));
        }
      }
    } else {
      rows.push(factRow("events", "الأحداث والتنبيهات", stateWord(state), "unknown", "يأتي السجل من قراءة التاريخ المحمية عند توفرها."));
    }
    return rows;
  }

  function createHistoryCharts(doc, vector, stampText, now) {
    var inspector = doc.getElementById("chart-inspector");
    var sampleIndex = doc.getElementById("chart-index");
    var sampleReading = doc.getElementById("chart-reading");
    var chartMetric = doc.getElementById("chart-metric");
    var chartPlotEl = doc.getElementById("chart-plot");
    var chartStats = doc.getElementById("chart-stats");
    var chartDescription = doc.getElementById("chart-description");
    var plot = doc.getElementById("history-plot");

    function historyUnavailableMessage(history) {
      if (!history) return null;
      if (history.state === "disabled") return "التاريخ غير مفعّل في إعدادات الخادم، فلا نقاط لهذه الفترة.";
      if (history.state === "unavailable") return "مخزن التاريخ غير متوفر" + (history.errorType ? " (" + history.errorType + ")" : "") + "، فلا نقاط لهذه الفترة.";
      if (history.state === "empty") return "مخزن التاريخ متاح لكن لا عينات في الفترة المختارة.";
      return null;
    }

    function renderPlot(history) {
      if (!plot) return;
      plot.replaceChildren();
      if (!history || !history.points.length) {
        var plotMessage = historyUnavailableMessage(history);
        if (plotMessage) {
          var plotNote = doc.createElement("p");
          plotNote.className = "note";
          plotNote.textContent = plotMessage;
          plot.append(plotNote);
        }
        return;
      }
      var points = history.points;
      var values = points.filter(function(p){return p.responseMs !== null && p.databaseReady;});
      if (!values.length) return;
      var end = now().getTime();
      var duration = history.windowMs || 3600000;
      var max = 0;
      for (var vi = 0; vi < values.length; vi += 1) {
        if (values[vi].responseMs > max) max = values[vi].responseMs;
      }
      var label = doc.createElement("h3");
      label.textContent = "مدة فحص القاعدة · أعلى قياس معروض " + formatMs(max);
      var svg = vector("svg", {viewBox:"0 0 760 124",preserveAspectRatio:"none","aria-hidden":"true"});
      if (!svg) return;
      var path = "";
      var previous = null;
      var cadence = Math.max(history.intervalMs, duration / Math.max(1, history.limit - 1));
      points.forEach(function(p){
        if (p.responseMs === null || !p.databaseReady) { previous=null; return; }
        var x = Math.min(760, Math.max(0, 760 * (1 - (end - p.measuredAt.getTime()) / duration)));
        var y = 119 - p.responseMs/Math.max(1, max)*113;
        var restarted = previous && p.startedAt && previous.startedAt && p.startedAt.getTime() !== previous.startedAt.getTime();
        path += (previous && !restarted && p.measuredAt-previous.measuredAt <= cadence*2.5 ? "L" : "M") + x.toFixed(2)+" "+y.toFixed(2)+"h0.1";
        previous=p;
      });
      if (!path) return;
      svg.append(vector("path",{d:path,fill:"none",stroke:"currentColor","stroke-width":2.5,"stroke-linecap":"round","vector-effect":"non-scaling-stroke"}));
      var axis=doc.createElement("div");
      axis.className="axis";
      [end-duration,end].forEach(function(t){
        var span=doc.createElement("span");
        span.textContent=stampText(timeParts(new Date(t),new Date(end)));
        axis.append(span);
      });
      plot.append(label,svg,axis);
    }
    function formatChartValue(key, value) {
      if (value === null || value === undefined) return "غير متوفر";
      if (key === "databaseReady") return value ? "جاهز" : "غير جاهز";
      if (key === "httpP95Ms") return formatApproxMs(value);
      if (key === "responseMs" || key === "httpMeanMs") return formatMs(value);
      if (key === "storageUsedPercent" || key === "cpuPercent") return formatPercent(value);
      if (key.indexOf("BytesPerSecond") >= 0) return formatBytes(value) + "/ثانية";
      if (key.indexOf("Bytes") >= 0) return formatBytes(value);
      return String(value);
    }

    function renderChart(history, state) {
      if (!chartPlotEl) return;
      chartPlotEl.replaceChildren();
      if (inspector) inspector.hidden = true;
      if (sampleIndex) sampleIndex.oninput = null;
      var key = chartMetric && chartMetric.value || "responseMs";
      var meta = CHART_METRICS[key];
      if (!meta) return;
      var summary = buildChartSummary(history, key);
      if (!summary || !summary.count) {
        var historyMessage = historyUnavailableMessage(history);
        if (chartStats) {
          chartStats.textContent = state === "pending"
            ? "بانتظار قراءة التاريخ."
            : historyMessage || ("لا عينات لمؤشر " + meta.label + " في الفترة المختارة.");
        }
        if (chartDescription) {
          chartDescription.textContent = historyMessage
            ? historyMessage + " تحقّق من تفعيل التاريخ وتوفّر مصدر القياس."
            : "تحقّق من تفعيل التاريخ وتوفّر مصدر القياس.";
        }
        return;
      }
      if (chartStats) {
        var stats = doc.createElement("dl");
        stats.className = "ph-summary";
        [["آخر قيمة", summary.last], ["الأدنى", summary.min], ["الأعلى", summary.max], ["العينات", summary.count]]
          .forEach(function (entry, index) {
            var stat = doc.createElement("div");
            var label = doc.createElement("dt");
            label.textContent = entry[0];
            var value = doc.createElement("dd");
            value.textContent = index === 3 ? String(entry[1]) : formatChartValue(key, entry[1]);
            stat.append(label, value);
            stats.append(stat);
          });
        chartStats.replaceChildren(stats, meta.window);
      }
      var end = now().getTime();
      var duration = history.windowMs || 3600000;
      var cadence = Math.max(history.intervalMs, duration / Math.max(1, history.limit - 1));
      var points = history.points;
      var samples = [];
      var previous = null;
      var path = "";
      var range = summary.max - summary.min;
      points.forEach(function (p) {
        var value = chartValue(p, key);
        if (value === null) { previous = null; return; }
        var x = Math.min(757, Math.max(3, 754 * (1 - (end - p.measuredAt.getTime()) / duration) + 3)).toFixed(2);
        var y = range ? (164 - (value - summary.min) * 148 / range).toFixed(2) : "90";
        var restarted = previous && p.startedAt && previous.startedAt && p.startedAt.getTime() !== previous.startedAt.getTime();
        var join = previous && !restarted && p.measuredAt - previous.measuredAt <= cadence * 2.5;
        // A tiny round-ended segment keeps isolated samples visible without bridging a gap.
        path += join ? (key === "databaseReady" ? "H" + x + "V" + y : "L" + x + "," + y) : "M" + x + "," + y + "h0.01";
        samples.push({ time: p.time, x: x, value: value });
        previous = p;
      });
      if (chartDescription) {
        chartDescription.textContent = (samples.length === 1 ? "عينة واحدة عند " + stampText(samples[0].time) :
          "القياسات من " + stampText(samples[0].time) + " إلى " + stampText(samples[samples.length - 1].time)) +
          ". ينقطع الخط عند غياب القياس أو إعادة تشغيل الخادم.";
      }
      if (!doc.createElementNS) return;
      var svg = vector("svg", { viewBox: "0 0 760 180", preserveAspectRatio: "none", "aria-hidden": "true" });
      if (!svg) return;
      svg.append(vector("path", { d: "M0 16H760M0 90H760M0 164H760", fill: "none", "class": "chart-grid" }));
      svg.append(vector("path", { d: path, fill: "none", stroke: "currentColor", "stroke-width": 2.5, "stroke-linecap": "round", "vector-effect": "non-scaling-stroke" }));
      var axis = doc.createElement("div");
      axis.className = "axis";
      [end - duration, end].forEach(function (t) {
        var span = doc.createElement("span");
        span.textContent = stampText(timeParts(new Date(t), new Date(end)));
        axis.append(span);
      });
      chartPlotEl.append(svg, axis);
      if (!inspector || !sampleIndex || !sampleReading) return;
      var cursor = vector("path", { "class": "chart-cursor" });
      svg.append(cursor);
      inspector.hidden = false;
      var keepSelection = doc.activeElement === sampleIndex && sampleIndex.value !== sampleIndex.max;
      sampleIndex.max = String(samples.length - 1);
      if (!keepSelection) sampleIndex.value = sampleIndex.max;
      sampleIndex.disabled = samples.length < 2;
      sampleIndex.oninput = function () {
        var sample = samples[Number(sampleIndex.value)] || samples[samples.length - 1];
        cursor.setAttribute("d", "M" + sample.x + " 4V176");
        sampleReading.textContent = stampText(sample.time) + " · " + formatChartValue(key, sample.value);
        sampleIndex.setAttribute("aria-valuetext", sampleReading.textContent);
      };
      sampleIndex.oninput();
    }

    function clear() {
      if (inspector) inspector.hidden = true;
      if (sampleReading) sampleReading.textContent = "";
      if (sampleIndex) { sampleIndex.oninput = null; sampleIndex.removeAttribute("aria-valuetext"); }
      [plot, chartPlotEl, chartStats, chartDescription].forEach(function (node) {
        if (node) node.replaceChildren();
      });
    }

    return { present: !!chartPlotEl, metric: chartMetric, renderChart: renderChart, renderPlot: renderPlot, clear: clear };
  }

  function bind(options) {
    var doc = options.document;
    var sentence = doc.getElementById("status-sentence");
    var alert = doc.getElementById("alert-banner");
    var refreshButton = doc.getElementById("refresh-button");
    var autoBox = doc.getElementById("auto-refresh");
    var exportLink = doc.getElementById("export-link");
    var logoutButton = doc.getElementById("logout-button");
    var evidenceLog = doc.getElementById("evidence-log");
    var readingsLog = doc.getElementById("readings-log");
    var measuredAt = doc.getElementById("measured-at");
    var startedAt = doc.getElementById("started-at");
    var main = doc.getElementById("main");
    var themeButton = doc.getElementById("theme-button");
    var zoneButton = doc.getElementById("zone-button");
    var prioritiesLog = doc.getElementById("priorities-log");
    var filterIssues = doc.getElementById("priority-filter-issues");
    var filterAll = doc.getElementById("priority-filter-all");
    var storageGauge = doc.getElementById("storage-gauge");
    var serverLog = doc.getElementById("server-log");
    var databaseLog = doc.getElementById("database-log");
    var insightsLog = doc.getElementById("insights-log");
    var insightsFilter = doc.getElementById("insights-filter");
    var performanceLog = doc.getElementById("performance-log");
    var backupExtraLog = doc.getElementById("backup-extra-log");
    var eventsLog = doc.getElementById("events-log");
    var officesLog = doc.getElementById("offices-log");
    var jobsLog = doc.getElementById("jobs-log");
    var storageTrendLog = doc.getElementById("storage-trend-log");
    var releasesLog = doc.getElementById("releases-log");
    var storageWindow = doc.getElementById("storage-window");
    var chartWindow = doc.getElementById("chart-window");
    var jobsFilterIssues = doc.getElementById("jobs-filter-issues");
    var jobsFilterAll = doc.getElementById("jobs-filter-all");
    var jobsIssuesOnly = false;
    var incidentsLog = doc.getElementById("incidents-log");
    var incidentsSummary = doc.getElementById("incidents-summary");
    var officeFilterIssues = doc.getElementById("office-filter-issues");
    var officeFilterAll = doc.getElementById("office-filter-all");
    var incidentStatusFilter = doc.getElementById("incident-status-filter");
    var incidentComponentFilter = doc.getElementById("incident-component-filter");
    var incidentDurationFilter = doc.getElementById("incident-duration-filter");
    var metricResponse = doc.getElementById("metric-response");
    var metricErrors = doc.getElementById("metric-errors");
    var metricUptime = doc.getElementById("metric-uptime");
    var sectionKeys = ["overview", "server", "database", "charts", "performance", "offices", "jobs", "backup", "releases", "events"];
    var sectionButtons = {};
    var sectionPanels = {};
    sectionKeys.forEach(function (key) {
      sectionButtons[key] = doc.getElementById("section-button-" + key);
      sectionPanels[key] = doc.getElementById("section-" + key);
    });
    var now = options.now || function () { return new Date(); };
    var currentView = null;
    function referenceNow() {
      return currentView ? new Date(currentView.measuredAtMs) : now();
    }
    var charts = createHistoryCharts(doc, vector, stampText, referenceNow);
    var extrasPresent = !!(prioritiesLog || storageGauge || serverLog || databaseLog || insightsLog || performanceLog || backupExtraLog || eventsLog || officesLog || incidentsLog || jobsLog || storageTrendLog || releasesLog || charts.present);
    if (!sentence || !alert || !refreshButton || !autoBox || !exportLink || !logoutButton || !evidenceLog || !readingsLog || !measuredAt || !startedAt || !main || !doc.body) {
      return Promise.resolve();
    }

    var fetchImpl = options.fetch;
    var location = options.location;
    var schedule = options.schedule || function (fn, ms) { return setInterval(fn, ms); };
    var cancelSchedule = options.cancelSchedule || function (id) { clearInterval(id); };
    var createObjectUrl = options.createObjectUrl || function (blob) { return URL.createObjectURL(blob); };
    var revokeObjectUrl = options.revokeObjectUrl || function (url) { URL.revokeObjectURL(url); };
    var motion = options.motion !== false;
    var timer = 0;
    var serial = 0;
    var insightsSerial = 0;
    var insightsCycle = -1;
    var historySerial = 0;
    var stopped = false;
    var hasLoaded = false;
    var exporting = false;
    var current = null;
    var insightsController = null;
    var historyController = null;
    var views = {};
    var states = {};
    function resetSources() {
      SUPPLEMENTAL_SOURCES.forEach(function (source) {
        views[source.key] = null;
        states[source.key] = "pending";
      });
      if (insightsCycle !== serial) {
        views.insights = null;
        states.insights = "pending";
      }
    }

    var zone = "utc";
    var onlyIssues = true;
    var officeIssuesOnly = false;
    var activeSection = "overview";
    var openPriorities = {};

    function isHidden() {
      return doc.visibilityState === "hidden";
    }

    // Relative phrases ("قبل 30 دقيقة") are computed when a payload is read.
    // While auto-refresh is paused or the last refresh failed they would freeze
    // and mislead, so rendering drops them and keeps only absolute timestamps.
    function relativeStale() {
      return !autoBox.checked || isHidden() || sentence.dataset.tone === "blocked";
    }

    function relativeText(parts) {
      return parts && !relativeStale() ? parts.relative : "";
    }

    function stopAuto() {
      if (!timer) return;
      cancelSchedule(timer);
      timer = 0;
    }

    function startAuto() {
      stopAuto();
      if (stopped || !autoBox.checked || isHidden()) return;
      timer = schedule(function () { refresh(); }, 60000);
    }

    function phaseSignal(controller) {
      var timeout = globalThis.AbortSignal?.timeout?.(15000);
      if (!controller) return timeout;
      return timeout && AbortSignal.any ? AbortSignal.any([controller.signal, timeout]) : controller.signal;
    }

    function newController() {
      return typeof AbortController === "function" ? new AbortController() : null;
    }

    function cancelReads() {
      current?.abort();
      insightsController?.abort();
      historyController?.abort();
      current = insightsController = historyController = null;
      insightsCycle = -1;
      insightsSerial += 1;
      historySerial += 1;
    }

    function fillAlert(message) {
      alert.replaceChildren();
      if (!message) return;
      var node = doc.createElement("span");
      node.textContent = message;
      alert.append(node);
    }

    function fillTime(node, parts) {
      node.replaceChildren();
      if (!parts) {
        node.textContent = "لا وقت قياس";
        return;
      }
      function ltrSpan(text) {
        var span = doc.createElement("span");
        span.textContent = text;
        span.setAttribute("dir", "ltr");
        span.setAttribute("lang", "en");
        return span;
      }
      function casablancaLine() {
        var line = doc.createElement("span");
        var label = doc.createElement("span");
        label.textContent = " بتوقيت الدار البيضاء";
        line.append(ltrSpan(parts.casablancaClock), label);
        return line;
      }
      if (brand && (node === measuredAt || node === startedAt)) {
        node.append(ltrSpan(stampText(parts)));
        return;
      }
      if (zone === "casablanca" && parts.casablancaClock) {
        node.append(casablancaLine(), ltrSpan(parts.utc));
      } else {
        node.append(ltrSpan(parts.utc));
        if (parts.casablancaClock) node.append(casablancaLine());
      }
      if (!relativeStale()) {
        var relative = doc.createElement("span");
        relative.textContent = parts.relative;
        node.append(relative);
      }
    }

    function fillHeading(heading, item) {
      if (!item.headingLtr) {
        heading.textContent = item.heading;
        return;
      }
      heading.replaceChildren();
      var label = doc.createElement("span");
      label.textContent = item.heading;
      var ltr = doc.createElement("span");
      ltr.textContent = " " + item.headingLtr;
      ltr.setAttribute("dir", "ltr");
      ltr.setAttribute("lang", "en");
      heading.append(label, ltr);
    }

    function markArrived() {
      if (!motion) return;
      delete sentence.dataset.arrived;
      var apply = function () { sentence.dataset.arrived = "true"; };
      var view = doc.defaultView;
      var raf = view && view.requestAnimationFrame ? view.requestAnimationFrame.bind(view) : globalThis.requestAnimationFrame;
      if (typeof raf === "function") raf(apply);
      else apply();
      if (typeof globalThis.setTimeout === "function") {
        globalThis.setTimeout(function () { delete sentence.dataset.arrived; }, 400);
      }
    }

    function makeFlag(status, label) {
      var flag = doc.createElement("span");
      flag.className = "flag flag-" + status;
      flag.dataset.status = status;
      var icon = doc.createElement("span");
      icon.className = "flag-icon";
      icon.setAttribute("aria-hidden", "true");
      var flagIcon = iconFor(status, 16);
      if (flagIcon) icon.append(flagIcon);
      var text = doc.createElement("span");
      text.textContent = label;
      flag.append(icon, text);
      return flag;
    }

    function makeIndicator(status) {
      var indicator = doc.createElement("span");
      indicator.className = "status-indicator";
      indicator.dataset.status = status && status !== "plain" ? status : "plain";
      indicator.setAttribute("aria-hidden", "true");
      return indicator;
    }

    function makeFactNote(text) {
      var details = doc.createElement("details");
      details.className = "fact-note";
      var summary = doc.createElement("summary");
      summary.textContent = "تفاصيل";
      var note = doc.createElement("p");
      note.className = "note";
      note.textContent = text;
      details.append(summary, note);
      return details;
    }

    function renderFactRows(container, rows) {
      if (!container) return;
      container.replaceChildren.apply(container, rows.map(function (row) {
        var entry = doc.createElement("li");
        entry.className = "entry fact-entry";
        entry.dataset.status = row.status || "plain";
        var indicator = makeIndicator(row.status);
        var heading = doc.createElement("h3");
        heading.textContent = row.label;
        var value = doc.createElement("p");
        value.className = "value";
        value.textContent = row.value;
        entry.append(indicator, heading, value);
        if (row.note) {
          entry.append(makeFactNote(row.note));
        }
        return entry;
      }));
    }

    function renderMetrics(view) {
      var response = readingByKey(view, "response");
      var errors = readingByKey(view, "errors");
      if (metricResponse) metricResponse.textContent = response ? response.value : "غير متوفر";
      drawScale(view.responseMs);
      if (metricErrors) metricErrors.textContent = errors ? errors.value : "غير متوفر";
      if (metricUptime) {
        metricUptime.removeAttribute("dir");
        metricUptime.removeAttribute("lang");
        if (view.uptimeClock) {
          var uptimeBdi = doc.createElement("bdi");
          uptimeBdi.setAttribute("dir", "ltr");
          uptimeBdi.setAttribute("lang", "en");
          uptimeBdi.textContent = view.uptimeClock;
          metricUptime.replaceChildren(uptimeBdi);
        } else {
          metricUptime.textContent = "غير متوفر";
        }
      }
    }

    var brand = doc.getElementById("brand-mark");
    var summaryPanel = doc.getElementById("health-summary");
    var period = doc.getElementById("history-window");
    var scale = doc.getElementById("response-scale");
    var paths = {
      ok: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M8 12l3 3 5-6",
      unknown: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M8 12h8",
      failed: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M9 9l6 6m0-6-6 6",
      caution: "M12 3 2 21h20ZM12 9v5m0 3v.2",
      stale: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 6v6l4 2",
      local: "M3 13l3-8h12l3 8v6H3zM3 13h18M7 16h.1m3 0h.1",
      external: "M6 18h12a4.5 4.5 0 0 0 .2-9 6.5 6.5 0 0 0-12.5 1A4 4 0 0 0 6 18z",
      restore: "M3 11a9 9 0 1 1 2 7M3 5v6h6m3-3v5l3 2",
      database: "M4 6c0-4 16-4 16 0S4 10 4 6v12c0 4 16 4 16 0V6M4 12c0 4 16 4 16 0",
      down: "M6 9l6 6 6-6"
    };

    function svgNamespace() {
      if (brand && brand.namespaceURI) return brand.namespaceURI;
      var existingSvg = doc.querySelector && doc.querySelector("svg");
      return existingSvg && existingSvg.namespaceURI ? existingSvg.namespaceURI : null;
    }

    function vector(tag, attrs) {
      var ns = svgNamespace();
      if (!ns || typeof doc.createElementNS !== "function") return null;
      var el = doc.createElementNS(ns, tag);
      Object.keys(attrs).forEach(function (key) { el.setAttribute(key, String(attrs[key])); });
      return el;
    }

    function iconFor(name, size) {
      var el = vector("svg", { width:size, height:size, viewBox:"0 0 24 24", fill:"none", stroke:"currentColor",
        "stroke-width":1.8, "stroke-linecap":"round", "stroke-linejoin":"round", "aria-hidden":"true" });
      if (!el) return null;
      var path = vector("path", { d: paths[name] || paths.local });
      if (path) el.append(path);
      return el;
    }

    function stampText(parts) {
      if (!parts) return "";
      return zone === "casablanca" && parts.casablancaClock
        ? parts.casablancaClock + " بتوقيت الدار البيضاء"
        : parts.utc;
    }

    function renderSummary(items) {
      if (!summaryPanel || !currentView || sentence.dataset.tone === "blocked") return;
      var service = readingByKey(currentView, "service");
      var db = readingByKey(currentView, "database");
      var probe = views.details && views.details.external;
      var state = service.status === "failed" || db.status === "failed" || probe?.status === "failed"
        ? "failed" : probe?.status === "ok" ? db.status : "unknown";
      var level = items.length ? items[0].status === "failed" ? "failed" : "caution" : "ok";
      var total = doc.getElementById("issue-total");
      summaryPanel.hidden = false;
      summaryPanel.dataset.status = state;
      var healthSymbol = doc.getElementById("health-symbol");
      var healthIcon = iconFor(state, 32);
      if (healthSymbol) {
        if (healthIcon) healthSymbol.replaceChildren(healthIcon);
        else healthSymbol.replaceChildren();
      }
      var overviewHeading = doc.getElementById("overview-heading");
      if (overviewHeading) overviewHeading.textContent = service.status === "failed" ? "الخادم لا يستجيب"
        : probe?.status === "failed" ? "فشل الفحص الخارجي"
        : db.status === "failed" ? "قاعدة البيانات غير جاهزة" : "الخادم يستجيب";
      var dbState = doc.getElementById("database-state");
      if (dbState) {
        dbState.dataset.status = db.status;
        var dbIcon = iconFor("database", 17);
        if (dbIcon) dbState.replaceChildren(dbIcon, "قاعدة البيانات " + db.value);
        else dbState.textContent = "قاعدة البيانات " + db.value;
      }
      var externalState = doc.getElementById("external-state");
      if (externalState) {
        externalState.dataset.status = probe ? probe.status : "unknown";
        var probeRelative = relativeText(probe && probe.time);
        externalState.textContent = probe
          ? "الفحص الخارجي " + probe.label + (probeRelative ? " · " + probeRelative : "")
          : states.details === "pending" ? "بانتظار الفحص الخارجي" : "الفحص الخارجي غير متوفر";
        if (probe && probe.status !== "stale") {
          externalState.textContent += " · نجاح الوصول خلال 30 يومًا " + probe.health + " من " + probe.completed + " فحصًا منجزًا";
        }
      }
      if (total) {
        total.dataset.status = level;
        var missingSources = SUPPLEMENTAL_SOURCES.filter(function (source) {
          return states[source.key] === "pending" || states[source.key] === "unavailable";
        }).length;
        var headline = items.length ? "للمراجعة " + items.length + " · " + items[0].name + " · " + items[0].label : "الفحوص المتاحة سليمة";
        if (items.length && items.every(function(item){return item.status === "unknown";})) {
          headline = "تغطية جزئية · عدد القراءات الناقصة " + items.length;
        } else if (missingSources > 0) {
          headline = "تغطية جزئية · " + headline;
        }
        var totalIcon = iconFor(level, 18);
        if (totalIcon) total.replaceChildren(totalIcon, headline);
        else total.textContent = headline;
      }
      var summaryTime = doc.getElementById("summary-time");
      var measuredRelative = relativeText(currentView.measured);
      if (summaryTime) summaryTime.textContent = "وقت القراءة "+ "\u2066" + stampText(currentView.measured) + "\u2069" + (measuredRelative ? " · " + measuredRelative : "");
    }

    function drawScale(ms) {
      if (!scale) return;
      scale.replaceChildren();
      if (ms === null) return;
      var max = Math.max(20, Math.ceil(ms / 20) * 20);
      var ticks = vector("svg", {viewBox:"0 0 404 20",preserveAspectRatio:"none"});
      if (!ticks) return;
      var labels = doc.createElement("div");
      labels.className = "axis";
      for (var i=0; i<=40; i++) {
        var lit = i * max / 40 <= ms;
        ticks.append(vector("path", {d:"M" + (i*10+2) + " 20v-" + (i%10===0 ? 15 : 8),
          stroke:lit ? "var(--accent)" : "var(--line-strong)", "stroke-width":2}));
        if (i%10===0) {
          var label = doc.createElement("span");
          label.textContent = String(i * max / 40);
          labels.append(label);
        }
      }
      scale.append(ticks, labels);
    }

    function renderGauge(view) {
      if (!storageGauge) return;
      var percent = view.storageUsedPercent;
      var known = percent !== null && percent >= 0 && percent <= 100;
      var label = doc.createElement("strong");
      label.textContent = percent === null ? "غير مقاس" : formatPercent(percent);
      var note = doc.createElement("p");
      note.textContent = percent === null ? "لم يرسل الخادم قياسًا للسعة." : storageNote(percent);
      if (percent === null) note.append(doc.createElement("br"),"حد التنبيه عند تجاوز 80٪");
      storageGauge.replaceChildren();
      var dial = doc.createElement("div");
      dial.className = "dial";
      var arc = vector("svg", {viewBox:"0 0 220 120","aria-hidden":"true"});
      if (arc) {
        for (var i=0;i<=50;i++) {
          var active = known && i*2 < percent;
          arc.append(vector("path", {d:i===40 ? "M110 11V32" : "M110 11V25", "stroke-width":3.2,
            transform:"rotate(" + (i*3.6-90) + " 110 110)",
            stroke:i===40 || (active && i>40) ? "var(--stale)" : active ? "var(--accent)" : "var(--line-strong)",
            opacity:i===40 || active ? 1 : .5}));
        }
        dial.append(arc);
      }
      dial.append(label);
      storageGauge.append(dial,note);
    }

    function renderPriorities() {
      if (!prioritiesLog) return;
      var focusedId = null;
      var active = doc.activeElement;
      if (active && active.dataset && active.dataset.priorityId) focusedId = active.dataset.priorityId;
      var items = buildPriorities(currentView, views, states);
      var issues = items.filter(function (item) { return item.status !== "ok"; });
      renderSummary(issues);
      if (filterIssues) {
        filterIssues.textContent = "للمراجعة " + issues.length;
        filterIssues.setAttribute("aria-pressed", onlyIssues ? "true" : "false");
      }
      if (filterAll) {
        filterAll.textContent = "الكل " + items.length;
        filterAll.setAttribute("aria-pressed", onlyIssues ? "false" : "true");
      }
      if (officeFilterIssues) officeFilterIssues.setAttribute("aria-pressed", officeIssuesOnly ? "true" : "false");
      if (officeFilterAll) officeFilterAll.setAttribute("aria-pressed", officeIssuesOnly ? "false" : "true");
      var shown = onlyIssues ? issues : items;
      var summaryById = {};
      var nodes = [];
      if (!shown.length) {
        var allGood = doc.createElement("p");
        allGood.className = "allgood";
        allGood.textContent = "لا شيء يحتاج إلى مراجعة في هذه القراءة.";
        nodes.push(allGood);
      } else {
        shown.forEach(function (item) {
          var entry = doc.createElement("details");
          entry.className = "priority-entry";
          entry.dataset.priorityId = item.id;
          entry.dataset.status = item.status;
          if (openPriorities[item.id]) entry.open = true;
          if (typeof entry.addEventListener === "function") {
            entry.addEventListener("toggle", function () {
              if (entry.open) openPriorities[item.id] = true;
              else delete openPriorities[item.id];
            });
          }
          var summary = doc.createElement("summary");
          summary.className = "priority-summary";
          summary.dataset.priorityId = item.id;
          summaryById[item.id] = summary;
          var icon = doc.createElement("span");
          icon.className = "priority-icon";
          icon.setAttribute("aria-hidden", "true");
          var priorityIcon = iconFor(item.id.split("-")[1], 20);
          if (priorityIcon) icon.append(priorityIcon);
          var texts = doc.createElement("span");
          texts.className = "priority-text";
          var name = doc.createElement("strong");
          name.textContent = item.name;
          var note = doc.createElement("small");
          note.textContent = item.note;
          texts.append(name, note);
          var chev = doc.createElement("span");
          chev.className = "priority-chev";
          chev.setAttribute("aria-hidden", "true");
          var chevIcon = iconFor("down", 16);
          if (chevIcon) chev.append(chevIcon);
          summary.append(icon, texts, makeFlag(item.status, item.label), chev);
          var explain = doc.createElement("p");
          explain.className = "priority-explain";
          var itemRelative = relativeText(item.time);
          explain.textContent = item.note + " " + item.help + " " + (item.time ? "قيس في " + stampText(item.time) + (itemRelative ? "، " + itemRelative : "") + "." : "لا وقت قياس متاح لهذا المؤشر.");
          entry.append(summary, explain);
          nodes.push(entry);
        });
      }
      prioritiesLog.replaceChildren.apply(prioritiesLog, nodes);
      if (focusedId && summaryById[focusedId] && typeof summaryById[focusedId].focus === "function") {
        try { summaryById[focusedId].focus({ preventScroll: true }); }
        catch (error) { summaryById[focusedId].focus(); }
      }
    }

    function renderIncidentComponentOptions() {
      if (!incidentComponentFilter) return;
      var current = incidentComponentFilter.value || "all";
      var values = ["all"];
      if (views.incidents) {
        views.incidents.incidents.forEach(function (item) {
          if (values.indexOf(item.incident) < 0) values.push(item.incident);
        });
      }
      var nodes = values.map(function (value) {
        var option = doc.createElement("option");
        option.value = value;
        option.textContent = value === "all" ? "كل المكونات" : incidentComponentLabel(value);
        return option;
      });
      incidentComponentFilter.replaceChildren.apply(incidentComponentFilter, nodes);
      incidentComponentFilter.value = values.indexOf(current) >= 0 ? current : "all";
    }

    function currentIncidentFilters() {
      return {
        status: incidentStatusFilter ? incidentStatusFilter.value || "all" : "all",
        component: incidentComponentFilter ? incidentComponentFilter.value || "all" : "all",
        duration: incidentDurationFilter ? incidentDurationFilter.value || "all" : "all"
      };
    }

    // Per-section renderers: each supplemental response redraws only the
    // sections its data feeds, instead of repainting everything eight times.
    // renderExtraSections remains for whole-snapshot renders (refresh, zone).
    function renderServerSection() {
      if (!currentView) return;
      renderFactRows(serverLog, buildServerRows(currentView, views.details, states.details, stampText, relativeText));
    }

    function renderDatabaseSection() {
      if (!currentView) return;
      renderFactRows(databaseLog, buildDatabaseRows(currentView, views.details, states.details, stampText, relativeText));
    }

    function renderInsightsSection() {
      if (!insightsLog) return;
      var rows = buildInsightsRows(views.insights, states.insights);
      var groups = { queries: /^insights-quer/, tables: /^insights-table/, locks: /^insights-(lock|transaction)/,
        apm: /^insights-apm/, plans: /^insights-plan/ };
      if (views.insights && insightsFilter && Object.hasOwn(groups, insightsFilter.value)) {
        rows = rows.filter(function (row) { return groups[insightsFilter.value].test(row.key); });
      }
      renderFactRows(insightsLog, rows);
    }

    function renderPerformanceSection() {
      if (!currentView) return;
      renderFactRows(performanceLog, buildPerformanceRows(currentView, views.performance, states.performance));
    }

    function renderOfficesSection() {
      if (!currentView) return;
      if (officeFilterIssues) officeFilterIssues.setAttribute("aria-pressed", officeIssuesOnly ? "true" : "false");
      if (officeFilterAll) officeFilterAll.setAttribute("aria-pressed", officeIssuesOnly ? "false" : "true");
      var officeRows = buildOfficeRows(views.offices, views.performance, states.offices, stampText, relativeText);
      if (officeIssuesOnly && views.offices) {
        officeRows = officeRows.filter(function (row) {
          return row.status === "failed" || row.status === "caution" || row.status === "stale" || row.status === "unknown";
        });
        if (!officeRows.length) {
          officeRows = [factRow("offices-review", "المكاتب المتصلة", "لا شيء للمراجعة", "ok", "لا مشكلة ظاهرة في قياس المكاتب الحديث. غياب القياس يبقى ظاهرا هنا عندما يحدث.")];
        }
      }
      renderFactRows(officesLog, officeRows);
    }

    function renderIncidentsSection() {
      if (!currentView) return;
      renderIncidentComponentOptions();
      renderFactRows(incidentsLog, buildIncidentRows(views.incidents, states.incidents, currentIncidentFilters(), stampText, relativeText));
      if (incidentsSummary) {
        if (!views.incidents) {
          incidentsSummary.textContent = states.incidents === "pending" ? "بانتظار قراءة الحوادث." : "ملخص الحوادث المستقل غير متوفر في هذه القراءة.";
        } else {
          var openCount = views.incidents.incidents.filter(function (item) { return item.status === "open"; }).length;
          incidentsSummary.textContent = "في الملخص: " + views.incidents.incidents.length + " حادثة · جارية " + openCount + (views.incidents.stale ? " · الملخص قديم" : "") + ".";
        }
      }
    }

    function renderBackupSection() {
      if (!currentView) return;
      renderFactRows(backupExtraLog, buildBackupExtraRows(views.details, states.details, views.recovery, stampText, states.recovery, relativeText));
    }

    function renderJobsSection() {
      if (!currentView) return;
      var jobRows = buildJobRows(views.jobs, states.jobs, stampText, relativeText);
      if (jobsFilterIssues) jobsFilterIssues.setAttribute("aria-pressed", String(jobsIssuesOnly));
      if (jobsFilterAll) jobsFilterAll.setAttribute("aria-pressed", String(!jobsIssuesOnly));
      if (jobsIssuesOnly) {
        jobRows = jobRows.filter(function (row) { return row.status !== "ok" && row.status !== "plain"; });
        if (!jobRows.length) jobRows.push(factRow("jobs-review", "المهام الخلفية", "لا شيء للمراجعة", "ok", "لا توجد مشكلة ظاهرة في آخر قراءة."));
      }
      renderFactRows(jobsLog, jobRows);
    }

    function renderStorageTrend() {
      renderFactRows(storageTrendLog, buildStorageTrendRows(views.history, views.details, states.history, stampText, referenceNow().getTime()));
    }

    function renderHistorySection() {
      if (!currentView) return;
      renderFactRows(eventsLog, buildEventsRows(views.history, states.history, stampText, relativeText));
      renderStorageTrend();
      charts.renderPlot(views.history);
      charts.renderChart(views.history, states.history);
    }

    function renderReleasesSection() {
      if (!currentView) return;
      renderFactRows(releasesLog, buildReleaseRows(views.releases, views.offices, states.releases, stampText, relativeText));
    }

    function renderPrioritiesSection() {
      if (!currentView) return;
      renderPriorities();
    }

    // All visualizations read the same validated, generation-scoped snapshot as
    // the detailed logs. A late supplemental response updates its own panels.
    function renderPulse(source) {
      var ui = doc.defaultView;
      if (!ui || !currentView) return;
      var data = {
        view: currentView, section: activeSection, stamp: stampText,
        go: function (key) {
          var button = sectionButtons[key];
          if (!button) return;
          button.click();
          main.focus({ preventScroll: true });
          ui.scrollTo(0, 0);
        },
        officeFilter: officeIssuesOnly, jobsFilter: jobsIssuesOnly, incidentFilters: currentIncidentFilters(),
        detailState: states.details, zone: zone, now: referenceNow(), timeParts: timeParts,
        relative: relativeText, moduleLabels: MODULE_LABELS
      };
      SUPPLEMENTAL_SOURCES.forEach(function (item) {
        data[item.key] = views[item.key];
        data[item.key + "State"] = states[item.key];
      });
      var minutes = data.performance?.windowMinutes;
      data.observation = minutes > 0 && currentView.uptimeSeconds < minutes * 60
        ? "منذ بدء العملية (" + currentView.uptimeClock + ")"
        : minutes > 0 ? "خلال آخر " + minutes + " دقيقة" : "في نافذة القياس";
      var focused = doc.activeElement;
      var focusedPanel = focused?.closest?.("[data-pulse-output]");
      if (!source || source === "details") ui.renderPulseResources?.(data);
      if (!source || ["performance", "offices", "jobs"].includes(source)) ui.renderPulseActivity?.(data);
      if (!source || ["details", "offices", "releases", "recovery", "incidents"].includes(source)) ui.renderPulseRecovery?.(data);
      if (!source || source === "history" || source === "performance") ui.renderPulseHistory?.(data);
      if (focusedPanel && !focused.isConnected) {
        focusedPanel.querySelector("button, input:not(:disabled)")?.focus({ preventScroll: true });
      }
    }

    function renderExtraSections() {
      if (!currentView) return;
      renderServerSection();
      renderDatabaseSection();
      renderInsightsSection();
      renderPerformanceSection();
      renderOfficesSection();
      renderIncidentsSection();
      renderBackupSection();
      renderJobsSection();
      renderHistorySection();
      renderReleasesSection();
      renderPrioritiesSection();
      renderGauge(currentView);
      renderPulse();
    }

    var menu = doc.querySelector?.(".pulse-menu");
    var compactMenu = doc.defaultView?.matchMedia?.("(max-width: 62rem)");
    if (menu && compactMenu) {
      menu.open = !compactMenu.matches;
      compactMenu.addEventListener("change", function () { menu.open = !compactMenu.matches; });
    }
    function applySection(key) {
      activeSection = key;
      var title = doc.getElementById("pulse-page-title");
      if (title && sectionButtons[key]) title.textContent = sectionButtons[key].textContent.trim();
      if (menu && compactMenu?.matches && menu.open) {
        menu.open = false;
        var summaryEl = menu.querySelector && menu.querySelector("summary");
        if (summaryEl && typeof summaryEl.focus === "function") summaryEl.focus();
      }
      sentence.dataset.compact = key === "overview" ? "true" : "false";
      sectionKeys.forEach(function (item) {
        if (sectionPanels[item]) sectionPanels[item].hidden = item !== key;
        if (sectionButtons[item]) sectionButtons[item].setAttribute("aria-pressed", item === key ? "true" : "false");
      });
    }

    if (insightsFilter) insightsFilter.addEventListener("change", renderInsightsSection);

    function setZone(next) {
      zone = next;
      if (zoneButton) {
        if (zone === "utc") {
          var utc = doc.createElement("span");
          utc.setAttribute("dir", "ltr");
          utc.setAttribute("lang", "en");
          utc.textContent = "UTC";
          zoneButton.replaceChildren(utc);
        } else {
          zoneButton.textContent = "الدار البيضاء";
        }
        zoneButton.setAttribute("aria-pressed", zone === "casablanca" ? "true" : "false");
        zoneButton.setAttribute("aria-label", zone === "utc" ? "التوقيت الحالي UTC. بدّل إلى توقيت الدار البيضاء" : "التوقيت الحالي الدار البيضاء. بدّل إلى UTC");
      }
      if (currentView) {
        if (sentence.dataset.tone !== "blocked") {
          var savedAlert = alert.textContent;
          render(currentView);
          if (savedAlert) fillAlert(savedAlert);
          return;
        }
        showLoadFailure();
      }
    }

    function applyTheme(theme) {
      var rootEl = doc.documentElement;
      if (rootEl && rootEl.dataset) rootEl.dataset.theme = theme;
      if (themeButton) {
        themeButton.textContent = theme === "light" ? "فاتح" : "داكن";
        themeButton.setAttribute("aria-pressed", theme === "light" ? "true" : "false");
      }
    }

    function renderEvidence(view) {
      evidenceLog.replaceChildren.apply(evidenceLog, view.evidence.map(function (item) {
        var entry = doc.createElement("li");
        entry.className = "entry evidence-entry";
        entry.dataset.status = item.status;
        if (item.untimed) entry.dataset.untimed = "true";
        var indicator = makeIndicator(item.status);
        var heading = doc.createElement("h3");
        heading.textContent = item.heading;
        var state = doc.createElement("p");
        state.className = "state";
        state.textContent = item.stateLabel;
        var time = doc.createElement("p");
        time.className = "time";
        fillTime(time, item.time);
        entry.append(indicator, heading, state, time);
        if (item.note) entry.append(makeFactNote(item.note));
        return entry;
      }));
    }

    function render(view) {
      fillAlert("");
      sentence.textContent = view.sentence;
      sentence.dataset.tone = view.tone;
      doc.title = view.title;
      fillTime(measuredAt, view.measured);
      fillTime(startedAt, view.started);
      renderEvidence(view);
      readingsLog.replaceChildren.apply(readingsLog, view.readings.map(function (item) {
        var entry = doc.createElement("li");
        entry.className = "entry reading-entry";
        entry.dataset.status = item.status;
        var indicator = makeIndicator(item.status);
        var heading = doc.createElement("h3");
        fillHeading(heading, item);
        var value = doc.createElement("p");
        value.className = item.valueKind === "state" ? "state" : "value";
        value.textContent = item.value;
        entry.append(indicator, heading, value);
        if (item.note) entry.append(makeFactNote(item.note));
        return entry;
      }));
      currentView = view;
      renderMetrics(view);
      renderExtraSections();
      markArrived();
    }

    function showLoadFailure() {
      if (summaryPanel) summaryPanel.hidden = true;
      doc.title = "تعذر القراءة — مراقبة نبراس";
      sentence.dataset.tone = "blocked";
      if (!currentView) {
        sentence.textContent = "تعذر قراءة المؤشرات. لا تُستنتج السلامة.";
        return;
      }
      sentence.replaceChildren();
      var lead = doc.createElement("span");
      lead.textContent = "تعذر تحديث المؤشرات. لا تُعتبر الحالة سليمة الآن. الأرقام أدناه من آخر قراءة ناجحة في ";
      var stamp = doc.createElement("span");
      stamp.setAttribute("dir", "ltr");
      stamp.setAttribute("lang", "en");
      stamp.textContent = stampText(currentView.measured);
      var tail = doc.createElement("span");
      tail.textContent = " وليست تأكيدًا للحظة الحالية.";
      sentence.append(lead, stamp, tail);
      renderAbsoluteTimes();
    }

    function renderAbsoluteTimes() {
      fillTime(measuredAt, currentView.measured);
      fillTime(startedAt, currentView.started);
      renderEvidence(currentView);
      renderExtraSections();
    }

    function authFailed(response) {
      return !!response && (response.type === "opaqueredirect" || response.status === 401 || response.status === 403);
    }

    function clearReading() {
      stopped = true;
      serial += 1;
      hasLoaded = false;
      exporting = false;
      exportLink.removeAttribute("aria-disabled");
      openPriorities = {};
      stopAuto();
      cancelReads();
      doc.title = "مراقبة نبراس";
      currentView = null;
      resetSources();
      charts.clear();
      doc.querySelectorAll?.("[data-pulse-output]").forEach(function (node) { node.replaceChildren(); });
      if (incidentStatusFilter) incidentStatusFilter.value = "all";
      if (incidentDurationFilter) incidentDurationFilter.value = "all";
      if (incidentComponentFilter) incidentComponentFilter.value = "all";
      if (metricUptime) {
        metricUptime.removeAttribute("dir");
        metricUptime.removeAttribute("lang");
      }
      if (summaryPanel) summaryPanel.hidden = true;
      var clearList = [scale, doc.getElementById("issue-total"), doc.getElementById("summary-time"), doc.getElementById("external-state"),
        doc.getElementById("overview-heading"), doc.getElementById("database-state"), sentence, alert, readingsLog, evidenceLog, measuredAt, startedAt, prioritiesLog, storageGauge, serverLog, databaseLog, insightsLog, performanceLog, backupExtraLog, eventsLog, officesLog, incidentsLog, incidentsSummary, metricResponse, metricErrors, metricUptime, doc.getElementById("jobs-log"), doc.getElementById("storage-trend-log"), doc.getElementById("releases-log")];
      clearList.forEach(function (item) {
        if (item) item.replaceChildren();
      });
      renderIncidentComponentOptions();
    }

    function returnToLogin() {
      clearReading();
      location.assign("/monitor/login");
    }

    function readOptions(signal) {
      var request = {
        method: "GET",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: { Accept: "application/json" }
      };
      if (signal) request.signal = signal;
      return request;
    }

    async function loadExtra(source, mine, controller, historyRequest) {
      function superseded() {
        return stopped || mine !== serial || (historyRequest !== undefined && historyRequest !== historySerial);
      }
      var payload;
      try {
        var response = await fetchImpl(source.url, readOptions(phaseSignal(controller)));
        if (superseded()) return;
        if (authFailed(response)) return returnToLogin();
        var type = response.headers?.get?.("content-type") || "";
        if (response.ok && (!type || type.includes("json"))) payload = await response.json();
      } catch (error) {
        if (error?.name === "AbortError") return;
      }
      if (superseded()) return;
      var view = payload == null ? null : source.interpret(payload, referenceNow());
      views[source.key] = view;
      states[source.key] = !view || view.state === "unavailable" ? "unavailable" : "ok";
      source.render.forEach(function (renderSection) { renderSection(); });
      renderPulse(source.key);
      renderPrioritiesSection();
    }

    // The insights endpoint runs live PostgreSQL diagnostics, so it is loaded
    // only while the database section is open: on entering that section, and
    // on refresh cycles that find it still open. Hidden-section auto-refresh
    // never polls it. A missing or failed read stays an explicit unavailable
    // row in that section and never breaks the snapshot.
    async function loadInsights(cycle) {
      if (!insightsLog || stopped) return;
      insightsController?.abort();
      var myController = newController();
      insightsController = myController;
      var mine = ++insightsSerial;
      insightsCycle = cycle;
      if (!views.insights) {
        states.insights = "pending";
        renderInsightsSection();
      }
      var payload;
      try {
        var response = await fetchImpl("/monitor/insights", readOptions(phaseSignal(myController)));
        if (stopped || mine !== insightsSerial || cycle !== serial) return;
        if (authFailed(response)) return returnToLogin();
        var type = response.headers && response.headers.get ? (response.headers.get("content-type") || "") : "";
        if (response.ok && (!type || type.includes("json"))) payload = await response.json();
      } catch (error) {
        if (stopped || mine !== insightsSerial || cycle !== serial) return;
        if (error && error.name === "AbortError") return;
      } finally {
        if (myController && insightsController === myController) insightsController = null;
      }
      if (stopped || mine !== insightsSerial || cycle !== serial) return;
      var view = payload == null ? null : interpretInsights(payload);
      views.insights = view;
      states.insights = view ? "ok" : "unavailable";
      renderInsightsSection();
      renderPrioritiesSection();
    }

    var pulseWindow = doc.getElementById("pulse-window");
    var periods = [period, chartWindow, storageWindow, pulseWindow].filter(Boolean);
    var initialPeriodValue = (period && period.value) || (periods[0] && periods[0].value) || "60";
    periods.forEach(function (select) { select.value = initialPeriodValue; });

    function historySource() {
      var minutes = Number(periods[0]?.value || 60);
      if (!Number.isInteger(minutes) || minutes < 1 || minutes > 43200) minutes = 60;
      return {
        key: "history",
        url: minutes === 60 ? "/monitor/history?minutes=60" : "/monitor/history?minutes=" + minutes,
        interpret: function (payload, measuredAt) {
          var view = interpretHistory(payload, measuredAt);
          if (view) view.windowMs = minutes * 60000;
          return view;
        },
        render: [renderHistorySection]
      };
    }

    function supplementalSources() {
      return [
        { key: "details", url: "/monitor/details",
          interpret: interpretDetails,
          render: [renderServerSection, renderDatabaseSection, renderBackupSection, renderStorageTrend] },
        { key: "performance", url: "/monitor/performance",
          interpret: interpretPerformance,
          render: [renderPerformanceSection, renderOfficesSection] },
        { key: "offices", url: "/monitor/offices",
          interpret: interpretOffices,
          render: [renderOfficesSection, renderReleasesSection] },
        { key: "incidents", url: "/monitor/incidents",
          interpret: interpretIncidents,
          render: [renderIncidentsSection] },
        { key: "recovery", url: "/monitor/recovery",
          interpret: interpretRecovery,
          render: [renderBackupSection] },
        { key: "jobs", url: "/monitor/jobs",
          interpret: interpretJobs,
          render: [renderJobsSection] },
        { key: "releases", url: "/monitor/releases",
          interpret: interpretReleases,
          render: [renderReleasesSection] }
      ];
    }

    function reloadHistory() {
      historyController?.abort();
      historyController = newController();
      return loadExtra(historySource(), serial, historyController, ++historySerial);
    }

    function loadExtras(mine, controller, historyAtStart) {
      if (!extrasPresent) return Promise.resolve();
      var pending = supplementalSources().map(function (source) {
        return loadExtra(source, mine, controller);
      });
      // A period change while the snapshot was in flight already started its own request.
      if (historyAtStart === historySerial) pending.push(reloadHistory());
      return Promise.all(pending).then(function () {
        if (activeSection === "database" && mine === serial && !stopped && insightsCycle !== mine) {
          return loadInsights(mine);
        }
        return undefined;
      });
    }

    function refresh() {
      if (stopped) return Promise.resolve();
      var mine = ++serial;
      cancelReads();
      current = newController();
      var controller = current;
      var historyAtStart = historySerial;
      refreshButton.disabled = true;
      refreshButton.textContent = "جارٍ التحديث";
      main.setAttribute("aria-busy", "true");
      fillAlert("");
      if (!currentView) {
        sentence.textContent = "جارٍ قراءة المؤشرات.";
        sentence.dataset.tone = "loading";
      }
      return fetchImpl("/monitor/snapshot", readOptions(phaseSignal(controller))).then(function (response) {
        if (stopped || mine !== serial) return;
        if (authFailed(response)) {
          returnToLogin();
          return;
        }
        if (!response.ok) throw new Error("status");
        var type = response.headers && response.headers.get ? (response.headers.get("content-type") || "") : "";
        if (type && type.indexOf("json") === -1) throw new Error("type");
        return response.json().then(function (payload) {
          if (stopped || mine !== serial) return;
          var view = interpretSnapshot(payload, now());
          if (!view) throw new Error("shape");
          if (!hasLoaded) resetSources();
          hasLoaded = true;
          render(view);
          return loadExtras(mine, controller, historyAtStart);
        });
      }).catch(function (error) {
        if (stopped || mine !== serial) return;
        if (error && error.name === "AbortError") return;
        showLoadFailure();
      }).then(function () {
        if (mine !== serial) return;
        refreshButton.disabled = false;
        refreshButton.textContent = "تحديث";
        main.removeAttribute("aria-busy");
      });
    }

    function exportReading(event) {
      if (event && typeof event.preventDefault === "function") event.preventDefault();
      if (stopped || exporting) return Promise.resolve();
      exporting = true;
      exportLink.setAttribute("aria-disabled", "true");
      fillAlert("");
      return fetchImpl("/monitor/export", readOptions(phaseSignal(null))).then(function (response) {
        if (stopped) return;
        if (authFailed(response)) {
          returnToLogin();
          return;
        }
        var type = response.headers && response.headers.get ? (response.headers.get("content-type") || "") : "";
        if (!response.ok || type.indexOf("json") === -1) {
          fillAlert("تعذر تنزيل القراءة. المؤشرات على الشاشة لم تتغير. أعد المحاولة.");
          return;
        }
        return response.blob().then(function (blob) {
          if (stopped) return;
          var url = createObjectUrl(blob);
          var anchor = doc.createElement("a");
          anchor.href = url;
          anchor.download = "nibras-monitor.json";
          anchor.hidden = true;
          doc.body.append(anchor);
          anchor.click();
          anchor.remove();
          revokeObjectUrl(url);
        });
      }).catch(function () {
        if (stopped) return;
        fillAlert("تعذر تنزيل القراءة. المؤشرات على الشاشة لم تتغير. أعد المحاولة.");
      }).then(function () {
        exporting = false;
        exportLink.removeAttribute("aria-disabled");
      });
    }

    function logout() {
      if (stopped) return;
      var mine = ++serial;
      var interrupted = refreshButton.disabled || insightsController || states.history === "pending";
      stopped = true;
      stopAuto();
      cancelReads();
      logoutButton.disabled = true;
      var req = {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: { Accept: "application/json" }
      };
      var sig = phaseSignal(null);
      if (sig) req.signal = sig;
      var logoutFailureMessage = "تعذر إنهاء الجلسة. لم يتم الخروج. أعد المحاولة.";
      function recoverFromLogoutFailure(shouldRefresh) {
        if (mine !== serial) return;
        stopped = false;
        startAuto();
        logoutButton.disabled = false;
        fillAlert(logoutFailureMessage);
        if (!shouldRefresh) return undefined;
        return refresh().then(function () {
          if (!stopped) fillAlert(logoutFailureMessage);
        });
      }
      return fetchImpl("/monitor/logout", req).then(function (response) {
        if (mine !== serial) return;
        if (response.status === 204 || response.status === 401) {
          returnToLogin();
          return;
        }
        return recoverFromLogoutFailure(interrupted || response.status !== 403);
      }).catch(function () {
        return recoverFromLogoutFailure(true);
      });
    }

    periods.forEach(function (select) {
      select.addEventListener("change", function () {
        if (stopped) return;
        periods.forEach(function (other) { other.value = select.value; });
        if (!currentView) return;
        views.history = null;
        states.history = "pending";
        renderHistorySection();
        renderPulse("history");
        return reloadHistory();
      });
    });
    if (charts.metric) charts.metric.addEventListener("change", function () {
      if (currentView) charts.renderChart(views.history, states.history);
    });
    refreshButton.addEventListener("click", function () {
      startAuto();
      return refresh();
    });
    exportLink.addEventListener("click", exportReading);
    logoutButton.addEventListener("click", logout);
    autoBox.addEventListener("change", function () {
      if (autoBox.checked) {
        startAuto();
        return refresh();
      }
      stopAuto();
      if (currentView) renderAbsoluteTimes();
      return undefined;
    });
    doc.addEventListener("visibilitychange", function () {
      if (isHidden()) {
        stopAuto();
        return;
      }
      if (autoBox.checked && !stopped) {
        startAuto();
        return refresh();
      }
    });

    if (themeButton) {
      themeButton.addEventListener("click", function () {
        var rootEl = doc.documentElement;
        var isLight = !!(rootEl && rootEl.dataset && rootEl.dataset.theme === "light");
        applyTheme(isLight ? "dark" : "light");
      });
    }
    if (zoneButton) {
      zoneButton.addEventListener("click", function () {
        setZone(zone === "casablanca" ? "utc" : "casablanca");
      });
    }
    if (filterIssues) {
      filterIssues.addEventListener("click", function () {
        onlyIssues = true;
        renderPrioritiesSection();
      });
    }
    if (filterAll) {
      filterAll.addEventListener("click", function () {
        onlyIssues = false;
        renderPrioritiesSection();
      });
    }
    if (jobsFilterIssues) jobsFilterIssues.addEventListener("click", function () {
      jobsIssuesOnly = true;
      renderJobsSection();
      renderPulse("jobs");
    });
    if (jobsFilterAll) jobsFilterAll.addEventListener("click", function () {
      jobsIssuesOnly = false;
      renderJobsSection();
      renderPulse("jobs");
    });
    if (officeFilterIssues) {
      officeFilterIssues.addEventListener("click", function () {
        officeIssuesOnly = true;
        renderOfficesSection();
        renderPulse("offices");
      });
    }
    if (officeFilterAll) {
      officeFilterAll.addEventListener("click", function () {
        officeIssuesOnly = false;
        renderOfficesSection();
        renderPulse("offices");
      });
    }
    [incidentStatusFilter, incidentComponentFilter, incidentDurationFilter].forEach(function (select) {
      if (!select) return;
      select.addEventListener("change", function () { renderIncidentsSection(); renderPulse("incidents"); });
    });
    sectionKeys.forEach(function (key) {
      var button = sectionButtons[key];
      if (button) {
        button.addEventListener("click", function () {
          var entering = activeSection !== key;
          applySection(key);
          if (key === "database" && entering) return loadInsights(serial);
          return undefined;
        });
      }
    });

    if (doc.defaultView && doc.defaultView.addEventListener) {
      doc.defaultView.addEventListener("pagehide", clearReading);
      doc.defaultView.addEventListener("pageshow", function (event) {
        if (event.persisted) location.reload();
      });
    }
    applyTheme("dark");
    setZone("utc");
    applySection(activeSection);
    startAuto();
    return refresh();
  }

  globalThis.NibrasMonitorDashboard = {
    interpretSnapshot: interpretSnapshot,
    interpretDetails: interpretDetails,
    interpretPerformance: interpretPerformance,
    interpretHistory: interpretHistory,
    interpretOffices: interpretOffices,
    interpretIncidents: interpretIncidents,
    interpretRecovery: interpretRecovery,
    interpretJobs: interpretJobs,
    interpretInsights: interpretInsights,
    interpretReleases: interpretReleases,
    buildStorageTrendRows: buildStorageTrendRows,
    buildReleaseRows: buildReleaseRows,
    buildChartSummary: buildChartSummary,
    buildJobRows: buildJobRows,
    buildPriorities: buildPriorities,
    buildServerRows: buildServerRows,
    buildDatabaseRows: buildDatabaseRows,
    buildInsightsRows: buildInsightsRows,
    buildPerformanceRows: buildPerformanceRows,
    buildBackupExtraRows: buildBackupExtraRows,
    buildEventsRows: buildEventsRows,
    buildOfficeRows: buildOfficeRows,
    buildIncidentRows: buildIncidentRows,
    formatBytes: formatBytes,
    formatApproxMs: formatApproxMs,
    bind: bind
  };

  if (typeof document !== "undefined" && document.getElementById && document.getElementById("status-sentence")) {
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
