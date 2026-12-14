# تقرير الوكيل 4 — إتمام مدخل معالج إعداد المدير وربط الواجهة والخادم وحفظ التقدم (المسار 4/6، الموجة 8)

**14 ديسمبر 2026 · بيانات اصطناعية فقط (`DEMO-A`/`DEMO-B`) · محلي فقط، بلا اتصال إنتاج ولا نشر ولا بيانات حقيقية ولا أسرار في المخرجات**
**الميزتان 14 و15 معطّلتان افتراضياً وبقيتا كذلك.** لم أمنح ولا أدّعي أي اعتماد لـ D01–D08 ولا حكم على أهداف D03، ولم أفتح الدفعة 13. لم ألمس `appsettings.json` ولا `ServerPilot.Enabled` (يبقى `true`)، ولم أعمل أي كتابة git (لا commit/push/stash/checkout/restore/تبديل فرع). لم أشغّل اختبارات O06 إطلاقاً (حصرية للوكيل 2)، ولم أنشئ أي عنقود PostgreSQL (انظر «الأوامر»).

قرأت قبل العمل: `AGENTS.md`، `docs/agents/domain.md`، `GLOSSARY.md`، ADR-0003، ADR-0004، `docs/agents/issue-tracker.md`، `.scratch/multi-school/spec.md`، `wave-1/decision.md`، `wave-6/followup-review-2026-12-14.ar.md`، `wave-7/final-review-2026-12-14.ar.md`، `wave-7/results.json`، وتقارير `wave-7/agent-reports/` (خصوصاً agent-5 للمعالج وagent-4 للدعوات وagent-3 الأمني S1–S10؛ S4 أصلحه المنسّق في الموجة 7 ولم أعد فتحه).

## الملفات المملوكة المعدّلة/الجديدة (فقط هذه)

| الملف | التغيير |
|---|---|
| `dotnet/src/Pencil2.App/Services/Pilot/FirstSetupProgressHttpStore.cs` | **جديد.** مخزن التقدم الحقيقي العقد فوق البوابة: `FirstSetupProgressHttpStore : IFirstSetupProgressStore` فوق `PilotTransport` (نفس نمط `PilotFirstSetupGateway`) + `FirstSetupProgressWire`/`FirstSetupProgressWireTeamMember` + `FirstSetupProgressStoreUnavailableException`. انظر التصميم. |
| `dotnet/src/Pencil2.App/Services/Pilot/PilotFirstSetupGateway.cs` | تعديل تعليقي فقط (سطور الترويسة و`InMemoryFirstSetupProgressStore`): توثيق أن بديل الإنتاج هو `FirstSetupProgressHttpStore` بعد ربط نقطة الخادم المطلوبة، وأن الذاكري للاختبارات/الهيكل غير المربوط فقط. لا تغيير سلوك. |
| `dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs` | إصلاح صغير في `ResumeAsync`: عند غياب اسم عرض المعاينة يُستعمل `DocumentSchoolName` المحفوظ في التقدم ملصقاً للمدرسة بعد الاستئناف (بدل فراغ)؛ بقية السلوك (حفظ قبل تقدّم، تثبيت، منع قفز، تأجيل صريح) كما هو من الموجة 7. |
| `dotnet/src/Pencil2.App/Startup/FirstSetupWizardWindow.xaml.cs` | إضافة استئناف عند الفتح: منشئان اختياريان بـ(`resumeTenantId`, `resumeLoginCode`)؛ عند `Loaded` تُستدعى `ResumeAsync` وتُهمَل الاستجابة المتأخرة بعد الإغلاق (جيل النموذج). بدون هوية استئناف يبقى السلوك السابق تماماً. الـXAML لم يتغير. |
| `dotnet/tests/Pencil2.App.Tests/Pilot/FirstSetupProgressHttpStoreTests.cs` | **جديد.** 17 حالة (انظر الأوامر). `ActivationWizardTests.cs` القائمة لم تُعدَّل (26 حالة ما تزال كما هي). |

