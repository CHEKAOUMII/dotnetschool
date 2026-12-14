# الموجة 10 — المسار 3: تطبيق ترحيل سجل الاشتراكات وبذر العقود الاصطناعية وجدولة الحالات مع التكرار الآمن والاستعادة

**14 ديسمبر 2026 · وكيل تنفيذ (المسار 3 من الموجة 10 — لا تُخلط بأرقام الدفعات) · شجرة عمل مشتركة `feature/multi-school-wave-2` محفوظة كاملة (لا commit/push/stash/restore/checkout/تبديل فرع) · بيانات اصطناعية فقط على PostgreSQL 19.0 في مختبر loopback خاص بهذا المسار بمصادقة SCRAM-SHA-256 · الميزة 15 والسجل والجدولة معطّلة افتراضياً ولا يتغير أي سلوك عند غياب المفاتيح · لم يُفعَّل `ledgerEnabled` إنتاجياً ولا في أي تركيبة مشتركة · الدفعة 13 لم تُفتح ولم يُعتمد أو يُحسم أي قرار من D01–D08 ولم تُفترض أي توقيعات بشرية**

## النطاق المنفذ فعلاً

استكملتُ ما بقي معلّقاً من الموجة 9 في مسار الاشتراكات: (أ) مكوّن بذر عقود اصطناعية صريح الوسم للاختبارات/المختبر فقط بقيم يمررها المتصل، (ب) إثبات حي لتطبيق الترحيل مرتين متتاليتين عبر المسار الحالي (`RegistrySchema.MigrateAsync` الذي دُمج فيه DDL الجدولين في الموجة 9) مع إثبات الدور الاختياري الرابع للاشتراكات حياً دون لمس `RegistrySchema.cs` (ملف المنسّق)، (ج) مساعد جدولة/تسجيل خلف مفاتيح معطّلة افتراضياً بجولة مستقلة لكل مستأجر وعزل فشل ورفض عند تعطيل السجل واستئناف بعد إعادة تشغيل بلا إدخالات مكررة، (د) اختبارات حية على SCRAM: بذر ← تقدم مستحقة فقط ← تكرار آمن ← استعادة بإعادة تشغيل الجدولة، مع ثبات مدرسة غير مستحقة. **لم ألمس أي ملف مشترك للمنسّق** (`Program.cs` بأنواعه، `TenantHosting.cs`، `SyntheticSchoolHost.cs`، `TenantAuthentication.cs`، `RegistrySchema.cs`، أي `appsettings.json` — وبقي `ServerPilot.Enabled=true` كما هو — ولا `.github/workflows/dotnet.yml`).

## الملفات المعدّلة/الجديدة (ملكيتي حصراً)

