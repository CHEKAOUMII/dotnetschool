# الموجة 9 — المسار 3: فرض سياسة الاشتراك مركزياً على مسارات الكتابة المدرسية + اختبار تغطية آلي

**14 ديسمبر 2026 · وكيل تنفيذ · مساحة مشتركة `feature/multi-school-wave-2` · عمل سابق غير ملتزم محفوظ (لا commit/push/stash/استرجاع/تبديل فرع) · مختبر PostgreSQL 19.0 loopback SCRAM ببيانات اصطناعية فقط، أُوقف وحُذف بعد التحقق · لا اتصال إنتاج ولا نشر · الدفعة 13 لم تُفتح · D01–D08 لم تُعتمد · الميزة 15 تبقى معطّلة افتراضياً ولا يتغير أي سلوك عند الإقلاع الافتراضي**

## النتيجة باختصار

نُفّذ فرض مركزي كامل بوسيط واحد (`SubscriptionWritePolicyMiddleware`) وملف سياسة واحد (`SubscriptionWritePolicy.cs`) دون لمس أي controller أو ملف مشترك. عند التعطيل الافتراضي الوسيط تمرير خالص صفر استعلامات اشتراك. عند التمكين الصريح يغلق إغلاقاً محكماً: كل كتابة مدرسية مصنّفة بوّابة تُفحص بـ`isWrite:true` عبر `SubscriptionWriteGate` القائمة بالمعرّف المحلول حياً، وكل كتابة `/api/v1/` غير مصنّفة أو بلا ربط مستأجر تُرفض. التغطية مثبتة آلياً بالمسح الفعلي لمصدر نقاط النهاية، لا بالعدّ اليدوي.

## العدّ الفعلي (مقابل جرد wave-8 «المئة»)

بحثت عن جرد wave-8 في `SubscriptionWriteGate.cs` (وكيل 5: 124 نقشاً، 100 بوّابة) وأعدت العدّ من المصدر:

| البند | العدد |
|---|---:|
| نقوش `MapPost/Put/Delete/Patch` في `Endpoints/*.cs` (مسح فعلي) | **124** (تطابق عدد إدخالات الجرد وعددها لكل ملف) |
| قواعد زمن التشغيل في السياسة | **125** — إدخال الحلقة في `DailyAbsencesEndpoints.cs:41-46` ينقش قالبين (`/absences/daily-save` + `/absences/daily-save-checked`) لنفس المعالج، فالجرد «124» نقشٌ مصدري لا نقاط نهاية حية |
| بوّابات كتابة (BusinessWrite 98 قاعدة + ImportPreview 2 + SideEffectRead 1) | **101** قاعدة (100 إدخال جرد + قالب الحلقة الثاني) |
| مستثناة صراحة داخل endpoints (ReadQuery 19 + Authentication 3 + AuditContinuation 2) | **24** |
| موزعة_kind_: W97/P2/S1/R19/A3/U2 في الجرد؛ في القواعد W98 والباقي كما هو | |

مسارات كتابة خارج `Endpoints/*.cs` جُردت أيضاً وصُنّفت استثناءات صريحة مبررة في السياسة: لوحة المنصة `/api/v1/platform/*` (إجراء مشغّل يغيّر الاشتراكات نفسها — حجبها ببوابة مستأجر يعيق التجديد)، دعوات التفعيل `/api/v1/auth/invitations/*` (مستأجر AwaitingActivation بلا جلسة)، `/api/v1/drafts/access` (إصدار مفتاح مسودة + قراءة نتيجة idempotency، بلا طفرة أعمال — **على المنسق إعادة التحقق**)، `/api/v1/office-telemetry` (قياسات ذاكرية)، تفاوض SignalR `/api/v1/office-realtime` (إعادة تحقق حي لكل tick منفصل)، و`/monitor/*` (هوية مراقبة مستقلة). مسارات GET كلها قرائية الشكل عند الحلّ ولا يمرّرها الوسيط إلا بلا فحص.

حالات الاشتراك كما عرّفها الكود القائم: تشغيلياً `Active/Suspended/Maintenance/Provisioning/AwaitingActivation/Archived/Unknown`، واشتراكياً `Active/Grace/ReadOnly/Expired/NotStarted/Unknown` (منتهٍ/معلّق التجاري يعود ReadOnly outcome: قراءات مستمرة وكتابات مرفوضة؛ `Unknown`/المفقود يرفض الكل عند التمكين). **لا توجد حالة اشتراك `Trial`** — `Trial` نوع مستأجر (`TenantKind`) لا حالة اشتراك، والسياسة لا تمنحه أي مسار خاص (مثبت باختبار: ربط Trial مع رفض بوابة = 403، ومع سماح = مرور). «تجريبي» يُحكم إذن بنفس قرار الاشتراك.

