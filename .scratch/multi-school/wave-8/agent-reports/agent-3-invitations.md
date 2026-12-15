# الموجة 8 — المسار 3: إكمال ربط HTTP للدعوات بخدمة التفعيل وقاعدة البيانات

**وكيل منفّذ 3 من 6 · بيانات اصطناعية فقط (DEMO-A/DEMO-B) · PostgreSQL 19.0 محلي على loopback بمصادقة SCRAM · لا إنتاج، لا نشر، لا أسرار في هذا التقرير**
**الميزتان 14 و15 معطّلتان افتراضيًا وبقيتا كذلك. `appsettings.json` لم يُمسّ (`Invitations:Enabled` غائب أصلًا في `Pencil2.Server/appsettings.json`، والافتراضي البرمجي `false`). لا اعتماد D01–D08، ولا فتح للدفعة 13، ولا توقيع رسمي.**

## الملفات المملوكة المعدّلة/الجديدة

| الملف | ما فيه |
|---|---|
| `dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationPortAdapter.cs` (جديد) | المحوّل الحقيقي `InvitationActivationPortAdapter : IInvitationActivationPort` + `LimitedInvitationDestinationResolver` + واجهة `IInvitationTenantDestinationResolver` وسجل `InvitationTenantDestination`. |
| `dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationServiceCollectionExtensions.cs` (جديد) | `AddLiveInvitationActivationPort(...)`: تسجيل المحلّل والمحوّل فوق مصدر بيانات سجل واحد يملكه المساعد (اتصال دور التفعيل المحدود). |
| `dotnet/src/Pencil2.Migrator/Schools/Invitations/Wave8InvitationActivation.cs` (جديد) | غلاف رقيق `Wave8InvitationActivationBackend` فوق `RegistryInvitationStore` + `FirstDirectorActivationService` القائمتين دون تعديلهما، وواجهة `IWave8InvitationDestinationResolver` وسجل `Wave8InvitationDestination`. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch14InvitationHttpRealPathWave8Tests.cs` (جديد) | 5 اختبارات مسار حقيقي HTTP حي → PostgreSQL (انظر الجدول أدناه). |
| `dotnet/tests/Pencil2.Migrator.Tests/Batch14WiredInvitationTests.cs` (معدّل بإضافة فقط) | اختباران جديدان للغلاف Wave8 + محلّل وجهة اختباري + تجاوز `PENCIL2_INVITATIONS_MIGRATION_SQL` في `FindMigrationFile` (هامش artifacts). لا حذف ولا تعديل لاختبارات قائمة. |

لم يُعدَّل: `Program.cs` (الخادم/التطبيق/المرحّل)، `InvitationEndpoints.cs`، `InvitationContracts.cs`، `RegistryInvitationStore.cs`، `FirstDirectorActivationService.cs`، `TenantRouter.cs`، أي `csproj`، `appsettings.json`، `TenantHosting.cs`، `ServerContextMiddleware.cs`.

## قرارات التصميم

1. **طبقة محمولة مقصودة بلا مرجعية عكسية.** الخادم لا يستطيع مرجعية تنفيذية المرحّل؛ لذلك نُفّذت نفس بروتوكول الحجز/الاستهلاك في محوّل الخادم ضد نفس مخطط `registry.invitations` ونفس SQL الشرطي ونفس ثوابت التدقيق/التتبع (`first_directeur.operation_id:{id}`، `invitation_trace` بصيغة `invitation-activation:{op}`، أسباب `first-directeur-invitation-activated`/`first-director-invitation`). الغلاف في المرحّل يفوّض للمتجر/الخدمة الأصليين. الازدواج مؤقت وموثّق كرقعة استخراج للمنسّق أدناه (الحل البديل — `ProjectReference` من الخادم إلى أداة تنفيذية — مرفوض ضد تعليق `InvitationEndpoints.cs` القائم وضد فصل الأدوار).
2. **محدّد وجهة محدود لا يعيد استعمال `TenantRouter`.** يقرأ `registry.routing` حيًّا، يقبل `AwaitingActivation` و`Active` فقط (الأخير للاستئناف بنفس العملية بعد الاكتمال)، يحلّ الاعتماد عبر `ITenantCredentialResolver` الموثوق، ويتحقق فعليًّا من `current_database()` وصف الهوية الوحيد في `school_identity.identity` ومجموعة هجرات EF المطابقة تمامًا قبل تسليم مصنع. أي فشل (سجل/اعتماد/هوية/مخطط) = `null` موحّد بلا أوراكل وبلا قيم اتصال في أي رسالة.
3. **العقد المشترك مع الوكيل 4 محفوظ ومُثبت:** رد التفعيل `Active`، وإعادة نفس `OperationId` (نفس الطلب) تُعيد نفس الإيصال حرفيًّا (نفس `UserId`/`UserName`) بلا حساب ثانٍ وبلا لمس بصمة كلمة الفائز؛ عملية مختلفة بعد الاكتمال أو أثناء الحجز = 401 موحّدة.
4. **الذرية كما هي في المتجر القائم:** حجز `UPDATE ... WHERE status='Issued'` تحت قفل صف، أثر مدرسي تحت قفل حساب استشاري ومعاملة `Serializable`، استهلاك `Reserved→Consumed` بشرط العملية والتتبع + قلب `AwaitingActivation→Active` في معاملة سجل واحدة، وتدقيق إلحاقي عند كل نتيجة (نجاح/رفض) بأسباب خالية من الأسرار. توقيع انتهاء حصري (`now >= expires`).
5. **`SchoolDatabaseVerifiedEmpty` لا يأتي من العميل أبدًا:** سجل وجهة يحمله المشغّل؛ الافتراضي عند غياب المزوّد `false` (آمن: يعمل الاستئناف فقط). في الاختبار الحي الشهادة من إعدادات المختبر (قواعد فارغة حديثة).
6. **أخطاء الإدخال المشوّهة** (معرّف عملية طويل/فارغ، كلمة <8) تُرجَع `null` موحّدة عند المحوّل لا 500؛ عدم تطابق هوية قاعدة المدرسة يبقى خطأ مشغّل صاخبًا (`InvalidOperationException` بلا أسرار) بعد تراجعٍ كامل — لا أثر.

## الأوامر الدقيقة والنتائج الحقيقية

المختبر: عنقود PostgreSQL 19.0 خاص بي على `127.0.0.1:55483` بمصادقة SCRAM (`initdb --auth=scram-sha-256`، مجلد `%TEMP%\opencode\wave8-agent3-pgdata`) من الثنائيات الموصوفة (لم تُمسّ؛ أُعيد التحقق من `--version` بعد التنظيف). كل التشغيلات بـ `PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`-p:XunitMaxParallelThreads=1` و`--artifacts-path %TEMP%\opencode\wave8-agent3-artifacts`. قيم سلاسل الاتصال لم تُطبع ولم تُحفظ في أي ملف. أُوقف العنقود بـ`pg_ctl stop` بعد التحقق من مساره، وحُذف مجلد بياناتي فقط (بقي `wave8-agent3-artifacts` للفحص).

