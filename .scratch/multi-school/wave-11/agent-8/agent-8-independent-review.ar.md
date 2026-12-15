# الموجة 11 — المسار 8: مراجعة مستقلة لجودة الكود والاختبارات وأدلة القبول

**14 ديسمبر 2026 · مراجع مستقل للمسار 8 في الموجة الحادية عشرة والأخيرة (Wave 11) · فحص ساكن فقط (قراءة وبحث نصي) — لم يُبنَ المشروع، ولم تُشغَّل أي اختبارات، ولم يُنشأ أي مختبر PostgreSQL، ولم يُتَّصل بالإنتاج · كل الكتابات في هذا المجلد الحصري فقط `agent-8/` · لا اعتماد لأي قرار من D01–D08، ولا توقيع، ولا فتح للدفعة 13**

> **حكم هذه المراجعة في سطر:** لا يوجد في اللقطة الحالية عيب إنتاجي حرج مثبت ساكناً، لكن **أدلة القبول غير كافية بعد** لقبول أي مرحلة: الاختبارات الحية ممتازة في الغالب، غير أن (1) اختبار WAL الفيزيائي وحُرّاس سكربت PITR غير مُستبعدين صراحة في CI ولا مثبَّتين في بوابة المتطلبات، (2) أربعة مواضع «خاسر سباق» ما زالت تقبل أسباب رفض خاطئة، (3) سلسلة الأدلة غير مربوطة بلقطة مرشحة ثابتة (شجرة غير ملتزمة وبصمات TRX في `%TEMP%`)، و(4) عتبات T02 وO06 مختبرية غير معتمدة من مالكي D08/D03. التفاصيل مرتبة الأهمية أدناه، مع باتشات مسودة جاهزة للدمج بعد اكتمال الموجة 10 — **لم يُطبَّق أي منها ولم يُشغَّل**.

## 1) نطاق الفحص وحدوده الصادقة

### ما قرأته قبل أي عمل (إلزامي)

| المستند | المسار |
|---|---|
| تعليمات الوكيل ومتطلبات التشغيل/النشر | [AGENTS.md](/D:/Projects/dotnetschool/AGENTS.md) |
| تخطيط وثائق المجال | [docs/agents/domain.md](/D:/Projects/dotnetschool/docs/agents/domain.md) |
| معجم المجال (الأدوار الأربعة، سنة الجلسة/البيانات/الوثيقة، التصحيح المؤكد…) | [GLOSSARY.md](/D:/Projects/dotnetschool/GLOSSARY.md) |
| قرارات معمارية ذات صلة | [ADR-0001](/D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md)، [ADR-0002](/D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)، [ADR-0003](/D:/Projects/dotnetschool/docs/adr/0003-postgresql-and-central-server.md)، [ADR-0004](/D:/Projects/dotnetschool/docs/adr/0004-four-school-roles.md) (ملاحظة: ADR-0003 ما يزال يفترض قاعدة مدرسية واحدة — تعديله مقترح الموجة 1 ولم يُعتمد بعد) |
| متتبع القضايا المحلي وتصنيفات التثليث | [issue-tracker.md](/D:/Projects/dotnetschool/docs/agents/issue-tracker.md)، [triage-labels.md](/D:/Projects/dotnetschool/docs/agents/triage-labels.md) |
| خطة تعدد المؤسسات (المراحل 0–6، مصفوفة T01–T30، O01–O11، بوابات §2.3) | [.scratch/multi-school/spec.md](/D:/Projects/dotnetschool/.scratch/multi-school/spec.md) |
| قرار الموجة 1 وعقود الدفعات 02–05 وسجل D01–D08 | [.scratch/multi-school/wave-1/decision.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-1/decision.md) |
| مراجعة الموجة 9 النهائية (دمج المنسق، G1/G2/G3، WAL، O06) | [.scratch/multi-school/wave-9/final-review-2026-12-14.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-9/final-review-2026-12-14.ar.md) |
| قائمة جاهزية الموجة 10 وفجواتها G-1/G-2/G-3 وسكربتها | [.scratch/multi-school/wave-10/readiness-checklist.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-10/readiness-checklist.ar.md)، [readiness-checks.ps1](/D:/Projects/dotnetschool/.scratch/multi-school/wave-10/readiness-checks.ps1) |
| تقارير وكلاء الموجة 10 الثمانية (قراءة المواضع الحاسمة والأرقام المدعاة) | `.scratch/multi-school/wave-10/agent-reports/agent-1..8-*.ar.md` |
| أدلة الموجة 10 المتاحة | `.scratch/multi-school/wave-10/coordinator-runs/*.trx`، `.scratch/multi-school/wave-10/recovery-runbook-evidence/` (attempt-1/2، pitr-drill، static-guard، adjacent، final-default) |
| محادثة الموجة 10 عبر `t3_thread_read` (مرجع ثانوي فقط) | [الموجة العاشرة — استكمال الأمان والتشغيل وتجهيز النسخة المرشحة مع 8 وكلاء](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/mcp:launch:468ddad206bd64a0e5c3d8faa885ee9b0748564b59cae77e7fa55568365de85b) — **حالتها عند قراءتي: `running`، 247 عنصراً**؛ أظهرت أن المنسق كان يعالج عقد `GrantAsync` (6 معاملات)، استثناءات المعمارية، وضعف W-1. لم أعتمد عليها وحدها في أي حكم. |