## الملفات الجديدة (ملكيتي فقط)

| الملف | المحتوى |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs` | **جديد.** `SubscriptionWritePolicy` (125 قاعدة كاملة القالب بالطريقة+المعالج+الملف+التصنيف، قائمة الاستثناءات، `Classify(method,path)` بلا IO ويحترم قيود `{id:int/long,guid}` كما التوجيه الفعلي)، `SubscriptionWritePolicyMiddleware` (DI عبر `SubscriptionWriteGate` القائمة + منفذ اختبار داخلي بمفوّض)، `SubscriptionWritePolicyOptions`، و`AddSubscriptionWritePolicy(IServiceCollection, IConfiguration)` يقرأ نفس مفتاح البوابة المقترح. رفض 403 برمز ثابت فقط بلا تفاصيل مستأجر؛ تحذير Grace يُعلَّم في `HttpContext.Items` دون تغيير سلكي. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch15SubscriptionWriteCoverageTests.cs` | **جديد.** 33 حالة: مسح مصدري حي لـ`Endpoints/*.cs` (يحل مجموعات `MapGroup` وحلقة daily-save) ومطابقة تامة مع القواعد، ربط بالجرد 124/100، تصنيف كل قاعدة حية، حدود الاستثناءات، سلوك الوسيط off/on بلا خادم، وحالتان حيّتان على SCRAM بمختبر مستقل. |

لم يُلمس: `Program.cs` (الخادم/التطبيق)، DI، أي `.csproj`، `DbContext`/ترحيلات، `TenantHosting.cs`، `TenantAuthentication.cs`، `SyntheticSchoolHost.cs`، ولا ملفات الوكلاء الآخرين. حالتا `TenantAuthentication.cs` و`SyntheticSchoolHost.cs` في git غير متتبعتين أصلاً من موجات سابقة ولم أعدّلهما.

## نقاط الربط للمنسق (دقيقة، بأسطر اليوم)

1. **`dotnet/src/Pencil2.Server/Tenancy/SyntheticSchoolHost.cs:23`** — مرّر العلم نفسه كمُدخل ثالث: `AddTenantHosting(registryReader, credentials, builder.Configuration.GetValue<bool>("Tenancy:SubscriptionEnforcementEnabled"))` (المفتاح = `SubscriptionEnforcement.ProposedGateConfigurationKey`، غائب = false). هذا هو مصدر الحقيقة الوحيد للبوابة والموجّه معاً (تسجيل `SubscriptionWriteGate` جاهز في `TenantHosting.cs:33-36`).
2. **`SyntheticSchoolHost.cs:36`** مباشرة بعد `services.AddTenantAuthentication();` أضف `services.AddSubscriptionWritePolicy(builder.Configuration);` — يسجّل الخيارات من المفتاح نفسه فلا يمكن أن تنحرف عن علم البوابة.
3. **`dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs:230-231`** — بعد سطر `UseWhen(... ServerContextMiddleware)` مباشرة أضف فرعاً موازياً: `app.UseWhen(ctx => ctx.GetTenantBinding() is not null, branch => branch.UseMiddleware<SubscriptionWritePolicyMiddleware>());` الربط متاح هناك حصراً (يُضبط داخل وسيط المصادقة قبل `next`، والخادم يرفض غير الـActive قبل ضبطه أصلاً في `TenantRouter.cs:312`) — لهذا يمرّر الوسيط `TenantOperationalState.Active` للبوابة موثّقاً.
4. **`dotnet/src/Pencil2.Server/Program.cs` (الإنتاج أحادي المدرسة): لا تسلك الوسيط هناك** قبل استبدال التركيبة متعددة المؤسسات؛ لا ربط مستأجر ولا بوابة مسجلة فيه اليوم، والإقلاع الافتراضي يجب أن يبقى حرفياً كما هو. إن سُلك مستقبلاً فبعد سطر `UseWhen` في `Program.cs:162-163` وبعد تسجيل البوابة/الخيارات بنفس المفتاح.

تنبيه خادم (AGENTS.md): الملفان الجديدان تحت `Pencil2.Server` غير مسلوكين حالياً فلا أثر إنتاجي؛ عند تطبيق نقاط الربط أعلاه يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق. لم يحدث أي نشر.

## الاختبارات المنفذة ونتائجها الحقيقية

