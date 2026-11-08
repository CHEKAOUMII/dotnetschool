-- schema.final.sql — RECONSTRUCTED final SQLite schema of gestionScholaire3 (Electron).
-- Provenance: statically extracted from main/db/schema.js, main/db/migrations.js,
-- main/db/stage-transition-schema.js (read-only, 2026-10-08). NOT a live sqlite_master
-- dump: ALTER TABLE column additions are NOT folded in here; see mapping.md for the
-- authoritative per-table KEEP/DROP/MERGE/RENAME classification and notes.
-- Rebuild-scratch tables (*__rb) and superseded system_tags_new/_v2 excluded.
-- Tables below: 72

-- src: schema.js
CREATE TABLE IF NOT EXISTS absences(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        student_id INTEGER,
        student_code TEXT,
        absence_date DATE,
        month TEXT,
        absence_type TEXT DEFAULT 'unjustified',
        hours INTEGER DEFAULT 0,
        days REAL DEFAULT 0,
        reason TEXT,
        school_year TEXT,
        cycle_code TEXT NOT NULL,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(student_id) REFERENCES students(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS app_meta(
            key TEXT PRIMARY KEY,
            value TEXT
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS compensation_tracking (
                    id               INTEGER PRIMARY KEY AUTOINCREMENT,
                    absence_date     TEXT NOT NULL,
                    teacher_name     TEXT NOT NULL,
                    section          TEXT NOT NULL,
                    period_slot      TEXT NOT NULL,
                    period_time      TEXT,
                    subject          TEXT,
                    compensated      INTEGER DEFAULT 0,
                    compensated_date TEXT,
                    notes            TEXT,
                    school_year      TEXT NOT NULL,
                    created_at       DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(absence_date, teacher_name, section, period_slot, school_year)
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS correspondence(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        student_id INTEGER,
        student_code TEXT,
        letter_type TEXT,
        letter_date DATE,
        total_hours INTEGER,
        school_year TEXT,
        cycle_code TEXT,
        printed INTEGER DEFAULT 0,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(student_id) REFERENCES students(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS cycle_profile_assignments (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            school_year TEXT NOT NULL,
            cycle_code TEXT NOT NULL,
            profile_version TEXT NOT NULL,
            rule_set_id INTEGER REFERENCES stage_rule_sets(id),
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(school_year, cycle_code),
            FOREIGN KEY(cycle_code, profile_version)
                REFERENCES cycle_profiles(cycle_code, profile_version)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS cycle_profiles (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            cycle_code TEXT NOT NULL,
            profile_version TEXT NOT NULL,
            uses_coefficients INTEGER NOT NULL DEFAULT 1 CHECK(uses_coefficients IN (0, 1)),
            assessment_model TEXT NOT NULL DEFAULT 'exams' CHECK(assessment_model IN ('exams','continuous','exams_activities')),
            is_official INTEGER NOT NULL DEFAULT 1 CHECK(is_official IN (0, 1)),
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(cycle_code, profile_version)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS device_otp (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            otp_hash          TEXT    NOT NULL,
            massar_code       TEXT    NOT NULL,
            created_by_device TEXT,
            expires_at        DATETIME NOT NULL,
            used_by_device    TEXT,
            used_at           DATETIME,
            status            TEXT    DEFAULT 'active'
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS education_levels (
            level_code TEXT NOT NULL,
            cycle_code TEXT NOT NULL,
            label_ar TEXT NOT NULL DEFAULT '',
            label_fr TEXT,
            sort_order INTEGER NOT NULL DEFAULT 0,
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1)),
            PRIMARY KEY(level_code, cycle_code)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS education_subjects (
            subject_code TEXT PRIMARY KEY,
            label_ar TEXT NOT NULL DEFAULT '',
            label_fr TEXT,
            sort_order INTEGER NOT NULL DEFAULT 0,
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1))
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS exam_attendance (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    school_year     TEXT NOT NULL,
                    session_key     TEXT NOT NULL,
                    session_label   TEXT,
                    session_date    TEXT,
                    teacher_id      INTEGER,
                    teacher_name    TEXT NOT NULL,
                    role            TEXT DEFAULT 'proctor',
                    status          TEXT DEFAULT 'present'
                                    CHECK(status IN ('present','absent','late','excused')),
                    notes           TEXT,
                    recorded_at     DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(school_year, session_key, teacher_name)
                )
            `);

-- src: migrations.js
CREATE TABLE IF NOT EXISTS exam_config_data (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    school_year  TEXT NOT NULL,
                    config_key   TEXT NOT NULL,
                    data_json    TEXT NOT NULL,
                    updated_at   DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(school_year, config_key)
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS exam_count_rules (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            rule_set_id INTEGER NOT NULL REFERENCES stage_rule_sets(id),
            cycle_code TEXT NOT NULL,
            level_code TEXT NOT NULL,
            subject_code TEXT NOT NULL,
            exam_count INTEGER NOT NULL CHECK(exam_count BETWEEN 1 AND 12),
            source TEXT NOT NULL CHECK(source IN ('official','custom')),
            updated_by TEXT,
            reason TEXT,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(rule_set_id, cycle_code, level_code, subject_code, source)
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS exam_invitations (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    school_year     TEXT NOT NULL,
                    teacher_id      INTEGER,
                    teacher_name    TEXT NOT NULL,
                    sent_at         DATETIME,
                    notes           TEXT,
                    created_at      DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(school_year, teacher_name)
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS exam_proctors(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        exam_id INTEGER,
        teacher_id INTEGER,
        teacher_name TEXT,
        room TEXT,
        school_year TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(exam_id) REFERENCES exams(id),
        FOREIGN KEY(teacher_id) REFERENCES teachers(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS exam_rooms(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        room_name TEXT NOT NULL,
        capacity INTEGER DEFAULT 0,
        equipment TEXT,
        school_year TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS exams(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        title TEXT NOT NULL,
        section TEXT,
        subject TEXT,
        exam_date DATE,
        exam_time TEXT,
        school_year TEXT,
        cycle_code TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS grades(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        student_id INTEGER,
        student_code TEXT,
        teacher_id INTEGER,
        subject TEXT,
        grade REAL,
        semester INTEGER,
        teacher_name TEXT,
        level TEXT,
        section TEXT,
        school_year TEXT,
        cycle_code TEXT NOT NULL,
        teacher_resolution TEXT DEFAULT 'unresolved',
        source_file_name TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(student_id) REFERENCES students(id)
    );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS inspectors (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    first_name TEXT NOT NULL,
                    last_name TEXT NOT NULL,
                    specialty TEXT NOT NULL,
                    phone TEXT DEFAULT '',
                    email TEXT DEFAULT '',
                    status TEXT DEFAULT 'نشط',
                    last_visit_date TEXT DEFAULT '',
                    notes TEXT DEFAULT '',
                    school_year TEXT NOT NULL,
                    created_at DATETIME DEFAULT CURRENT_TIMESTAMP
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS institution_config (
            id                INTEGER PRIMARY KEY CHECK(id = 1),
            code_etablissement TEXT,
            massar_code       TEXT,
            institution_name  TEXT,
            setup_completed   INTEGER DEFAULT 0,
            setup_mode        TEXT,
            setup_device_hash TEXT,
            onboarding_version INTEGER DEFAULT 1,
            onboarding_completed_at DATETIME,
            created_at        DATETIME DEFAULT CURRENT_TIMESTAMP,
            updated_at        DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS institution_cycles (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            cycle_code TEXT NOT NULL UNIQUE,
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1)),
            seed_profile_version_hint TEXT NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS level_aliases (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            cycle_code TEXT NOT NULL,
            raw_alias TEXT NOT NULL,
            normalized_alias TEXT NOT NULL,
            level_code TEXT NOT NULL,
            source TEXT,
            UNIQUE(cycle_code, normalized_alias)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS license_activations(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            license_id INTEGER NOT NULL,
            device_hash TEXT NOT NULL,
            fingerprint_vector TEXT,
            device_name TEXT,
            os_platform TEXT,
            app_version TEXT,
            first_seen_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            last_seen_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            revoked_at DATETIME,
            UNIQUE(license_id, device_hash),
            FOREIGN KEY(license_id) REFERENCES licenses(id)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS license_events(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            license_id INTEGER,
            event_type TEXT NOT NULL,
            details TEXT,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            FOREIGN KEY(license_id) REFERENCES licenses(id)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS license_plans(
            code TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            max_devices INTEGER NOT NULL CHECK(max_devices >= 1),
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS licenses(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            license_key_hash TEXT UNIQUE NOT NULL,
            key_hint TEXT,
            plan_code TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'active',
            expires_at DATETIME,
            offline_grace_days INTEGER DEFAULT 14,
            requires_online_validation INTEGER DEFAULT 0,
            last_validated_at DATETIME,
            metadata TEXT,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            FOREIGN KEY(plan_code) REFERENCES license_plans(code)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS linked_devices (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            device_hash       TEXT    UNIQUE NOT NULL,
            device_name       TEXT,
            os_platform       TEXT,
            app_version       TEXT,
            linked_by         TEXT,
            linked_at         DATETIME,
            last_seen_at      DATETIME,
            revoked_at        DATETIME,
            status            TEXT    DEFAULT 'active'
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS name_aliases (
                    id                INTEGER PRIMARY KEY AUTOINCREMENT,
                    entity_type       TEXT NOT NULL,
                    canonical_id      INTEGER NOT NULL,
                    alias_text        TEXT NOT NULL,
                    alias_normalized  TEXT NOT NULL,
                    source            TEXT NOT NULL,
                    school_year       TEXT,
                    confidence        REAL DEFAULT 1.0,
                    created_at        TEXT DEFAULT (datetime('now')),
                    UNIQUE(entity_type, alias_normalized, school_year)
                );

-- src: schema.js
CREATE TABLE IF NOT EXISTS notifications (
            id          TEXT PRIMARY KEY,
            type        TEXT NOT NULL,
            severity    TEXT NOT NULL,
            title       TEXT,
            body        TEXT,
            icon        TEXT,
            read        INTEGER DEFAULT 0,
            created_at  INTEGER NOT NULL,
            meta        TEXT
        )
    `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS owner_sync_config(
            id INTEGER PRIMARY KEY CHECK(id = 1),
            server_url TEXT,
            owner_token TEXT,
            write_token TEXT,
            read_token TEXT,
            enabled INTEGER DEFAULT 0,
            heartbeat_interval_minutes INTEGER DEFAULT 360,
            last_sync_at DATETIME,
            last_error TEXT,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS owner_sync_outbox(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            event_type TEXT NOT NULL,
            payload TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'pending',
            retries INTEGER DEFAULT 0,
            last_attempt_at DATETIME,
            sent_at DATETIME,
            last_error TEXT,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS page_role_access (
                    page_key TEXT NOT NULL,
                    role TEXT NOT NULL,
                    allowed INTEGER NOT NULL DEFAULT 1,
                    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                    PRIMARY KEY (page_key, role)
                );

-- src: schema.js
CREATE TABLE IF NOT EXISTS page_visibility(
            page_key TEXT PRIMARY KEY,
            is_visible INTEGER NOT NULL DEFAULT 1,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS schema_migrations(
            version TEXT PRIMARY KEY,
            applied_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS school_events (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    event_date  TEXT NOT NULL,
                    event_type  TEXT NOT NULL,
                    details     TEXT,
                    event_time  TEXT,
                    school_year TEXT NOT NULL,
                    created_at  DATETIME DEFAULT CURRENT_TIMESTAMP
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS school_identity (
            key         TEXT PRIMARY KEY,
            value       TEXT NOT NULL DEFAULT '',
            updated_at  INTEGER DEFAULT (strftime('%s','now') * 1000)
        )
    `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS sections (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            section_code TEXT NOT NULL,
            raw_name TEXT NOT NULL,
            normalized_name TEXT NOT NULL,
            cycle_code TEXT NOT NULL,
            level_code TEXT,
            stream_code TEXT,
            school_year TEXT NOT NULL,
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1)),
            UNIQUE(section_code, cycle_code, school_year)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS settings(
        key TEXT PRIMARY KEY,
        value TEXT
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS staff_attendance(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        teacher_id INTEGER,
        teacher_name TEXT,
        subject TEXT,
        attendance_date DATE NOT NULL,
        type TEXT NOT NULL DEFAULT 'absence',
        late_duration INTEGER,
        arrival_time TEXT,
        reason TEXT,
        notes TEXT,
        absence_period TEXT DEFAULT 'full_day',
        school_year TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS stage_rule_sets (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            school_year TEXT NOT NULL,
            revision INTEGER NOT NULL,
            status TEXT NOT NULL CHECK(status IN ('draft','active','closed')),
            created_by TEXT,
            reason TEXT NOT NULL,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(school_year, revision)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS student_files(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        student_id INTEGER NOT NULL,
        doc_key TEXT NOT NULL,
        is_present INTEGER DEFAULT 0,
        school_year TEXT,
        cycle_code TEXT,
        updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        UNIQUE(student_id, doc_key, school_year),
        FOREIGN KEY(student_id) REFERENCES students(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS student_movements(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        student_id INTEGER NOT NULL,
        movement_type TEXT NOT NULL,
        from_section TEXT,
        to_section TEXT,
        movement_date DATE NOT NULL,
        notes TEXT,
        school_year TEXT,
        cycle_code TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(student_id) REFERENCES students(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS student_movements_quarantine (
            id INTEGER PRIMARY KEY,
            student_id INTEGER,
            movement_type TEXT,
            from_section TEXT,
            to_section TEXT,
            movement_date DATE,
            notes TEXT,
            school_year TEXT,
            cycle_code TEXT,
            created_at DATETIME,
            reason TEXT NOT NULL DEFAULT 'null_cycle_orphan',
            quarantined_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS student_orientation (
                    id                INTEGER PRIMARY KEY AUTOINCREMENT,
                    student_code      TEXT NOT NULL,
                    full_name         TEXT,
                    gender            TEXT,
                    section           TEXT,
                    level             TEXT,
                    origin_stream     TEXT NOT NULL,
                    choice_1          TEXT,
                    choice_2          TEXT,
                    choice_3          TEXT,
                    assigned_stream   TEXT,
                    decision_status   TEXT,
                    average           REAL,
                    rank_num          INTEGER,
                    notes             TEXT,
                    school_year       TEXT NOT NULL,
                    created_at        DATETIME DEFAULT CURRENT_TIMESTAMP,
                    updated_at        DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(student_code, school_year)
                );

-- src: schema.js
CREATE TABLE IF NOT EXISTS student_profile_data (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            student_id    INTEGER NOT NULL,
            student_code  TEXT NOT NULL,
            tab_key       TEXT NOT NULL
                          CHECK(tab_key IN ('economic','social','health','followup','guidance')),
            data_json     TEXT NOT NULL DEFAULT '{}',
            school_year   TEXT NOT NULL,
            cycle_code    TEXT,
            updated_at    DATETIME DEFAULT CURRENT_TIMESTAMP,
            updated_by    TEXT,
            UNIQUE(student_code, tab_key, school_year)
        );

-- src: migrations.js
CREATE TABLE student_profile_data_v2 (
                    id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    student_id    INTEGER NOT NULL,
                    student_code  TEXT NOT NULL,
                    tab_key       TEXT NOT NULL
                                  CHECK(tab_key IN ('economic','social','health','followup','guidance')),
                    data_json     TEXT NOT NULL DEFAULT '{}',
                    school_year   TEXT NOT NULL,
                    updated_at    DATETIME DEFAULT CURRENT_TIMESTAMP,
                    updated_by    TEXT,
                    UNIQUE(student_code, tab_key, school_year)
                )
            `);

-- src: migrations.js
CREATE TABLE IF NOT EXISTS student_risk_snapshot (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    student_id   INTEGER,
                    student_code TEXT NOT NULL,
                    risk_score   INTEGER,
                    risk_level   TEXT,
                    school_year  TEXT NOT NULL,
                    updated_at   DATETIME DEFAULT CURRENT_TIMESTAMP,
                    updated_by   TEXT,
                    UNIQUE(student_code, school_year)
                )
            `);

-- src: stage-transition-schema.js
CREATE TABLE IF NOT EXISTS student_stage_transitions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            student_id INTEGER NOT NULL REFERENCES students(id),
            student_code TEXT NOT NULL,
            from_school_year TEXT NOT NULL,
            to_school_year TEXT NOT NULL,
            from_cycle_code TEXT NOT NULL,
            to_cycle_code TEXT NOT NULL,
            transition_type TEXT NOT NULL
                CHECK(transition_type IN ('inter_year_progression', 'intra_year_reclassification')),
            idempotency_key TEXT NOT NULL UNIQUE,
            effective_date DATE NOT NULL,
            reason TEXT,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS students (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            code TEXT,
            full_name TEXT NOT NULL,
            family_name TEXT,
            birth_date TEXT,
            birth_place TEXT,
            gender TEXT,
            section TEXT,
            level TEXT,
            school_name TEXT,
            school_year TEXT,
            status TEXT DEFAULT 'active',
            registration_type TEXT DEFAULT 'new',
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(code, school_year)
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS students_new (
                            id INTEGER PRIMARY KEY AUTOINCREMENT,
                            code TEXT,
                            full_name TEXT NOT NULL,
                            family_name TEXT,
                            birth_date TEXT,
                            birth_place TEXT,
                            gender TEXT,
                            section TEXT,
                            school_year TEXT,
                            status TEXT DEFAULT 'active',
                            registration_type TEXT DEFAULT 'new',
                            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                            UNIQUE(code, school_year)
                        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS subject_aliases (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            raw_alias TEXT NOT NULL,
            normalized_alias TEXT NOT NULL UNIQUE,
            subject_code TEXT NOT NULL,
            source TEXT
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS subject_coefficients (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            rule_set_id INTEGER NOT NULL REFERENCES stage_rule_sets(id),
            cycle_code TEXT NOT NULL,
            level_code TEXT NOT NULL,
            stream_code TEXT NOT NULL,
            subject_code TEXT NOT NULL,
            coefficient INTEGER NOT NULL CHECK(coefficient BETWEEN 1 AND 20),
            source TEXT NOT NULL CHECK(source IN ('official','custom')),
            updated_by TEXT,
            reason TEXT,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(rule_set_id, cycle_code, level_code, stream_code, subject_code, source)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS subject_weight_rules (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            rule_set_id INTEGER NOT NULL REFERENCES stage_rule_sets(id),
            cycle_code TEXT NOT NULL,
            subject_code TEXT NOT NULL,
            exam_weight_bps INTEGER NOT NULL CHECK(exam_weight_bps BETWEEN 0 AND 10000),
            activity_weight_bps INTEGER NOT NULL CHECK(activity_weight_bps BETWEEN 0 AND 10000),
            source TEXT NOT NULL CHECK(source IN ('official','custom')),
            updated_by TEXT,
            reason TEXT,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            CHECK(exam_weight_bps + activity_weight_bps = 10000),
            UNIQUE(rule_set_id, cycle_code, subject_code, source)
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS support_sessions (
                    id                INTEGER PRIMARY KEY AUTOINCREMENT,
                    teacher_id        INTEGER,
                    teacher_name      TEXT,
                    subject           TEXT NOT NULL,
                    section           TEXT NOT NULL,
                    room              TEXT,
                    session_date      TEXT NOT NULL,
                    time_from         TEXT NOT NULL,
                    time_to           TEXT NOT NULL,
                    duration_hours    REAL,
                    attendance_status TEXT NOT NULL
                        CHECK(attendance_status IN ('full','partial','absent')),
                    school_year       TEXT NOT NULL,
                    created_at        TEXT DEFAULT (datetime('now'))
                );

-- src: schema.js
CREATE TABLE IF NOT EXISTS sync_config (
            id                      INTEGER PRIMARY KEY CHECK(id = 1),
            school_id               TEXT,
            enabled                 INTEGER  DEFAULT 0,
            sync_interval_minutes   INTEGER  DEFAULT 10,
            device_hash             TEXT,
            device_name             TEXT,
            school_id_hash          TEXT,
            retention_days          INTEGER  DEFAULT 7,
            last_capture_error      TEXT,
            firebase_functions_url  TEXT     DEFAULT '',
            firebase_project_id     TEXT     DEFAULT '',
            firebase_api_key        TEXT     DEFAULT '',
            firebase_auth_domain    TEXT     DEFAULT '',
            firebase_app_id         TEXT     DEFAULT '',
            firebase_storage_bucket TEXT     DEFAULT '',
            firebase_messaging_sender_id TEXT DEFAULT '',
            updated_at              DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS sync_conflicts (
                    id                INTEGER PRIMARY KEY AUTOINCREMENT,
                    table_name        TEXT     NOT NULL,
                    row_sync_id       TEXT     NOT NULL,
                    entity_type       TEXT     NOT NULL,
                    local_data        TEXT,
                    remote_data       TEXT     NOT NULL,
                    remote_version    INTEGER  NOT NULL,
                    remote_device_hash TEXT    NOT NULL,
                    local_outbox_id   INTEGER,
                    status            TEXT     NOT NULL DEFAULT 'unresolved'
                                      CHECK(status IN ('unresolved','resolved')),
                    resolution        TEXT     CHECK(resolution IN ('local','remote','merged')),
                    resolved_at       DATETIME,
                    created_at        DATETIME DEFAULT CURRENT_TIMESTAMP
                );

-- src: schema.js
CREATE TABLE IF NOT EXISTS sync_id_map (
            row_sync_id TEXT PRIMARY KEY,
            table_name  TEXT    NOT NULL,
            local_id    INTEGER NOT NULL,
            UNIQUE(table_name, local_id)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS sync_outbox (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            table_name      TEXT    NOT NULL,
            row_sync_id     TEXT    NOT NULL,
            operation       TEXT    NOT NULL CHECK(operation IN ('PUT','DEL')),
            row_data        TEXT,
            school_year     TEXT,
            status          TEXT    NOT NULL DEFAULT 'pending',
            retries         INTEGER          DEFAULT 0,
            last_attempt_at DATETIME,
            sent_at         DATETIME,
            last_error      TEXT,
            created_at      DATETIME         DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS sync_pull_state (
            table_name      TEXT PRIMARY KEY,
            last_pulled_at  TEXT,
            last_pull_error TEXT,
            updated_at      DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS sync_quarantine (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            row_sync_id      TEXT NOT NULL UNIQUE,
            table_name       TEXT NOT NULL,
            operation        TEXT NOT NULL,
            contract_version INTEGER DEFAULT 1,
            reason           TEXT NOT NULL,
            item_json        TEXT NOT NULL,
            retry_count      INTEGER NOT NULL DEFAULT 0,
            quarantined_at   DATETIME DEFAULT CURRENT_TIMESTAMP,
            last_attempt_at  DATETIME DEFAULT CURRENT_TIMESTAMP
        );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS sync_snapshots (
                    row_sync_id TEXT PRIMARY KEY,
                    table_name  TEXT NOT NULL,
                    checksum    TEXT NOT NULL,
                    updated_at  DATETIME DEFAULT CURRENT_TIMESTAMP
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS system_logs(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        action TEXT NOT NULL,
        details TEXT,
        entity_type TEXT,
        entity_id TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS system_tags (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    tag_date        TEXT NOT NULL,
                    entity_type     TEXT NOT NULL
                                    CHECK(entity_type IN ('teacher','section')),
                    entity_id       INTEGER,
                    entity_name     TEXT NOT NULL,
                    tag_key         TEXT NOT NULL,
                    tag_label       TEXT NOT NULL,
                    details         TEXT,
                    school_year     TEXT NOT NULL,
                    created_at      DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(tag_date, entity_type, entity_name, tag_key, school_year)
                )
            `);

-- src: migrations.js
CREATE TABLE system_tags_v3 (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    tag_date        TEXT NOT NULL,
                    entity_type     TEXT NOT NULL
                                    CHECK(entity_type IN ('teacher','section','general','inspector','subject')),
                    entity_id       INTEGER,
                    entity_name     TEXT NOT NULL,
                    tag_key         TEXT NOT NULL,
                    tag_label       TEXT NOT NULL,
                    details         TEXT,
                    school_year     TEXT NOT NULL,
                    created_at      DATETIME DEFAULT CURRENT_TIMESTAMP,
                    note_group      TEXT,
                    note_text       TEXT
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS teacher_absences(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        teacher_id INTEGER NOT NULL,
        absence_date DATE NOT NULL,
        reason TEXT,
        replacement_teacher TEXT,
        school_year TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(teacher_id) REFERENCES teachers(id)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS teacher_aliases(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        teacher_id INTEGER NOT NULL,
        alias_name TEXT NOT NULL,
        alias_normalized TEXT NOT NULL,
        source TEXT,
        school_year TEXT NOT NULL,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
        FOREIGN KEY(teacher_id) REFERENCES teachers(id),
        UNIQUE(teacher_id, school_year, alias_normalized)
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS teacher_cycle_affiliations (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            teacher_id INTEGER NOT NULL REFERENCES teachers(id) ON DELETE CASCADE,
            school_year TEXT NOT NULL,
            cycle_code TEXT NOT NULL,
            source TEXT NOT NULL CHECK(source IN ('ministry','manual')),
            reason TEXT CHECK(reason IN ('ministry_primary','ministry_assignment','manual')),
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1)),
            note TEXT,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            updated_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(teacher_id, school_year, cycle_code)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS teacher_teaching_assignments (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            teacher_id INTEGER NOT NULL REFERENCES teachers(id) ON DELETE CASCADE,
            school_year TEXT NOT NULL,
            cycle_code TEXT NOT NULL,
            level_code TEXT NOT NULL DEFAULT '',
            section TEXT NOT NULL DEFAULT '',
            subject_code TEXT NOT NULL DEFAULT '',
            subject_label TEXT,
            source TEXT NOT NULL,
            source_file_name TEXT,
            decision_source TEXT NOT NULL DEFAULT 'import_suggestion'
                CHECK(decision_source IN ('import_suggestion','principal_decision','admin_decision','manual_assignment')),
            decided_by_user_id INTEGER,
            decided_at TEXT,
            confidence TEXT NOT NULL DEFAULT 'review_required'
                CHECK(confidence IN ('confirmed','review_required','rejected')),
            is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0, 1)),
            created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(teacher_id, school_year, cycle_code, level_code, section, subject_code)
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS teachers(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        ppr TEXT,
        cin TEXT,
        full_name TEXT NOT NULL,
        full_name_fr TEXT,
        subject TEXT,
        specialty_subject TEXT,
        gender TEXT,
        birth_date TEXT,
        birth_place TEXT,
        phone TEXT,
        email TEXT,
        address TEXT,
        grade TEXT,
        cadre TEXT,
        echelon INTEGER,
        hire_date TEXT,
        marital_status TEXT,
        function_title TEXT,
        position TEXT,
        statut TEXT,
        diploma_school TEXT,
        diploma_professional TEXT,
        seniority_admin TEXT,
        seniority_grade TEXT,
        echelon_date TEXT,
        titularization_date TEXT,
        total_hours REAL,
        overtime_hours REAL,
        num_classes REAL,
        is_surplus INTEGER DEFAULT 0,
        source TEXT DEFAULT 'manual',
        school_year TEXT,
        active INTEGER DEFAULT 1,
        source_function_code TEXT,
        source_assignment_mode TEXT,
        source_cycle_code TEXT,
        scope_type TEXT NOT NULL DEFAULT 'teaching_assignment',
        source_updated_at TEXT,
        source_activity_json TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: schema.js
CREATE TABLE IF NOT EXISTS tests(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        title TEXT NOT NULL,
        section TEXT,
        subject TEXT,
        teacher_id INTEGER,
        teacher_name TEXT,
        status TEXT DEFAULT 'planned',
        test_date DATE,
        school_year TEXT,
        cycle_code TEXT,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- src: migrations.js
CREATE TABLE IF NOT EXISTS timetable_data (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    school_year  TEXT NOT NULL,
                    data_json    TEXT NOT NULL,
                    updated_at   DATETIME DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE(school_year)
                )
            `);

-- src: schema.js
CREATE TABLE IF NOT EXISTS user_cycle_access (
            user_id INTEGER NOT NULL,
            cycle_code TEXT NOT NULL,
            created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY(user_id, cycle_code),
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
        );

-- src: schema.js
CREATE TABLE IF NOT EXISTS users(
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        name TEXT NOT NULL,
        email TEXT UNIQUE,
        role TEXT DEFAULT 'staff',
        password_hash TEXT,
        firebase_uid TEXT,
        auth_source TEXT DEFAULT 'local',
        email_verified INTEGER DEFAULT 0,
        invite_status TEXT DEFAULT 'active',
        last_login_at DATETIME,
        last_auth_mode TEXT,
        pin_hash TEXT,
        pin_failed_attempts INTEGER DEFAULT 0,
        disabled INTEGER DEFAULT 0,
        must_change_password INTEGER DEFAULT 0,
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
    );

-- ============ INDEXES ============

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_student_profile_student ON student_profile_data(student_code, school_year)`
    );

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_users_firebase_uid
        ON users(firebase_uid)
        WHERE firebase_uid IS NOT NULL AND trim(firebase_uid) != '';

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_students_year       ON students(school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_students_code_year   ON students(code, school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_grades_year_code     ON grades(school_year, student_code);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_grades_year_subject  ON grades(school_year, subject);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_absences_year_code   ON absences(school_year, student_code);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_absences_year_month  ON absences(school_year, month);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teachers_year        ON teachers(school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_aliases_lookup ON teacher_aliases(school_year, alias_normalized);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_aliases_teacher ON teacher_aliases(teacher_id, school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_correspondence_year  ON correspondence(school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_system_logs_entity   ON system_logs(entity_type, created_at);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_system_logs_action   ON system_logs(action, created_at);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_staff_attendance_year ON staff_attendance(school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_staff_attendance_date ON staff_attendance(attendance_date, school_year);

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_staff_attendance_absence
            ON staff_attendance(
                attendance_date,
                school_year,
                COALESCE(teacher_id, -1),
                COALESCE(teacher_name, ''),
                COALESCE(absence_period, 'full_day')
            )
            WHERE type = 'absence';

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_staff_attendance_late
            ON staff_attendance(
                attendance_date,
                school_year,
                COALESCE(teacher_id, -1),
                COALESCE(teacher_name, '')
            )
            WHERE type = 'late';

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_grades_year_teacher ON grades(school_year, teacher_id)`);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_tests_year_teacher ON tests(school_year, teacher_id)`);

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_teachers_ppr_year ON teachers(ppr, school_year) WHERE ppr IS NOT NULL AND ppr != ''`
        );

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_assignments_cycle_year
            ON teacher_teaching_assignments(cycle_code, school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_assignments_teacher_year
            ON teacher_teaching_assignments(teacher_id, school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_assignments_operational
            ON teacher_teaching_assignments(cycle_code, school_year, confidence, is_active);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_owner_sync_outbox_status_id
        ON owner_sync_outbox(status, id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_sync_outbox_status_id
        ON sync_outbox(status, id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_sync_outbox_created_at
        ON sync_outbox(created_at);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_sync_quarantine_table ON sync_quarantine(table_name);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_page_visibility_visible
        ON page_visibility(is_visible);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_device_otp_massar_status
        ON device_otp(massar_code, status);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_linked_devices_status
        ON linked_devices(status);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_notifications_created ON notifications(created_at)`);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_notifications_read ON notifications(read)`);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_institution_cycles_active
            ON institution_cycles(is_active, sort_order);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_user_cycle_access_cycle
            ON user_cycle_access(cycle_code, user_id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_education_levels_cycle
            ON education_levels(cycle_code, is_active, sort_order);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_level_aliases_lookup
            ON level_aliases(cycle_code, normalized_alias);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_subject_aliases_lookup
            ON subject_aliases(normalized_alias);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_sections_year_cycle
            ON sections(school_year, cycle_code);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_sections_cycle_level
            ON sections(cycle_code, level_code, school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_stage_rule_sets_school_year
            ON stage_rule_sets(school_year);

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_stage_rule_sets_one_active
            ON stage_rule_sets(school_year) WHERE status = 'active';

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_subject_coefficients_rule_set
            ON subject_coefficients(rule_set_id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_exam_count_rules_rule_set
            ON exam_count_rules(rule_set_id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_subject_weight_rules_rule_set
            ON subject_weight_rules(rule_set_id);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_cycle_profile_assignments_school_year
            ON cycle_profile_assignments(school_year);

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_student_movements_quarantine_year
            ON student_movements_quarantine(school_year);

-- src: schema.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_students_id_cycle ON students(id, cycle_code)');

-- src: schema.js
CREATE INDEX IF NOT EXISTS idx_teacher_cycle_affiliations_cycle_year
            ON teacher_cycle_affiliations(cycle_code, school_year, is_active);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_notifications_created ON notifications(created_at)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_notifications_read ON notifications(read)`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_grades_unique
                ON grades(student_code, subject, semester, school_year)
            `);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_absences_unique
                ON absences(student_code, month, school_year, absence_type)
            `);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_grades_unique
                ON grades(student_code, subject, semester, school_year)
            `);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_absences_unique
                ON absences(student_code, month, school_year, absence_type)
            `);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_students_year ON students(school_year);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_students_code_year ON students(code, school_year);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_teachers_ppr_year
                ON teachers(ppr, school_year)
                WHERE ppr IS NOT NULL AND ppr != ''
            `);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_school_events_date ON school_events(event_date, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_compensation_date_year ON compensation_tracking(absence_date, school_year)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_compensation_pending ON compensation_tracking(compensated, school_year)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_teacher_aliases_lookup ON teacher_aliases(school_year, alias_normalized)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_teacher_aliases_teacher ON teacher_aliases(teacher_id, school_year)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_grades_year_teacher ON grades(school_year, teacher_id)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_tests_year_teacher ON tests(school_year, teacher_id)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_compensation_year_teacher ON compensation_tracking(school_year, teacher_id)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_sync_conflicts_status ON sync_conflicts(status, created_at);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_sync_conflicts_row ON sync_conflicts(table_name, row_sync_id);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_sync_outbox_conflict_check ON sync_outbox(status, table_name, row_sync_id);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_sync_snapshots_table ON sync_snapshots(table_name)');

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_support_sessions_year
                    ON support_sessions(school_year);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_support_sessions_teacher
                    ON support_sessions(teacher_id, school_year);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_support_sessions_unique
                ON support_sessions(teacher_id, session_date, time_from, section, school_year)
            `);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_name_aliases_lookup
                    ON name_aliases(entity_type, alias_normalized, school_year);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_date ON system_tags(tag_date, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_entity ON system_tags(entity_type, entity_name, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_date ON system_tags(tag_date, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_entity ON system_tags(entity_type, entity_name, school_year)`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_standalone
                     ON system_tags(tag_date, entity_type, COALESCE(entity_id, -1), entity_name, tag_key, school_year)
                     WHERE note_group IS NULL`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_note_entity
                     ON system_tags(note_group, entity_type, COALESCE(entity_id, -1), entity_name)
                     WHERE note_group IS NOT NULL`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_profile_student ON student_profile_data(student_code, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_date ON system_tags(tag_date, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_entity ON system_tags(entity_type, entity_name, school_year)`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_standalone
                     ON system_tags(tag_date, entity_type, COALESCE(entity_id, -1), entity_name, tag_key, school_year)
                     WHERE note_group IS NULL`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_note_entity
                     ON system_tags(note_group, entity_type, COALESCE(entity_id, -1), entity_name)
                     WHERE note_group IS NOT NULL`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_users_firebase_uid
                ON users(firebase_uid)
                WHERE firebase_uid IS NOT NULL AND trim(firebase_uid) != '';

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_users_auth_source ON users(auth_source)');

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_users_invite_status ON users(invite_status)');

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_inspectors_year ON inspectors(school_year)');

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_inspectors_specialty ON inspectors(school_year, specialty)');

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_date ON system_tags(tag_date, school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_tags_entity ON system_tags(entity_type, entity_name, school_year)`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_standalone
                     ON system_tags(tag_date, entity_type, COALESCE(entity_id, -1), entity_name, tag_key, school_year)
                     WHERE note_group IS NULL`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_system_tags_note_entity
                     ON system_tags(note_group, entity_type, COALESCE(entity_id, -1), entity_name)
                     WHERE note_group IS NOT NULL`);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_staff_attendance_absence
                ON staff_attendance(
                    attendance_date,
                    school_year,
                    COALESCE(teacher_id, -1),
                    COALESCE(teacher_name, ''),
                    COALESCE(absence_period, 'full_day')
                )
                WHERE type = 'absence'
            `);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_staff_attendance_late
                ON staff_attendance(
                    attendance_date,
                    school_year,
                    COALESCE(teacher_id, -1),
                    COALESCE(teacher_name, '')
                )
                WHERE type = 'late'
            `);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_invitations_year ON exam_invitations(school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_attendance_session ON exam_attendance(school_year, session_key)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_attendance_teacher ON exam_attendance(school_year, teacher_name)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exams_year_date ON exams(school_year, exam_date)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_proctors_year ON exam_proctors(school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_rooms_year ON exam_rooms(school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_invitations_year_teacher ON exam_invitations(school_year, teacher_name)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_teacher_absences_year ON teacher_absences(school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exam_config_year ON exam_config_data(school_year)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_risk_snapshot_year_level
                     ON student_risk_snapshot(school_year, risk_level)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_logs_entity ON system_logs(entity_type, created_at)`);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_system_logs_action ON system_logs(action, created_at)`);

-- src: migrations.js
CREATE UNIQUE INDEX uidx_exam_invitations_teacher ON exam_invitations(school_year, teacher_id) WHERE teacher_id IS NOT NULL`,
                        `CREATE UNIQUE INDEX uidx_exam_invitations_name ON exam_invitations(school_year, teacher_name) WHERE teacher_id IS NULL`
                    ]
                );

-- src: migrations.js
CREATE UNIQUE INDEX uidx_exam_attendance_teacher ON exam_attendance(school_year, session_key, teacher_id) WHERE teacher_id IS NOT NULL`,
                        `CREATE UNIQUE INDEX uidx_exam_attendance_name ON exam_attendance(school_year, session_key, teacher_name) WHERE teacher_id IS NULL`
                    ]
                );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_profile_student ON student_profile_data(student_code, school_year)`
                );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_profile_student ON student_profile_data(student_code, school_year)`
            );

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_orientation_year
                ON student_orientation(school_year);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_orientation_origin
                ON student_orientation(school_year, origin_stream);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_orientation_section
                ON student_orientation(school_year, section);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_students_year_cycle ON students(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_grades_year_cycle ON grades(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_absences_year_cycle ON absences(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX idx_timetable_data_year_cycle ON timetable_data(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX idx_timetable_data_year_cycle ON timetable_data(school_year, cycle_code);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS uidx_timetable_data_year_cycle ON timetable_data(school_year, cycle_code);

-- src: migrations.js
CREATE UNIQUE INDEX IF NOT EXISTS idx_support_sessions_unique
                    ON support_sessions(teacher_id, session_date, time_from, section, school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_support_sessions_year_cycle
                    ON support_sessions(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_exams_year_cycle ON exams(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_tests_year_cycle ON tests(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_profile_year_cycle ON student_profile_data(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_files_year_cycle ON student_files(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_correspondence_year_cycle ON correspondence(school_year, cycle_code);

-- src: migrations.js
CREATE INDEX IF NOT EXISTS idx_student_movements_year_cycle ON student_movements(school_year, cycle_code);

-- src: stage-transition-schema.js
CREATE INDEX IF NOT EXISTS idx_stage_transitions_student
            ON student_stage_transitions(student_code, to_school_year);
