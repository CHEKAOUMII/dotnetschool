# School Management

Domain terms for the school's academic context, records, and documents.

## User accounts

**Directeur — مدير المؤسسة**:
The school director, who has access to every feature and is the only role that administers user accounts.

**Censeur — الناظر**:
The school officer who can approve class council decisions and orientation and manage timetable redistribution.

**Surveillant — الحارس العام**:
The school officer responsible for student and attendance operations who can review class council decisions without approving them.

**Spécialiste — المختص**:
The staff member working in student management and absence management, including absence letters to parents.

## Academic context

**Education cycle — السلك التعليمي**:
The broad education division that scopes students, staff access, assignments, rules, and records: primary, secondary collegial, or secondary qualifiant.
_Avoid_: Level, stream, school type.

**Education level — المستوى التعليمي**:
A named stage within an education cycle, independent of any particular teaching group.
_Avoid_: Cycle, section, class.

**Stream — المسلك**:
An optional specialization attached to an education level and section.
_Avoid_: Cycle, level, section.

**Section — القسم**:
A teaching group belonging to one education cycle, level, optional stream, and data school year. A section may be split into student groups for timetable activities.
_Avoid_: Class when canonical domain language is required.

**Session school year — سنة الجلسة**:
The school year selected for the current user's work and browsing, initially the current school year. The top-bar selector changes this session selection without changing the current school year or another session.
_Avoid_: Current year, active year without qualification.

**Current school year — السنة الدراسية الحالية**:
The school year determined automatically by the date, from 1 August of its first year through 31 July of its second year, inclusive. For example, 1 August 2026 through 31 July 2027 belongs to 2026/2027.
_Avoid_: Saved default year, manually configured current year, session school year.

**Data school year — سنة البيانات**:
The school year to which an academic record or a selected set of records belongs, including records from previous years.
_Avoid_: Current school year when describing historical records.

**Document school year — سنة الوثيقة**:
The school year of the data displayed, printed, or exported in a document.
_Avoid_: Using the current school year independently of the document's data.

**School-year state — حالة السنة الدراسية**:
The lifecycle state of a configured school year: preparing, active, closed, or temporarily reopened. A state's meaning is independent of which school year the current session selects.
_Avoid_: Current school year, active year without qualification.

**Historical school year — سنة دراسية سابقة**:
A school year earlier than the automatically determined current school year.
_Avoid_: Closed school year, because a historical year can be closed or reopened.

**Temporarily reopened school year — سنة دراسية أعيد فتحها مؤقتاً**:
A school year open for authorized roster and grade additions, edits, and imports until its reopening expires or it is closed again.
_Avoid_: Current school year, confirmed correction.

**Confirmed correction — تصحيح مؤكد**:
A single-use authorization, tied to one actor, cycle, historical school year, capability, target, and stated reason, for one exact change.
_Avoid_: Reopening a school year, which is a calendar-state operation rather than the correction itself.

## People and academic records

**Student record — سجل التلميذ**:
The year-scoped roster entry for one student in a data school year and education cycle, including enrollment status and section placement. The same student can have a separate student record in another data school year.
_Avoid_: Student profile, person profile, timeless master record.

**Student status — وضعية التلميذ**:
The current roster classification of a student record for its data school year, such as active, dropout, expelled, not enrolled, or transferred in.
_Avoid_: Student movement, which records an event rather than the resulting classification.

**Student movement — حركة التلميذ**:
A dated enrollment or placement event that records an arrival, departure, internal move, dropout, expulsion, or other status change for a student record.
_Avoid_: Student status, transfer used as a synonym for every movement type.

**Teaching assignment — إسناد التدريس**:
A teacher's responsibility for a subject in a section, education cycle, and data school year. An imported suggestion is distinct from an assignment that an authorized reviewer has confirmed.
_Avoid_: Timetable activity, which schedules one occurrence of teaching.

**Student group — مجموعة التلاميذ**:
A timetable resource consisting of either a whole section or one named subgroup of that section. Two different subgroups can be scheduled in parallel, while an activity for the whole section occupies all of them.
_Avoid_: Unqualified class, level, education cycle.

## Attendance and timetable

**Absence day — يوم غياب**:
A daily attendance record for one student on one date, with full-day or time-slot detail and a justified or unjustified classification.
_Avoid_: Absence total, unqualified absence when daily detail matters.

**Absence total — إجمالي الغياب**:
The aggregate hours or days absent for one student, month or annual period, justification type, and data school year.
_Avoid_: Absence day, attendance rate.

**Class session status — حالة الحصة**:
The section-level fact recorded for a date and timetable slot when no student absence is captured because the class was not held or because no absence occurred.
_Avoid_: Student absence, timetable activity.

**Timetable activity — حصة مجدولة**:
One scheduled occurrence connecting a teacher, subject, student group, optional room, and time span. A joint activity remains identifiable only when its source evidence links the participating rows.
_Avoid_: Lesson, class, section when referring to the scheduled occurrence.

## Assessment and official output

**Assessment — تقييم**:
A named evaluation component, such as an exam, oral assessment, or activity, under which a student's result is recorded.
_Avoid_: Subject, semester, grade.

**Grade record — سجل النقطة**:
One student's result for an assessment, subject, and semester on the zero-to-twenty scale, or the justified-absence marker that replaces a mark.
_Avoid_: Average, mention, assessment.

**Stage rule set — مجموعة قواعد المرحلة**:
A versioned, data-school-year policy that supplies the grading coefficients, exam counts, and subject weights used for academic calculations.
_Avoid_: Calculation result, subject catalog, cycle profile.

**Calculation issuance — إصدار النتيجة المحسوبة**:
The frozen academic calculation snapshot and provenance created when an official result is prepared and subsequently submitted, cancelled, or marked failed.
_Avoid_: Document preview, stage rule set.

## Data exchange

**Import source — مصدر الاستيراد**:
The business origin of imported records, such as Massar, PPR, or FET. It is distinct from the file format used to carry the data; an Excel workbook can be a Massar source.
_Avoid_: Excel or XML as mutually exclusive business sources.

**Import preview — معاينة الاستيراد**:
A temporary, reviewable interpretation of source data that exposes proposed canonical changes and validation diagnostics before commit.
_Avoid_: Import attempt, imported record.

**Import attempt — محاولة استيراد**:
One authenticated and authorized execution that applies an import preview to a selected destination context and ends in a terminal outcome.
_Avoid_: Import batch, source file, import source.
