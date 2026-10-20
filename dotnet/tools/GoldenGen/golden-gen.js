'use strict';
/**
 * F13 GoldenGen: require() original Electron JS modules and emit golden fixtures.
 *
 * Usage: ELECTRON_REPO=<path> ELECTRON_BASELINE_TAG=<tag> node golden-gen.js [outDir]
 * Defaults: repo = D:/Projects/gestionScholaire3 (sibling checkout), out = ../../fixtures/golden
 *
 * Every engine block is guarded: if the expected export is missing (engine moved
 * during the Electron freeze), the engine is recorded as skipped in manifest.json
 * instead of failing the whole run.
 */

const crypto = require('crypto');
const fs = require('fs');
const path = require('path');

const ELECTRON_REPO = process.env.ELECTRON_REPO || 'D:/Projects/gestionScholaire3';
const BASELINE_TAG = process.env.ELECTRON_BASELINE_TAG || 'unpinned';
const OUT_DIR = path.resolve(process.argv[2] || path.join(__dirname, '..', '..', 'fixtures', 'golden'));
const ONLY = process.env.GOLDEN_ONLY
    ? new Set(process.env.GOLDEN_ONLY.split(',').map((name) => name.trim()).filter(Boolean))
    : null;

const manifest = {
    generatedAtUtc: new Date().toISOString(),
    electronRepo: ELECTRON_REPO,
    baselineTag: BASELINE_TAG,
    engines: {},
};

// Regenerating one engine must not drop the other engines from the manifest.
const existingManifestPath = path.join(OUT_DIR, 'manifest.json');
if (ONLY && fs.existsSync(existingManifestPath)) {
    try {
        const previous = JSON.parse(fs.readFileSync(existingManifestPath, 'utf8'));
        manifest.engines = previous.engines || {};
        if (previous.baselineTag) manifest.baselineTag = previous.baselineTag;
    } catch {
        // A corrupt manifest is replaced wholesale by the current run.
    }
}

function req(rel) {
    return require(path.join(ELECTRON_REPO, rel));
}

function emit(name, cases, extra) {
    fs.mkdirSync(OUT_DIR, { recursive: true });
    const file = path.join(OUT_DIR, `${name}.json`);
    const payload = Object.assign(
        { engine: name, baselineTag: BASELINE_TAG },
        extra || {},
        { cases });
    const json = JSON.stringify(payload, null, 2);
    fs.writeFileSync(file, json);
    manifest.engines[name] = {
        file: `${name}.json`,
        cases: cases.length,
        skipped: false,
        sha256: crypto.createHash('sha256').update(json).digest('hex'),
    };
    console.log(`golden: ${name}: ${cases.length} cases -> ${file}`);
}

function skip(name, reason) {
    manifest.engines[name] = { cases: 0, skipped: true, reason };
    console.log(`golden: ${name}: SKIPPED (${reason})`);
}

function run(name, fn) {
    if (ONLY && !ONLY.has(name)) {
        return;
    }

    try {
        const result = fn();
        const cases = Array.isArray(result) ? result : result && result.cases;
        const extra = Array.isArray(result) || !result ? null : result.extra;
        if (!cases || cases.length === 0) skip(name, 'no cases produced');
        else emit(name, cases, extra);
    } catch (err) {
        skip(name, String((err && err.message) || err));
    }
}

function callToJson(fn, input) {
    // Clone through JSON so Error objects / undefined serialize deterministically.
    try {
        const out = fn(input);
        return { input, output: JSON.parse(JSON.stringify(out === undefined ? null : out)) };
    } catch (err) {
        return { input, error: { code: err && err.code ? String(err.code) : null, message: String((err && err.message) || err) } };
    }
}