### ما فحصته ساكناً في الكود والاختبارات

- بوابات CI: [.github/workflows/dotnet.yml](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml)، [.github/scripts/verify_required_tests.py](/D:/Projects/dotnetschool/.github/scripts/verify_required_tests.py)، [.github/scripts/multi_school_acceptance.json](/D:/Projects/dotnetschool/.github/scripts/multi_school_acceptance.json).
- سلوك التخطي (skip-by-attribute): `MultiSchoolPostgreSqlFactAttribute` في [MultiSchoolFixture.cs:765](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/MultiSchoolFixture.cs:765)، و`PostgreSql19FactAttribute` في [Phase2PostgreSqlAcceptanceTests.cs:383](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs:383).
- التأكيدات الضعيفة: بحث منهجي عن `Assert.NotEqual(HttpStatusCode…)` وصيغ «الخاسر» (`Assert.All(... != OK …)`) و`XOR` نجاح كلمتي مرور في كل `dotnet/tests`، مع قراءة سياق كل موضع وربطه بخريطة أكواد الإنتاج.
- الإنتاج المقابل: [ApiExceptionHandler.cs:92](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Reliability/ApiExceptionHandler.cs:92) (LAST_DIRECTEUR ← 422)، [EfUserAdminStore.cs:219](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfUserAdminStore.cs:219) (قفل الحساب ← مراجعة ← حارس آخر مدير)، [AuthEndpoints.cs:165](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs:165) (استهلاك المرجع قبل تغيير كلمة المرور؛ `PASSWORD_CHANGE_REFERENCE_INVALID` ‏400 عند :205، و`INVALID_CREDENTIALS` ‏401 عند :353)، [DbPasswordChangeReferenceStore.cs:65](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Persistence/DbPasswordChangeReferenceStore.cs:65).
- اختبارات المعمارية والتغطية النصية: [ArchitectureTests.cs](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/ArchitectureTests.cs)، [Batch15SubscriptionWriteCoverageTests.cs:60](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch15SubscriptionWriteCoverageTests.cs:60)، [SubscriptionWritePolicy.cs:310](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:310) و[:549](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:549).
- التوقيت والحمل: [TenantAuthTests.cs:189](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/TenantAuthTests.cs:189) (T02)، [Batch11O06LoadHarness.cs:47](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06LoadHarness.cs:47) (عتبات O06)، [.scratch/multi-school/decisions-before-05.md:26](/D:/Projects/dotnetschool/.scratch/multi-school/decisions-before-05.md:26) (اعتماد العتبات «للتجربة فقط»).
- اختبارات WAL/Runbook: [Wave9WalRecoveryExperimentTests.cs:93](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9WalRecoveryExperimentTests.cs:93) و[:844](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9WalRecoveryExperimentTests.cs:844)، [Wave10WalRecoveryRunbookTests.cs:33](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10WalRecoveryRunbookTests.cs:33) و[:290](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10WalRecoveryRunbookTests.cs:290).
- حالة الشجرة (قراءة git فقط): الفرع `feature/multi-school-wave-2`، `HEAD=1e971575548bd4dd31f6e7ea84eae534f177d06f` (2026-12-13)، نحو 611 مدخلاً في `git status --porcelain`، وملفات `.scratch/multi-school/wave-10/` واختبارات Wave10 غير متتبعة (`git ls-files` فارغ لها؛ تظهر `??`).

### حدود صريحة

