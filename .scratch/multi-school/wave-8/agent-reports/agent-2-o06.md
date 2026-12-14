# الموجة 8 — المسار 2/6: تشخيص وإصلاح إخفاقي O06 على SCRAM

**14 ديسمبر 2026 · بيانات اصطناعية فقط (`DEMO-A`/`DEMO-B`) · مختبر PostgreSQL 19.0 مؤقت خاص بي على `127.0.0.1:55481` بمصادقة SCRAM-SHA-256 · لا اعتماد D01–D08 ولا حكم على أهداف D03، لا توقيع رسمي، الدفعة 13 لم تُفتح، الميزتان 14 و15 لم تُمسّا (معطّلتان افتراضياً كما هما)، لا نشر ولا اتصال إنتاج ولا أي كتابة git. `appsettings.json` و`ServerPilot.Enabled` لم يُمسّا.**

النتيجة باختصار: **لم أغيّر أي عتبة ولا الحمل ولا أعداد العمال** (Budget5 ‏4000ms، Budget8 ‏5000ms، أثناء النسخ 3000ms — في `Batch11O06LoadHarness.cs:51-52,76-77,86` كما هي). حدّدت سبباً جذرياً مقاساً لإخفاقَي O06: **مصدر اتصال جديد لكل عملية مدرسية** (`TenantRouter.ResolveVerifiedDestinationAsync`) يُبنى ويُتحقق منه ثم يُصرَّف عند نهاية الطلب، فيدفع كل طلبٍ: قراءة سجل + بناء `NpgsqlDataSource` + اتصال فيزيائي جديد بمصادقة SCRAM + استعلام تحقق الهوية/الترحيلات + إنشاء backend جديد على Windows + **بناء جديد لمزود EF الداخلي** (لاختلاف الـ DataSource) — مع تعطيل التجميع فعلياً في سلسلة اختبار المختبر لأن سلسلة اعتماد المدرسة تحمل `Pooling=false` ولا يعيد الموجّه ضبطها. أثبتّ ذلك بقياسات قبل/بعد داخل ملكيتي (مكوّن محاكاة جديد) لا بتغيير العتبات، وأقدّم رقعة إنتاج دقيقة للمنسّق أدناه. **لم أستطع إثبات خضرة O06 الكاملة بعد الإصلاح** لأن ذلك يتطلب دمج رقعة الإنتاج (ملفات مشتركة للمنسّق) ثم إعادة قياس منفردة من المنسّق — حدود الثقة موثقة بصراحة في §5.

## 1. الملفات المملوكة المعدّلة/الجديدة

| الملف | التغيير |
|---|---|
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06Wave8SharedDestinationCache.cs` | **جديد.** مكوّن محاكاة (test-only) لرقعة الإنتاج المقترحة: إعادة استعمال مصدر موثّق واحد لكل بصمة توجيه (cluster/database/credentialRef/credentialVersion/accessGeneration) مع **إعادة قراءة حية لـ `registry.routing` في كل حلّ**، سياج (fence) وتصريف للمصدر القديم عند تغيّر البصمة، و`Pooling=true` قسراً. موثّق كمحاكاة: فحص التحقق فيه يقارن اسم القاعدة وهوية المستأجر الأحادي (كما في الإنتاج) ويقرأ مصفوفة الترحيلات دون مقارنتها (مقارنة مجموعة الترحيلات المجمّعة تبقى في `TenantRouter.Matches` إنتاجياً). |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06Wave8DiagnosisTests.cs` | **جديد.** 3 اختبارات حية `[PostgreSql19Fact]`: (أ) بنيوي fresh مقابل cached (مثيلات المصدر، إعادة استعمال backend pid، عدّادات القراءة الحية/الإصابة/الإخفاق، سياج تغيير البصمة)؛ (ب) قياس إنشاء سياق EF + عدّ (fresh مقابل shared)؛ (ج) محاكاة ساق قاعدة البيانات المتزامنة (حلّ + استعلامان لكل عملية، 8 عمال/مدرسة × 12 دورة × مدرستان) fresh مقابل shared. الادعاءات بنيوية فقط؛ الأزمنة مسجّلة في تقارير JSON دون أي حدّ. |
| `Batch11O06ConnectionBudgetTests.cs` و`Batch11O06LoadHarness.cs` | **قُرئا ولم يُعدَّلا** (تحقق: العتبات `BudgetPerSchoolStart=5` و`BudgetPerSchoolExtended=8` في الأسطر 51–52، `P95Budget5Ms=4000` في 76، `P95Budget8Ms=5000` في 77، `P95DuringBackupHealthyMs=3000` في 86 — بلا أي تغيير). |
| هذا التقرير | `.scratch/multi-school/wave-8/agent-reports/agent-2-o06.md` |

