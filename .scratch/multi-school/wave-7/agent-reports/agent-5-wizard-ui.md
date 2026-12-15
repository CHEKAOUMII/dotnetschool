# تقرير الوكيل 5 — واجهة معالج الإعداد الأول بالعربية (المسار 5/6)

14 ديسمبر 2026 · بيانات اصطناعية فقط (`DEMO-A`/`DEMO-B`) · تجربة محلية معزولة ·
الميزة 14 **معطّلة افتراضياً** ولا تتغير بها أي سلوكيات إنتاجية ·
لا اعتماد D01–D08 ولا D03، لا توقيع مراجع رسمي، لم تُفتح الدفعة 13،
لا نشر ولا اتصال إنتاج ولا بيانات حقيقية، بلا أي كتابة git.

## الملفات المملوكة المنشأة (جديدة فقط، لم يُمسّ أي ملف مشترك)

| الملف | المحتوى |
|---|---|
| `dotnet/src/Pencil2.App/Services/Pilot/PilotFirstSetupGateway.cs` | عقدا بوابة سطح المكتب: `IFirstSetupGateway` (معاينة/تفعيل) و`IFirstSetupProgressStore` (ختم التقدّم) + تنفيذ `PilotFirstSetupGateway` فوق `PilotTransport` + البديل المزوّر الذاكري `InMemoryFirstSetupProgressStore` + سجلات الختم (`FirstSetupPreview`، `FirstSetupStep`، `FirstSetupProgress`، `FirstSetupTeamMember`) |
| `dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs` | آلة حالة المعالج: الخطوات مرتبة، رفض القفز، تثبيت المؤسسة، تأجيل استيراد صريح، تحقق نهائي، تسجيل بمعرف عملية متماثل الخمول (idempotent) |
| `dotnet/src/Pencil2.App/Startup/FirstSetupWizardWindow.xaml` (+`.xaml.cs`) | نافذة عربية RTL بلوحات لكل خطوة، صناديق كلمة مرور تُفرَّغ فور القراءة بنمط `LoginWindow`، إغلاق بـ`DialogResult=true` عند الاكتمال فقط |
| `dotnet/tests/Pencil2.App.Tests/Pilot/ActivationWizardTests.cs` | 26 حالة اختبار ببوابة مزوّرة ومخزن ذاكري وخادم HTTP وهمي (لا تعديل على ملف المشروع) |

`dotnet/src/Pencil2.App/appsettings.json` لم يُمسّ (`ServerPilot.Enabled` يبقى `true`).
الملفات المشتركة الظاهرة معدّلة في `git status` (`LoginViewModel.cs`، `LoginWindow.xaml`،
`Strings.resx`) هي عمل سابق غير ملتزم قبل بدء هذا المسار؛ قُرئت للنمط فقط ولم تُحرَّر هنا.
ملف `dotnet/src/Pencil2.Contracts/InvitationContracts.cs` ومسارات الخادم من عمل المسار 4
المحاذي؛ رُبطت البوابة بهما كما هي (انظر «مطابقة عقد المسار 4» أدناه).

## قرارات التصميم

1. **تعطيل افتراضي حقيقي.** `FirstSetupWizardOptions(bool FirstSetupEnabled = false)` في ملف
   النموذج (ملف مملوك، لا تعديل على `ServerPilotOptions.cs` المشترك). عند التعطيل كل مدخل
   (`PreviewAsync`/`ActivateAsync`/`CompleteStepAsync`/`DeferImportAsync`/
   `RecordApprovedImportAsync`/`AddTeamMemberAsync`/`ResumeAsync`) يعيد `false` برسالة عربية
   ولا يلمس البوابة ولا المخزن — مُثبت باختبار بعدّادات صفرية. المنسّق يضيف خيار
   `ServerPilot:FirstSetupEnabled` (انظر ملاحظات الدمج)؛ حتى ذلك الحين لا مدخل من شاشة الدخول.
2. **الخطوات بالترتيب.** `VerifyAndActivate ← DocumentIdentity ← CalendarAndCycles ← Team ←
   Import ← FinalVerification ← Completed`. الإكمال مسموح للخطوة الحالية فقط أو إعادة
   إكمال خطوة سابقة مكتملة؛ أي خطوة أمامية مرفوضة ("أكمل الخطوات بالترتيب") وحال المخزن
   تبقى كما هي. خطوة الاستيراد العامة مرفوضة: لا بد من اختيار صريح (تأجيل أو تسجيل معتمَد).