- **لم أبنِ ولم أشغّل شيئاً** التزاماً بقيد التزامن (الموجة 10 عاملة). لذلك كل رقم نجاح/فشل أذكره منقول من تقارير الموجات 9/10 وموسوم كمقروء، لا كمقاس مني. أرقام الأسطر من اللقطة أثناء القراءة؛ الشجرة تتغير تحت الموجة 10، فيلزم إعادة تحقق المنسق من كل موضع قبل تطبيق أي باتش.
- لم أفحص كل ملفات `dotnet/src` سطراً سطراً؛ ركزت على الأسطح الحاكمة للقبول: المصادقة والعزل والسباقات والاشتراكات والدعوات والتقدم والدعم وMFA والتركيبة المرشحة وWAL وسكربتات التشغيل، عبر مواضع الاختبارات المقابلة لها.

## 2) الفجوات والعيوب مرتبة (F1 الأخطر)

### F1 — عالية (جاهزية CI/قبول): اختبار WAL الفيزيائي وحُرّاس PITR غير محسومين في CI

- اختبار [Wave9WalRecoveryExperimentTests.HttpLoginReadWriteAfterPhysicalWalRestoreOfSchoolBWhileSchoolAUnaffected:93](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9WalRecoveryExperimentTests.cs:93) يتطلب متغيري مختبر (`RequireLabDirectory` عند :844 — وغيابهما `Assert.Fail`) وأدوات PG (`RequirePgTool` عند :809). اسمه **غير موجود** في قائمة استبعادات خطوة multi-school في [dotnet.yml:79](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml:79) (المستبعد `HttpLoginReadWriteAfterPointInTimeRestore…` اسم آخر)، وغير موجود في نظرية التثبيت `CiExcludesAgeAndPgToolDependentLabsByName` في [Wave8RecoveryStaticTests.cs:91](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave8RecoveryStaticTests.cs:91). في وظيفة `postgres19` حيث `PENCIL2_REQUIRE_POSTGRES_TESTS=1` ([dotnet.yml:56](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml:56)) السمة لا تتخطى، فيفشل الاختبار صراحة في CI — أي أن «CI أخضر» مستحيل على هذه الشجرة حتى لو دُفعت، ما لم يُستبعد بالاسم ويُثبَّت أو تُجهَّز بيئة مختبر في CI.
- حراس [Wave10WalRecoveryRunbookTests.cs:33](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10WalRecoveryRunbookTests.cs:33) الأربعة (DefaultMode…، MutatingMode…، NonLoopback…، LabRootOutside…) يشغّلون `pitr-restore.ps1` عبر `pwsh` ويصرّحون في ترويسة الصنف (:18-21) أن توصيل CI «من عمل المنسق». غياب `pwsh` يعني فشلاً صريحاً (:295) لا تخطياً؛ بقاؤه غير محسوم يعني نتيجة CI رهينة صورة المشغّل.
- الاتجاه الصائب موجود سلفاً (استبعاد واعٍ بالاسم + تثبيت متبادل الاسمين، تعليق [dotnet.yml:69](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml:69))؛ الناقص هو تطبيق النمط نفسه على الاسمين الجديدين. **باتش مقترح جاهز:** `proposed-patches/05a-ci-lab-exclusions.patch`.

### F2 — متوسطة-عالية (قبول): بوابتا المتطلبات لا تثبّتان اختبارات الموجتين 9/10

- `DEFAULT_REQUIRED_TESTS` في [verify_required_tests.py:48](/D:/Projects/dotnetschool/.github/scripts/verify_required_tests.py:48) تنتهي عند مجموعة Wave8 (الأسطر 120-139)؛ بحث `Wave9|Wave10` في الملف وفي [multi_school_acceptance.json](/D:/Projects/dotnetschool/.github/scripts/multi_school_acceptance.json) (T01–T30) فارغ. مرشح CI الواسع `FullyQualifiedName~Pencil2.Server.Tests.MultiSchool` ([dotnet.yml:79](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml:79)) يشغّلها، وفشلها يُحمر الخطوة — لكن **إعادة تسميتها أو حذفها أو استبعادها من التجميع** لن يراه أحد: لا قائمة أسماء متوقعة تقارن بها TRX كما يفرض §2.3 من المواصفة («مقارنة تقرير TRX بقائمة معرفات القبول المتوقعة لكل دفعة. يفشل الفحص عند غياب مجموعة مطلوبة»). هذا هو طلب وكيل 8 في الموجة 10 نفسه (قائمة الجاهزية §وصلة ربط) وما يزال مفتوحاً في اللقطة.
- إنصافاً: بوابة العدادات قوية — `collect_results` تتطلب `total=executed=passed` وصفر فشل/تخطي في كل TRX مُدخل ([verify_required_tests.py:195](/D:/Projects/dotnetschool/.github/scripts/verify_required_tests.py:195))، وقاعدة «T02 وحده في TRX خاص» مطبقة في `acceptance_failures` (:214). أي تخطٍّ داخل TRX multi-school يُكتشف؛ الغائب كلياً لا.
- **باتش مقترح:** `proposed-patches/05b-required-gate-wave9-wave10.patch` (أسماء الدورات الخمس عشرة المستخرجة حرفياً من الصنفين، على المنسق استكمالها من TRX النهائي للموجة 10 قبل الدمج).