لم يُعدَّل أي ملف إنتاج، ولا ملف مشترك (لا `TenantRouter.cs` ولا `TenantDestination.cs` ولا المصانع ولا `TenantHosting.cs` ولا csproj ولا `appsettings.json`). الإضافة تُكتشف بglob مشروع الاختبارات (أثبتّه البناء والاكتشاف في التشغيلات أدناه) فلا حاجة لتعديل csproj.

## 2. السياق المقروء والأدلة السابقة

قرأت قبل العمل: `AGENTS.md`، `docs/agents/domain.md`، `GLOSSARY.md`، ADR-0003 وADR-0004، `docs/agents/issue-tracker.md`، `.scratch/multi-school/spec.md`، `wave-1/decision.md`، متابعة الموجة 6، مراجعة الموجة 7 النهائية و`results.json`، وتقارير الموجة 7 (تقرير مساري السابق `agent-1-batch11.md` كاملاً — O06 حُمل للمنسق منفرداً، وقرار الموجة 7 ‏R6: ‏`budget8 school A p95 5298ms` مقابل 5000 و`School A p95 3031ms` أثناء تفريغ B مقابل 3000، ناجح 6/فاشل 2، العتبات لم تُمسّ — وتقارير 2 و3 و4 و5 و6 في مقاطعها الافتتاحية ونتائج S1–S10 في تقرير الوكيل 3؛ المنسق أصلح S4 فقط كما في المراجعة النهائية).

## 3. قرارات التصميم والسبب الجذري

### 3.1 سلسلة الكلفة لكل طلب حالياً (من الكود)

1. `TenantRouter.ResolveVerifiedDestinationAsync` (`TenantRouter.cs:308-362`): لكل حلٍّ يبني `settings` بقيم `MinPoolSize=0` و`MaxPoolSize=Math.Min(4, configured)` (الأسطر 322–323) **دون ضبط `Pooling`** — فيرث قيمة سلسلة الاعتماد. ثم `NpgsqlDataSourceBuilder(...).UsePhysicalConnectionInitializer(VerifyConnection/VerifyConnectionAsync)` (الأسطر 325–329): الاستعلام `IdentityProbe` (أسطر 365–368) يعمل عند **كل** اتصال فيزيائي جديد (قاعدة البيانات الحالية + هوية المستأجر + كل معرّفات الترحيلات). ثم فتح probe (سطر 339).
2. المالك يُصرّف المصدر عند نهاية العملية: `TenantHosting.cs:86` (`TenantOperations`، لكل طلب HTTP عبر `TenantAuthentication`)، و`TenantBackgroundJobRunner.cs:208` (مهام الخلفية)، و`TenantOfficeWatchGate.cs:153` (نبضة OfficeWatch) و`:147` (عند عدم تطابق التثبيت). تصريف المصدر يغلق تجميعه فيموت backend.
3. مصنعا EF يبنيان `DbContextOptions` جديداً في كل `CreateDbContext()` مع `UseNpgsql(destination.DataSource)` واعتراضات ثابتة المثيلات (مصنعان singleton — `ServerOperationalServiceExtensions.cs:84-93` ونطاق singleton في `TenantResourceServiceCollectionExtensions.cs:52`). اختلاف مثيل الـ DataSource يغيّر بصمة الخيارات ← مزود EF داخلي جديد لكل طلب (نموذج EF كامل يُبنى من جديد).
4. في مختبر O06: سلاسل اعتماد المدرسة من `MultiSchoolFixture` تحمل `Pooling=false` (`BuildConnectionString` الأسطر 497–500)، فيبقى التجميع معطّلاً حتى داخل الطلب الواحد. (في الإنتاج تعتمد القيمة على سلسلة مخزن أسرار المشغّل — غير قابلة للرصد هنا؛ الرقعة تقترح الضبط صراحة في الموجّه.)