3. **التثبيت بنمط T05.** المعاينة الناجحة تثبّت `TenantId` + رمز الدخول المطبّع
   (`LoginCode.Normalize`) واسم العرض. تحرير حقل الرمز بعد التثبيت لقيمة مختلفة يُرفض ويُعاد
   الحقل لقيمة التثبيت مع رسالة عربية؛ كل الأفعال اللاحقة تستعمل المثبّت لا الحقل.
   الطريق الوحيد لتبديل المؤسسة هو `Reset()` الصريح الذي يُبطل أي رد متأخر
   (عدّاد جيل داخلي، بنمط لقطة جلسة `PilotSessionState`) ولا يمسّ تقدّم المؤسسة السابقة خادمياً.
4. **المعاينة قبل أي كتابة.** التفعيل بلا معاينة ناجحة مرفوض محلياً (صفر استدعاءات للبوابة).
   رد المعاينة برمز مختلف عن المدخل يُعامل كرفض موحّد بلا تثبيت.
5. **خمول بمعرف العملية.** معرف تفعيل واحد يُولّد عند المعاينة ويُعاد استعماله في كل محاولة
   إعادة (لا يتجدد بالنقر). كل خطوة/تأجيل/عضو فريق/اعتماد استيراد يحمل معرف عملية؛ تكرار
   المعرف نفسه لا-فعل ناجح بلا أي تكرار حالة أو مستخدمين، والتقدم يُحفظ في المخزن
   **قبل** تقدّم الحالة المحلية (إن رفض المخزن كتبةً لا تتقدم الواجهة).
6. **الاستيراد المؤجل صريح.** `DeferImportAsync` يغلق الخطوة بعلم `ImportDeferred=true`
   دون اعتماد أي استيراد؛ `RecordApprovedImportAsync` يسجل عملية الاستيراد المعتمدة مرة
   واحدة ويمكنه استرجاع التأجيل من شاشة التحقق النهائي.
7. **التخزين داخل مؤسسة الهدف فقط (ختم التقدّم).** `IFirstSetupProgressStore.LoadAsync/
   SaveAsync` بسجل `FirstSetupProgress` مربوط بمؤسسة واحدة (`TenantId`+`LoginCode` مثبّتان
   في المنشئ). البديل الذاكري يرفض حفظاً برمز مخالف لرمز المخزّن لنفس المؤسسة
   (`FirstSetupProgressStoreMismatchException`، رمز `FIRST_SETUP_SCHOOL_MISMATCH`) ويبقي
   المخزّن كما هو — نفس قاعدة خدمة الموجة 6 المعزولة `IsolatedSetupWizardStateService`.
   الاستئناف (`ResumeAsync`) بلا تقدّم مطابق يُرفض برسالة موحّدة ولا يطبّق تقدّماً غريباً.
8. **فريق العمل بلا كلمات مرور.** سجل العضو يحمل الاسم واسم المستخدم والدور ومعرف العملية
   فقط؛ إنشاء الحسابات الحقيقي يبقى لإدارة المستخدمين بالمدير بعد الدخول العادي، وعلى
   التنفيذ الحقيقي إعادة استعمال معرف عملية العضو نفسه (ختم الوثيقة بالتفصيل أدناه).
   الأدوار المعروضة هي `censeur`/`surveillant`/`specialiste` بملصقات `Roles.Labels`
   (الناظر/الحارس العام/المختص)؛ المدير هو المُفعِّل نفسه ولا يُضاف من خطوة الفريق.
9. **أسرار لا تُشاهَد.** الرمز وكلمة المرور لا حقل عام لهما في النموذج؛ يُمرَّران كمعاملات
   وتُفرَّغ صناديق الإدخال فور القراءة. سجلات الطلب/بيانات الاعتماد تطبع `<redacted>`
   (ونفس الشيء في عقود المسار 4). البوابة لا تسجّل شيئاً أصلاً، وأجساد أخطاء الخادم تُهمَل
   غير مقروءة فلا تصل أي رسالة خادم إلى حالة قابلة للملاحظة. اختبار انعكاسي يمسح كل خصائص
   النموذج النصية العامة والتقدم والأخطاء المُبلَّغة عن الرموز السرية الاصطناعية.
