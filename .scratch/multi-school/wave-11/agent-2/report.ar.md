# تقرير المسار 2 — مطابقة المواصفة مع التنفيذ الفعلي وفجوات دورة حياة المدرسة (الموجة 11)

**14 ديسمبر 2026 · وكيل مراجعة مستقل (المسار 2 من الموجة 11 — لا يُخلط برقم دفعة تنفيذ) · فحص ساكن فقط: لم أبنِ المشروع ولم أشغّل أي اختبار أو مختبر، ولم أعدّل أي ملف قائم؛ كل المخرجات في `.scratch/multi-school/wave-11/agent-2/`**

**حدود صريحة:** الموجة 10 ما تزال قيد التشغيل (حالة المحادثة `running` عند قراءتها؛ منسّقها في مرحلة التشغيلات النهائية ودمج وصلات أخيرة). الشجرة المشتركة تتغيّر أثناء عملي، ولقطتي الزمنية موثقة أدناه مع مرجع كل دليل. لذلك كل ما يخص الموجة 10 يُقرأ كـ«حالة وسيطة قابلة للتغيّر قبل تسليم منسّقها»، ولا أدّعي أي نتيجة تشغيل لاختبارات الموجة 10 النهائية. لم أفتح الدفعة 13، ولم أمنح أي اعتماد D01–D08 أو توقيعاً، وبقي وضع المكتب (`ServerPilot.Enabled=true`) والميزتان 14/15 معطّلتين افتراضياً كما وجدتهما. لم أعمل أي كتابة git (قرأت `git status --short` لمسارات محددة فقط).

---

## 1. ما فحصته فعلاً (الأدلة)

### القراءة الإلزامية

| المصدر | المسار |
|---|---|
| قواعد المشروع ومتطلبات إعادة البناء/النشر | [AGENTS.md](/D:/Projects/dotnetschool/AGENTS.md) |
| تخطيط وثائق المجال | [docs/agents/domain.md](/D:/Projects/dotnetschool/docs/agents/domain.md) |
| متتبع القضايا المحلي | [docs/agents/issue-tracker.md](/D:/Projects/dotnetschool/docs/agents/issue-tracker.md) |
| المعجم (أدوار مدرسية، سلك، سنة جلسة/بيانات…) | [GLOSSARY.md](/D:/Projects/dotnetschool/GLOSSARY.md) |
| ADR-0003 (PostgreSQL 19 خلف الخادم المركزي) وADR-0004 (الأدوار الأربعة) | [docs/adr/0003-postgresql-and-central-server.md](/D:/Projects/dotnetschool/docs/adr/0003-postgresql-and-central-server.md) · [docs/adr/0004-four-school-roles.md](/D:/Projects/dotnetschool/docs/adr/0004-four-school-roles.md) |
| المواصفة 1.1 كاملة (مراحل 0–6، T01–T30، O01–O11، دفعات 01–15) | [.scratch/multi-school/spec.md](/D:/Projects/dotnetschool/.scratch/multi-school/spec.md) |
| قرار تصميم الموجة 1 (عزل المؤسسات، عقود الدفعات 02–04، سجل D01–D08) | [.scratch/multi-school/wave-1/decision.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-1/decision.md) |
| المراجعة النهائية للموجة 9 | [.scratch/multi-school/wave-9/final-review-2026-12-14.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-9/final-review-2026-12-14.ar.md) |
| قائمة جاهزية الموجة 10 وتقارير وكلائها 1 و2 و3 و4 و8 | [.scratch/multi-school/wave-10/readiness-checklist.ar.md](/D:/Projects/dotnetschool/.scratch/multi-school/wave-10/readiness-checklist.ar.md) · `wave-10/agent-reports/` |

محادثة الموجة 10 قُرئت عبر `t3_thread_read` (المحادثة: t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/mcp:launch:468ddad206bd64a0e5c3d8faa885ee9b0748564b59cae77e7fa55568365de85b) — حالتها عند القراءة `running`، وآخر بنودها تشغيلات المنسّق النهائية. لم أعتمد عليها وحدها؛ كل ادعاء أدناه مربوط بملف كود أو اختبار.

### كود الإنتاج المفحوص ساكناً (دورة الحياة)