| التشغيل | النتيجة |
|---|---|
| `dotnet build Pencil2.Server.csproj` (artifacts معزول) | نجح 0/0 بعد إصلاح 3 أخطاء CA1822 في ملفي الجديد (جعل الدوال `static`) |
| `dotnet build Pencil2.Migrator.csproj` | نجح 0/0 |
| `dotnet build` لمشروعي الاختبار | نجحا 0/0 |
| Migrator: `--filter Wave8Backend` | **2/2** (28s): معاينة+تفعيل+استئناف مستقر؛ 16 محاولة متزامنة بفائز واحد ورفض موحّد خارجي/منتهٍ |
| Server حقيقي: المحاولة الأولى | **0/5** — فشل إعداد: البحث عن ملف الهجرة لم يجد الملف لأن مخرجات `--artifacts-path` خارج شجرة المستودع (أُصلح بتجاوز بيئة صريح، انظر الثغرات) |
| Server حقيقي: المحاولة الثانية | **3/5** — فاشلان في افتراضات الاختبار لا المنتج: (أ) افترضت أن المحاولة صفر تفوز بالتزامن (الفائز أيٌّ حجز أولًا؛ صُحّح الاختبار لاستخراج كلمة الفائز من النتائج)، (ب) إدراج دعوة ثانية لعائد قائم اصطدم بفهرس `ux_invitations_one_outstanding_per_tenant` (سلوك صحيح للمخطط؛ صُحّح الإعداد باستبدال الصف القائم) |
| Server حقيقي: النهائية `--filter Batch14InvitationHttpRealPathWave8Tests` | **5/5** (1m16s): (1) معاينة ثم تفعيل ناجح، بصمة 64 hex فقط، غياب الرمز وكلمة المرور عن الأجسام والسجلات الملتقطة ونصّي تدقيق السجل والمدرسة؛ (2) 16 تفعيلًا متزامنًا: 200 واحد و401×15، حساب مدير واحد، كلمة الفائز وحدها تتحقق؛ (3) استئناف نفس العملية = نفس الإيصال والبصمة، عملية غريبة = 401؛ (4) عزل أ/ب وunknown/expired/revoked/superseded = 401 متطابقة الحمولة (code/message/failureKind) مع صفر آثار؛ (5) دور تفعيل محدود حيّ (تفاصيله أدناه) |
| Migrator انحدار: `Batch14WiredInvitationTests|Batch14InvitationIsolatedTests|Batch14SetupAndRecoveryIsolatedTests` | **36/36** (1m56s) — 11 مربوطة (منها الجديدتان) + 25 معزولة |
| Server انحدار: `Batch14WiredInvitationTests` القائمة (منفذ وهمي) | **10/10** (519ms) لم تُعدَّل |