لم أعدّل أي ملف مشترك ممنوع (`LoginWindow`/`LoginViewModel`، `Strings.resx`، `ServerPilotOptions`، `AppComposition`، csproj، `InvitationContracts.cs`، ولا ملفات خادم). العقد مع الوكيل 3 بقي `InvitationContracts` القائمة كما هي (معاينة/تفعيل، `X-School-Code`، معرف العملية في الجسم، 401 موحد، إعادة نفس العملية بنفس الإيصال) — لم أخترع أي مسار خادم قائم ولم أحرّر أي ملف خادم.

## قرارات التصميم

1. **مخزن تقدم فوق البوابة، لا احتياطي أبداً.** `FirstSetupProgressHttpStore` ينفّذ الواجهة القائمة `IFirstSetupProgressStore` (`LoadAsync`/`SaveAsync` داخل مؤسسة واحدة محددة بالترويسة المثبتة). عند أي فشل (حالة غير متوقعة، نقل، JSON تالف، خطوة مجهولة) يرمي `FIRST_SETUP_PROGRESS_UNAVAILABLE` برسالة عربية ثابتة بلا جسم رد ولا تفاصيل؛ النموذج يحوّلها لرفضه الموحّد ولا يتقدّم. **لا سقوط لذاكرة ولا لملف محلي ولا لمؤسسة أخرى** — والأهم أن النوع غير مسجّل في أي تركيب، فلا أثر إنتاجي ما دام معطّلاً.
2. **فرض التثبيت قبل الشبكة وبعدها.** `LoadAsync` برمز غير قابل للتطبيع أو `tenantId` فارغ يعيد «لا تقدّم» بلا أي نداء شبكة (لا يُجسّ نبض قاعدة مدرسية بلا رمز صالح). كل طلب يحمل `X-School-Code` = الرمز المطبّع المثبت و`X-App-Version` (نمط البوابة). الرد يُتحقق منه: `TenantId` + الرمز المطبّع يجب أن يطابقا المطلوب وإلا `FirstSetupProgressStoreMismatchException` (`FIRST_SETUP_SCHOOL_MISMATCH`) ولا يُعاد أي تقدم غريب للمستدعي — حتى لو أعاد خادم مخترق/مختلط تقدم مدرسة أخرى (مثبت باختبار «rogue»).
3. **دلالات الحالات المطلوبة من نقطة الخادم** (موثّقة في ترويسة الملف كعقد مطلوب، غير موجودة اليوم): `GET` ← 200 wire / 404 لا تقدم؛ `PUT` ← 200 wire المخزّن، **409** عند وجود صف لنفس المستأجر برمز مختلف (الصف المخزّن يبقى دون تغيير)؛ الجسم `FirstSetupProgressWire` بنفس حقول `FirstSetupProgress` والخطوات بأسمائها. رفض التبديل يتحقق على العميل أيضاً في الاتجاهين (طلب ورد) فلا يعتمد على حسن سلوك الخادم وحده.
4. **الحفظ قبل تقدّم الحالة محفوظ في النموذج كما في الموجة 7** (كل `SaveCandidateAsync` قبل `ApplyProgress`/`CurrentStep`)، وأثبته اختبار جديد بفشل PUT: الخطوة لا تتقدم والصف المخزّن السابق يبقى، ثم إعادة نفس معرف العملية تنجح بعد زوال الفشل.
5. **الاستئناف بعد إعادة تشغيل محاكاة على مستوى العقد:** في الاختبارات، «إعادة التشغيل» = عميل HTTP ومخزن ونموذج وبوابة جديدة كلياً فوق خادم وهمي واحد يحتفظ بالصفوف (محاكاة قاعدة المؤسسة الهدف). يُستأنف عند كل حدّ خطوة (DocumentIdentity…Completed) دون إعادة معاينة/تفعيل (عدّادات البوابة الثانية صفر) ودون ازدواج عضو الفريق، ويُستكمل حتى الاكتمال من الحالة المستأنفة. هذا إثبات عقدي لا إثبات قاعدة حقيقية (انظر الفجوات).
6. **نافذة الاستئناف عند الفتح:** أضفت للنافذة المملوكة منشئاً اختيارياً بهوية الاستئناف (من لقطة جلسة الدخول عند المنسّق) فيستأنف على `Loaded`؛ غيابه = سلوك سابق. النموذج نفسه يرفض أي تقدم غريب/مفقود بنفس الرسالة الموحدة ويترك الحالة دون مساس.
7. **بلا أسرار في المخزن أو الحالة العامة:** الـwire لا يحمل توكناً ولا كلمة مرور ولا جلسة؛ الاختبار يفحص كل أجسام الطلبات المسجلة وخصائص النموذج النصية العامة والصف المخزّن ورسائل الأخطاء المُبلَّغة عن الرموز السرية الثلاثة الاصطناعية، إضافة لرفض خادم يعيد صدى الأسرار في جسم خطأ (الجسم يُهمَل).
8. **تعطيل افتراضي بأربع طبقات قائمة/جديدة:** خيار النموذج الافتراضي `false` (مثبت بلا أي نداء بوابة/شبكة)، `ServerPilot:FirstSetupEnabled` غائب من `appsettings.json` وافتراضه البرمجي `false` (موجود أصلاً منذ الموجة 7 في `ServerPilotOptions.cs:52,110` — تحققت ولم أحرّره)، المخزن الجديد غير مسجّل، ونقطة خادم التقدم غير مapped أصلاً. حتى لو رُبط المخزن سهواً بلا خادم كان الفشل مغلقاً بلا تقدم.