- التجهيز اليدوي وأوامر المشغّل: [SchoolCommand.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/SchoolCommand.cs) · [SchoolOperator.Workflow.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs) · حارس البيئة الاصطناعية في `SchoolEnvironment.Read()` (نفس الملف، أسطر 267–289).
- المدير الأول وكلمة المرور المؤقتة (72 ساعة): [SchoolDirectorProvisioning.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Director/SchoolDirectorProvisioning.cs:10) · انتهاؤها في [LoginService.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/LoginService.cs:332).
- إصدار/حجز/استهلاك الدعوة: [RegistryInvitationStore.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Invitations/RegistryInvitationStore.cs:203) · بصمة 256 بت: [IsolatedInvitationTokenFingerprint.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Invitations/IsolatedInvitationTokenFingerprint.cs:15).
- HTTP الدعوات والتقدم: [InvitationEndpoints.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEndpoints.cs) · [InvitationActivationPortAdapter.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationPortAdapter.cs) · [FirstSetupProgressStore.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressStore.cs:502) · عقد السلك: [FirstSetupProgressContracts.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressContracts.cs:16).
- تركيبات الخادم: [Program.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Program.cs:39) (كتلة المرشح + تسجيل الدعوات أحادي المدرسة) · [CandidateMultiSchoolComposition.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs:288) · [SyntheticSchoolHost.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/SyntheticSchoolHost.cs) · [TenantHosting.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs) · تسجيل منفذ التفعيل الحي: [InvitationActivationServiceCollectionExtensions.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationServiceCollectionExtensions.cs:35).
- الدخول والجلسات: [TenantAuthentication.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs) · [ServerContextMiddleware.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs:164) · [TenantRouter.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs:94) · مشغّل جيل الوصول في السجل: [RegistrySchema.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs:235).
- إدارة المستخدمين وحماية آخر مدير: [EfUserAdminStore.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfUserAdminStore.cs:218) · ربط الرموز بالحالة: [ApiExceptionHandler.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Reliability/ApiExceptionHandler.cs:92).
- الاشتراكات: [SubscriptionEnforcement.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionEnforcement.cs:107) · [SubscriptionWritePolicy.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs) · [PlatformAdminService.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformAdminService.cs:100) · جدولة الحالات: [SubscriptionSchedulingExtensions.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionSchedulingExtensions.cs:297).
- سطح المكتب: [LoginWindow.xaml](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/LoginWindow.xaml:31) (رمز المؤسسة + زر التفعيل) · [FirstSetupWizardViewModel.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs:845) (تعليق «recorded members only» وخطوات الهوية/التقويم) · وضع التوجيه في العميل: [PilotSessionState.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs:356).

### اختبارات مفحوصة بالاسم والموضع (دون تشغيل)

`TenantAuthTests` (T01–T07، T20)، `HostTests.Wave3/Wave4Auth/Wave5Credentials` (T06/T07/T30)، `Batch14WiredInvitationTests` و`Batch14InvitationHttpRealPathWave8Tests`، `Batch15*Subscription*`، `Wave9IntegrationVerificationTests`، `Wave10ReadinessRegressionTests`، `Wave10FirstSetupProgressAuthTests`، `Wave10CandidateCompositionTests`، `Wave10SubscriptionSeedingSchedulingTests`، `SchoolOperatorTests` (O01/O02)، `SchoolFleetPostgresTests` (O03/O09)، `SchoolDirectorProvisionerTests`، اختبارات المعالج في `Pencil2.App.Tests/Pilot/` (Wave8/Wave9/MultiSchoolSession/FirstSetupProgressHttpStore).

المصفوفة الكاملة (مواصفة ← تنفيذ ← اختبار ← فجوة) في ملف مستقل: [trace-matrix.ar.md](trace-matrix.ar.md).

---

## 2. الفجوات والعيوب مرتبة (الأعلى خطورة أولاً)

### G-11-2-01 — عالية: لا مسار تجهيز يهبط بمؤسسة إلى `AwaitingActivation` (مواصفة §5.1 غير قابلة للتنفيذ تشغيلياً)

