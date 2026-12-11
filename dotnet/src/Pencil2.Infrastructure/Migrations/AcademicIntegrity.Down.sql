-- EF owns the transaction, including the migration history row.

CREATE TEMP TABLE p3_guard(ok INTEGER NOT NULL CONSTRAINT unexpected_schema_or_invalid_data CHECK(ok=1));

DROP TRIGGER tr_grade_history_insert;

DROP TRIGGER tr_grade_history_update;

DROP TRIGGER tr_grade_history_cycle;

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type IN ('view','trigger') AND (instr(lower(sql),'grades') > 0 OR instr(lower(sql),'student_massar_transfers') > 0 OR instr(lower(sql),'work_certificates') > 0 OR instr(lower(sql),'grade_import_changes') > 0 OR instr(lower(sql),'school_file_letters') > 0));

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema s, pragma_foreign_key_list(s.name) fk WHERE s.type='table' AND fk."table" IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters') AND s.name NOT IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters'));

CREATE TEMP TABLE p3_sequences AS SELECT name, seq FROM sqlite_sequence WHERE name IN ('grades', 'student_massar_transfers', 'work_certificates', 'grade_import_changes', 'school_file_letters');

INSERT INTO p3_guard SELECT count(*) = 22 AND count(CASE WHEN name IN ('id', 'school_year', 'cycle_code', 'student_id', 'student_code', 'section', 'subject', 'grade', 'semester', 'subject_code', 'assessment', 'absence', 'massar_student_id', 'source_file_name', 'source_sha256', 'import_batch_id', 'teacher_id', 'teacher_name', 'created_at', 'updated_at', 'deleted_at', 'teacher_resolution') THEN 1 END) = 22 FROM pragma_table_xinfo('grades');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='grades' AND name NOT IN ('IX_grades_cycle_code', 'ix_grades_identity_active', 'ix_grades_identity_null_semester_active', 'IX_grades_import_batch_id', 'ix_grades_legacy_active', 'ix_grades_legacy_null_semester_active', 'IX_grades_school_year_cycle_code', 'IX_grades_school_year_cycle_code_section_student_code_subject_semester', 'IX_grades_school_year_cycle_code_subject_code_semester', 'IX_grades_school_year_teacher_id', 'IX_grades_student_id_school_year', 'IX_grades_subject', 'IX_grades_subject_code', 'IX_grades_teacher_id_school_year'));

CREATE TEMP TABLE p3_grades AS
SELECT id, school_year, cycle_code, student_id, student_code, section, subject, grade, semester, subject_code, assessment, absence, massar_student_id, source_file_name, source_sha256, import_batch_id, teacher_id, teacher_name, created_at, updated_at, deleted_at, teacher_resolution
FROM grades;

INSERT INTO p3_guard SELECT count(*) = 22 AND count(CASE WHEN name IN ('id', 'student_code', 'family_name', 'given_name', 'direction', 'transfer_date', 'transfer_type', 'origin_school', 'receiving_school', 'other_directorate', 'other_academy', 'level', 'school_year', 'cycle_code', 'movement_id', 'certificate_number', 'certificate_date', 'request_number', 'request_date', 'created_at', 'updated_at', 'deleted_at') THEN 1 END) = 22 FROM pragma_table_xinfo('student_massar_transfers');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='student_massar_transfers' AND name NOT IN ('IX_student_massar_transfers_cycle_code', 'IX_student_massar_transfers_movement_id', 'IX_student_massar_transfers_movement_id_school_year_cycle_code', 'IX_student_massar_transfers_school_year_cycle_code_direction_student_code_transfer_date'));

CREATE TEMP TABLE p3_student_massar_transfers AS
SELECT id AS Id, student_code AS StudentCode, family_name AS FamilyName, given_name AS GivenName, direction AS Direction, transfer_date AS TransferDate, transfer_type AS TransferType, origin_school AS OriginSchool, receiving_school AS ReceivingSchool, other_directorate AS OtherDirectorate, other_academy AS OtherAcademy, level AS Level, school_year AS SchoolYear, cycle_code AS CycleCode, movement_id AS MovementId, certificate_number AS CertificateNumber, certificate_date AS CertificateDate, request_number AS RequestNumber, request_date AS RequestDate, created_at AS CreatedAt, updated_at AS UpdatedAt, deleted_at AS DeletedAt
FROM student_massar_transfers;

