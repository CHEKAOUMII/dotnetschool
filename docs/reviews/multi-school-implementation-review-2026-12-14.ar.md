# تقرير مراجعة تنفيذ المؤسسات المتعددة

- **التاريخ:** 2026-12-14
- **الفرع:** `feature/multi-school-waves-1-11`
- **النطاق:** من `91a57dec` (أب `bc3f7e62`) حتى `7d5e4293` (الموجات 1–11)
- **المواصفة:** [`.scratch/multi-school/spec.md`](../../.scratch/multi-school/spec.md) الإصدار 1.1
- **الوضع:** مراجعة قراءة للالتزام بالمواصفة وبقرارات المستودع. لم يُعدَّل مصدر التطبيق.
- **البناء:** `dotnet build dotnet/Pencil2.sln` نجح. 0 أخطاء، 0 تحذيرات، المدة 00:01:50.61. لم تُشغَّل مجموعة الاختبارات في هذه المراجعة.

## النتيجة

الحل يُبنى. العملية التي يقلعها `Pencil2.Server` اليوم، وسطح المكتب الذي يتصل بها، ما زالا يخدمان قاعدة مدرسة واحدة. عزل المؤسسات والسجل المركزي وأدوات المشغّل موجودة في الشجرة وتعمل عبر مضيف اصطناعي يشترط بيئة `Testing`، ولا تصل إلى الإقلاع اليومي.

المواصفة تطلب عملية واحدة من `Pencil2.Server` تخدم عدة مؤسسات، وترفض اختيار قاعدة إنتاج احتياطية عند غياب السياق. هذا المسار غير موصول.

## البناء

أمر البناء من جذر المستودع:

```powershell
dotnet build dotnet/Pencil2.sln --nologo -v m
```

النتيجة المسجّلة: `Build succeeded`، `0 Warning(s)`، `0 Error(s)`. يشمل ذلك `Pencil2.Server` و`Pencil2.App` ومشاريع الاختبارات.

## ما الذي يقلع اليوم

`Program.cs` يدخل تركيبة المؤسسات المتعددة فقط إذا كان `CandidateMultiSchool:Enabled` يساوي `true`. المفتاح غائب من `dotnet/src/Pencil2.Server/appsettings.json`. عند غيابه يستمر الإقلاع باتصال PostgreSQL الواحد وتحديث التقويم عند بدء العملية.

```47:58:dotnet/src/Pencil2.Server/Program.cs
if (CandidateMultiSchoolComposition.IsEnabled(builder.Configuration))
{
    var candidateRuntime = new CandidateMultiSchoolRuntime(
        Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_REGISTRY_READER_CS") ?? string.Empty,
        null /* TODO(coordinator/D08): register the production ITenantCredentialResolver here */,
        StorageRoot: Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_STORAGE_ROOT") ?? string.Empty);
    WebApplication? candidateApp = await CandidateMultiSchoolComposition.BuildCandidateHostAsync(builder, candidateRuntime);
```

تفعيل المفتاح لا يكفي لتشغيل المسار:

1. `BuildCandidateHostAsync` يرمي `InvalidOperationException` إذا فشل التحقق، ومن أسباب الفشل محلّل اعتماد فارغ (`CANDIDATE_CREDENTIAL_RESOLVER_MISSING`) وبيئة ليست `Testing` (`CANDIDATE_ENVIRONMENT_NOT_TESTING`). الاستدعاء أعلاه يمرّر `null` محلّلاً للاعتماد.
2. `SyntheticSchoolHost.Build` يرمي `InvalidOperationException` بالنص `Synthetic school hosting requires the testing environment.` خارج بيئة `Testing`. تعليقه: `The desktop server entry point never selects it.`

سطح المكتب يخفي رمز المؤسسة. `ServerPilot:TenantRoutingEnabled` غائب من `dotnet/src/Pencil2.App/appsettings.json`، والقيمة الافتراضية في `ServerPilotOptions` هي `false`. `LoginViewModel.IsSchoolCodeVisible` يشترط هذا العلم، لذلك العميل اليومي لا يرسل `X-School-Code`.

`ServerPilot.Enabled` في إعداد سطح المكتب بقي `true` والعنوان `https://nibras.flashhub.net/`.

## المواصفة

### ناقص أو جزئي