### F3 — متوسطة-عالية (جودة اختبارات): «خاسر السباق» بلا رمز خطأ في أربعة مواضع

نقطة القوة القائمة: القراءات العكسية للحالة موجودة (يبقى مدير واحد، كلمة سر واحدة تعمل). الضعف أن **سبب** خسارة الخاسر غير مثبت، فيمرّ رفض لأي سبب (مراجعة قديمة، 404، حتى 500 في موضع W-3):

| # | الموضع | الصيغة الحالية | ما أثبته كود الإنتاج | المطلوب |
|---|---|---|---|---|
| W-3 | [HostTests.Wave4Auth.cs:389](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave4Auth.cs:389) | `Assert.NotEqual(InternalServerError, loser.StatusCode)` | بالمراجعات الصحيحة والقفل التسلسلي ([EfUserAdminStore.cs:227](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfUserAdminStore.cs:227)) الخاسر يضرب حارس آخر مدير حتماً: `LAST_DIRECTEUR` ← 422 ([ApiExceptionHandler.cs:97](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Reliability/ApiExceptionHandler.cs:97) الفرع الافتراضي) | تثبيت `422 + LAST_DIRECTEUR`، وتثبيت جلسة المحذوف `401` (السطر 395 يرمي بلا فحص حالة) — باتش 01 |
| W-4 | [HostTests.Wave3.cs:214](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave3.cs:214) | خاسر بـ`Error is not null` ومراجعة `0` متعمدة | تتبع الكود: البادئ بـ0 يطابق صفاً مولوداً بمراجعة 0؛ الخاسر يستهدف الناجي (مراجعته لم تتغير) فيضرب حارس آخر مدير أيضاً ← `422/LAST_DIRECTEUR` | التثبيت نفسه + `401` لجلسة المحذوف — باتش 02 |
| W-5 | [TenantAuthTests.cs:571](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/TenantAuthTests.cs:571) و[HostTests.Wave4Auth.cs:306](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave4Auth.cs:306) | خاسر ضمن مجموعة `{401,403,422}` / `{400,401,409}` دون قراءة رمز | T07 الخام: الخاسر `LAST_DIRECTEUR`/422 حتماً بالتحليل نفسه | قراءة جسم الخاسر وتثبيت `422/LAST_DIRECTEUR` — باتش 03 |
| W-6 | [TenantAuthTests.cs:464](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/TenantAuthTests.cs:464) و[HostTests.Wave4Auth.cs:321](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave4Auth.cs:321) | `oneWorks ^ twoWorks` (XOR) لسباق تغيير كلمة المرور | دخول الخاسر بكلمته بعد الحسمين خاطئ حتماً ← `401` دقيق؛ أما استجابة محاولة التغيير الخاسرة فبين تشابكين مشروعين: `400/PASSWORD_CHANGE_REFERENCE_INVALID` ([AuthEndpoints.cs:207](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs:207)) أو `401/INVALID_CREDENTIALS` ([AuthEndpoints.cs:359](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs:359))، ولا `409/500` | تحديد الفائز بالدخول، والخاسر بـ`401` صريح؛ ومحاولة الخاسر برمز-لكل-حالة — باتش 04 |

ملاحظة تمييزية مهمة: [Wave10FirstSetupProgressAuthTests.cs:335](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10FirstSetupProgressAuthTests.cs:335) (`NotEqual(500)`) **ليست** ضعفاً: الأسطر 333-338 تثبت عدّين دقيقين (فائز 200 واحد، متعارض 409 واحد) ورمز `ProgressConflict`. النفي هناك زائد لا حامل. أبقيته خارج الباتشات عمداً.

### F4 — متوسطة-عالية (سلسلة أدلة): الأدلة غير مربوطة بلقطة مرشحة ثابتة

