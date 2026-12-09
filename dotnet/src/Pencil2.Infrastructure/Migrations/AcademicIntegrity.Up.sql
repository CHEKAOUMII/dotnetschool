-- EF owns the transaction, including the migration history row.

CREATE TEMP TABLE p3_guard(ok INTEGER NOT NULL CONSTRAINT unexpected_schema_or_invalid_data CHECK(ok=1));

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type IN ('view','trigger') AND (instr(lower(sql),'grades') > 0 OR instr(lower(sql),'student_massar_transfers') > 0 OR instr(lower(sql),'work_certificates') > 0 OR instr(lower(sql),'grade_import_changes') > 0 OR instr(lower(sql),'school_file_letters') > 0));

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema s, pragma_foreign_key_list(s.name) fk WHERE s.type='table' AND fk."table" IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters') AND s.name NOT IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters'));

CREATE TEMP TABLE p3_sequences AS SELECT name, seq FROM sqlite_sequence WHERE name IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters');

INSERT INTO p3_guard SELECT count(*) = 22 AND count(CASE WHEN name IN ('id', 'absence', 'assessment', 'created_at', 'cycle_code', 'deleted_at', 'grade', 'import_batch_id', 'massar_student_id', 'school_year', 'section', 'semester', 'source_file_name', 'source_sha256', 'student_code', 'student_id', 'subject', 'subject_code', 'teacher_id', 'teacher_name', 'teacher_resolution', 'updated_at') THEN 1 END) = 22 FROM pragma_table_xinfo('grades');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='grades' AND name NOT IN ('IX_grades_cycle_code', 'IX_grades_import_batch_id', 'IX_grades_school_year_cycle_code', 'IX_grades_school_year_cycle_code_subject_code_semester', 'IX_grades_school_year_teacher_id', 'IX_grades_student_id_school_year', 'IX_grades_subject', 'IX_grades_subject_code', 'IX_grades_teacher_id_school_year', 'ix_grades_identity_active', 'ix_grades_identity_null_semester_active', 'ix_grades_legacy_active', 'ix_grades_legacy_null_semester_active'));

CREATE TEMP TABLE p3_grades AS
SELECT id, absence, assessment, created_at, cycle_code, deleted_at, grade, import_batch_id, massar_student_id, school_year, section, semester, source_file_name, source_sha256, student_code, student_id, subject, subject_code, teacher_id, teacher_name, teacher_resolution, updated_at
FROM grades;

INSERT INTO p3_guard SELECT count(*) = 22 AND count(CASE WHEN name IN ('Id', 'StudentCode', 'FamilyName', 'GivenName', 'Direction', 'TransferDate', 'TransferType', 'OriginSchool', 'ReceivingSchool', 'OtherDirectorate', 'OtherAcademy', 'Level', 'SchoolYear', 'CycleCode', 'MovementId', 'CertificateNumber', 'CertificateDate', 'RequestNumber', 'RequestDate', 'CreatedAt', 'UpdatedAt', 'DeletedAt') THEN 1 END) = 22 FROM pragma_table_xinfo('student_massar_transfers');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='student_massar_transfers' AND name NOT IN ('IX_student_massar_transfers_SchoolYear_CycleCode_Direction_StudentCode_TransferDate'));

CREATE TEMP TABLE p3_student_massar_transfers AS
SELECT Id AS id, StudentCode AS student_code, FamilyName AS family_name, GivenName AS given_name, Direction AS direction, TransferDate AS transfer_date, TransferType AS transfer_type, OriginSchool AS origin_school, ReceivingSchool AS receiving_school, OtherDirectorate AS other_directorate, OtherAcademy AS other_academy, Level AS level, SchoolYear AS school_year, CycleCode AS cycle_code, MovementId AS movement_id, CertificateNumber AS certificate_number, CertificateDate AS certificate_date, RequestNumber AS request_number, RequestDate AS request_date, CreatedAt AS created_at, UpdatedAt AS updated_at, DeletedAt AS deleted_at
FROM student_massar_transfers;

INSERT INTO p3_guard SELECT count(*) = 16 AND count(CASE WHEN name IN ('id', 'school_year', 'number', 'language', 'issue_date', 'teacher_id', 'employee_name', 'ppr', 'cin', 'cadre', 'function', 'hire_date', 'created_at', 'updated_at', 'deleted_at', 'gender') THEN 1 END) = 16 FROM pragma_table_xinfo('work_certificates');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='work_certificates' AND name NOT IN ('IX_work_certificates_school_year_number_language'));