## الأوامر الدقيقة والنتائج الحقيقية

كل التشغيلات بمسار آثار معزول حتى لا تلمس الخرج القانوني، و`-p:XunitMaxParallelThreads=1`، و`PENCIL2_REQUIRE_POSTGRES_TESTS=1` في البيئة (على الرغم أن هذه الاختبارات لا تحتاج PostgreSQL):

```text
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj \
  --filter "FullyQualifiedName~ActivationWizardTests|FullyQualifiedName~FirstSetupProgressHttpStoreTests" \
  --nologo -v minimal --artifacts-path "%TEMP%\opencode\wave8-agent4-artifacts" -p:XunitMaxParallelThreads=1
```

| المحاولة | النتيجة الحقيقية |
|---|---|
| 1 (test كامل بالبناء) | **فشل بناء:** خطأ واحد CA1822 في ملفي الجديد (`Code` خاصية غير ثابتة بلا بيانات) — أُصلح بجعلها `static` ولم يُخفَ شيء. |
| 2 (test كامل) | **Exit 1 بلا مخرجات ظاهرة** (تعارض testhost في مسار الآثار المشترك ظاهرياً). لم أستعمل نتيجتها. |
| 3 (build منفصل لنفس المشروع والمسار) | **Build succeeded، 0 أخطاء**، مع 4 تحذيرات `MSB3026` (إعادة محاولة نسخ `xunit.abstractions.dll` مقفل بـtesthost سابق 22200 داخل مجلد آثارنا نفسه)؛ عند التحقق التالي لم يعد ذلك الـPID موجوداً، وخرجت DLL الاختبارات. |
| 4 (test --no-build، النهائي) | **Passed 43, Failed 0, Skipped 0, Total 43** (زمن تنفيذ الاختبارات المعلن 170ms). أي: 26 حالة `ActivationWizardTests` القائمة + **17 جديدة** (نظرية من 6 حالات لحدود الاستئناف الستة + 11 Fact: معرف عملية التفعيل بعد إعادة التشغيل، تعطيل افتراضي بلا نداءات، فشل تفعيل موحد بلا حفظ، معاينة فاشلة بلا تثبيت/حفظ، فشل حفظ بلا تقدم، تقدم غريب لا يُطبَّق وحفظه مرفوض، wire غريب من خادم مروّغ مرفوض، تأجيل استيراد صريح على الـwire ثم إلغاؤه باعتماد، خطوة مجهولة تفشل مغلقة، رمز/مستأجر غير قابلين للتوجيه بلا شبكة، ترويسات مثبتة وغياب أسرار شامل). |
| 5 (انحدار مجاور --no-build) | `--filter "...~MultiSchoolSessionTests|...~SetupViewModelTests|...~UsersAdminViewModelTests"` ← **Passed 31, Failed 0, Skipped 0** (2s). |