10. **العربية بثوابت مع طبقة resx اختيارية.** النموذج يستعمل مفاتيح `Pilot.FirstSetup.*`
    عبر `ILocalizer.TryGetString` عند وجوده وإلا الثابت العربي في الكود (نمط
    `UsersAdminViewModel`/`SetupViewModel` الحالي). مفاتيح resx المطلوبة مدرجة أدناه للمنسق.

## مطابقة عقد المسار 4 (InvitationContracts + InvitationEndpoints)

الملف كان غائباً عند بدء المسار فبُنيت البوابة أولاً على شكل موثّق، ثم هبط المسار 4 أثناء
العمل فأعدتُ ربط البوابة بالعقود الحقيقية (ملفي المملوك فقط) وأبقيت اختلافات سطحية موثّقة:

| البند | ما يفترضه المسار 4 فعلياً | معالجة البوابة هنا |
|---|---|---|
| المسارات | `POST /api/v1/auth/invitations/preview`, `/activate` | نفس الثوابت العامة `PreviewPath`/`ActivatePath` — تطابق تام |
| طلب المعاينة | `InvitationPreviewRequest(InvitationToken)` | يُرسل كما هو؛ الاسم `invitationToken` لا `token` |
| رد المعاينة | `(TenantId, LoginCode, SchoolDisplayName, InvitationId, ExpiresAtUtc)` غير القابلة للغياب | يُربط بـ`FirstSetupPreview`؛ `SchoolDisplayName` ← اسم العرض؛ `InvitationId` لا يُخزَّن محلياً (لا حاجة له) |
| طلب التفعيل | `InvitationActivationRequest(InvitationToken, OperationId, UserName, FullName?, Email?, NewPassword)` — معرف العملية **في الجسم** | يُرسل في الجسم، ويُعكَس أيضاً كترويسة `X-Operation-Id` بنمط العميل التجريبي؛ الجسم هو المرجع. `FullName` اختياري: النموذج الحالي لا يجمع اسماً كاملاً فيُرسَّل `null` (على المنسّق إضافة الحقل إن أراد) |
| رد التفعيل | `InvitationActivationResponse(TenantId, LoginCode, Status, UserId, UserName)` بلا حقل نتيجة | `Status == "Active"` + تطابق الرمز/المؤسسة ⇒ `Activated`. **إعادة نفس العملية تجيب بنفس الإيصال 200** فلا تمييز بين نجاح أول وإعادة؛ النموذج يعاملهما واحداً (تقدم مرة واحدة، بلا حساب ثانٍ). إن قرر الخادم ردّ 401 عند الإعادة فالبوابة سترفض والنموذج لن يتقدم — يجب تأكيد سلوك الإيصال المكرر من المنسّق |
| الرفض الموحّد | 401 `INVITATION_INVALID`، و400 `INVALID_INPUT`، و503 `INVITATION_UNAVAILABLE` | الكل ينهار إلى `Rejected` واحد بلا قراءة الجسم (لا تمييز تسريب). أثر جانبي موثّق: حالة 503 (منفذ غير مربوط) لا تظهر للمستخدم كسبب مختلف — رسالة عربية عامة وإعادة المحاولة آمنة بنفس معرف العملية |
| رفض آخر-عملية | 401 موحّد | مطابق: `Rejected` بلا لمس كلمة الفائز |

## الأوامر المنفّذة والنتائج الحقيقية

كل الأوامر بنفس مسار الآثار المعزول حتى لا تلمس خرج التطبيق القانوني المقفل بعملية
`Pencil2.App` الجارية (PID 30756 منذ 15:05؛ لم تُقتل — قد تحوي عملاً غير محفوظ):

```text
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj \
  --filter "FullyQualifiedName~ActivationWizardTests" --nologo -v minimal \
  --artifacts-path "C:\Users\cheka\AppData\Local\Temp\opencode\wizard-artifacts"
```

- المحاولة 1 (مسار افتراضي): `Passed 25, Failed 0` لم تُكتب، بل فشل التجميع أولاً
  (`HttpClient` بلا `using`، تظليل خاصية `LoginCode` لنوع `LoginCode`، أنواع أوامر
  `ICommand` بلا `ExecuteAsync`، قاعدتا CA1822) ثم فشل نسخ الخرج القانوني
  (`MSB3021/MSB3027`، الملفات مقفلة بالعملية الجارية). عولجت أخطاء التجميع في ملفاتي.
