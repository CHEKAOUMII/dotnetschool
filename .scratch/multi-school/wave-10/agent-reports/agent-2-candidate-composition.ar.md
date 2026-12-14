# تقرير الوكيل 2 — تركيبة الخادم المرشحة متعددة المؤسسات (الموجة 10، المسار 2)

**14 ديسمبر 2026 · بيانات اصطناعية فقط (`DEMO-A`/`DEMO-B`) · مختبر محلي loopback حصراً · لا اتصال إنتاج ولا نشر ولا أسرار مطبوعة**
**التركيبة المرشحة معطّلة افتراضياً في كل طبقاتها** (مفتاح `CandidateMultiSchool:Enabled` افتراضي `false` وغائب من كل `appsettings.json` مشحون؛ الغياب/`false` = لا تسجيل ولا رسم أي مسار). لم أمنح أي اعتماد لـ D01–D08 ولم أفتح الدفعة 13، وميزتا 14/15 بقيتا معطّلتين افتراضياً. لم أعمل أي كتابة git (لا commit/push/stash/restore/تبديل فرع؛ بقي الفرع `feature/multi-school-wave-2`)، ولم أمسّ `Program.cs` ولا `TenantHosting.cs` ولا `SyntheticSchoolHost.cs` ولا `TenantAuthentication.cs` ولا `RegistrySchema.cs` ولا أي `appsettings.json` ولا سير العمل. بقي `ServerPilot.Enabled=true` ووضع التشغيل اليومي كما هو.

قرأت قبل العمل بالترتيب: `AGENTS.md`، `docs/agents/domain.md`، `GLOSSARY.md`، ADR-0003 وADR-0004، `docs/agents/issue-tracker.md`، الأقسام ذات الصلة في `.scratch/multi-school/spec.md` (المرحلتان 1 و2 وتسلسل التحقق T01/T17/T18/T20)، `wave-1/decision.md`، `wave-9/final-review-2026-12-14.ar.md` و`wave-9/results.json`، وتقريرَي الموجة 9 `agent-8-integration-verification.ar.md` (خصوصاً P1-3 وP1-4 وما يتصل ببرنامج الإقلاع) و`agent-1-server-firstsetup-progress.ar.md` (تسجيل المسارات)، ثم الكود الحالي في نطاقي: `TenantHosting.cs` و`SyntheticSchoolHost.cs` و`TenantAuthentication.cs` و`TenantRouter.cs` و`FirstSetupProgressEndpoints.cs` قراءةً فقط لتصميم إعادة استعمال لا تكرار.

## الملفات المعدّلة/الجديدة (ملكيتي حصراً — 3 ملفات جديدة + هذا التقرير، صفر تعديل على ملفات قائمة)

| الملف | ما فيه |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs` (جديد) | مفتاح المرشح وخياراته، المدقق الخالي من الأسرار، فحص السجل الحي، ومنشئ المضيف المرشح الذي يعيد استعمال `SyntheticSchoolHost` ويرسم مسارَي الدعوات/التقدم فوقه |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10CandidateCompositionTests.cs` (جديد، 13 حالة: 9 نقية + 4 حية) | بوابات الإعداد النقية + إقلاع فارغ/بوابات نسخة ورمز/تعليق/فصل جاهزية على PostgreSQL 19 حقيقي |
| `deploy/postgresql/candidate/appsettings.candidate.example.json` (جديد) | قالب مثال فقط بمراجع نائبة، كل مفاتيحه `false`، موسوم صراحة في `_comment` أنه لا يُنسخ فوق إعدادات اليوم ولا يُفعَّل منه في الإنتاج |
| هذا التقرير | `.scratch/multi-school/wave-10/agent-reports/agent-2-candidate-composition.ar.md` |

## قرار التصميم: إعادة استعمال لا تكرار