- **لم تُبنَ النسخة القانونية**: بُني `Pencil2.App`/`Pencil2.App.Tests` داخل `%TEMP%\opencode\wave8-agent4-artifacts` فقط. وفق تعليمات الموجة (لا بناء للخرج القانوني إن كان مقفلاً) لم أبنِ `dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.exe` بنفسي؛ على المنسّق إغلاق التطبيق الجاري إن كان مقفلاً ثم `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj` قبل الاستعمال اليومي.
- **PostgreSQL: صفر حالات** (لا تخطٍّ مخفي داخل النتائج أعلاه: لا اختبار PG في المرشحين). لم أُنشئ عنقوداً ولم ألمس ثنائيات PG19 في `%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin`. السبب الصادق: نقطة تقدم الخادم غير موجودة بعد فلا سطح PG حياً لإثباته على مستوى العقد؛ اختبارات PG الحية واجب نقطة الخادم عند تنفيذها (رقعة المنسّق 1). لم أشغّل O06 إطلاقاً.

## الثغرات المتبقية (صادقة)

1. **نقطة خادم التقدم غير موجودة:** لا مسار ولا جدول ولا دور محدود؛ المخزن العميل جاهز عقدياً وسيفشل مغلقاً (غير متاح) حتى يربطها المنسّق/الوكيل 3. لا ادّعاء ربط HTTP↔قاعدة كامل.
2. **ربط مصادقة نقطة التقدم غير محسوم:** العميل لا يرسل توكن دعوة ولا كلمة مرور ولا مصادقة مخترعة؛ على الخادم تقريره (إثبات مربوط بعملية التفعيل نفسه أو جلسة مدير بعد الدخول) قبل أي تمكين، مع حدّ مصدر (درس S1/S7). حتى يُحسم يبقى المخزن غير مربوط.
3. **لا مدخل دخول ولا تسجيل تركيب:** متعمد (ملفات مشتركة للمنسّق)؛ النافذة غير قابلة للفتح من أي مسار حالي حتى رقعة المنسّق 2.
4. **مفاتيح resx غائبة:** الثوابت العربية الاحتياطية في النموذج عاملة؛ الاكتمال الترميزي برقعة المنسّق 3.
5. **خطوة الفريق تسجّل النية فقط** (أسماء/أدوار/معرفات عملية)؛ إنشاء الحسابات الحقيقية يبقى لإدارة المستخدمين بعد دخول المدير بنفس معرفات العملية (كما في الموجة 7). وزر «تسجيل الاستيراد المعتمد» في النافذة ما يزال يولّد معرفاً مؤقتاً (تعليق PROVISIONAL قائم) حتى يمرّر المنسّق معرف آخر محاولة معتمدة حقيقية.
6. **الهوية البصرية الحقيقية** (شعار/ختم/توقيع) خارج المعالج قبل الجلسة كما في الموجة 7، و`FullName` المدير لا يُجمع في النافذة (يُرسل `null` مقبولاً عقدياً).
7. **نتائج S1–S10:** لا جديد في ملفاتي؛ S4 أُصلح في الموجة 7. الـwire/المخزن الجديدان لا يضيفان سطحاً مكشوفاً (غير mapped وغير مسجلين)، ووثّقت قيد حدّ المصدر في رقعة الخادم أعلاه.

## رقع المنسّق المطلوبة للملفات المشتركة (دقيقة)