- تشغيل المسار الأول بالآثار المعزولة: `Passed 25, Failed 1, Skipped 0, Total 26`
  (فشل توقّع اختبار خاطئ مني: البوابة المزوّرة حفظت الحساب خادمياً قبل انقطاع الاتصال
  فالصحيح توقّع 1 لا 0؛ صُحّح الاختبار).
- **التشغيل النهائي بعد ربط عقد المسار 4: `Passed 26, Failed 0, Skipped 0, Total 26`
  (Duration 215 ms لزمن الاختبارات).**
- انحدار مجاور في نفس الجلسة:
  `--filter "FullyQualifiedName~MultiSchoolSessionTests|FullyQualifiedName~SetupViewModelTests|FullyQualifiedName~UsersAdminViewModelTests"`
  ← **`Passed 31, Failed 0, Skipped 0` (1 s)**.
- بناء التطبيق عبر الآثار المعزولة نجح (`Pencil2.App -> ...\wizard-artifacts\bin\...\Pencil2.App.dll`)
  بلا تحذيرات. **إعادة بناء الخرج القانوني لم تتم** لأن التطبيق الجاري يقفل ملفاته؛
  يلزم إغلاقه ثم `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj` قبل الاستعمال اليومي (فجوة موثّقة أدناه).

تغطية الاختبارات (أرقام الحالات): تعطيل افتراضي بلا لمس البوابة/المخزن (1)، تدفق مرتب
حتى الاكتمال مع تأجيل صريح وعضو فريق (1)، استئناف عند كل خطوة من الخمس مع عدم تكرار
العضو بعد الاستئناف (5 نظريات)، رفض القفز وبقاء المخزن (1)، تقدّم أ لا يُطبَّق على ب
وختم المخزن يرفض التبديل (1)، حظر تغيير الرمز منتصف المعالج واستعمال المثبّت في التفعيل (1)،
تكرار خطوة بنفس المعرف بلا ازدواج (1)، إعادة تفعيل بنفس المعرف وإيصال «مستهلَك سلفاً»
بلا حساب ثانٍ (1)، تفعيل بلا معاينة بصفر كتابات (1)، معاينة منتهية/مجهولة/خاطئة
الرمز برسالة موحّدة حرفياً بلا تثبيت ولا حساب (3 نظريات)، رفض تفعيل موحّد بلا أثر (1)،
معاينة برمز آخر مرفوضة (1)، رد متأخر بعد `Reset()` يُهمَل (1)، مسح الأسرار من الحالة
العامة والتقدم والأخطاء (1)، ملصقات الخطوات والأدوار العربية (1)، اتساق HTTP:
401/404/410/403 كلها رفض واحد بلا صدى للأسرار حتى لو أعاد الخادم صدى في جسم الخطأ (4 نظريات)،
ترويسات `X-School-Code`/`X-Operation-Id` وقبول إيصال `Active` (1).

## فجوات وتخطّيات صادقة

- **الخرج القانوني لم يُبنَ**: العملية الجارية تقفل ملفات `bin/Debug/net10.0-windows`.
  لم أوقفها. على المنسّق/المستخدم إغلاق التطبيق ثم إعادة بناء
  `dotnet/src/Pencil2.App/Pencil2.App.csproj` (نفس أمر AGENTS).
- **لا ربط إنتاجي**: لا مدخل من شاشة الدخول، لا تسجيل خدمات، لا خيار تكوين — كلها للمنسّق
  أدناه. النافذة غير قابلة للفتح من أي مسار حالي، والسلوك الافتراضي معطّل أصلاً.
- **ختم التقدّم الحقيقي غير موجود**: البديل الذاكري يفقد كل شيء بإعادة التشغيل ولا يعبر
  الأجهزة. نقطة النهاية الحقيقية داخل قاعدة المؤسسة الهدف مسؤولية المسار 4/المنسّق
  (انظر الختم الدقيق أدناه).
- **خطوة الفريق تسجّل النية فقط**: الأعضاء يُخزَّنون كسجلات بمعرفات عملية؛ إنشاء حساباتهم
  الحقيقية بأدوارهم وكلمات مؤقتة يبقى على `UsersAdminViewModel`/خدمة الحسابات بعد دخول
  المدير، ويجب أن يستعمل معرف عملية العضو نفسه ليتحقق عدم التكرار عند الاستئناف.