`SyntheticSchoolHost.Build` هو التركيبة المرشحة الموجودة أصلاً (TenantHosting + TenantAuthentication + أكاديميات + موارد + صحة + لوحة)، لكنه (أ) محروس ببيئة `Testing`، و(ب) لا يرسم `MapInvitationEndpoints`/`MapFirstSetupProgressEndpoints` (فجوة P1-4 في تقرير وكيل 8 بالموجة 9). منشئي المرشح لا يكرر أياً من ذلك: يتحقق أولاً، ثم يفوّض إلى `SyntheticSchoolHost.Build` كما هو، ثم يرسم مسارَي feature-14 فوق المضيف المبني (تسجيل الخدمات قبل `Build` الداخلي، الرسم بعده). النتيجة: مسارات الدعوات/التقدم موجودة في التركيبة المرشحة لكنها مغلقة الفشل (503) ما لم يسجّل المنسّق منفذ تفعيل حياً — الرسم لا يخلق حسابات ولا يفعّل شيئاً.

حارس البيئة مقصود في الموجة 10: بما أن المنشئ يفوّض إلى مضيف يشترط `Testing`، فالتركيبة المرشحة لا تستطيع الإقلاع في بيئة إنتاج حتى لو ضُبط المفتاح خطأً. رفع هذا الحارس قرار منسّق/مشغّل (D08) يتطلب تعديل الملف المشترك، وليس قلب مفتاح إعداد.

## ما نفّذته فعلاً (برمجياً، داخل ملفاتي)

1. **المفتاح المعطّل افتراضياً:** `CandidateMultiSchoolOptions` بقسم `CandidateMultiSchool` و`Enabled=false` افتراضياً. `IsEnabled` يعيد `true` فقط عند `Enabled=true` صراحة؛ الغياب أو `false` أو أي قيمة أخرى لا تفعّل. عند التعطيل يعيد `BuildCandidateHostAsync` قيمة `null` ولا يسجّل شيئاً في `IServiceCollection` (مثبت بحقيقة نقية تقارن عدد الواصفات قبل/بعد).
2. **التحقق دون طباعة أسرار** (`Validate` يعيد قضايا برموز ثابتة ورسائل لا تُصدّي أي قيمة مضبوطة):
   - `CANDIDATE_REGISTRY_CONNECTION_MISSING` — غياب اتصال قارئ السجل (يُمرَّر من المضيف من مخزن أسراره/بيئته، لا من ملف إعداد، ولا يُسجَّل).
   - `CANDIDATE_CREDENTIAL_RESOLVER_MISSING` — غياب محلّل الاعتماد المطلوب؛ بلا محلّل لا تُحلّ مراجع `CredentialRef` المخزنة في السجل. المنشئ لا يخترع محللاً إنتاجياً.
   - `CANDIDATE_STORAGE_ROOT_MISSING` — غياب جذر تخزين المستأجرين.
   - `CANDIDATE_ENVIRONMENT_NOT_TESTING` — البيئة ليست `Testing`.
   - `CANDIDATE_MIN_CLIENT_VERSION_INVALID` / `CANDIDATE_MIN_CLIENT_VERSION_TOO_LOW` — الحد الأدنى المضبوط (من قسم المرشح أو `Server:MinClientVersion`) غير قابل للتحليل أو أدنى من أرضية المستأجر الاصطناعية `0.3.0` (`Pencil2HttpHeaders.SyntheticTenantVersion`)، التي تفرضها خطوة مصادقة المستأجر أصلاً بـ426.
   - `CANDIDATE_FALLBACK_SELECTION_FORBIDDEN` — أي مفتاح إعداد في أي قسم يحمل اختياراً احتياطياً (`fallback`، `firstschool`، `lastschool`، `lastused`، `DefaultSchoolCode/Tenant...`) بقيمة: يُرفض كاملاً، فالمدرسة تُختار فقط بترويسة رمز الدخول لكل طلب. الرسالة تذكر اسم المفتاح فقط ولا تُصدّي قيمته (مثبت باختبار بعدم ظهور القيمة).
   - `CANDIDATE_INLINE_SECRET_FORBIDDEN` — أي مفتاح تحت قسم المرشح يحمل مادة سرية مضمنة (password/secret/connectionstring/token/apikey/privatekey): القسم سياسة فقط، والاعتماديات تُحل من `CredentialRef` عبر مخزن الأسرار. الرسالة لا تُصدّي القيمة (مثبت باختبار).
