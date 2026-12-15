# جرد أدلة الفحص الساكن — وكيل Wave11-4 (PostgreSQL)

كل الأسطر من قراءة الشجرة الحالية (`feature/multi-school-wave-2`، أثناء عمل الموجة 10).
لم يُشغَّل أي اختبار ولم يُبنَ المشروع.

## السجل المركزي والمنح

- `dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs`
  - `:36-40` MigrateAsync في معاملة واحدة؛ `:164` advisory xact lock (134546,3001).
  - `:168-217` tenants: CHECKs + فهارس فريدة (login code، cluster+database، school code جزئي للإنتاج).
  - `:235-277` محفّز حماية تحديث tenants (ثبات، عدم تناقص، رفع جيل تلقائي، revision+1).
  - `:279-302` append-only على audit_events (update/delete/truncate).
  - `:304-320` view routing + REVOKE PUBLIC.
  - `:327-472` tenant_subscriptions + subscription_ledger (FK RESTRICT، قيود فترة، سلسلة بصمات، append-only).
  - `:69-140` GrantAsync؛ السحب `:102-104` ناقص الجداول الأحدث (P2-1)؛ منح الاشتراك `:130-132`؛
    دعم `:113-114` (SELECT أعمدة على routing + SELECT كامل على audit_events — موضوع S2).
- `dotnet/src/Pencil2.Migrator/Schools/Registry/SchoolRegistrySchema.cs`
  - `:53-54` قفل (20261214,3002)؛ `:58-70` fleet_progress بلا FK؛ `:72-109` provisioning_operations
    (+ `:105` ALTER ADD manifest_digest bytea — النمط الصحيح)؛ `:111-142` provisioning_steps
    (فهرس جزئي فريد Running).
- `dotnet/src/Pencil2.Migrator/Schools/Invitations/registry-invitations-migration.sql.txt:47,81-87`
  جدول `registry.invitations` — غائب عن قوائم سحب GrantAsync.

## تجهيز قاعدة مدرسة ومنحها

- `dotnet/src/Pencil2.Migrator/Schools/Database/SchoolDatabaseProvisioner.cs`
  - `:45-301` ProvisionAsync: فحص قرائي أولاً (O02)، ثم إنشاء/استئناف.
  - `:338-439` GrantRuntimeAccessAfterSchemaAsync (رأس اختياري `:383-396` — P2-3؛
    CONNECT بعد منح المخطط `:403-426`).
  - `:452-600` VerifyRuntimeAccessAsync (9 فحوص؛ الجدول الوحيد `'users'` `:570-597` — P1-1).
- `dotnet/src/Pencil2.Migrator/Schools/Database/SchoolDatabaseSql.cs`
  - `:36-52` SCRAM verifier يدوي 32768؛ `:144-148` قفل جلسة؛ `:195-198` CREATE DATABASE template0/C/C/ALLOW_CONNECTIONS false.
  - `:252-274` RuntimeSchemaGrants — **غياب استثناء audit_log** بعد `:260-264` (P1-1).
  - `:236-237` SelectFirstPublicTable = 'users'.
- `deploy/postgresql/initdb/01-create-app-role.sh:70-95` استثناءات audit_log/تاريخ/هوية؛ بلا DO تحقق ذاتي.
- `deploy/postgresql/scripts/harden-postgresql.sh:98-144` نفس الاستثناءات + DO يفشل عند بقاء أي منحة.
- `deploy/postgresql/initdb/02-create-server-operational-tables.sql:4-93` تعريفات server_* (مصدر 0006 المجمد).
- `deploy/postgresql/scripts/narrow-support-role-grants.sql:9-23,69-79` مقترح S2 (غير مطبق على الإنتاج).

## الترحيلات وبوابات المخطط

- `dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/`
  - `20261208200844_0001_PostgreSqlBaseline.cs` (61 جدولاً بحسب اللقطة).
  - `20261209214628_0002_GradeRecordConcurrencyToken.cs` (بلا DDL بحسب تعليق Migrator).
  - `20261212003323_0003_TeachingAssignmentUniqueness.cs:13-18` فريد NULLS NOT DISTINCT.
  - `20261212003411_0004_AcademicIntegrityChecks.cs:13-33` فهرس جزئي + 3 CHECKs (Infinity/NaN).
  - `20261212003545_0005_StudentRecordOwnership.cs:13-51` فهرس owner فريد + FK مركبة CASCADE/RESTRICT + محفّز revision.
  - `20261212003639_0006_ServerOperationalSchema.cs:13-148` تبني/تحقق جداول initdb؛ Down فارغ `:152-156`.
  - `20261212031322_0007_FourSchoolRoles.cs` (أدوار)؛ `20261214120000_0008_SchoolIdentity.cs:20-56`؛
    `20261214130000_0009_TenantAuthSessions.cs:19-32` (أعمدة nullable + جدول مراجع بلا فهرس فرعي)؛
    `20261214140000_0010_TemporaryPasswordExpiry.cs:18-21` عمود TEXT nullable.