**الدليل:** أوامر `school` الفعلية هي `plan|provision|resume|verify|suspend|reactivate|reissue|fleet-plan|adopt` فقط ([SchoolCommand.cs:25](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/SchoolCommand.cs:25))، وسير `provision` يمر دائماً بخطوة `FirstDirecteur` اليدوية بكلمة مؤقتة ثم `Activate` من حالة `Provisioning` ([SchoolOperator.Workflow.cs:114](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs:114)، و`:176`). لا يوجد متغير «جهّز حتى التحقق ثم توقّف منتظراً التفعيل وتخطَّ إنشاء المدير». كل مواضع خلق مستأجر `AwaitingActivation` في المستودع هي إدراجات SQL مباشرة داخل الاختبارات (مثال: [Wave10ReadinessRegressionTests.cs:70](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave10ReadinessRegressionTests.cs:70)، [Batch14InvitationHttpRealPathWave8Tests.cs:704](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch14InvitationHttpRealPathWave8Tests.cs:704)) — وبالتالي رحلة «مشغّل يجهّز مدرسة مدعوة → مدير يفعّل» لم تُجرَّب قط عبر أداة المشغّل الحقيقية، خلاف قبول المرحلة 5. مكونات التفعيل نفسها (حجز/استهلاك/إنشاء مدير بمحقق) موجودة ومختبرة، فالفجوة في وصلة التجهيز لا في التفعيل.

### G-11-2-02 — عالية: لا مدخل مشغّل لإصدار الدعوة (CLI أو لوحة)

**الدليل:** `RegistryInvitationStore.IssueAsync` موجود بمكتبة Migrator ([RegistryInvitationStore.cs:203](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Invitations/RegistryInvitationStore.cs:203): 256 بت، إبطال السابق، عمرٌ يمرّره المتصل صراحة — `24 ساعة` قيمة مقترحة «UNAPPROVED» بتعليق الكود نفسه)، لكن مستدعيه الوحيد في المستودع كله هو اختبار: [Batch14WiredInvitationTests.cs:595](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Migrator.Tests/Batch14WiredInvitationTests.cs:595). لا أمر `school invite`، و`PlatformAdminService` بلا أي دالة دعوة (بحث `Invitation` فيه: صفر نتائج)، والمواصفة §6.1 تطلب إصدار الدعوة وإبطالها من اللوحة. النتيجة: حتى لو وُجدت مؤسسة `AwaitingActivation`، لا يستطيع مشغّل إنتاج إصدار رمز دعوة دون كتابة كود أو تشغيل اختبار.

### G-11-2-03 — عالية-متوسطة: التركيبة متعددة المؤسسات غير قابلة للتفعيل في أي برنامج رئيسي

**الدليل:** كتلة المرشح في [Program.cs:47](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Program.cs:47) تمرّر `credentials: null` قصداً (تعليق TODO/D08 في الموضع نفسه) فتُرفض عند التمكين بـ`CANDIDATE_CREDENTIAL_RESOLVER_MISSING`؛ والمفوَّض إليه `SyntheticSchoolHost.Build` يرمي خارج بيئة `Testing` ([SyntheticSchoolHost.cs:17](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/SyntheticSchoolHost.cs:17)). عميل سطح المكتب يشترط `ServerPilot:TenantRoutingEnabled` (افتراضيه `false` في [ServerPilotOptions.cs](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs:109)) ولا يوجد أي قالب/إجراء نشر لمكاتب المدارس لتفعيله (بحث المستودع كله: لا ذكر في `deploy/` عدا قالب الخادم المثال). هذا متسق مع «معطّلة افتراضياً» لكنه يعني أن **أول رحلة حقيقية بمدرستين لا يمكن إجراؤها من الثنائيات المشحونة اليوم** — قرار تركيبة/محلّل اعتماد إنتاجي (D08) وإجراء توزيع عميل (D04) هما الحاجبان، لا نقص مكونات. قالب المثال موجود وموسوم بوضوح: [appsettings.candidate.example.json](/D:/Projects/dotnetschool/deploy/postgresql/candidate/appsettings.candidate.example.json).

### G-11-2-04 — متوسطة-عالية: منفذ الدعوات في التركيبة الأحادية يفشل بـ500 لا بـ503، وإثبات فراغ القاعدة غير مربوط