- **الإقلاع أحادي المدرسة.** المواصفة: «تعمل عملية واحدة من `Pencil2.Server` خلف العنوان المركزي» و«يستطيع الخادم بدء العمل مع سجل فارغ دون اختيار مدرسة» و«يُحظر اختيار … قاعدة الإنتاج الحالية احتياطياً.» السجل (`registry`) ومصانع الاتصال والحصص وSignalR الخاصة بالمؤسسة مركّبة داخل `TenantHosting` و`SyntheticSchoolHost`، لا داخل الإقلاع اليومي. `AmbientDbScope` بلا `TenantOperationScope` يُبقي سلوك المدرسة الواحدة.
- **شاشة الدخول.** المواصفة: «إضافة رمز المؤسسة في نافذة الدخول». الحقل والتذكر وتفريغ الحالة عند تبديل المدرسة خلف `TenantRoutingEnabled`.
- **لا قرار معماري جديد.** المواصفة تقترح قراراً يعدّل افتراض قاعدة المدرسة الواحدة في [ADR-0003](../adr/0003-postgresql-and-central-server.md). `docs/adr` ما زال `0001`–`0004`، وADR-0003 يصف قاعدة PostgreSQL مشتركة واحدة خلف الخادم.
- **O05 لا يبلغ معيار القبول التشغيلي.** `Batch11O05PointInTimeRecoveryTests` يثبّت `AcceptedForOperations: false` بالتصميم، ويحاكي الاسترجاع على صفوف القاعدة. المواصفة تطلب قياساً للفقد ولمدة الاسترجاع ورفض التقرير إذا غاب القياس أو تجاوز هدف D03. خانات D01–D08 في المواصفة ما زالت غير معلَّمة.
- **O10 يفحص حزماً اصطناعية.** `Batch11O10IntegrityMonitoringTests` يشغّل `deploy/postgresql/monitoring/monitor.py integrity` على مجلد مؤقت. التعليق في الاختبار يقول إن السيناريو لا يلمس عنقوداً ولا نسخة احتياطية حقيقية.
- **النسخ.** `deploy/postgresql/scripts/backup.sh` يقرأ مؤسسات السجل عندما تُضبط `PENCIL2_REGISTRY_DATABASE`. بدونها لا يغطي السجل.
- **اختبارات T01–T30 وO01–O10.** المعرفات موجودة في `dotnet/tests/Pencil2.Server.Tests/MultiSchool/` وفي اختبارات `Pencil2.Migrator.Tests` (منها O02 وO03 وO09). عقد الدخول (الترويسة، 426، حد المحاولات، رفض الرمز الغائب) مثبت على المضيف الاصطناعي، لا على `Program.cs` اليومي. هذه المراجعة لم تنفّذ الاختبارات.

أوامر المشغّل `school plan` و`provision` و`adopt` و`verify` و`suspend` و`reactivate` معرّفة في `dotnet/src/Pencil2.Migrator/Schools/`.

### خارج حد الإصدار الأول

المواصفة: «تضيف المرحلتان 5 و6 التفعيل بالدعوة ولوحة إدارة المنصة» بعد قبول المؤسسة الثانية (الدفعات 14–15). الشجرة تضم الدعوات ومعالج الإعداد الأول والاشتراكات ولوحة المنصة وMFA والدعم.

على الإقلاع اليومي البوابات مقفلة:

- `Invitations:Enabled` و`FirstSetupProgress` و`CandidateMultiSchool` غائبة من `appsettings.json` الخاص بالخادم.
- `MapInvitationEndpoints` يرجع دون تسجيل مسارات عندما يكون `Enabled` كاذباً. `Program.cs` يستدعيها، والتعليق في الملف يقول إن البوابة المغلقة لا ترسم مساراً.
- `ServerContextMiddleware.IsExemptRoute` يعفي البادئة `/api/v1/auth/invitations` من فحص الجلسة على المسار اليومي أيضاً. مع البوابة المغلقة لا يوجد مسار تحت هذه البادئة، فيصل الطلب إلى 404 بعد تجاوز فحص الجلسة.

### مخالفات سلوكية داخل المضيف المرشح

هذه تظهر بعد تفعيل التوجيه، لا في التشغيل اليومي.

