# باتشات مقترحة (مسودات — لم تُطبَّق ولم تُشغَّل)

كل ملف هنا diff موحدة ضد لقطة الشجرة أثناء مراجعة هذا المسار (الموجة 10 ما تزال عاملة، فالأسطر قد تنزاح). طريقة الدمج المقترحة للمنسق بعد تسليم الموجة 10:

1. تحقق أن مواضع السياق ما زالت مطابقة (`git apply --check` أو تطبيق يدوي بالبحث عن النص).
2. طبّق الباتشات 01–04 و06 أولاً (اختبارات/توثيق فقط)، ثم 05a/05b (CI).
3. أشعل مختبر PostgreSQL 19 جديداً خاصاً بالدمج (`PENCIL2_REQUIRE_POSTGRES_TESTS=1`، تسلسلي `-p:XunitMaxParallelThreads=1`)، وشغّل المجموعات المتأثرة فقط، وبعدها مجموعات الجاهزية الكاملة أخيراً (WAL منفرداً، O06 وحده أخيراً).
4. أي اختلاف عن التوقعات الدقيقة في الباتشات (خصوصاً 04) يُحقَّق سببه ولا يُرخَّص بصمت.

| الباتش | الملف المستهدف | الغرض | مرجع التقرير |
|---|---|---|---|
| `01-wave4auth-t07-loser-exact.patch` | `dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave4Auth.cs` | خاسر سباق آخر مديرين: `422/LAST_DIRECTEUR`؛ جلسة المحذوف `401` | F3/W-3 |
| `02-wave3-t06t07-loser-exact.patch` | `.../MultiSchool/HostTests.Wave3.cs` | نفسه لنسخة Wave3 | F3/W-4 |
| `03-tenantauth-t07-loser-exact.patch` | `.../MultiSchool/TenantAuthTests.cs` | قراءة جسم الخاسر وتثبيت `422/LAST_DIRECTEUR` (T07 خام) | F3/W-5 |
| `04-concurrent-change-password-exact.patch` | `TenantAuthTests.cs` + `HostTests.Wave4Auth.cs` | سباق تغيير كلمة المرور: دخول خاسر `401` صريح + محاولة خاسرة برمز-لكل-حالة | F3/W-6 |
| `05a-ci-lab-exclusions.patch` | `.github/workflows/dotnet.yml` + `Wave8RecoveryStaticTests.cs` | استبعاد اسمي لاختبار WAL الفيزيائي وحراس PITR الأربعة + تثبيت متبادل | F1 |
| `05b-required-gate-wave9-wave10.patch` | `.github/scripts/verify_required_tests.py` | تثبيت أسماء دورات Wave9/Wave10 الخمس عشرة في `DEFAULT_REQUIRED_TESTS` | F2 |
| `06-architecture-reviewpoint-wording.patch` | `.../MultiSchool/ArchitectureTests.cs` | إزالة «قبل الدفعة 05» المستحيل زمنياً عن استثناءات الموجة 10 | F7 |

تنبيهات خاصة:

- باتش 04: يفترض تشابكين مشروعين فقط لخاسر محاولة التغيير (`400/PASSWORD_CHANGE_REFERENCE_INVALID` أو `401/INVALID_CREDENTIALS`) بحسب [AuthEndpoints.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs) الأسطر 205 و359. إن ظهر `423 LOCKED_OUT` أو `409` في تشغيل الدمج فهذا اكتشاف يحتاج تحقيقاً (عدّاد قفل/تزامن EF) لا توسيعاً صامتاً لمجموعة السماح.
- باتش 05a: أسماء الطرق المستبعدة قصيرة نسبياً؛ تحقق قبل الدمج أنها لا تصطدم بأسماء طرق أخرى داخل مرشح `~Pencil2.Server.Tests.MultiSchool` (بحث `FullyQualifiedName!~<Method>` يطابق جزئياً).
- باتش 05b: الأسماء منقولة حرفياً من تعريفات الأصناف في اللقطة (Wave9Integration ‏namespace `...MultiSchool.Wave9Integration`؛ Wave10 ‏namespace `...MultiSchool.Wave10`). قبل الدمج طابِقها مع TRX النهائي للموجة 10؛ أي اسم مختلف سيُفشل البوابة عمداً (fail-closed) حتى يُصحَّح.
- لا يشمل أي باتش تغيير سلوك إنتاجي؛ كلها اختبارات/CI/توثيق. بعد أي دمج خادم لاحق يبقى تنبيه AGENTS.md قائماً على المنسق (إعادة بناء ونشر `Pencil2.Server`) — الباتشات وحدها لا تنشر شيئاً.