**الدليل:** عند `Invitations:Enabled=true` مع متغير `PENCIL2_INVITATION_ACTIVATION_CS` يقع [Program.cs:151](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Program.cs:151) في تسجيل `AddLiveInvitationActivationPort(..., schoolDatabaseVerifiedEmptyProvider: null)` — والتعليق نفسه يقرّ أن التركيبة «additionally requires a registered ITenantCredentialResolver … which the operator integration must supply» دون أن يسجّل أيٌّ منهما في هذه التركيبة (بحث `ITenantCredentialResolver` في `Pencil2.Server`: لا تسجيل إنتاجي واحد). مصنع المنفذ يستعمل `GetRequiredService<ITenantCredentialResolver>()` ([InvitationActivationServiceCollectionExtensions.cs:51](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationServiceCollectionExtensions.cs:51))، فيرمي عند أول طلب معاينة/تفعيل بدل رد 503 الموثق في عقد النقاط (`port is null ⇒ Unavailable` في [InvitationEndpoints.cs:168](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEndpoints.cs:168) لا يُبلع استثناء الإنشاء). كما أن `verifiedEmptyProvider: null` يعني (بنص مساعدة التسجيل) أن التفعيل الطازج على قاعدة مُدّعاة الفراغ مستحيل — الاستئناف بنفس العملية فقط — خلاف خطوة التفعيل في §5.1. في التركيبة المرشحة الوضع معكوس وآمن: لا منفذ حياً مسجلاً أصلاً ([CandidateMultiSchoolComposition.cs:323](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs:323) يسجل الخيارات فقط) فترد النقاط 503 دائماً. الباتش المقترح رقم 0002 في هذا المجلد يجعل الحالتين مغلقتين بـ503 صراحة.

### G-11-2-05 — متوسطة: تقدم الإعداد الأول — مسبار 404/403 وطبقة الجلسة غير المفعّلة تركيبياً (قرار D08 معلّق)

**الدليل:** بلا صف مخزّن يردّ الخادم 404 قبل فحص الإثبات، وبصفٍّ محمي 403 — من يعرف رمز الدخول (معلومة توجيه لا سرّ، لكنه يميّز «لا تقدم» عن «تقدم محمي»). موثق منذ الموجة 9 وبقي كما هو في الموجة 10 (اختبار حي يثبت بقاء التمييز). طبقة الجلسة المربوطة (`FirstSetupProgress:SessionBindingEnabled`) معطّلة افتراضياً، وفي التركيبة الأحادية مخزن الجلسات بلا `TenantId` فتفشل الطبقة مغلقة 403 لو فُعّلت هناك، وفي التركيبة المرشحة نقطة التقدم خارج نطاق عملية مستأجر فالمخزن المربوط بالنطاق لا يتحقق (تقرير وكيل الموجة 10-1، وصلات الربط 1). لا أعيد طرح الحل؛ القرار النهائي (هل تبقى طبقة إثبات التفعيل بعد أول دخول لطلبات بلا رمز؟) من بنود D08 المعلّقة.

### G-11-2-06 — متوسطة: خطوات المعالج (هوية/تقويم/فريق) تسجّل التقدم فقط ولا تطبّق شيئاً على قاعدة المدرسة

**الدليل:** سلك التقدم يحمل نصوص الهوية والسنة والأسلاك وأعضاء الفريق ([FirstSetupProgressContracts.cs:16](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressContracts.cs:16))، لكن بحث المستهلكين يظهر أن هذه الحقول تُقرأ وتُكتب داخل المعالج ومخزن التقدم فقط — لا مستهلك يطبّقها على خدمة هوية المدرسة أو التقويم أو إدارة المستخدمين. خطوة الفريق تقولها صراحة: تعليق «recorded members only; account creation stays with user admin» ([FirstSetupWizardViewModel.cs:845](/D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs:845)) ولا يوجد أي مستهلك ثانٍ ينشئ الحسابات عند الاستئناف أو بعد أول دخول (بحث `FirstSetupTeamMember` في `Pencil2.App`: المعالج والسلك فقط). المواصفة §5.2 تطلب في خطوة الفريق «استعمال إدارة المستخدمين وإعادة تحميل الموجود عند استكمال الإعداد» وفي الهوية «حفظ موحد باستخدام خدمة الهوية». المدير يكتشف عند أول دخول أن الهوية والفريق لم يُنشآ. (خطوة الاستيراد تعترف أصلاً بالتأجيل الصريح، وهذه ليست فجوة.)