- الشجرة غير ملتزمة كاملة (HEAD ‏2026-12-13، ~611 مدخل حالة)؛ اختبارات الموجتين 9/10 وتقاريرهما في مسارات غير متتبعة لا تصل إلى نسخة CI نظيفة. المواصفة §2.3 تشترط مطابقة تقارير الاختبار مع «معرف الالتزام وصورة الخادم المرشحة» قبل النشر — غير قابل للتحقق اليوم.
- معظم TRX الموجة 10 محفوظة بمسارات `%TEMP%\opencode\…` وبصمات SHA-256 في التقارير، وبعضها داخل مختبرات حُذفت بعد التقاط البصمة (تقرير وكيل 5 موجة 10: TRX داخل مجلد المختبر المحذوف؛ وكيل 8 موجة 10: البصمة محفوظة والملف حُذف مع المختبر). البصمة بلا ملف تثبت أن تشغيلاً حدث يوماً ما، لا تعيد إنتاجه ولا تسمح بتدقيق العدّادات. الاستثناء الجيد: أدلة وكيل 7 المنسوخة في `recovery-runbook-evidence/` داخل المستودع.
- خطر جمع الأعداد: تقارير الوكلاء تذكر تشغيلات متداخلة المرشحات (132 هنا، 143 هناك، 117 في أخرى)؛ جمعها خطأ. القبول يجب أن يستند إلى تشغيل منسق واحد نهائي بمرشحات معلنة وعدادات TRX كاملة، كما فعلت مراجعة الموجة 9 (G1/G2/G3 مفصلة بلا تكرار).
- المطلوب من المنسق عند التسليم: حزمة أدلة واحدة (معرف لقطة/التزام أو بصمة شجرة، ملفات TRX محفوظة داخل المستودع أو أرشيف مسمى، المرشحات الحرفية، متغيرات البيئة بلا أسرار). **لا أطلب commit من أحد هنا** — القرار للمالك؛ أصف الشرط فقط.

### F5 — متوسطة (جودة اختبارات): اختبارات تثبيت نصي تثبت حضور سلاسل لا سلوكاً

أمثلة مقاسة: [Wave8RecoveryStaticTests.cs:58](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave8RecoveryStaticTests.cs:58) يثبت أن `backup.sh` يحوي تعليق «no unencrypted dump ever touches disk»؛ [Wave10WalRecoveryRunbookTests.cs:175](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10WalRecoveryRunbookTests.cs:175) يثبت أن ملف تجربة WAL يحوي أسماء متغيرات مدد؛ [ArchitectureTests.cs:454](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/ArchitectureTests.cs:454) يثبت سلاسل في `MultiSchoolFixture.cs`؛ وبحث نصي عن `"Enabled": true` في [Wave10CandidateCompositionTests.cs:208](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10CandidateCompositionTests.cs:208) بدل تحليل JSON (اختبارات الجاهزية النقية تفعلها JSON صحيحاً). ومسح المعمارية بأنماط regex قابل للالتفاف (تعليق يحمل النمط الممنوع، إعلان static متعدد الأسطر — `StaticFieldName` أحادي السطر بتصريحه عند [ArchitectureTests.cs:480](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/ArchitectureTests.cs:480)).

إنصافاً: نصف هذه التثبيتات مقترن بسلوك حي (تجربة WAL الفيزيائية، حراس PITR المنفذة فعلياً، مسح اشتراك بفحص حي)، والتثبيت النصي الواعي بفجوة (`pitr_probe/default simulationOnly` في Wave8) مقصود وصادق. الخطر إحصائي عند كتابة تقارير القبول: لا تُحسب اختبارات التثبيت النصي دليلَ سلوك. توصية: وسم كل مجموعة (سلوكية/تثبيت/نقية) في تقرير المنسق النهائي، وتحويل ما أمكن إلى سلوك.

### F6 — متوسطة (حوكمة): عتبات T02 وO06 مختبرية، ليست قبولاً

- T02 ([TenantAuthTests.cs:253](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/TenantAuthTests.cs:189) الأسطر 253-258) يفرض انتشار وسيط ≤10% وp95 ≤15% — قيم «معتمدة للتجربة فقط» ([decisions-before-05.md:26](/D:/Projects/dotnetschool/.scratch/multi-school/decisions-before-05.md:26))؛ D08 مفتوح فلا يصح تسمية خضار T02 قبولاً أمنياً. صيغة الانتشار النسبي من الأدنى تعني أيضاً أن ثلاث حالات بطيئة متساوية تمر — مقصود للتماثل، لكنه لا يقيس زمناً مطلقاً.
- O06 أسمى حدوده «lab bound» صدقاً ([Batch11O06LoadHarness.cs:76](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06LoadHarness.cs:76): ‏4000/5000/3000ms) وD03 مفتوح؛ أرقام الموجة 9 (Budget5 p95‏ 2846ms إلخ) قياسات مختبر على جهاز واحد، لا حكم D03 — كما قالت المراجعة نفسها. الخطر الوحيد المتبقي: إعادة تسميتها لاحقاً في ملخصات أعلى. قائمة القبول المرفقة تمنع ذلك صراحة.