### رقعة 1 — نقطة خادم التقدم (Pencil2.Server + مسار الوكيل 3؛ أنا لم أحرّر أياً منها)
في التكوين الذي يربط الدعوات حالياً (`MapInvitationEndpoints` خارج خط مستأجر `TenantAuthentication`، خلف `Invitations:Enabled=false` الافتراضي وحدّ مصدر `AuthEndpointProtection`):
- أضف `GET`/`PUT` على المسار الثابت `FirstSetupProgressHttpStore.RequiredProgressPath` = `api/v1/auth/invitations/first-setup/progress` (لا مسار آخر)، **داخل نفس بوابة الدعوات** فلا توجد مسارات أثناء التعطيل، وباستثناء تجاوز (bypass) محصور بهذا البادئ فقط إن لزم من وسيط المستأجر.
- التوجيه بالرمز المطبّع من `X-School-Code` وحده (تماماً واحداً وإلا 400 قبل أي قاعدة)؛ `tenantId` (query في GET / حقل الجسم في PUT) يجب أن يطابق المستأجر المحلول من السجل وإلا 409 `FIRST_SETUP_SCHOOL_MISMATCH`.
- خزّن صفاً واحداً لكل مستأجر **داخل قاعدة المؤسسة الهدف نفسها** (هوية داخلية مثبتة في تلك القاعدة، جدول `server_first_setup_progress` مثلاً بالحقول: tenant_id, login_code_normalized, payload JSON كامل الـwire، updated_at)؛ GET بلا صف ← 404؛ PUT لصف قائم برمز مختلف ← 409 والصف يبقى؛ PUT ناجح ← 200 بنفس الـwire المخزّن. الحفظ مع سجل معرف العملية في معاملة واحدة داخل تلك القاعدة.
- **قرّر ووثّق ربط المصادقة قبل التمكين** (لا تقبل PUT/GET مجهولين عاريين): إما إثباتٌ مربوط بعملية التفعيل المستهلكة نفسها لما قبل الدخول، أو جلسة مدير عادية بعد الدخول مع فصل تدفق (تفعيل ← دخول ← استئناف). لا تنشئ جلسة من هذه النقاط، ولا تسجّل الجسم (يحوي أسماء أشخاص ومعرفات عمليات فقط — توسّع الحذر من S10/T25) ولا تقبل اسم قاعدة/اتصال من العميل.
- بعد التنفيذ: اختبارا قبول حيان إلزاميان على PG19 (استئناف بعد إعادة تشغيل عميل فوق قاعدة حقيقية لكل خطوة، ورفض حفظ/قراءة متقاطع الرمزين) — لم أستطع إثباتهما اليوم لأن النقطة غير موجودة.

### رقعة 2 — مدخل الدخول والتسجيل المشترك (التطبيق)
- `dotnet/src/Pencil2.App/Startup/LoginViewModel.cs` بعد `IsSchoolCodeVisible` (السطر 147): أضف `public bool IsFirstSetupVisible => IsPilotMode && _pilotSession!.Options.FirstSetupEnabled;`
- `dotnet/src/Pencil2.App/Startup/LoginWindow.xaml` داخل StackPanel الأزرار (الأسطر 46–52) بعد زر «دخول»: زر `Content="تفعيل مؤسسة جديدة"`، `Visibility="{Binding IsFirstSetupVisible, Converter={StaticResource Ui.BoolToVisibility}, FallbackValue=Collapsed}"`، `Click="FirstSetup_Click"`.
- `dotnet/src/Pencil2.App/Startup/LoginWindow.xaml.cs`: أضف `FirstSetup_Click` — انسخ `ServerUrlBox.Text`/`SchoolCodeBox.Text` إلى خصائص النموذج كما في `Login_Click`، تحقق بـ`ServerPilotOptions.TryValidateAuthorizedBaseUrl` (نفس نمط `LoginPilotAsync`) وإن فشل اعرض خطأ النموذج واخرج قبل أي شبكة؛ ابنِ `new PilotFirstSetupGateway(options, serverUri)` و`new FirstSetupProgressHttpStore(options, serverUri)` (**لا** `InMemoryFirstSetupProgressStore` إنتاجياً) و`FirstSetupWizardViewModel(..., new FirstSetupWizardOptions(options.FirstSetupEnabled), _viewModel...المحلي)`؛ ثم `new FirstSetupWizardWindow(vm, resumeTenantId, resumeLoginCode).ShowDialog()` حيث `(null, null)` للبدء الجديد، أو (`PilotSessionState.School?.TenantId`, `PilotSessionState.School?.LoginCode` — الخاصية `PilotSessionState.cs:90`) عند إعادة الفتح بعد دخول المدير للاستئناف التلقائي (منفّذ في نافذتي المملوكة). إغلاق بـ`DialogResult=true` (اكتمل) ← تابع مسار الدخول العادي (التفعيل لا يصدر جلسة).
- لا حاجة لأي تعديل `ServerPilotOptions` (المفتاح `ServerPilot:FirstSetupEnabled` مربوط افتراضياً `false` في `ServerPilotOptions.cs:52,110` أصلاً) ولا إضافة مفتاح إلى `appsettings.json`.