لا تخطٍّ مخفي: كل ما سبق إمّا ناجح كما هو مكتوب أو فشل موثّق أعلاه مع إصلاحه وإعادة تشغيله كاملًا. لم تُشغَّل اختبارات O06. لم يُعَد بناء `Pencil2.App` (لا ملفات App/UI معدّلة).

### دور التفعيل الأقل امتيازًا — مُمارَس حيًّا

في اختبار `LeastPrivilegeActivationRoleRunsTheFlowAndIsDeniedEverythingElse`: أُنشئ دور جديد بكلمة مرور SCRAM ومنح: `CONNECT` على قاعدة السجل، `USAGE` على مخطط `registry`، `SELECT` على `registry.routing`، `SELECT (tenant_id, login_code_normalized, display_name, status)` + `UPDATE (status)` على `registry.tenants`، `SELECT, INSERT, UPDATE` على `registry.invitations`، `INSERT` على `registry.audit_events`. بهذا الدور وحده جرت المعاينة والتفعيل الكاملان. والمرفوضات المثبتة بـ `42501`: `UPDATE registry.tenants SET database_name=...`، و`DELETE FROM registry.invitations`، و`SELECT` من `registry.audit_events`، وفتح اتصال بقاعدة مدرسة بهذا الدور. حُذف الدور في `finally`. الجدران: لا شيء تعذّر في هذا المختبر؛ مسؤول البيئة الأساسي (superuser) أنشأ الدور. يبقى تحذير الموجة 7 (S3): منح `UPDATE(status)` بلا قيد انتقال يسمح نظريًّا بقلب حالة أي عائد — أبقاه المتجر شرطيًّا على `AwaitingActivation` (صف واحد) لكن الخطر المباشر بالدور قائم حتى يضيف المنسّق محفّز انتقال لهذا الدور أو يؤجل المنح.

## الثغرات المتبقية (صريحة)

