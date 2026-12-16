"use strict";

// Pulse recovery visualizations: backup evidence chain, release timeline and
// office version distribution, independent incident totals and coverage.
// Rendering is native DOM only: elements are built with createElement /
// createElementNS and every proportion is expressed as SVG geometry.

(function () {
  var SVG_NS = ["http:", "//www.w3.org/2000/svg"].join("");

  var PATHS = {
    server: "M4 4h16v6H4zM4 14h16v6H4zM7 7h.1M7 17h.1",
    cloud: "M6 18h12a4.5 4.5 0 0 0 .2-9 6.5 6.5 0 0 0-12.5 1A4 4 0 0 0 6 18z",
    restore: "M3 11a9 9 0 1 1 2 7M3 5v6h6m3-3v5l3 2",
    clock: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 7v5l3 2",
    check: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M8 12l3 3 5-6",
    warn: "M12 3 2 21h20ZM12 9v5m0 3v.2",
    unknown: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M8 12h8",
    failed: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M9 9l6 6m0-6-6 6",
    left: "M20 12H4m6-6-6 6 6 6"
  };

  var SECOND = { one: "ثانية", two: "ثانيتين", few: "ثوانٍ", many: "ثانية", hundred: "ثانية" };
  var MINUTE = { one: "دقيقة", two: "دقيقتين", few: "دقائق", many: "دقيقة", hundred: "دقيقة" };
  var HOUR = { one: "ساعة", two: "ساعتين", few: "ساعات", many: "ساعة", hundred: "ساعة" };
  var DAY = { one: "يوم", two: "يومان", few: "أيام", many: "يومًا", hundred: "يوم" };
  var OLDER_EVENT = { one: "حدث أقدم", two: "حدثان أقدم", few: "أحداث أقدم", many: "حدثًا أقدم", hundred: "حدث أقدم" };
  var OPEN_INCIDENT = { one: "حادثة جارية", two: "حادثتان جاريتان", few: "حوادث جارية", many: "حادثة جارية", hundred: "حادثة جارية" };

  var RELEASE_OUTCOME_TEXT = {
    healthy: "تأكدت الوجهة الجديدة",
    restored: "عادت الصورة السابقة",
    "recovery-required": "الحالة غير مؤكدة وتحتاج مراجعة"
  };

  var INCIDENT_COMPONENT_LABELS = {
    "backup-local": "النسخة المحلية", "backup-external": "النسخة الخارجية",
    "backup-job": "مهمة النسخ", "backup-schedule": "موعد النسخ",
    "backup-overrun": "مدة النسخ", "backup-age": "عمر النسخة الخارجية", disk: "مساحة القرص",
    service: "الخدمة", database: "قاعدة البيانات", storage: "التخزين",
    process: "العملية", backup: "النسخ الاحتياطي", external: "الفحص الخارجي", office: "المكاتب"
  };

  var BACKUP_STAGES = [
    { key: "local", name: "نسخة محلية", icon: "server" },
    { key: "external", name: "نسخة خارجية", icon: "cloud" },
    { key: "restore", name: "اختبار الاستعادة", icon: "restore" }
  ];

  function docOf(data) {
    if (data && data.document) return data.document;
    if (typeof document !== "undefined") return document;
    return null;
  }

  function el(doc, tag, cls, text) {
    var node = doc.createElement(tag);
    if (cls) node.className = cls;
    if (text !== null && text !== undefined) node.textContent = text;
    return node;
  }

  function svgEl(doc, tag, attrs, cls) {
    var node = null;
    if (typeof doc.createElementNS === "function") {
      var ns = SVG_NS;
      var brand = null;
      try {
        brand = typeof doc.getElementById === "function" ? doc.getElementById("brand-mark") : null;
      } catch (error) {
        brand = null;
      }
      if (brand && brand.namespaceURI) ns = brand.namespaceURI;
      node = doc.createElementNS(ns, tag);
    } else {
      node = doc.createElement(tag);
    }
    if (cls) node.setAttribute("class", cls);
    if (attrs) {
      Object.keys(attrs).forEach(function (key) {
        node.setAttribute(key, String(attrs[key]));
      });
    }
    return node;
  }

  function icon(doc, name, cls) {
    var svg = svgEl(doc, "svg", {
      viewBox: "0 0 24 24", fill: "none", stroke: "currentColor",
      "stroke-width": "1.8", "stroke-linecap": "round", "stroke-linejoin": "round",
      "aria-hidden": "true", focusable: "false"
    }, cls ? "pb-icon " + cls : "pb-icon");
    svg.append(svgEl(doc, "path", { d: PATHS[name] || PATHS.unknown }));
    return svg;
  }

  function toneIcon(doc, tone) {
    if (tone === "ok") return "check";
    if (tone === "failed") return "failed";
    return tone === "stale" ? "warn" : "unknown";
  }

  function countPhrase(count, forms) {
    if (count === 1) return forms.one;
    if (count === 2) return forms.two;
    var mod = count % 100;
    if (mod >= 3 && mod <= 10) return fmtInt(count) + " " + forms.few;
    if (mod === 0 || mod === 1 || mod === 2) return fmtInt(count) + " " + forms.hundred;
    return fmtInt(count) + " " + forms.many;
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

  function formatBytes(value) {
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0) return "غير متوفر";
    var units = ["بايت", "كيلوبايت", "ميغابايت", "غيغابايت", "تيرابايت"];
    var size = value;
    var unit = 0;
    while (size >= 1024 && unit < units.length - 1) {
      size = size / 1024;
      unit += 1;
    }
    var rounded = Math.round(size * 10) / 10;
    if (Object.is(rounded, -0)) rounded = 0;
    var text = rounded.toFixed(1);
    if (text.slice(-2) === ".0") text = text.slice(0, -2);
    return text + " " + units[unit];
  }

  function formatPercent(value) {
    var rounded = Math.round(value * 10) / 10;
    if (Object.is(rounded, -0)) rounded = 0;
    var text = rounded.toFixed(1);
    if (text.slice(-2) === ".0") text = text.slice(0, -2);
    return text + "٪";
  }

  function fmtInt(value) {
    if (typeof value !== "number" || !Number.isFinite(value)) return String(value);
    return Math.round(value).toLocaleString("en-US");
  }

  function stampOf(data, parts) {
    if (!parts) return "";
    if (data && typeof data.stamp === "function") {
      try {
        var text = data.stamp(parts);
        if (typeof text === "string" && text) return text;
      } catch (error) {
        // Fall through to the raw UTC parts below.
      }
    }
    return parts.utc || parts.casablancaClock || "";
  }

  function relativeOf(data, parts) {
    if (!parts) return "";
    if (data && typeof data.relative === "function") {
      try {
        return data.relative(parts) || "";
      } catch (error) {
        return "";
      }
    }
    return parts.relative || "";
  }

  function stampNode(doc, data, parts, customText) {
    var text = customText !== undefined && customText !== null ? customText : stampOf(data, parts);
    var bdi = el(doc, "bdi", null, text);
    if (data.zone === "utc" || /^\d{2}\/\d{2} · \d{2}:\d{2}$/.test(text)) bdi.setAttribute("dir", "ltr");
    if (data.zone === "utc") bdi.setAttribute("lang", "en");
    return bdi;
  }

  function shortClock(parts, fullText) {
    var match = String(fullText || "").match(/(\d{1,2}:\d{2})/);
    if (match) return match[1];
    if (parts && parts.utc) {
      match = parts.utc.match(/(\d{2}:\d{2})/);
      if (match) return match[1];
    }
    return fullText || "";
  }

  function shortDateTime(parts, fullText) {
    var time = shortClock(parts, fullText);
    var date = "";
    if (parts && parts.utc && fullText && fullText.indexOf(parts.utc) === 0 && parts.utc.length >= 10) {
      date = parts.utc.slice(8, 10) + "/" + parts.utc.slice(5, 7);
    } else if (parts && parts.casablancaClock) {
      var match = parts.casablancaClock.match(/^(\d{2}\/\d{2})\//);
      if (match) date = match[1];
    }
    if (date && time && time !== fullText) return date + " · " + time;
    return fullText || "";
  }

  function stateWord(state) {
    return state === "pending" ? "بانتظار القراءة" : "غير متوفر";
  }

  function isCount(value) {
    return typeof value === "number" && Number.isFinite(value) && value >= 0;
  }

  function tagEl(doc, tone, label) {
    var tag = el(doc, "span", "pb-tag", null);
    tag.dataset.tone = tone;
    tag.append(icon(doc, toneIcon(doc, tone)), el(doc, "span", null, label));
    return tag;
  }

  function headEl(doc, title, sub, tag, tagTone, tagLabel) {
    var head = el(doc, "div", "pb-head");
    var text = el(doc, "div", "pb-head-text");
    text.append(el(doc, "h3", "pb-title", title));
    if (sub) text.append(el(doc, "p", "pb-sub", sub));
    head.append(text);
    if (tag) head.append(tagEl(doc, tagTone, tagLabel));
    return head;
  }

  function emptyBox(doc, tone, title, text) {
    var box = el(doc, "div", "pb-empty");
    box.dataset.tone = tone;
    box.append(icon(doc, toneIcon(doc, tone)));
    if (title) box.append(el(doc, "span", "pb-empty-title", title));
    if (text) box.append(el(doc, "p", "pb-empty-text", text));
    return box;
  }

  function statEl(doc, label, value, tone) {
    var stat = el(doc, "div", "pb-stat");
    var strong = el(doc, "strong", "pb-stat-value", null);
    if (tone) strong.dataset.tone = tone;
    if (typeof value === "string") strong.textContent = value;
    else if (value) strong.append(value);
    stat.append(el(doc, "span", "pb-stat-label", label), strong);
    return stat;
  }

  function ltrSpan(doc, text) {
    var span = el(doc, "span", "pb-ltr", text);
    span.setAttribute("dir", "ltr");
    span.setAttribute("lang", "en");
    return span;
  }

  // ----- Backup chain -------------------------------------------------------

  function evidenceOf(view, key) {
    if (!view || !Array.isArray(view.evidence)) return null;
    for (var i = 0; i < view.evidence.length; i += 1) {
      if (view.evidence[i] && view.evidence[i].key === key) return view.evidence[i];
    }
    return null;
  }

  function stageInfo(item) {
    if (!item) return { tone: "unknown", stateLabel: "لا دليل", value: "لا دليل", item: null };
    var tone = item.status;
    if (tone === "ok" && (item.hasTime === false || item.untimed)) tone = "stale";
    if (tone !== "ok" && tone !== "failed" && tone !== "stale") tone = "unknown";
    var stateLabel = tone === "ok" ? "سليم"
      : tone === "failed" ? "فشل"
      : tone === "stale" ? "قديم"
      : "لا دليل";
    if (tone === "stale" && item.status === "ok") stateLabel = "مسجّلة دون وقت قياس";
    return { tone: tone, stateLabel: stateLabel, item: item };
  }

  function backupOverall(view) {
    var rank = { ok: 0, unknown: 1, stale: 2, failed: 3 };
    var worst = "ok";
    BACKUP_STAGES.forEach(function (stage) {
      var info = stageInfo(evidenceOf(view, stage.key));
      if (rank[info.tone] > rank[worst]) worst = info.tone;
    });
    var labels = {
      ok: "الأدلة الثلاثة سليمة",
      failed: "فشل موثّق في أحد الأدلة",
      stale: "دليل قديم أو دون وقت قياس",
      unknown: "لا دليل كافٍ بعد"
    };
    if (!view) return { tone: "unknown", label: "بانتظار القراءة" };
    return { tone: worst, label: labels[worst] };
  }

  function backupSteps(doc, data, compact) {
    var steps = el(doc, "div", "pb-steps");
    BACKUP_STAGES.forEach(function (stage) {
      var item = evidenceOf(data.view, stage.key);
      var info = stageInfo(item);
      var step = el(doc, "div", "pb-step");
      step.dataset.tone = info.tone;
      var symbol = el(doc, "div", "pb-symbol");
      symbol.append(icon(doc, stage.icon));
      var valueText;
      var stateText = "";
      var hasTimestamp = false;
      if (item && item.time && info.tone !== "unknown") {
        var full = stampOf(data, item.time);
        valueText = compact ? shortDateTime(item.time, full) : full;
        hasTimestamp = true;
        stateText = info.stateLabel;
        var rel = relativeOf(data, item.time);
        if (!compact && rel) stateText += " · " + rel;
      } else if (item && item.status === "ok" && !item.time) {
        valueText = "دون وقت قياس";
        stateText = "مسجّلة دون وقت قياس";
      } else {
        valueText = info.stateLabel;
      }
      var valueEl = el(doc, "span", "pb-step-value", null);
      if (hasTimestamp) {
        valueEl.append(compact ? stampNode(doc, data, item.time, valueText) : stampNode(doc, data, item.time));
      } else {
        valueEl.textContent = valueText;
      }
      step.append(
        symbol,
        el(doc, "span", "pb-step-name", stage.name),
        valueEl
      );
      if (stateText) step.append(el(doc, "span", "pb-step-state", stateText));
      steps.append(step);
    });
    return steps;
  }

  function nextBackupNode(doc, data, compact) {
    var wrap = el(doc, "div", "pb-next");
    wrap.append(icon(doc, "clock"));
    wrap.append(el(doc, "span", "pb-next-label", compact ? "بداية نافذة النسخ" : "النسخ التالي"));
    var recovery = data.recovery;
    if (recovery && recovery.nextWindowStart) {
      var startFull = stampOf(data, recovery.nextWindowStart);
      var startText = compact ? shortDateTime(recovery.nextWindowStart, startFull) : startFull;
      var valueEl = el(doc, "span", "pb-next-value", null);
      valueEl.append(stampNode(doc, data, recovery.nextWindowStart, startText));
      if (!compact && recovery.nextWindowEnd && recovery.nextWindowStart.utc !== recovery.nextWindowEnd.utc) {
        valueEl.append(" · حتى ", stampNode(doc, data, recovery.nextWindowEnd));
      }
      wrap.append(valueEl);
      if (!compact) {
        wrap.append(el(doc, "span", "pb-next-note", "الموعد الفعلي داخل هذه النافذة بحسب إعداد الخادم."));
      }
    } else if (data.recoveryState === "pending") {
      wrap.append(el(doc, "span", "pb-next-value", "بانتظار قراءة النسخ والاستعادة"));
    } else {
      wrap.append(el(doc, "span", "pb-next-value", "الموعد غير متوفر في هذه القراءة"));
      if (!compact) {
        wrap.append(el(doc, "span", "pb-next-note", "لا يُستنتج موعد من غياب هذه القراءة."));
      }
    }
    return wrap;
  }

  function backupFacts(doc, data) {
    var recovery = data.recovery || null;
    var details = data.details || null;
    function pick(field) {
      if (recovery && recovery[field] !== null && recovery[field] !== undefined) return recovery[field];
      return details ? details[field] : null;
    }
    var stats = el(doc, "div", "pb-stats");
    var size = pick("backupSizeBytes");
    if (isCount(size)) stats.append(statEl(doc, "حجم آخر نسخة موثّقة", formatBytes(size), null));
    var duration = pick("backupDurationSeconds");
    if (typeof duration === "number" && Number.isFinite(duration) && duration >= 0) {
      stats.append(statEl(doc, "مدة آخر نسخ موثّق", formatDurationSeconds(duration), null));
    }
    if (recovery && isCount(recovery.retentionDays)) {
      stats.append(statEl(doc, "الاحتفاظ بالنسخ", countPhrase(recovery.retentionDays, DAY), null));
    }
    return stats.children.length ? stats : null;
  }

  function backupNoteLine(doc, data) {
    var recovery = data.recovery;
    if (!recovery) return null;
    var segments = [];
    var tone = null;
    if (typeof recovery.dataAgeSeconds === "number" && Number.isFinite(recovery.dataAgeSeconds) && recovery.dataAgeSeconds >= 0) {
      var basis = recovery.dataAgeBasis === "snapshot"
        ? " من وقت لقطة النسخة."
        : recovery.dataAgeBasis === "backup-started-estimate"
          ? " تقدير محافظ من بدء النسخ."
          : "";
      var text = "عمر بيانات آخر نسخة خارجية: " + formatDurationSeconds(recovery.dataAgeSeconds) + "." + basis;
      if (typeof recovery.rpoTargetHours === "number" && Number.isFinite(recovery.rpoTargetHours) && recovery.rpoTargetHours >= 0) {
        text += " هدف RPO المعرّف " + recovery.rpoTargetHours + " ساعة";
        if (recovery.rpoExceeded === true) {
          text += " — تجاوزته القراءة الحالية.";
          tone = "stale";
        } else if (recovery.rpoExceeded === false) {
          text += " — لم تتجاوزه القراءة الحالية.";
        } else {
          text += ".";
        }
      }
      segments.push([text]);
    }
    if (recovery.drill) {
      var drill = recovery.drill;
      var drillNodes = ["آخر تمرين استعادة "];
      if (drill.measured) drillNodes.push(stampNode(doc, data, drill.measured));
      else drillNodes.push("غير مؤرخ");
      var drillSummary = ": فقد بيانات محتمل " + formatDurationSeconds(drill.rpoSeconds)
        + " وزمن عودة عمل " + formatDurationSeconds(drill.rtoSeconds) + ".";
      if (drill.rpoMet === false || drill.rtoMet === false) {
        drillSummary += " هدف غير محقق في التمرين.";
        tone = "stale";
      } else if (drill.rpoMet === true && drill.rtoMet === true) {
        drillSummary += " الهدفان المعرّفان محققان في التمرين.";
      }
      drillNodes.push(drillSummary);
      segments.push(drillNodes);
    }
    if (!segments.length) return null;
    var line = el(doc, "p", "pb-note-line", null);
    segments.forEach(function (seg, index) {
      if (index > 0) line.append(" ");
      seg.forEach(function (part) { line.append(part); });
    });
    if (tone) line.dataset.tone = tone;
    return line;
  }

  function renderBackup(doc, data, host, mini) {
    var overall = backupOverall(data.view);
    var panel = el(doc, "section", mini ? "pb-root pb-panel pb-panel-mini" : "pb-root pb-panel");
    panel.append(headEl(
      doc,
      "النسخ والاستعادة",
      mini ? null : "ثلاثة أدلة مستقلة، كلٌّ منها بحسب وقته.",
      true, overall.tone, overall.label
    ));
    panel.append(backupSteps(doc, data, mini));
    if (overall.tone === "unknown" && BACKUP_STAGES.every(stage => stageInfo(evidenceOf(data.view, stage.key)).tone === "unknown")) {
      panel.append(el(doc, "p", "pb-note-line", "تحقّق من مجلد الأدلة وصلاحيات القراءة. غياب الأدلة لا يثبت فشل النسخ."));
    }
    panel.append(nextBackupNode(doc, data, mini));
    if (!mini) {
      var facts = backupFacts(doc, data);
      if (facts) panel.append(facts);
      var note = backupNoteLine(doc, data);
      if (note) panel.append(note);
    } else {
      var button = el(doc, "button", "pb-jump", null);
      button.setAttribute("type", "button");
      button.setAttribute("aria-label", "تفاصيل النسخ والاستعادة");
      button.append(el(doc, "span", null, "التفاصيل"), icon(doc, "left"));
      if (typeof button.addEventListener === "function") {
        button.addEventListener("click", function () {
          if (data && typeof data.go === "function") {
            try { data.go("backup"); } catch (error) { /* navigation is owned by the caller */ }
          }
        });
      }
      panel.append(button);
    }
    host.replaceChildren(panel);
  }

  // ----- Donut (shared by releases and incidents) ----------------------------

  function donutEl(doc, parts, centerCaption, ariaLabel) {
    var items = parts.filter(function (part) {
      return typeof part.value === "number" && Number.isFinite(part.value) && part.value > 0;
    });
    if (!items.length) return null;
    var total = items.reduce(function (sum, part) { return sum + part.value; }, 0);
    if (!(total > 0)) return null;

    var wrap = el(doc, "div", "pb-donutwrap");
    var holder = el(doc, "div", "pb-donut");
    var svg = svgEl(doc, "svg", { viewBox: "0 0 120 120", role: "img", "aria-label": ariaLabel || "" });
    svg.append(svgEl(doc, "circle", {
      cx: "60", cy: "60", r: "47", fill: "none", "stroke-width": "18"
    }, "pb-donut-track"));
    var group = svgEl(doc, "g", { transform: "rotate(-90 60 60)" });
    var start = 0;
    items.forEach(function (part) {
      var share = part.value / total * 100;
      var gap = items.length > 1 ? 0.7 : 0;
      var length = share > 0 ? Math.max(0.6, share - gap) : 0;
      group.append(svgEl(doc, "circle", {
        cx: "60", cy: "60", r: "47", fill: "none", "stroke-width": "18",
        pathLength: "100",
        "stroke-dasharray": length.toFixed(3) + " 100",
        "stroke-dashoffset": String(-start),
        "aria-hidden": "true"
      }, "pb-seg-" + part.tone));
      start += share;
    });
    svg.append(group);
    var number = svgEl(doc, "text", { x: "60", y: centerCaption ? "64" : "68", "text-anchor": "middle" }, "pb-donut-num");
    number.textContent = fmtInt(total);
    svg.append(number);
    if (centerCaption) {
      var caption = svgEl(doc, "text", { x: "60", y: "82", "text-anchor": "middle" }, "pb-donut-cap");
      caption.textContent = centerCaption;
      svg.append(caption);
    }
    holder.append(svg);

    var legend = el(doc, "ul", "pb-legend");
    items.forEach(function (part) {
      var row = el(doc, "li", "pb-legend-item");
      var swatch = el(doc, "span", "pb-sw pb-c-" + part.tone);
      swatch.setAttribute("aria-hidden", "true");
      var value = el(doc, "bdi", "pb-legend-value", fmtInt(part.value));
      row.append(swatch, el(doc, "span", "pb-legend-label", part.label), value);
      legend.append(row);
    });
    wrap.append(holder, legend);
    return wrap;
  }

  // ----- Releases -------------------------------------------------------------

  function releaseOutcomeTone(outcome) {
    if (outcome === "recovery-required") return "failed";
    if (outcome === "restored") return "stale";
    if (outcome === "healthy") return "ok";
    return "unknown";
  }

  function renderReleases(doc, data, host) {
    var releases = data.releases || null;
    var offices = data.offices || null;
    var panel = el(doc, "section", "pb-root pb-panel");

    var tagTone = "unknown";
    var tagLabel = stateWord(data.releasesState) === "بانتظار القراءة" ? "بانتظار القراءة" : "غير متوفر";
    if (releases) {
      var eventsList = Array.isArray(releases.events) ? releases.events : null;
      var latestOutcome = eventsList && eventsList.length && eventsList[0] ? eventsList[0].outcome : null;
      if (!eventsList) {
        tagTone = "unknown";
        tagLabel = "سجل النشر غير متوفر";
      } else if (!eventsList.length) {
        tagTone = "ok";
        tagLabel = "لا أحداث مسجلة";
      } else if (latestOutcome === "recovery-required") {
        tagTone = "failed";
        tagLabel = "آخر تبديل يحتاج مراجعة";
      } else if (latestOutcome === "restored") {
        tagTone = "stale";
        tagLabel = "آخر تبديل: عادت الصورة السابقة";
      } else if (latestOutcome === "healthy") {
        tagTone = "ok";
        tagLabel = "آخر نشر مؤكّد";
      } else {
        tagTone = "unknown";
        tagLabel = "حالة آخر تبديل غير معروفة";
      }
    }
    panel.append(headEl(
      doc,
      "الإصدارات والنشر",
      releases
        ? "إصدار تجميعة الخادم العاملة الآن، والحد الأدنى لإصدار العميل، وسجل تبديل الصورة."
        : "تأتي هذه البيانات من قراءة الإصدارات والنشر المحمية عند توفرها.",
      true, tagTone, tagLabel
    ));

    var stats = el(doc, "div", "pb-stats");
    stats.append(statEl(
      doc, "إصدار تجميعة الخادم",
      releases && releases.serverVersion ? releases.serverVersion : "غير متوفر",
      releases ? null : "unknown"
    ));
    stats.append(statEl(
      doc, "الحد الأدنى لإصدار العميل",
      releases && releases.minClientVersion ? releases.minClientVersion : "غير متوفر",
      releases && releases.minClientVersion ? null : "unknown"
    ));
    stats.append(statEl(
      doc, "بدء العملية",
      releases && releases.started ? stampNode(doc, data, releases.started) : "غير متوفر",
      releases && releases.started ? null : "unknown"
    ));
    var rejected = offices ? offices.rejectedVersions : null;
    stats.append(statEl(
      doc,
      "طلبات مرفوضة لإصدار قديم (آخر ساعة)",
      isCount(rejected) ? fmtInt(rejected) : "غير متوفر",
      isCount(rejected) ? (rejected > 0 ? "stale" : null) : "unknown"
    ));
    panel.append(stats);

    var two = el(doc, "div", "pb-two");
    var left = el(doc, "div", null);
    var right = el(doc, "div", null);

    left.append(el(doc, "h4", "pb-subhead", "سجل النشر"));
    if (!releases) {
      left.append(emptyBox(doc, "unknown",
        data.releasesState === "pending" ? "بانتظار قراءة الإصدارات والنشر" : "قراءة الإصدارات والنشر غير متوفرة",
        "غياب دليل النشر لا ينفي نشرًا سابقًا ولا يثبته، وإصدار الخادم لا يُستنتج من بدء العملية."));
    } else if (!Array.isArray(releases.events)) {
      left.append(emptyBox(doc, "unknown",
        "سجل النشر غير متوفر",
        "دليل النشر غائب أو رفضته القراءة الصارمة. غيابه لا ينفي نشرًا سابقًا ولا يثبته."));
    } else if (!releases.events.length) {
      left.append(emptyBox(doc, "ok",
        "لا أحداث مسجلة",
        "الدليل صالح لكنه فارغ؛ لم يُسجَّل أي تبديل لصورة الخادم."));
    } else {
      var list = el(doc, "ol", "pb-timeline");
      var shown = releases.events.slice(0, 8);
      shown.forEach(function (event) {
        if (!event) return;
        var tone = releaseOutcomeTone(event.outcome);
        var item = el(doc, "li", "pb-tl-item");
        item.dataset.tone = tone;
        var top = el(doc, "div", "pb-tl-top");
        var outcomeLabel = Object.hasOwn(RELEASE_OUTCOME_TEXT, event.outcome)
          ? RELEASE_OUTCOME_TEXT[event.outcome]
          : (event.outcome || "حالة غير معروفة");
        top.append(
          el(doc, "span", "pb-tl-action", event.action === "rollback" ? "رجوع إلى الصورة السابقة" : "تفعيل صورة جديدة"),
          el(doc, "span", "pb-tl-outcome", outcomeLabel)
        );
        var meta = el(doc, "p", "pb-tl-meta");
        meta.append(
          event.at ? stampNode(doc, data, event.at) : el(doc, "span", null, "غير مؤرخ"),
          el(doc, "span", null, " · من "),
          ltrSpan(doc, event.fromImage || "—"),
          el(doc, "span", null, " إلى "),
          ltrSpan(doc, event.toImage || "—")
        );
        item.append(top, meta);
        list.append(item);
      });
      left.append(list);
      if (releases.events.length > shown.length) {
        left.append(el(doc, "p", "pb-tl-more",
          "و" + countPhrase(releases.events.length - shown.length, OLDER_EVENT) + " في التفاصيل أدناه."));
      }
      left.append(el(doc, "p", "pb-note-line", "بدء العملية وحده لا يثبت نشرًا؛ النتيجة هي التي تحدّد ما تأكد من الصورتين."));
    }

    right.append(el(doc, "h4", "pb-subhead", "توزيع إصدارات المكاتب المبلّغة"));
    var versions = offices && Array.isArray(offices.versions) ? offices.versions : null;
    if (!offices || !versions || !versions.length) {
      if (!offices && data.officesState === "pending") {
        right.append(emptyBox(doc, "unknown",
          "بانتظار قراءة المكاتب",
          "لا توزيع إصدارات قبل وصول تقارير المكاتب الحديثة."));
      } else if (!offices) {
        right.append(emptyBox(doc, "unknown",
          "لا قراءة مكاتب في هذه اللقطة",
          "لا توزيع إصدارات للمكاتب المبلّغة في القراءة الحالية."));
      } else {
        right.append(emptyBox(doc, "unknown",
          "لا توزيع إصدارات",
          "لا توزيع إصدارات في التقارير الحديثة المستلمة. غياب التوزيع لا يعني صفر مكاتب."));
      }
    } else {
      var tones = ["accent", "purple", "ok", "warn", "muted"];
      var sorted = versions.slice().sort(function (a, b) { return b.count - a.count; });
      var parts = sorted.map(function (version, index) {
        return {
          label: "إصدار " + version.version,
          value: version.count,
          tone: tones[index % tones.length]
        };
      });
      var donut = donutEl(doc, parts, "مكتب مُبلِّغ",
        parts.map(function (part) { return part.label + " " + fmtInt(part.value); }).join("، "));
      if (donut) {
        right.append(donut);
        right.append(el(doc, "p", "pb-note-line",
          "الطلبات دون الحد الأدنى لإصدار العميل تُرفض، ولا يُستنتج الحد الأدنى من هذا التوزيع."));
      } else {
        right.append(emptyBox(doc, "unknown",
          "لا مكاتب مُبلِّغة",
          "التوزيع المستلم لا يتضمن مكاتب مُبلِّغة في القراءة الحديثة."));
      }
    }

    two.append(left, right);
    panel.append(two);
    host.replaceChildren(panel);
  }

  // ----- Incidents ------------------------------------------------------------

  function toMs(value) {
    if (!value) return null;
    if (typeof value.getTime === "function") {
      var time = value.getTime();
      return Number.isFinite(time) ? time : null;
    }
    var parsed = Date.parse(value);
    return Number.isFinite(parsed) ? parsed : null;
  }

  function incidentDurationMs(item) {
    var opened = toMs(item.openedAt);
    var ended = toMs(item.recoveredAt || item.lastSeenAt);
    if (opened === null || ended === null) return null;
    var ms = ended - opened;
    return ms >= 0 ? ms : null;
  }

  function incidentMatches(item, filters) {
    if (!filters) return true;
    if (filters.status && filters.status !== "all" && item.status !== filters.status) return false;
    if (filters.component && filters.component !== "all" && item.incident !== filters.component) return false;
    if (filters.duration && filters.duration !== "all") {
      var ms = incidentDurationMs(item);
      if (ms === null) return false;
      if (filters.duration === "under-hour" && ms >= 3600000) return false;
      if (filters.duration === "over-hour" && ms < 3600000) return false;
    }
    return true;
  }

  function filterSummaryText(filters) {
    var parts = [];
    if (filters.status && filters.status !== "all") {
      parts.push("الحالة: " + (filters.status === "open" ? "جارية" : filters.status === "recovered" ? "متعافية" : filters.status));
    }
    if (filters.component && filters.component !== "all") {
      var label = Object.prototype.hasOwnProperty.call(INCIDENT_COMPONENT_LABELS, filters.component)
        ? INCIDENT_COMPONENT_LABELS[filters.component]
        : filters.component;
      parts.push("المكون: " + label);
    }
    if (filters.duration && filters.duration !== "all") {
      parts.push("المدة: " + (filters.duration === "under-hour" ? "أقل من ساعة" : filters.duration === "over-hour" ? "ساعة فأكثر" : filters.duration));
    }
    return parts.join(" · ");
  }

  function coverageBar(doc, percent) {
    var svg = svgEl(doc, "svg", { viewBox: "0 0 300 14", preserveAspectRatio: "none", "aria-hidden": "true" }, "pb-coverage-bar");
    var track = svgEl(doc, "rect", { x: "0", y: "0", width: "300", height: "14", rx: "4" }, "pb-bar-track");
    svg.append(track);
    if (percent !== null && percent > 0) {
      var width = Math.min(300, Math.max(0, percent / 100 * 300));
      var x = 300 - width;
      svg.append(svgEl(doc, "rect", { x: x.toFixed(2), y: "0", width: width.toFixed(2), height: "14", rx: "4" }, "pb-bar-fill"));
    }
    return svg;
  }

  function renderIncidents(doc, data, host) {
    var incidents = data.incidents || null;
    var panel = el(doc, "section", "pb-root pb-panel");
    var filters = data.incidentFilters || null;
    var filterText = filters ? filterSummaryText(filters) : "";

    if (!incidents) {
      var pending = data.incidentsState === "pending";
      panel.append(headEl(doc, "التنبيهات والحوادث", null, true,
        "unknown", pending ? "بانتظار القراءة" : "غير متوفر"));
      panel.append(emptyBox(doc, "unknown",
        pending ? "بانتظار قراءة الحوادث" : "ملخص الحوادث المستقل غير متوفر",
        "يأتي الملخص من المراقب المستقل وحده. غياب الملخص لا يعني غياب الحوادث ولا يغلق حادثة مفتوحة."));
      host.replaceChildren(panel);
      return;
    }

    var list = Array.isArray(incidents.incidents) ? incidents.incidents : [];
    var openCount = list.filter(function (item) { return item && item.status === "open"; }).length;
    var recoveredCount = list.length - openCount;
    var deliveryFailedCount = list.filter(function (item) { return item && item.delivery === "failed"; }).length;
    var incomplete = incidents.stale || incidents.truncated || !incidents.coverageAvailable;
    var anyFailure = list.some(function (item) {
      return item && item.status === "open" && (item.severity === "failure" || item.delivery === "failed");
    });

    var tagTone;
    var tagLabel;
    if (openCount > 0 && anyFailure) {
      tagTone = "failed";
      tagLabel = (incidents.stale ? "الملخص قديم · " : "") + countPhrase(openCount, OPEN_INCIDENT);
    } else if (incidents.stale) {
      tagTone = "stale";
      tagLabel = openCount > 0 ? "الملخص قديم · " + countPhrase(openCount, OPEN_INCIDENT) : "الملخص قديم";
    } else if (openCount > 0) {
      tagTone = "stale";
      tagLabel = countPhrase(openCount, OPEN_INCIDENT);
    } else if (!list.length && incomplete) {
      tagTone = "unknown";
      tagLabel = "قراءة غير مكتملة";
    } else {
      tagTone = "ok";
      tagLabel = "لا حوادث جارية";
    }
    panel.append(headEl(doc, "التنبيهات والحوادث", null, true, tagTone, tagLabel));

    if (incidents.measured) {
      var measuredLine = el(doc, "p", "pb-note-line", null);
      measuredLine.append("وقت قياس الملخص: ", stampNode(doc, data, incidents.measured));
      var measuredRel = relativeOf(data, incidents.measured);
      if (measuredRel) measuredLine.append(" · " + measuredRel);
      if (incidents.stale) measuredLine.append(" · قديم، فالوقائع الأحدث قد لا تظهر بعد.");
      panel.append(measuredLine);
    }

    var stats = el(doc, "div", "pb-stats");
    stats.append(statEl(doc,
      incidents.truncated ? "في الملخص المستلم (مقتطع)" : "في الملخص المستلم",
      fmtInt(list.length), incidents.truncated ? "stale" : null));
    var openStatTone = openCount > 0 ? (anyFailure ? "failed" : "stale") : null;
    stats.append(statEl(doc, "جارية", fmtInt(openCount), openStatTone));
    stats.append(statEl(doc, "متعافية", fmtInt(recoveredCount), null));
    stats.append(statEl(doc, "فشل إرسال إشعارها", fmtInt(deliveryFailedCount), deliveryFailedCount > 0 ? "failed" : null));
    if (filterText) {
      var matched = list.filter(function (item) { return incidentMatches(item, filters); }).length;
      stats.append(statEl(doc, "مطابق للفلاتر الحالية", fmtInt(matched), null));
    }
    panel.append(stats);

    var chips = el(doc, "div", "pb-chips");
    if (incidents.stale) {
      var staleChip = el(doc, "span", "pb-chip", "الملخص قديم");
      staleChip.dataset.tone = "stale";
      chips.append(staleChip);
    }
    if (incidents.truncated) {
      var truncChip = el(doc, "span", "pb-chip", "السجل مقتطع، فالحوادث الأقدم قد لا تظهر");
      truncChip.dataset.tone = "stale";
      chips.append(truncChip);
    }
    if (filterText) {
      var filterChip = el(doc, "span", "pb-chip", "الفلاتر: " + filterText);
      filterChip.dataset.tone = "unknown";
      chips.append(filterChip);
    }
    if (chips.children.length) panel.append(chips);

    var two = el(doc, "div", "pb-two");
    var left = el(doc, "div", null);
    var right = el(doc, "div", null);

    left.append(el(doc, "h4", "pb-subhead", "الحالة في الملخص"));
    if (!list.length) {
      if (incomplete) {
        left.append(emptyBox(doc, "unknown",
          "لا سجلات في الملخص المستلم",
          "القراءة غير مكتملة (قديمة أو مقتطعة أو تغطية غير متوفرة)، فلا يُستنتج انعدام الحوادث."));
      } else {
        left.append(emptyBox(doc, "ok",
          "لا حوادث في الملخص المستلم",
          "لا حوادث جارية ولا متعافية في ملخص المراقب المستقل المستلم."));
      }
    } else {
      var donut = donutEl(doc, [
        { label: "جارية", value: openCount, tone: anyFailure ? "failed" : "warn" },
        { label: "متعافية", value: recoveredCount, tone: "ok" }
      ], "حادثة", [
        "جارية " + fmtInt(openCount),
        "متعافية " + fmtInt(recoveredCount),
        "المجموع " + fmtInt(list.length)
      ].join("، "));
      if (donut) left.append(donut);
      left.append(el(doc, "p", "pb-note-line",
        "القبول من قناة الإشعار لا يضمن وصوله إلى المستقبِل؛ فشل الإرسال يبقى ظاهرًا أعلاه."));
    }

    right.append(el(doc, "h4", "pb-subhead", "تغطية الفحوص الخارجية"));
    var coverage = el(doc, "div", "pb-coverage");
    if (!incidents.coverageAvailable) {
      right.append(emptyBox(doc, "unknown",
        "التغطية غير متوفرة",
        "تعذّر قياس التغطية في الملخص المستلم. الفحوص المنجزة "
        + (isCount(incidents.completed) ? fmtInt(incidents.completed) : "غير متوفرة")
        + " بلا تقدير متوقع موثوق، والفجوات لا تُحسب نجاحًا."));
    } else {
      var percent = null;
      var hasExpected = isCount(incidents.expected) && incidents.expected > 0;
      var hasCompleted = isCount(incidents.completed);
      var completedText = hasCompleted ? fmtInt(incidents.completed) : "غير متوفرة";
      if (hasExpected && hasCompleted && incidents.completed <= incidents.expected) {
        percent = incidents.completed / incidents.expected * 100;
      }
      coverage.append(coverageBar(doc, percent));
      var coverageText = hasExpected && hasCompleted
        ? completedText + " من " + fmtInt(incidents.expected) + " فحصًا متوقعًا تقريبًا"
        : hasExpected
          ? "الفحوص المنجزة غير متوفرة من " + fmtInt(incidents.expected) + " فحصًا متوقعًا تقريبًا"
          : hasCompleted
            ? completedText + " فحصًا منجزًا"
            : "الفحوص المنجزة غير متوفرة";
      if (percent !== null) coverageText += " (" + formatPercent(percent) + ")";
      else if (hasExpected && hasCompleted && incidents.completed > incidents.expected) {
        coverageText += " — المنجزة فوق التقدير المتوقع، فلا تُعرض نسبة";
      }
      if (typeof incidents.longestGapSeconds === "number" && Number.isFinite(incidents.longestGapSeconds) && incidents.longestGapSeconds >= 0) {
        coverageText += " · أطول فاصل بين القياسات " + formatDurationSeconds(incidents.longestGapSeconds);
      }
      coverageText += " خلال آخر 24 ساعة تقريبًا؛ الفجوات لا تُحسب نجاحًا.";
      coverage.append(el(doc, "p", "pb-coverage-text", coverageText));
      right.append(coverage);
    }

    two.append(left, right);
    panel.append(two);
    host.replaceChildren(panel);
  }

  // ----- Entry point ------------------------------------------------------------

  var pulseRoot = typeof window !== "undefined" ? window : globalThis;
  pulseRoot.renderPulseRecovery = function (data) {
    var doc = docOf(data);
    if (!doc || typeof doc.getElementById !== "function") return;
    data = data || {};
    var backupHost = doc.getElementById("pulse-backup");
    if (backupHost) renderBackup(doc, data, backupHost, false);
    var miniHost = doc.getElementById("pulse-backup-mini");
    if (miniHost) renderBackup(doc, data, miniHost, true);
    var releasesHost = doc.getElementById("pulse-releases");
    if (releasesHost) renderReleases(doc, data, releasesHost);
    var eventsHost = doc.getElementById("pulse-events");
    if (eventsHost) renderIncidents(doc, data, eventsHost);
  };
  if (pulseRoot !== globalThis && typeof globalThis !== "undefined") {
    globalThis.renderPulseRecovery = pulseRoot.renderPulseRecovery;
  }
})();
