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

  function timeline(history, end) {
    const duration = history.windowMs;
    const start = end - duration;
    const cadence = Math.max(history.intervalMs, duration / Math.max(1, history.limit - 1));
    const points = history.points.filter(p => p.measuredAt >= start && p.measuredAt <= end + 5000);
    const buckets = Array(Math.max(1, Math.min(60, Math.ceil(duration / cadence)))).fill(null);
    const position = p => Math.min(1, (p.measuredAt - start) / duration);
    for (const p of points) {
      const i = Math.min(buckets.length - 1, Math.floor(position(p) * buckets.length));
      // A failure takes precedence over a success in the same display interval.
      if (p.ready !== null) buckets[i] = buckets[i] !== false && p.ready;
    }
    return { start, end, duration, points, buckets, cadence, position };
  }

  function plotLine(model, value, max) {
    let stroke = "", area = "", previous = null;
    for (const p of model.points) {
      const v = value(p);
      if (v == null) { previous = null; continue; }
      const x = (model.position(p) * 600).toFixed(2);
      const y = (180 - v * 175 / max).toFixed(2);
      const restart = previous && previous.startedAt && p.startedAt && +previous.startedAt !== +p.startedAt;
      const join = previous && !restart && p.measuredAt - previous.measuredAt <= model.cadence * 1.5;
      const point = x + " " + y;
      stroke += join ? "L" + point : "M" + point + "h0.01";
      if (join) area += "L" + point;
      else area += (area ? "V180Z" : "") + "M" + x + " 180L" + point;
      previous = p;
    }
    return { stroke, area: area ? area + "V180Z" : "" };
  }

  function strip(container, model) {
    const strip = node("div", "ph-strip");
    strip.setAttribute("aria-hidden", "true");
    const labels = { true: "جاهزة", false: "غير جاهزة", null: "لا قياس" };
    for (const state of model.buckets) {
      const mark = node("span", state === null ? "gap" : state ? "up" : "down");
      mark.title = labels[state];
      strip.append(mark);
    }
    const measured = model.points.filter(p => p.ready !== null);
    const count = measured.filter(p => p.ready).length;
    const summary = node("div", "ph-key");
    summary.append(node("span", "", "الجاهزية الداخلية"), node("bdi", "", measured.length ? count + " / " + measured.length : "غير مقاسة"));
    if (model.buckets.includes(null)) summary.append(node("span", "ph-gap", "فجوات"));
    container.append(strip, summary);
  }

  const compactMs = v => v == null ? "—" : (v > 0 && v < 0.1 ? "<0.1" : String(+v.toFixed(1))) + " ms";
  const p95 = v => v >= 60000 ? "≥60 s" : compactMs(v);
  function seriesFor(db) {
    return db
      ? [{ key: "mean", label: "فحص القاعدة", get: p => p.databaseReady ? p.responseMs : null, format: compactMs }]
      : [{ key: "mean", label: "المتوسط", get: p => p.httpMeanMs, format: compactMs },
        { key: "p95", label: "P95 تقديري", get: p => p.httpP95Ms, format: p95 }];
  }

  function drawPlot(container, model, data, series, readings) {
    const maxValue = Math.max(...readings.flatMap(p => series.map(s => s.get(p) ?? 0)));
    const step = 10 ** Math.floor(Math.log10(maxValue || 1));
    const max = Math.max(step, Math.ceil(maxValue / step) * step);
    const plot = node("div", "ph-plot");
    const scale = node("div", "ph-scale");
    for (const ratio of [1, 2/3, 1/3, 0]) scale.append(node("span", "", Number((max * ratio).toPrecision(3))));
    const svg = vector("svg", {viewBox:"0 0 600 180", preserveAspectRatio:"none", "aria-hidden":"true"});
    svg.append(vector("path", { class:"ph-grid", d:"M0 5H600M0 63.33H600M0 121.67H600M0 180H600" }));
    for (const s of series) {
      const paths = plotLine(model, s.get, max);
      if (!paths.stroke) continue;
      const gradient = vector("linearGradient", {id:"ph-" + s.key, x2:0, y2:1, class:"ph-" + s.key});
      gradient.append(vector("stop", {offset:0,"stop-color":"currentColor","stop-opacity":0.32}),
                      vector("stop", {offset:1,"stop-color":"currentColor","stop-opacity":0.01}));
      svg.append(gradient, vector("path", {d:paths.area, fill:"url(#ph-" + s.key + ")"}),
        vector("path", {d:paths.stroke, class:"ph-line ph-" + s.key, "vector-effect":"non-scaling-stroke"}));
    }
    const cursor = vector("path", { class:"ph-cursor" });
    svg.append(cursor);
    const axis = node("div", "ph-axis");
    for (let i = 0; i <= 4; i++) {
      const date = new Date(model.start + model.duration * i / 4);
      const parts = data.timeParts(date, data.now);
      const local = data.zone === "casablanca" && parts.casablancaClock;
      const stamp = local || parts.utc;
      const label = model.duration > 86400000
        ? local ? stamp.slice(0,5) : stamp.slice(5,10)
        : stamp.match(/\d\d:\d\d/)[0];
      axis.append(node("span", "", label));
    }
    const readout = node("output", "ph-sample");
    const slider = node("input", "ph-slider");
    slider.type = "range";
    slider.min = 0;
    slider.max = readings.length - 1;
    slider.disabled = readings.length === 1;
    slider.setAttribute("aria-label", "استعراض عينات زمن الاستجابة");
    function inspect(i) {
      const p = readings[i];
      slider.value = i;
      cursor.setAttribute("d", "M" + model.position(p)*600 + " 5V180");
      readout.replaceChildren(node("bdi", "", data.stamp(p.time)));
      for (const s of series) readout.append(node("bdi", "ph-" + s.key, s.format(s.get(p))));
      slider.setAttribute("aria-valuetext", Array.from(readout.children, el => el.textContent).join(" · "));
    }
    slider.oninput = () => inspect(Number(slider.value));
    svg.onpointerdown = svg.onpointermove = e => {
      const rect = svg.getBoundingClientRect();
      const time = model.start + model.duration * (e.clientX - rect.left) / rect.width;
      let i = 0;
      while (i + 1 < readings.length && (time - readings[i].measuredAt) > (readings[i+1].measuredAt - time)) i++;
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
    stripEl.replaceChildren();
    trace.replaceChildren();
    values.replaceChildren();
    const history = data.history;
    const model = history?.state === "ok" ? timeline(history, +data.now) : null;
    if (model?.points.length) strip(stripEl, model);
    const db = model?.points.some(p => p.databaseReady && p.responseMs != null) &&
      !model.points.some(p => p.httpP95Ms != null || p.httpMeanMs != null);
    const series = seriesFor(db);
    const readings = model?.points.filter(p => series.some(s => s.get(p) != null));
    // Reuse the existing snapshot metrics and their clear-on-logout behavior
    // instead of filling an empty chart with a synthetic time series.
    const metrics = document.getElementById("pulse-snapshot");
    if (metrics) {
      if (readings?.length) document.getElementById("pulse-overview").after(metrics);
      else trace.after(metrics);
    }
    heading.textContent = db ? "زمن فحص قاعدة البيانات" : "زمن استجابة التطبيق";
    const current = db ? [data.view.responseMs] : [data.performance?.meanMs, data.performance?.p95Ms];
    series.forEach((s, i) => {
      const value = node("div", "ph-value ph-" + s.key);
      value.append(node("span", "", s.label), node("bdi", "", s.format(current[i])));
      values.append(value);
    });
    if (readings?.length) {
      drawPlot(trace, model, data, series, readings);
    } else {
      heading.textContent = "آخر قراءة";
      if (current.every(v => v == null)) {
        values.replaceChildren(node("span", "ph-no-requests",
          data.performance?.requestCount === 0 ? "لا طلبات " + data.observation : "زمن الاستجابة غير متوفر"));
      }
      const reason = data.historyState === "pending" ? "بانتظار عينات التاريخ" :
        history?.state === "disabled" ? "التسجيل التاريخي غير مفعّل. يتطلب قاعدة مراقبة مستقلة وتفعيل التسجيل على الخادم." :
        !history || history.state === "unavailable" ? "تعذّرت قراءة التاريخ" : "لا عينات زمنية لهذه الفترة";
      trace.append(node("p", "ph-empty", reason));
    }
  }
  globalThis.renderPulseHistory = render;
})();
