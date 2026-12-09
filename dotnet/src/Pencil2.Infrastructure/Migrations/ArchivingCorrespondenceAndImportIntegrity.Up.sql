-- EF owns the transaction, including the migration history row.

CREATE TEMP TABLE p4_guard(ok INTEGER NOT NULL CONSTRAINT unexpected_schema_or_invalid_data CHECK(ok=1));

CREATE TEMP TABLE p4_preflight_errors(code TEXT NOT NULL);
CREATE TEMP TRIGGER p4_preflight_guard
BEFORE INSERT ON p4_preflight_errors
BEGIN
    SELECT CASE
        WHEN NEW.code = 'import_batches_grade_batch_missing_scope' THEN
            RAISE(ABORT, 'migration_0034_preflight: import_batches has non-null grade_batch_id without school_year or cycle_code.')
        WHEN NEW.code = 'import_batches_grade_batch_scope_mismatch' THEN
            RAISE(ABORT, 'migration_0034_preflight: import_batches has grade_batch_id referencing a grade_import_batches row in another school_year or cycle_code.')
        WHEN NEW.code = 'import_batches_grade_batch_duplicate' THEN
            RAISE(ABORT, 'migration_0034_preflight: import_batches has duplicate non-null grade_batch_id references.')
        ELSE
            RAISE(ABORT, 'migration_0034_preflight: unexpected preflight failure.')
    END;
END;

INSERT INTO p4_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);

INSERT INTO p4_guard SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema
    WHERE type IN ('view','trigger')
      AND (instr(lower(sql),'school_file_letters') > 0 OR instr(lower(sql),'import_batches') > 0)
);

INSERT INTO p4_guard SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema s, pragma_foreign_key_list(s.name) fk
    WHERE s.type = 'table'
      AND fk."table" IN ('school_file_letters', 'import_batches')
      AND s.name NOT IN ('school_file_letters', 'import_batches')
);

INSERT INTO p4_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_table_xinfo('students') WHERE name = 'archived_at');
INSERT INTO p4_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_table_xinfo('teachers') WHERE name = 'archived_at');

INSERT INTO p4_guard SELECT count(*) = 20 AND count(CASE WHEN name IN (
    'id', 'transfer_id', 'batch_id', 'reference', 'letter_date',
    'recipient_school', 'recipient_directorate', 'recipient_academy',
    'student_code', 'student_name', 'section',
    'incoming_request_reference', 'incoming_request_date',
    'dispatch_reference', 'dispatched_on', 'receipt_reference', 'received_on',
    'created_at', 'updated_at', 'deleted_at'
) THEN 1 END) = 20 FROM pragma_table_xinfo('school_file_letters');

INSERT INTO p4_guard SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema
    WHERE type = 'index' AND sql IS NOT NULL AND tbl_name = 'school_file_letters'
      AND name NOT IN ('IX_school_file_letters_batch_id_transfer_id', 'IX_school_file_letters_transfer_id')
);

INSERT INTO p4_guard SELECT count(*) = 18 AND count(CASE WHEN name IN (
    'id', 'actor_user_id', 'kind', 'school_year', 'cycle_code',
    'source_file_name', 'source_sha256', 'executor_instance_id',
    'started_at_utc', 'finished_at_utc', 'status',
    'committed_count', 'skipped_count', 'rejected_count',
    'count_unit', 'error_code', 'grade_batch_id', 'raw_coverage'
) THEN 1 END) = 18 FROM pragma_table_xinfo('import_batches');

INSERT INTO p4_guard SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema
    WHERE type = 'index' AND sql IS NOT NULL AND tbl_name = 'import_batches'
      AND name NOT IN (
          'IX_import_batches_cycle_code',
          'IX_import_batches_grade_batch_id',
          'ix_import_batches_school_year_cycle_code_started_at_utc'
      )
);

-- Inspect existing import_batches.grade_batch_id rows before tightening scope & uniqueness.
INSERT INTO p4_preflight_errors(code)
SELECT 'import_batches_grade_batch_missing_scope'
WHERE EXISTS (
    SELECT 1 FROM import_batches
    WHERE grade_batch_id IS NOT NULL
      AND (school_year IS NULL OR cycle_code IS NULL)
);

INSERT INTO p4_preflight_errors(code)
SELECT 'import_batches_grade_batch_scope_mismatch'
WHERE EXISTS (
    SELECT 1
    FROM import_batches ib
    LEFT JOIN grade_import_batches gb ON gb.id = ib.grade_batch_id
    WHERE ib.grade_batch_id IS NOT NULL
      AND (gb.id IS NULL OR ib.school_year <> gb.school_year OR ib.cycle_code <> gb.cycle_code)
);