- **الازدواج المؤقت** بين SQL المحوّل ومتجر المرحّل مقصود لقيود الملكية؛ حتى رقعة الاستخراج أدناه قد ينحرف أحدهما. الاختباران المزدوجان (HTTP حقيقي + غلاف) يثبتان تطابق السلوك الحالي على نفس المخطط.
- **بوابة نسخة العميل لا تصل مسارات الدعوات حاليًّا** لأن `Program.cs` يستثنيها كليًّا من `ServerContextMiddleware` (الذي يحمل حارس `X-App-Min-Version`). الرقعة الدقيقة أدناه؛ حتى تُطبَّق يبقى هذا فرقًا عن T20 قائمًا من الموجة 7 (لم ألمس الملف المشترك).
- **لا محلّل اعتماد إنتاجي مسجّل في `Program.cs` اليوم** (`ITenantCredentialResolver` غير مربوط في التركيب الرئيسي؛ `TenantHosting` نفسُه غير مستدعى من `Program.cs`). على المنسّق تسجيل تنفيذ مخزن أسرار حقيقي أثناء رقعة التسجيل؛ بدونه يفشل `AddLiveInvitationActivationPort` عند أول حلّ (fail-closed عبر `null` على مستوى المحلّل، لكن التركيب نفسه ناقص).
- **`SchoolDatabaseVerifiedEmpty` إنتاجيًّا غير مربوط بمزوّد:** المساعد يقبل مندوبًا؛ المنسّق يجب أن يوصله بسياق تجهيز المشغّل (قاعدة فارغة مُتحققة). بدونه يعمل الاستئناف فقط ولا يُنشأ حساب جديد — آمن لكنه مانع تشغيل كامل.
- **أوامر إصدار/إلغاء المشغّل غير موجودة بعد** (`IssueAsync/RevokeAsync/ResolveRevocationConflictAsync` جاهزة في المتجر؛ الربط CLI رقعة منسّق). مدة الدعوة تبقى معاملًا صريحًا بلا قيمة معتمدة (لا 24 ساعة مضمّنة).
- **تجاوز مسار ملف الهجرة في الاختبارات** (`PENCIL2_INVITATIONS_MIGRATION_SQL`) مطلوب فقط عند تشغيل `--artifacts-path` خارج المستودع؛ في التخطيط الاعتيادي (bin داخل المستودع) يعمل البحث الصاعد كما كان. على المنسّق/CI أن يضبط المتغير عند استعمال artifacts خارجي أو البقاء على التخطيط الاعتيادي.
- **انتهاء الصلاحية يحجب الاستهلاك أيضًا** (قرار سياسة مفتوح منذ الموجة 6 — حُفظ كما في المعزول/المربوط ولم يُغيَّر).
- اختباراتي الحقيقية تُدرج صفوف الدعوات بـ SQL مباشر (محاكاة مسار المشغّل) لأن أوامر الإصدار نفسها رقعة منسّق متبقية؛ مسار `IssueAsync` نفسه مثبت منذ الموجة 7.

## رقع المنسّق المطلوبة للملفات المشتركة (دقيقة)

**1) `dotnet/src/Pencil2.Server/Program.cs` — التسجيل (بعد السطر 117 الحالي `builder.Services.AddInvitationActivationServices();` وتصحيح التعليق في 110–114 الذي يقول «not yet bound»):**
```csharp
// بعد AddInvitationActivationServices():
// Wave-8 live invitation port (feature 14). Routes still exist only when
// Invitations:Enabled is true (default false, key absent from appsettings.json).
if (builder.Configuration.GetValue<bool>("Invitations:Enabled"))
{
    string activationCs = Environment.GetEnvironmentVariable("PENCIL2_INVITATION_ACTIVATION_CS")
        ?? throw new InvalidOperationException(
            "PENCIL2_INVITATION_ACTIVATION_CS is required when Invitations:Enabled is true.");
    builder.Services.AddLiveInvitationActivationPort(
        activationCs,
        schoolDatabaseVerifiedEmptyProvider: null /* TODO: wire provisioning attestation; null = resume-only, fail-safe */);
}
```
مع تسجيل `ITenantCredentialResolver` إنتاجي (مخزن أسرار) قبل هذا الموضع — غير موجود حاليًّا في `Program.cs`.