// ── student-risk: computeStudentRisk({generalAverage, subjectAverages, justifiedHours, unjustifiedHours, ...}) ──
run('risk', () => {
    const risk = req('js/student-risk.js');
    if (typeof risk.computeStudentRisk !== 'function') throw new Error('computeStudentRisk missing');
    const avgs = [null, 0, 4.99, 5, 9.99, 10, 11.99, 12, 13.99, 14, 15.99, 16, 20];
    const unjust = [0, 2, 10, 30, 60];
    const cases = [];
    for (const avg of avgs) {
        for (const u of unjust) {
            cases.push(callToJson(
                (i) => risk.computeStudentRisk(i),
                { generalAverage: avg, subjectAverages: avg === null ? [] : [avg, avg], justifiedHours: 0, unjustifiedHours: u }));
        }
    }
    // scheduledHours present/absent + disciplinePenalties default 0 (§6).
    for (const sched of [undefined, 30]) {
        for (const d of [undefined, 0, 3]) {
            const input = { generalAverage: 11, subjectAverages: [11], justifiedHours: 1, unjustifiedHours: 5 };
            if (sched !== undefined) input.scheduledHours = sched;
            if (d !== undefined) input.disciplinePenalties = d;
            cases.push(callToJson((i) => risk.computeStudentRisk(i), input));
        }
    }
    cases.push(callToJson((i) => risk.computeStudentRisk(i), {}));
    return cases;
});

// ── bm-scoring ──
run('bm', () => {
    const bm = req('js/bm-scoring.js');
    if (typeof bm.computeBmScore !== 'function') throw new Error('computeBmScore missing');
    const cases = [];
    const ecoKeys = bm.ECO_TABLE && bm.ECO_TABLE.eco_status ? Object.keys(bm.ECO_TABLE.eco_status) : ['مستقر', 'هش', 'صعب'];
    const incKeys = bm.ECO_TABLE && bm.ECO_TABLE.income_source ? Object.keys(bm.ECO_TABLE.income_source) : ['راتب', 'تجارة', 'بدون دخل'];
    for (const eco of ecoKeys) {
        for (const inc of incKeys) {
            for (const km of [0, 5, 25]) {
                cases.push(callToJson(
                    (i) => bm.computeBmScore('economic', i),
                    { eco_status: eco, income_source: inc, distance_km: km, support_programs: [], unmet_needs: [] }));
            }
        }
    }
    cases.push(callToJson((i) => bm.computeBmScore('economic', i), {}));
    // followup: numeric counters + actions_taken array.
    for (const calls of [0, 1, 5]) {
        for (const meetings of [0, 2]) {
            cases.push(callToJson(
                (i) => bm.computeBmScore('followup', i),
                { calls_count: calls, meetings_count: meetings, actions_taken: calls > 0 ? ['call'] : [] }));
        }
    }
    cases.push(callToJson((i) => bm.computeBmScore('followup', i), {}));
    // guidance: alignment_score 0..100.
    for (const align of [0, 25, 50, 75, 100]) {
        cases.push(callToJson((i) => bm.computeBmScore('guidance', i), { alignment_score: align }));
    }
    cases.push(callToJson((i) => bm.computeBmScore('guidance', i), {}));
    // social/health dispatched with empty + unknown-axis passthrough.
    cases.push(callToJson((i) => bm.computeBmScore('social', i), {}));
    cases.push(callToJson((i) => bm.computeBmScore('health', i), {}));
    cases.push(callToJson((i) => bm.computeBmScore('nope', i), { a: 1 }));
    return cases;
});

