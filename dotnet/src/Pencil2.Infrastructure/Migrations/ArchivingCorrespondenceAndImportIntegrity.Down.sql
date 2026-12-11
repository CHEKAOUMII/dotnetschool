-- EF owns the transaction, including the migration history row.

CREATE TEMP TABLE p4_guard(ok INTEGER NOT NULL CONSTRAINT unexpected_schema_or_invalid_data CHECK(ok=1));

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

INSERT INTO p4_guard SELECT EXISTS (SELECT 1 FROM pragma_table_xinfo('students') WHERE name = 'archived_at');
INSERT INTO p4_guard SELECT EXISTS (SELECT 1 FROM pragma_table_xinfo('teachers') WHERE name = 'archived_at');

INSERT INTO p4_guard SELECT count(*) = 23 AND count(CASE WHEN name IN (
    'id', 'transfer_id', 'batch_id', 'issuance_kind', 'is_authoritative', 'supersedes_letter_id',
    'reference', 'letter_date', 'recipient_school', 'recipient_directorate', 'recipient_academy',
    'student_code', 'student_name', 'section',
    'incoming_request_reference', 'incoming_request_date',
    'dispatch_reference', 'dispatched_on', 'receipt_reference', 'received_on',
    'created_at', 'updated_at', 'deleted_at'
) THEN 1 END) = 23 FROM pragma_table_xinfo('school_file_letters');

INSERT INTO p4_guard SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema
    WHERE type = 'index' AND sql IS NOT NULL AND tbl_name = 'school_file_letters'
      AND name NOT IN (
          'IX_school_file_letters_batch_id_transfer_id',
          'IX_school_file_letters_supersedes_letter_id_transfer_id',
          'IX_school_file_letters_transfer_id',
          'ix_school_file_letters_supersedes_letter_id_active',
          'ix_school_file_letters_transfer_authoritative_active'
      )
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
          'IX_import_batches_grade_batch_id_school_year_cycle_code',
          'ix_import_batches_grade_batch_id_unique',
          'ix_import_batches_school_year_cycle_code_started_at_utc'
      )
);

CREATE TEMP TABLE p4_sequences AS
SELECT name, seq FROM sqlite_sequence WHERE name IN ('school_file_letters', 'import_batches');

CREATE TEMP TABLE p4_school_file_letters AS
SELECT id, transfer_id, batch_id, reference, letter_date,
       recipient_school, recipient_directorate, recipient_academy,
       student_code, student_name, section,
       incoming_request_reference, incoming_request_date,
       dispatch_reference, dispatched_on, receipt_reference, received_on,
       created_at, updated_at, deleted_at
FROM school_file_letters;

CREATE TEMP TABLE p4_import_batches AS
SELECT id, actor_user_id, kind, school_year, cycle_code,
       source_file_name, source_sha256, executor_instance_id,
       started_at_utc, finished_at_utc, status,
       committed_count, skipped_count, rejected_count,
       count_unit, error_code, grade_batch_id, raw_coverage
FROM import_batches;

-- Break self-FK links before DROP TABLE so foreign_keys = 1 never blocks table drop.
UPDATE "school_file_letters"
SET "issuance_kind" = 'initial',
    "supersedes_letter_id" = NULL
WHERE "supersedes_letter_id" IS NOT NULL;

DROP TABLE "school_file_letters";
DROP TABLE "import_batches";
DROP INDEX "AK_grade_import_batches_id_school_year_cycle_code";

CREATE TABLE "school_file_letters" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_school_file_letters" PRIMARY KEY AUTOINCREMENT,
    "transfer_id" INTEGER NOT NULL,
    "batch_id" TEXT NOT NULL,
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
    CONSTRAINT "FK_school_file_letters_student_massar_transfers_transfer_id" FOREIGN KEY ("transfer_id") REFERENCES "student_massar_transfers" ("id") ON DELETE RESTRICT
);

INSERT INTO "school_file_letters" (
    "id", "transfer_id", "batch_id", "reference", "letter_date",
    "recipient_school", "recipient_directorate", "recipient_academy",
    "student_code", "student_name", "section",
    "incoming_request_reference", "incoming_request_date",
    "dispatch_reference", "dispatched_on", "receipt_reference", "received_on",
    "created_at", "updated_at", "deleted_at"
)
SELECT id, transfer_id, batch_id, reference, letter_date,
       recipient_school, recipient_directorate, recipient_academy,
       student_code, student_name, section,
       incoming_request_reference, incoming_request_date,
       dispatch_reference, dispatched_on, receipt_reference, received_on,
       created_at, updated_at, deleted_at
FROM p4_school_file_letters;

CREATE UNIQUE INDEX "IX_school_file_letters_batch_id_transfer_id" ON "school_file_letters" ("batch_id", "transfer_id");
CREATE INDEX "IX_school_file_letters_transfer_id" ON "school_file_letters" ("transfer_id");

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
    CONSTRAINT "FK_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_import_batches_grade_import_batches_grade_batch_id" FOREIGN KEY ("grade_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT
);

INSERT INTO "import_batches" (
    "id", "actor_user_id", "kind", "school_year", "cycle_code",
    "source_file_name", "source_sha256", "executor_instance_id",
    "started_at_utc", "finished_at_utc", "status",
    "committed_count", "skipped_count", "rejected_count",
    "count_unit", "error_code", "grade_batch_id", "raw_coverage"
)
SELECT id, actor_user_id, kind, school_year, cycle_code,
       source_file_name, source_sha256, executor_instance_id,
       started_at_utc, finished_at_utc, status,
       committed_count, skipped_count, rejected_count,
       count_unit, error_code, grade_batch_id, raw_coverage
FROM p4_import_batches;

CREATE INDEX "IX_import_batches_cycle_code" ON "import_batches" ("cycle_code");
CREATE INDEX "IX_import_batches_grade_batch_id" ON "import_batches" ("grade_batch_id");
CREATE INDEX "ix_import_batches_school_year_cycle_code_started_at_utc" ON "import_batches" ("school_year", "cycle_code", "started_at_utc");

ALTER TABLE "students" DROP COLUMN "archived_at";
ALTER TABLE "teachers" DROP COLUMN "archived_at";

UPDATE sqlite_sequence
SET seq = max(seq, (SELECT s.seq FROM p4_sequences s WHERE s.name = sqlite_sequence.name))
WHERE name IN (SELECT name FROM p4_sequences);

INSERT INTO sqlite_sequence(name, seq)
SELECT name, seq FROM p4_sequences s
WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = s.name);

DROP TABLE p4_import_batches;
DROP TABLE p4_school_file_letters;
DROP TABLE p4_sequences;

INSERT INTO p4_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);
DROP TABLE p4_guard;