### رقعة 3 — مفاتيح resx (Strings.resx بعد `Pilot.SchoolCodeLabel` السطر 768، وبالمقابل في Strings.fr.resx)
أضف مفاتيح `Pilot.FirstSetup.*` بنفس القيم العربية الاحتياطية في النموذج (`Title, StepOf, Of, CompletedTitle, FinalDone, FinalSummary, ImportDeferredSummary, TeamSummary, Step.Verify, Step.Documents, Step.Calendar, Step.Team, Step.Import, Step.Final, CodePinned, TokenRequired, CodeInvalid, PreviewFirst, DirecteurUserNameRequired, PasswordsMismatch, PasswordTooShort, ActivationUnavailable, OutOfOrder, StepViaActivation, ImportExplicitChoice, DocumentsRequired, SchoolYearInvalid, CycleRequired, TeamFieldsRequired, TeamRoleInvalid, SaveRejected, SaveUnavailable, Disabled, PreviewRejected, ActivationRejected, ResumeRejected, Role.Directeur`) + مفتاح جديد `Pilot.FirstSetup.Open` لزر رقعة 2. كلها اختيارية تشغيلياً (الثوابت عاملة) لكنها لاكتمال الترميز؛ الترجمة الفرنسية بيد مالك التعريب.

### رقعة 4 — إعادة بناء الخرج القانوني
بعد دمج الرقع: أغلقوا تطبيق `Pencil2.App` الجاري إن قفل الملفات ثم `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj` (الخرج القانوني الوحيد) وتأكدوا أن `Pencil2.App.exe` محدّث. أنا بنيت فقط داخل `%TEMP%\opencode\wave8-agent4-artifacts`.

## تنبيه الخادم

لم أحرّر أي ملف `Pencil2.Server`/`Pencil2.Contracts` في الموجة 8، فلا إعادة نشر ناشئة عن ملفاتي. لكن تنفيذ رقعة 1 يلمس خادم `Pencil2.Server`؛ عندها — ووفق `AGENTS.md` — يجب **إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق** قبل أن تسري أي تغييرات خادم. **لم يتم أي نشر هنا**، والميزة معطّلة افتراضياً في كل طبقاتها.

## تعارضات ADR والقرارات

- **ADR-0003:** لا تعارض؛ لا اتصال قاعدة مباشر من العميل، لا وضع إنتاجي ثانٍ، SQLite للاختبارات فقط (اختباراتي بلا قاعدة أصلاً بهاندلر وهمي). تعديل افتراض المدرسة الواحدة يبقى المقترح المعروف من الموجة 1.
- **ADR-0004:** لا تعارض؛ أدوار الفريق من `Roles.Labels` (الناظر/الحارس العام/المختص)، المدير وحده يفعّل، ولا دور مدير إضافي من المعالج.
- **D01–D08 كلها مفتوحة**؛ لم أمنح اعتماداً ولا توقيعاً. الدفعة 13 لم تُفتح. حدود loopback/PG19 لم تُستعمل لأن لا اختبارات قاعدة في هذا المسار اليوم — والسبب موثّق أعلاه بلا إخفاء.