// ── student-averages ──
run('student-averages', () => {
    // js/cc-rules.js is a browser script with no module.exports, so evaluate it
    // in the current global context. student-averages.js resolves its helpers
    // from globalThis, and without this it silently returns MISSING_AVERAGE_ENGINE
    // (H14: the old fixture pinned only that fallback, never a computed average).
    const labels = req('js/data/ma-education-labels.js');
    if (labels && typeof labels.normalizeSubjectName === 'function') {
        globalThis.normalizeSubjectName = labels.normalizeSubjectName;
    }
    const vm = require('vm');
    vm.runInThisContext(fs.readFileSync(path.join(ELECTRON_REPO, 'js', 'cc-rules.js'), 'utf8'), {
        filename: 'cc-rules.js'
    });

    const avg = req('js/student-averages.js');
    if (typeof avg.computeStudentAverages !== 'function') throw new Error('computeStudentAverages missing');

    const math = '\u0627\u0644\u0631\u064a\u0627\u0636\u064a\u0627\u062a';
    const arabic = '\u0627\u0644\u0644\u063a\u0629 \u0627\u0644\u0639\u0631\u0628\u064a\u0629';
    const activity = ' (\u0627\u0644\u0623\u0646\u0634\u0637\u0629 \u0627\u0644\u0645\u0646\u062f\u0645\u062c\u0629)';

    // Rule-set context: explicit cycle/level, branch-derived stream. The MATH
    // coefficient differs by stream (7 for "sciences", 3 for the wildcard), so a
    // port that ignores the branch cannot match both expectations.
    const context = {
        cycleCode: 'secondary_qualifiant',
        levelCode: '2BAC',
        schoolYear: '2024/2025',
        ruleSet: {
            ruleSet: { id: 1, revision: 1 },
            rows: {
                coefficients: [
                    { cycle_code: 'secondary_qualifiant', level_code: '2BAC', stream_code: 'sciences', subject_code: 'MATH', coefficient: 7, source: 'official' },
                    { cycle_code: 'secondary_qualifiant', level_code: '2BAC', stream_code: '*', subject_code: 'MATH', coefficient: 3, source: 'official' },
                    { cycle_code: 'secondary_qualifiant', level_code: '2BAC', stream_code: '*', subject_code: 'ARABIC', coefficient: 3, source: 'official' }
                ],
                examCounts: [],
                weights: [
                    { cycle_code: 'secondary_qualifiant', subject_code: 'MATH', exam_weight_bps: 7500, activity_weight_bps: 2500, source: 'official' },
                    { cycle_code: 'secondary_qualifiant', subject_code: 'ARABIC', exam_weight_bps: 7500, activity_weight_bps: 2500, source: 'official' }
                ]
            }
        }
    };

    const gradeSets = [
        [],
        [{ subject: math, grade: 15, semester: 1 }],
        [
            { subject: math, grade: 12, semester: 1 },
            { subject: math, grade: 14, semester: 2 },
            { subject: arabic, grade: 10, semester: 1 },
            { subject: arabic, grade: 8, semester: 2 },
        ],
        // semester partition edges: excluded from both terms.
        [
            { subject: math, grade: 20, semester: 0 },
            { subject: math, grade: 20, semester: null },
            { subject: math, grade: 20 },
            { subject: math, grade: 20, semester: 3 },
            { subject: math, grade: 20, semester: 'x' },
        ],
        // genuine zeros + out-of-range clamping.
        [
            { subject: math, grade: 0, semester: 1 },
            { subject: math, grade: 0, semester: 2 },
        ],
        // exam + activity split: the official weight (75/25) must be used.
        [
            { subject: math, grade: 10, semester: 1 },
            { subject: math + activity, grade: 20, semester: 1 },
        ],
    ];

    const cases = [];
    for (const grades of gradeSets) {
        for (const branch of [null, 'sciences']) {
            try {
                const output = avg.computeStudentAverages(grades, branch, context);
                cases.push({
                    input: grades,
                    branch,
                    output: JSON.parse(JSON.stringify(output === undefined ? null : output))
                });
            } catch (err) {
                cases.push({
                    input: grades,
                    branch,
                    error: {
                        code: err && err.code ? String(err.code) : null,
                        message: String((err && err.message) || err)
                    }
                });
            }
        }
    }

    if (typeof avg.round2 === 'function') {
        for (const n of [0, 1.005, 2.675, 10.125, 19.995, 20]) {
            cases.push({ input: { fn: 'round2', n }, output: avg.round2(n) });
        }
    }

    return { cases, extra: { context } };
});

// ── stage-thresholds: partition property over [0,20] ──
run('thresholds', () => {
    const th = req('js/shared/education/stage-thresholds.js');
    if (typeof th.resolveMentionBand !== 'function') throw new Error('resolveMentionBand missing');
    const cases = [];
    const marks = [];
    for (let m = 0; m <= 20; m += 0.5) marks.push(m);
    marks.push(9.99, 10, 10.01, 19.99, 20.01, -1, null);
    for (const m of marks) {
        cases.push(callToJson((i) => th.resolveMentionBand(i), m));
        if (typeof th.resolveGradeComment === 'function') {
            cases.push({ input: { fn: 'resolveGradeComment', mark: m }, output: JSON.parse(JSON.stringify(th.resolveGradeComment(m) === undefined ? null : th.resolveGradeComment(m))) });
        }
        if (typeof th.isPassingAverage === 'function') {
            cases.push({ input: { fn: 'isPassingAverage', mark: m }, output: th.isPassingAverage(m) });
        }
    }
    return cases;
});