- **الهوية والشعار الحقيقيان**: خطوة الوثائق تجمع النصوص فقط؛ الشعار/الختم/التوقيع يبقون
  على خدمة `PilotSchoolIdentitySettingsService` الحالية عند ربط المنسّق (لم تُستدعَ هنا
  لأن المعالج يعمل قبل أي جلسة دخول).
- **زر تسجيل الاستيراد المعتمد في النافذة توليدي مؤقت**: يمرّر معرفاً جديداً؛ الربط
  الحقيقي يمرّر معرف عملية آخر محاولة استيراد معتمدة من مركز الاستيراد (تعليق في الكود).
- **لا خطوة رجوع بصرية**: إعادة إكمال خطوة سابقة مدعومة في النموذج، لكن النافذة تعرض
  الخطوة الحالية فقط بلا تنقّل خلفي؛ متروك لقرار المنسّق إن أراد تنقّلاً.
- **`FullName` المدير لا يُجمع**: يُرسل `null` مقبولاً في العقد؛ إضافة حقل اسم كامل
  لخطوة التفعيل قرار منسّق.
- **تمييز 503 عن الرفض الموحّد**: البوابة تدمجهما؛ إن أراد المنسّق رسالة «غير متاح حالياً»
  مميزة فذلك تغيير بوابة واحد موثّق.
- لم تُشغَّل اختبارات PostgreSQL (لا حاجة: المكونات نقية والبوابة HTTP وهمية)؛ لم يُشغَّل
  O06 إطلاقاً، ولم تُلمَس ثنائيات PostgreSQL 19 في `%TEMP%`.

## ملاحظات الدمج للمنسّق (بالترتيب)

1. **خيار التكوين (مشترك، لم أحرّره):** في `ServerPilotOptions` أضف
   `public bool FirstSetupEnabled { get; init; }` واربطه في `FromConfiguration` بـ
   `FirstSetupEnabled = section.GetValue("FirstSetupEnabled", false)` (الافتراضي `false`
   صراحة)، ثم مرّره: `new FirstSetupWizardOptions(options.FirstSetupEnabled)`.
   لا تضف المفتاح إلى `appsettings.json` افتراضياً؛ التعطيل هو الافتراضي البرمجي.
2. **مدخل شاشة الدخول (مشترك):** زر «تفعيل مؤسسة جديدة» في `LoginWindow.xaml.cs`
   يظهر فقط عند `PilotSessionState.Options.FirstSetupEnabled`، وعند النقر يُفتح
   `FirstSetupWizardWindow` ببوابة `PilotFirstSetupGateway(options, serverBaseUri)`
   ومخزنٍ حقيقي (بند 4)؛ عند إغلاقه بنجاح («فتح لوحة القيادة») يبقى التسجيل بالمسار
   العادي. عند تقسيم التدفق (تفعيل ← دخول ← استكمال) اسمعوا حدث
   `FirstSetupWizardViewModel.ActivationSucceeded` وأغلقوا المعالج، ثم بعد الدخول
   استدعوا `ResumeAsync(tenantId, loginCode)` من لقطة الجلسة لاستكمال الخطوات.
3. **تسجيل الخدمات (مشترك):** سجّلوا `PilotFirstSetupGateway` و`IFirstSetupProgressStore`
   الحقيقي، ولا تسجّلوا `InMemoryFirstSetupProgressStore` في أي تركيب إنتاجي.
   بوابة الحياكة الداخلية (`httpClientFactory`) للاختبارات فقط
   (`InternalsVisibleTo(App.Tests)` قائمة أصلاً).
