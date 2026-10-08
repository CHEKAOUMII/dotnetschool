'use strict';
/**
 * F12 SyntheticDb: build a synthetic Electron-schema DB with deterministic seeds.
 *
 * Usage: node synthetic-db.js --out <path> [--seed 42] [--students 2000] [--teachers 100]
 * Env: ELECTRON_REPO (default D:/Projects/gestionScholaire3)
 *
 * Strategy: create the schema with the Electron app's own initDatabase(), then
 * insert synthetic rows defensively — every insert probes PRAGMA table_info and
 * only touches columns that exist, backfilling NOT NULL columns without defaults.
 * This keeps the generator working across Electron migrations without DDL copies.
 */

const fs = require('fs');
const path = require('path');

const ELECTRON_REPO = process.env.ELECTRON_REPO || 'D:/Projects/gestionScholaire3';

function loadBetterSqlite3() {
    // A stale native binding can require() fine and only throw on open, so
    // smoke-test each candidate with an in-memory database before accepting it.
    const candidates = [
        path.join(ELECTRON_REPO, 'node_modules', 'better-sqlite3'),
        path.join(__dirname, 'node_modules', 'better-sqlite3'),
        'better-sqlite3',
    ];
    for (const name of candidates) {
        try {
            const Candidate = require(name);
            new Candidate(':memory:').close();
            return Candidate;
        } catch { /* try next */ }
    }
    console.error('No working better-sqlite3 found (tried Electron repo, local, NODE_PATH).');
    console.error('Fix: npm install better-sqlite3 (matching your Node version) in this tool dir,');
    console.error('or run with NODE_PATH pointing at a compatible install.');
    process.exit(2);
}
const Database = loadBetterSqlite3();

function args() {
    const out = { seed: 42, students: 2000, teachers: 100, out: null };
    const argv = process.argv.slice(2);
    for (let i = 0; i < argv.length; i++) {
        if (argv[i] === '--seed') out.seed = Number(argv[++i]);
        else if (argv[i] === '--students') out.students = Number(argv[++i]);
        else if (argv[i] === '--teachers') out.teachers = Number(argv[++i]);
        else if (argv[i] === '--out') out.out = argv[++i];
    }
    if (!out.out) out.out = path.resolve(__dirname, '..', '..', 'fixtures', 'synthetic', 'synthetic.db');
    return out;
}