INSERT INTO p4_preflight_errors(code)
SELECT 'import_batches_grade_batch_duplicate'
WHERE EXISTS (
    SELECT 1 FROM import_batches
    WHERE grade_batch_id IS NOT NULL
    GROUP BY grade_batch_id
    HAVING COUNT(*) > 1
);

-- 1. Additive archiving timestamps on students and teachers.
-- Existing unique partial indexes remain filtered by deleted_at IS NULL only,
-- so archived students and archived teachers with a non-empty PPR retain their reservations.
ALTER TABLE "students" ADD COLUMN "archived_at" TEXT NULL;
ALTER TABLE "teachers" ADD COLUMN "archived_at" TEXT NULL;

-- 2. Alternate key on grade_import_batches for composite (grade_batch_id, school_year, cycle_code) FK.
CREATE UNIQUE INDEX "AK_grade_import_batches_id_school_year_cycle_code" ON "grade_import_batches" ("id", "school_year", "cycle_code");

-- Capture autoincrement high-water marks for rebuilt tables.
CREATE TEMP TABLE p4_sequences AS
SELECT name, seq FROM sqlite_sequence WHERE name IN ('school_file_letters', 'import_batches');

-- 3. Stage and safely classify existing school_file_letters without guessing ambiguous transfers.
CREATE TEMP TABLE p4_school_file_letters AS
SELECT id, transfer_id, batch_id, reference, letter_date,
       recipient_school, recipient_directorate, recipient_academy,
       student_code, student_name, section,
       incoming_request_reference, incoming_request_date,
       dispatch_reference, dispatched_on, receipt_reference, received_on,
       created_at, updated_at, deleted_at
FROM school_file_letters;

CREATE TEMP TABLE p4_live_letter_chain AS
SELECT
    l.id,
    l.transfer_id,
    l.letter_date,
    l.dispatched_on,
    l.received_on,
    l.created_at,
    ROW_NUMBER() OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS rn,
    COUNT(*) OVER (PARTITION BY l.transfer_id) AS live_count,
    LAG(l.id) OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS prev_id,
    LAG(l.letter_date) OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS prev_letter_date,
    LAG(l.dispatched_on) OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS prev_dispatched_on,
    LAG(l.received_on) OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS prev_received_on,
    LAG(l.created_at) OVER (PARTITION BY l.transfer_id ORDER BY l.id ASC) AS prev_created_at
FROM p4_school_file_letters l
WHERE l.deleted_at IS NULL;

-- A transfer with 1 live letter is unambiguously an initial authoritative letter.
-- A transfer with >=2 live letters is resolved ONLY when the owning transfer is an arrival
-- and every adjacent pair in id order forms a provably valid, unreceived linear renewal chain.
-- Any other multi-letter transfer stays unresolved (is_authoritative = 0 for all rows, no guessed
-- supersedes_letter_id) and its transfer_id is logged to audit_log without PII for owner review.
CREATE TEMP TABLE p4_transfer_resolution AS
SELECT
    c.transfer_id,
    MAX(c.live_count) AS live_count,
    (
        SELECT group_concat(CAST(sub.id AS TEXT), ',')
        FROM (
            SELECT x.id
            FROM p4_live_letter_chain x
            WHERE x.transfer_id = c.transfer_id
            ORDER BY x.id ASC
        ) sub
    ) AS letter_ids,
    CASE
        WHEN MAX(c.live_count) = 1 THEN 1
        WHEN t.direction = 'arrival'
         AND MIN(CASE
                WHEN c.rn = 1 THEN 1
                WHEN c.prev_dispatched_on IS NOT NULL
                 AND c.prev_received_on IS NULL
                 AND c.prev_letter_date <= c.prev_dispatched_on
                 AND c.prev_dispatched_on <= c.letter_date
                 AND c.prev_created_at <= c.created_at
                 AND (
                     c.prev_letter_date < c.letter_date
                     OR c.prev_created_at < c.created_at
                     OR c.dispatched_on IS NULL
                     OR c.prev_dispatched_on < c.dispatched_on
                 ) THEN 1
                ELSE 0
             END) = 1 THEN 1
        ELSE 0
    END AS is_resolved
FROM p4_live_letter_chain c
JOIN student_massar_transfers t ON t.id = c.transfer_id
GROUP BY c.transfer_id, t.direction;

-- 4. Stage import_batches before rebuild.
CREATE TEMP TABLE p4_import_batches AS
SELECT id, actor_user_id, kind, school_year, cycle_code,
       source_file_name, source_sha256, executor_instance_id,
       started_at_utc, finished_at_utc, status,
       committed_count, skipped_count, rejected_count,
       count_unit, error_code, grade_batch_id, raw_coverage
FROM import_batches;

DROP TABLE "school_file_letters";
DROP TABLE "import_batches";

