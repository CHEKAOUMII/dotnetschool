// Overview timeline. Never interpolate missing measurements or join two server processes.
(function () {
  "use strict";

  function node(tag, className, text) {
    const el = document.createElement(tag);
    el.className = className;
    if (text !== undefined) el.textContent = text;
    return el;
  }

  function vector(tag, attributes) {
    const el = document.createElementNS("http://www.w3.org/2000/svg", tag);
    for (const [key, value] of Object.entries(attributes)) el.setAttribute(key, value);
    return el;
  }

  function isNonNeg(v) {
    return typeof v === "number" && Number.isFinite(v) && v >= 0;
  }

  function timeline(history, end) {
    if (!history || !Array.isArray(history.points) || !Number.isFinite(end)) return null;
    const duration = Number.isFinite(history.windowMs) && history.windowMs > 0 ? history.windowMs : 3600000;
    const intervalMs = Number.isFinite(history.intervalMs) && history.intervalMs > 0 ? history.intervalMs : 60000;
    const limit = Number.isFinite(history.limit) && history.limit > 1 ? history.limit : 2000;
    const start = end - duration;
    const cadence = Math.max(intervalMs, duration / Math.max(1, limit - 1));
    const points = history.points.filter(p => p && p.measuredAt != null && Number.isFinite(+p.measuredAt) && +p.measuredAt >= start && +p.measuredAt <= end + 5000);
    const buckets = Array(Math.max(1, Math.min(60, Math.ceil(duration / cadence)))).fill(null);
    const position = p => Math.max(0, Math.min(1, (+p.measuredAt - start) / duration));
    for (const p of points) {
      const i = Math.max(0, Math.min(buckets.length - 1, Math.floor(position(p) * buckets.length)));
      // A failure takes precedence over a success in the same display interval.
      if (p.ready !== null && p.ready !== undefined) buckets[i] = buckets[i] !== false && Boolean(p.ready);
    }
    return { start, end, duration, points, buckets, cadence, position };
  }

  function plotLine(model, value, max) {
    const safeMax = Number.isFinite(max) && max > 0 ? max : 1;
    let stroke = "", area = "", previous = null;
    for (const p of model.points) {
      const v = value(p);
      if (!isNonNeg(v)) { previous = null; continue; }
      const x = (model.position(p) * 600).toFixed(2);
      const y = (180 - v * 175 / safeMax).toFixed(2);
      const restart = previous && previous.startedAt && p.startedAt && +previous.startedAt !== +p.startedAt;
      const join = previous && !restart && (+p.measuredAt - +previous.measuredAt) <= model.cadence * 1.5;
      const point = x + " " + y;
      stroke += join ? "L" + point : "M" + point + "h0.01";
      if (join) area += "L" + point;
      else area += (area ? "V180Z" : "") + "M" + x + " 180L" + point;
      previous = p;
    }
    return { stroke, area: area ? area + "V180Z" : "" };
  }

  function strip(container, model) {
    const stripEl = node("div", "ph-strip");
    stripEl.setAttribute("aria-hidden", "true");
    const labels = { true: "جاهزة", false: "غير جاهزة", null: "لا قياس" };
    for (const state of model.buckets) {
      const normalized = state === null || state === undefined ? null : Boolean(state);
      const mark = node("span", normalized === null ? "gap" : normalized ? "up" : "down");
      mark.title = labels[normalized];
      stripEl.append(mark);
    }
    const measured = model.points.filter(p => p.ready !== null && p.ready !== undefined);
    const count = measured.filter(p => p.ready).length;
    const summary = node("div", "ph-key");
    summary.append(node("span", "", "الجاهزية الداخلية"), node("bdi", "", measured.length ? count + " / " + measured.length : "غير مقاسة"));
    if (model.buckets.includes(null)) summary.append(node("span", "ph-gap", "فجوات"));
    container.append(stripEl, summary);
  }

  const compactMs = v => !isNonNeg(v) ? "—" : (v > 0 && v < 0.1 ? "<0.1" : String(+v.toFixed(1))) + " ms";
  const p95 = v => isNonNeg(v) && v >= 60000 ? "≥60 s" : compactMs(v);
  function seriesFor(db) {
    return db
      ? [{ key: "mean", label: "فحص القاعدة", get: p => p.databaseReady && isNonNeg(p.responseMs) ? p.responseMs : null, format: compactMs }]
      : [{ key: "mean", label: "المتوسط", get: p => isNonNeg(p.httpMeanMs) ? p.httpMeanMs : null, format: compactMs },
        { key: "p95", label: "P95 تقديري", get: p => isNonNeg(p.httpP95Ms) ? p.httpP95Ms : null, format: p95 }];
  }

  function drawPlot(container, model, data, series, readings) {
    let maxValue = 0;
    for (const p of readings) {
      for (const s of series) {
        const val = s.get(p);
        if (isNonNeg(val) && val > maxValue) maxValue = val;
      }
    }
    const step = 10 ** Math.floor(Math.log10(maxValue || 1));
    const max = Math.max(step, Math.ceil(maxValue / step) * step);
    const plot = node("div", "ph-plot");
    const scale = node("div", "ph-scale");
    for (const ratio of [1, 2 / 3, 1 / 3, 0]) scale.append(node("span", "", String(Number((max * ratio).toPrecision(3)))));
    const svg = vector("svg", { viewBox: "0 0 600 180", preserveAspectRatio: "none", "aria-hidden": "true" });
    svg.append(vector("path", { class: "ph-grid", d: "M0 5H600M0 63.33H600M0 121.67H600M0 180H600" }));
    for (const s of series) {
      const paths = plotLine(model, s.get, max);
      if (!paths.stroke) continue;
      const gradient = vector("linearGradient", { id: "ph-" + s.key, x2: 0, y2: 1, class: "ph-" + s.key });
      gradient.append(vector("stop", { offset: 0, "stop-color": "currentColor", "stop-opacity": 0.32 }),
                      vector("stop", { offset: 1, "stop-color": "currentColor", "stop-opacity": 0.01 }));
      svg.append(gradient, vector("path", { d: paths.area, fill: "url(#ph-" + s.key + ")" }),
        vector("path", { d: paths.stroke, class: "ph-line ph-" + s.key, "vector-effect": "non-scaling-stroke" }));
    }
    const cursor = vector("path", { class: "ph-cursor" });
    svg.append(cursor);
    const axis = node("div", "ph-axis");
    for (let i = 0; i <= 4; i++) {
      const date = new Date(model.start + model.duration * i / 4);
      const parts = typeof data.timeParts === "function" ? data.timeParts(date, data.now) : null;
      const local = data.zone === "casablanca" && parts && parts.casablancaClock;
      const stamp = local || (parts && parts.utc) || "";
      let label = "";
      if (model.duration > 86400000) {
        label = local ? stamp.slice(0, 5) : stamp.slice(5, 10);
      } else {
        const m = stamp.match(/\d\d:\d\d/);
        label = m ? m[0] : stamp;
      }
      axis.append(node("span", "", label));
    }
    const readout = node("output", "ph-sample");
    readout.setAttribute("for", "pulse-trace-index");
    const slider = node("input", "ph-slider");
    slider.setAttribute("id", "pulse-trace-index");
    slider.type = "range";
    slider.min = 0;
    slider.max = readings.length - 1;
    slider.disabled = readings.length === 1;
    slider.setAttribute("aria-label", "استعراض عينات زمن الاستجابة");
    function inspect(i) {
      const p = readings[i];
      if (!p) return;
      slider.value = String(i);
      cursor.setAttribute("d", "M" + (model.position(p) * 600).toFixed(2) + " 5V180");
      const stampText = typeof data.stamp === "function" && p.time ? data.stamp(p.time) : "";
      const parts = [];
      if (stampText) {
        parts.push(stampText);
        const timeEl = node("bdi", "", stampText);
        if (data.zone === "utc") {
          timeEl.setAttribute("dir", "ltr");
          timeEl.setAttribute("lang", "en");
        }
        readout.replaceChildren(timeEl);
      } else {
        readout.replaceChildren();
      }
      for (const s of series) {
        const val = s.get(p);
        if (!isNonNeg(val)) continue;
        const formatted = s.format(val);
        parts.push(s.label + " " + formatted);
        const item = node("span", "ph-sample-item ph-" + s.key);
        item.append(node("span", "", s.label + " "), node("bdi", "", formatted));
        readout.append(item);
      }
      slider.setAttribute("aria-valuetext", parts.join(" · "));
    }
    slider.oninput = () => inspect(Number(slider.value));
    svg.onpointerdown = svg.onpointermove = e => {
      if (!e || typeof svg.getBoundingClientRect !== "function") return;
      const rect = svg.getBoundingClientRect();
      if (!rect || !Number.isFinite(rect.width) || rect.width <= 0) return;
      const fraction = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      const time = model.start + model.duration * fraction;
      let i = 0;
      while (i + 1 < readings.length && (time - +readings[i].measuredAt) > (+readings[i + 1].measuredAt - time)) i++;
      inspect(i);
    };
    inspect(readings.length - 1);
    plot.append(scale, svg, axis);
    container.append(plot, slider, readout);
  }

  function render(data) {
    const trace = document.getElementById("pulse-trace");
    const stripEl = document.getElementById("pulse-strip");
    const values = document.getElementById("pulse-values");
    const heading = document.getElementById("pulse-title");
    if (!data || !trace || !stripEl || !values || !heading) return;
    stripEl.replaceChildren();
    trace.replaceChildren();
    values.replaceChildren();
    const history = data.history;
    const endMs = data.now != null ? +data.now : NaN;
    const model = history?.state === "ok" ? timeline(history, endMs) : null;
    if (model?.points.length) strip(stripEl, model);
    const db = model?.points.some(p => p.databaseReady && isNonNeg(p.responseMs)) &&
      !model.points.some(p => isNonNeg(p.httpP95Ms) || isNonNeg(p.httpMeanMs));
    const series = seriesFor(db);
    const readings = model?.points.filter(p => series.some(s => isNonNeg(s.get(p))));
    // Reuse the existing snapshot metrics and their clear-on-logout behavior
    // instead of filling an empty chart with a synthetic time series.
    const metrics = document.getElementById("pulse-snapshot");
    const overview = document.getElementById("pulse-overview");
    if (metrics) {
      if (readings?.length) {
        if (overview) overview.after(metrics);
      } else {
        trace.after(metrics);
      }
    }
    heading.textContent = db ? "زمن فحص قاعدة البيانات" : "زمن استجابة التطبيق";
    const dbReady = data.view?.databaseReady === true;
    const current = db
      ? [dbReady ? data.view?.responseMs : null]
      : [data.performance?.meanMs, data.performance?.p95Ms];
    series.forEach((s, i) => {
      const value = node("div", "ph-value ph-" + s.key);
      const raw = current[i];
      value.append(node("span", "", s.label), node("bdi", "", isNonNeg(raw) ? s.format(raw) : "غير متوفر"));
      values.append(value);
    });
    if (readings?.length) {
      drawPlot(trace, model, data, series, readings);
    } else {
      heading.textContent = "آخر قراءة";
      if (current.every(v => !isNonNeg(v))) {
        values.replaceChildren(node("span", "ph-no-requests",
          data.performance?.requestCount === 0 ? "لا طلبات " + (data.observation || "في نافذة القياس") : "زمن الاستجابة غير متوفر"));
      }
      const reason = data.historyState === "pending" ? "بانتظار عينات التاريخ" :
        history?.state === "disabled" ? "التسجيل التاريخي غير مفعّل. يتطلب قاعدة مراقبة مستقلة وتفعيل التسجيل على الخادم." :
        !history || history.state === "unavailable" ? "تعذّرت قراءة التاريخ" : "لا عينات زمنية لهذه الفترة";
      trace.append(node("p", "ph-empty", reason));
    }
  }
  globalThis.renderPulseHistory = render;
})();