- `dotnet/src/Pencil2.Migrator/SchemaHistoryGate.cs:44-71` بادئة صارمة + رفض مأهول بلا تاريخ.
- `dotnet/src/Pencil2.Migrator/PostgresSchemaApplicator.cs:77-241` بوابات قبل/بعد + preflight حسابات قبل 0007.
- `dotnet/src/Pencil2.Migrator/SchemaCatalog.cs:157-330` قارئ كتالوج + حالات خاصة (NULLS NOT DISTINCT
  `:212-213`، قيود owner `:231-232`، هوية 0008 `:166-177`).
- `dotnet/src/Pencil2.Migrator/SqlMigrationCatalog.cs:6-8,53-59` كتالوج SQL-only (0005/0006/0007/0009).

## التبني والأسطول

- `dotnet/src/Pencil2.Migrator/Schools/Adoption/SchoolAdoptionService.cs`
  - `:280-338` ClassifySchema؛ `:354-367` CountsPreserved؛ `:374-591` Plan/Adopt؛
  - `:908-912` ExpectedOwnerRole اختياري؛ `:1034-1085` ReadProbeAsync بلا مسبار منح (P2-2)؛
  - `:715-808` حجر Maintenance بقفل + FOR UPDATE + revision check.
- `dotnet/src/Pencil2.Migrator/Schools/Setup/SchoolSchemaStep.cs:42-146` بوابات هوية DB قبل التطبيق.
- `dotnet/src/Pencil2.Migrator/Schools/Fleet/PostgresSchoolFleetMigrator.cs:15-34` سياسة توافق (افتراضي = رأس)؛
  `:46-58` تحقق وجهة؛ `:184-262` probe قراءة/كتابة بتراجع.

## التزامن والمحفوظ

- `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs:77-110` SERIALIZABLE + إعادة ×3؛ `:123-130` RC افتراضي.
- `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs:263-276` حفظ متزامن بلا قفل (P2-5)؛
  `:281-303` حفظ غير متزامن بقفل على Npgsql.
- `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs:189-259` قفل مشترك + FOR SHARE + لقطة بعد القفل.
- `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs:105-162` ختم وجهة/عملية ورفض متقاطع.
- رموز تزامن: 16 `IsConcurrencyToken` في كلتا اللقطتين (عد آلي).

## مقارنات آلية منفذة (قراءة ملفات فقط)

- `scripts/compare-model-snapshots.py` (شُغّل بـ python على لقطتي النموذج):
  جداول 61=61؛ أسماء فهارس PG-only: `ix_teacher_teaching_assignments_unique_scope`،
  `ux_students_annual_owner`؛ قيود PG-only: `ck_absence_days_values`، `ck_absences_values`،
  `ck_grades_assessment_key`؛ قيود SQLite-only: 8 قيود `CK_*_is_active` البوليانية.
  مرجع التفسير: `dotnet/src/Pencil2.Infrastructure/Data/PostgreSqlIntegrityConfigurations.cs:11-58`.

## النسخ والنشر

- `deploy/postgresql/scripts/backup.sh:541-543` pg_dump --no-owner --no-privileges (مستخدم superuser داخل compose).
- `deploy/postgresql/scripts/verify-restore.sh:264` pg_restore --no-owner --no-privileges إلى TEMP_DB.
- `deploy/postgresql/docker-compose.yml:12` صورة postgres:19.0-alpine مثبتة؛ `:48-57` لا wal/archive؛
  `:51` max_connections افتراضي 100؛ `:29` ذاكرة 1g افتراضياً.
- بحث WAL في `deploy/postgresql`: لا ضبط في compose؛ الضبط موجود فقط في سكربتات مختبر
  (`pitr-restore.ps1:508-510`، سكربت تجربة الموجة 9 `:198-200`).
- بحث RLS شامل في `dotnet/src` و`deploy`: صفر سياسات RLS (P3-1).