### 3.2 القياس الحاسم (تفصيل الأرقام في §4)

- **بنيوياً**: حلّان متتاليان بالمسار الحالي أعادا مصدرَين مختلفين، وحتى فتحان متتاليان على **المصدر نفسه** حصلا على backendين مختلفين (`FreshPoolReusedWithinSource=false`، pid ‏23412 ثم 29828) لأن `Pooling=false` الموروثة — أي كل `OpenConnectionAsync` = مصادقة SCRAM + backend جديد + probe. بالمحاكاة المشتركة (تجميع مفعّل) أُعيد استعمال الـ pid نفسه (38320).
- **EF**: إنشاء السياق نفسه ~0.5ms في الطرفين (كائن خفيف)، لكن أول استعلام (عدّ الطلاب) مع سياق المدرسة: وسيط **96.4ms fresh مقابل 1.5ms shared** (عينات fresh ‏[0.6, 0.5, 0.6]ms إنشاءً؛ الإجمالي هو ما يختلف) — لبناء المزود/النموذج من جديد لكل مصدر. تحت 16 عاملاً متزامناً يتضخم هذا بالتنافس على CPU (في خط أساس O06 عندي: وسيط العملية الكلي ~1564ms و`Me` p95 ‏1771ms عند budget5 — لاستعلامات تافهة — وذاكرة مخصصة **2256.7MiB** لمرحلة budget5 وحدها).
- **متزامن (ساق قاعدة البيانات فقط، 192 عملية/مسار)**: fresh وسيط 762.6ms وp95 ‏904.1ms مقابل shared وسيط 220ms وp95 ‏501.4ms، وbackends مميزة 95+93=188 مقابل 8+8=16 (سقف التجميع)، مع 190 إصابة كاش و192 قراءة سجل حية (أي الحلّ الحي لم يُضحَّ به). (الأرقام المطلقة منتفخة بتداخل الوكلاء الآخرين على الجهاز — انظر §4.3 — والمقارنة داخل التشغيل الواحد ذهاباً/إياباً هي الدليل.)

### 3.3 لماذا هذا يفسّر إخفاقَي الموجة 7

الهامشان في قياس المنسق المنفرد كانا صغيرين: Budget8 تجاوز العتبة بـ298ms والنسخ بـ31ms. التوفير المتوقع لكل عملية من إلغاء شحن المصدر/اتصال/‏EF لكل طلب هو مئات الميلي ثواني في ساق القاعدة وحدها (أعلاه)، وطلب `ImportPreview` يمر بحلّين (stage+preview) فيتمدد التوفير. لكن ساق `ImportPreview` فيها أيضاً تحليل Excel على CPU الخادم (p95 ‏4730/4774.8ms في خط أساس budget5 عندي رغم بقاء الحدّ الكلي تحت 4000 بتخفيف التجميع) — لهذا أقدّم الحكم على خضرة O06 بعد الإصلاح بثقة متوسطة-عالية لا يقيناً (§5).

## 4. الأوامر الدقيقة والنتائج الحقيقية

مختبر SCRAM خاص بي: `initdb` من الثنائيات الموصوفة `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin` (لم تُحذف ولم تُعدَّل؛ أُعيد التحقق من `postgres --version` = 19.0 ومن `pg_dump.exe` بعد التنظيف) إلى `%TEMP%\opencode\wave8-agent2-lab\pgdata-scram` بمستخدم `wave8admin` وكلمة سر اصطناعية مولّدة (غير مسجلة في أي مخرج/تقرير، وحُذفت مع مجلد المختبر)، `--auth-host=scram-sha-256 --encoding=UTF8 --lc-collate=C --lc-ctype=C`، منفذ `127.0.0.1:55481`. تحقق: كلمة خاطئة رُفضت (`password authentication failed`، خروج psql ‏2)، و`server_version=19.0` و`password_encryption=scram-sha-256` و`rolpassword like 'SCRAM-SHA-256%'=t`.