| الملف | الحالة والتغيير |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionContractSeeder.cs` | **جديد**: `SyntheticSubscriptionContractSpec` (مع مصنع `Relative(anchor, offsets)` يحوّل إزاحات صريحة من المتصل إلى تواريخ مطلقة عبر ساعة/مرساة محقونة؛ `IsSynthetic` إجباري)، `SubscriptionContractSeeder` (تحقق مسبق قبل أي وصول للمخزن: وسم synthetic والسلسلتان actor/reason تحملان العلامة صراحة ورفض النص الحساس، ترتيب التواريخ بلا افتراض أي مدة/سعر/قيمة تجارية)، معرّف عملية حتمي SHA-256 من (المستأجر+التواريخ)، `SeedAsync` (إدخال واحد بمعاملة واحدة عقد+تدقيق+قيد `ContractEstablished`؛ إعادة مطابقة تامة ← `AlreadySeeded` بلا كتابة؛ عقد مختلف قائم ← `Conflict` بلا أي استبدال)، `SeedManyAsync` بعزل فشل لكل مواصفة. |
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionSchedulingExtensions.cs` | **جديد**: `SubscriptionSchedulingOptions` (المفتاحان المقترحان `Tenancy:SubscriptionSchedulingEnabled` و`Tenancy:SubscriptionLedgerEnabled` غائبان افتراضياً = معطّلان؛ `Interval` بلا قيمة افتراضية — التمكين الفعلي يتطلب فترة صريحة موجبة من المنسّق ولا تُفترض أي وتيرة)، `SubscriptionStateAdvanceScheduler.RunOnceAsync` (رفض صفري الاستعلامات عند غياب أي شرط؛ جولة لكل مستأجر: محلّل تشغيلي حيّ طازج لكل مستأجر ثم `AdvanceTenantAsync` يعيد قراءة العقد حياً؛ فشل مستأجر — بما فيه رمي المحلّل — يُسجَّل لنتيجة ذلك المستأجر فقط `SubscriptionAdvanceFailed` وتكمل البقية؛ بلا افتراض أول/آخر مستأجر)، `SubscriptionStateAdvanceHostedService : BackgroundService` (خامل فوراً عند التعطيل؛ عند التمكين يكرر الجولة بالفترة الصريحة ويبلّغ عن فشل الجولة بنوع الاستثناء فقط)، وامتداد `AddSubscriptionStateAdvanceScheduling` (يسجل الخيارات وخدمة التقدم بوابةً مطابقةً للخيارات والجدوِّل؛ ولا يضيف أي `IHostedService` إلا عند التمكين الفعلي مع فترة ومحلّل حيّين — أي تركيبة افتراضية لا تتغير إطلاقاً). |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10SubscriptionSeedingSchedulingTests.cs` | **جديد — 11 اختباراً**: 8 نقية (اشتقاق الإزاحات من المرساة، ثبات/حساسية المعرّف الحتمي، رفض غير الموسوم/غير المُعلَّم/الحساس وترتيب التواريخ الخاطئ قبل أي وصول للمخزن — بمصدر بيانات مُصرَّف يثبت صفر الاستعلامات، افتراضيات الخيارات المعطلة، رفض الجدولة بمتغيراتها الثلاث دون مخزن أو محلّل، خمول التسجيل عند التعطيل وإضافة المشغّل الخلفي فقط عند التمكين الكامل، خروج المشغّل المعطّل الفوري) + 3 حية على SCRAM (انظر الاختبارات أدناه). |
| `RegistrySubscriptionStore.cs` / `SubscriptionStateAdvanceService.cs` / `SubscriptionLedger.cs` (ملكيتي القائمة) و`Wave9SubscriptionLedgerTests.cs` | **لم تُعدَّل**: الباذر والجدولة يُركَّبان فوق واجهاتهما القائمة (`InsertAsync` مع القيد، `AdvanceTenantAsync` بالقراءة الحية، `DeterministicOperationId`، `SubscriptionLedgerChain`) فلم تلزم أي تعديلات عليها؛ سلوكها عند غياب المفاتيح حرفياً كما في الموجة 9. |

## ما نُفذ برمجياً فعلاً (مقابل ما يبقى قراراً بشرياً)

- **التكرار الآمن للبذر**: تشغيل ثانٍ بنفس المواصفة يعيد `AlreadySeeded` بنفس المعرّف الحتمي، عدد صفوف السجل يبقى 1، بصمة رأس السلسلة لا تتغير، صف التدقيق يبقى 1، والمراجعة تبقى 1 — مثبت حياً بالمقارنة قبل/بعد.
- **تطبيق الترحيل مرتين**: `RegistrySchema.MigrateAsync` طُبّق مرتين متتاليتين على سجل حي (قبل البذر) وأثبت الاختبار الثالث أنه يحفظ عدد العقود القائمة (لا حذف ولا إعادة إنشاء). **لا تغيير DDL مطلوب من المنسّق** — DDL الموجة 9 مدمج أصلاً في `RegistrySchema.cs` القابل للتكرار.
- **الدور الرابع حياً**: أُنشئ دور اشتراكات اصطناعي في المختبر ومُرّر لـ`RegistrySchema.GrantAsync(..., subscriptions: <role>)` الحالية، وثُبت بـ`has_table_privilege` وباتصال حي: `SELECT/INSERT/UPDATE` على `tenant_subscriptions`، `SELECT/INSERT` فقط على `subscription_ledger` (لا UPDATE/DELETE)، ولا `SELECT` على `registry.tenants` (يرفض PostgreSQL نفسه بـ`42501`). الأدوار الاصطناعية حُذفت في `finally` (والمختبر كله حُذف لاحقاً).
- **الجدولة والاستعادة**: جولة مُفعَّلة صراحة في المختبر فقط نقلت المستأجر المستحق Active→Grace عند نافذة السماح ثم Grace→ReadOnly بعدها (قيد `StateAdvanced` واحد لكل انتقال)، والمدرسة غير المستحقة ثبتت Active بقيد بذرها الوحيد طوال الجولات؛ إعادة تشغيل الجدولة بتنفيذات جديدة كلياً (مصدر بيانات ومخزن ومجدوِل جديدون) على السجل نفسه لم تضف أي قيد (العدد وبصمة الرأس ثابتان والسلسلة سليمة بـ`SubscriptionLedgerChain.Verify`). فشل محلّل مستأجر واحد لم يوقف غيره، وبعد «إعادة التشغيل» بمحلّل سليم استُؤنف المستأجر الفاشل مرة واحدة دون تكرار سواه. الجدولة المرفوضة (فترة معطلة أو سجل معطّل أو بوابة تقدم مغلقة) صفر الاستعلامات — مثبتة بمصدر مُصرَّف لا يسمح بأي استعلام.
- **ما لم يُنفذ وما يبقى بشرياً/تشغيلياً**: أي قيم تجارية حقيقية (سعر/مدة/سماح/احتفاظ) — الباذر اصطناعي حصراً ولا يجوز استعماله إنتاجياً؛ قرار وتعيين الدور الرابع واعتماده وسرّه في أي بيئة حقيقية؛ تطبيق الترحيل على سجل حقيقي وبذر عقود حقيقية عبر مسارات المشغّل (`PlatformAdminService`)؛ تمرير `ledgerEnabled=true` في أي تركيبة؛ اختيار فترة الجدولة ومحلّل الحالة التشغيلية الحي الإنتاجي وربطه؛ إشعارات التجديد؛ وجهة تسليم التصدير؛ تأكيد مالك العقد لدلالة `Expired` القرائية؛ وكل قرارات D01–D08 وفتح الدفعة 13 — كلها مفتوحة كما هي، ولا اعتماد مستنتج من نجاح مختبر.

## الاختبارات المنفذة ونتائجها الصادقة

البيئة: مختبر خاص بالمسار 3 `%TEMP%\pencil2-wave10-t3-lab-e0efa976` (PostgreSQL **19.0** من الثنائيات الموصوفة بعد التحقق من النسخة، `127.0.0.1:53398`، `password_encryption=scram-sha-256` مثبت حياً `190000/scram-sha-256`، بيانات اصطناعية فقط). كل التشغيلات الحية بـ`PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`-p:XunitMaxParallelThreads=1`.