3. **فحص السجل الحي عند الإقلاع** (`ValidateRegistryAsync`): يقرأ عرض `registry.routing` حصراً (عقد دور القارئ الأقل امتيازاً — لا يلمس جدول `tenants`): العرض قابل للقراءة (نفس مسبار `/readyz`، فالسجل الصحيح الفارغ يجتاز) ولا صف يحمل مرجع اعتماد فارغاً. لا يحلّ أي اعتماد مدرسي عند الإقلاع، فتعطل مدرسة واحدة لا يحجب إقلاع المنصة. الأخطاء تُبلَّغ برموز فقط (`CANDIDATE_REGISTRY_UNREACHABLE`/`_SCHEMA_MISSING`/`_ACCESS_DENIED`) دون نص استثناء السائق الذي قد يسمّي مضيفاً أو قاعدة.
4. **الإقلاع المرشح** (`BuildCandidateHostAsync`): تعطيل ⇒ `null` بلا أي تسجيل. تمكين ⇒ تحقق إعدادات + فحص سجل حي أولاً (أي قضية ⇒ `InvalidOperationException` تحمل الرموز فقط، قبل أي تسجيل)، ثم ضبط `Server:MinClientVersion` عند توفر سياسة صريحة في قسم المرشح، ثم تسجيل خدمتي الدعوات/التقدم من قسميهما المعتادين (نفس نمط `Program.cs` الحالي)، ثم تفويض البناء الكامل إلى `SyntheticSchoolHost.Build`، ثم رسم `MapInvitationEndpoints` و`MapFirstSetupProgressEndpoints` (كلاهما لا يرسم شيئاً ما لم تُفعَّل أقسامهما، ويرد 503 مغلقاً بلا منفذ حي).
5. **قالب المثال:** `appsettings.candidate.example.json` بكل المفاتيح `false` (المرشح، Tenancy، الدعوات، التقدم)، بلا أي اسم خاصية سرية ولا أي قيمة اتصال، وبوسم `_comment` صريح يمنع نسخه فوق إعدادات اليوم أو التطبيق من الإنتاج.

## ما أثبتّه الاختبارات الحية فعلياً (HTTP حقيقي على مختبر مؤقت)