4. **ختم التقدّم الحقيقي (المسار 4/المنسّق) — العقد الدقيق المطلوب:**
   `IFirstSetupProgressStore.LoadAsync(Guid tenantId, string loginCode, CancellationToken)`
   يعيد `FirstSetupProgress` المخزّن لتلك المؤسسة **داخل قاعدة المؤسسة الهدف** حصراً أو `null`؛
   `SaveAsync(FirstSetupProgress)` يحفظ السجل كاملاً (الحقول: `TenantId`، `LoginCode`
   المطبّع، `CurrentStep`، `CompletedSteps`، `RecordedOperationIds`، `ImportDeferred`،
   `TeamMembers{FullName,UserName,Role,OperationId}`، حقول الوثائق النصية الخمسة،
   `CurrentSchoolYear`، `SelectedCycleCodes`، `UpdatedAtUtc`) ويرفض برسالة
   `BusinessRuleException` برمز `FIRST_SETUP_SCHOOL_MISMATCH` (أو
   `FirstSetupProgressStoreMismatchException`) أي حفظٍ لمؤسسةٍ حُفّظ لها رمز مختلف
   دون تغيير المخزّن. يجب أن يكون الحفظ في معاملة واحدة مع أثر العملية داخل نفس القاعدة.
5. **مفاتيح resx المطلوبة** في `Strings.resx`/`Strings.fr.resx` (كلها اختيارية للتشغيل
   اليومي لأن الثوابت العربية احتياطية، لكنها مطلوبة لاكتمال الترميز): `Pilot.FirstSetup.Title`,
   `.StepOf`, `.Of`, `.CompletedTitle`, `.FinalDone`, `.FinalSummary`,
   `.ImportDeferredSummary`, `.TeamSummary`, `.Step.Verify`, `.Step.Documents`,
   `.Step.Calendar`, `.Step.Team`, `.Step.Import`, `.Step.Final`, `.CodePinned`,
   `.TokenRequired`, `.CodeInvalid`, `.PreviewFirst`, `.DirecteurUserNameRequired`,
   `.PasswordsMismatch`, `.PasswordTooShort`, `.ActivationUnavailable`, `.OutOfOrder`,
   `.StepViaActivation`, `.ImportExplicitChoice`, `.DocumentsRequired`,
   `.SchoolYearInvalid`, `.CycleRequired`, `.TeamFieldsRequired`, `.TeamRoleInvalid`,
   `.SaveRejected`, `.SaveUnavailable`, `.Disabled`, `.PreviewRejected`,
   `.ActivationRejected`, `.ResumeRejected`, `.Role.Directeur`.
6. **خادم الإنتاج:** هذه المسار لم يحرّر أي ملف خادم أو عقود. لكن تغييرات المسارات
   المحاذية في `Pencil2.Contracts`/`Pencil2.Server` (الدعوات) لن تسري على
   `https://nibras.flashhub.net/` إلا بعد إعادة بناء `Pencil2.Server` وإعادة نشره
   بالتنسيق — **لم يتم أي نشر هنا**، وميزة الدعوات الخادمية معطّلة افتراضياً أصلاً
   (`Invitations:Enabled`).
7. **بعد إغلاق التطبيق الجاري** أعيدوا بناء الخرج القانوني وتأكدوا أن `Pencil2.App.exe`
   يحوي السطح الجديد (ملفات الإضافة تُبنى ضمنياً في المشروع؛ لا تعديل csproj مطلوب).

## تعارضات ADR والقرارات

- لا تعارض مع **ADR-0003**: لا وضع إنتاجي ثانٍ، لا اتصال قاعدة مباشر من العميل،
  التقدّم مُصمَّم للحفظ داخل قاعدة المؤسسة الهدف، وSQLite يبقى للاختبارات فقط.
  تعديل افتراض المدرسة الواحدة في ADR-0003 ما يزال **مقترحاً معروفاً** (الموجة 1)
  ولم أتجاوز بِه صمتاً أي شيء.
- لا تعارض مع **ADR-0004**: الأدوار الأربعة بنفس المسميات العربية من `Roles.Labels`،
  المدير وحده يفعّل ويُنشئ، خطوة الفريق لا تقدم دور مدير إضافي.
- **D01–D08 كلها مفتوحة**؛ لم أمنح ولا أدّعي أي اعتماد أو توقيع. اعتمادا D04/D08
  التجريب الاصطناعي السابقان لا علاقة لهما بهذا المسار ولم أستعملهما لهذا.
- الميزة 14 معطّلة افتراضياً في كل طبقاتها هنا (خيار نموذج افتراضي `false`، لا مدخل،
  لا تسجيل) والميزة 15 خارج النطاق تماماً. الدفعة 13 لم تُفتح. حدود PostgreSQL/
  loopback لم تُستعمل لأن لا اختبارات قاعدة هنا.