**2) حارس نسخة العميل على المسارات المستثناة — سطران:**
- `dotnet/src/Pencil2.Server/Program.cs` الأسطر 151–153: احذف `&& !context.Request.Path.StartsWithSegments("/api/v1/auth/invitations")`.
- `dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs` الأسطر 279–282 (`IsExemptRoute`): أضف `|| path.StartsWithSegments("/api/v1/auth/invitations")`. عندها يجري فحص `X-App-Min-Version` (الأسطر 60–86، قبل فرع الإعفاء) على الدعوات بينما تبقى بلا جلسة.

**3) منح دور التفعيل — `registry-invitations-migration.sql.txt`:** أضف في ترويسة المنح (كان غائبًا، احتاجه المحلّل حيًّا):
```sql
GRANT SELECT ON registry.routing TO __INVITATION_ACTIVATION_ROLE__;
```
وإنشاء الدور فعليًّا بمنح الاختبار الخمسة المذكورة أعلاه (قائمة كاملة في اختبار `LeastPrivilege...`). تنبيه S3 من الموجة 7 بخصوص `UPDATE(status)` مفتوح لقرارك.

**4) استخراج إزالة الازدواج (اختياري لكنه الموصى به):** انقل `RegistryInvitationStore.cs` و`FirstDirectorActivationService.cs` و`IsolatedInvitationTokenFingerprint.cs` و`Wave8InvitationActivation.cs` من `Pencil2.Migrator/Schools/Invitations/` إلى `Pencil2.Infrastructure.PostgreSql/` (المشروعان مرجعيان له أصلًا فلا تغيير `csproj`)، مع انتقال أنواع السياسة `SchoolDirectorTemporaryPasswordPolicy`/`SchoolDirectorProvisioningException` من `Schools/Director/SchoolDirectorProvisioning.cs` (تستهلكها الخدمة)، وتوحيد فضاءات الأسماء وإضافات `using` في ملفات المرحّل المستهلكة، ثم أعد توصيل `InvitationActivationPortAdapter` ليفوّض إلى `Wave8InvitationActivationBackend` (تحويل `InvitationTenantDestination` ↔ `Wave8InvitationDestination` في ملف المحوّل فقط) واحذف أقسام SQL المكررة فيه. الاختبارات الحالية (HTTP الحقيقي + الغلاف + المربوطة القائمة) هي بوابة التحقق من هذا النقل.

**5) أوامر المشغّل (متبقية، بملفات المشغّل المملوكة لك):** `school invitation issue|revoke|resolve` فوق `RegistryInvitationStore` بمدة صريحة من سياسة المشغّل (لا قيمة مُفترضة)، وتسليم يدوي مرة واحدة (البريد معطّل D06).

## تنبيه الخادم

**أُضيفت ملفات إلى مشروع `Pencil2.Server`** (المحوّل والمساعد فقط؛ غير مسجّلة بعد في `Program.cs` فلا أثر سلوكي حتى رقعة المنسّق). وفق `AGENTS.md`: لتصبح أي تغييرات خادم نافذةً يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` بالتنسيق مع نافذة الترحيل. **لم يحدث أي نشر.** لم يُبنَ خرج `Pencil2.App` القانوني لأن لا ملفات App/UI معدّلة في هذا المسار.

## ملخص مضغوط (نفس الأرقام)

جديد: محوّل خادم حقيقي + محلّل وجهة محدود + مساعد تسجيل؛ غلاف Wave8 فوق المتجر/الخدمة. بناءات 0/0 ×4 مشاريع. حقيقي HTTP→PG/SCRAM: **5/5**؛ غلاف المرحّل: **2/2**؛ انحدار مرحّل: **36/36**؛ انحدار خادم: **10/10**. دور تفعيل محدود مُمارَس حيًّا مع 4 رفضات `42501`/اتصال مرفوض. مسار PG أُوقف وحُذف (بياناتي فقط) والثنائيات الموصوفة سليمة. الباقي للمنسّق: تسجيل `Program.cs` + محلّل اعتماد إنتاجي + حارس النسخة بضبطتين + منح `registry.routing` + استخراج إزالة الازدواج + أوامر إصدار المشغّل + موصّل شهادة فراغ المدرسة. الميزتان معطّلتان، صفر اعتماد D، الدفعة 13 مغلقة.