### G-11-2-07 — متوسطة: دورة حياة الاشتراك مكوناتٌ مكتملة بلا مسار تشغيل

**الدليل:** البوابة والسجل والجدولة والتقدم موجودة ومختبرة، لكن: `ledgerEnabled` يبقى `false` في التسجيل الوحيد ([TenantHosting.cs:45](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs:45))؛ الجدولة تُسجَّل خاملة ما لم يمرّر مستدعٍ خيارات مفعّلة وفترة صريحة ([TenantHosting.cs:126](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs:126)) ولا مستدعي إنتاجي يمرّرها؛ باذر العقود اصطناعي موسوم وغير مسجل في أي تركيبة (تصميم مقصود)؛ طفرات اللوحة تُنشئ معلّقات فقط وموافقاتها تفشل مغلقة لغياب مزوّد MFA في كل التركيبات الحالية (`mfa: null` في [SyntheticSchoolHost.cs:60](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/SyntheticSchoolHost.cs:60))؛ و`operationalResolver: null` في رسم اللوحة (الموضع نفسه:82) فلا حالة تشغيلية معروضة. أي أن إنشاء عقد حقيقي وتقدّمه وإنفاذه يتطلب اليوم تدخل منسّق/كود لا إجراء مشغّل.

### G-11-2-08 — متوسطة: استرداد المدير الوحيد وتسليم الإدارة بلا مسار إنتاجي مفروض

**الدليل:** المسار الوحيد الموثق لاسترداد مدير وحيد فاقد كلمة المرور هو بوابات «isolated, not activated» النقية ([IsolatedDirectorHandoverAndRecovery.cs:14](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Invitations/IsolatedDirectorHandoverAndRecovery.cs:14)) — قائمة شروط لا تنفّذ إعادة تعيين ولا تسحب جلسات. أمر `reissue` في أداة المشغّل يخدم التجهيز اليدوي الاصطناعي فقط ([SchoolOperator.Workflow.cs:78](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs:78)). تسليم الإدارة العادي ممكن يدوياً عبر إدارة المستخدمين (إنشاء خلف مدير ثم تعطيل السلف — وحارس آخر مدير يمنع تعطيل الأخير)، لكن ترتيب «تحقق من دخول الخلف قبل سحب السلف» (§5.3) إجراءٌ بشري غير مفروض خادمياً: يكفي أن يكون الخلف مديراً نشطاً على الورق لتعطيل السلف دون أي دخول ناجح للخلف. استرداد بالبريد غير موجود أصلاً (بحث `PasswordRecovery/Smtp/MailKit`: صفر) — متسق مع D06 (البريد معطّل حتى اعتماد القناة) لكنه يجعل عبارة القبول «تجرّب استعادة العامل الثاني» في §5 غير قابلة للإجراء بمسار منتج.

### G-11-2-09 — متوسطة-منخفضة: تطبيق سطح المكتب لا يعرض حالة الاشتراك ولا إشعار السماح

**الدليل:** بحث `Grace|Subscription|اشتراك` في `Pencil2.App` لا يرجع أي معالجة اشتراك (النتائج الوحيدة `OfficeWatchSubscription`). قرار السماح (`IsGraceWarningRequired` في [SubscriptionEnforcement.cs:174](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionEnforcement.cs:174)) لا يصل العميل أصلاً (لا حقل في ردود الجلسة/التقويم يفحصه العميل)، ورفض الكتابة 403 يصل برسالة خطأ عامة. المواصفة §6.2 تطلب «إشعار المدير بالمهلة» في فترة السماح و«تسجيل التنبيه وإتاحة التجديد» — الجزء الخادمي (التنبيه بالرمز) موجود، والواجهة غائبة.

### G-11-2-10 — متوسطة-منخفضة: كشف حالة المستأجر لأي رمز جلسة شكلي الصيغة (مسبار حالة)

