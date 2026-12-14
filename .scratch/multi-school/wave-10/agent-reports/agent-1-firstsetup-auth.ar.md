# تقرير الوكيل 1 — مصادقة تقدّم الإعداد واستئناف أول دخول وعزل المؤسسات (الموجة 10، المسار 1)

**14 ديسمبر 2026 · بيانات اصطناعية فقط (`DEMO-A`/`DEMO-B`) · PostgreSQL 19.0 على loopback بمصادقة SCRAM · لا اتصال إنتاج ولا نشر ولا أسرار مطبوعة**
**الميزتان 14/15 معطّلتان افتراضياً وبقيتا كذلك** (المفتاح الجديد `FirstSetupProgress:SessionBindingEnabled` غائب افتراضياً ويعني «السلوك الحالي حرفياً»؛ `appsettings.json` لم يُمسّ وبقي `ServerPilot.Enabled=true`). لم أمنح أي اعتماد لـ D01–D08 ولم أفتح الدفعة 13؛ رقم الموجة 10 منفصل تماماً عن أرقام الدفعات. لم أعمل أي كتابة git؛ الشجرة غير الملتزمة محفوظة وعملت فوقها. عدّلت ملفات ملكيتي حصراً فقط.

قرأت قبل العمل: `AGENTS.md`، `docs/agents/domain.md`، `GLOSSARY.md`، ADR-0003/0004، `docs/agents/issue-tracker.md`، الأقسام 5.1–5.2 من `.scratch/multi-school/spec.md`، `wave-1/decision.md`، `wave-9/final-review-2026-12-14.ar.md` و`results.json`، وتقريري الموجة 9 `agent-1-server-firstsetup-progress.ar.md` و`agent-2-app-wizard-binding.ar.md`.

## النطاق

استكمال البقايا الصريحة للموجة 9 في مسار تقدم الإعداد الأول: (أ) عميل يرسل رمز الجلسة عند توفرها ويتتبع ETag ثم يرسل If-Match ويعالج 409 بشكل مميز؛ (ب) تحقق خادمي من طبقتين — إثبات التفعيل قبل أول دخول، وجلسة مرتبطة بنفس المؤسسة والحساب بعد الدخول عند تفعيل خيار جديد معطّل افتراضياً — مع بقاء صيغة `tenantId` الاختيارية (by-code) كما حُسمت في الموجة 9؛ (ج) اختبارات رفض وتزامن حقيقية على مختبر حي. تمويه فروق 404/403 وعتبات T02 **لم يُحسما** وبقيا بقايا D08 موثقة (انظر «ما بقي»).

## الملفات المعدّلة/الجديدة (ملكيتي فقط)