1. **سجل فارغ صحيح:** إقلاع بمضيف مرشح وسجل مهاجر خالٍ من أي مستأجر رغم وجود قاعدتَي مدرسة مهاجرَتين كاملتين: `/healthz` و`/readyz` يردّان 200، الدخول برمز غير مسجّل يرد 401 موحّداً، و`/auth/me` يرد 404 `TENANT_NOT_FOUND`، وعدّاد حلّ الاعتماديات يبقى **صفراً** في الحالات كلها (لا احتياطي لمدرسة أولى/قاعدة إعدادات قديمة)، ومسار الدعوات يرد 503 `INVITATION_UNAVAILABLE` مغلقاً بصفر استدعاءات اعتماد.
2. **بوابات النسخة والرمز قبل أي اتصال مدرسي:** عميل `0.2.0` ⇒ 426 `APP_VERSION_OUTDATED`؛ بلا ترويسة نسخة ⇒ 426 `APP_VERSION_REQUIRED`؛ نسخة مشوهة ⇒ 426 `APP_VERSION_INVALID`؛ بلا رمز مدرسة ⇒ 400 `SCHOOL_CODE_REQUIRED`؛ رمز مشوه ⇒ 400 `SCHOOL_CODE_INVALID`؛ رمز مجهول سليم الصيغة ⇒ 401 موحّد — وكلها بعدّاد اعتماديات صفري. الضابط الإيجابي: طلب سليم كامل ⇒ 200 وجلسة وهوية مدرسة صحيحة وعدّاد ≥1.
3. **إبطال التعليق بجيل الوصول:** جلستا أ وب حيّتان؛ تعليق أ (حالة + جيل +1 ومراجعة +1 في السجل): دخول جديد لأ ⇒ 401 موحّد، جلسة أ القديمة على `/auth/me` ⇒ 503 `TENANT_NOT_ACTIVE`، وب تستمر 200 طوال الوقت بلا أي تغيّر في جيلها/مراجعتها؛ إعادة تفعيل أ (جيل +1 ثانية): جلسة أ القديمة ⇒ **401**، دخول جديد ⇒ 200 بهوية أ، وب سليمة في النهاية.
4. **فصل جاهزية المنصة عن تعطل مدرسة:** بعد كسر وجهة ب فقط في السجل: `/healthz` و`/readyz` يبقيان 200، ب ترد 503 `TENANT_DESTINATION_UNVERIFIED` على الدخول والجلسة، وأ تعمل (جلسة قائمة ودخول جديد)؛ استعادة وجهة ب تخدمها بدخول جديد وتبقي جلستها ما قبل الكسر ميتة 401 (سياج التدوير).

## الاختبارات: الأوامر والنتائج الصادقة