| # | الأمر | النتيجة الحقيقية |
|---|---|---|
| 1 | `dotnet build dotnet/src/Pencil2.Server/Pencil2.Server.csproj` (artifacts معزولة) | المحاولات الأولى **فشلت بأخطاء في ملفات وكلاء آخرين قيد تحريرهم المتوازي** (تكرار تعريف `SupportAccessServiceCollectionExtensions`، ثم `DurableSupportAccessAuditSink.cs:161` CS0165، ثم `ExportPackageManifestIsolated.cs` CS0019) — لم ألمسها؛ بعد إصلاح أصحابها: **Succeeded 0/0**. |
| 2 | `dotnet build dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj` | الأولى فشلت بـ3 أخطاء في `Wave10CandidateCompositionTests.cs` (ملف وكيل آخر)؛ إعادة بعد إصلاحه (انتظار 45 ثانية): **Succeeded 0/0** — يشمل اختباراتي الجديدة بلا أي تحذير (`TreatWarningsAsErrors`). |
| 3 | `dotnet test …Server.Tests… --filter FullyQualifiedName~Wave10SubscriptionSeedingSchedulingTests` ‏(`--no-build`، SCRAM، required) | **Passed 11/11، Failed 0، Skipped 0** (مدة الاختبارات 24 ثانية، الانقضاء الكلي 36 ثانية). لا فشل في كودي من أول تشغيل. TRX: `%TEMP%\opencode\wave10-t3-results\wave10-t3-first.trx` ‏SHA-256‏ `AC3224E875A520B670A88B33FF0944E90032A90206292BC7A384D0B4D9FDBB0C`. |
| 4 | انحدار: `Wave9SubscriptionLedgerTests|Batch15WiredSubscriptionTests|Batch15SubscriptionIsolatedTests` (SCRAM، required) | **Passed 132/132، Failed 0، Skipped 0** (43 ثانية اختبارات، 56 ثانية كلياً) — التوافقية مع سلوك الموجة 9 عند التعطيل الافتراضي كاملة. TRX: `%TEMP%\opencode\wave10-t3-results\wave10-t3-regression.trx` ‏SHA-256‏ `31E87C7AF04FCEBC935250198E186537ABC5B5915828E9D9127E75DAF9A424CF`. |