| الملف | التغيير |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressEndpoints.cs` | خيار جديد `FirstSetupProgressOptions.SessionBindingEnabled` (افتراضي `false`) + تركيب المخزن: عند غياب مفوّض مسجّل من المضيف وتفعيل الخيار فقط، يُركَّب المفوّض الإنتاجي من `IOpaqueSessionStore` المسجّل إن وجد |
| `dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressStore.cs` | منطق الطبقتين لكل طلب؛ `FirstSetupProgressPrincipal.TenantId` اختياري جديد؛ مفوّض إنتاجي `OpaqueSessionFirstSetupProgressAuthorizer` عبر `IOpaqueSessionStore.ValidateWithoutTouchAsync` |
| `dotnet/src/Pencil2.App/Services/Pilot/FirstSetupProgressHttpStore.cs` | مزوّد رمز جلسة اختياري (`Func<string,string?>` بالرمز المطبّع) يُرسل `X-Session-Token` عند التوفر؛ تتبع مراجعة ETag لكل (tenant,code) (0 بعد GET فارغ) وإرسال `If-Match` على PUT؛ تمييز 409 بالرمز بين عدم التطابق والتعارض |
| `dotnet/src/Pencil2.App/Services/Pilot/PilotFirstSetupGateway.cs` | استثناء عميل مميز جديد `FirstSetupProgressStoreConflictException` (`FIRST_SETUP_PROGRESS_CONFLICT`) |
| `dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs` | معالجة 409 تعارض مميزة: لا تقدّم، التعديلات المحلية تبقى على الشاشة، `HasProgressConflict` + رسالة عربية مميزة، الخطأ يُبلَّغ ولا يُبتلع؛ تُمسح العلامة عند نجاح حفظ/استئناف/`Reset` |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10FirstSetupProgressAuthTests.cs` | **جديد.** 12 حالة حية على PG19 بسيناريو خاص (جلسات حقيقية عبر `DbOpaqueSessionStore` داخل `TenantOperationScope` حقيقي) |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/FirstSetupProgressEndpointContractTests.cs` | حالة نقية واحدة: افتراضيات الخيارات (المعطّل + SessionBinding غائب) |
| `dotnet/tests/Pencil2.App.Tests/Pilot/FirstSetupProgressHttpStoreTests.cs` | المحاكي الخادمي بـETag/If-Match/ترويسة جلسة + 3 اختبارات جديدة (جلسة، تتبع If-Match وتعطيل مميز، حفظ تعديلات ViewModel عند التعارض) |

لم ألمس: `FirstSetupProgressContracts.cs` و`FirstSetupProgressPostgreSqlTests.cs` (لا حاجة لتعديلهما؛ الثاني شُغّل انحداراً كما هو)، ولا أي ملف مشترك للمنسق (`Program.cs`، `TenantHosting.cs`، `SyntheticSchoolHost.cs`، `TenantAuthentication.cs`، `RegistrySchema.cs`، أي `appsettings.json`، `dotnet.yml`).

## ما نُفّذ برمجياً فعلاً

### (ب) الخادم — الطبقتان

- **الخيار:** `FirstSetupProgress:SessionBindingEnabled`، غائب/خاطئ = **سلوك الموجة 9 حرفياً**: مفوّض مسجّل ⇒ طبقة جلسة لكل الطلبات؛ بدونه ⇒ طبقة إثبات التفعيل. مُتحقق باختبارين حيّين منفصلين.
- **الخيار مفعّل:** الاختيار لكل طلب — بلا رمز ⇒ طبقة إثبات التفعيل (قبل أول دخول، بنفس ترتيب 404/403 وبنفس شروط علامة `first_directeur.operation_id:{userId}`)؛ مع رمز ⇒ طبقة جلسة **صارمة بلا أي عودة احتياطية** لإثبات التفعيل عند الرفض: يجب اعتماد المفوّض، وتطابق `Principal.TenantId` مع الوجهة المحلولة تماماً (الغائب يُرفض في هذا الوضع فقط)، وإعادة التحقق داخل قاعدة المدرسة الهدف أن الحساب مدير (`directeur`) مفعّل غير معطّل. غياب المفوّض/مخزن الجلسات مع رمز مقدّم ⇒ 403 مغلق.
- **المفوّض الإنتاجي الجديد** `OpaqueSessionFirstSetupProgressAuthorizer`: يتحقق عبر `ValidateWithoutTouchAsync` (لا يمدّد الانزلاق من هذه النقطة قبل الجلسة)، يشترط ربط الجلسة بالمستأجر نفسه ودور المدير، وأي فشل مخزن/تركيب ⇒ رفض مغلق (لا استثناء ولا تسجيل للرمز). يُركَّب تلقائياً فقط عند تفعيل الخيار وغياب مفوّض المضيف ووجود `IOpaqueSessionStore`.
- صيغة `tenantId` الاختيارية (by-code بـ`Guid.Empty`) بقيت كما هي في الوضعين؛ المشوّه 400 قبل المخزن (مُثبت حياً وعقدياً).

### (أ) العميل

- **رمز الجلسة:** مزوّد اختياري يُستدعى بالرمز المطبّع لكل طلب ويُرسل `X-Session-Token` فقط عند إرجاع قيمة غير فارغة؛ المزوّد الرامي استثناءً يُعامل كـ«لا جلسة» (لا انهيار لكتابة ما قبل الدخول). بلا مزوّد = السلوك القديم حرفياً.
- **ETag/If-Match:** تُتتبع آخر مراجعة لكل (tenant,code) من ردود GET/PUT (و0 بعد GET فارغ بـ404)، وتُرسل `If-Match: "v{n}"` على PUT. بلا ETag وارد لا يُرسَل شيء (توافق مع الخوادم/المحاكيات القديمة).
- **409 مميزة:** تُقرأ ترويسة رمز الخطأ فقط (camelCase الخادم الحقيقي وPascalCase المحاكيات)؛ `FIRST_SETUP_SCHOOL_MISMATCH` ⇒ `FirstSetupProgressStoreMismatchException` كما كان، و`FIRST_SETUP_PROGRESS_CONFLICT` وأي 409 آخر/غير مقروء ⇒ `FirstSetupProgressStoreConflictException` الجديد. في النموذج: التعارض يُبلَّغ (`ReportError`) ويُعرض برسالة مميزة (`Pilot.FirstSetup.SaveConflict`) مع `HasProgressConflict=true`، **لا تقدّم للخطوة ولا مساس بالحقول الحالية** (لقطة المرشح تُرمى ولا تُطبَّق)، ومعرّفات العمليات المُسجلة لا تتغير فيمكن إعادة المحاولة بعد استئناف صريح؛ الاستئناف (`ResumeAsync`) يمسح العلامة صراحة.

## الاختبارات والنتائج الحقيقية

مختبر خاص: `%TEMP%\pencil2-wave10-track1-lab-5972a880e5ca` (ثنائيات PG19 الموصوفة بتحقق 19.0، `127.0.0.1:62955`، SCRAM-SHA-256، بيانات اصطناعية فقط). كل تشغيلات الخادم الحي بـ`PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`-p:XunitMaxParallelThreads=1`. الآثار في `%TEMP%\opencode\wave10-track1-artifacts\`.

| التشغيل | المرشح | النتيجة | المدة | TRX (SHA-256) |
|---|---|---|---|---|
| عميل (أول) | `FirstSetupProgressHttpStoreTests` | 20/20 | 309ms | — (كونسول؛ مغطى أدناه) |
| انحدار تطبيق | `Wave9WizardBinding\|FirstSetupProgressHttpStoreTests\|ActivationWizard\|MultiSchoolSession` | **73/73** | 368ms تنفيذ | `wave10-app-regression.trx` `CD51E0CB…C4F` |
| عقد خادم (نهائي) | `FirstSetupProgressEndpointContractTests\|FirstSetupProgressWireValidatorTests` | **31/31** | 536ms | `wave10-contract-final.trx` `DF2F10FF…9AE8` |
| حي Wave 10 (نهائي) | `Wave10FirstSetupProgressAuthTests` | **12/12** | 3m27s | `wave10-live-final.trx` `203F184C…A3B3` |
| انحدار حي Wave 9 | `FirstSetupProgressPostgreSqlTests` | **6/6** | 1m29s | `wave9-live-regression.trx` `4C347E2A…457` |
| معمارية (فحص مصدر) | `ArchitectureTests` | 5 ناجحة / 3 فاشلة | 1s | `wave10-architecture.trx` `A995652A…60E` |

ملاحظات صدق إلزامية:

- الاختبارات الحية الـ12 تغطي حرفياً: بلا رمز تحت التفعيل (إثبات)؛ جلسة مربوطة صحيحة بلا إثبات في الحمولة؛ **جلسة مؤسسة أخرى** ⇒ 403 بلا عودة احتياطية وبقاء الصف؛ **حساب آخر في نفس المؤسسة** (ناظر) ⇒ 403؛ **جلسة ملغاة** (إلغاء حقيقي) و**منتهية** (ساعة تحقق +61 دقيقة بعد نافذة انزلاق 60) ⇒ 403 بلا احتياطية وبلا صفوف؛ رمز بلا أي مفوّض/مخزن ⇒ 403 مغلق؛ التعطيل يبقي الموجة 9 حرفياً حتى مع تسجيل مخزن جلسات (الرمز المُهمَل لا يُستشار) ومع مفوّض قديم (طبقة الموجة 9 بلا ربط مستأجر)؛ `If-Match` قديم ⇒ 409 `..._CONFLICT`؛ **PUTان متزامنان** بنفس التوقع: واحد 200 والآخر 409 برمز تعارض، بلا 500 وبلا فائزين اثنين، والصف النهائي = الفائز وحده؛ `tenantId` مشوّه ⇒ 400 قبل أي صف. لا اختبار يعدّ «ليس 500» أو «ليس 403» نجاحاً.
- تشغيل انحدار Wave 9 الحي (6/6) والعقد الأول (30/30) ومعمارية جرت `--no-build` على ثنائية بُنيت بنجاح متضمنة كل تعديلات هذا المسار؛ أُعيد تشغيل العقد (31/31) والحي (12/12) على البناء النهائي بعد إصلاح ملف وكيل متوازٍ (أدناه). لم يُعَد تشغيل انحدار Wave 9 الحي على الثنائية النهائية — إصلاح ذلك الملف كان توافقياً (`using` ناقص) في ملف مشترك لا علاقة له بمسار التقدم، والمنسق يعيد كل المجموعات عند الدمج على أي حال.
- **المعمارية 5/8**: الفاشلات الثلاث (`SchoolConnectionCreationIsConfined…`، `TenantPathHasNoSharedMutableStatic…`، `RegistrySchemaExposes…`) قوائم مخالفات بلا أي نمط جديد من هذا المسار: المُبلَّغات عن ملفيّ التقدم هي ثوابت الموجة 9 السابقة (`All`/`None`/`Star`/`WebJson` — تحققت بـgrep أن ملفيّ لا يحتويان أي نمط اتصال ممنوع)، وبقيتها ملفات مسارات متوازية (`CandidateMultiSchoolComposition`، `RegistrySchema` برقم عقد 6 مقابل 5 متوقع، إلخ). تحديث قوائم الاستثناءات المُراقبة قرار منسق، لم ألمس `ArchitectureTests.cs`.
- **عابر متوازٍ موثق**: أثناء عملي كسر وكيل متوازٍ البناء مؤقتاً في `TenantHosting.cs:106` (`NpgsqlDbType` بلا `using NpgsqlTypes;`) ثم أصلحه مالكه؛ البناء النهائي لمشروعي الاختبار والتطبيق **0 تحذير/0 خطأ**، وبناء `Pencil2.App` القانوني أعيد (0/0، الـexe القانوني محدّث). لم ألمس ذلك الملف أبداً.

## وصلات الربط المطلوبة من المنسق (ملفات مشتركة — لم أحرّرها)

1. **`dotnet/src/Pencil2.Server/Program.cs`** (مسجّل أصلاً من الموجة 9: خيارات + خدمات + رسم، كلها خلف `Enabled`): المفتاح الجديد يُقرأ من نفس القسم `FirstSetupProgress:SessionBindingEnabled` — **يُضبط بيئياً فقط عند قرار التفعيل، ولا يُضاف إلى `appsettings.json` الإنتاجي**. تفعيل الطبقة المربوطة يتطلب معاً: `FirstSetupProgress:Enabled=true` و`Invitations:Enabled=true` القائمان و`SessionBindingEnabled=true`، **ومفوّض جلسة قابل للتركيب**: إن سجّل المضيف `IFirstSetupProgressAuthorizer` فهو الحاكم؛ وإلا رُكّب `OpaqueSessionFirstSetupProgressAuthorizer` من `IOpaqueSessionStore` المسجّل. تنبيه تركيب صريح: مخزن الجلسات المربوط بـ`TenantOperationScope` (مضيف `AddTenantSchoolPersistence`) لا يتحقق خارج عملية مُدخَلة، ونقطة التقدم تحلّ الوجهة عبر موجّه الدعوات دون إدخال نطاق — في ذلك التركيب تفشل الطبقة المربوطة مغلقة 403 (موثق في ترويسة المفوّض)، وعلى المنسق إما إدخال النطاق حول النداء أو تركيب مخزن لكل وجهة. جلسات الوضع الأحادي تحمل `TenantId=null` فترفضها الطبقة الصارمة دائماً — **لا تفعّل المفتاح في التركيبة الأحادية الحالية متوقعاً نجاح جلسات**.
2. **`dotnet/src/Pencil2.App/Startup/LoginWindow.xaml.cs`** (سطر بناء `FirstSetupProgressHttpStore`): مرّر المزوّد الاختياري، مثال الربط المطلوب:
   ```csharp
   using var progressStore = new FirstSetupProgressHttpStore(options, serverUri,
       sessionTokenProvider: code =>
           pilotSession.IsAuthenticated
           && pilotSession.School is { } school
           && string.Equals(school.LoginCode, code, StringComparison.Ordinal)
               ? pilotSession.RequireClient().SessionToken
               : null);
   ```
   (المزوّد يستلم الرمز المطبّع؛ `RequireClient` يرمي عند الخروج فلا يُستدعى إلا بعد `IsAuthenticated`، وأي رمي مع ذلك يُعامل «لا جلسة» داخل المخزن.)
3. **تنبيه خادم ملزم (AGENTS.md):** تغيّرت ملفات `Pencil2.Server` — يجب **إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق** قبل سريان أي تغيير. **لم يحدث أي نشر هنا.** أُعيد بناء `Pencil2.App` القانوني بنجاح.

## ما بقي صراحة كقرار بشري/تشغيلي (لم يُحسم)

- **D08 كاملاً**: حسم المصادقة النهائي (هل تبقى طبقة إثبات التفعيل مقبولة بعد الدخول لطلبات بلا رمز كما في دلالة هذا المسار، أم تُفرض الجلسة بعد أول دخول؟)، و**تمويه مسبار by-code**: الاختبار الحي `ByCodeProbe404Versus403DistinctionRemainsUnchangedUnderBinding` يوثق أن التمييز 404 (لا صف) مقابل 403 (صف محمي) باقٍ كما هو في الوضعين — من يعرف رمز دخول يميّزهما؛ أي توحيد ردّ قرار D08 ولم أبنِ أي تمويه خلف خيار. **عتبات T02 لم تُمَس.** لم أضف أي خيار تمويه؛ المقترح الوحيد كان خيار الطبقة المربوطة أعلاه وهو معطّل افتراضياً.
- **تركيبة الإنتاج متعددة المؤسسات في `Program.cs`** (بقيت أحادية المدرسة كما وثّق المنسق في الموجة 9) وحلّ قيد مخزن الجلسات المربوط بالنطاق أعلاه؛ لا تفعيل لأي مفتاح قبل ذينك القرارين.
- **D01–D07** كما هي مفتوحة؛ لا اعتماد ولا توقيع مراجع؛ الدفعة 13 لم تُفتح.
- قرارات أصغر للمنسق/المالك: اعتماد نص رسالة التعارض العربية عبر resx (`Pilot.FirstSetup.SaveConflict` احتياطي سلسلة ثابتة حالياً)؛ دلالة `InMemoryFirstSetupProgressStore` للاختبارات بقيت بلا ETag/تعارض (مخزن اختبار فقط)؛ تحديث قوائم استثناءات `ArchitectureTests` لملفات المسارات المتوازية.

## تأكيد تنظيف المختبر

مختبر هذا المسار وحده (`%TEMP%\pencil2-wave10-track1-lab-5972a880e5ca`، بياناته في `data\`، PostgreSQL 19.0 بـSCRAM على `127.0.0.1:62955`): تحققت من PID العملية (38320) ومن أن مسار `-D` داخل المختبر وأن الثنائي هو الموصوف، ثم أوقفته (`pg_ctl stop -m fast`: server stopped، العملية غير موجودة)، وحذفت مجلد المختبر كاملاً. أعدت التحقق بعد التنظيف: `postgres (PostgreSQL) 19.0` وثنائيات `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin` سليمة ولم تُحذف. بقيت آثار الاختبارات (TRX) خارج المختبر في `%TEMP%\opencode\wave10-track1-artifacts\` كما في الجدول أعلاه.