### F7 — منخفضة (جودة/توثيق): تاريخ مراجعة الاستثناءات المعمارية مضلل للمواقع الجديدة

كل استثناءات [ArchitectureTests.cs](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/ArchitectureTests.cs) تُطبع من ثابت واحد: «before batch 05, no later than 2027-03-31» (:29)، بما فيها إضافات الموجة 10 (:99-201) التي وُلدت بعد الدفعة 05 بمراحل. «قبل الدفعة 05» ماضٍ مستحيل لهذه المواقع، والاختبار لا يتحقق من تاريخ أصلاً. فحصت عينة من الاستثناءات الجديدة ([SubscriptionWriteGate.cs:101](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:101) كتالوج get-only؛ [CandidateMultiSchoolComposition.cs:115](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs:115) مصفوفة خاصة للقراءة فقط) فلم أجد حالة مدرسية مشتركة. المطلوب توثيقي: تاريخ مراجعة حقيقي لكل موقع أو على الأقل للمجموعة المضافة. **باتش مقترح:** `proposed-patches/06-architecture-reviewpoint-wording.patch` (سطر واحد، يزيل الادعاء الماضي المستحيل ويبقي أجل 2027 كحد أقصى).

### F8 — منخفضة (تغطية): مسح تغطية سياسة الاشتراك محصور بـ`Endpoints/*.cs`

[Batch15SubscriptionWriteCoverageTests.cs:60](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch15SubscriptionWriteCoverageTests.cs:60) يمسح ملفات الطبقة العليا فقط بأنماط `Map(Post|Put|Delete|Patch)`. نقاط كتابة Tenancy الجديدة (لوحة المنصة/الدعم) خارج المسح؛ لكن الوسيط يغلق مجهول `/api/v1` صراحة ([SubscriptionWritePolicy.cs:549](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:549) `UnknownWritePath`) والاستبعادات الصريحة تغطي `/api/v1/platform` و`/api/v1/auth/invitations` (:286-290). النقص إذن «كسر صامت عند التمكين» لا تسرب اشتراك: قبل أي تمكين، يُستحسن جرد صريح لنقاط Tenancy في المسح أو في قائمة استبعاد بمالك.

### F9 — إيجابي موثق (لا يُحتسب نجاحاً مني): تقوية W-1/W-2/G-1 في شجرة الموجة 10

وجدت في اللقطة الحالية، أثناء عملي، أن منسق الموجة 10 قوّى الموضعين الأعلى خطورة من تدقيق سلفه:

- [Neon05SelectedDestinationContractTests.cs:239](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/Neon05SelectedDestinationContractTests.cs:239): `422 + CORRECTION_TOKEN_INVALID` بديل «ليس 403» (W-1 مغلق نصياً).
- [Wave9IntegrationVerificationTests.cs:149](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9Integration/Wave9IntegrationVerificationTests.cs:149): قبل تفعيل B ‏`503/TENANT_NOT_ACTIVE` دقيق (بوابة التوجيه قبل إثبات الجلسة)، وبعد التفعيل جلسة A الأجنبية `401` دقيق ([Wave10ReadinessRegressionTests.cs:227](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10ReadinessRegressionTests.cs:227)) — حسم G-1 تعاقدياً موثق في تعليقات الاختبارين، وهو منسجم مع ترتيب المواصفة 1.2.

أصنّف هذا «مُصلحاً في الشجرة، بانتظار تشغيلات الموجة 10 النهائية» — لم أشغّله، والموجة 10 ما تزال running عند قراءتي للمحادثة.

### ملاحظات أصغر مؤكدة