**ملاحظة مختبر صادقة (لا علاقة لها بمنتجي)**: محاولة إعداد المختبر الأولى علّقت لأن `pg_ctl` يورث أنابيب وحدة التحكم (نفس ما يوثّقه سكربت `pitr-restore.ps1` في المشروع)؛ تحققت من هوية العملية المعلّقة (سكربت إعدادي نفسه) فقتلتها **وحدها**، ثم أوقفت خادم ذلك المختبر اليتيم (pid 49300، تحقق من `postmaster.pid` ومسار البيانات داخل مختبري قبل الإيقاف السريع) وحذفت مجلده. المختبر الثاني بُني بنمط `Start-Process` المنفصل المثبت في سكربتات المشروع ونجح فوراً. لم تُطبع أي كلمة مرور ولا سلسلة اتصال في أي مخرج.

**تنبيه خادم (AGENTS.md)**: أُضيفت ملفات داخل `Pencil2.Server` (غير مسجّلة في أي تركيبة اليوم فلا أثر إنتاجي). عند ربط المنسّق يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق. **لم يحدث أي نشر أو اتصال إنتاج.**

## وصلات الربط المطلوبة من المنسّق (ملفات مشتركة لم ألمسها — بالدقة)

1. **لا تغيير DDL ولا لمس لـ`RegistrySchema.cs`**: الترحيل الحالي كافٍ وقابل للتكرار (مثبت حياً مرتين). عند التفعيل التشغيلي يطبّقه مالك السجل بدور المشغّل ثم ينشئ دور الاشتراكات الرابع عبر `RegistrySchema.GrantAsync(connection, router, appender, support, subscriptions: "<subscriptions-role>", ct)` القائمة أصلاً.
2. **الجدولة في `dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs`** (داخل `AddTenantHosting`، بعد تسجيل `RegistrySubscriptionStore` في الأسطر 27–28، وقبل/حول تسجيل `PlatformAdminService` في 32–33): مرّر القيم المقروءة من إعدادات الخادم (لا من `Pencil2.App/appsettings.json`):
   ```csharp
   services.AddSubscriptionStateAdvanceScheduling(
       new SubscriptionSchedulingOptions
       {
           Enabled = configuration.GetValue<bool>(SubscriptionSchedulingOptions.ConfigurationKey),
           LedgerEnabled = ledgerEnabled, // نفس القيمة الممررة لـPlatformAdminService أدناه — مصدر حقيقة واحد
           Interval = configuration.GetValue<TimeSpan?>("Tenancy:SubscriptionSchedulingInterval"),
       },
       operationalResolver: tenantId => /* محلّل تشغيلي حيّ لكل مستأجر من TenantRouter — يملكه المنسّق */);
   ```
   الامتداد يرفض التمكين الفعلي بلا فترة صريحة أو بلا محلّل، ولا يضيف المشغّل الخلفي إلا عند التمكين الفعلي؛ وقيّم `AddTenantHosting(..., subscriptionGateEnabled:)` الحالية تبقى كما هي — البوابة الإنتاجية قرار منسّق منفصل.
3. **`ledgerEnabled` في `TenantHosting.cs:32-33`** (بناء `PlatformAdminService` بلا معامل): يبقى `false` افتراضياً كما هو اليوم؛ قلبه إلى `true` قرار منسّق/مشغّل فقط بعد (1) وبذر العقود الحقيقية عبر مسارات المشغّل. **الباذر الاصطناعي لا يُسجَّل في أي تركيبة** — استعماله اختبارات/مختبر فقط، ولا وصلة ربط له في أي ملف مشترك.
4. **CI** (ملف المنسّق `.github/workflows/dotnet.yml`): إضافة مرشح `Wave10SubscriptionSeedingSchedulingTests` لقوائم الاستضافة عند اعتمادها — لم ألمسه.

## تأكيد تنظيف المختبر

أُوقف مختبر المسار 3 (`…\pencil2-wave10-t3-lab-e0efa976`) بعد مطابقة pid من `postmaster.pid` (47108) ومسار البيانات داخل المختبر نفسه، بإيقاف سريع (`pg_ctl stop -m fast`، خروج المشغّل 0، العملية لم تعد حية)، ثم حُذف مجلد المختبر وحده. مختبر المحاولة الأولى اليتيم (pid 49300) أُوقف بالتحقق نفسه وحُذف. ثنائيات `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin` سليمة بعدها (`postgres 19.0`؛ `initdb/pg_ctl/psql` حاضرة) ولم تُحذف أبداً. لا اتصال بالإنتاج، لا أسرار مطبوعة، لا كتابة git، `appsettings.json` لم يُمسّ.
