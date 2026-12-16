"use strict";

/* Pulse activity visuals: application performance, offices and jobs.
   Renders compact native-DOM panels (and inline SVG geometry) into the
   pulse containers. The full fact lists built by dashboard.js stay below
   these panels; this file only adds the visual summaries. Data arrives
   already parsed by dashboard.js, where an absent number is null and
   must never be drawn as zero. */
(function () {
  var SVG_NS = "http://www.w3.org/2000/svg";
  var UNKNOWN = "غير متوفر";

  var ICONS = {
    pulse: "M3 12h4l2.5-6 4 12 2.5-6H21",
    pc: "M3 5h18v11H3zM9 20h6M12 16v4",
    check: "M5 12.5l4 4L19 6.5",
    clock: "M12 7v5l3 2",
    list: "M8.5 6H21M8.5 12H21M8.5 18H21M4 6h.01M4 12h.01M4 18h.01",
    eye: "M2.5 12S6 5.8 12 5.8 21.5 12 21.5 12 18 18.2 12 18.2 2.5 12 2.5 12z",
    warn: "M12 4L2.8 19.5h18.4zM12 9.8v4.4M12 17.1v.01",
    arrow: "M19 12H5M11 6l-6 6 6 6",
    trash: "M4 7h16M9.5 7V4h5v3M6.5 7l1 13h9l1-13M10 11v5.5M14 11v5.5",
    unknown: "M9.6 9.2A2.6 2.6 0 1 1 12 12.6M12 17v.01"
  };

  var PURGE_TEXT = {
    unknown: "لا قياس بعد",
    waiting: "بانتظار الدورة التالية",
    running: "قيد التشغيل",
    retrying: "إعادة محاولة",
    succeeded: "نجحت آخر دورة",
    partial: "نتيجة جزئية",
    failed: "فشلت آخر دورة",
    cancelled: "أُلغيت آخر دورة"
  };

  var REQUEST_FORMS = {
    one: "طلب واحد",
    two: "طلبان",
    few: "طلبات",
    many: "طلبًا",
    hundred: "طلب"
  };

  var OFFICE_COUNT_FORMS = {
    one: "مكتب واحد",
    two: "مكتبان",
    few: "مكاتب",
    many: "مكتبًا",
    hundred: "مكتب"
  };

  var REPORTING_OFFICE_FORMS = {
    one: "مكتب يبلّغ",
    two: "مكتبين يبلّغان",
    few: "مكاتب تبلّغ",
    many: "مكتبًا يبلّغ",
    hundred: "مكتب يبلّغ"
  };

  var QUEUE_STEPS = [
    { field: "pending", label: "في الانتظار", icon: "clock", tone: "warn" },
    { field: "previewing", label: "قيد المعاينة", icon: "list", tone: "purple" },
    { field: "awaitingReview", label: "بانتظار المراجعة", icon: "eye", tone: "accent" },
    { field: "committed", label: "مُنجز", icon: "check", tone: "good" }
  ];

  var QUEUE_FIELDS = [
    { field: "pending", label: "في الانتظار", fill: "pa-fill-warn", bg: "pa-bg-warn" },
    { field: "previewing", label: "قيد المعاينة", fill: "pa-fill-purple", bg: "pa-bg-purple" },
    { field: "awaitingReview", label: "بانتظار المراجعة", fill: "pa-fill-accent", bg: "pa-bg-accent" },
    { field: "blocked", label: "محجوب", fill: "pa-fill-warn", bg: "pa-bg-warn" },
    { field: "uncertain", label: "غير مؤكد", fill: "pa-fill-bad pa-fill-faded", bg: "pa-bg-bad" },
    { field: "failed", label: "فاشل", fill: "pa-fill-bad", bg: "pa-bg-bad" },
    { field: "committed", label: "مُنجز", fill: "pa-fill-good", bg: "pa-bg-good" },
    { field: "cancelled", label: "أُلغي", fill: "pa-fill-muted", bg: "pa-bg-muted" },
    { field: "skipped", label: "متخطى", fill: "pa-fill-muted pa-fill-faded", bg: "pa-bg-muted" }
  ];

  var VERSION_COLORS = [
    { stroke: "pa-stroke-accent", bg: "pa-bg-accent" },
    { stroke: "pa-stroke-purple", bg: "pa-bg-purple" },
    { stroke: "pa-stroke-good", bg: "pa-bg-good" },
    { stroke: "pa-stroke-warn", bg: "pa-bg-warn" }
  ];

  function el(tag, cls, text) {
    var node = document.createElement(tag);
    if (cls) node.className = cls;
    if (text !== null && text !== undefined) node.textContent = text;
    return node;
  }

  function svgEl(tag, attrs, cls) {
    var node = document.createElementNS(SVG_NS, tag);
    if (cls) node.setAttribute("class", cls);
    if (attrs) {
      Object.keys(attrs).forEach(function (key) {
        node.setAttribute(key, String(attrs[key]));
      });
    }
    return node;
  }

  function icon(name) {
    var svg = svgEl("svg", {
      viewBox: "0 0 24 24",
      "aria-hidden": "true",
      focusable: "false"
    }, "pa-icon");
    if (name === "clock" || name === "unknown") {
      svg.appendChild(svgEl("circle", { cx: 12, cy: 12, r: 9 }, "pa-icon-shape"));
    }
    if (name === "eye") {
      svg.appendChild(svgEl("circle", { cx: 12, cy: 12, r: 3 }, "pa-icon-shape"));
    }
    var path = Object.hasOwn(ICONS, name) ? ICONS[name] : ICONS.unknown;
    svg.appendChild(svgEl("path", { d: path }, "pa-icon-shape"));
    return svg;
  }

  function isNum(value) {
    return typeof value === "number" && Number.isFinite(value);
  }

  function isNonNeg(value) {
    return isNum(value) && value >= 0;
  }

  function errorRate(perf) {
    if (isNonNeg(perf.errorRatePercent)) return perf.errorRatePercent;
    return isNonNeg(perf.requestCount) && perf.requestCount > 0 && isNonNeg(perf.errorCount)
      ? perf.errorCount / perf.requestCount * 100 : null;
  }

  function scaledFilled(active, baseline, slots) {
    if (!isNonNeg(active) || !isNonNeg(baseline) || baseline <= 0 || slots <= 0) return null;
    if (active <= 0) return 0;
    if (active >= baseline) return slots;
    if (baseline <= slots) return Math.min(Math.round(active), slots);
    var proportional = Math.round((active / baseline) * slots);
    return Math.min(slots - 1, Math.max(1, proportional));
  }

  function countPhrase(count, forms) {
    var n = Math.max(0, Math.round(count));
    if (n === 1) return forms.one;
    if (n === 2) return forms.two;
    var mod = n % 100;
    if (mod >= 3 && mod <= 10) return fmtInt(n) + " " + forms.few;
    if (mod === 0 || mod === 1 || mod === 2) return fmtInt(n) + " " + forms.hundred;
    return fmtInt(n) + " " + forms.many;
  }

  function fmtInt(value) {
    return isNum(value) ? Math.round(value).toLocaleString("en-US") : UNKNOWN;
  }

  function fmtDec(value) {
    if (!isNum(value)) return UNKNOWN;
    var rounded = Math.round(value * 10) / 10;
    if (Object.is(rounded, -0)) rounded = 0;
    var text = rounded.toFixed(1);
    return text.slice(-2) === ".0" ? text.slice(0, -2) : text;
  }

  function fmtPct(value) {
    return isNum(value) ? fmtDec(value) + "٪" : UNKNOWN;
  }

  function bdi(text, cls) {
    return el("bdi", cls || null, text);
  }

  function msText(value, approx) {
    if (!isNum(value)) return UNKNOWN;
    if (approx && value >= 60000) return "60 ثانية فأكثر";
    return fmtDec(value) + " ms" + (approx ? " تقريبًا" : "");
  }

  function msNode(value, approx) {
    var span = el("span", "pa-ms");
    if (!isNum(value)) {
      span.textContent = UNKNOWN;
      return span;
    }
    if (approx && value >= 60000) {
      span.textContent = "60 ثانية فأكثر";
      return span;
    }
    span.appendChild(bdi(fmtDec(value) + " ms"));
    if (approx) span.appendChild(el("span", "pa-suffix", " تقريبًا"));
    return span;
  }

  function ratio(value, max) {
    if (!isNum(value) || !isNum(max) || max <= 0) return 0;
    var result = value / max;
    if (result < 0) return 0;
    return result > 1 ? 1 : result;
  }

  function panel(title, sub, cls) {
    var root = el("section", "pa-panel" + (cls ? " " + cls : ""));
    var head = el("div", "pa-head");
    var titleBlock = el("div", "pa-titleblock");
    titleBlock.appendChild(el("h3", "pa-panel-title", title));
    if (sub) titleBlock.appendChild(el("p", "pa-sub", sub));
    head.appendChild(titleBlock);
    var body = el("div", "pa-body");
    root.appendChild(head);
    root.appendChild(body);
    return { root: root, head: head, body: body };
  }

  function noteEl(text, iconName) {
    var note = el("div", "pa-note");
    if (iconName) note.appendChild(icon(iconName));
    note.appendChild(el("span", null, text));
    return note;
  }

  function emptyPanel(title, message, cls) {
    var parts = panel(title, null, cls);
    var empty = el("div", "pa-empty");
    empty.appendChild(icon("unknown"));
    empty.appendChild(el("p", "pa-empty-text", message));
    parts.body.appendChild(empty);
    return parts.root;
  }

  function statePanel(title, state, pendingText, unavailableText, cls) {
    return emptyPanel(title, state === "pending" ? pendingText : unavailableText, cls);
  }

  function detailsButton(data, label, target) {
    var button = el("button", "pa-btn");
    button.setAttribute("type", "button");
    button.appendChild(el("span", null, label));
    button.appendChild(icon("arrow"));
    button.addEventListener("click", function () {
      if (data && typeof data.go === "function") data.go(target);
    });
    return button;
  }

  function tagEl(text, toneCls, iconName) {
    var tag = el("span", "pa-tag" + (toneCls ? " " + toneCls : ""));
    if (iconName) tag.appendChild(icon(iconName));
    tag.appendChild(el("span", null, text));
    return tag;
  }

  function factsRow(items) {
    var row = el("div", "pa-facts");
    items.forEach(function (item) {
      var fact = el("div", "pa-fact");
      fact.appendChild(el("small", null, item.label));
      var valueCls = "pa-value" + (item.tone ? " " + item.tone : "") + (item.missing ? " pa-val-missing" : "");
      fact.appendChild(el("strong", valueCls, item.text));
      row.appendChild(fact);
    });
    return row;
  }

  /* One SVG bar track. Segment widths are SVG geometry (1000-unit track),
     never sizing attributes on HTML elements. */
  function barSvg(segments, unknown) {
    var svg = svgEl("svg", {
      viewBox: "0 0 1000 16",
      preserveAspectRatio: "none",
      "aria-hidden": "true",
      focusable: "false"
    }, "pa-bar-svg" + (unknown ? " is-unknown" : ""));
    svg.appendChild(svgEl("rect", { x: 0, y: 0, width: 1000, height: 16 }, "pa-fill-track"));
    var right = 1000;
    (segments || []).forEach(function (segment) {
      var rawWidth = segment && isNonNeg(segment.w) ? segment.w : 0;
      var width = Math.max(0, Math.min(right, rawWidth));
      right -= width;
      if (width > 0) {
        svg.appendChild(svgEl("rect", {
          x: right.toFixed(2), y: 0, width: width.toFixed(2), height: 16
        }, segment.cls));
      }
    });
    return svg;
  }

  function barRow(labelNode, valueNode, segments, unknown, metaNode) {
    var row = el("div", "pa-bar-row");
    var head = el("div", "pa-bar-row-head");
    head.appendChild(labelNode);
    var value = el("span", "pa-bar-val");
    value.appendChild(valueNode);
    head.appendChild(value);
    row.appendChild(head);
    var track = el("div", "pa-bar");
    track.appendChild(barSvg(segments, unknown));
    row.appendChild(track);
    if (metaNode) row.appendChild(metaNode);
    return row;
  }

  function labelSpan(text) {
    var span = el("span", "pa-bar-label", text);
    span.setAttribute("dir", "auto");
    return span;
  }

  function pctLabel(arabic, code) {
    var span = el("span", "pa-bar-label");
    span.appendChild(el("span", null, arabic + " · "));
    span.appendChild(bdi(code));
    return span;
  }

  function legendList(items) {
    var list = el("ul", "pa-legend");
    items.forEach(function (item) {
      var li = el("li", "pa-key");
      var swatch = el("span", "pa-swatch " + (item.bg || "pa-bg-muted"));
      swatch.setAttribute("aria-hidden", "true");
      li.appendChild(swatch);
      li.appendChild(el("span", null, item.label));
      (item.nodes || []).forEach(function (node) {
        li.appendChild(typeof node === "string" ? el("span", null, node) : node);
      });
      list.appendChild(li);
    });
    return list;
  }

  function secondaryLine(segments) {
    var line = el("div", "pa-secondary-line");
    segments.forEach(function (segment, index) {
      if (index > 0) line.appendChild(el("span", "pa-sep", "·"));
      line.appendChild(segment);
    });
    return line;
  }

  function textSegment(text) {
    return el("span", null, text);
  }

  function filterActive(value) {
    return value === true || value === "issues";
  }

  function filterNote() {
    var note = noteEl("هذا الملخص كلي، والقائمة التفصيلية أدناه مصفّاة لما للمراجعة.", "list");
    note.classList.add("pa-filter-note");
    return note;
  }

  /* ---- Performance ---- */

  function outcomeBlock(perf) {
    var wrap = el("div", "pa-outcome");
    var requests = perf.requestCount;
    var errors = perf.errorCount;
    if (!isNonNeg(requests)) {
      wrap.appendChild(noteEl("عدد طلبات النافذة غير متوفر في هذه القراءة؛ لا يُرسم توزيع.", "unknown"));
      return wrap;
    }
    if (requests === 0) {
      var track = el("div", "pa-bar");
      track.appendChild(barSvg([], false));
      wrap.appendChild(track);
      wrap.appendChild(noteEl("لا طلبات في النافذة؛ لا تُحسب نسبة خطأ.", "unknown"));
      return wrap;
    }
    if (!isNonNeg(errors)) {
      wrap.appendChild(barSvg([{ w: 1000, cls: "pa-fill-accent" }], false));
      wrap.appendChild(legendList([
        { bg: "pa-bg-accent", label: "طلبات", nodes: [bdi(fmtInt(requests))] }
      ]));
      wrap.appendChild(noteEl("توزيع الأخطاء غير متوفر في هذه القراءة؛ الشريط للإجمالي فقط.", "unknown"));
      return wrap;
    }
    var success = Math.max(0, requests - errors);
    var shownErrors = Math.min(errors, requests);
    var errorWidth = requests > 0 ? shownErrors / requests * 1000 : 0;
    wrap.appendChild(barSvg([
      { w: 1000 - errorWidth, cls: "pa-fill-good" },
      { w: errorWidth, cls: "pa-fill-warn" }
    ], false));
    var rate = errorRate(perf);
    var errorNodes = [bdi(fmtInt(errors))];
    if (isNonNeg(rate)) errorNodes.push(el("span", null, "(" + fmtPct(rate) + ")"));
    wrap.appendChild(legendList([
      { bg: "pa-bg-good", label: "دون خطأ", nodes: [bdi(fmtInt(success))] },
      { bg: "pa-bg-warn", label: "أخطاء", nodes: errorNodes },
      { bg: "pa-bg-accent", label: "إجمالي الطلبات", nodes: [bdi(fmtInt(requests))] }
    ]));
    if (errors > requests) {
      wrap.appendChild(noteEl("عدد الأخطاء يتجاوز عدد الطلبات في هذه القراءة؛ الشريط مقصوص عند إجمالي الطلبات.", "warn"));
    }
    return wrap;
  }

  function latencyBlock(perf) {
    var wrap = el("div", "pa-latency");
    var entries = [];
    function add(labelNode, value, approx, cls) {
      if (isNonNeg(value)) entries.push({ label: labelNode, value: value, approx: approx, cls: cls });
    }
    add(pctLabel("الوسيط", "P50"), perf.p50Ms, true, "pa-fill-accent");
    add(pctLabel("المئين", "P95"), perf.p95Ms, true, "pa-fill-purple");
    add(pctLabel("المئين", "P99"), perf.p99Ms, true, "pa-fill-warn");
    add(labelSpan("المتوسط"), perf.meanMs, false, "pa-fill-muted");
    if (!entries.length) {
      wrap.appendChild(noteEl(
        perf.requestCount === 0
          ? "لا عيّنات زمن؛ لا طلبات في النافذة."
          : "لا قياسات زمن استجابة في هذه القراءة.",
        "unknown"));
      return wrap;
    }
    var max = 0;
    entries.forEach(function (entry) { if (entry.value > max) max = entry.value; });
    var topBucket = entries.some(function (entry) { return entry.approx && entry.value >= 60000; });
    entries.forEach(function (entry) {
      wrap.appendChild(barRow(
        entry.label,
        msNode(entry.value, entry.approx),
        [{ w: ratio(entry.value, max) * 1000, cls: entry.cls }],
        false,
        null));
    });
    if (topBucket) {
      wrap.appendChild(noteEl("60 ثانية فأكثر هي فئة التجاوز العليا في المخطط، لا قراءة دقيقة؛ رُسمت الأشرطة عند ذلك الحد على مقياس خطي.", "warn"));
    }
    return wrap;
  }

  function modulesBlock(perf, labels) {
    var wrap = el("div", "pa-modules");
    var modules = (Array.isArray(perf.modules) ? perf.modules : []).filter(function (item) {
      return item && typeof item.name === "string" && item.name;
    });
    if (!modules.length) {
      wrap.appendChild(noteEl(
        perf.requestCount === 0
          ? "لا طلبات في النافذة؛ لا توزيع وحدات."
          : "لا توزيع وحدات مبلغ في قراءة الأداء المستلمة.",
        "unknown"));
      return wrap;
    }
    var sorted = modules.slice().sort(function (a, b) {
      var rankA = isNonNeg(a.requestCount) ? a.requestCount : -1;
      var rankB = isNonNeg(b.requestCount) ? b.requestCount : -1;
      if (rankB !== rankA) return rankB - rankA;
      return a.name < b.name ? -1 : a.name > b.name ? 1 : 0;
    });
    var shown = sorted.slice(0, 6);
    var max = 0;
    shown.forEach(function (item) {
      if (isNonNeg(item.requestCount) && item.requestCount > max) max = item.requestCount;
    });
    shown.forEach(function (item) {
      var valueNode;
      if (isNonNeg(item.requestCount)) {
        valueNode = bdi(countPhrase(item.requestCount, REQUEST_FORMS));
      } else {
        valueNode = el("span", null, UNKNOWN);
      }
      var meta = null;
      var metaParts = [];
      if (isNonNeg(item.p95Ms)) metaParts.push("P95 " + msText(item.p95Ms, true));
      if (metaParts.length || (isNonNeg(item.errorCount) && item.errorCount > 0)) {
        meta = el("div", "pa-bar-meta");
        if (isNonNeg(item.errorCount) && item.errorCount > 0) {
          meta.appendChild(el("span", "pa-meta-warn", "أخطاء " + fmtInt(item.errorCount)));
        }
        metaParts.forEach(function (part) {
          meta.appendChild(el("span", null, part));
        });
      }
      wrap.appendChild(barRow(
        labelSpan(labels && Object.hasOwn(labels, item.name) ? labels[item.name] : item.name),
        valueNode,
        [{ w: ratio(item.requestCount, max) * 1000, cls: "pa-fill-accent" }],
        !isNonNeg(item.requestCount),
        meta));
    });
    if (sorted.length > shown.length) {
      wrap.appendChild(noteEl("وحدات أخرى (" + fmtInt(sorted.length - shown.length) + ") في القائمة التفصيلية أدناه.", "list"));
    }
    return wrap;
  }


  function buildPerformance(data) {
    var perf = data.performance || null;
    var outer = el("div");
    if (!perf) {
      var empty = statePanel(
        "أداء التطبيق",
        data.performanceState,
        "بانتظار قراءة الأداء. لا تُعرض قياسات قبل وصولها.",
        "قراءة الأداء غير متوفرة في هذه القراءة. غيابها لا يعني صفر طلبات ولا سلامة الأداء.",
        "pa-span2");
      outer.appendChild(empty);
      return outer;
    }
    var grid = el("div", "pa-grid pa-grid-2");
    var requestsPanel = panel("الطلبات في النافذة", data.observation);
    requestsPanel.body.appendChild(outcomeBlock(perf));
    grid.appendChild(requestsPanel.root);

    var latencyPanel = panel("زمن الاستجابة", "المئينات تقديرية من مخطط أزمنة الطلبات");
    latencyPanel.body.appendChild(latencyBlock(perf));
    grid.appendChild(latencyPanel.root);

    var modulesPanel = panel("الطلبات حسب الوحدة", data.observation, "pa-span2");
    modulesPanel.body.appendChild(modulesBlock(perf, data.moduleLabels));
    grid.appendChild(modulesPanel.root);
    outer.appendChild(grid);
    return outer;
  }

  function buildPerformanceMini(data) {
    var perf = data.performance || null;
    var parts = panel("طلبات التطبيق");
    parts.head.appendChild(detailsButton(data, "تفاصيل الأداء", "performance"));
    if (!perf) {
      var empty = el("div", "pa-empty");
      empty.appendChild(icon("unknown"));
      empty.appendChild(el("p", "pa-empty-text",
        data.performanceState === "pending"
          ? "بانتظار قراءة الأداء."
          : "قراءة الأداء غير متوفرة في هذه القراءة."));
      parts.body.appendChild(empty);
      return parts.root;
    }
    var requests = perf.requestCount;
    var errors = perf.errorCount;
    var miniRate = errorRate(perf);
    var rateText;
    var rateMissing = false;
    if (requests === 0) {
      rateText = "لا نسبة";
      rateMissing = true;
    } else if (miniRate !== null) {
      rateText = fmtPct(miniRate);
    } else {
      rateText = UNKNOWN;
      rateMissing = true;
    }
    parts.body.appendChild(factsRow([
      { label: "الطلبات في النافذة", text: isNonNeg(requests) ? fmtInt(requests) : UNKNOWN, missing: !isNonNeg(requests) },
      { label: "الأخطاء", text: isNonNeg(errors) ? fmtInt(errors) : UNKNOWN, tone: isNonNeg(errors) && errors > 0 ? "pa-val-warn" : "", missing: !isNonNeg(errors) },
      { label: "نسبة الخطأ", text: rateText, missing: rateMissing }
    ]));
    parts.body.appendChild(outcomeBlock(perf));
    var segments = [];
    var p95Segment = el("span");
    p95Segment.appendChild(el("span", null, "P95: "));
    p95Segment.appendChild(msNode(isNonNeg(perf.p95Ms) ? perf.p95Ms : null, true));
    segments.push(p95Segment);
    if (isNonNeg(perf.inFlight)) {
      var flight = el("span");
      flight.appendChild(el("span", null, "جارية الآن: "));
      flight.appendChild(bdi(fmtInt(perf.inFlight)));
      segments.push(flight);
    }
    parts.body.appendChild(secondaryLine(segments));
    return parts.root;
  }

  /* ---- Offices ---- */

  function peakOf(offices) {
    return offices && isNonNeg(offices.peakOffices) && offices.peakOffices > 0
      ? offices.peakOffices
      : null;
  }

  function officesFacts(offices) {
    var peak = peakOf(offices);
    return factsRow([
      {
        label: "مكاتب أبلغت مؤخرًا",
        text: isNonNeg(offices.activeOffices) ? fmtInt(offices.activeOffices) : UNKNOWN,
        missing: !isNonNeg(offices.activeOffices)
      },
      {
        label: "ذروة المكاتب",
        text: peak !== null ? fmtInt(peak) : UNKNOWN,
        missing: peak === null
      },
      {
        label: "الجلسات النشطة",
        text: isNonNeg(offices.activeSessions) ? fmtInt(offices.activeSessions) : UNKNOWN,
        missing: !isNonNeg(offices.activeSessions)
      }
    ]);
  }

  function officesMatrix(offices) {
    var wrap = el("div", "pa-offices-matrix");
    var active = offices.activeOffices;
    var peak = peakOf(offices);

    if (peak !== null) {
      var totalCells = Math.min(Math.round(peak), 60);
      var filled = scaledFilled(active, peak, totalCells);
      var matrix = el("div", "pa-matrix");
      matrix.setAttribute("role", "img");
      matrix.setAttribute("aria-label", isNonNeg(active)
        ? "مكاتب أبلغت مؤخرًا " + fmtInt(active) + " من ذروة " + fmtInt(peak) + "."
        : "عدد المكاتب المبلغة مؤخرًا غير متوفر؛ الذروة " + fmtInt(peak) + ".");
      for (var i = 0; i < totalCells; i += 1) {
        var cellCls = "pa-cell";
        if (filled === null) cellCls += " is-unknown";
        else if (i < filled) cellCls += " is-on";
        var cell = el("span", cellCls);
        cell.appendChild(icon("pc"));
        matrix.appendChild(cell);
      }
      wrap.appendChild(matrix);
      if (filled === null) {
        wrap.appendChild(legendList([
          { bg: "pa-swatch-unknown", label: "العدد المبلغ مؤخرًا غير متوفر؛ الخانات للذروة فقط", nodes: [] }
        ]));
      } else {
        var items = [{ bg: "pa-bg-accent", label: "أبلغت مؤخرًا", nodes: [bdi(fmtInt(active))] }];
        if (active < peak) {
          items.push({ bg: "pa-bg-muted", label: "الفرق عن الذروة", nodes: [bdi(fmtInt(peak - active))] });
        }
        wrap.appendChild(legendList(items));
        if (active > peak) {
          wrap.appendChild(noteEl("العدد المبلّغ مؤخرًا يتجاوز الذروة المعلنة في هذه القراءة.", "warn"));
        }
      }
      if (peak > totalCells) {
        wrap.appendChild(noteEl("المصفوفة ممثّلة تناسبيًا على " + fmtInt(totalCells) + " خانة؛ العدد الدقيق في الأعلى.", "list"));
      }
      return wrap;
    }

    if (isNonNeg(active) && active > 0) {
      var onCells = Math.min(Math.round(active), 60);
      var onMatrix = el("div", "pa-matrix");
      onMatrix.setAttribute("role", "img");
      onMatrix.setAttribute("aria-label", "مكاتب أبلغت مؤخرًا " + fmtInt(active) + "؛ الذروة غير متوفرة.");
      for (var j = 0; j < onCells; j += 1) {
        var onCell = el("span", "pa-cell is-on");
        onCell.appendChild(icon("pc"));
        onMatrix.appendChild(onCell);
      }
      wrap.appendChild(onMatrix);
      wrap.appendChild(legendList([
        { bg: "pa-bg-accent", label: "أبلغت مؤخرًا", nodes: [bdi(fmtInt(active))] }
      ]));
      wrap.appendChild(noteEl("ذروة المكاتب غير متوفرة في هذه القراءة؛ الخانات للعدد المبلّغ فقط.", "unknown"));
      if (active > onCells) {
        wrap.appendChild(noteEl("الصورة مقصوصة عند " + fmtInt(onCells) + " خانة؛ العدد الدقيق في الأعلى.", "list"));
      }
      return wrap;
    }

    wrap.appendChild(noteEl(
      active === 0
        ? "لا مكاتب مبلغة مؤخرًا، ولا ذروة متوفرة للمقارنة."
        : "لا عدد مكاتب مبلغة ولا ذروة في هذه القراءة.",
      "unknown"));
    return wrap;
  }

  function compareVersions(a, b) {
    var partsA = String(a).split(".");
    var partsB = String(b).split(".");
    var length = Math.max(partsA.length, partsB.length);
    for (var i = 0; i < length; i += 1) {
      var diff = (parseInt(partsB[i], 10) || 0) - (parseInt(partsA[i], 10) || 0);
      if (diff !== 0) return diff;
    }
    return 0;
  }

  function versionsDonut(offices) {
    var versions = (Array.isArray(offices.versions) ? offices.versions : []).filter(function (item) {
      return item && typeof item.version === "string" && item.version && isNum(item.count) && item.count >= 0;
    });
    if (!versions.length) {
      return noteEl("لا توزيع إصدارات في التقارير الحديثة المستلمة.", "unknown");
    }
    var sorted = versions.slice().sort(function (a, b) {
      if (b.count !== a.count) return b.count - a.count;
      return compareVersions(a.version, b.version);
    });
    var total = 0;
    sorted.forEach(function (item) { total += item.count; });

    var wrap = el("div", "pa-donut-wrap");
    var donutBox = el("div", "pa-donut");
    var svg = svgEl("svg", {
      viewBox: "0 0 120 120",
      "aria-hidden": "true",
      focusable: "false"
    }, "pa-donut-svg");
    svg.appendChild(svgEl("circle", { cx: 60, cy: 60, r: 47 }, "pa-ring-track"));
    if (total > 0) {
      var circumference = 2 * Math.PI * 47;
      var start = 0;
      sorted.forEach(function (item, index) {
        var segmentLength = item.count / total * circumference;
        var gap = sorted.length > 1 && segmentLength > 4 ? 1.6 : 0;
        var dash = Math.max(segmentLength - gap, 0);
        if (dash > 0) {
          svg.appendChild(svgEl("circle", {
            cx: 60,
            cy: 60,
            r: 47,
            transform: "rotate(-90 60 60)",
            "stroke-dasharray": dash.toFixed(2) + " " + Math.max(circumference - dash, 0).toFixed(2),
            "stroke-dashoffset": (-start).toFixed(2)
          }, "pa-ring-seg " + VERSION_COLORS[index % VERSION_COLORS.length].stroke));
        }
        start += segmentLength;
      });
    }
    var numText = svgEl("text", { x: 60, y: 63 }, "pa-donut-num");
    numText.textContent = fmtInt(total);
    svg.appendChild(numText);
    var labelText = svgEl("text", { x: 60, y: 80 }, "pa-donut-label");
    labelText.textContent = "إجمالي المكاتب";
    svg.appendChild(labelText);
    donutBox.appendChild(svg);
    wrap.appendChild(donutBox);

    var legend = el("ul", "pa-donut-legend");
    sorted.forEach(function (item, index) {
      var row = el("li", "pa-vrow");
      var swatch = el("span", "pa-swatch " + VERSION_COLORS[index % VERSION_COLORS.length].bg);
      swatch.setAttribute("aria-hidden", "true");
      row.appendChild(swatch);
      row.appendChild(bdi(item.version));
      if (total > 0) {
        row.appendChild(el("span", "pa-vpct", fmtPct(item.count / total * 100)));
      }
      var count = el("span", "pa-vcount");
      count.appendChild(bdi(fmtInt(item.count)));
      row.appendChild(count);
      legend.appendChild(row);
    });
    wrap.appendChild(legend);
    return wrap;
  }

  function buildOffices(data) {
    var offices = data.offices || null;
    var outer = el("div");
    if (!offices) {
      outer.appendChild(statePanel(
        "المكاتب المتصلة",
        data.officesState,
        "بانتظار قراءة المكاتب. لا تُعرض قياسات قبل وصولها.",
        "لم تصل قراءة مكاتب حديثة في هذه القراءة. عدد اتصالات الأداء لا يثبت عدد المكاتب.",
        "pa-span2"));
      return outer;
    }
    if (filterActive(data.officeFilter)) outer.appendChild(filterNote());
    var grid = el("div", "pa-grid pa-grid-2");
    var presence = panel("المكاتب المتصلة", "الذروة أعلى عدد مكاتب أبلغت خلال خمس دقائق في آخر ساعة");
    presence.body.appendChild(officesFacts(offices));
    presence.body.appendChild(officesMatrix(offices));
    grid.appendChild(presence.root);

    var versions = panel("توزيع إصدارات المكاتب", "مكاتب حسب إصدار التطبيق المبلّغ في القراءة الحديثة");
    versions.body.appendChild(versionsDonut(offices));
    grid.appendChild(versions.root);
    outer.appendChild(grid);
    return outer;
  }

  function officeDots(offices) {
    var active = offices.activeOffices;
    var peak = peakOf(offices);
    var baseline = peak !== null ? peak : (isNonNeg(active) && active > 0 ? active : 0);
    if (baseline <= 0) return null;
    var shown = Math.min(Math.round(baseline), 32);
    var filled = scaledFilled(active, baseline, shown);
    var dots = el("div", "pa-dots");
    dots.setAttribute("role", "img");
    dots.setAttribute("aria-label", filled === null
      ? "الذروة " + countPhrase(baseline, OFFICE_COUNT_FORMS) + "؛ العدد المبلّغ مؤخرًا غير متوفر."
      : "مكاتب أبلغت مؤخرًا " + fmtInt(active) + " من " + fmtInt(baseline) + ".");
    for (var i = 0; i < shown; i += 1) {
      var cls = "pa-dot";
      if (filled === null) cls += " is-unknown";
      else if (i < filled) cls += " is-on";
      dots.appendChild(el("span", cls));
    }
    if (baseline > shown) {
      dots.appendChild(el("span", "pa-dots-more", "+" + fmtInt(baseline - shown)));
    }
    return dots;
  }

  function buildOfficesMini(data) {
    var offices = data.offices || null;
    var parts = panel("المكاتب المتصلة");
    parts.head.appendChild(detailsButton(data, "تفاصيل المكاتب", "offices"));
    if (!offices) {
      var empty = el("div", "pa-empty");
      empty.appendChild(icon("unknown"));
      empty.appendChild(el("p", "pa-empty-text",
        data.officesState === "pending"
          ? "بانتظار قراءة المكاتب."
          : "قراءة المكاتب غير متوفرة في هذه القراءة."));
      parts.body.appendChild(empty);
      return parts.root;
    }
    var peak = peakOf(offices);
    var facts = factsRow([
      {
        label: "مكاتب أبلغت مؤخرًا",
        text: isNonNeg(offices.activeOffices) ? fmtInt(offices.activeOffices) : UNKNOWN,
        missing: !isNonNeg(offices.activeOffices)
      },
      {
        label: "ذروة المكاتب",
        text: peak !== null ? fmtInt(peak) : UNKNOWN,
        missing: peak === null
      }
    ]);
    parts.body.appendChild(facts);
    var dots = officeDots(offices);
    if (dots) {
      parts.body.appendChild(dots);
    } else {
      parts.body.appendChild(noteEl(
        offices.activeOffices === 0
          ? "لا مكاتب مبلغة مؤخرًا، ولا ذروة متوفرة للمقارنة."
          : "لا عدد مكاتب مبلغة ولا ذروة في هذه القراءة.",
        "unknown"));
    }
    if (isNonNeg(offices.activeSessions)) {
      var sessions = el("span");
      sessions.appendChild(el("span", null, "جلسات نشطة: "));
      sessions.appendChild(bdi(fmtInt(offices.activeSessions)));
      parts.body.appendChild(secondaryLine([sessions]));
    }
    return parts.root;
  }

  /* ---- Jobs ---- */

  function queueSteps(queue) {
    var steps = el("div", "pa-steps");
    QUEUE_STEPS.forEach(function (def) {
      var value = queue[def.field];
      var step = el("div", "pa-step pa-step-" + def.tone);
      var iconWrap = el("div", "pa-step-icon");
      iconWrap.appendChild(icon(def.icon));
      step.appendChild(iconWrap);
      if (isNonNeg(value)) {
        step.appendChild(el("strong", "pa-step-val", fmtInt(value)));
      } else {
        step.appendChild(el("strong", "pa-step-val pa-val-missing", "—"));
      }
      step.appendChild(el("span", "pa-step-label", def.label));
      if (!isNonNeg(value)) {
        step.appendChild(el("span", "pa-step-note", UNKNOWN));
      }
      steps.appendChild(step);
    });
    return steps;
  }

  function queueStack(queue) {
    var wrap = el("div", "pa-queue-stack");
    var total = 0;
    var anyMissing = false;
    QUEUE_FIELDS.forEach(function (def) {
      if (isNonNeg(queue[def.field])) total += queue[def.field];
      else anyMissing = true;
    });
    var segments = [];
    if (total > 0) {
      QUEUE_FIELDS.forEach(function (def) {
        var value = queue[def.field];
        if (isNonNeg(value) && value > 0) {
          segments.push({ w: value / total * 1000, cls: def.fill });
        }
      });
    }
    wrap.appendChild(barSvg(segments, total === 0));
    if (total === 0) {
      wrap.appendChild(noteEl(
        anyMissing
          ? "المراحل ذات القياس صفر؛ مراحل أخرى غير متوفرة في هذه القراءة."
          : "مجموع مراحل الطابور صفر في آخر قراءة من المكاتب المبلّغة.",
        "unknown"));
    } else if (anyMissing) {
      wrap.appendChild(noteEl("الشريط يشمل المراحل ذات القياس فقط؛ المراحل غير المتوفرة موسومة في المفتاح.", "unknown"));
    }
    var legendItems = QUEUE_FIELDS.map(function (def) {
      var value = queue[def.field];
      return {
        bg: isNonNeg(value) ? def.bg : "pa-swatch-unknown",
        label: def.label,
        nodes: [isNonNeg(value) ? bdi(fmtInt(value)) : el("span", null, UNKNOWN)]
      };
    });
    wrap.appendChild(legendList(legendItems));
    return wrap;
  }

  function buildQueuePanel(jobs) {
    var queue = jobs.officeQueue || null;
    var sub = queue
      ? (isNonNeg(queue.reportingOffices)
          ? "من " + countPhrase(queue.reportingOffices, REPORTING_OFFICE_FORMS) + "؛ آخر قراءة لكل مكتب خلال خمس دقائق"
          : "آخر قراءة لكل مكتب من المكاتب المبلّغة خلال خمس دقائق")
      : null;
    var parts = panel("طابور استيراد المكاتب", sub);
    if (!queue) {
      parts.body.appendChild(noteEl("لم يصل تقرير عن طابور خلال خمس دقائق. قد يكون مغلقًا أو قديم الإصدار أو انقطع الاتصال بمكتب.", "unknown"));
      return parts.root;
    }
    parts.body.appendChild(queueSteps(queue));
    parts.body.appendChild(queueStack(queue));
    return parts.root;
  }

  function buildPurgePanel(jobs) {
    var purge = jobs.purge || null;
    var parts = panel("عامل تنظيف رفعات الخادم", "عامل الخادم مستقل عن طابور المكتب");
    if (!purge) {
      parts.body.appendChild(noteEl("بيانات عامل التنظيف غير متوفرة في هذه القراءة.", "unknown"));
      return parts.root;
    }
    var effective = purge.status;
    if (effective === "waiting" && typeof purge.lastOutcome === "string" && Object.hasOwn(PURGE_TEXT, purge.lastOutcome)) {
      effective = purge.lastOutcome;
    }
    var statusText = typeof effective === "string" && Object.hasOwn(PURGE_TEXT, effective)
      ? PURGE_TEXT[effective]
      : (typeof purge.status === "string" && purge.status ? purge.status : UNKNOWN);
    var tagTone = "";
    var tagIcon = "unknown";
    if (effective === "succeeded") { tagTone = "pa-tag-good"; tagIcon = "check"; }
    else if (effective === "failed") { tagTone = "pa-tag-bad"; tagIcon = "warn"; }
    else if (effective === "partial" || effective === "cancelled") { tagTone = "pa-tag-warn"; tagIcon = "warn"; }
    else if (effective === "running" || effective === "retrying") { tagTone = "pa-tag-accent"; tagIcon = "clock"; }
    else if (effective === "waiting") { tagTone = ""; tagIcon = "clock"; }
    parts.head.appendChild(tagEl(statusText, tagTone, tagIcon));

    if (purge.status === "unknown") {
      parts.body.appendChild(noteEl("لم تُسجّل دورة منذ بدء العملية؛ هذا غياب قياس ولا يثبت خمول العامل.", "unknown"));
    }
    var scanned = purge.scannedCount;
    var purged = purge.purgedCount;
    if (isNonNeg(scanned) && scanned > 0 && isNonNeg(purged)) {
      var meta = null;
      if (purged > scanned) {
        meta = el("div", "pa-bar-meta");
        meta.appendChild(el("span", "pa-meta-warn", "عدد المحذوف يتجاوز المفحوص في هذه القراءة."));
      } else {
        meta = el("div", "pa-bar-meta");
        meta.appendChild(el("span", null, fmtPct(purged / scanned * 100) + " من العناصر المفحوصة في آخر دورة"));
      }
      parts.body.appendChild(barRow(
        labelSpan("حُذف في آخر دورة"),
        bdi(fmtInt(purged) + " من " + fmtInt(scanned)),
        [{ w: ratio(purged, scanned) * 1000, cls: "pa-fill-good" }],
        false,
        meta));
    } else if (isNonNeg(scanned) && scanned === 0) {
      parts.body.appendChild(noteEl("لا عناصر مفحوصة في آخر دورة مسجلة.", "unknown"));
    } else if (isNonNeg(scanned) && scanned > 0) {
      parts.body.appendChild(barRow(
        labelSpan("حُذف في آخر دورة"),
        el("span", null, UNKNOWN),
        [],
        true,
        null));
    } else {
      parts.body.appendChild(noteEl("عدد العناصر المفحوصة في آخر دورة غير متوفر في هذه القراءة.", "unknown"));
    }
    if (isNonNeg(purge.attempts)) {
      var attempts = el("span");
      attempts.appendChild(el("span", null, "محاولات مسجلة: "));
      attempts.appendChild(bdi(fmtInt(purge.attempts)));
      parts.body.appendChild(secondaryLine([attempts]));
    }
    return parts.root;
  }

  function buildJobs(data) {
    var jobs = data.jobs || null;
    var outer = el("div");
    if (!jobs) {
      outer.appendChild(statePanel(
        "المهام الخلفية",
        data.jobsState,
        "بانتظار قراءة المهام. لا تُعرض قياسات قبل وصولها.",
        "قراءة المهام غير متوفرة في هذه القراءة. غيابها لا يعني خمول العامل ولا فراغ الطابور.",
        "pa-span2"));
      return outer;
    }
    if (filterActive(data.jobsFilter)) outer.appendChild(filterNote());
    var grid = el("div", "pa-grid pa-grid-2");
    grid.appendChild(buildQueuePanel(jobs));
    grid.appendChild(buildPurgePanel(jobs));
    outer.appendChild(grid);
    return outer;
  }

  /* ---- Entry point ---- */

  function renderInto(id, mini, build) {
    var target = document.getElementById(id);
    if (!target) return;
    target.replaceChildren();
    target.classList.add("pa");
    if (mini) target.classList.add("pa-mini");
    else target.classList.add("pa-full");
    try {
      target.appendChild(build());
    } catch (error) {
      if (window.console && typeof window.console.error === "function") {
        window.console.error("pulse-activity: " + id, error);
      }
      target.replaceChildren(emptyPanel("تعذّر عرض الملخص", "حدث خطأ أثناء تجهيز هذا الملخص. القائمة التفصيلية أدناه تظل كما هي."));
    }
  }

  window.renderPulseActivity = function (data) {
    var input = data && typeof data === "object" ? data : {};
    renderInto("pulse-performance", false, function () { return buildPerformance(input); });
    renderInto("pulse-offices", false, function () { return buildOffices(input); });
    renderInto("pulse-jobs", false, function () { return buildJobs(input); });
    renderInto("pulse-perf-mini", true, function () { return buildPerformanceMini(input); });
    renderInto("pulse-office-mini", true, function () { return buildOfficesMini(input); });
  };
})();