المختبر: ثنائيات `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin` تحققت أولاً (`postgres 19.0`/`initdb 19.0`)، ثم مختبر خاص بي `%TEMP%\pencil2-wave10-track2-candidate-34283384c032` على `127.0.0.1:62904` بمصادقة SCRAM-SHA-256. كل التشغيلات الحية بـ `PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`-p:XunitMaxParallelThreads=1` وبمسار آثار معزول `%TEMP%\opencode\wave10-agent2-artifacts` (اضطررت للمعزول لأن testhost وكيل متوازٍ قفل ملفات تخطيط المستودع؛ لم ألمس عمليته).

| التشغيل | الأمر/المرشح | النتيجة الحقيقية |
|---|---|---|
| بناء الخادم واختباراته | `dotnet build Pencil2.Server.Tests.csproj` | نجح 0/0 بعد إصلاحاتي في ملفيّ (انظر أدناه) |
| W10-1 (أول، آثار معزولة) | `dotnet test --filter FullyQualifiedName~Wave10CandidateCompositionTests -p:XunitMaxParallelThreads=1` + TRX `%TEMP%\opencode\wave10-agent2-run1.trx` (SHA-256 ‏`1DCCEEBB…0`) | **9 ناجحة، 4 فاشلة** (1m09s) — الحية الأربع بـ`CANDIDATE_REGISTRY_ACCESS_DENIED`: فحصي الحي قرأ جدول `registry.tenants` الذي لا يملك دور القارئ صلاحية عليه (ممنوح على العرض `registry.routing` فقط). أصلحت الفحص ليقرأ العرض حصراً؛ الفشل موثّق لا مخفي |
| W10-2 (وسيط بلا بناء، على ثنائيات W10-1 بعد إصلاح الفحص) | نفسه بـ `--no-build` + TRX `wave10-agent2-run2-nobuild.trx` | **12 ناجحة، 1 فاشلة** (1m17s) — الفاشلة توقّعي أنا: توقعت مسار الدعوات 503 فجاء 404 لأن `MapInvitationEndpoints` لا يرسم أصلاً ما لم يُفعَّل قسم `Invitations`. المضيف الاختباري صار يضبط `Invitations:Enabled=true` (إعداد اختبار فقط، بلا منفذ حي فيبقى الرد 503 مغلقاً) |
| W10-3 (نهائي، بناء+اختبار كاملان على الشجرة النهائية) | نفسه + TRX `%TEMP%\opencode\wave10-agent2-final.trx` (SHA-256 ‏`988FA585…6204`) | **13/13 ناجحة، صفر فشل**، الخروج 0 (1m38s) |
| مجاور | `--filter FullyQualifiedName~Wave9DefaultOffPolicyTests` بلا بناء على الثنائية النهائية | **3/3** (30ms) — بقاء ثوابت التعطيل الافتراضي القائمة سليمة مع ملفاتي الجديدة |

أخطاء عابرة موثّقة: (أ) محاولة أولى في تخطيط المستودع فشلت قبل الاختبارات أصلاً بقفل `xunit.abstractions.dll` من testhost وكيل متوازٍ (MSB3027) — عالجتها بمسار آثار معزول خاص بي دون لمس عمليته؛ (ب) كسرا بناء مؤقتان في ملفات وكلاء متوازين (`ExportPackageManifestIsolated.cs`/`DurableSupportAccessAuditSink.cs` ثم `Wave10FirstSetupProgressAuthTests.cs`) زالا بإصلاح أصحابهما؛ (ج) ملف المنسّق المشترك `TenantHosting.cs` بقي في منتصف دمج الموجة 10 بنقص `using NpgsqlTypes` نحو 15 دقيقة عبر ثلاث محاولات بناء متباعدة — انتظرت إصلاح صاحبه دون لمسه، ثم خضّر البناء 0/0 وجرت W10-3 النهائية على الشجرة المدموجة. صفر من هذه الأعطال في ملفات ملكيتي بعد إصلاحيّ الموثّقين أعلاه (فحص العرض + إعداد الدعوات الاختباري)، وكلاهما داخل ملفاتي حصراً.

## وصلة الربط المطلوبة من المنسّق (ملفات مشتركة — لم أحرّرها)

في `dotnet/src/Pencil2.Server/Program.cs`، الصق الكتلة التالية **مباشرة بعد** `WebApplicationBuilder builder = WebApplication.CreateBuilder(args);` وسطرَي تسجيل Serilog القائمين، **وقبل** أي تسجيل أحادي المدرسة (لأن `TenantHosting` نفسها تنص أن التركيبة متعددة المؤسسات لا تُركَّب بجانب قاعدة الإقلاع الأحادية):

```csharp
// Wave-10 candidate multi-school composition (track 2, DISABLED BY DEFAULT):
// absent/false CandidateMultiSchool:Enabled registers and maps nothing, so
// the single-school composition below is unchanged. When explicitly enabled
// (synthetic lab only in wave 10; the delegated synthetic host requires the
// Testing environment) the candidate host is built instead and this process
// runs it. Production enablement additionally needs a real
// ITenantCredentialResolver and lifting the synthetic host's Testing guard
// (coordinator/operator decision, pending D08) -- neither is done here.
if (CandidateMultiSchoolComposition.IsEnabled(builder.Configuration))
{
    var candidateRuntime = new CandidateMultiSchoolRuntime(
        Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_REGISTRY_READER_CS") ?? string.Empty,
        credentials: null /* TODO(coordinator/D08): register the production ITenantCredentialResolver here */,
        storageRoot: Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_STORAGE_ROOT") ?? string.Empty);
    WebApplication? candidateApp = await CandidateMultiSchoolComposition.BuildCandidateHostAsync(builder, candidateRuntime);
    if (candidateApp is not null)
    {
        await candidateApp.RunAsync();
        return;
    }
}
```

ملاحظات ربط دقيقة لمعرفة المنسّق: (1) `return;` في نهاية الكتلة ينهي بيانات المستوى الأعلى بعد انتهاء تشغيل المرشح؛ بدون المنفذ الحي يبقى `credentials: null` فيُرفض التمكين برمز `CANDIDATE_CREDENTIAL_RESOLVER_MISSING` قبل أي تسجيل — مقصود وفاشل مغلقاً. (2) لا تضف مفتاح `CandidateMultiSchool` إلى أي `appsettings.json` مشحون؛ يُضبط تشغيلياً/بيئياً فقط عند قرار بشري. (3) منفذ تفعيل الدعوات الحي (`IInvitationActivationPort` + محلل وجهة الدعوات + موفر شهادة فراغ القاعدة) يبقى تسجيله على المنسّق كما في P1-3؛ مساراته المرشحة مرسومة وجاهزة لاستقباله. (4) أسماء الاختبارات غير مدرجة في بوابات CI بعد (نفس ملاحظة P2-12 للموجة 9) — إضافة `Wave10CandidateCompositionTests` لقوائم `.github/workflows/dotnet.yml` و`verify_required_tests.py` عمل منسّق.

## ما بقي صراحة كقرار بشري (لم أمنحه ولا أفترضه)

- **D01–D08 كلها مفتوحة**؛ الدفعة 13 لم تُفتح؛ لا اعتماد ولا توقيع مراجع. أخضر مختبري قياس لا حكم D03.
- **محلّل اعتماد إنتاجي حقيقي:** المنشئ يتحقق من وجود `ITenantCredentialResolver` ولا يركّب واحداً. بناء محلل مخزن أسرار إنتاجي (قراءة `CredentialRef`/`credential_version` من السجل، تدوير، حظر قديم) قرار مالك/مشغّل مع D08.
- **موفّر شهادة فراغ إنتاجي:** `schoolDatabaseVerifiedEmptyProvider` يبقى `null` في توصيل الدعوات (استئناف فقط) كما وثّق P1-3؛ إنشاء مدير أول جديد على قاعدة مدعاة الفراغ يحتاج موفر إثبات من سياق التجهيز — قرار بشري.
- **رفع حارس بيئة `Testing`:** التركيبة المرشحة اليوم مختبرية قسراً عبر `SyntheticSchoolHost`؛ الانتقال بها إلى بيئة إنتاج مرشحة قرار تركيبة/D08 يحرّره مالك الملف المشترك.
- **قيم السياسة:** الحد الأدنى للعميل `0.3.0` أرضية اصطناعية قائمة لا اعتماد D04؛ عتبات حارس المصدر وغياب إخفاء فشل التوجيه (S1) كما في الموجة 9، لا تغيير مني.
- **تنبيه خادم (AGENTS.md):** تغيّرت ملفات `Pencil2.Server` (جديدة فقط مني + دمج منسّق متوازٍ). لتسري أي تغييرات خادم يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق مع نافذة ترحيل. **لم يحدث أي نشر مني**، ولم يُبنَ خرج تطبيق جديد (لا تعديلات App/UI مني)، وبقيت إعدادات اليوم دون أي مفتاح مرشح.

## تأكيد التنظيف

أُوقف مختبري وحده في النهاية بعد التحقق من هوية العملية: `postmaster.pid` سجّل pid ‏**9984** ومسار بيانات داخل مختبري (`…\pencil2-wave10-track2-candidate-34283384c032\data`) والتنفيذي هو ثنائية `postgres.exe` الموصوفة بعينها؛ أُوقف بـ`pg_ctl -m fast` (تأكد خروج العملية)، ثم حُذف مجلد المختبر وحده كاملاً (شمل كلمة المرور المؤقتة التي وُلّدت داخله) وتحققت أن الثنائيات الموصوفة سليمة بعد التنظيف (`postgres (PostgreSQL) 19.0`). لم أوقف أي عملية PostgreSQL أخرى لوكلاء متوازين ولم أحذف تثبيت الثنائيات. ملفات TRX ومسار الآثار المعزولة خارج المختبر في `%TEMP%\opencode\` (بصماتها أعلاه) ولا تحمل أي سر؛ مساعدات التشغيل المؤقتة (`wave10-agent2-*.ps1` في `%TEMP%\opencode`) لا تحمل أسراراً (تقرأ كلمة مرور المختبر من ملفه المحذوف الآن) ويمكن حذفها دون أثر.
