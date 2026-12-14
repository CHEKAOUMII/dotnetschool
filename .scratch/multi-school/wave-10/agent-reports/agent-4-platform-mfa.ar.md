# تقرير الوكيل 4 (الموجة 10) — ربط لوحة إدارة المنصة بمزوّد MFA فردي واختبار العزل والإبطال والتدقيق

**14 ديسمبر 2026 · مسار 4 · بيانات اصطناعية فقط على مختبر PostgreSQL 19.0 مؤقت جديد خاص بهذا المسار (loopback، SCRAM-SHA-256) · لا اتصال إنتاج ولا نشر ولا أسرار حقيقية ولا كتابة git · `appsettings.json` لم يُمسّ (`ServerPilot.Enabled=true` كما هو) · الدفعة 13 لم تُفتح ولا اعتماد لأي قرار من D01–D08 · الميزتان 14 و15 معطّلتان افتراضياً: عند غياب المفاتيح/المكوّنات لا يتغير أي سلوك قائم**

قرأت أولاً بالترتيب: `AGENTS.md`، ثم `docs/agents/domain.md`، ثم `GLOSSARY.md`، ثم ADR-0003 وADR-0004، ثم `docs/agents/issue-tracker.md`، ثم المواضع ذات الصلة في `.scratch/multi-school/spec.md` (لا ذكر صريح لـMFA فيه؛ العقد الحاكم من الموجتين 8/9)، ثم `.scratch/multi-school/wave-1/decision.md`، ثم `wave-9/final-review-2026-12-14.ar.md` و`wave-9/results.json` وتقريرَي السلفين `agent-5-platform-admin.ar.md` و`agent-6-security-support.ar.md`، ثم الكود الحالي في نطاق ملكيتي قبل أي تعديل.

**تنبيه خادم ملزم (AGENTS.md):** تغيّرت ملفات تحت `Pencil2.Server` غير مسجّلة في أي تركيبة إنتاجية اليوم (المصنع الافتراضي للمنسّق في `TenantHosting.cs` ما يزال يمرّر `mfa: null`)، فلا سلوك إنتاجي يتغير. عند توصيلها لاحقاً يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق مع المنسّق. **لم يحدث أي نشر.**

## 1. ما وُجد من الموجتين 8/9 (فُحص أولاً، لا إعادة بناء)

- `PlatformOperatorMfa.cs` (موجة 8): MFA لكل مشغّل (PBKDF2 ‏600k + TOTP ‏RFC6238 ‏±1، خطوة رتيبة ضد الإعادة، جلسة لكل مشغّل بحفظ SHA-256 فقط)، معطّل افتراضياً. سليم ولم يُعد بناؤه؛ أُضيفت فوقه طبقة الربط فقط.
- `PlatformOperatorAuthEndpoints.cs` (موجة 9): دخول/خروج فعليان يصدران الجلسة ويدقّقان النجاح/الفشل. سليمان؛ أُضيف معامل مزوّد اختياري فقط.
- `PlatformDualControlService.cs` (موجة 9): طلب مجمّد ← موافقة مشغّل ثانٍ مختلف بجلسة حية ← تنفيذ مرة واحدة. سليم؛ فجوتاه بالنسبة إلى هذه المهمة: (أ) لا مفهوم **إبطال عامل** فردي (الإبطال القائم يسحب جلسة واحدة بالرمز فقط، فيستطيع المُبطَل إعادة الدخول فوراً برمز جديد)، (ب) «حداثة» الجلسة (15 دقيقة) هي الحد الوحيد — لا إثبات عامل طازج عند الموافقة مرتبط بالمشغّل الموافِق وحده، ولا عقد مزوّد قابل للاستبدال بإنتاجي لاحقاً.
- `PlatformAdminAudit.cs` (خارج ملكيتي): ثوابت actions/outcomes القائمة كافية؛ ثوابت أحداث المزوّد الجديدة عُرّفت في ملف المزوّد تفادياً للمساس بملف غير مملوك، وللمنسّق طيّها لاحقاً في الملف الأصلي إن شاء.

## 2. الملفات المعدّلة/الجديدة (ضمن الملكية حصراً)

