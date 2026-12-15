# تقرير مراجعة المسار 4 — PostgreSQL والمخطط والترحيلات والمنح والتبني وسلامة البيانات والتزامن

**الموجة 11 (الأخيرة) · وكيل 4 · مراجعة ساكنة مستقلة فقط**
**14 ديسمبر 2026 · فرع `feature/multi-school-wave-2` · بيانات اصطناعية حصراً في أي تجهيز لاحق**

> **حالة التنفيذ الصادقة:** لم أبنِ المشروع، ولم أشغّل أي اختبار، ولم أفتح أي مختبر PostgreSQL، ولم أتصل بالإنتاج
> (`https://nibras.flashhub.net/`)، ولم أعدّل أي ملف مشترك/قائم. قرأتُ محادثة الموجة العاشرة عبر `t3_thread_read`
> ([الموجة العاشرة — استكمال الأمان والتشغيل وتجهيز النسخة المرشحة مع 8 وكلاء](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/mcp:launch:468ddad206bd64a0e5c3d8faa885ee9b0748564b59cae77e7fa55568365de85b))
> فتبيّن أنها ما تزال `running` في مرحلة التحقق النهائي للمنسّق؛ لذلك التزمت بقيد التزامن: كل مخرجاتي ملفات
> جديدة في `.scratch/multi-school/wave-11/agent-4/` فقط، والباتشات/الاختبارات **مسودات للدمج بعد تسليم العاشرة**،
> لا نتيجة اختبار مُدّعاة. لم أفتح الدفعة 13، ولم أمنح أي اعتماد D01–D08 أو توقيعاً رسمياً، وبقي وضع تشغيل المكتب
> (`ServerPilot.Enabled=true`) والميزتان 14/15 معطّلتين افتراضياً كما هما على الشجرة.
>
> **تنبيه خادم (حسب AGENTS.md):** هذه المراجعة لم تعدّل أي ملف خادم/مشترك، فلا يلزم إعادة بناء الآن. لكن أي
> باتش مقترح هنا يمسّ `Pencil2.Server`/`Pencil2.Infrastructure*.`/`Pencil2.Migrator` مستقبلاً **يستلزم إعادة بناء
> `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق مع صاحب المشروع**، وأي لمس لـ
> `Pencil2.App`/`Pencil2.UI` يستلزم إعادة بناء `Pencil2.App.csproj` لمخرجه القانوني. لم يحدث أي نشر.

## 1) ما فحصته (الأدلة)

قرأت إلزامياً: `AGENTS.md`، `docs/agents/domain.md`، `docs/agents/issue-tracker.md`، `docs/agents/triage-labels.md`،
`GLOSSARY.md`، وADR-0001..0004، و`.scratch/multi-school/spec.md` (الخطة 1.1 كاملة)،
`.scratch/multi-school/wave-1/decision.md`، و`wave-9/final-review-2026-12-14.ar.md`،
و`wave-10/readiness-checklist.ar.md` + `wave-10/readiness-checks.ps1` وتقارير وكلاء الموجة 10 المتاحة.
ثم فحصت ساكناً (قراءة + بحث، دون تنفيذ):

| المجال | الملفات الأساسية المفحوصة |
|---|---|
| سجل المنصة المركزي | `dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs`، `dotnet/src/Pencil2.Migrator/Schools/Registry/SchoolRegistrySchema.cs`، ترحيل الدعوات النصي `dotnet/src/Pencil2.Migrator/Schools/Invitations/registry-invitations-migration.sql.txt` |
| تجهيز قاعدة مدرسة والمنح | `dotnet/src/Pencil2.Migrator/Schools/Database/SchoolDatabaseProvisioner.cs`، `SchoolDatabaseSql.cs`، `deploy/postgresql/initdb/01-create-app-role.sh`، `02-create-server-operational-tables.sql`، `deploy/postgresql/scripts/harden-postgresql.sh`، `narrow-support-role-grants.sql` |
| الترحيلات | `dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261208200844_0001_PostgreSqlBaseline.cs` … `20261214140000_0010_TemporaryPasswordExpiry.cs` (0001–0010)، `dotnet/src/Pencil2.Migrator/PostgresSchemaApplicator.cs`، `SchemaHistoryGate.cs`، `SchemaCatalog.cs`، `SqlMigrationCatalog.cs` |
| التبني والأسطول | `dotnet/src/Pencil2.Migrator/Schools/Adoption/SchoolAdoptionService.cs`، `Schools/Setup/SchoolSchemaStep.cs`، `Schools/Fleet/PostgresSchoolFleetMigrator.cs` |
| سلامة أكاديمية وفهارس | `Pencil2DbContextModelSnapshot.cs` (PG وSQLite — مقارنة آلية بسلسلة `scripts/compare-model-snapshots.py`)، `dotnet/src/Pencil2.Infrastructure/Data/PostgreSqlIntegrityConfigurations.cs`، إعدادات كيانات (`HasIndex/HasCheckConstraint/OnDelete`) |
| التزامن والمعاملات | `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs`، `ClosedYearBackstop.cs`، `Pencil2DbContext.cs` (مسار الحفظ)، `AmbientDbScope.cs`، `PostgresAdvisoryLocks.cs` (بحثاً)، بحث `IsConcurrencyToken` في اللقطتين |
| النسخ والاسترجاع والنشر | `deploy/postgresql/scripts/backup.sh`، `verify-restore.sh`، `docker-compose.yml`، `recovery-runbook.ar.md` (عناوين/مراجع) |

جرد كامل بالمسارات وأرقام الأسطر في `evidence-inventory.md` بهذا المجلد.

## 2) نقاط القوة المؤكدة ساكناً (لا تحتاج إصلاحاً)

- **قيود السجل المركزي نموذجية:** `registry.tenants` بقيود CHECK كاملة (صيغة رمز الدخول المطبّع، أنواع/حالات
  مقيدة، رمز رسمي إلزامي متحقق منه للإنتاج)، وفهارس فريدة على `login_code_normalized` وعلى
  `(cluster_id, database_name)` وعلى `school_code_normalized` جزئياً للإنتاج فقط
  (`RegistrySchema.cs:187-217`). محفّزات BEFORE UPDATE تفرض ثبات `tenant_id/tenant_kind`، واشتراط إعادة
  التحقق عند تغيير الرمز الرسمي، وعدم تناقص `credential_version/access_generation`، ورفع
  `access_generation` تلقائياً عند التعليق أو تغيير الوجهة/الاعتماد، وزيادة `revision` و`updated_at_utc`
  في كل تحديث (`RegistrySchema.cs:235-277`). لا يستطيع كاتبٌ نسيانَ رفع الجيل يدوياً.
- **تدقيق append-only حقيقي على مستوى القاعدة:** محفّزات تمنع UPDATE/DELETE/TRUNCATE على
  `registry.audit_events` وعلى `registry.subscription_ledger` (مع سلسلة بصمات SHA-256 وفهارس وFK بـ RESTRICT)،
  وهوية المدرسة `school_identity.identity` أحاديّة الصف بفهرس فريد على تعبير ثابت `(1)` ومحفّزات منع
  التعديل/الحذف/البتر (`20261214120000_0008_SchoolIdentity.cs:20-56`).
- **بوابات تاريخ المخطط صارمة:** `SchemaHistoryGate.Evaluate` يقبل فقط بادئة دقيقة من التاريخ المعروف
  (بالموضع)، ويرفض التاريخ المجهول الأحدث والمتفرع والمخطط المأهول بلا تاريخ
  (`SchemaHistoryGate.cs:44-71`). `PostgresSchemaApplicator` يعيد فحص الانحراف (الكائنات المطلوبة
  الغائبة) ويقارن الكتالوج بعد التطبيق (`PostgresSchemaApplicator.cs:107-241`). التصنيف في التبني
  (`SchoolAdoptionService.ClassifySchema:280-338`) يكشف التكرار والفجوة والمجهول بنفس الصرامة.
- **ترحيل التبني التشغيلي 0006 ممتاز:** يتبنى جداول `server_*` المنشأة من initdb فقط بعد مقارنة عمودية
  كاملة (نوع، تعديل، nullability، collation، identity/generated، افتراضي) + تعريف المفتاح الأساسي +
  تعريف الفهارس، ويرفع استثناء عند أي عدم توافق دون لمس الصفوف (`20261212003639_0006_ServerOperationalSchema.cs:13-148`).
- **تجهيز القاعدة يبدأ بالرفض (O02):** مرحلة فحص قرائية فقط تثبت الملكية والمصدر قبل أي كتابة، وقفل
  جلسة सलाहي، وسحب PUBLIC (بما فيه CONNECT) قبل فتح القاعدة، ومنح CONNECT للدور التشغيلي فقط بعد
  إثبات رأس الترحيل (`SchoolDatabaseProvisioner.cs:81-301، 338-439`). سكربتا `initdb/01` و`harden-postgresql.sh`
  متقاربان ومتحققان ذاتياً ( DO block يفشل المعاملة إن بقيت أي منحة محمية).
- **التزامن مصمم بصرامة حيث يلزم:** `EfUnitOfWork.ExecuteImmediateAsync` يعمل بـ SERIALIZABLE مع إعادة
  محاولة ثلاثية عند `40001/40P01` بسياق جديد كل محاولة (`EfUnitOfWork.cs:77-110`)؛ ومسار الحفظ
  غير المتزامن على Npgsql يأخذ أقفالاً सलाहية مشتركة لكل سنة متأثرة مرتباً ثم يعيد قراءة `school_years`
  بـ `FOR SHARE` بعد القفل (`Pencil2DbContext.cs:283-298`، `ClosedYearBackstop.cs:189-259`) مطابقةً لـ ADR-0003.
  `AmbientDbScope` مختوم بالوجهة والجيل ويرفض الاستعارة المتقاطعة (`AmbientDbScope.cs:105-162`).
- **تكافؤ اللقطتين مفسَّر:** مقارنة آلية (انظر `scripts/compare-model-snapshots.py`): 61 جدولاً في اللقطتين؛
  الاختلافات PG-only (`ix_teacher_teaching_assignments_unique_scope` بـ NULLS NOT DISTINCT،
  `ux_students_annual_owner`، قيود `ck_*_values/ck_grades_assessment_key`) مصدرها
  `PostgreSqlIntegrityConfigurations.cs:11-58` والقيود SQLite-only الثمانية هي قيود بوليانية لتمثيل
  SQLite العددي — اختلاف مشروع موثّق، لا انحراف صامت. رموز التزامن `IsConcurrencyToken` عددها 16 في اللقطتين.

## 3) الفجوات والعيوب مرتبة

### P1-1 — دور تشغيل المدرسة الجديد يستطيع UPDATE/DELETE على `public.audit_log`

- **الدليل:** منح التجهيز متعدد المؤسسات تمنح `SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA
  public` ثم تستثني فقط `public."__EFMigrationsHistory"` (`SchoolDatabaseSql.cs:260-264`). لا استثناء
  لـ `audit_log` — بينما `harden-postgresql.sh:100-102` و`initdb/01-create-app-role.sh:72-74` يستثنيانها
  صراحة (`REVOKE UPDATE, DELETE`). النتيجة: في أي قاعدة تُجهَّز بمسار `SchoolDatabaseProvisioner` يملك
  دور التشغيل تعديل/حذف سجل التدقيق الأكاديمي، وهجوم SQLi أو اعتماد مخترق يستطيع محو مسار التدقيق.
- **ما يفاقمه:** `VerifyRuntimeAccessAsync` لا يفحص هذه النقطة أصلاً — فحصه الجدولي ينظر إلى جدول واحد
  مبرمج `'users'` (`SchoolDatabaseSql.cs:236-237`، `SchoolDatabaseProvisioner.cs:570-597`) ولا يتحقق من
  `audit_log` ولا من `__EFMigrationsHistory` ولا من `school_identity.identity`. فجوة المنح غير مرئية
  للمتحقق، ولا توجد تغطية اختبار لها (بحث `audit_log` في اختبارات Migrator أعاد موضعاً واحداً غير ذي صلة).
- **الإصلاح الجاهز:** `proposed-patches/01-school-runtime-grants-audit-log.patch.txt` (استثناء `audit_log`
  من المنحة الشاملة + فحصان جديدان في التحقق العملي: audit append-only و__EFMigrationsHistory للقراءة
  فقط) مع مسودة اختبار `proposed-tests/Wave11PostgresGrantMatrixTests.cs`.

### P1-2 — الاسترجاع التشغيلي لا يستعيد الملكيات والمنح، وWAL غير مُهيأ في نشر الإنتاج

- **الدليل:** النسخ اليومي `pg_dump -Fc --no-owner --no-privileges` (`backup.sh:541-543`) والتحقق
  `pg_restore --no-owner --no-privileges` (`verify-restore.sh:264`) — البيانات تعود، والملكية والمنح
  والأدوار لا تعود. إعادة بناء الأدوار موجودة كسكربت منفصل (`rebuild-empty-cluster.ps1`) لكن لا توجد
  خطوة بوابة واحدة تربط «نسخة ← إعادة أدوار/منح ← تحقق تشغيلي لكل مدرسة ← فتح توجيه» كما يشترط
  O08 في الخطة. وبالتوازي: `docker-compose.yml:48-57` لا يضبط `wal_level` ولا `archive_mode/command`
  إطلاقاً؛ إثبات PITR في الموجتين 9/10 تم بسلسلة مختبرات تضبطها بنفسها
  (`.scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1:198-200`)، أي إن
  بيئة الإنتاج الحالية لا تنتج الأرشيف الذي يفترضه الـ runbook.
- **الأثر:** لا يمكن الادعاء بهدف فقد 15 دقيقة (D03 المقترح) ولا باسترجاع مدرسة واحدة موثّق المنح
  حتى يُحسم D03 وتُهيأ الأرشفة في النشر. هذا قرار مالك (D03/D07/D08) لا إصلاح كود صغير؛ التفاصيل
  والسيناريوهات في `lab-scenarios-ar.md` (S7–S9).

### P2-1 — «تقارب» `RegistrySchema.GrantAsync` لا يشمل الجداول الأحدث

- **الدليل:** سحب الامتيازات في `GrantAsync` يقتصر على `registry.tenants/routing/audit_events`
  (`RegistrySchema.cs:102-104`)، وقائمة دور الاشتراكات تضيف الجدولين الجديدين فقط عند تمريره
  (`:123-136`). جداول `provisioning_operations` و`provisioning_steps` و`fleet_progress`
  (`SchoolRegistrySchema.cs:58-142`) و`registry.invitations` (ملف ترحيل الدعوات:47) غير مذكورة في أي
  سحب؛ فمن منحت له صلاحية قديمة عليها (تشغيل يدوي، جولة Grant أوسع) تبقى، خلافاً لوعد التعليق
  «تتقارب الأدوار إلى هذه الامتيازات بالضبط» (`RegistrySchema.cs:59-61`). كما إن استدعاء GrantAsync
  بلا وسيط `subscriptions` لا يسحب منح الاشتراكات القديمة إن وُجدت.
- **الإصلاح الجاهز:** `proposed-patches/02-registry-grant-revoke-completeness.patch.txt` — سحب محمي
  بوجود الجدول (`to_regclass`) عبر DO blocks بنمط `harden-postgresql.sh` كي لا ينكسر سجل أساسي بلا
  جداول التجهيز.

### P2-2 — التبني (`school adopt`) لا يتحقق من مصفوفة المنح إطلاقاً

- **الدليل:** مسبار التبني يقرأ اسم القاعدة والمستخدم الحالي والمالك والهوية وعدد المديرين الفعالين
  فقط (`SchoolAdoptionService.cs:1034-1085`). فحص `ExpectedOwnerRole` اختياري: إن لم يمرّره المشغّل
  لم يُرفض أي مالك (`:908-912`). لا فحص لـ PUBLIC CONNECT، ولا لوجود دور تشغيل مقيد، ولا لحماية
  `audit_log`/`__EFMigrationsHistory`/`school_identity.identity` — رغم إن الخطة (§4.2 خطوة 3) تشترط
  مطابقة الهوية والمالك على الوجهة الحالية، و§3.2 خطوة 7 تجعل التحقق من المنح بوابة قبل التفعيل.
  سكربت `harden-postgresql.sh` هو الأداة المفترضة لقاعدة قائمة، لكن خدمة التبني لا تستدعيه ولا تتحقق
  من أثره؛ قاعدة قائمة بمنح PUBLIC واسعة سُتتبنى بصمت ثم تُفعَّل.
- **الإصلاح:** سيناريو S5 في `lab-scenarios-ar.md` + مسودة اختبار في
  `proposed-tests/Wave11AdoptionGrantProbeTests.cs` (مسبار منح قرائي كخطوة خطة جديدة: PUBLIC CONNECT
  مرفوض، `has_table_privilege` على المحميات، دور التشغيل غير مميز). التنفيذ قرار مالك تبني
  (المنسّق/مشغّل) بعد الموجة 10 — لم أطبّقه.

### P2-3 — منح التشغيل تقبل أي تاريخ غير فارغ عند غياب `expectedHeadMigrationId`

- **الدليل:** `GrantRuntimeAccessAfterSchemaAsync` يرفض التاريخ الفارغ والرأس المختلف عن المتوقع،
  لكن عند `null` يقبل أي رأس حالي ثم يمنح CONNECT+DML (`SchoolDatabaseProvisioner.cs:383-426`). إن
  استدعى مشغّل مستقبلي المسار بلا رأس متوقع على قاعدة أقدم، حصل دور التشغيل على اتصال كامل قبل
  بلوغ المخطط الرأس — عكس سياسة الأسطول «الخادم يشترط الرأس المجمّع»
  (`PostgresSchoolFleetMigrator.cs:11-14، :32`). الانضباط الحالي يعتمد على المتصل.
- **الإصلاح المقترح** (داخل باتش 01 كتعليق تنفيذي، أو تعديل مستقل): اشتراط رأس مطابق دائماً في
  مسارات التجهيز/التبني، أو توثيق صريح بأن `null` مخصص للمختبرات فقط مع اسم وسيط واضح.

### P2-4 — ترقية السجل المركزي هشّة على قواعد أقدم («CREATE TABLE IF NOT EXISTS» وحدها)

- **الدليل:** `RegistrySchema.MigrationSql` يبني الجداول بـ `CREATE TABLE IF NOT EXISTS` مع قيودها
  مضمّنة (`RegistrySchema.cs:168-472`)؛ على سجل أقدم الشكل لن تُضاف الأعمدة/القيود الناقصة عند إعادة
  التشغيل (عكس فهارس `IF NOT EXISTS` والمحفّزات `CREATE OR REPLACE` التي تتقارب فعلاً)، وستفشل
  إدخالات لاحقة بأعمدة مفقودة رغم نجاح «الهجرة» ظاهرياً. النمط الصحيح موجود في الشجرة نفسها:
  `ALTER TABLE … ADD COLUMN IF NOT EXISTS manifest_digest` (`SchoolRegistrySchema.cs:105`) وترحيلا
  0009/0010 للأعمدة الاختيارية. الخطر كامن اليوم لأن سجل الإنتاج متعدد المؤسسات لم يُنشأ بعد —
  بالضبط لذلك يجب إصلاح النمط قبل أي إنشاء حقيقي.
- **ملاحظة مرتبطة:** `SchoolRegistrySchema` جداولها بلا FK من `tenant_id` إلى `registry.tenants`
  (`:58-136`)؛ صفوف عمليات/خطوات يتيمة ممكنة نظرياً. التخفيف الحالي (الخدمة تكتب في معاملة واحدة)
  غير مثبت في هذا المسار. درجة P3 منفردة، لكنها نفس فئة «التقارب الصامت».

### P2-5 — `SaveChanges` المتزامن على Npgsql يتخطى قفل السنة सलाहياً

- **الدليل:** المسار غير المتزامن على Npgsql يأخذ الأقفال الصلاحية ويعيد القراءة بعد القفل
  (`Pencil2DbContext.cs:283-298`)، بينما `SaveChanges()` المتزامن (`:263-276`) يستدعي
  `ClosedYearBackstop.ThrowIfBlocked` بلقطة مخبأة دون قفل أو إعادة قراءة — أي تجاوز صامت لبروتوكول
  ADR-0003 إن استدعاه أي كود خادم مستقبلاً على PG. بحثت عن مستدعين متزامنين في `Pencil2.Server` و
  `Pencil2.Migrator`: لا أحد (كل الخادم غير متزامن، والمكتب لا يلمس DbContext في وضع الخادم)، لذلك
  هذا كامن لا نشط.
- **الإصلاح الجاهز:** `proposed-patches/03-sync-savechanges-npgsql-guard.patch.txt` (رفض صريح عند
  Npgsql مع توجيه للمسار غير المتزامن).

### P3 — ملاحظات مرتبة أدنى (موثقة، لا تمنع الدمج)

1. **لا RLS في أي موضع** (بحث شامل: لا `CREATE POLICY` ولا `ENABLE ROW LEVEL SECURITY`؛ أعلام
   NOBYPASSRLS موجودة في تعريفات الأدوار وهي خاملة بلا سياسات). هذا مطابق لتصميم الموجة الأولى
   (قاعدة مستقلة لكل مؤسسة لا صفوف مشتركة) — أسجلها صراحة كقرار معماري قائم لا كعيب: أي توحيد
   مستقبلي لجداول المؤسسات في قاعدة واحدة يُبطل هذا الضمان ويستلزم إعادة إثبات كاملة.
2. **مُحقِّق SCRAM يدوي** (`SchoolDatabaseSql.cs:36-52`، 32768 تكراراً): يعمل لأن PG19 يقبل
   `PASSWORD '<verifier>'`، لكنه سطح صيانة (صيغة verifier قد تتغير مع ترقية بسيطة). يبقى اختبار
   تكامل حقيقي بالدور التشغيلي هو الحارس؛ موجود نمطياً في اختبارات الأسطول/المنح.
3. **قفل सलाहي على مستوى الجلسة** في المجهّز (`SchoolDatabaseSql.cs:144-148`): آمن فقط لأن سياقات
   Migrator بلا تجميع (`SchoolConnections.cs:9` يفرض Pooling=false). إن مرّر متصل مستقبلي منفّذاً
   مجمّعاً تسرب القفل عبر إعادة الاستخدام. يستحق تأكيداً عند حدود المنفّذ.
4. **أحادية اتجاه الترحيلات:** Down في 0006 معطّل قصداً (يحفظ البيانات)، و0009 جزئي، و0008 يحذف
   الهوية. لا مسار Downgrade في الأسطول (تطبيق أمامي فقط — سليم)، لكن أي runbook يجب أن يمنع
   `MigrateAsync` للرجوع صراحة ويعتمد الاستعادة بدلاً منه.
5. **فهارس الترحيل غير متزامنة البناء** (0003/0004/0005 بلا CONCURRENTLY): أقفال جدول كتابة عند
   التطبيق؛ مقبولة بحجوم المدارس الحالية لكنها جزء من نافذة الصيانة في §3.3 — يجب أن تظهر في
   ميزانية الرجوع D03. جدول `server_password_change_references` (0009) بلا فهرس إلا PK؛ كافٍ لبحثه
   بالبصمة.
6. **رموز تزامن نصية بدقة ملي ثانية** (16 موضعاً، أُجّلت `timestamptz/xmin` بقرار ADR-0003): تحديثان
   بنفس الملي ثانية يعتمدان على انضباط ختم تصاعدي صارم في المخاطِب + محفّز 0005 للحالة
   المتسلسلة. أضفت سيناريو اختبار تحديثين سريعين متتاليين (S10) لإثبات التعارض المتوقع لا الابتلاع الصامت.
7. **رأس الترحيل بالترتيب المعجمي** في مواضع عدة (`ORDER BY MigrationId DESC`،
   `operations.MigrationIds[^1]`): سليم ما دامت المعرفات مختومة زمنياً، لكنه افتراض يجب أن يبقى
   ظاهراً عند أي تسمية يدوية مستقبلية.

## 4) الاختبارات والتصحيحات الجاهزة للدمج (مسودات في مجلدي، لم تُطبق)

| الملف | النوع | ماذا يثبت عند تشغيله لاحقاً على مختبر المنسّق |
|---|---|---|
| `proposed-patches/01-school-runtime-grants-audit-log.patch.txt` | باتش مقترح لـ `SchoolDatabaseSql.cs` + فحوص تحقق | دور التشغيل: INSERT/SELECT على `audit_log` فقط، UPDATE/DELETE مرفوضان؛ `__EFMigrationsHistory` SELECT فقط؛ `school_identity.identity` SELECT فقط |
| `proposed-patches/02-registry-grant-revoke-completeness.patch.txt` | باتش مقترح لـ `RegistrySchema.cs` | إعادة `GrantAsync` تسحب أي منحة زائدة على جداول الاشتراك/التجهيز/الدعوات عن الأدوار الثلاثة دون كسر سجل أساسي |
| `proposed-patches/03-sync-savechanges-npgsql-guard.patch.txt` | باتش مقترح لـ `Pencil2DbContext.cs` | `SaveChanges()` المتزامن على Npgsql يُرفض صريحاً بدل تجاوز قفل السنة |
| `proposed-tests/Wave11PostgresGrantMatrixTests.cs` | مسودة اختبار بنمط `SchoolDatabaseFakeCluster` القائم + تعليق ربط PG حقيقي | عبارات المنح الصادرة تتضمن استثناء `audit_log`؛ وفشل التحقق عند غيابه |
| `proposed-tests/Wave11AdoptionGrantProbeTests.cs` | مسودة اختبار/سيناريوهات بواجهات عامة مثبتة (`ClassifySchema`، `CountsPreserved`، `PlanAsync`) | تصنيف التاريخ (prefix/empty/unknown/diverged)، حفظ الأعداد عند الترقية، ورفض خطة تبني على قاعدة بـ PUBLIC CONNECT (عند إضافة مسبار المنح) |
| `lab-scenarios-ar.md` | سيناريوهات S1–S10 للمختبر بعد إذن المنسّق | منح/تبني/أسطول/WAL/تزامن بأهداف قبول صريحة ونتائج متوقعة لكل خطوة |
| `scripts/grant-audit-queries.sql` | استعلامات قرائية فقط | مصفوفة منح فعلية (`has_*_privilege`، PUBLIC، مالكو الكائنات) لأي قاعدة مختبر |
| `scripts/compare-model-snapshots.py` | أداة مقارنة شغّالة (شُغّلت: خرجها في §2 أعلاه) | كشف انحراف لقطتي PG/SQLite مستقبلاً |

كل المسودات موسومة في ترويساتها: «DRAFT — لا تطبق قبل دمج الموجة 10 ومراجعة المنسّق».

## 5) ما يتطلب قراراً بشرياً

- **D03 (التشغيل):** اعتماد أهداف الفقد/الاسترجاع وأثرها: تهيئة WAL مستمر في `docker-compose.yml`
  الإنتاجي، وربط النسخ المنطقي بإعادة بناء الأدوار/المنح كخطوة بوابة واحدة (P1-2). بدون قرار لا
  يُدَّعى أي RPO/RTO.
- **D08 (الأمن):** من يقرأ `registry.audit_events` (سكربت التضييق S2 في الموجة 10 جاهز لكن
  `GrantAsync:114` يعيد توسيعه — يجب حذف السطر معاً، باتش 02 يبني على ذلك)، واعتماد مسبار منح
  التبني كشرط خطة (P2-2)، واشتراط الرأس الدقيق في منح التشغيل (P2-3).
- **مالك الترحيلات:** اعتماد نمط `ADD COLUMN IF NOT EXISTS` لتقارب السجل على نسخ أقدم قبل أي
  إنشاء إنتاجي (P2-4)، وتوثيق منع Downgrade في الـ runbooks.
- **مالك الخادم:** قبول حارس `SaveChanges` المتزامن على Npgsql (P2-5) — تغيير سلوكي صغير يحتاج
  تأكيد غياب أي مستدعٍ متزامن خفي (حالياً: لا أحد ساكناً).

لا اعتماد D01–D08 هنا، ولا حكم على أهداف D03، ولا فتح للدفعة 13. أرقام موجات 9/10 الواردة أعلاه
منقولة من تقاريرها الموثقة ولم أعد قياسها.
