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

  function casablancaClock(date) {
    try {
      return new Intl.DateTimeFormat("en-GB", {
        timeZone: "Africa/Casablanca",
        year: "numeric",
        month: "2-digit",
        day: "2-digit",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hourCycle: "h23"
      }).format(date);
    } catch (error) {
      return "";
    }
  }

  function countPhrase(count, forms) {
    if (count === 1) return forms.one;
    if (count === 2) return forms.two;
    var mod = count % 100;
    if (mod >= 3 && mod <= 10) return count + " " + forms.few;
    if (mod === 0) return count + " " + forms.hundred;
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

    return {
      tone: tone,
      title: tone === "outage" ? "عطل — مراقبة نبراس" : tone === "attention" ? "تنبيه — مراقبة نبراس" : "مراقبة نبراس",
      sentence: parts.join(" "),
      measured: timeParts(measuredAt, now),
      started: timeParts(startedAt, now),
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
          value: response.value === null ? "غير مقاس" : formatDecimal(response.value) + " مللي ثانية",
          note: response.value === null ? "لم يُرجع الفحص مدة." : "مدة فحص قاعدة البيانات، لا زمن فتح الصفحة."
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
    if (!sentence || !alert || !refreshButton || !autoBox || !exportLink || !logoutButton || !evidenceLog || !readingsLog || !measuredAt || !startedAt || !main || !doc.body) {
      return Promise.resolve();
    }

    var fetchImpl = options.fetch;
    var location = options.location;
    var now = options.now || function () { return new Date(); };
    var schedule = options.schedule || function (fn, ms) { return setInterval(fn, ms); };
    var cancelSchedule = options.cancelSchedule || function (id) { clearInterval(id); };
    var createObjectUrl = options.createObjectUrl || function (blob) { return URL.createObjectURL(blob); };
    var revokeObjectUrl = options.revokeObjectUrl || function (url) { URL.revokeObjectURL(url); };
    var motion = options.motion !== false;
    var timer = 0;
    var serial = 0;
    var stopped = false;
    var hasRead = false;
    var lastUtc = "";
    var current = null;

    function isHidden() {
      return doc.visibilityState === "hidden";
    }

    function stopAuto() {
      if (!timer) return;
      cancelSchedule(timer);
      timer = 0;
    }

    function startAuto() {
      stopAuto();
      if (!autoBox.checked || isHidden()) return;
      timer = schedule(function () { refresh(); }, 60000);
    }

    function beginRequest() {
      if (current && typeof current.abort === "function") current.abort();
      if (typeof AbortController !== "function") return null;
      current = new AbortController();
      if (typeof AbortSignal !== "undefined" && AbortSignal.any && AbortSignal.timeout) {
        return AbortSignal.any([current.signal, AbortSignal.timeout(15000)]);
      }
      return current.signal;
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
      var utc = doc.createElement("span");
      utc.textContent = parts.utc;
      utc.setAttribute("dir", "ltr");
      utc.setAttribute("lang", "en");
      node.append(utc);
      if (parts.casablancaClock) {
        var line = doc.createElement("span");
        var clock = doc.createElement("span");
        clock.textContent = parts.casablancaClock;
        clock.setAttribute("dir", "ltr");
        clock.setAttribute("lang", "en");
        var label = doc.createElement("span");
        label.textContent = " بتوقيت الدار البيضاء";
        line.append(clock, label);
        node.append(line);
      }
      var relative = doc.createElement("span");
      relative.textContent = parts.relative;
      node.append(relative);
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

    function render(view) {
      fillAlert("");
      sentence.textContent = view.sentence;
      sentence.dataset.tone = view.tone;
      doc.title = view.title;
      fillTime(measuredAt, view.measured);
      fillTime(startedAt, view.started);
      lastUtc = view.measured.utc;
      evidenceLog.replaceChildren.apply(evidenceLog, view.evidence.map(function (item) {
        var entry = doc.createElement("li");
        entry.className = "entry";
        entry.dataset.status = item.status;
        if (item.untimed) entry.dataset.untimed = "true";
        var heading = doc.createElement("h3");
        heading.textContent = item.heading;
        var state = doc.createElement("p");
        state.className = "state";
        state.textContent = item.stateLabel;
        var time = doc.createElement("p");
        time.className = "time";
        fillTime(time, item.time);
        var note = doc.createElement("p");
        note.className = "note";
        note.textContent = item.note;
        entry.append(heading, state, time, note);
        return entry;
      }));
      readingsLog.replaceChildren.apply(readingsLog, view.readings.map(function (item) {
        var entry = doc.createElement("li");
        entry.className = "entry";
        if (item.status !== "plain") entry.dataset.status = item.status;
        var heading = doc.createElement("h3");
        fillHeading(heading, item);
        var value = doc.createElement("p");
        value.className = item.valueKind === "state" ? "state" : "value";
        value.textContent = item.value;
        var note = doc.createElement("p");
        note.className = "note";
        note.textContent = item.note;
        entry.append(heading, value, note);
        return entry;
      }));
      hasRead = true;
      markArrived();
    }

    function showLoadFailure() {
      doc.title = "تعذر القراءة — مراقبة نبراس";
      sentence.dataset.tone = "blocked";
      if (!hasRead) {
        sentence.textContent = "تعذر قراءة المؤشرات. لا تُستنتج السلامة.";
        return;
      }
      sentence.replaceChildren();
      var lead = doc.createElement("span");
      lead.textContent = "تعذر تحديث المؤشرات. لا تُعتبر الحالة سليمة الآن. الأرقام أدناه من آخر قراءة ناجحة في ";
      var stamp = doc.createElement("span");
      stamp.setAttribute("dir", "ltr");
      stamp.setAttribute("lang", "en");
      stamp.textContent = lastUtc;
      var tail = doc.createElement("span");
      tail.textContent = " وليست تأكيدًا للحظة الحالية.";
      sentence.append(lead, stamp, tail);
    }

    function authFailed(response) {
      return !!response && (response.type === "opaqueredirect" || response.status === 401 || response.status === 403);
    }

    function clearReading() {
      stopped = true;
      stopAuto();
      if (current) current.abort();
      doc.title = "مراقبة نبراس";
      [sentence, alert, readingsLog, evidenceLog, measuredAt, startedAt].forEach(function (item) {
        item.replaceChildren();
      });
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

    function refresh() {
      if (stopped) return Promise.resolve();
      var mine = ++serial;
      var signal = beginRequest();
      refreshButton.disabled = true;
      refreshButton.textContent = "جارٍ التحديث";
      main.setAttribute("aria-busy", "true");
      fillAlert("");
      if (!hasRead) {
        sentence.textContent = "جارٍ قراءة المؤشرات.";
        sentence.dataset.tone = "loading";
      }
      return fetchImpl("/monitor/snapshot", readOptions(signal)).then(function (response) {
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
          render(view);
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
      fillAlert("");
      return fetchImpl("/monitor/export", readOptions(null)).then(function (response) {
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
        fillAlert("تعذر تنزيل القراءة. المؤشرات على الشاشة لم تتغير. أعد المحاولة.");
      });
    }

    function logout() {
      stopped = true;
      stopAuto();
      if (current && typeof current.abort === "function") current.abort();
      logoutButton.disabled = true;
      return fetchImpl("/monitor/logout", {
        method: "POST",
        credentials: "same-origin",
        cache: "no-store",
        redirect: "manual",
        headers: { Accept: "application/json" }
      }).then(function (response) {
        if (response.status === 204 || response.status === 401) {
          returnToLogin();
          return;
        }
        stopped = false;
        startAuto();
        logoutButton.disabled = false;
        fillAlert("تعذر إنهاء الجلسة. لم يتم الخروج. أعد المحاولة.");
      }).catch(function () {
        stopped = false;
        startAuto();
        logoutButton.disabled = false;
        fillAlert("تعذر إنهاء الجلسة. لم يتم الخروج. أعد المحاولة.");
      });
    }

    refreshButton.addEventListener("click", function () { return refresh(); });
    exportLink.addEventListener("click", exportReading);
    logoutButton.addEventListener("click", logout);
    autoBox.addEventListener("change", function () {
      if (autoBox.checked) startAuto();
      else stopAuto();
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

    if (doc.defaultView && doc.defaultView.addEventListener) {
      doc.defaultView.addEventListener("pagehide", clearReading);
      doc.defaultView.addEventListener("pageshow", function (event) {
        if (event.persisted) location.reload();
      });
    }
    startAuto();
    return refresh();
  }

  globalThis.NibrasMonitorDashboard = {
    interpretSnapshot: interpretSnapshot,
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