كل تشغيلات الاختبار: `$env:PENCIL2_REQUIRE_POSTGRES_TESTS='1'`، `$env:PENCIL2_TEST_POSTGRES19_CS='Host=127.0.0.1;Port=55481;Username=wave8admin;Password=<lab-only, never printed>;Database=postgres'`، `$env:PENCIL2_TEST_PG_BIN=<prescribed bin>`، و`-p:XunitMaxParallelThreads=1` و`--artifacts-path %TEMP%\opencode\wave8-agent2-artifacts` (معزول عن bin المشترك). لم يُتخطَّ أي اختبار حي (وضع إلزامي): حسب كل تشغيل أدناه.

### 4.1 خط الأساس على الكود الحالي (قبل أي محاكاة)

| # | الأمر | النتيجة الحقيقية |
|---|---|---|
| ب1 | `dotnet build dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj --artifacts-path <art>` | **نجاح 0 تحذيرات/0 أخطاء** (49.50s) |
| ب2 | `dotnet test … --no-build --filter "FullyQualifiedName~Batch11O06"` (كامل الفئة، أول تشغيل) | **فُقدت مخرجات الكونسول** بسبب خلل أنبوبة الصدفة عندي (`\| Select-Object -Last 80` أعادت مبكراً «no output» بينما استمر testhost‏ 39344 منفصلاً حتى اكتمل). النتيجة المستعادة من تقارير JSON المكتوبة في `o06-baseline-reports`: **budget5 ناجح** (`pencil2-o06-budget5.json`: p95 إجمالي A ‏3558.7ms‏/B ‏3494.4ms مقابل 4000؛ LoginP95 ‏3232.2ms؛ ذرى A=5 ‏B=5 ‏Registry=4 ‏Total=14 مقابل سقف عنقود 88؛ حسب العملية A: ImportPreview p95 ‏4730، ListStudents ‏1681، Me ‏1771.2، SaveAbsence ‏2260.9، SaveGrade ‏2019.8 — B على النمط نفسه)، و**revoke-connect-b ناجح** (`AWritesDuringWindow=60`، نجاح 100%)، و**shared-source ناجح** (`PoolWaitForSixthBorrowMs=650`). **budget8 وbackup-b بلا تقرير = فاشلان قبل `WriteReport`** (التقرير يُكتب فقط بعد نجاح كل الادعاءات)، لكن رقميهما الدقيقين في هذا التشغيل ضائعان مع الكونسول — لا أخترعهما. حقائق الحتمية الثلاث لم تُرصد منفردة في هذا التشغيل (مُستنتَجة ناجحة في تشغيل الانحدار §4.2 حيث رُصدت). |
| ب3 | إعادة مستهدفة لاختبارَي الفشل فقط مع حفظ السجل في ملف: `--filter 'FullyQualifiedName~O06Budget8ConcurrentLoginAndLoadRespectsLabBudget\|FullyQualifiedName~O06PgDumpOfSchoolBWhileBothSchoolsWorkHealthySchoolUnaffected'` | **فشل 2/2** (1m51s): `O06PgDump…` ‏**School A p95 4460 ms exceeded the lab bound [3000] during B's dump** (1m30s)، و`O06Budget8…` ‏**Login p95 5817 ms exceeds lab bound 5000 ms** (20s؛ مرحلة الحمل لم تُبلغ أصلاً في هذه الإعادة لأن ادعاء تسرب الدخول عند `Batch11O06ConnectionBudgetTests.cs:133` فشل أولاً). هذه أرقام **منفخة بتداخل الوكلاء الآخرين** (§4.3) ولا تقارن مباشرة بقياس المنسق المنفرد في الموجة 7 (5298/3031) — تُسجل كما قِيسَت. الإعادة مبررة لاستعادة الدليل المفقود في ب2، لا لمطاردة خضرة؛ وسجّلتُ التشغيلين معاً دون انتقاء. |

### 4.2 اختبارات التشخيص والانحدار الخاصة بي