- **أخطار التخطي الصامت محلياً:** غياب متغيري البيئة دون `PENCIL2_REQUIRE_POSTGRES_TESTS=1` يجعل كل اختبارات PG «ناجحة» بالتخطي ([MultiSchoolFixture.cs:769](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/MultiSchoolFixture.cs:769)). أي تقرير قبول محلي لا يذكر المتغير وعدادات TRX (صفر `NotExecuted`) غير مقبول — مضمن في القائمة المرفقة. (استثناء مقصود موثق: `LocalOfficeSustainedLoadTests` خارج نطاق تعدد المؤسسات.)
- **عدّادات البوابة أعمق من الأسماء:** كما في F2، `verify_required_tests.py` يرفض TRX بأي تخطٍّ/فشل ([verify_required_tests.py:195](/D:/Projects/dotnetschool/.github/scripts/verify_required_tests.py:195)) — نقطة قوة يجب عدم إضعافها عند إضافة أسماء الموجتين 9/10.
- لم أجد `TODO/FIXME/NotImplemented` في `Pencil2.Server/Tenancy`، والتقاطات `catch (Exception)` هناك تحوّل إلى رموز مغلقة بحسب النمط الظاهر (تحققت من مواضع المصادقة والتقدم)، لا ابتلاع صامت. هذه ملاحظة ساكنة محدودة النطاق لا شهادة شاملة.

## 3) الاختبارات/التصحيحات الجاهزة للدمج لاحقاً (مسودات في مجلدي، لم تُطبَّق ولم تُشغَّل)

في [proposed-patches/](/D:/Projects/dotnetschool/.scratch/multi-school/wave-11/agent-8/proposed-patches/) مع فهرس [README.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-11/agent-8/proposed-patches/README.ar.md):

1. `01-wave4auth-t07-loser-exact.patch` — تثبيت `422/LAST_DIRECTEUR` للخاسر و`401` لجلسة المحذوف (W-3).
2. `02-wave3-t06t07-loser-exact.patch` — نفسه لنسخة Wave3 (W-4).
3. `03-tenantauth-t07-loser-exact.patch` — قراءة جسم الخاسر الخام وتثبيت `422/LAST_DIRECTEUR` (W-5).
4. `04-concurrent-change-password-exact.patch` — فائز/خاسر دخول دقيقان + محاولة خاسرة برمز-لكل-حالة `{400 REFERENCE_INVALID, 401 INVALID_CREDENTIALS}` لنسختي TenantAuth وWave4Auth (W-6)، مع تنبيه: أي ظهور `409` يجب تحقيق سببه لا قبوله.
5. `05a-ci-lab-exclusions.patch` — استبعاد اسمي في workflow لاختبار WAL الفيزيائي وحراس PITR الأربعة + تثبيتهما في نظرية `CiExcludes…` (F1).
6. `05b-required-gate-wave9-wave10.patch` — إضافة أسماء دورات Wave9/Wave10 الخمس عشرة إلى `DEFAULT_REQUIRED_TESTS` (F2)؛ على المنسق التحقق حرفياً من TRX النهائي.
7. `06-architecture-reviewpoint-wording.patch` — تصحيح صياغة تاريخ المراجعة (F7).

كل باتش بصيغة diff موحدة ضد اللقطة الحالية؛ عند التطبيق بعد الموجة 10 يجب التحقق أن الأسطر ما زالت مطابقة، ثم التشغيل على مختبر جديد بمتغير REQUIRED=1 قبل أي ادعاء نجاح.

## 4) معايير القبول الصارمة المقترحة

القائمة القابلة للتنفيذ في [acceptance-criteria-checklist.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-11/agent-8/acceptance-criteria-checklist.ar.md): لكل بند دليل مطلوب حرفي (حالة HTTP + رمز خطأ + قراءة عكسية للحالة المقروءة؛ عدادات TRX بصفر تخطٍّ؛ تشغيل T02 منفرداً؛ WAL منفرداً؛ O06 أخيراً وحده؛ ربط بلقطة مرشحة). **كل البنود غير موقعة وغير معتمدة** — صيغت لتُستخدم، لا لتُمنح.

## 5) ما يتطلب قراراً بشرياً (لا أمنحه ولا أفترضه)