CREATE TABLE "school_file_letters" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_school_file_letters" PRIMARY KEY AUTOINCREMENT,
    "transfer_id" INTEGER NOT NULL,
    "batch_id" TEXT NOT NULL,
    "issuance_kind" TEXT NOT NULL,
    "is_authoritative" INTEGER NOT NULL,
    "supersedes_letter_id" INTEGER NULL,
    "reference" TEXT NOT NULL,
    "letter_date" TEXT NOT NULL,
    "recipient_school" TEXT NOT NULL,
    "recipient_directorate" TEXT NOT NULL,
    "recipient_academy" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_name" TEXT NOT NULL,
    "section" TEXT NOT NULL,
    "incoming_request_reference" TEXT NULL,
    "incoming_request_date" TEXT NULL,
    "dispatch_reference" TEXT NULL,
    "dispatched_on" TEXT NULL,
    "receipt_reference" TEXT NULL,
    "received_on" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "AK_school_file_letters_id_transfer_id" UNIQUE ("id", "transfer_id"),
    CONSTRAINT "CK_school_file_letters_authoritative" CHECK (is_authoritative IN (0, 1)),
    CONSTRAINT "CK_school_file_letters_issuance_kind" CHECK (issuance_kind IN ('initial','renewal','correction')),
    CONSTRAINT "CK_school_file_letters_lineage" CHECK ((issuance_kind = 'initial' AND supersedes_letter_id IS NULL) OR (issuance_kind IN ('renewal','correction') AND supersedes_letter_id IS NOT NULL)),
    CONSTRAINT "CK_school_file_letters_no_self_supersede" CHECK (supersedes_letter_id IS NULL OR supersedes_letter_id <> id),
    CONSTRAINT "FK_school_file_letters_school_file_letters_supersedes_letter_id_transfer_id" FOREIGN KEY ("supersedes_letter_id", "transfer_id") REFERENCES "school_file_letters" ("id", "transfer_id") ON DELETE RESTRICT,
    CONSTRAINT "FK_school_file_letters_student_massar_transfers_transfer_id" FOREIGN KEY ("transfer_id") REFERENCES "student_massar_transfers" ("id") ON DELETE RESTRICT
);

-- Insert ordered by id ASC so every resolved renewal's predecessor exists before its successor.
INSERT INTO "school_file_letters" (
    "id", "transfer_id", "batch_id", "issuance_kind", "is_authoritative", "supersedes_letter_id",
    "reference", "letter_date", "recipient_school", "recipient_directorate", "recipient_academy",
    "student_code", "student_name", "section",
    "incoming_request_reference", "incoming_request_date",
    "dispatch_reference", "dispatched_on", "receipt_reference", "received_on",
    "created_at", "updated_at", "deleted_at"
)
SELECT
    l.id,
    l.transfer_id,
    l.batch_id,
    CASE
        WHEN l.deleted_at IS NOT NULL THEN 'initial'
        WHEN r.is_resolved = 1 AND c.rn > 1 THEN 'renewal'
        ELSE 'initial'
    END AS issuance_kind,
    CASE
        WHEN l.deleted_at IS NOT NULL THEN 0
        WHEN r.is_resolved = 1 AND c.rn = c.live_count THEN 1
        ELSE 0
    END AS is_authoritative,
    CASE
        WHEN l.deleted_at IS NOT NULL THEN NULL
        WHEN r.is_resolved = 1 AND c.rn > 1 THEN c.prev_id
        ELSE NULL
    END AS supersedes_letter_id,
    l.reference,
    l.letter_date,
    l.recipient_school,
    l.recipient_directorate,
    l.recipient_academy,
    l.student_code,
    l.student_name,
    l.section,
    l.incoming_request_reference,
    l.incoming_request_date,
    l.dispatch_reference,
    l.dispatched_on,
    l.receipt_reference,
    l.received_on,
    l.created_at,
    l.updated_at,
    l.deleted_at
FROM p4_school_file_letters l
LEFT JOIN p4_live_letter_chain c ON c.id = l.id
LEFT JOIN p4_transfer_resolution r ON r.transfer_id = l.transfer_id
ORDER BY l.id ASC;

CREATE UNIQUE INDEX "IX_school_file_letters_batch_id_transfer_id" ON "school_file_letters" ("batch_id", "transfer_id");
CREATE INDEX "IX_school_file_letters_supersedes_letter_id_transfer_id" ON "school_file_letters" ("supersedes_letter_id", "transfer_id");
CREATE INDEX "IX_school_file_letters_transfer_id" ON "school_file_letters" ("transfer_id");
CREATE UNIQUE INDEX "ix_school_file_letters_supersedes_letter_id_active" ON "school_file_letters" ("supersedes_letter_id") WHERE supersedes_letter_id IS NOT NULL AND deleted_at IS NULL;
CREATE UNIQUE INDEX "ix_school_file_letters_transfer_authoritative_active" ON "school_file_letters" ("transfer_id") WHERE is_authoritative = 1 AND deleted_at IS NULL;