| # | الأمر | النتيجة الحقيقية |
|---|---|---|
| ت1 | بناء بعد إضافة الملفين الجديدين | فشل أول **خطآن في ملفي** (`CS0103 NpgsqlDbType` لغياب `using NpgsqlTypes;`، و`CS1593` توقيع مهيّئ فيزيائي) أُصلحا بنمط `TenantRouter.cs:325-329`؛ إعادة البناء **نجاح 0/0** (7.67s). |
| ت2 | `dotnet test … --no-build --filter "FullyQualifiedName~Batch11O06Wave8"` على مختبر SCRAM | **ناجح 3/3** (59.93s، بلا تخطي): <br>• `wave8-structural.json`: fresh مصدران مختلفان و`FreshPoolReusedWithinSource=false` (pid ‏23412 ← ‏29828 ← بعد التصريف وإعادة الحلّ 21840)؛ cached: ‏`CachedBackendPid=38320` أُعيد استعماله، ‏`CacheRegistryReads=3` (قراءة حية رغم الإصابة)، ‏Hits=1 ‏Misses=2 (الثانية بعد رفع `credential_version` إلى 2) — والسياج صرّف المصدر القديم (فُتح `ObjectDisposedException`) بينما الجديد خدم A. <br>• `wave8-ef-context.json`: وسيط إنشاء+عدّ **fresh ‏96.4ms مقابل shared ‏1.5ms**. <br>• `wave8-concurrent.json`: ‏Fresh p50=762.6 p95=904.1 max=988.2؛ Shared p50=220.0 p95=501.4 max=629.3؛ backends مميزة Fresh ‏A=95‏/B=93 مقابل Shared ‏A=8‏/B=8؛ ‏Hits=190 ‏Misses=2 ‏RegistryReads=192 (192/192 عملية؛ لا حل على الذاكرة). |
| ت3 | انحدار: `O06SharedSourceBetweenContextsPoolWaitReleaseAndCredentialRotation` + حقائق الحتمية الثلاث | **ناجح 4/4** (26.95s): المصدر المشترك بين سياقي EF، انتظار التجميع عند السقف 5 (650ms سابقاً)، والتدوير — سلوك قائم لم تكسره ملفاتي (لم يُعدَّل أي ملف قائم أصلاً). |

### 4.3 التداخل بين الوكلاء (موثق بصدق)

الجهاز مشترك مع خمسة وكلاء آخرين والمنسق؛ رُصدت 4 عمليات dotnet عند بدء البناء، ثم 14 عملية dotnet/testhost وعينة CPU ‏~63% أثناء خط الأساس. أرقامي المطلقة في ب2/ت2 منتفخة حتماً مقارنة بتشغيل منفرد، ولذلك: (1) المقارنات الحاسمة داخل التشغيل الواحد (fresh مقابل shared ذهاباً/إياباً على الحمولة نفسها) هي الدليل، لا القيم المطلقة؛ (2) **المنسق يجب أن يعيد قياس O06 الكامل منفرداً بعد دمج الرقعة** — وهو الحكم الوحيد المقبول على العتبات، ولم أجرِ أي قياس «منفرد» أدّعيه هنا. تقارير JSON الخام محفوظة تحت `%TEMP%\opencode\wave8-agent2-artifacts\{o06-baseline-reports,o06-baseline2-reports,wave8-diag-reports}` وسجلات `*.log` في الجذر نفسه؛ مجلد بيانات العنقود حُذف بعد تحقق المسار والمعرّف (§6).

## 5. رقعة المنسّق المطلوبة للملفات المشتركة (دقيقة، جاهزة للدمج)

المبدأ: مصدر موثّق **واحد لكل وجهة+جيل** (`RoutingFingerprint` القائم: cluster/database/credentialRef/credentialVersion/accessGeneration في `TenantRouter.cs:457-458` وحقول السجل 606–611)، يُعاد استعماله ما بقيت البصمة، مع قراءة سجل **حية في كل حلّ** (لا سماحية زمنية، صفر ثانية — سبق القرار المعماري)، وتجميع مفعّل دائماً. الخطوات بالترتيب:

### أ) `dotnet/src/Pencil2.Infrastructure/Data/TenantDestination.cs`

1. بعد خاصية `DataSource` (سطر 66) أضف:
   ```csharp
   /// <summary>True when the router owns the source (shared per route fingerprint); callers must not dispose it.</summary>
   public bool IsSharedSource { get; init; }
   ```
2. عدّل فقرة الملكية (الأسطر 10–16): استبدل «The caller owns DataSource and disposes it» بجملة تبين أن وجهات الموجّه مشتركة المصدر وأن الموجّه يسيّجها ويصرّفها عند تغيّر البصمة، وأن التصريف المزدوج على المسارات القديمة اليدوية يبقى غير ضار.

### ب) `dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs`

3. `TenantRouteState` (الأسطر 628–637): احذف `IssuedFences` و`IssuedSources` وأضف:
   ```csharp
   public TenantDestination? CachedDestination { get; set; }
   public RouteFence? CachedFence { get; set; }
   ```
   (يبقى `Gate` و`Latest` كما هما.)
4. في `ResolveVerifiedDestinationAsync` بعد التحقق من الصف (وقبل حلّ الاعتماد، الأسطر 285–306): احسب `RoutingFingerprint fingerprint = new(row.ClusterId, row.DatabaseName, row.CredentialRef, row.CredentialVersion, row.AccessGeneration);`، ثم بقفل `state.Gate`: إن وُجد `CachedDestination` ببصمة مساوية لـ`state.Latest` وسياج غير مُلغي، أعِد نسخة_destination حاملة قيم الصف الحالية (خاصة `Revision` و`TenantKind`) و`DataSource` المخزَّن و`IsSharedSource=true` — دون بناء/تحقق/CRT جديد. (بديل أكثر تحفظاً يبقي حلّ الاعتماد قبل الفحص؛ القيم المقاسة صالحة للبديلين لأن حلّال الاختبار ذاكري. افتراض «تخطي الحلّ عند الإصابة»: نسخة الاعتماد ثابتة بالتعريف — تغييرها يرفع `CredentialVersion` في السجل.)
5. الإعدادات (الأسطر 319–323): بعد `settings.MinPoolSize = 0;` أضف `settings.Pooling = true;`، واستبدل سطر 323 بـ:
   ```csharp
   settings.MaxPoolSize = Math.Clamp(settings.MaxPoolSize, 1, 8);
   ```
   **قرار منسّق مطلوب**: ‏8 = ميزانية الامتداد (§3.4) لأن المصدر الواحد هو مصدر المدرسة الوحيد؛ `MinPoolSize=0` يبقي الذروة الفعلية محدودة بالتزامن لا بالسقف، فلا تتجاوز مرحلة budget5 ذروتها (5 عمال). البديل `Math.Min(4, …)` القائم غير مقاس عندي للمسار المشترك (خطر انتظار اقتراض عند 8 عمال) — أُوثّق عدم قياسه لا أفترضه.
6. البناء يبقى كما هو (الأسطر 308، 325–329، 339) — `RouteFence` يُنشأ قبل البناء ويُلتقط في المهيّئ، و`IdentityProbe`/`Matches` بلا تغيير (كل اتصال فيزيائي جديد مستقبلاً يمر بالتحقق نفسه والسياج نفسه).
7. `RegisterVerifiedRouteAsync` (447–475) + `FenceSupersededRoutes` (477–500) + `PruneIssuedRoutes` (502–506): استبدل المنطق بـ: داخل `Gate`؛ إن اختلفت البصمة عن `state.Latest` وكان هناك مخزَّن: `CachedFence.Revoke()` ثم `_ = DisposeDataSourceAsync(CachedDestination.DataSource);` (إطلاق ناري كما اليوم، الأسطر 491–494) ثم `await RevokeAllSessionsAsync(newDestination.DataSource, ct)` (يبقى الترتيب: بعد نجاح تحقق الجديد وقبل خدمته)؛ ثم `state.Latest = fingerprint; state.CachedDestination = destination; state.CachedFence = fence;`.
8. إنشاء الوجهة (340–347): أضف `IsSharedSource = true` في المُهيئ الأولي بجانب `TenantKind`.
9. تحديث توثيق الفئة (25–27): «created fresh per call and owned by the caller» ← «shared per route fingerprint and owned by the router; callers must not dispose».