// Deterministic PRNG (mulberry32).
function rng(seed) {
    let a = seed >>> 0;
    return function () {
        a |= 0; a = (a + 0x6D2B79F5) | 0;
        let t = Math.imul(a ^ (a >>> 15), 1 | a);
        t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
        return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
}

const FIRST = ['Yasmine', 'Omar', 'Salma', 'Mehdi', 'Khadija', 'Bilal', 'Sara', 'Adam', 'Nour', 'Hassan'];
const LAST = ['El Fassi', 'Benali', 'Tazi', 'Idrissi', 'Chraibi', 'Bennani', 'Alaoui', 'Sebti', 'Ouazzani', 'Moussaoui'];

function main() {
    const opts = args();
    const rand = rng(opts.seed);
    const pick = (arr) => arr[Math.floor(rand() * arr.length)];
    const pad = (n, w) => String(n).padStart(w, '0');

    fs.mkdirSync(path.dirname(opts.out), { recursive: true });
    if (fs.existsSync(opts.out)) fs.unlinkSync(opts.out);

    // 1. Schema via the Electron app's own bootstrap (base tables + all migrations).
    // main/db/context.js requires 'electron' for getDbPath(); stub it — we never
    // call getDbPath() because we open the handle ourselves and setDb() it.
    const Module = require('module');
    const origLoad = Module._load;
    Module._load = function (request, parent, isMain) {
        if (request === 'electron') return { app: { getPath: () => require('os').tmpdir() } };
        return origLoad.call(this, request, parent, isMain);
    };
    const { setDb, applyConnectionPragmas } = require(path.join(ELECTRON_REPO, 'main', 'db', 'context.js'));
    const { createTables } = require(path.join(ELECTRON_REPO, 'main', 'db', 'schema.js'));
    const { runMigrations } = require(path.join(ELECTRON_REPO, 'main', 'db', 'migrations.js'));
    const { ensureStageTransitionSchema } = require(path.join(ELECTRON_REPO, 'main', 'db', 'stage-transition-schema.js'));
    const { hashPassword } = require(path.join(ELECTRON_REPO, 'main', 'auth', 'password.js'));
    const db = new Database(opts.out);
    applyConnectionPragmas(db);
    setDb(db);
    createTables();
    runMigrations();
    ensureStageTransitionSchema(db);

    const hasTable = (t) => !!db.prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?").get(t);
    const columnsOf = (t) => db.prepare(`PRAGMA table_info("${t}")`).all();

    // Generic defensive insert: keep known fields, backfill NOT NULL w/o default.
    function insert(table, row) {
        if (!hasTable(table)) return null;
        const cols = columnsOf(table);
        const byName = new Map(cols.map((c) => [c.name, c]));
        const final = {};
        for (const [k, v] of Object.entries(row)) {
            if (byName.has(k) && k !== 'id') final[k] = v;
        }
        for (const c of cols) {
            if (c.name === 'id' || (c.pk === 1 && c.type.toUpperCase().includes('INT'))) continue;
            if (final[c.name] === undefined && c.notnull === 1 && c.dflt_value === null) {
                const t = String(c.type || '').toUpperCase();
                final[c.name] = t.includes('INT') || t.includes('REAL') || t.includes('NUM') || t.includes('DOUBLE') || t.includes('FLOAT') ? 0 : 'x';
            }
        }
        const keys = Object.keys(final);
        if (keys.length === 0) return null;
        const stmt = db.prepare(`INSERT INTO "${table}" (${keys.map((k) => `"${k}"`).join(', ')}) VALUES (${keys.map(() => '?').join(', ')})`);
        return stmt.run(...keys.map((k) => final[k])).lastInsertRowid;
    }

    // 2. Cycles (probe-driven; fall back to well-known codes).
    const cycleCodes = [];
    if (hasTable('cycles')) {
        const cols = columnsOf('cycles').map((c) => c.name);
        const codeCol = ['cycle_code', 'code', 'cycle'].find((c) => cols.includes(c));
        if (codeCol) {
            for (const code of ['COLLEGIAL', 'QUALIFIANT']) {
                const row = { [codeCol]: code };
                for (const extra of ['is_active', 'active', 'capability', 'label_ar', 'label', 'name']) {
                    if (cols.includes(extra)) row[extra] = extra === 'capability' ? 'supported' : extra.startsWith('is_') || extra === 'active' ? 1 : code;
                }
                insert('cycles', row);
                cycleCodes.push(code);
            }
        }
    }
    if (cycleCodes.length === 0) cycleCodes.push('COLLEGIAL', 'QUALIFIANT');

    // 3. Users: one admin per role used by auth tests.
    const usersTable = ['users', 'app_users'].find((t) => hasTable(t));
    const userIds = [];
    if (usersTable) {
        const cols = columnsOf(usersTable).map((c) => c.name);
        const nameCol = ['name', 'username', 'login'].find((c) => cols.includes(c));
        const passCol = ['password_hash', 'password', 'hash'].find((c) => cols.includes(c));
        const roleCol = ['role', 'role_slug'].find((c) => cols.includes(c));
        const emailCol = cols.includes('email') ? 'email' : null;
        const defs = [
            ['admin', 'Admin!1234', 'admin'],
            ['principal', 'Principal!1234', 'principal'],
            ['teacher1', 'Teacher!1234', 'teacher'],
        ];
        for (const [name, secret, role] of defs) {
            const row = {};
            if (nameCol) row[nameCol] = name;
            if (passCol) row[passCol] = hashPassword(secret);
            if (roleCol) row[roleCol] = role;
            if (emailCol) row[emailCol] = `${name}@example.test`;
            const id = insert(usersTable, row);
            if (id) userIds.push(id);
        }
    }

    // 4. Students: N per cycle.
    const studentsTable = ['students', 'eleves'].find((t) => hasTable(t));
    const studentIds = [];
    const insertMany = db.transaction((table, rows) => rows.map((r) => insert(table, r)));
    if (studentsTable) {
        const cols = columnsOf(studentsTable).map((c) => c.name);
        const has = (c) => cols.includes(c);
        let seq = 0;
        const rows = [];
        for (const cycle of cycleCodes) {
            for (let i = 0; i < opts.students; i++) {
                seq++;
                const row = {};
                if (has('first_name')) row.first_name = pick(FIRST);
                if (has('last_name')) row.last_name = pick(LAST);
                if (has('full_name') || has('name')) row[has('full_name') ? 'full_name' : 'name'] = `${pick(FIRST)} ${pick(LAST)} ${pad(seq, 5)}`;
                if (has('massar')) row.massar = `M${pad(opts.seed % 100, 2)}${pad(seq, 8)}`;
                if (has('code')) row.code = `STU-${pad(seq, 6)}`;
                if (has('gender')) row.gender = seq % 2 === 0 ? 'M' : 'F';
                if (has('birth_date')) row.birth_date = `20${pad(5 + (seq % 10), 2)}-0${1 + (seq % 9)}-15`;
                if (has('cycle_code')) row.cycle_code = cycle;
                if (has('cycle')) row.cycle = cycle;
                if (has('level_code') || has('level')) row[has('level_code') ? 'level_code' : 'level'] = cycle === 'COLLEGIAL' ? `${1 + (seq % 3)}APIC` : 'TC';
                if (has('section')) row.section = `${1 + (seq % 6)}`;
                if (has('school_year')) row.school_year = '2025-2026';
                rows.push(row);
            }
        }
        for (const id of insertMany(studentsTable, rows)) if (id) studentIds.push(id);
    }

    // 5. Teachers.
    const teachersTable = ['teachers', 'staff'].find((t) => hasTable(t));
    const teacherIds = [];
    if (teachersTable) {
        const cols = columnsOf(teachersTable).map((c) => c.name);
        const has = (c) => cols.includes(c);
        const rows = [];
        for (let i = 1; i <= opts.teachers; i++) {
            const row = {};
            if (has('first_name')) row.first_name = pick(FIRST);
            if (has('last_name')) row.last_name = pick(LAST);
            if (has('full_name') || has('name')) row[has('full_name') ? 'full_name' : 'name'] = `Prof ${pad(i, 3)}`;
            if (has('ppr')) row.ppr = `P${pad(100000 + i, 7)}`;
            if (has('subject')) row.subject = pick(['Math', 'Arabic', 'French', 'Physics']);
            if (has('cycle_code')) row.cycle_code = cycleCodes[i % cycleCodes.length];
            rows.push(row);
        }
        for (const id of insertMany(teachersTable, rows)) if (id) teacherIds.push(id);
    }

    // 6. Absences + grades sampled over the synthetic students.
    const absTable = ['absences', 'student_absences'].find((t) => hasTable(t));
    if (absTable && studentIds.length > 0) {
        const cols = columnsOf(absTable).map((c) => c.name);
        const has = (c) => cols.includes(c);
        const rows = [];
        const n = Math.min(studentIds.length, 4000);
        for (let i = 0; i < n; i++) {
            const row = {};
            if (has('student_id')) row.student_id = studentIds[Math.floor(rand() * studentIds.length)];
            if (has('date')) row.date = `2025-${pad(1 + Math.floor(rand() * 12), 2)}-${pad(1 + Math.floor(rand() * 28), 2)}`;
            if (has('absence_date')) row.absence_date = `2025-${pad(1 + Math.floor(rand() * 12), 2)}-${pad(1 + Math.floor(rand() * 28), 2)}`;
            if (has('hours')) row.hours = 1 + Math.floor(rand() * 4);
            if (has('justified') || has('is_justified')) row[has('justified') ? 'justified' : 'is_justified'] = rand() < 0.3 ? 1 : 0;
            if (has('cycle_code')) row.cycle_code = cycleCodes[i % cycleCodes.length];
            rows.push(row);
        }
        insertMany(absTable, rows);
    }
    const gradesTable = ['grades', 'student_grades'].find((t) => hasTable(t));
    if (gradesTable && studentIds.length > 0) {
        const cols = columnsOf(gradesTable).map((c) => c.name);
        const has = (c) => cols.includes(c);
        const rows = [];
        const n = Math.min(studentIds.length, 6000);
        for (let i = 0; i < n; i++) {
            const row = {};
            if (has('student_id')) row.student_id = studentIds[Math.floor(rand() * studentIds.length)];
            if (has('subject')) row.subject = pick(['Math', 'Arabic', 'French', 'Physics']);
            if (has('subject_code')) row.subject_code = pick(['MATH', 'AR', 'FR', 'PC']);
            if (has('grade') || has('value') || has('mark')) row[has('grade') ? 'grade' : has('value') ? 'value' : 'mark'] = Math.round(rand() * 20 * 100) / 100;
            if (has('semester') || has('term')) row[has('semester') ? 'semester' : 'term'] = 1 + (i % 2);
            if (has('school_year')) row.school_year = '2025-2026';
            if (has('cycle_code')) row.cycle_code = cycleCodes[i % cycleCodes.length];
            rows.push(row);
        }
        insertMany(gradesTable, rows);
    }

    // 7. Determinism pass: the Electron bootstrap stamps wall-clock time and
    // random salts/passwords. Rewrite those to seed-derived fixed values so the
    // same seed always yields the same checksums.
    const crypto = require('crypto');
    const fixedSaltFor = (name) => crypto.createHash('sha256').update(`${opts.seed}:${name}`).digest('hex').slice(0, 32);
    if (usersTable) {
        const cols = columnsOf(usersTable).map((c) => c.name);
        const nameCol = ['name', 'username', 'login'].find((c) => cols.includes(c));
        const passCol = ['password_hash', 'password', 'hash'].find((c) => cols.includes(c));
        if (nameCol && passCol) {
            const known = { admin: 'Admin!1234', principal: 'Principal!1234', teacher1: 'Teacher!1234' };
            const rows = db.prepare(`SELECT id, "${nameCol}" AS n FROM "${usersTable}"`).all();
            const upd = db.prepare(`UPDATE "${usersTable}" SET "${passCol}" = ? WHERE id = ?`);
            const fixPasswords = db.transaction(() => {
                for (const r of rows) {
                    const secret = known[r.n] || 'Bootstrap!1234';
                    upd.run(hashPassword(secret, fixedSaltFor(String(r.n))), r.id);
                }
            });
            fixPasswords();
        }
    }
    // Trial bootstrap values (licensing is dropped in .NET; keep them fixed).
    if (hasTable('settings')) {
        db.prepare("UPDATE settings SET value = '2024-06-01T12:00:00.000Z' WHERE key = 'trial_start_date'").run();
        db.prepare("UPDATE settings SET value = '0' WHERE key = 'trial_start_hmac'").run();
    }
    // Timestamp columns: same instant shape per storage class, rowid-varied.
    const TS_NAMES = new Set(['created_at', 'updated_at', 'applied_at', 'applied_on', 'migrated_at', 'deleted_at', 'last_login_at']);
    const tablesForTs = db.prepare("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'").all();
    for (const { name } of tablesForTs) {
        const cols = columnsOf(name).filter((c) => TS_NAMES.has(c.name));
        for (const col of cols) {
            const expr = `CASE WHEN typeof("${col.name}") = 'integer' AND "${col.name}" > 1000000000000 ` +
                `THEN (1717243200000 + ROWID * 61000) ` +
                `WHEN typeof("${col.name}") = 'text' ` +
                `THEN (datetime('2024-06-01 12:00:00', '+' || ((ROWID * 61) % 7776000) || ' seconds')) ` +
                `ELSE "${col.name}" END`;
            try {
                db.prepare(`UPDATE "${name}" SET "${col.name}" = ${expr} WHERE "${col.name}" IS NOT NULL`).run();
            } catch {
                // No ROWID (WITHOUT ROWID table): fall back to a constant.
                try {
                    db.prepare(`UPDATE "${name}" SET "${col.name}" = '2024-06-01 12:00:00' WHERE typeof("${col.name}") = 'text'`).run();
                    db.prepare(`UPDATE "${name}" SET "${col.name}" = 1717243200000 WHERE typeof("${col.name}") = 'integer' AND "${col.name}" > 1000000000000`).run();
                } catch { /* leave as-is */ }
            }
        }
    }

    // 8. Counts + checksums for the importer golden test.
    const tables = db.prepare("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name").all();
    const summary = { out: opts.out, seed: opts.seed, tables: {} };
    for (const { name } of tables) {
        const count = db.prepare(`SELECT COUNT(*) AS n FROM "${name}"`).get().n;
        let hash = 1469598103934665603n;
        const cols = columnsOf(name).map((c) => c.name);
        if (count > 0 && count < 200000) {
            const rows = db.prepare(`SELECT * FROM "${name}" ORDER BY ROWID LIMIT 200000`).all();
            for (const r of rows) {
                const text = cols.map((c) => `${c}=${r[c] === null || r[c] === undefined ? '' : String(r[c])}`).join('|') + '\n';
                for (const b of Buffer.from(text, 'utf8')) {
                    hash ^= BigInt(b);
                    hash = (hash * 1099511628211n) & 0xffffffffffffffffn;
                }
            }
        }
        summary.tables[name] = { count, fnv1a64: hash.toString(16).padStart(16, '0') };
    }
    db.close();
    const summaryPath = opts.out + '.summary.json';
    fs.writeFileSync(summaryPath, JSON.stringify(summary, null, 2));
    console.log(`synthetic-db: wrote ${opts.out}`);
    console.log(`synthetic-db: students=${studentIds.length} teachers=${teacherIds.length} users=${userIds.length}`);
    console.log(`synthetic-db: summary -> ${summaryPath}`);
}

main();