INSERT INTO p3_guard SELECT count(*) = 16 AND count(CASE WHEN name IN ('id', 'school_year', 'number', 'language', 'issue_date', 'teacher_id', 'employee_name', 'gender', 'ppr', 'cin', 'cadre', 'function', 'hire_date', 'created_at', 'updated_at', 'deleted_at') THEN 1 END) = 16 FROM pragma_table_xinfo('work_certificates');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='work_certificates' AND name NOT IN ('IX_work_certificates_school_year_number_language', 'IX_work_certificates_teacher_id_school_year'));

CREATE TEMP TABLE p3_work_certificates AS
SELECT id, school_year, number, language, issue_date, teacher_id, employee_name, gender, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at
FROM work_certificates;

INSERT INTO p3_guard SELECT count(*) = 8 AND count(CASE WHEN name IN ('id', 'batch_id', 'grade_id', 'action', 'old_grade', 'old_absence', 'new_grade', 'new_absence') THEN 1 END) = 8 FROM pragma_table_xinfo('grade_import_changes');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='grade_import_changes' AND name NOT IN ('IX_grade_import_changes_batch_id', 'IX_grade_import_changes_grade_id'));

CREATE TEMP TABLE p3_grade_import_changes AS
SELECT id, batch_id, grade_id, action, old_grade, old_absence, new_grade, new_absence
FROM grade_import_changes;

INSERT INTO p3_guard SELECT count(*) = 20 AND count(CASE WHEN name IN ('id', 'transfer_id', 'batch_id', 'reference', 'letter_date', 'recipient_school', 'recipient_directorate', 'recipient_academy', 'student_code', 'student_name', 'section', 'incoming_request_reference', 'incoming_request_date', 'dispatch_reference', 'dispatched_on', 'receipt_reference', 'received_on', 'created_at', 'updated_at', 'deleted_at') THEN 1 END) = 20 FROM pragma_table_xinfo('school_file_letters');

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE type='index' AND sql IS NOT NULL AND tbl_name='school_file_letters' AND name NOT IN ('IX_school_file_letters_batch_id_transfer_id', 'IX_school_file_letters_transfer_id'));

CREATE TEMP TABLE p3_school_file_letters AS
SELECT id AS Id, transfer_id AS TransferId, batch_id AS BatchId, reference AS Reference, letter_date AS LetterDate, recipient_school AS RecipientSchool, recipient_directorate AS RecipientDirectorate, recipient_academy AS RecipientAcademy, student_code AS StudentCode, student_name AS StudentName, section AS Section, incoming_request_reference AS IncomingRequestReference, incoming_request_date AS IncomingRequestDate, dispatch_reference AS DispatchReference, dispatched_on AS DispatchedOn, receipt_reference AS ReceiptReference, received_on AS ReceivedOn, created_at AS CreatedAt, updated_at AS UpdatedAt, deleted_at AS DeletedAt
FROM school_file_letters;

DROP TABLE school_file_letters;

DROP TABLE grade_import_changes;

DROP TABLE work_certificates;

DROP TABLE student_massar_transfers;

DROP TABLE grades;

DROP INDEX AK_student_movements_id_school_year_cycle_code;