// ── cycles / levels ──
run('levels', () => {
    const cycles = req('js/shared/education/cycles.js');
    const cases = [];
    const sections = ['1APIC', '1AP', '2APIC', '3APIC', 'TC', '1BAC', '2BAC', '1API', '1APX', '', null, 'ZZZ'];
    if (typeof cycles.inferCycleFromSection === 'function') {
        for (const s of sections) cases.push(callToJson((i) => cycles.inferCycleFromSection(i), s));
    }
    if (typeof cycles.inferCycleFromLevel === 'function') {
        for (const s of sections) cases.push(callToJson((i) => cycles.inferCycleFromLevel(i), s));
    }
    if (typeof cycles.inferEducationPlacement === 'function') {
        for (const s of sections) cases.push(callToJson((i) => cycles.inferEducationPlacement(i), s));
    }
    try {
        const collegial = req('js/shared/education/collegial-levels.js');
        if (typeof collegial.matchLevelFromSection === 'function') {
            for (const s of sections) cases.push({ input: { fn: 'collegial.matchLevelFromSection', section: s }, output: JSON.parse(JSON.stringify(collegial.matchLevelFromSection(s) === undefined ? null : collegial.matchLevelFromSection(s))) });
        }
        if (typeof collegial.resolveLevel === 'function') {
            for (const s of sections) cases.push({ input: { fn: 'collegial.resolveLevel', section: s }, output: JSON.parse(JSON.stringify(collegial.resolveLevel(s) === undefined ? null : collegial.resolveLevel(s))) });
        }
    } catch { /* optional engine */ }
    try {
        const qualif = req('js/shared/education/qualifiant-levels.js');
        if (typeof qualif.matchLevelFromSection === 'function') {
            for (const s of sections) cases.push({ input: { fn: 'qualifiant.matchLevelFromSection', section: s }, output: JSON.parse(JSON.stringify(qualif.matchLevelFromSection(s) === undefined ? null : qualif.matchLevelFromSection(s))) });
        }
    } catch { /* optional engine */ }
    if (cases.length === 0) throw new Error('no level functions found');
    return cases;
});

// ── lockout-policy (pure) ──
run('lockout', () => {
    const lo = req('main/auth/lockout-policy.js');
    if (typeof lo.nextLockoutDurationMs !== 'function') throw new Error('lockout exports missing');
    const cases = [];
    for (const n of [0, 1, 4, 5, 6, 9, 10, 100]) {
        cases.push({ input: { fn: 'nextLockoutDurationMs', n }, output: lo.nextLockoutDurationMs(n) });
    }
    const now = 1_700_000_000_000;
    const records = [null, {}, { attempts: 3, locked_until: 0, updated_at: now }, { attempts: 5, locked_until: now + 60_000, updated_at: now }, { attempts: 9, locked_until: now - 1, updated_at: now - 31 * 60_000 }];
    for (const r of records) {
        cases.push({ input: { fn: 'evaluateLoginAttempt', record: r, nowMs: now }, output: lo.evaluateLoginAttempt(r, now) });
        cases.push({ input: { fn: 'buildFailedAttemptUpdate', record: r, nowMs: now }, output: lo.buildFailedAttemptUpdate(r, now) });
    }
    return cases;
});

// ── permissions matrix ──
run('permissions', () => {
    const perms = req('main/auth/permissions.js');
    if (typeof perms.canAccessPage !== 'function') throw new Error('canAccessPage missing');
    const roles = [...(perms.ALLOWED_ROLES || []), 'developer', 'director', 'staff', 'unknown'];
    const pages = Object.keys(perms.PAGE_PERMISSIONS || {});
    const cases = [];
    for (const role of roles) {
        for (const page of pages) {
            cases.push({ input: { role, page }, output: perms.canAccessPage(role, page) });
        }
        if (typeof perms.getAllowedPages === 'function') {
            cases.push({ input: { fn: 'getAllowedPages', role }, output: perms.getAllowedPages(role) });
        }
    }
    return cases;
});