**الدليل:** على المسارات غير الاعتمادية، فحص شكل الرمز (43 حرفاً) يسبق التوجيه ([TenantAuthentication.cs:158](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs:158))، وبعده يقرر فحص الحالة قبل إثبات الجلسة: رمز مدرسة `Suspended`/`AwaitingActivation` ⇒ `503 TENANT_NOT_ACTIVE` لأي سلسلة عشوائية بطول صحيح، بينما رمز مدرسة نشطة ⇒ `401` بعد بحث جلسة فاشل. أي أن مجهولاً يعرف رمز دخول (ليس سرّاً) يستطيع تمييز حالة المؤسسة دون أي اعتماد حقيقي. ترتيب «حالة ثم جلسة» مطابق لجدول §1.2 حرفياً، وإخفاء فشل التوجيه (S1) مؤجل صراحة إلى قرار D08 منذ الموجة 9 — أُسجّله هنا كفجوة قرار لا كخطأ تنفيذ، لأن السلوك الحالي منسجم مع جدول المواصفة، لكن المواصفة نفسها لا تناقش هذا المسبار.

### G-11-2-11 — منخفضة-متوسطة: أمر تعليق المشغّل لا يصرّف ولا يحصر الآثار قبل إعلان الاكتمال

**الدليل:** `SuspendAsync` في السجل انتقال حالة واحد داخل معاملة سجل ([SchoolRegistry.cs:968](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Migrator/Schools/Registry/SchoolRegistry.cs:968))؛ مشغّل الجيل يرفع `access_generation` ذرياً مع الانتقال (فالجلسات القديمة تموت عند الطلب التالي — وهذا مثبت). لكن عملية جارية داخل نطاقها المثبت تكمل حتى نهايتها، وأمر المشغّل لا ينتظر تصريفها ولا يسحب صفوف الجلسات في قاعدة المدرسة. §1.3.6 تطلب «يسحب الجلسات ويصرف العمليات الجارية وفق سياسة موثقة قبل تأكيد اكتمال التعليق» وقرار الموجة 1 يمنع إعلان الاكتمال قبل حصر الآثار. الفجوة إجرائية/توثيقية (سياسة تصريف معلنة + انتظار) أكثر منها ثغرة عزل: لا طلب جديد يمر بعد الانتقال.

### G-11-2-12 — منخفضة: أرشفة وتصدير شامل غير منفذين (مرحلة 6)

**الدليل:** حالة `Archived` موجودة في قيد السجل فقط؛ لا انتقال إليها في أي خدمة (بحث `Archived` في Migrator: تعليق نموذج واحد). التصدير الموجود هو تصدير سجل الاشتراك نفسه وتسليم محلي تجريبي بلا مسار HTTP ([SubscriptionExportDelivery.cs:1](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionExportDelivery.cs:1)) — لا حزمة بيانات مدرسة شاملة موقعة ومُدققة كما يطلب §6.2. مؤجل طبيعياً لمرحلة 6 وقرار احتفاظ، لكنه فجوة مواصفة قائمة.

### G-11-2-13 — منخفضة (جودة اختبارات): تأكيدات ضعيفة متبقية W-3..W-6، وW-1/W-2 أُصلحا في شجرة الموجة 10 الوسيطة

**الدليل الحالي:** W-1 (`Neon05…:237`) صار تأكيداً دقيقاً `422 CORRECTION_TOKEN_INVALID` ([Neon05SelectedDestinationContractTests.cs:239](/D:/Projects/dotnetschool/dotnet/tests/Pencil2.Server.Tests/Neon05SelectedDestinationContractTests.cs:239)) وW-2 (`Wave9Integration…:149`) صار `503 TENANT_NOT_ACTIVE` ثم `401` بعد التفعيل — كلاهما إصلاح منسّق الموجة 10 في الشجرة الحالية (غير ملتزم بعد، وتشغيلاتها النهائية لم تُسلَّم بعد عند قراءتي). المتبقي على حاله: `HostTests.Wave4Auth.cs:389` (`NotEqual(500)` لخاسر سباق آخر مديرين)، `HostTests.Wave3.cs:215` (خاسر بلا تثبيت سبب)، XOR كلمتي المرور في `TenantAuthTests.cs:464` و`HostTests.Wave4Auth.cs:321`، ومجموعات السماح في `TenantAuthTests.cs:451` و`:572` و`HostTests.Wave4Auth.cs:286` و`:307`. الباتش 0001 في هذا المجلد يقترح التثبيتات الدقيقة المستنتجة من الكود (مع ملاحظة تحقق بالتشغيل عند الدمج).