-- Record PII-free review entries for ambiguous legacy transfers that start without an authoritative letter.
INSERT INTO "audit_log" (
    "utc_at", "actor_user_id", "action", "entity_type", "entity_id",
    "cycle_code", "before_json", "after_json", "reason"
)
SELECT
    strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
    NULL,
    'Updated',
    'StudentTransfer',
    CAST(r.transfer_id AS TEXT),
    t.cycle_code,
    NULL,
    json_object(
        'transfer_id', r.transfer_id,
        'school_year', t.school_year,
        'cycle_code', t.cycle_code,
        'direction', t.direction,
        'live_letter_count', r.live_count,
        'letter_ids', json('[' || r.letter_ids || ']'),
        'needs_authoritative_review', json('true')
    ),
    'migration_0034: ambiguous legacy school_file_letters history requires owner review before assigning an authoritative version'
FROM p4_transfer_resolution r
JOIN student_massar_transfers t ON t.id = r.transfer_id
WHERE r.is_resolved = 0;

CREATE TABLE "import_batches" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_import_batches" PRIMARY KEY AUTOINCREMENT,
    "actor_user_id" INTEGER NOT NULL,
    "kind" TEXT NULL,
    "school_year" TEXT NULL,
    "cycle_code" TEXT NULL,
    "source_file_name" TEXT NULL,
    "source_sha256" TEXT NULL,
    "executor_instance_id" TEXT NOT NULL,
    "started_at_utc" TEXT NOT NULL,
    "finished_at_utc" TEXT NULL,
    "status" TEXT NOT NULL,
    "committed_count" INTEGER NOT NULL,
    "skipped_count" INTEGER NOT NULL,
    "rejected_count" INTEGER NOT NULL,
    "count_unit" TEXT NULL,
    "error_code" TEXT NULL,
    "grade_batch_id" INTEGER NULL,
    "raw_coverage" TEXT NOT NULL,
    CONSTRAINT "CK_import_batches_grade_batch_scope" CHECK (grade_batch_id IS NULL OR (school_year IS NOT NULL AND cycle_code IS NOT NULL)),
    CONSTRAINT "FK_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_import_batches_grade_import_batches_grade_batch_id_school_year_cycle_code" FOREIGN KEY ("grade_batch_id", "school_year", "cycle_code") REFERENCES "grade_import_batches" ("id", "school_year", "cycle_code") ON DELETE RESTRICT
);

INSERT INTO "import_batches" (
    "id", "actor_user_id", "kind", "school_year", "cycle_code",
    "source_file_name", "source_sha256", "executor_instance_id",
    "started_at_utc", "finished_at_utc", "status",
    "committed_count", "skipped_count", "rejected_count",
    "count_unit", "error_code", "grade_batch_id", "raw_coverage"
)
SELECT
    id, actor_user_id, kind, school_year, cycle_code,
    source_file_name, source_sha256, executor_instance_id,
    started_at_utc, finished_at_utc, status,
    committed_count, skipped_count, rejected_count,
    count_unit, error_code, grade_batch_id, raw_coverage
FROM p4_import_batches;

CREATE INDEX "IX_import_batches_cycle_code" ON "import_batches" ("cycle_code");
CREATE INDEX "IX_import_batches_grade_batch_id_school_year_cycle_code" ON "import_batches" ("grade_batch_id", "school_year", "cycle_code");
CREATE UNIQUE INDEX "ix_import_batches_grade_batch_id_unique" ON "import_batches" ("grade_batch_id") WHERE grade_batch_id IS NOT NULL;
CREATE INDEX "ix_import_batches_school_year_cycle_code_started_at_utc" ON "import_batches" ("school_year", "cycle_code", "started_at_utc");

UPDATE sqlite_sequence
SET seq = max(seq, (SELECT s.seq FROM p4_sequences s WHERE s.name = sqlite_sequence.name))
WHERE name IN (SELECT name FROM p4_sequences);

INSERT INTO sqlite_sequence(name, seq)
SELECT name, seq FROM p4_sequences s
WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = s.name);

DROP TABLE p4_import_batches;
DROP TABLE p4_transfer_resolution;
DROP TABLE p4_live_letter_chain;
DROP TABLE p4_school_file_letters;
DROP TABLE p4_sequences;
DROP TRIGGER p4_preflight_guard;
DROP TABLE p4_preflight_errors;

INSERT INTO p4_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);
DROP TABLE p4_guard;
