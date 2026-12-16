"use strict";

// Pulse server / PostgreSQL visualizations. Renders only into the placeholder
// elements provided by dashboard.js wiring (#pulse-meters, #pulse-db,
// #pulse-server, #pulse-database). All DOM is built with native node APIs.

(function () {
  const doc = document;

  function isPlain(value) {
    return !!value && typeof value === "object" && !Array.isArray(value);
  }

  function numOrNull(value) {
    return typeof value === "number" && Number.isFinite(value) ? value : null;
  }

  function nonnegOrNull(value) {
    var number = numOrNull(value);
    return number !== null && number >= 0 ? number : null;
  }

  function countOrNull(value) {
    var number = numOrNull(value);
    return number !== null && number >= 0 && Math.round(number) === number ? number : null;
  }

  function percentOrNull(value) {
    var number = nonnegOrNull(value);
    return number !== null && number <= 100 ? number : null;
  }

  function clamp(value, low, high) {
    return value < low ? low : value > high ? high : value;
  }

  function formatDecimal(value) {
    var rounded = Math.round(value * 10) / 10;
    if (Object.is(rounded, -0)) rounded = 0;
    var text = rounded.toFixed(1);
    return text.endsWith(".0") ? text.slice(0, -2) : text;
  }

  function formatPercent(value) {
    return value === null || value === undefined ? "غير متوفر" : formatDecimal(value) + "٪";
  }

  function formatInt(value) {
    return String(value).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  }

  function formatBytes(value, compact) {
    if (value === null || value === undefined) return "غير متوفر";
    var units = compact ? ["B", "KiB", "MiB", "GiB", "TiB"] : ["بايت", "كيلوبايت", "ميغابايت", "غيغابايت", "تيرابايت"];
    var size = value;
    var unit = 0;
    while (size >= 1024 && unit < units.length - 1) {
      size = size / 1024;
      unit += 1;
    }
    return formatDecimal(size) + " " + units[unit];
  }

  function formatMs(value) {
    return value === null || value === undefined ? "غير متوفر" : formatDecimal(value) + " مللي ثانية";
  }

  function safeShortText(value, maxLength) {
    if (typeof value !== "string") return null;
    var text = value.trim();
    return text && text.length <= maxLength ? text : null;
  }

  function readingByKey(view, key) {
    if (!view || !Array.isArray(view.readings)) return null;
    for (var i = 0; i < view.readings.length; i += 1) {
      if (view.readings[i] && view.readings[i].key === key) return view.readings[i];
    }
    return null;
  }

  function readBlocked(value) {
    if (typeof value === "boolean") return { blocked: value, count: null };
    var count = countOrNull(value);
    if (count !== null) return { blocked: count > 0, count: count };
    if (isPlain(value) && typeof value.blocked === "boolean") {
      return { blocked: value.blocked, count: countOrNull(value.count) };
    }
    return null;
  }

  function stampOf(timeText, parts) {
    if (!parts || typeof timeText !== "function") return null;
    var text = timeText(parts);
    return typeof text === "string" && text.trim() ? text : null;
  }

  function buildModel(data) {
    data = isPlain(data) ? data : {};
    var timeText = data.stamp;
    var view = isPlain(data.view) ? data.view : null;
    var details = isPlain(data.details) ? data.details : null;
    var pending = data.detailState === "pending";
    var databaseReading = readingByKey(view, "database");
    var dbFailed = view && (view.databaseReady === false || (databaseReading && databaseReading.status === "failed"));
    var model = {
      view: view,
      details: details,
      pending: pending,
      zone: data.zone === "casablanca" ? "casablanca" : data.zone === "utc" ? "utc" : null,
      go: typeof data.go === "function" ? data.go : null,
      cpuPercent: details ? nonnegOrNull(details.cpuPercent) : null,
      memoryUsedBytes: details ? countOrNull(details.memoryUsedBytes) : null,
      memoryLimitBytes: details ? countOrNull(details.memoryLimitBytes) : null,
      diskFreeBytes: details ? countOrNull(details.diskFreeBytes) : null,
      diskTotalBytes: details ? countOrNull(details.diskTotalBytes) : null,
      dbSizeBytes: details ? countOrNull(details.dbSizeBytes) : null,
      dbConnections: details ? countOrNull(details.dbConnections) : null,
      dbMaxConnections: details ? countOrNull(details.dbMaxConnections) : null,
      dbActive: details ? countOrNull(details.dbActive) : null,
      dbWaiting: details ? countOrNull(details.dbWaiting) : null,
      dbDeadlocks: details ? countOrNull(details.dbDeadlocks) : null,
      dbCacheHitPercent: details ? percentOrNull(details.dbCacheHitPercent) : null,
      dbLongestQueryMs: details ? nonnegOrNull(details.dbLongestQueryMs) : null,
      dbBlocked: details ? readBlocked(details.dbBlocked) : null,
      responseMs: view && !dbFailed ? nonnegOrNull(view.responseMs) : null,
      startedText: view ? stampOf(timeText, view.started) : null,
      autovacuumText: details ? stampOf(timeText, details.dbLastAutovacuumUtc) : null,
      external: null
    };

    model.memoryPercent = model.memoryUsedBytes !== null && model.memoryLimitBytes !== null && model.memoryLimitBytes > 0
      ? model.memoryUsedBytes / model.memoryLimitBytes * 100
      : null;

    model.diskUsedBytes = model.diskFreeBytes !== null && model.diskTotalBytes !== null && model.diskTotalBytes > 0 && model.diskTotalBytes >= model.diskFreeBytes
      ? model.diskTotalBytes - model.diskFreeBytes
      : null;
    var diskBytesPercent = model.diskUsedBytes !== null && model.diskTotalBytes > 0
      ? model.diskUsedBytes / model.diskTotalBytes * 100
      : null;
    var diskViewPercent = view ? percentOrNull(view.storageUsedPercent) : null;
    if (diskBytesPercent !== null) {
      model.diskPercent = diskBytesPercent;
      model.diskPercentFromView = false;
    } else {
      model.diskPercent = diskViewPercent;
      model.diskPercentFromView = diskViewPercent !== null;
    }

    if (model.memoryLimitBytes === null && model.memoryUsedBytes !== null) model.memoryPercent = null;

    var uptime = view && typeof view.uptimeClock === "string" ? view.uptimeClock.trim() : "";
    model.uptimeText = /^\d+:\d{2}:\d{2}$/.test(uptime) ? uptime : null;

    model.databaseReading = databaseReading && typeof databaseReading.value === "string" ? databaseReading : null;

    if (details && isPlain(details.external)) {
      var probe = details.external;
      var completed = countOrNull(probe.completed);
      var health = countOrNull(probe.health);
      var ready = countOrNull(probe.ready);
      var countsValid = completed !== null && completed > 0 && health !== null && health <= completed && ready !== null && ready <= completed;
      model.external = {
        label: safeShortText(probe.label, 40),
        status: probe.status === "ok" || probe.status === "failed" || probe.status === "stale" || probe.status === "unknown" ? probe.status : "unknown",
        time: stampOf(timeText, probe.time),
        completed: countsValid ? completed : null,
        health: countsValid ? health : null,
        ready: countsValid ? ready : null
      };
      if (!model.external.label) {
        model.external.label = model.external.status === "stale" ? "قراءة قديمة" : model.external.status === "failed" ? "تعذّر الوصول أو غير جاهز" : model.external.status === "ok" ? "سليم" : "غير متوفر";
      }
    }
    return model;
  }

  function el(tag, cls, text) {
    var node = doc.createElement(tag);
    if (cls) node.className = cls;
    if (text !== null && text !== undefined) node.textContent = String(text);
    return node;
  }

  function svgEl(tag, attrs, cls) {
    var node = doc.createElementNS("http://www.w3.org/2000/svg", tag);
    if (cls) node.setAttribute("class", cls);
    if (attrs) {
      Object.keys(attrs).forEach(function (key) {
        node.setAttribute(key, String(attrs[key]));
      });
    }
    return node;
  }

  function appendAll(parent, nodes) {
    nodes.forEach(function (node) {
      if (node !== null && node !== undefined) parent.append(node);
    });
  }

  function bdi(text, cls) {
    return el("bdi", cls || null, String(text));
  }

  function span(text, cls) {
    return el("span", cls || null, text === null || text === undefined ? null : String(text));
  }

  function ltrText(text, cls) {
    var node = el("span", cls || "pr-ltr", text);
    node.setAttribute("dir", "ltr");
    node.setAttribute("lang", "en");
    return node;
  }

  function stampNode(model, text) {
    var isUtc = model.zone === "utc";
    var node = bdi(text, isUtc ? "pr-ltr" : "pr-meta-time");
    if (isUtc) {
      node.setAttribute("dir", "ltr");
      node.setAttribute("lang", "en");
    }
    return node;
  }

  function round2(value) {
    return Math.round(value * 100) / 100;
  }

  function polarPoint(radius, fraction) {
    var angle = (-210 + 240 * fraction) * Math.PI / 180;
    return [round2(90 + radius * Math.cos(angle)), round2(92 + radius * Math.sin(angle))];
  }

  function arcPath(radius, from, to) {
    var start = polarPoint(radius, from);
    var end = polarPoint(radius, to);
    var large = (to - from) * 240 > 180 ? 1 : 0;
    return "M" + start[0] + " " + start[1] + " A" + radius + " " + radius + " 0 " + large + " 1 " + end[0] + " " + end[1];
  }

  function buildDial(options) {
    var wrap = el("div", "pr-dial" + (options.variant ? " pr-dial--" + options.variant : "") + (options.caution ? " pr-dial--caution" : ""));
    var figure = el("div", "pr-dial-figure");
    var svg = svgEl("svg", { viewBox: "0 0 180 140", "aria-hidden": "true", focusable: "false" }, "pr-dial-svg");

    for (var i = 0; i <= 50; i += 1) {
      var fraction = i / 50;
      var major = i % 5 === 0;
      var p1 = polarPoint(major ? 72 : 76, fraction);
      var p2 = polarPoint(82, fraction);
      var tickCls = "pr-dial-tick" + (major ? " pr-dial-tick--major" : "") + (options.mark80 && i === 40 ? " pr-dial-tick--mark" : "");
      svg.append(svgEl("path", {
        d: "M" + p1[0] + " " + p1[1] + " L" + p2[0] + " " + p2[1],
        "stroke-width": major ? 2.2 : 1.4
      }, tickCls));
    }
    svg.append(svgEl("path", { d: arcPath(64, 0, 1), fill: "none", "stroke-width": 11, "stroke-linecap": "round" }, "pr-dial-track"));
    if (options.percent !== null && options.percent > 0) {
      svg.append(svgEl("path", {
        d: arcPath(64, 0, clamp(options.percent / 100, 0, 1)),
        fill: "none",
        "stroke-width": 11,
        "stroke-linecap": "round"
      }, "pr-dial-value"));
    }
    figure.append(svg);

    var center = el("strong", "pr-dial-center" + (options.unknown ? " pr-dial-center--unknown" : ""), null);
    if (options.absolute) center.className += " pr-dial-center--bytes";
    center.append(bdi(options.centerText));
    figure.append(center);

    var label = el("div", "pr-dial-label", options.label);
    var sub = el("div", "pr-dial-sub", null);
    if (Array.isArray(options.sub)) appendAll(sub, options.sub);
    else if (options.sub !== null && options.sub !== undefined) sub.append(span(String(options.sub)));
    wrap.append(figure, label, sub);
    return wrap;
  }

  function unavailableSub(model) {
    return model.pending ? "بانتظار القراءة التفصيلية" : "غير متوفر في القراءة التفصيلية";
  }

  function cpuDial(model) {
    return buildDial({
      label: "المعالج (CPU)",
      percent: model.cpuPercent,
      centerText: model.cpuPercent === null ? "غير مقاس" : formatPercent(model.cpuPercent),
      unknown: model.cpuPercent === null,
      sub: model.cpuPercent === null ? unavailableSub(model) : "متوسط منذ القراءة السابقة"
    });
  }

  function memorySub(model) {
    if (model.memoryPercent !== null) {
      return [span("المستخدم "), bdi(formatBytes(model.memoryUsedBytes)), span(" من "), bdi(formatBytes(model.memoryLimitBytes))];
    }
    if (model.memoryUsedBytes !== null) {
      return [span("الذاكرة المستخدمة · الحد غير متوفر")];
    }
    if (model.memoryLimitBytes !== null) {
      return [span("الحد "), bdi(formatBytes(model.memoryLimitBytes)), span(" · المستخدم غير متوفر")];
    }
    return unavailableSub(model);
  }

  function memoryDial(model) {
    return buildDial({
      label: "الذاكرة (RAM)",
      variant: "purple",
      percent: model.memoryPercent,
      centerText: model.memoryPercent !== null ? formatPercent(model.memoryPercent)
        : model.memoryUsedBytes !== null ? formatBytes(model.memoryUsedBytes, true) : "غير مقاس",
      absolute: model.memoryPercent === null && model.memoryUsedBytes !== null,
      unknown: model.memoryPercent === null,
      sub: memorySub(model)
    });
  }

  function diskSub(model) {
    var lines = [];
    var provenBytes = model.diskTotalBytes !== null && model.diskTotalBytes > 0 && model.diskFreeBytes !== null && model.diskTotalBytes >= model.diskFreeBytes;
    if (provenBytes) {
      var first = el("span", "pr-dial-sub-line", null);
      appendAll(first, [bdi(formatBytes(model.diskFreeBytes)), span(" متاح من "), bdi(formatBytes(model.diskTotalBytes))]);
      var second = el("span", "pr-dial-sub-line", null);
      appendAll(second, [span("المستخدم "), bdi(formatBytes(model.diskUsedBytes))]);
      lines.push(first, second);
    } else if (model.diskFreeBytes !== null && model.diskTotalBytes !== null) {
      lines.push(span("الحرة أكبر من الكلية في هذه القراءة"));
    } else if (model.diskPercentFromView) {
      lines.push(span("النسبة من اللقطة المحمية لمسار التخزين"));
    } else {
      lines.push(span(model.pending || !model.details ? unavailableSub(model) : "تحقّق من مسار التخزين وصلاحية قراءته"));
    }
    if (model.diskPercent !== null && model.diskPercent > 80) {
      lines.push(span("تجاوز حد التنبيه 80٪"));
    }
    return lines;
  }

  function diskDial(model) {
    return buildDial({
      label: "قرص البيانات",
      percent: model.diskPercent,
      centerText: model.diskPercent === null ? "غير مقاس" : formatPercent(model.diskPercent),
      unknown: model.diskPercent === null,
      caution: model.diskPercent !== null && model.diskPercent > 80,
      mark80: true,
      sub: diskSub(model)
    });
  }

  function detailBadge(model) {
    var text = model.details ? "قراءة تفصيلية مستلمة" : model.pending ? "بانتظار القراءة التفصيلية" : "القراءة التفصيلية غير متوفرة";
    var kind = model.details ? "ok" : "unknown";
    return span(text, "pr-badge pr-badge--" + kind);
  }

  function buildHead(headingId, title, subtitle, badge) {
    var head = el("div", "pr-head");
    var titleWrap = el("div", "pr-title-wrap");
    var heading = el("h3", "pr-title", title);
    heading.setAttribute("id", headingId);
    titleWrap.append(heading);
    if (subtitle) titleWrap.append(el("p", "pr-subtitle", subtitle));
    head.append(titleWrap);
    if (badge) head.append(badge);
    return head;
  }

  function buildDetailsButton(model, hostId, target, label) {
    var action = target === "server" ? "server" : "database";
    var button = el("button", "pr-details", null);
    button.setAttribute("type", "button");
    button.setAttribute("data-pr-action", action);
    button.setAttribute("data-pr-host", hostId);
    var icon = svgEl("svg", { viewBox: "0 0 24 24", "aria-hidden": "true", focusable: "false" }, "pr-details-icon");
    icon.append(svgEl("path", { d: "M19 12H5M11 6l-6 6 6 6" }, "pr-details-arrow"));
    button.append(span(label), icon);
    if (model.go) {
      button.addEventListener("click", function () {
        model.go(target);
      });
    } else {
      button.disabled = true;
    }
    return button;
  }

  function buildStat(label, value, options) {
    options = options || {};
    var stat = el("div", "pr-stat");
    stat.append(span(label, "pr-stat-label"));
    var valueNode = span(null, "pr-stat-value" + (options.unknown ? " pr-stat-value--unknown" : "") + (options.warn ? " pr-stat-value--warn" : ""));
    if (value !== null && typeof value === "object") valueNode.append(value);
    else valueNode.append(bdi(String(value)));
    stat.append(valueNode);
    if (options.note) stat.append(span(options.note, "pr-stat-note"));
    return stat;
  }

  function buildBar(options) {
    var wrap = el("div", "pr-bar-row");
    var head = el("div", "pr-bar-head");
    head.append(span(options.label, "pr-bar-label"));
    var valueNode = span(null, "pr-bar-value" + (options.unknown ? " pr-bar-value--unknown" : ""));
    valueNode.append(options.unknown ? span(options.valueText) : bdi(options.valueText));
    head.append(valueNode);
    wrap.append(head);

    var percent = options.percent === null || options.percent === undefined ? null : clamp(options.percent, 0, 100);
    var svg = svgEl("svg", { viewBox: "0 0 100 12", preserveAspectRatio: "none", "aria-hidden": "true", focusable: "false" }, "pr-bar-svg");
    svg.append(svgEl("rect", { x: 0, y: 2, width: 100, height: 8, rx: 0.8 }, "pr-bar-track" + (percent === null ? " pr-bar-track--unknown" : "")));
    if (percent !== null && percent > 0) {
      svg.append(svgEl("rect", {
        x: round2(100 - percent),
        y: 2,
        width: round2(percent),
        height: 8,
        rx: 0.8
      }, "pr-bar-fill" + (options.fillClass ? " " + options.fillClass : "")));
    }
    wrap.append(svg);
    if (options.note) wrap.append(el("p", "pr-note-text", options.note));
    return wrap;
  }

  function buildTag(text, kind) {
    return span(text, "pr-tag pr-tag--" + kind);
  }

  function buildTags(model) {
    var tags = [];
    if (model.dbBlocked === null) tags.push(buildTag("الحظر: غير متوفر", "unknown"));
    else if (model.dbBlocked.blocked) tags.push(buildTag(model.dbBlocked.count !== null ? "يوجد حظر (" + formatInt(model.dbBlocked.count) + ")" : "يوجد حظر", "warn"));
    else tags.push(buildTag("لا حظر مُبلّغ", "ok"));

    if (model.dbWaiting === null) tags.push(buildTag("انتظار الأقفال: غير متوفر", "unknown"));
    else if (model.dbWaiting > 0) tags.push(buildTag("منتظرة على أقفال: " + formatInt(model.dbWaiting), "warn"));
    else tags.push(buildTag("لا انتظار أقفال", "ok"));

    if (model.dbDeadlocks === null) tags.push(buildTag("التعارضات: غير متوفر", "unknown"));
    else if (model.dbDeadlocks > 0) tags.push(buildTag("تعارضات تراكمية: " + formatInt(model.dbDeadlocks), "warn"));
    else tags.push(buildTag("لا تعارضات تراكمية", "ok"));
    return tags;
  }

  function connectionPercent(model) {
    return model.dbConnections !== null && model.dbMaxConnections !== null && model.dbMaxConnections > 0
      ? model.dbConnections / model.dbMaxConnections * 100
      : null;
  }

  function connectionValueText(model) {
    if (model.dbConnections === null && model.dbMaxConnections === null) return "غير متوفر";
    return (model.dbConnections === null ? "غير متوفر" : formatInt(model.dbConnections)) + " / " + (model.dbMaxConnections === null ? "غير متوفر" : formatInt(model.dbMaxConnections));
  }

  function buildWaffle(model) {
    var total = el("div", "pr-waffle", null);
    total.setAttribute("role", "img");
    var percent = connectionPercent(model);
    var usedCells = percent === null ? null : clamp(Math.round(percent), 0, 100);
    var activeCells = model.dbActive !== null && model.dbMaxConnections !== null && model.dbMaxConnections > 0 && usedCells !== null
      ? clamp(Math.round(model.dbActive / model.dbMaxConnections * 100), 0, usedCells)
      : null;
    if (usedCells === null || activeCells === null) {
      total.setAttribute("aria-label", "شبكة اتصالات PostgreSQL غير قابلة للتوزيع لغياب الحد الأقصى أو العدد الحالي أو عدد النشطة");
      for (var u = 0; u < 100; u += 1) total.append(span(null, "pr-cell pr-cell--unknown"));
      return total;
    }
    total.setAttribute(
      "aria-label",
      "شبكة اتصالات PostgreSQL: " + formatInt(model.dbConnections) + " من الحد الأقصى " + formatInt(model.dbMaxConnections) + " مستخدمة، منها " + formatInt(model.dbActive) + " نشطة. مئة خلية تمثل نسبًا من الحد الأقصى"
    );
    for (var i = 0; i < 100; i += 1) {
      var kind = i < activeCells ? "active" : i < usedCells ? "used" : "free";
      total.append(span(null, "pr-cell pr-cell--" + kind));
    }
    return total;
  }

  function buildLegend(items) {
    var legend = el("div", "pr-legend");
    items.forEach(function (item) {
      var entry = span(null, "pr-legend-item");
      entry.append(span(null, "pr-swatch pr-swatch--" + item.kind), span(item.label));
      legend.append(entry);
    });
    return legend;
  }

  function metaRow(label, valueNodes, warn) {
    var row = el("div", "pr-meta-row");
    row.append(span(label, "pr-meta-label"));
    var value = span(null, "pr-meta-value" + (warn ? " pr-meta-value--warn" : ""));
    appendAll(value, Array.isArray(valueNodes) ? valueNodes : [valueNodes]);
    row.append(value);
    return row;
  }

  function buildMeters(model) {
    var panel = el("section", "pr-panel pr-panel--compact");
    panel.setAttribute("aria-labelledby", "pr-meters-title");
    panel.append(buildHead("pr-meters-title", "استهلاك الخادم", null,
      buildDetailsButton(model, "pulse-meters", "server", "التفاصيل")));
    var dials = el("div", "pr-dials");
    dials.append(cpuDial(model), memoryDial(model), diskDial(model));
    panel.append(dials);

    return panel;
  }

  function buildDbCompact(model) {
    var panel = el("section", "pr-panel pr-panel--compact");
    panel.setAttribute("aria-labelledby", "pr-db-title");
    var subtitle = model.databaseReading ? "القاعدة " + model.databaseReading.value : null;
    panel.append(buildHead("pr-db-title", "قاعدة البيانات", subtitle, buildDetailsButton(model, "pulse-db", "database", "PostgreSQL")));

    var stats = el("div", "pr-stats pr-stats--three");
    stats.append(
      buildStat("الحجم", model.dbSizeBytes === null ? "غير متوفر" : formatBytes(model.dbSizeBytes), { unknown: model.dbSizeBytes === null }),
      buildStat("زمن الفحص", model.responseMs === null ? "غير مقاس" : formatDecimal(model.responseMs) + " ms", { unknown: model.responseMs === null }),
      buildStat("إصابة الكاش", formatPercent(model.dbCacheHitPercent), { unknown: model.dbCacheHitPercent === null })
    );
    panel.append(stats);

    var percent = connectionPercent(model);
    panel.append(buildBar({
      label: "الاتصالات من الحد الأقصى",
      percent: percent,
      valueText: connectionValueText(model),
      unknown: percent === null,
      fillClass: "pr-bar-fill--purple"
    }));


    var tags = el("div", "pr-tags");
    appendAll(tags, buildTags(model));
    panel.append(tags);

    return panel;
  }

  function buildServer(model) {
    var panel = el("section", "pr-panel");
    panel.setAttribute("aria-labelledby", "pr-server-title");
    panel.append(buildHead("pr-server-title", "موارد الخادم", null, detailBadge(model)));

    var dials = el("div", "pr-dials");
    dials.append(cpuDial(model), memoryDial(model), diskDial(model));
    panel.append(dials);

    var meta = el("div", "pr-meta");
    meta.append(metaRow("مدة تشغيل العملية", model.uptimeText ? ltrText(model.uptimeText, "pr-ltr pr-meta-ltr") : span("غير متوفر"), false));
    meta.append(metaRow("بدء العملية", model.startedText ? stampNode(model, model.startedText) : span("غير متوفر"), false));
    if (model.external) {
      var extParts = [span(model.external.label)];
      if (model.external.completed !== null) {
        extParts.push(
          span(" · صحة "), bdi(formatInt(model.external.health) + " من " + formatInt(model.external.completed)),
          span(" · جاهزية "), bdi(formatInt(model.external.ready) + " من " + formatInt(model.external.completed))
        );
      }
      if (model.external.time) extParts.push(span(" · "), stampNode(model, model.external.time));
      meta.append(metaRow("الفحص الخارجي", extParts, model.external.status === "stale" || model.external.status === "failed"));
    } else {
      meta.append(metaRow("الفحص الخارجي", span(model.pending ? "بانتظار القراءة التفصيلية" : "غير متوفر في القراءة التفصيلية"), false));
    }
    panel.append(meta);

    var notes = el("details", "pr-notes");
    notes.append(el("summary", "", "مصادر القياس"));
    notes.append(el("p", "pr-note-text", "المعالج متوسط منذ القراءة السابقة للمصدر نفسه، ونطاقه الحاوية أو العملية بحسب مصدر القياس في القراءة التفصيلية."));
    notes.append(el("p", "pr-note-text", "القرص يخص نظام ملفات مسار التخزين المُعدّ، لا قرص المضيف بالضرورة."));
    if (model.diskPercentFromView) {
      notes.append(el("p", "pr-note-text", "نسبة القرص هنا من اللقطة المحمية عند غياب الحرة والكلية في القراءة التفصيلية، فلا تُقرأ كتفصيل إضافي."));
    }
    if (model.external && model.external.status === "stale") {
      notes.append(el("p", "pr-note-text", "الفحص الخارجي قديم في هذه القراءة، فلا يُقرأ توافره كحالة حالية."));
    }
    if (model.pending) {
      notes.append(el("p", "pr-note-text", "غياب القراءة التفصيلية الآن لا يعني صفر استهلاك."));
    }
    panel.append(notes);
    return panel;
  }

  function buildDatabase(model) {
    var panel = el("section", "pr-panel");
    panel.setAttribute("aria-labelledby", "pr-database-title");
    var badge = null;
    if (model.databaseReading) {
      var reading = model.databaseReading;
      var kind = reading.status === "ok" ? "ok" : reading.status === "failed" ? "warn" : "unknown";
      badge = span("القاعدة " + reading.value, "pr-badge pr-badge--" + kind);
    }
    panel.append(buildHead("pr-database-title", "PostgreSQL", null, badge));

    var grid = el("div", "pr-db-grid");

    var connectionsBox = el("div", "pr-stack");
    connectionsBox.append(el("h4", "pr-subhead", "اتصالات PostgreSQL"));
    var connStats = el("div", "pr-stats pr-stats--four");
    connStats.append(
      buildStat("الكلية", model.dbConnections === null ? "غير متوفر" : formatInt(model.dbConnections), { unknown: model.dbConnections === null }),
      buildStat("نشطة", model.dbActive === null ? "غير متوفر" : formatInt(model.dbActive), { unknown: model.dbActive === null }),
      buildStat("منتظرة على أقفال", model.dbWaiting === null ? "غير متوفر" : formatInt(model.dbWaiting), { unknown: model.dbWaiting === null, warn: model.dbWaiting !== null && model.dbWaiting > 0 }),
      buildStat("الحد الأقصى المُبلّغ", model.dbMaxConnections === null ? "غير متوفر" : formatInt(model.dbMaxConnections), { unknown: model.dbMaxConnections === null })
    );
    connectionsBox.append(connStats);
    connectionsBox.append(buildWaffle(model));
    connectionsBox.append(buildLegend([
      { kind: "active", label: "نشطة" },
      { kind: "used", label: "مستخدمة أخرى" },
      { kind: "free", label: "متاحة من الحد" }
    ]));
    var connNote = model.dbMaxConnections === 100
      ? "كل خلية تمثل اتصالًا واحدًا، بما فيه اتصال الفحص."
      : "كل خلية تمثل نحو 1٪ من الحد الأقصى عند توفره.";
    connectionsBox.append(el("p", "pr-note-text", connNote));
    if (model.dbConnections !== null && model.dbMaxConnections !== null && model.dbMaxConnections > 0 && model.dbConnections > model.dbMaxConnections) {
      connectionsBox.append(el("p", "pr-note-text pr-note-text--warn", "العدد الحالي أعلى من الحد المُبلّغ في هذه القراءة، فاكتملت الشبكة دون تجاوز في العرض."));
    }
    grid.append(connectionsBox);

    var metricsBox = el("div", "pr-stack");
    metricsBox.append(el("h4", "pr-subhead", "قياسات قاعدة البيانات"));
    var stats = el("div", "pr-stats pr-stats--three");
    stats.append(
      buildStat("حجم قاعدة البيانات", model.dbSizeBytes === null ? "غير متوفر" : formatBytes(model.dbSizeBytes), { unknown: model.dbSizeBytes === null }),
      buildStat("زمن فحص قاعدة البيانات", model.responseMs === null ? "غير مقاس" : formatMs(model.responseMs), { unknown: model.responseMs === null }),
      buildStat("أطول استعلام جارٍ", model.dbLongestQueryMs === null ? "غير متوفر" : formatMs(model.dbLongestQueryMs), { unknown: model.dbLongestQueryMs === null, note: "يستثني اتصال الفحص نفسه" })
    );
    metricsBox.append(stats);
    metricsBox.append(buildBar({
      label: "إصابة الكاش",
      percent: model.dbCacheHitPercent,
      valueText: formatPercent(model.dbCacheHitPercent),
      unknown: model.dbCacheHitPercent === null,
      note: "تراكمية منذ آخر إعادة ضبط لإحصاءات PostgreSQL لهذه القاعدة، وليست نسبة لحظية."
    }));
    var tags = el("div", "pr-tags");
    appendAll(tags, buildTags(model));
    metricsBox.append(tags);

    var meta = el("div", "pr-meta");
    meta.append(metaRow(
      "آخر صيانة للجداول (autovacuum)",
      model.autovacuumText ? stampNode(model, model.autovacuumText) : span("غير متوفر"),
      false
    ));
    metricsBox.append(meta);
    metricsBox.append(el("p", "pr-note-text", "أطول استعلام يخص الاتصالات النشطة الجارية عند القراءة عدا اتصال الفحص. التعارضات وإصابة الكاش عدّادان تراكميان منذ آخر إعادة ضبط للإحصاءات."));
    grid.append(metricsBox);

    panel.append(grid);
    return panel;
  }

  function renderHost(id, panel) {
    const host = doc.getElementById(id);
    if (!host) return;
    host.classList.add("pr-host");
    host.replaceChildren(panel);
  }

  globalThis.renderPulseResources = function (data) {
    const model = buildModel(data);
    renderHost("pulse-meters", buildMeters(model));
    renderHost("pulse-db", buildDbCompact(model));
    renderHost("pulse-server", buildServer(model));
    renderHost("pulse-database", buildDatabase(model));
  };
})();