### ج) مواقع التصريف (شرطية على `!IsSharedSource`)

10. `TenantHosting.cs:86`: استبدل `await using var source = destination.DataSource;` بنمط:
    ```csharp
    try { return await work(ct).ConfigureAwait(false); }
    finally { if (!destination.IsSharedSource) await destination.DataSource.DisposeAsync().ConfigureAwait(false); }
    ```
    (مع بقاء `scope.Enter` وترتيب `finally` الحالي للخانة `_slots`.)
11. `TenantBackgroundJobRunner.cs:208`: `await destination.DataSource.DisposeAsync()…` ← `if (!destination.IsSharedSource) await destination.DataSource.DisposeAsync()…`.
12. `TenantOfficeWatchGate.cs:147`: نفس الشرط حول `DisposeQuietlyAsync`؛ و`:153` استبدل `await using var ownedSource = …` بنفس نمط try/finally الشرطي في (10).
13. `TenantHosting.cs:64` (`RoutingRegistry`): استبدل `NpgsqlDataSource.Create(connection)` بمنشئ يفرض التجميع:
    ```csharp
    internal NpgsqlDataSource Source { get; } = new NpgsqlDataSourceBuilder(connection) { Pooling = true }.Build();
    ```
    (مصدر السجل في الاختبارات يحمل `Pooling=false`؛ في الإنتاج يضمن هذا توحيد السلوك مهما كانت سلسلة المشغّل. سقف التجميع الافتراضي 100 يبقى للسجل وحده — يُراجع مع حصة السجل في سقف العنقود عند المنسق، لم أغيّره.)

### د) تحديثات اختبارات مصاحبة (عند الدمج فقط، لم أطبّقها)

14. `Batch11O06ConnectionBudgetTests.cs:401-417` (توثيق «لا تخزين مشترك عبر الطلبات») يصبح عكسه؛ والأسطر 487–493: تصريف `first` الصريح يبقى غير ضار (الموجّه سيّجه أصلاً عند الحلّ الثاني)، لكن `await second.DataSource.DisposeAsync()` (493) يجب حذفه/شرطُه بـ`!second.IsSharedSource` واستبداله بدهاء `Assert.True(second.IsSharedSource)` — وإلا صُرّف المصدر المخزَّن (غير قاتل في هذا الاختبار المنتهي، لكنه نمط خاطئ).
15. تعليق `TransientOverlapAllowance` في `Batch11O06LoadHarness.cs:79-85` يصف design قبل الرقعة؛ **القيمة 1 تبقى كما هي في الموجة 8** (تسامح غير ضار؛ الذروة المتوقعة بعد الرقعة = العمال تماماً) — حذف التسامح تغيير عتبة لا يقع إلا بعد قياس منفرد أخضر عند المنسق.

### هـ) ما لا تتغير به الرقعة

قراءة السجل الحية كل حلّ (`ReadRoutingRowAsync` بلا كاش)، رفض غير `Active`، تحقق الهوية/الترحيلات لكل اتصال فيزيائي، سياج التدوير وإبطال الجلسات عند تغيّر البصمة، سقف `TenantOperations` ‏16 خانة (`TenantHosting.cs:76`)، بوابة الاشتراك المعطّلة افتراضياً (الميزة 15)، وعتبات O06 (4000/5000/3000) وحملها وعدادات عمالها.

## 6. الثغرات المتبقية وحدود الثقة

