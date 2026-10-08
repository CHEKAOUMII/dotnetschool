export default async function workflow(host) {
  const args = (host && host.args) || {};
  const planPath = args.planPath || "D:/Projects/dotnetschool/dotnet-migration-plan.md";
  const origPath = args.origPath || "D:/Projects/gestionScholaire3";
  const workspace = args.workspace || "D:/Projects/dotnetschool";
  const patchesDir = workspace + "/.workflow/patches";
  const suggestedPkgFile = workspace + "/.workflow/work-packages-10.json";
  const notes = [];
  const doPhase = (typeof phase === "function") ? phase : ((host && typeof host.phase === "function") ? host.phase.bind(host) : null);
  const doLog = (typeof log === "function") ? log : ((host && typeof host.log === "function") ? host.log.bind(host) : null);
  const sayPhase = (t) => { try { if (doPhase) doPhase(t); } catch (e) {} };
  const sayLog = (m) => { try { if (doLog) doLog(m); } catch (e) {} };
  const splitSchema = {
    type: "object",
    required: ["complete", "packagesFile", "packageIds", "evidence", "unresolved"],
    properties: {
      complete: { type: "boolean" },
      packagesFile: { type: "string" },
      packageIds: { type: "array", items: { type: "string" } },
      evidence: { type: "array", items: { type: "string" } },
      unresolved: { type: "array", items: { type: "string" } }
    }
  };
  const implSchema = {
    type: "object",
    required: ["complete", "packageId", "worktree", "patchPath", "filesChanged", "build", "tests", "evidence", "unresolved"],
    properties: {
      complete: { type: "boolean" },
      packageId: { type: "string" },
      worktree: { type: "string" },
      patchPath: { type: "string" },
      filesChanged: { type: "array", items: { type: "string" } },
      build: { type: "string" },
      tests: { type: "string" },
      evidence: { type: "array", items: { type: "string" } },
      unresolved: { type: "array", items: { type: "string" } }
    }
  };
  const synthSchema = {
    type: "object",
    required: ["complete", "evidence", "unresolved"],
    properties: {
      complete: { type: "boolean" },
      evidence: { type: "array", items: { type: "string" } },
      unresolved: { type: "array", items: { type: "string" } }
    }
  };
  sayPhase("Split migration plan");
  sayLog("Splitter reads plan and writes 10 work packages");
  const scoutInput = "You are the migration splitter. Plan: " + planPath + ". Original app (read-only reference, do NOT write there): " + origPath + ". Workspace: " + workspace + ". Steps: 1) Read FULL plan file. 2) List top-level of orig app and workspace (incl dotfiles); inspect sln/csproj/README. 3) Split ENTIRE plan into EXACTLY 10 disjoint packages covering all steps (split big modules; group small ones; note dependsOn; keep file sets disjoint). 4) Create workspace/.workflow, write detailed JSON array of 10 {id,title,scope,tasks,files,dependsOn,verify} to " + suggestedPkgFile + ". Use short safe ids (lowercase letters, numbers, dashes only). 5) Return complete, packagesFile (abs fwd-slash path), packageIds (10 ids), evidence (max 5 short: plan summary, orig stack, workspace state, split rationale), unresolved (gaps). Data under 3KB. Split only; do NOT implement.";
  let scout = null;
  try {
    scout = await host.agent({ input: scoutInput, schema: splitSchema, label: "splitter" });
  } catch (e) {
    notes.push("splitter threw");
    scout = null;
  }
  let packagesFile = null;
  let packageIds = [];
  let scoutRef = null;
  if (scout === null) {
    notes.push("splitter: null result");
  } else if (scout.error_kind) {
    notes.push("splitter error: " + scout.error_kind);
    scoutRef = scout.ref || null;
  } else if (scout.kind === "not_admitted") {
    notes.push("splitter not admitted");
  } else {
    scoutRef = scout.ref || null;
    if (scout.dataSpilledForSize === true) notes.push("splitter spilled at " + scoutRef);
    const d = (scout.data && typeof scout.data === "object") ? scout.data : null;
    if (d && typeof d.packagesFile === "string" && d.packagesFile.length > 0 && Array.isArray(d.packageIds) && d.packageIds.length === 10) {
      packagesFile = d.packagesFile;
      packageIds = d.packageIds.map(function (x) { return String(x); });
    } else {
      notes.push("splitter unusable; fallback split");
    }
    if (d && Array.isArray(d.unresolved)) {
      d.unresolved.filter(Boolean).slice(0, 3).forEach(function (u) { notes.push("splitter gap: " + String(u).slice(0, 200)); });
    }
  }
  let fallback = false;
  if (!packagesFile || packageIds.length !== 10) {
    fallback = true;
    notes.push("fallback: index-based 10-way split");
    packageIds = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
  }
  const workerInputs = packageIds.map(function (pid, idx) {
    if (fallback) {
      return "You are migration worker " + idx + "/10 (fallback, no packages file). Plan (read-only): " + planPath + ". Orig app (read-only, do NOT write there): " + origPath + ". Patches dir (shared, write ONLY your file): " + patchesDir + ". Steps: 1) Read FULL plan; deterministically split into 10 parts by top-level order; implement ONLY part " + idx + " (0-based). 2) Read needed orig files. 3) Implement in YOUR isolated worktree only. 4) Build/test touched projects if feasible (dotnet build/test), one-liner each. 5) Mkdir patches dir; if git: git add -A, git diff --cached > " + patchesDir + "/pkg-" + idx + ".patch, leave staged, DO NOT commit/push; else skip patch. 6) Return complete, packageId '" + idx + "', worktree (git rev-parse --show-toplevel or pwd), patchPath, filesChanged (max 20 rel paths), build, tests, evidence (max 5 short), unresolved. Data under 3KB. Stay in your part.";
    }
    return "You are migration worker, package '" + pid + "' (" + idx + "/10). Plan (read-only): " + planPath + ". Orig app (read-only, do NOT write there): " + origPath + ". Packages file (shared read-only): " + packagesFile + ". Patches dir (shared, write ONLY your file): " + patchesDir + ". Steps: 1) Read packages file; find package id '" + pid + "' (or array index " + idx + " if id mismatches); implement ONLY it. 2) Read needed plan sections + orig files. 3) Implement in YOUR isolated worktree only. 4) Build/test touched projects if feasible (dotnet build/test), one-liner each. 5) Mkdir patches dir; if git: git add -A, git diff --cached > " + patchesDir + "/pkg-" + idx + ".patch, leave staged, DO NOT commit/push; else skip patch. 6) Return complete, packageId '" + pid + "', worktree (git rev-parse --show-toplevel or pwd), patchPath, filesChanged (max 20 rel paths), build, tests, evidence (max 5 short), unresolved. Data under 3KB. Do NOT touch other packages files.";
  });
  sayPhase("Implement x10");
  sayLog("Launching 10 isolated implementers");
  const reports = await host.parallel(workerInputs.map(function (input, idx) {
    return { input: input, schema: implSchema, isolation: true, label: "pkg-" + idx };
  }));
  const compacted = reports.map(function (r, idx) {
    const pid = packageIds[idx] || String(idx);
    const scope = "pkg-" + idx + ":" + pid;
    if (r === null) return { scope: scope, ref: null, complete: false, packageId: pid, worktree: "", patchPath: "", filesChanged: [], build: "", tests: "", evidence: [], unresolved: [scope + ": null result"], spilled: false };
    if (r.dataSpilledForSize === true) {
      notes.push(scope + ": spilled large at " + r.ref);
      return { scope: scope, ref: r.ref || null, complete: false, packageId: pid, worktree: "", patchPath: "", filesChanged: [], build: "", tests: "", evidence: [], unresolved: [], spilled: true, submittedBytes: r.submittedPayloadBytes, submittedChars: r.submittedPayloadChars };
    }
    if (r.error_kind) return { scope: scope, ref: r.ref || null, complete: false, packageId: pid, worktree: "", patchPath: "", filesChanged: [], build: "", tests: "", evidence: [], unresolved: [scope + ": " + r.error_kind], spilled: false };
    if (r.kind === "not_admitted") return { scope: scope, ref: r.ref || null, complete: false, packageId: pid, worktree: "", patchPath: "", filesChanged: [], build: "", tests: "", evidence: [], unresolved: [scope + ": not_admitted"], spilled: false };
    const d = (r.data && typeof r.data === "object") ? r.data : null;
    if (!d) return { scope: scope, ref: r.ref || null, complete: false, packageId: pid, worktree: "", patchPath: "", filesChanged: [], build: "", tests: "", evidence: [], unresolved: [scope + ": missing data"], spilled: false };
    const files = Array.isArray(d.filesChanged) ? d.filesChanged.filter(Boolean).map(String).slice(0, 20) : [];
    const ev = Array.isArray(d.evidence) ? d.evidence.filter(Boolean).map(String).slice(0, 5) : [];
    const un = Array.isArray(d.unresolved) ? d.unresolved.filter(Boolean).map(String) : [];
    const complete = d.complete === true && un.length === 0;
    return { scope: scope, ref: r.ref || null, complete: complete, packageId: String(d.packageId || pid), worktree: String(d.worktree || ""), patchPath: String(d.patchPath || ""), filesChanged: files, build: String(d.build || ""), tests: String(d.tests || ""), evidence: ev, unresolved: complete ? [] : (un.length ? un : [scope + ": incomplete"]), spilled: false };
  });
  const refs = compacted.map(function (c) { return c.ref; }).filter(Boolean);
  if (scoutRef) refs.unshift(scoutRef);
  const open = compacted.reduce(function (acc, c) { return acc.concat(c.unresolved); }, []);
  const patches = compacted.map(function (c) { return c.patchPath; }).filter(Boolean);
  const worktrees = compacted.map(function (c) { return c.worktree; }).filter(Boolean);
  const small = compacted.map(function (c) { return { scope: c.scope, complete: c.complete, packageId: c.packageId, worktree: c.worktree, patchPath: c.patchPath, files: c.filesChanged.length, build: c.build.slice(0, 100), tests: c.tests.slice(0, 100), unresolved: c.unresolved.slice(0, 3) }; });
  sayPhase("Synthesize");
  sayLog("Integrator consolidates 10 reports");
  const synthInput = "Synthesize 10 migration worker reports. Refs: " + refs.join(" ") + ". Compact: " + JSON.stringify({ fallback: fallback, packagesFile: packagesFile, reports: small, notes: notes.slice(0, 6) }) + ". Consolidate per-package done/failed, patch paths, worktree paths, merge order, conflicts/risks, build/test summary, manual leftovers. Inspect refs as needed. Return complete, evidence (max 10 short lines), unresolved (failures, missing patches, conflicts, unverified).";
  let synthesis = null;
  try {
    synthesis = await host.agent({ input: synthInput, schema: synthSchema, label: "integrator" });
  } catch (e) {
    notes.push("integrator threw");
    synthesis = null;
  }
  let synthComplete = false;
  let synthEvidence = [];
  let synthUnresolved = [];
  let synthRef = null;
  let synthText = "";
  if (synthesis === null) {
    notes.push("integrator: null result");
    synthUnresolved.push("integrator null");
  } else if (synthesis.error_kind) {
    notes.push("integrator error: " + synthesis.error_kind);
    synthRef = synthesis.ref || null;
    synthText = synthesis.text || "";
    synthUnresolved.push("integrator " + synthesis.error_kind);
  } else {
    synthRef = synthesis.ref || null;
    synthText = synthesis.text || "";
    if (synthesis.dataSpilledForSize === true) notes.push("integrator spilled at " + synthRef);
    const sd = (synthesis.data && typeof synthesis.data === "object") ? synthesis.data : null;
    if (sd) {
      synthEvidence = Array.isArray(sd.evidence) ? sd.evidence.filter(Boolean).map(String) : [];
      synthUnresolved = Array.isArray(sd.unresolved) ? sd.unresolved.filter(Boolean).map(String) : [];
      synthComplete = sd.complete === true && synthEvidence.length > 0 && synthUnresolved.length === 0;
      if (!synthComplete && synthUnresolved.length === 0) synthUnresolved.push("integrator incomplete");
    } else {
      synthUnresolved.push("integrator missing data");
    }
  }
  const unresolved = open.concat(synthUnresolved);
  return { status: unresolved.length > 0 || notes.length > 0 ? "partial" : "complete", ref: synthRef, text: synthText, fallback: fallback, packagesFile: packagesFile, patches: patches, worktrees: worktrees, reports: small, reportRefs: refs, unresolved: unresolved, notes: notes };
}