- **D01–D08 كلها مفتوحة** بلا توقيع أو تاريخ اعتماد مثبت؛ خصوصاً: D03 (أهداف الفقد/الاسترجاع/الصيانة وإغلاق الاشتراك — عتبات O06 وWAL الحالية مختبرية)، D04 (حد أدنى للعميل ‏0.3.0 أرضية اصطناعية لا اعتماد)، D08 (عتبتا T02 ‏10%/15% «للتجربة فقط»، إخفاء فشل التوجيه S1، عتبات حارس المصدر، سياسة الدعم المؤقت)، D02 (مسؤول حماية المعطيات وCNDP والبيانات الصحية ورقم التعريف)، D05/D06 (قناة تسليم كلمة المرور المؤقتة والبريد المعطل)، D07 (قائد الحادث والإخطار؛ تمرينا O11 البشريان P12A-05/P12A-06 لم يُنفَّذا بشرياً).
- **عقد رفض الجلسة المتقاطعة** (G-1): حسمه المنسق اختبارياً (503 قبل التفعيل/401 بعده)؛ تثبيته تعاقد رسمي قرار مالك مصادقة.
- **CI للمختبرات:** استبعاد اسمي مثبَّت (باتش 05a) أم توفير مختبر PG19/pwsh في CI؟ قرار منسق/مالك إصدار — وبعده تشغيل CI فعلي (مستحيل الآن بلا دفع، وهو ممنوع عليّ).
- **حزمة الأدلة:** لقطة مرشحة ثابتة مرتبطة ببصمات TRX محفوظة وقابلة للتدقيق (F4)؛ وتركيبة الإنتاج متعددة المؤسسات (Program.cs أحادي اليوم)، مزود MFA إنتاجي، مصرف تدقيق دائم مسجل في المضيف، بذر عقود الاشتراك وجدولة الحالات قبل التمكين، وجهة تسليم التصدير ونطاق SoD للتصدير الكامل (وكيل 6 موجة 10)، نقطة HTTP للدعم — كلها قرارات ملكية موثقة سلفاً وبقيت مفتوحة.
- **تشغيل WAL:** تحويل `pitr-restore.ps1` من مختبر اصطناعي إلى runbook إنتاجي (تخزين خارجي داخل المغرب، تدوير، تنبيهات، إبطال جلسات آلي، استخراج مدرسة واحدة، بناء الأدوار على عنقود فارغ O08) قرار D03/D07/D08 — الأرقام الحالية قياسات لا اعتماد.

## 6) تنبيه خادم إلزامي (AGENTS.md) وحالة الملفات

- **لم أعدّل أي ملف إنتاج أو اختبار قائم**؛ كتاباتي محصورة في [agent-8/](/D:/Projects/dotnetschool/.scratch/multi-school/wave-11/agent-8/) (هذا التقرير وقائمة القبول والباتشات المسودة وفهرس الأدلة). لذلك لم يُعد بناء `Pencil2.App` بسببي — وبالمقابل التزمت بمنع البناء في هذه المرحلة المتزامنة كما أمر المنسق.
- ملفات خادم/مشتركة في الشجرة تتغير بفعل الموجة 10 (وهي ما تزال عاملة). **لتسري في الإنتاج يجب على المنسق/المالك إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق** — لم يحدث أي نشر مني، ولن أطلبه هنا كإجراء بل كتنبيه كما يفرض AGENTS.md. وإن عُدِّل لاحقاً أي ملف في `Pencil2.App`/`Pencil2.UI` يلزم إعادة بناء [Pencil2.App.csproj](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj) القانوني.
- بقي وضع المكتب كما هو (`ServerPilot.Enabled=true`، لم ألمس أي `appsettings.json`)، والميزتان 14/15 معطلتان افتراضياً في اللقطة المقروءة. لم يُستخدم أي git كاتب ولا فرع بُدِّل ولا stash/cleanup. لم أفتح مختبر PG جديد (احتراماً للموجة 10 العاملة)؛ الثنائيات الموصوفة لم تُمَس.

## 7) خلاصة مضغوطة للمنسق

| الأولوية | البند | الحالة عند اللقطة | الإجراء |
|---|---|---|---|
| عالية | F1: WAL/PITR في CI | غير مستبعدة ولا مثبَّتة بالاسم | باتش 05a + قرار CI |
| عالية | F4: ربط الأدلة بلقطة مرشحة | بصمات في TEMP، شجرة غير ملتزمة | حزمة أدلة منسق واحدة |
| متوسطة-عالية | F2: أسماء Wave9/10 في البوابة | غائبة | باتش 05b |
| متوسطة-عالية | F3: خاسرو السباقات W-3..W-6 | أسباب غير مثبتة | باتشات 01-04 |
| متوسطة | F5/F6: تثبيتات نصية وعتبات مختبرية | صادقة التسمية غالباً | وسم طبقات الأدلة؛ لا إعادة تسمية |
| منخفضة | F7/F8: تاريخ مراجعة، نطاق مسح الاشتراك | صياغة/تغطية | باتش 06 + جرد قبل التمكين |
| مُصلح نصياً | W-1/W-2/G-1 | دقيق الحالة+الرمز في الشجرة | إعادة إثبات بتشغيل الموجة 10 النهائي |

لا اعتماد D01–D08، لا توقيع مراجع، الدفعة 13 مغلقة، وكل أرقام النجاح المنقولة موصوفة بمصادرها لا بمقياسي.