### G-11-2-14 — منخفضة (عملية): أسماء اختبارات الموجتين 9/10 غير مدرجة في قائمة الاختبارات الإلزامية

**الدليل:** مسح فضاء الاسم `MultiSchool` في CI يشغّلها فعلياً عند وجود بيئة PG ([dotnet.yml:79](/D:/Projects/dotnetschool/.github/workflows/dotnet.yml:79))، لكن `DEFAULT_REQUIRED_TESTS` في سكربت التحقق لا يسمّي اختبارات الموجة 10 (ولا الموجة 9 التكاملية) — فالتخطي الصامت بغياب البيئة لن يُكشف بمقارنة TRX. ملاحظة المنسّق نفسها في قائمة الجاهزية (بند وصلات الربط 1).

---

## 3. ملاحظات إيجابية موثقة (حتى لا تُعاد إعادة بناء ما هو سليم)

- **العزل الأساسي سليم بالفحص الساكن:** وجهة من السجل فقط لكل طلب، تحقق هوية قاعدة ومخطط قبل الخدمة، جيل وصول في الجلسة يُقارن حياً في الوسيط ([ServerContextMiddleware.cs:167](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs:167))، مشغّل سجل يمنع نقص الجيل ويفرض رفعه عند التعليق/تبديل الوجهة ([RegistrySchema.cs:258](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs:258))، وسجل تدقيق المشغّلين إضافة-فقط بمشغلات رفض.
- **إعادة التفعيل لا تُحيي جيلاً قديماً:** الرفع يحدث عند التعليق نفسه فيبقى القديم مرفوضاً بعد العودة (مطابق لـ T17 وقرار الموجة 1) — تحققت من شرط المشغّل: لا رفع عند `Suspended→Active` لأن الرفع حدث أصلاً عند الدخول للتعليق.
- **التعليق الأمني يسبق الاشتراك:** تجديد أثناء التعليق لا يغيّر الحالة التشغيلية (`ReactivatesOperationalState: false`) ومسارات الدخول تبقى محجوبة — مطابق لجدول §6.2 واختبارات P12A03/Batch15 موجودة.
- **رموز فشل الدخول موحدة ومحشوة زمنياً** على مسارات الاعتماد حتى لمؤسسة مجهولة ([TenantAuthentication.cs:193](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs:193))، وحد المصدر قبل أي اتصال سجل.
- **فصل حالة التجهيز عن الاشتراك** محفوظ في القرارات (تشغيلي أولاً دائماً في [SubscriptionEnforcement.cs:150](/D:/Projects/dotnetschool/dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionEnforcement.cs:150)).

---

## 4. الاختبارات والباتشات الجاهزة للدمج لاحقاً (كلها ملفات جديدة هنا، لم تُطبق)

| الملف | النوع | الغرض |
|---|---|---|
| [patches/0001-strengthen-weak-asserts.patch](patches/0001-strengthen-weak-asserts.patch) | باتش مقترح على اختبارات قائمة | تثبيت رموز الخاسر الدقيقة في W-3..W-6 (مستنتجة من كود الإنتاج؛ تُلزم إعادة تشغيل عند الدمج) |
| [patches/0002-fail-closed-invitation-port.patch](patches/0002-fail-closed-invitation-port.patch) | باتش مقترح على الإنتاج | منفذ دعوات بديل مغلق (503) عند غياب محلّل الاعتماد + محلّل وجهة فاشل مغلق لتقدم الإعداد — يُلغي خطر 500 في G-11-2-04 |
| [patches/0003-migrator-school-invite.patch](patches/0003-migrator-school-invite.patch) | باتش مقترح (Migrator) | أمر `school invite` يصدر دعوة عبر `IssueAsync` القائم بعمر صريح من البيئة ويطبع الرمز مرة واحدة لأداة المشغّل — يعالج G-11-2-02 جزئياً (يبقى متغير التجهيز إلى `AwaitingActivation` عملاً متابعاً موثقاً في رأس الباتش) |
| [proposed-tests/Wave11LifecycleCompositionGapTests.cs](proposed-tests/Wave11LifecycleCompositionGapTests.cs) | مسودة اختبار DI نقية | تثبيت سلوك «غياب محلّل الاعتماد ⇒ مغلق بلا 500» على مستوى تسجيل المنفذ (لا تحتاج مختبر PG؛ **لم تُشغَّل**) |
| [scenarios.ar.md](scenarios.ar.md) | سيناريوهات قبول ما بعد الدمج | خطوات وتوقعات دقيقة (رموز حالة + قراءات عكسية) لرحلات التجهيز بالدعوة والاشتراك والتعليق بعد استقرار الموجة 10 |