CREATE TABLE "grades" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grades" PRIMARY KEY AUTOINCREMENT,
    "absence" TEXT NULL,
    "assessment" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "grade" REAL NULL,
    "import_batch_id" INTEGER NULL,
    "massar_student_id" INTEGER NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NULL,
    "semester" TEXT NULL,
    "source_file_name" TEXT NULL,
    "source_sha256" TEXT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    "subject" TEXT NOT NULL,
    "subject_code" TEXT NULL,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NULL,
    "teacher_resolution" TEXT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_grades_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject" FOREIGN KEY ("subject") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_grade_import_batches_import_batch_id" FOREIGN KEY ("import_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

INSERT INTO grades (id, absence, assessment, created_at, cycle_code, deleted_at, grade, import_batch_id, massar_student_id, school_year, section, semester, source_file_name, source_sha256, student_code, student_id, subject, subject_code, teacher_id, teacher_name, teacher_resolution, updated_at)
SELECT id, absence, assessment, created_at, cycle_code, deleted_at, grade, import_batch_id, massar_student_id, school_year, section, semester, source_file_name, source_sha256, student_code, student_id, subject, subject_code, teacher_id, teacher_name, teacher_resolution, updated_at FROM p3_grades;

CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code");

CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id");

CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code");

CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester");

CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id");

CREATE INDEX "IX_grades_student_id_school_year" ON "grades" ("student_id", "school_year");

CREATE INDEX "IX_grades_subject" ON "grades" ("subject");

CREATE INDEX "IX_grades_subject_code" ON "grades" ("subject_code");

CREATE INDEX "IX_grades_teacher_id_school_year" ON "grades" ("teacher_id", "school_year");

CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;

DROP TABLE p3_grades;

CREATE TABLE "student_massar_transfers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_student_massar_transfers" PRIMARY KEY AUTOINCREMENT,
    "StudentCode" TEXT NOT NULL,
    "FamilyName" TEXT NOT NULL,
    "GivenName" TEXT NOT NULL,
    "Direction" TEXT NOT NULL,
    "TransferDate" TEXT NOT NULL,
    "TransferType" TEXT NOT NULL,
    "OriginSchool" TEXT NOT NULL,
    "ReceivingSchool" TEXT NOT NULL,
    "OtherDirectorate" TEXT NOT NULL,
    "OtherAcademy" TEXT NOT NULL,
    "Level" TEXT NOT NULL,
    "SchoolYear" TEXT NOT NULL,
    "CycleCode" TEXT NOT NULL,
    "MovementId" INTEGER NULL,
    "CertificateNumber" TEXT NULL,
    "CertificateDate" TEXT NULL,
    "RequestNumber" TEXT NULL,
    "RequestDate" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL
);

INSERT INTO student_massar_transfers (Id, StudentCode, FamilyName, GivenName, Direction, TransferDate, TransferType, OriginSchool, ReceivingSchool, OtherDirectorate, OtherAcademy, Level, SchoolYear, CycleCode, MovementId, CertificateNumber, CertificateDate, RequestNumber, RequestDate, CreatedAt, UpdatedAt, DeletedAt)
SELECT Id, StudentCode, FamilyName, GivenName, Direction, TransferDate, TransferType, OriginSchool, ReceivingSchool, OtherDirectorate, OtherAcademy, Level, SchoolYear, CycleCode, MovementId, CertificateNumber, CertificateDate, RequestNumber, RequestDate, CreatedAt, UpdatedAt, DeletedAt FROM p3_student_massar_transfers;

CREATE UNIQUE INDEX "IX_student_massar_transfers_SchoolYear_CycleCode_Direction_StudentCode_TransferDate" ON "student_massar_transfers" ("SchoolYear", "CycleCode", "Direction", "StudentCode", "TransferDate") WHERE "DeletedAt" IS NULL;

DROP TABLE p3_student_massar_transfers;

CREATE TABLE "work_certificates" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_work_certificates" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "number" INTEGER NOT NULL,
    "language" TEXT NOT NULL,
    "issue_date" TEXT NOT NULL,
    "teacher_id" INTEGER NOT NULL,
    "employee_name" TEXT NOT NULL,
    "ppr" TEXT NULL,
    "cin" TEXT NULL,
    "cadre" TEXT NULL,
    "function" TEXT NULL,
    "hire_date" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
, "gender" TEXT NULL);

INSERT INTO work_certificates (id, school_year, number, language, issue_date, teacher_id, employee_name, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at, gender)
SELECT id, school_year, number, language, issue_date, teacher_id, employee_name, ppr, cin, cadre, function, hire_date, created_at, updated_at, deleted_at, gender FROM p3_work_certificates;