كل التشغيلات بـ`--artifacts-path %TEMP%\opencode\wave9-agent3-artifacts` و`-p:XunitMaxParallelThreads=1`؛ الحيّة بـ`PENCIL2_REQUIRE_POSTGRES_TESTS=1` على مختبري SCRAM (`password_encryption=scram-sha-256`، PG 19.0، `127.0.0.1:55493`، مستخدم وحيد اصطناعي، كلمة السر لم تُطبع). أُوقف العنقود بعد التحقق من `postmaster.pid` (مساره مختبري) وحُذف المجلد؛ ثنائيات `%TEMP%\pencil2-phase6-pg19-…` سليمة بعدها (`postgres 19.0`، `initdb` موجود).

| # | التشغيل | النتيجة الحقيقية |
|---|---|---|
| 1 | بناء `Pencil2.Server.csproj` | نجح 0 تحذير/0 خطأ |
| 2 | بناء `Pencil2.Server.Tests.csproj` (نققياً) | نجح 0/0 — بعد إصلاح مؤقت في ملف وكيل آخر (`Wave9WalRecoveryExperimentTests.cs` كان ناقصاً أثناء تحريره المتوازي؛ لم ألمسه وانتظرت إكماله) |
| 3 | مسح PowerShell مستقل لنقاط النهاية مقابل القواعد | scanned=125، rules=125، لا فروق، لا مكررات |
| 4 | `Batch15SubscriptionWriteCoverageTests` (نقي، بلا PG) | أول تشغيل: **30 ناجحاً، 1 فاشل** — الغموض `{id:int}` يبتلع مقطع `affiliations` الحرفي؛ أُصلح المطابق ليحترم القيود. إعادة التشغيل: **31 ناجحاً، 0 فاشل، 2 مُتخطَّاة** (الحيّتان) |
| 5 | الحيّتان `MiddlewareEnforcesRealGateOverScramForTrialTenant` + `MiddlewareDefaultOffPassesWithSuspendedSubscriptionOverScram` | **2/2** (17s): غياب اشتراك→403، عقد فعّال→مرور، تعليق تجاري→403، والتعطيل الافتراضي يمرّر رغم سطر تعليق مخزّن |
| 6 | انحدار: `Batch15WiredSubscriptionTests` + `Batch15SubscriptionIsolatedTests` | **117/117** (25s) على المختبر نفسه |

الاختبار النققي الأقوى بنيوياً: `SourceScanOfEndpointsMatchesPolicyRulesExactly` يفشل تلقائياً عند إضافة أي مسار كتابة جديد في `Endpoints/*.cs` قبل تصنيفه في السياسة والجرد.

## الفجوات وما يحتاج قراراً بشرياً

- **الربط نفسه لم يُسلك** بتصميم الملكية (لا Program/DI مشترك): الوسيط مختبَر مكوناً لا عبر HTTP حيّ في مضيف؛ اختبار HTTP طرف-لطرف يقع على المنسق بعد نقاط الربط أعلاه.
- **تصنيف `/api/v1/drafts/access`** استثناءٌ بلا طفرة أعمال اليوم (يقرأ نتيجة idempotency ويُصدر مفتاحاً)؛ يحتاج المنسق/المالك تأكيداً معالِجاً-بمعالِج، وإن رُئي كتابةً فهو سطر نقل واحد بين الاستثناءات والقواعد.
- **قاعدة «مجهول = رفض» عند التمكين** مقصودة إغلاقاً محكماً، لكنها تعني أن أي مسار جديد يُنسى تصنيفه سيُرفض 403 (`SubscriptionUnknownWritePath`) لا 404 — قرار تشغيلي على المالك قبيل أي تمكين.
- **سباق resolve→commit**: الوسيط يجدد فحص الاشتراك حياً لكل طلب، لكن الحالة التشغيلية تُمرَّر `Active` استناداً لحلّ الموجّه في الطلب نفسه؛ تعليق تشغيلي بين الحلّ والوسيط نافذة ضيقة موثقة، و`suspension` التجاري يُلتقط حياً.
- **مهام الخلفية ليست مسارات HTTP**: على كل كاتب خلفي أن يستدعي `SubscriptionWriteGate.RequireWriteAllowedAsync` لكل مستأجر (كما وثّق wave-8) — هذا الوسيط لا يغطيها ولا يدّعي ذلك.
- **`Expired` قراءة-فقط** ما تزال بحاجة تأكيد مالك العقد قبل أي تمكين (قائمة wave-8 المتبقية، لم تتغير)، والترحيل السجلي غير مطبق في أي سجل حي: التمكين قبل بذر العقود يغلق كل الكتابات — ممنوع تفعيل المفتاح دون الخطوتين.
- قراءات GET بآثار جانبية معروفة (تسوية تقويم عند القراءة في `SchoolCalendar`) خارج نطاق مسارات الكتابة المصنفة هنا؛ تصنيفها عند مواضع استدعائها واجب منسق موثق في الجرد الأصلي.