CREATE TEMP TABLE p3_work_certificates AS
SELECT id, school_year, number, language, issue_date, teacher_id, employee_name, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at, gender
FROM work_certificates;

INSERT INTO p3_guard SELECT count(*) = 8 AND count(CASE WHEN name IN ('id', 'action', 'batch_id', 'grade_id', 'new_absence', 'new_grade', 'old_absence', 'old_grade') THEN 1 END) = 8 FROM pragma_table_xinfo('grade_import_changes');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='grade_import_changes' AND name NOT IN ('IX_grade_import_changes_batch_id', 'IX_grade_import_changes_grade_id'));

CREATE TEMP TABLE p3_grade_import_changes AS
SELECT id, action, batch_id, grade_id, new_absence, new_grade, old_absence, old_grade
FROM grade_import_changes;

INSERT INTO p3_guard SELECT count(*) = 20 AND count(CASE WHEN name IN ('Id', 'TransferId', 'BatchId', 'Reference', 'LetterDate', 'RecipientSchool', 'RecipientDirectorate', 'RecipientAcademy', 'StudentCode', 'StudentName', 'Section', 'IncomingRequestReference', 'IncomingRequestDate', 'DispatchReference', 'DispatchedOn', 'ReceiptReference', 'ReceivedOn', 'CreatedAt', 'UpdatedAt', 'DeletedAt') THEN 1 END) = 20 FROM pragma_table_xinfo('school_file_letters');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='school_file_letters' AND name NOT IN ('IX_school_file_letters_BatchId_TransferId', 'IX_school_file_letters_TransferId'));

CREATE TEMP TABLE p3_school_file_letters AS
SELECT Id AS id, TransferId AS transfer_id, BatchId AS batch_id, Reference AS reference, LetterDate AS letter_date, RecipientSchool AS recipient_school, RecipientDirectorate AS recipient_directorate, RecipientAcademy AS recipient_academy, StudentCode AS student_code, StudentName AS student_name, Section AS section, IncomingRequestReference AS incoming_request_reference, IncomingRequestDate AS incoming_request_date, DispatchReference AS dispatch_reference, DispatchedOn AS dispatched_on, ReceiptReference AS receipt_reference, ReceivedOn AS received_on, CreatedAt AS created_at, UpdatedAt AS updated_at, DeletedAt AS deleted_at
FROM school_file_letters;

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM grade_import_changes c JOIN grades g ON g.id=c.grade_id WHERE g.cycle_code='primary' AND (c.old_grade>10 OR c.new_grade>10));

DROP TABLE school_file_letters;

DROP TABLE grade_import_changes;

DROP TABLE work_certificates;

DROP TABLE student_massar_transfers;

DROP TABLE grades;

CREATE UNIQUE INDEX AK_student_movements_id_school_year_cycle_code ON student_movements(id, school_year, cycle_code);

CREATE TABLE "grades" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grades" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    "student_code" TEXT NOT NULL,
    "section" TEXT NULL,
    "subject" TEXT NOT NULL,
    "grade" REAL NULL,
    "semester" TEXT NULL,
    "subject_code" TEXT NULL,
    "assessment" TEXT NULL,
    "absence" TEXT NULL,
    "massar_student_id" INTEGER NULL,
    "source_file_name" TEXT NULL,
    "source_sha256" TEXT NULL,
    "import_batch_id" INTEGER NULL,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "teacher_resolution" TEXT NULL,
    CONSTRAINT "CK_grades_mark_absence" CHECK ((grade IS NULL OR (typeof(grade) IN ('integer','real') AND grade BETWEEN 0 AND CASE WHEN cycle_code = 'primary' THEN 10 ELSE 20 END)) AND (absence IS NULL OR (absence = 'justified' AND grade IS NULL))),
    CONSTRAINT "FK_grades_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject" FOREIGN KEY ("subject") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_grade_import_batches_import_batch_id" FOREIGN KEY ("import_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, section, subject, grade, semester, subject_code, assessment, absence, massar_student_id, source_file_name, source_sha256, import_batch_id, teacher_id, teacher_name, created_at, updated_at, deleted_at, teacher_resolution)
SELECT id, school_year, cycle_code, student_id, student_code, section, subject, grade, semester, subject_code, assessment, absence, massar_student_id, source_file_name, source_sha256, import_batch_id, teacher_id, teacher_name, created_at, updated_at, deleted_at, teacher_resolution FROM p3_grades;

CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code");

CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;

CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id");

CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;

CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code");