**تنبيه تركيب إلزامي عند اعتماد أي باتش إنتاجي لاحقاً (AGENTS.md):** باتش 0002 يمس `Pencil2.Server` — بعد دمجه يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق مع نافذة ترحيل؛ وباتش 0003 يمس `Pencil2.Migrator` (أداة مشغّل، لا أثر خادمي). لم يُبنَ أو يُنشر أي شيء في هذه الموجة.

---

## 5. ما يتطلب قراراً بشرياً (لم أمنح أي اعتماد)

- **D01–D08 كلها مفتوحة** بلا توقيع أو تاريخ اعتماد. ما يخص هذا المسار تحديداً: **D04** (إجراء توزيع العميل بمفتاح `TenantRoutingEnabled` + حد إصدار حقيقي بدل أرضية `0.3.0` الاصطناعية)، **D05** (قناة تسليم الدعوة وحفظ إثبات التسليم بلا سر، واعتماد عمر الدعوة — المقترح 24 ساعة «غير معتمد» بنص الكود)، **D08** (مصادقة تقدم الإعداد النهائية وتمويه المسبارات S1 وتجاوز 404/403، محلّل اعتماد إنتاجي، موفّر إثبات فراغ القاعدة، مزوّد MFA ومخازن مشغّلين دائمة، عتبات T02 وحارس المصدر).
- **إجراء تصريف التعليق** (G-11-2-11): اعتماد سياسة انتظار/حصر آثار ضمن أهداف D03 قبل اعتبار أمر التعليق «مكتملاً».
- **مسار استرداد المدير الوحيد** (G-11-2-08): إجراء مشغّل موثق بتفويض مستقل وقرار مسجل — المواصفة تطلبه في §5.3 ولا يوجد له منفّذ.
- **سياسة الأرشفة والتصدير الشامل** (G-11-2-12) قبل مرحلة 6.
- **إطلاق حقيقي منفصل:** أي تفعيل للميزتين 14/15 في إنتاج يتطلب موافقة صاحب المشروع الصريحة بعد إغلاق ما سبق — لم يحدث هنا أي اتصال بالإنتاج.

---

## 6. تأكيد الالتزام بقيود الموجة

لم أعدّل أي ملف مشترك أو قائم، ولم أبنِ، ولم أشغّل مختبراً أو حملاً (الموجة 10 عاملة). كل مخرجاتي في `.scratch/multi-school/wave-11/agent-2/` فقط. لا بيانات حقيقية ولا أسرار في أي ملف كتبته (أمثلة الاتصال في المسودة نائبة بلا قيم). لا commit/push/stash/restore/تبديل فرع؛ عمل الشجرة غير الملتزم محفوظ كما هو (تحققت بـ`git status --short` لمسارات محددة: ملفات الموجة 10 ما تزال `M`/`??` عند منسّقها). لا أدّعي أي نتيجة اختبار — الإحالات لنتائج الموجتين 9/10 منقولة من تقارير أصحابها المسماة صراحة.

**ملخص مضغوط:** دورة الحياة مبنية كمكونات مختبرية قوية (توجيه، جلسات، اشتراك، تقدم، لوحة)، لكن ثلاث وصلات تشغيلية مفقودة تمنع رحلة حقيقية من الطرف إلى الطرف: تجهيز يهبط بـ`AwaitingActivation`، وإصدار دعوة بيد المشغّل، وتركيبة إنتاج قابلة للتفعيل. يليها: منفذ دعوات يفشل بـ500 في التركيبة الأحادية، ومعالج يسجل ولا يطبق، واشتراك بلا مسار تشغيل، واسترداد مدير وحيد بلا منفّذ. الباتشات والسيناريوهات المقترحة لهذه البنود جاهزة في مجلدي للدمج بعد تسليم الموجة 10.