- **حد إصدار العميل.** `Directory.Build.props` يضبط `<Version>0.2.0</Version>`. `Pencil2HttpHeaders.SyntheticTenantVersion` يساوي `"0.3.0"`. المضيف المرشح يرفض ما دون هذه الأرضية برمز `426`. المواصفة تربط الحد الأدنى بقرار D04، وهو غير معتمد في المواصفة. عند `TenantRoutingEnabled` يرسل سطح المكتب `0.3.0` عبر `ServerPilotOptions.EffectiveClientAppVersion` بدل نسخة التجميع.
- **شكل فشل التوجيه.** جلسة مدرسة مع رمز مدرسة أخرى بعد التفعيل تُرفض على مسار الدخول برسالة اعتماد غير صالحة. مؤسسة مجهولة على مسار غير الدخول تُرجع `404` والرمز `Tenant was not found.` من `TenantAuthentication` (حوالي السطر 204). مؤسسة غير نشطة على المسار نفسه تُرجع `503` والرمز `TENANT_NOT_ACTIVE`. مسار الدخول يوحّد الحالتين في رد اعتماد غير صالح. المواصفة تطلب توحيد رسائل فشل الهوية بحيث لا تكشف المؤسسة المجهولة. `TenantRoutingFailureMasking` يعرّف هذا التوحيد (`404` للمجهولة و`503` لغير النشطة) وتستدعيه الاختبارات، ولا يستدعيه `TenantAuthentication`.

## المعايير

### طوابع الوقت

[ADR-0003](../adr/0003-postgresql-and-central-server.md) يُبقي طوابع خط الأساس المدرسي `0001_PostgreSqlBaseline` نصاً `ISO-8601 UTC` من نوع `TEXT`، ويؤجّل `timestamptz` عن ذلك الخط. القرار لا يسمّي سجل المنصة.

`RegistrySchema.MigrationSql` ينشئ `registry.tenants` بأعمدة `timestamptz` (`school_code_verified_at`، `verified_at`، `created_at_utc`، `updated_at_utc`). `registry.subscription_ledger` يستخدم `timestamptz` أيضاً. ترحيل المدرسة `20261214130000_0009_TenantAuthSessions` يُبقي `created_at_utc` و`expires_at_utc` في `server_password_change_references` من نوع `TEXT`.

هذا انقسام بين سجل المنصة وقاعدة المدرسة، لا مخالفة حرفية لنص الخط الأساس في ADR-0003. يحتاج قراراً صريحاً قبل اعتبار `timestamptz` معيار السجل.

### التدقيق ومعرّفات الموظفين

`docs/audits/pencil2-database-standards.md` يطلب إخفاء معرّفات التلاميذ والموظفين في حمولة التدقيق. `DurableSupportAccessAuditSink.BuildActor` يخزّن معرّف موافق المدرسة:

```347:349:dotnet/src/Pencil2.Server/Tenancy/Support/DurableSupportAccessAuditSink.cs
        if (auditEvent.SchoolApproverUserId is { } schoolUserId && schoolUserId != Guid.Empty)
        {
            parts.Add("school-approver:" + schoolUserId.ToString("D"));
```

`SupportAccessService.Sanitize` يحذف محارف التحكم ويقص النص عند 256 حرفاً. لا يُخفي معرّفاً.

### كتابات السجل خارج نطاق الطلب

ADR-0003 يلزم `ICurrentUser` و`AmbientDbScope` لكل مسار كتابة، لا لوحدة العمل وحدها. `RegistrySubscriptionStore` يدرج في `registry.subscription_ledger` بأمر `NpgsqlCommand` على اتصال السجل (حوالي السطر 552)، خارج نطاق المدرسة. مفاتيح السجل `snake_case`، ومفتاح `fk_subscription_ledger_tenant` يستخدم `ON DELETE RESTRICT`.

### أحكام على الشكل

- **تكرار.** قراءة رمز المؤسسة مكررة في `TenantAuthentication.TryReadSchoolCode` و`InvitationEndpoints.TryAdmit` و`FirstSetupProgressEndpoints.TryAdmit`.
- **تبديل متكرر.** `SchoolRoleKeysIsolated` يطابق `directeur` و`censeur` و`surveillant` و`specialiste` بحالة أحرف ثابتة. `Pencil2.Application/Auth/Roles.cs` يطبّع المفتاح دون حساسية لحالة الأحرف. ملف الأدوار المعزول يصرّح أنه غير موصول بالموجّه ولا بالجلسات.

## أسوأ ملاحظة في كل محور

- **المواصفة:** العملية التي تقلع ما زالت تخدم قاعدة مدرسة واحدة، وتفعيل المرشح يتوقف لأن محلّل الاعتماد غير مسجّل والمضيف يشترط `Testing`.
- **المعايير:** إدراج دفتر الاشتراك على اتصال سجل مباشر خارج `AmbientDbScope` و`ICurrentUser`.