CREATE INDEX "IX_grades_school_year_cycle_code_section_student_code_subject_semester" ON "grades" ("school_year", "cycle_code", "section", "student_code", "subject", "semester") WHERE deleted_at IS NULL;

CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester");

CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id");

CREATE INDEX "IX_grades_student_id_school_year" ON "grades" ("student_id", "school_year");

CREATE INDEX "IX_grades_subject" ON "grades" ("subject");

CREATE INDEX "IX_grades_subject_code" ON "grades" ("subject_code");

CREATE INDEX "IX_grades_teacher_id_school_year" ON "grades" ("teacher_id", "school_year");

DROP TABLE p3_grades;

CREATE TABLE "student_massar_transfers" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_massar_transfers" PRIMARY KEY AUTOINCREMENT,
    "student_code" TEXT NOT NULL,
    "family_name" TEXT NOT NULL,
    "given_name" TEXT NOT NULL,
    "direction" TEXT NOT NULL,
    "transfer_date" TEXT NOT NULL,
    "transfer_type" TEXT NOT NULL,
    "origin_school" TEXT NOT NULL,
    "receiving_school" TEXT NOT NULL,
    "other_directorate" TEXT NOT NULL,
    "other_academy" TEXT NOT NULL,
    "level" TEXT NOT NULL,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "movement_id" INTEGER NULL,
    "certificate_number" TEXT NULL,
    "certificate_date" TEXT NULL,
    "request_number" TEXT NULL,
    "request_date" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "FK_student_massar_transfers_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_student_massar_transfers_student_movements_movement_id_school_year_cycle_code" FOREIGN KEY ("movement_id", "school_year", "cycle_code") REFERENCES "student_movements" ("id", "school_year", "cycle_code") ON DELETE RESTRICT
);

INSERT INTO student_massar_transfers (id, student_code, family_name, given_name, direction, transfer_date, transfer_type, origin_school, receiving_school, other_directorate, other_academy, level, school_year, cycle_code, movement_id, certificate_number, certificate_date, request_number, request_date, created_at, updated_at, deleted_at)
SELECT id, student_code, family_name, given_name, direction, transfer_date, transfer_type, origin_school, receiving_school, other_directorate, other_academy, level, school_year, cycle_code, movement_id, certificate_number, certificate_date, request_number, request_date, created_at, updated_at, deleted_at FROM p3_student_massar_transfers;

CREATE INDEX "IX_student_massar_transfers_cycle_code" ON "student_massar_transfers" ("cycle_code");

CREATE UNIQUE INDEX "IX_student_massar_transfers_movement_id" ON "student_massar_transfers" ("movement_id") WHERE movement_id IS NOT NULL AND deleted_at IS NULL;

CREATE INDEX "IX_student_massar_transfers_movement_id_school_year_cycle_code" ON "student_massar_transfers" ("movement_id", "school_year", "cycle_code");

CREATE UNIQUE INDEX "IX_student_massar_transfers_school_year_cycle_code_direction_student_code_transfer_date" ON "student_massar_transfers" ("school_year", "cycle_code", "direction", "student_code", "transfer_date") WHERE deleted_at IS NULL;

DROP TABLE p3_student_massar_transfers;

CREATE TABLE "work_certificates" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_work_certificates" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "number" INTEGER NOT NULL,
    "language" TEXT NOT NULL,
    "issue_date" TEXT NOT NULL,
    "teacher_id" INTEGER NOT NULL,
    "employee_name" TEXT NOT NULL,
    "gender" TEXT NULL,
    "ppr" TEXT NULL,
    "cin" TEXT NULL,
    "cadre" TEXT NULL,
    "function" TEXT NULL,
    "hire_date" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_work_certificates_language" CHECK (language IN ('Arabic','French')),
    CONSTRAINT "CK_work_certificates_number" CHECK (typeof(number) = 'integer' AND number BETWEEN 1 AND 999999999),
    CONSTRAINT "FK_work_certificates_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

INSERT INTO work_certificates (id, school_year, number, language, issue_date, teacher_id, employee_name, gender, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at)
SELECT id, school_year, number, language, issue_date, teacher_id, employee_name, gender, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at FROM p3_work_certificates;

CREATE UNIQUE INDEX "IX_work_certificates_school_year_number_language" ON "work_certificates" ("school_year", "number", "language");

CREATE INDEX "IX_work_certificates_teacher_id_school_year" ON "work_certificates" ("teacher_id", "school_year");

DROP TABLE p3_work_certificates;