- **إثبات HTTP بعد الإصلاح غائب بنيوياً هنا**: لا يمكن حقن الكاش في مضيف O06 دون تعديل إنتاجي (الموجّهات `sealed` والتركيب في ملفات مشتركة)؛ أقصى ما تثبته ملكيتي هو ساق المكوّن (ت2) وسببه الجذري. الحكم النهائي = دمج المنسق ثم تشغيل `Batch11O06` منفرداً مرة واحدة وتسجيل النتيجة كما قِيسَت. **ثقتي**: عالية في أن السبب الجذري هو شحن المصدر/الاتصال/‏EF لكل طلب (أدلة بنيوية مباشرة: pid والعدّادات وEF ‏96.4←1.5ms)؛ متوسطة-عالية في أن الرقعة تُخفض p95 الكلّي تحت 5000/3000 عند القياس المنفرد (التوفير المقاس في ساق القاعدة وحده يفوق الهامشين 298ms/31ms، لكن مكوّن ImportPreview ‏(Excel) ومحتوى pg_dump على CPU الجهاز لم يُقَسا بعد الإصلاح ولا أختلق لهما رقماً). تسرب الدخول (`Login p95` مقابل 5000) يمر بالمسار نفسه (`TenantOperations`) فتنطبق التوقعات نفسها بلا قياس مباشر بعد.
- **سقف التجميع 4 مقابل 8** للمسار المشترك: قيست 8 فقط؛ 4 غير مقاس (قائمة انتظار اقتراض محتملة) والقرار للمنسق في (ب5).
- **تكلفة حلّ الاعتماد إنتاجياً** (مخزن أسرار حقيقي مقابل قاموس الاختبار) غير مقاسة؛ خطوة (ب4) تتخطاه عند الإصابة بافتراض ثبات النسخة.
- **تجميع مصدر السجل إنتاجياً** رهن سلسلة المشغّل؛ الرقعة (ج13) توحّده لكن سقف 100 الافتراضي يحتاج مراجعة حصة مع سقف العنقود — خارج قياس اليوم.
- سياق EF التشغيلي (`ServerOperationalDbContext`) لم يُقَس منفصلاً؛ نمط مصنعه متماثل (مصدر الوجهة نفسه) فيُتوقع الأثر نفسه — افتراض موثق لا قياس.
- خط الأساس الأول (ب2) فقدت أرقام budget8/backup فيه لخلل أنبوبة؛ الأرقام المسجّلة هي من تقارير JSON وإعادة ب3 الموسومة بالتداخل. لم أعد تشغيل أي اختبار «لمطاردة خضرة» — الإعادة الوحيدة كانت استعادة دليل مفقود وسُجّلت كذلك.

## 7. التنظيف وتنبيه الخادم

- أُوقف العنقود الخاص (`pg_ctl -D <my data> stop -m fast`) بعد التحقق من سطر أوامر العملية الوحيدة (pid ‏26796 ومسار `%TEMP%\opencode\wave8-agent2-lab\pgdata-scram`)، وحُذف مجلد المختبر ذلك فقط؛ الثنائيات الموصوفة سليمة بعدها (`postgres (PostgreSQL) 19.0`، و`pg_dump.exe` موجود). مسار القطع المعزول `%TEMP%\opencode\wave8-agent2-artifacts` (بناء/سجلات/تقارير JSON) بقي في مجلد opencode المؤقت المخصص لهذا الوكيل ولم يُمسّ أي مسار لوكيل آخر. لم يُبنَ الخرج القانوني للتطبيق (لا تعديلات App/UI في هذا المسار أصلاً فلا ينطبق).
- **تنبيه ملزم**: أضفتُ ملفين في مشروع الاختبارات فقط وتقريراً — **لا حاجة لأي إعادة بناء/نشر خادم لهذا المسار وحده**. لكن رقعة §5 تمس `Pencil2.Server` (الموجّه/المضيف/بوابات) و`Pencil2.Infrastructure` (`TenantDestination`)؛ عند دمج المنسق لها يجب، وفق `AGENTS.md`، إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` لتسري — **لم يحدث أي نشر في هذا المسار**.
- لا commit/push/stash/checkout/restore/تبديل فرع؛ عمل الآخرين غير الملتزم محفوظ (لم ألمس إلا الملفين الجديدين والتقرير).

*نهاية تقرير الوكيل 2 — كل الأرقام أعلاه من تشغيلات فعلية على مختبر SCRAM اصطناعي؛ الفشل والسجلات المفقودة مسجّلة كما هي دون انتقاء، ولا حكم قبول تشغيلي أو D03.*