| الملف | التغيير |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfa.cs` | تعديل إضافي متوافق خلفياً: `TryGetByOperatorId` في واجهة مخزن الاعتماد وتطبيقه الذاكري (فهرس بالمعرّف، إعادة تسجيل باسم جديد لا تترك الاسم القديم)؛ `TryVerifyTotpFactor(operatorId, code, out generation)` تحقق عامل بلا جلسة يستهلك **نفس** حالة الخطوة الرتيبة المشتركة مع الدخول (لا إعادة استعمال بين الدخول وإثبات الموافقة) ونفس نافذة المحاولات؛ `RevokeOperatorFactor/ClearOperatorFactorRevocation/IsOperatorFactorRevoked/GetOperatorFactorGeneration` (إبطال فوري يقتل الجلسة ويغلق الدخول والتحقق لذلك المشغّل وحده ويرفع الجيل)؛ `IsAuthenticatedFresh` (جلسة حية وعمرها دون حد)؛ إعادة تنظيم داخلية لـ`MatchesSession` دون تغيير سلوكها. |
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfaProvider.cs` | **جديد.** عقد `IPlatformOperatorMfaProvider` (تحقق/تسجيل/إبطال/حالة إبطال/حالية تأكيد — كلها مرتبطة بهوية مشغّل واحدة)، سجل `PlatformOperatorMfaAssertion {OperatorId, VerifiedAtUtc, FactorGeneration}` خالٍ من الأسرار، ثوابت تدقيق المزوّد، وتنفيذ `SyntheticPlatformOperatorMfaProvider` المحلي الاصطناعي للمختبرات فقط (ذاكري، غير مسجّل في أي مكان، يفوّض كل التشفير للخدمة القائمة نفسها، والأسرار تأتيه من المستدعي عند التسجيل ولا تُكتب ولا تُعاد ولا تُدقَّق). |
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformDualControlService.cs` | تعديل إضافي: معاملان اختياريان أخيران في المنشئ (`mfaProvider`، `assertionMaxAge` — الافتراضي المقترح 5 دقائق كمعامل تشغيلي لا قيمة تعاقدية ولا اعتماد D08)؛ تحميل زائد `ApproveAndExecuteAsync(..., assertion, ...)` يفرض عند تركيب مزوّد: تأكيد حاضر، مرتبط بالمخوّل وحده، حالي الجيل (لم يُبطَل/يُعاد تسجيل عامله)، وطازج العمر؛ أكواد رفض جديدة (`DualControlMfaAssertionRequired/OperatorMismatch/NotCurrent/Stale` + `DualControlMfaVerificationFailed`). بلا مزوّد = مسار الجلسة الوحيد للموجة 9 حرفياً كما هو. |
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorAuthEndpoints.cs` | تعديل إضافي: معامل اختياري أخير `mfaProvider`؛ مزوّد معطّل ⇒ لا تُرسم المسارات، ومشغّل عاملُه مُبطَل عند المزوّد ⇒ تُسحب جلسته الوليدة ويُردّ 401 مدقّقاً. بلا مزوّد = سلوك الموجة 9. |
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformAdminMfaBindingExtensions.cs` | **جديد.** مساعد ربط المنسّق: مصنع `CreateDualControl` يرفض (Fail-Closed) غياب/تعطيل المزوّد أو خدمة MFA بدل السقوط الصامت لمسار الجلسة؛ `VerifyFreshAssertionAsync` (تدقيق نجاح قبل تسليم التأكيد، فشل التدقيق ⇒ لا تأكيد)؛ `ApproveWithFreshFactorAsync` (تحقق طازج ثم موافقة بالتأكيد)؛ `RevokeOperatorFactorAsync` (الإبطال قبل كتابة التدقيق حتى لا يحبسه مصرف معطّل، وفشل التدقيق يُرفع بعد نفاذ الإبطال موثّقاً)؛ `EnrollOperatorAsync` (مسار تسجيل اصطناعي مدقّق بلا أسرار)؛ `IsFreshAssertion`. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10PlatformOperatorMfaTests.cs` | **جديد.** 7 اختبارات (5 نقية/HTTP + 1 HTTP إبطال + 1 حية SCRAM) بساعة وهمية متسقة الوقت والطابع الزمني وأسرار اصطناعية مولّدة عشوائياً لكل اختبار ومحقونة بالتسجيل (لا سر ثابت في الكود ولا في هذا التقرير). |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9PlatformAdminSoDTests.cs` | **لم يُعدَّل** (التمديد كان مسموحاً لا إلزامياً): الاختبارات الجديدة تغطي الإضافات، وبقاء ملف الموجة 9 دون مساس يجعله انحداراً نقياً على سلوك «بلا مزوّد». |

لم تُلمس: `Program.cs`، `TenantHosting.cs`، `SyntheticSchoolHost.cs`، `TenantAuthentication.cs`، `RegistrySchema.cs`، `PlatformPanelService.cs`، `PlatformPanelEndpoints.cs`، `PlatformAdminAudit.cs`، أي `appsettings.json`، ولا أي ملف لوكيل آخر.

## 3. ما نُفّذ فعلاً (مقابل ما بقي قراراً بشرياً)

نُفّذ برمجياً فعلاً:

1. **عقد مزوّد فردي:** تحقق عامل مشغّلٍ وحده (بحث بالمعرّف لا باسم يقدّمه المتصل)، تسجيل Seam اصطناعي، إبطال فوري لكل مشغّل على حدة مع جيل عامل يبطل التأكيدات السابقة، وحالية تأكيد قابلة للفحص.
2. **تنفيذ اصطناعي محلي للمختبرات:** يفوّض PBKDF2/TOTP/الخطوة المشتركة للخدمة القائمة؛ بلا أي سر حقيقي أو ثابت؛ غير مسجّل افتراضياً في أي مضيف.
3. **ربط اللوحة/التحكم المزدوج:** عند تركيب المزوّد لا موافقة إلا بتأكيد حالٍ طازج للمشغّل الثاني المختلف عن الطالب، إضافة إلى جلسته الحية؛ الغياب/التعطيل فشل مغلق كما اليوم (المصنع يرفض التركيب أصلاً، والمنشئ المباشر المزوّد-المعطّل يرفض كل موافقة).
4. **تدقيق كل حدث:** دخول (قائم)، رفض دخول/خطوة، تحقق خطوة ناجح، إبطال عامل، تسجيل عامل، طلب/موافقة/تنفيذ/رفض تحكم مزدوج — كلها في مصرف `registry.audit_events` القائم أو الذاكري الاختباري، وبلا كلمات مرور/أسرار TOTP/أكواد/رموز جلسات (مثبت اختبارياً بعبارات غياب صريحة على نص التدقيق المجمع).

بقي صراحة قراراً بشرياً/تشغيلياً (لا يدّعي هذا التقرير إغلاقه):

- **المزوّد الإنتاجي:** نوعه (تطبيقات TOTP محلية/IdP/WebAuthn) وشكل إثباته الإنتاجي خلف العقد — مفتوح.
- **مخزن بيانات اعتماد المشغّلين الدائم:** الخيار الحالي ذاكري Seam؛ الاستمرارية والمنح والتدوير قرار مالك (D08) — مفتوح. (المخزن الإنتاجي للمنسّق يجب أن ينفّذ `TryGetByOperatorId` الجديد أيضاً.)
- **سياسة التسجيل الإنتاجية:** إثبات الهوية وتوزيع الأسرار/التدوير والاستعادة وكسر الزجاج — التسجيل هنا اصطناعي للمختبر فقط.
- **حداثة التأكيد المعتمدة:** 5 دقائق قيمة مقترحة (على منوال `MaxMfaAge` المقترح في بوابة الدعم) غير معتمدة.
- **واجهة HTTP للموافقة:** `PlatformPanelEndpoints.cs` (غير مملوكة لي) ما تزال تقبل الجلسة فقط؛ قبول إثبات العامل في طلب الموافقة عمل مالك تلك النقاط/المنسّق (انظر الوصلة أدناه).

## 4. الاختبارات والنتائج الحقيقية

بيئة: مختبر جديد `%TEMP%\pencil2-wave10-a4-lab-023b82be83e7` على `127.0.0.1:62960` (PostgreSQL 19.0 من الثنائيات الموصوفة، تحقق `postgres 19.0` قبل الإنشاء، SCRAM-SHA-256، بيانات اصطناعية فقط)، `PENCIL2_REQUIRE_POSTGRES_TESTS=1`، `-p:XunitMaxParallelThreads=1`، و`--artifacts-path` خاص (`%TEMP%\pencil2-wave10-a4-artifacts`). كلمة مرور المختبر وُلّدت داخل المختبر ولم تُطبع في أي مخرج.

| # | التشغيل (مرشّح) | النتيجة الحقيقية |
|---|---|---|
| 1 | بناء `Pencil2.Server` (على البناء الناجح الذي بُنيت منه تجميعة الاختبارات) | **نجح 0/0** (أُعيد لاحقاً بعد لمسات المنسّق على `TenantHosting.cs` فتعثر بخطأه هو — §5) |
| 2 | بناء `Pencil2.Server.Tests` | نجح 0/0 في النهاية؛ أخطاء عابرة موثقة في §5 |
| 3 | `FullyQualifiedName~Wave10PlatformOperatorMfaTests` (7 اختبارات: عزل الهوية، إبطال فوري وعزل الآخر، مستعمل/منتهٍ، بوابة طازجة للتحكم المزدوج، تعطيل/غياب مغلق، HTTP إبطال، حية SCRAM تنفيذ-مرة-واحدة) بـ`dotnet test` حي SCRAM | **7/7 ناجحة**، 0 متخطاة؛ مدة الاختبارات 25 ثانية (جدارية 57.8 ثانية)؛ TRX: `%TEMP%\pencil2-wave10-a4-trx\wave10-a4.trx` بصمة SHA-256 ‏`D9A9E29BA5E660C001A2063AE0AB339FB7F721D426132A20497468C85ABB0ACE` |
| 4 | انحدار: `Wave9PlatformAdminSoDTests` + `Wave8Mfa*` (13) ثم `Batch15WiredSubscriptionTests + Batch15SubscriptionIsolatedTests` (117) | **13/13 ثم 117/117 ناجحة**، 0 متخطاة؛ عبر `dotnet vstest` على تجميعة البناء الناجح نفسه (طوابع زمنية موثقة: التجميعة أحدث من كل ملفاتي المعدّلة) لأن بناء الشجرة الكاملة تعثر لحظتها بملف المنسّق قيد التحرير (§5)؛ TRX: ‏`wave10-a4-regression.trx` بصمة `89F07A26A899B57EA73B4C0AFB042D2E1A2473330D7CBE0158E9B6646B0ACE3E` (25 ثانية اختبارات، 30.4 جدارية) و`wave10-a4-batch15.trx` بصمة `3E3DD2A2F9D807DFCB1994909546230CDCC5FE812F59A49344E1386AC426D04B` (27 ثانية، 29.9 جدارية) في المجلد نفسه |

تفصيل ما تثبته الاختبارات الحية تحديداً: إثبات A لا يتحقق لهوية B والعكس (عامل وجلسة)، إبطال عامل B يقتل جلسته وتأكيده فوراً ويرفض تحققه ودخوله بينما A يعمل، الكود المستعمل على الدخول لا يعاد عند الخطوة والعكس، الكود المنتهي (±خطوات خارج النافذة) مرفوض، الموافقة بلا تأكيد/بغير المشغّل/بمشغّل واحد/بتأكيد قديم/بعامل مُبطَل كلها مرفوضة وبقاء الطلب معلّقاً، والمشغّل الثاني المختلف بتأكيد طازج ينفّذ مرة واحدة على SCRAM حي مع سلسلة تدقيق طلب←موافقة←تنفيذ + صف التجديد الذرّي، وصفوف الإبطال/التسجيل/رفض الخطوة/نجاحها مسجلة، ونص التدقيق المجمع خالٍ من كل الأسرار والأكواد والرموز المستعملة. لا اختبار يعتبر مجرد «ليس 500» أو «ليس 403» نجاحاً: كل رفض متوقع بكود سبب صريح وحالة طلب وبقاء المخزن دون أثر.

## 5. فشل عابر موثّق بصدق (لم يُخفَ ولم يُنسب لي)

- خطأان مني أُصلحا قبل أي تشغيل: `CS0165` (متغير تأكيد غير معيّن) في ملف الربط، و`CS0506` (`GetElapsedTime(long,long)` غير افتراضية) و`IDE0008` (`var`) في ملف الاختبارات.
- كسور بناء متكررة في ملفات وكلاء آخرين أثناء التحرير المتوازي (منها `SupportAccessService.cs`، `DurableSupportAccessAuditSink.cs`، `ExportPackageManifestIsolated.cs`، `Wave9WalRecoveryExperimentTests.cs`، `Wave10CandidateCompositionTests.cs`، `Wave10FirstSetupProgressAuthTests.cs`، و`TenantHosting.cs` للمنسّق — آخرها خطأ `CS0103` لعدم وجود `NpgsqlDbType` في سياق الملف عند كتابة هذا التقرير): لم ألمس أياً منها؛ انتظرت إصلاح أصحابها. تشغيلاتي الناجحة أعلاه من أبنية مكتملة فعلياً؛ وانحدارا §4 (الأسطر 4) نُفّذا بـ`dotnet vstest` مع `MaxParallelThreads=1` (ملف إعدادات في مجلد TRX الخاص بي) على تجميعة البناء الناجح (طابعها الزمني أحدث من كل ملفاتي المعدّلة، ولم أعدّل كود إنتاج بعدها) لأن إعادة بناء الشجرة الكاملة كانت متعثرة بملف المنسّق في تلك اللحظة. عندما يصلح المنسّق ملفه يستطيع إعادة التشغيلين بـ`dotnet test` بالمرشحين نفسهما دون تغيير أي توقع.

## 6. وصلات الربط الدقيقة للمنسّق (ملفات مشتركة — لم ألمسها)

1. **تسجيل المزوّد والخدمة (الخيار المقترح، غائب افتراضياً):** في `dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs` عند كتلة تسجيل اللوحة (قرئت أثناء الموجة 10 عند الأسطر 57–73، والملف يتحرك بتوصيلات وكلاء آخرين): سجّل مخزن الاعتماد ومزوّداً اصطناعياً/إنتاجياً لاحقاً وخيارات MFA من قسم مقترح `Tenancy:PlatformOperatorMfaEnabled` (الاسم النهائي قرارك؛ الثابتان المقترحان القائمان: `Tenancy:PlatformPanelEnabled` و`Tenancy:PlatformOperatorAuthEnabled`)، ثم استبدل إنشاء `PlatformDualControlService` الحالي (`mfa: null`) بالمصنع المغلق:
   ```csharp
   services.AddSingleton(sp => {
       var provider = sp.GetRequiredService<IPlatformOperatorMfaProvider>();
       return provider.CreateDualControl(
           sp.GetRequiredService<PlatformAdminService>(),
           sp.GetRequiredService<PlatformOperatorMfaService>(),
           sp.GetRequiredService<IPlatformAdminAuditSink>(),
           sp.GetService<TimeProvider>(),
           panelEnabled: platformPanelEnabled);
   });
   ```
   المصنع يرمي عند التعطيل/الغياب — المقصود: التركيب الافتراضي يبقي التسجيل الحالي (`mfa: null`، فشل مغلق) ولا يبني بالمصنع إلا عند تمكين MFA صراحة. لا تُسجّل أبداً `SyntheticPlatformOperatorMfaProvider` كخيار إنتاجي؛ هو Seam مختبر فقط إلى أن يقرر مالكٌ مزوّداً إنتاجياً.
2. **المضيف المرشح:** في `SyntheticSchoolHost.cs` موضع تركيب اللوحة (نحو الأسطر 50–57 في قراءة الموجة 9): مرّر `provider.MfaService` بدل `null` للوحة والتحكم المزدوج، وارسم `MapPlatformOperatorAuthEndpoints(mfa, authOptions, auditSink, provider)` خارج خط مصادقة المستأجر (تجاوز `/api/v1/platform` قائم).
3. **نقطة موافقة HTTP:** `PlatformPanelEndpoints.cs` (غير مملوكة لي): وسّع جسم الموافقة (`PlatformPanelApprovalRequest`) بحقل إثبات عامل اختياري، وعند حضور مثبت المزوّد استدعِ `dual.ApproveWithFreshFactorAsync(provider, auditSink, approverId, token, proof, tenantId, operationId, reason, ct)` بدل `ApproveAndExecuteAsync`، ورخّص `DualControlMfaVerificationFailed` إلى 401 كعدم الجلسة. بدون هذا التوسيع تبقى موافقة HTTP على خدمة مركّبة بمزوّد مرفوضة دائماً بـ`DualControlMfaAssertionRequired` — فشل مغلق بالتصميم.
4. **`Program.cs`:** لا ربط (التركيبة الإنتاجية أحادية المدرسة قرار منسّق/D08 كما في الموجة 9).
5. **طي الثوابت:** إن رغبت، انقل ثوابت `PlatformOperatorMfaAuditActions` إلى `PlatformAdminAuditActions` في `PlatformAdminAudit.cs` (تركتها في ملف المزوّد لأن الأصل خارج ملكيتي).

## 7. التنظيف والتأكيدات

أُوقف مختبر هذا المسار وحده بعد التحقق من هوية العملية (pid ‏48516 من `postmaster.pid`، العملية `postgres`، و`pg_ctl -D <lab>\data stop` خرج 0 بـ«server stopped»، والعملية لم تعد حية)، ثم حُذف مجلد المختبر كاملاً بما فيه ملف كلمة المرور المؤقتة. ثنائيات PostgreSQL الموصوفة لم تُمسّ وتحقق بعد الحذف: `postgres 19.0` و`initdb.exe` موجود. بقيت أدلة التشغيل في `%TEMP%\pencil2-wave10-a4-trx\` (ملفات TRX الثلاثة وإعدادات الخيط الواحد) ومجلد أبنية خاص بي في `%TEMP%\pencil2-wave10-a4-artifacts\` — لا سر في أي منهما. لم يُوقف أي عنقود آخر ولم يُحذف أي تثبيت.

*نهاية تقرير الوكيل 4 للموجة 10. لا توقيع مراجع ولا اعتماد D01–D08 ولا فتح للدفعة 13 يُدّعى أو يُلمَّح إليه.*