CREATE TABLE "grade_import_changes" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_changes" PRIMARY KEY AUTOINCREMENT,
    "batch_id" INTEGER NOT NULL,
    "grade_id" INTEGER NOT NULL,
    "action" TEXT NOT NULL,
    "old_grade" REAL NULL,
    "old_absence" TEXT NULL,
    "new_grade" REAL NULL,
    "new_absence" TEXT NULL,
    CONSTRAINT "CK_grade_import_changes_action" CHECK (action IN ('insert','update')),
    CONSTRAINT "CK_grade_import_changes_new_value" CHECK ((new_grade IS NULL OR (typeof(new_grade) IN ('integer','real') AND new_grade BETWEEN 0 AND 20)) AND (new_absence IS NULL OR (new_absence = 'justified' AND new_grade IS NULL))),
    CONSTRAINT "CK_grade_import_changes_old_value" CHECK ((old_grade IS NULL OR (typeof(old_grade) IN ('integer','real') AND old_grade BETWEEN 0 AND 20)) AND (old_absence IS NULL OR (old_absence = 'justified' AND old_grade IS NULL))),
    CONSTRAINT "FK_grade_import_changes_grade_import_batches_batch_id" FOREIGN KEY ("batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grade_import_changes_grades_grade_id" FOREIGN KEY ("grade_id") REFERENCES "grades" ("id") ON DELETE RESTRICT
);

INSERT INTO grade_import_changes (id, batch_id, grade_id, action, old_grade, old_absence, new_grade, new_absence)
SELECT id, batch_id, grade_id, action, old_grade, old_absence, new_grade, new_absence FROM p3_grade_import_changes;

CREATE INDEX "IX_grade_import_changes_batch_id" ON "grade_import_changes" ("batch_id");

CREATE INDEX "IX_grade_import_changes_grade_id" ON "grade_import_changes" ("grade_id");

DROP TABLE p3_grade_import_changes;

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

INSERT INTO school_file_letters (id, transfer_id, batch_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, incoming_request_reference, incoming_request_date, dispatch_reference, dispatched_on, receipt_reference, received_on, created_at, updated_at, deleted_at)
SELECT id, transfer_id, batch_id, reference, letter_date, recipient_school, recipient_directorate, recipient_academy, student_code, student_name, section, incoming_request_reference, incoming_request_date, dispatch_reference, dispatched_on, receipt_reference, received_on, created_at, updated_at, deleted_at FROM p3_school_file_letters;

CREATE UNIQUE INDEX "IX_school_file_letters_batch_id_transfer_id" ON "school_file_letters" ("batch_id", "transfer_id");

CREATE INDEX "IX_school_file_letters_transfer_id" ON "school_file_letters" ("transfer_id");

DROP TABLE p3_school_file_letters;

-- A CHECK cannot consult the parent grade for its cycle.

CREATE TRIGGER tr_grade_history_insert BEFORE INSERT ON grade_import_changes
WHEN (NEW.old_grade > 10 OR NEW.new_grade > 10) AND EXISTS
    (SELECT 1 FROM grades WHERE id = NEW.grade_id AND cycle_code = 'primary')
BEGIN
    SELECT RAISE(ABORT, 'Primary grade history exceeds 10');
END;

CREATE TRIGGER tr_grade_history_update BEFORE UPDATE ON grade_import_changes
WHEN (NEW.old_grade > 10 OR NEW.new_grade > 10) AND EXISTS
    (SELECT 1 FROM grades WHERE id = NEW.grade_id AND cycle_code = 'primary')
BEGIN
    SELECT RAISE(ABORT, 'Primary grade history exceeds 10');
END;

CREATE TRIGGER tr_grade_history_cycle BEFORE UPDATE OF cycle_code ON grades
WHEN NEW.cycle_code = 'primary' AND OLD.cycle_code <> NEW.cycle_code AND EXISTS
    (SELECT 1 FROM grade_import_changes WHERE grade_id = OLD.id AND (old_grade > 10 OR new_grade > 10))
BEGIN
    SELECT RAISE(ABORT, 'Primary grade history exceeds 10');
END;

UPDATE sqlite_sequence SET seq=max(seq,(SELECT s.seq FROM p3_sequences s WHERE s.name=sqlite_sequence.name)) WHERE name IN (SELECT name FROM p3_sequences);
INSERT INTO sqlite_sequence(name,seq) SELECT name,seq FROM p3_sequences s WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name=s.name);
DROP TABLE p3_sequences;

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);

DROP TABLE p3_guard;