// ── cc-rules resolver (browser-only script: load in a vm sandbox) ──
run('cc-rules', () => {
    const vm = require('vm');
    const src = fs.readFileSync(path.join(ELECTRON_REPO, 'js', 'cc-rules.js'), 'utf8');
    const sandbox = { console };
    sandbox.window = sandbox;
    sandbox.globalThis = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(src, sandbox, { filename: 'cc-rules.js' });
    const grab = (names) => {
        const probe = `__goldenOut = {${names.map((n) => `${n}: (typeof ${n} === 'function' ? ${n} : null)`).join(', ')}};`;
        vm.runInContext(probe, sandbox);
        return sandbox.__goldenOut;
    };
    const cc = grab(['detectBranch', 'resolveCoefficient', 'resolveExamCount', 'getExamCount', 'isOfficialExportAllowed', 'computeSubjectAverage']);
    const cases = [];
    for (const [name, fn] of Object.entries(cc)) {
        if (fn) cases.push({ input: { probe: name }, output: 'present' });
    }
    if (typeof cc.detectBranch === 'function') {
        for (const s of ['TC', '1BAC-SC', '2BAC-PC', 'unknown', '', null]) {
            cases.push(callToJson((i) => cc.detectBranch(i), s));
        }
    }
    if (typeof cc.computeSubjectAverage === 'function') {
        const gradeSets = [[], [12], [10, 14, 8], [0, 0], [20, 19.5]];
        for (const subject of ['الرياضيات', 'الفلسفة', 'unknown-subject']) {
            for (const grades of gradeSets) {
                cases.push(callToJson((i) => cc.computeSubjectAverage(i.subject, i.grades), { subject, grades }));
            }
        }
    }
    if (typeof cc.resolveExamCount === 'function') {
        // Fail-closed probes: no rule payload available outside the app.
        cases.push(callToJson((i) => cc.resolveExamCount(i.subject, i.branch, i.context), { subject: 'الرياضيات', branch: null, context: null }));
        cases.push(callToJson((i) => cc.resolveExamCount(i.subject, i.branch, i.context), { subject: 'الرياضيات', branch: 'sciences', context: {} }));
    }
    if (cases.length === 0) throw new Error('no cc-rules functions found in sandbox');
    return cases;
});

// ── timetable move logic / utils (guarded probes) ──
run('timetable', () => {
    const cases = [];
    try {
        const mv = req('js/shared/timetable-move-logic.js');
        if (typeof mv.buildTimetableSlotKey === 'function') {
            for (const [day, period, section] of [['monday', 'morning', '1APIC-1'], ['saturday', 'afternoon', '2BAC-PC']]) {
                cases.push(callToJson((i) => mv.buildTimetableSlotKey(i.day, i.period, i.section), { day, period, section }));
            }
        }
        if (typeof mv.getConsecutivePeriods === 'function') {
            cases.push(callToJson((i) => mv.getConsecutivePeriods(i), ['H1', 'H2', 'H4']));
            cases.push(callToJson((i) => mv.getConsecutivePeriods(i), []));
        }
        if (typeof mv.hasInternalGap === 'function') {
            cases.push(callToJson((i) => mv.hasInternalGap(i), ['H1', 'H2', 'H4']));
            cases.push(callToJson((i) => mv.hasInternalGap(i), ['H1', 'H2', 'H3']));
        }
    } catch { /* optional engine */ }
    if (cases.length === 0) throw new Error('no timetable functions produced cases');
    return cases;
});

// ── name-resolver (aliases) ──
run('aliases', () => {
    const NameResolver = req('js/name-resolver.js');
    const cases = [];
    const candidates = ['أستاذ', 'الاستاذ', 'الأستاذ', 'أحمد', 'احمد', 'Mr. Smith', 'mme Dupont'];
    if (typeof NameResolver === 'function') {
        const inst = new NameResolver();
        const method = ['normalize', 'resolve', 'stripTitles'].find((m) => typeof inst[m] === 'function');
        if (!method) throw new Error('no usable NameResolver method');
        for (const c of candidates) {
            cases.push(callToJson((i) => inst[method](i), c));
        }
    } else if (NameResolver && typeof NameResolver.normalize === 'function') {
        for (const c of candidates) {
            cases.push(callToJson((i) => NameResolver.normalize(i), c));
        }
    } else {
        throw new Error('NameResolver export shape unknown');
    }
    return cases;
});

fs.mkdirSync(OUT_DIR, { recursive: true });
fs.writeFileSync(path.join(OUT_DIR, 'manifest.json'), JSON.stringify(manifest, null, 2));
console.log(`golden: manifest -> ${path.join(OUT_DIR, 'manifest.json')}`);