CREATE UNIQUE INDEX "IX_work_certificates_school_year_number_language" ON "work_certificates" ("school_year", "number", "language");

DROP TABLE p3_work_certificates;

CREATE TABLE "grade_import_changes" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_changes" PRIMARY KEY AUTOINCREMENT,
    "action" TEXT NOT NULL,
    "batch_id" INTEGER NOT NULL,
    "grade_id" INTEGER NOT NULL,
    "new_absence" TEXT NULL,
    "new_grade" REAL NULL,
    "old_absence" TEXT NULL,
    "old_grade" REAL NULL,
    CONSTRAINT "CK_grade_import_changes_action" CHECK (action IN ('insert','update')),
    CONSTRAINT "FK_grade_import_changes_grade_import_batches_batch_id" FOREIGN KEY ("batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grade_import_changes_grades_grade_id" FOREIGN KEY ("grade_id") REFERENCES "grades" ("id") ON DELETE RESTRICT
);

INSERT INTO grade_import_changes (id, action, batch_id, grade_id, new_absence, new_grade, old_absence, old_grade)
SELECT id, action, batch_id, grade_id, new_absence, new_grade, old_absence, old_grade FROM p3_grade_import_changes;

CREATE INDEX "IX_grade_import_changes_batch_id" ON "grade_import_changes" ("batch_id");

CREATE INDEX "IX_grade_import_changes_grade_id" ON "grade_import_changes" ("grade_id");

DROP TABLE p3_grade_import_changes;

CREATE TABLE "school_file_letters" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_school_file_letters" PRIMARY KEY AUTOINCREMENT,
    "TransferId" INTEGER NOT NULL,
    "BatchId" TEXT NOT NULL,
    "Reference" TEXT NOT NULL,
    "LetterDate" TEXT NOT NULL,
    "RecipientSchool" TEXT NOT NULL,
    "RecipientDirectorate" TEXT NOT NULL,
    "RecipientAcademy" TEXT NOT NULL,
    "StudentCode" TEXT NOT NULL,
    "StudentName" TEXT NOT NULL,
    "Section" TEXT NOT NULL,
    "IncomingRequestReference" TEXT NULL,
    "IncomingRequestDate" TEXT NULL,
    "DispatchReference" TEXT NULL,
    "DispatchedOn" TEXT NULL,
    "ReceiptReference" TEXT NULL,
    "ReceivedOn" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL,
    CONSTRAINT "FK_school_file_letters_student_massar_transfers_TransferId" FOREIGN KEY ("TransferId") REFERENCES "student_massar_transfers" ("Id") ON DELETE RESTRICT
);

INSERT INTO school_file_letters (Id, TransferId, BatchId, Reference, LetterDate, RecipientSchool, RecipientDirectorate, RecipientAcademy, StudentCode, StudentName, Section, IncomingRequestReference, IncomingRequestDate, DispatchReference, DispatchedOn, ReceiptReference, ReceivedOn, CreatedAt, UpdatedAt, DeletedAt)
SELECT Id, TransferId, BatchId, Reference, LetterDate, RecipientSchool, RecipientDirectorate, RecipientAcademy, StudentCode, StudentName, Section, IncomingRequestReference, IncomingRequestDate, DispatchReference, DispatchedOn, ReceiptReference, ReceivedOn, CreatedAt, UpdatedAt, DeletedAt FROM p3_school_file_letters;

CREATE UNIQUE INDEX "IX_school_file_letters_BatchId_TransferId" ON "school_file_letters" ("BatchId", "TransferId");

CREATE INDEX "IX_school_file_letters_TransferId" ON "school_file_letters" ("TransferId");

DROP TABLE p3_school_file_letters;

UPDATE sqlite_sequence SET seq=max(seq,(SELECT s.seq FROM p3_sequences s WHERE s.name=sqlite_sequence.name)) WHERE name IN (SELECT name FROM p3_sequences);
INSERT INTO sqlite_sequence(name,seq) SELECT name,seq FROM p3_sequences s WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name=s.name);
DROP TABLE p3_sequences;

INSERT INTO p3_guard SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);

DROP TABLE p3_guard;
