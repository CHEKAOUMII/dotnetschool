# تقرير الوكيل 4 — تحضير وتنفيذ اختبارات 12أ وO11 (دون توقيع مستقل)

**14 ديسمبر 2026 · بيانات اصطناعية فقط · لا اعتماد D03 ولا قرارات D01–D08 ولا توقيع مراجعة مستقلة في هذا التقرير**

قرأت قبل أي عمل: [AGENTS.md](../../../AGENTS.md) و[domain.md](../../../docs/agents/domain.md) و[GLOSSARY.md](../../../GLOSSARY.md) و[ADR-0003](../../../docs/adr/0003-postgresql-and-central-server.md) و[ADR-0004](../../../docs/adr/0004-four-school-roles.md) و[issue-tracker.md](../../../docs/agents/issue-tracker.md) و[spec.md](../spec.md) (المرحلتان 3.5 و3.6 وقسم التسليم) و[decision.md](../wave-1/decision.md) و[review.md](../../../wave-5/review.md) و[batch-11-review.md](../../../wave-5/batch-11-review.md) و[wave-6/review.md](../review.md) و[rehearsal-results.json](../rehearsal-results.json) و[parallel-acceptance.md](../parallel-acceptance.md) القسم 3. ملحوظة مسار: `parallel-acceptance.md` موجود فعلياً في `.scratch/multi-school/wave-6/` لا في جذر `multi-school/` كما ورد في التكليف.

## ما نُفّذ فعلاً (بالملفات المملوكة فقط)

1. **إنشاء** `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch12aO11SupportAndIncidentTests.cs` — 7 اختبارات على الأسطح القائمة، دون لمس `MultiSchoolFixture.cs` ولا `RegistrySchema.cs` ولا أي كود إنتاج:
   - `P12A01SupportRoleReadsOnlyDiagnosticColumnsAndAuditAndEveryWriteIsDeniedWithoutEffect` (P12A-01، حي على PostgreSQL): دور الدعم يقرأ أعمدة `(tenant_id, status, revision, access_generation)` من `registry.routing` وصفوف `registry.audit_events`، وتُرفض بـ42501 قراءة `database_name`/`credential_ref` و`registry.tenants` وإلحاق تدقيق وتحديث سجل وحذف/قطع تدقيق؛ لقطة قبل/بعد (مراجعة، جيل، حالة، عدّاد تدقيق) متطابقة.
   - `P12A01RegistrySupportRoleCannotConnectToEitherSchoolDatabase` (P12A-01، حي): اتصال الدعم بقاعدتي المدرستين مرفوض بـ42501، وهوية المدرستين لم تتغير.
   - `P12A07SuspendedTenantRoutingRejectsEveryLaterResolveWithoutResolvingCredentials` (P12A-07، حي): موجّه حي (`TenantRouter` الحقيقي فوق `RegistryReader`) يرفض مستأجراً معلّقاً ثلاث مرات بالرمز ومرة بالمعرف بـ`TenantNotActiveException`، وعدد حلول الاعتماد صفر.
   - `P12A04SuspensionDuringLiveWatchEndsStreamAtNextTickAndStopLatencyIsMeasuredNotJudged` و`P12A04AccessGenerationBumpDuringLiveWatchEndsStreamAtNextTickAndStopLatencyIsMeasuredNotJudged` (P12A-04، وحدوي فوق بوابة `OfficeWatchGate` القائمة بموجّه وجلسة اصطناعيين): التعليق أو رفع الجيل أثناء اشتراك حي ينهي البث عند النبضة التالية برسالة عامة واحدة، وعدد قراءات المراجعة لا يتقدم، وزمن التوقف **يُقاس ويُسجل في مخرجات الاختبار فقط** دون أي مقارنة بعتبة D03 غير المعتمدة (مهلة الثلاثين ثانية في الكود حارس حيوية للاختبار فقط لا حكم أداء).
   - `P12A07RevokedLiveAuthorizationEndsWatchAndEveryLaterTickWithOldPinIsDenied` (P12A-07، وحدوي): إبطال التفويض الحي يرفض ثلاث نبضات لاحقة بالدبوس القديم دون قراءة مراجعة جديدة.
   - `P12A07ForeignTenantSessionAndMissingLoginCodeAreDeniedBeforeRevisionReadGapEquivalentForMissingSupportSessionService` (معادل رفض P12A-02 على السطح القائم): جلسة مؤسسة أ مع توجيه ب تُرفض داخل ب، والبوابة بلا رمز دخول ترفض قبل أي توجيه، وصفر قراءات مراجعة.
2. **إنشاء** `.scratch/multi-school/wave-6/agent-reports/o11-evidence-template.md` — قالب دليل اصطناعي بجدول سيناريوهات P12A-01..07، وقسم قياس مسجل دون حكم، وقسم فجوات مصرَّح بها (P12A-02/03/05/06 وتنبيه تسمية `SupportSession` الخاص بحصص دعم الأساتذة)، وقسم قرار إخطار اصطناعي فارغ، **وخانات اعتماد بشري فارغة قصداً** مع تنبيه أنها تُملأ من أصحابها وقت التنفيذ الفعلي فقط.
3. **هذا التقرير**: `.scratch/multi-school/wave-6/agent-reports/agent-4-batch12a-o11.md`.

لم أعدّل أي ملف غير مملوك. يظهر `git status` على `MultiSchoolFixture.cs` و`RegistrySchema.cs` بحالة معدَّل من العمل غير الملتزم الجماعي السابق لجلستي؛ لم أكتب فيهما حرفاً، ولم ألمس `appsettings.json` (لا يظهر في الحالة)، ولم أنفذ أي تبديل فرع أو checkout أو stash أو commit أو push أو deploy، ولم أبنِ الحل كاملاً.

## ما جُرّب وأمر التشغيل ونتيجته بالأرقام

بيئة جلستي لم تتضمن أي إعداد PostgreSQL اختباري (`PENCIL2_TEST_POSTGRES19_CS` و`PENCIL2_TEST_POSTGRES_CS` غير مضبوطين، دون طباعة أي قيم)؛ لذلك كُتبت اختبارات P12A-01/P12A-07 الحية بنمط التجهيزة القائم `MultiSchoolPostgreSqlFact` + `DisposableCluster` لتُشغَّل لاحقاً من المنسق في بيئة loopback مهيأة، بينما اختبارات بوابة OfficeWatch الوحدوية قابلة للتشغيل الآن وشُغّلت فعلاً.

الأمر المستهدف المنفذ (بناء مشروع الاختبارات فقط، عامل xUnit واحد):

```text
dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj --filter "FullyQualifiedName~Batch12aO11SupportAndIncidentTests" -p:XunitMaxParallelThreads=1 --nologo -v minimal
```

النتيجة: **Passed 4 ،Skipped 3 ،Failed 0 ،Total 7** (مدة التشغيل 119ms بعد البناء). الناجحة هي اختبارات البوابة الأربع؛ المتجاوزة الثلاث هي الحية المشروطة بغياب PostgreSQL في هذه الجلسة، وتجاوزها هو السلوك المقصود للتجهيزة لا اجتياز لها هنا.

قياسا P12A-04 المسجلان من مخرجات الاختبار في تشغيل مفصل `--no-build` على الاختبارين نفسيهما (عينة واحدة لكل منهما، نبضة بوابة اصطناعية على هذا الجهاز):

| السيناريو | زمن التوقف المقاس | الحكم |
|---|---:|---|
| التعليق أثناء اشتراك حي | 0.566 ms | مسجل فقط — لا يُقارن بعتبة D03 |
| رفع جيل الوصول أثناء اشتراك حي | 3.189 ms | مسجل فقط — لا يُقارن بعتبة D03 |

هاتان القيمتان لا تثبتان هدف الخمس ثوانٍ المقترح ولا تنفيانه؛ هما زمن معالجة نبضة اصطناعية واحدة لا زمن إغلاق اشتراك حي على PostgreSQL وشبكة حقيقيين، ويبقى الحقلان مفتوحين في القالب إلى أن يعتمد D03 وتُعاد القياسات في تمرين فعلي.

## ما بقي صراحة (فجوات للمنسق)

- **تشغيل الاختبارات الحية الثلاث** على PostgreSQL 19 اختباري معزول على loopback بضبط المنسق للمتغيرين و`PENCIL2_REQUIRE_POSTGRES_TESTS=1`، وإرفاق TRX وبصمته في حزمة الدفعة 12أ؛ لم تُشغَّل في جلستي لغياب البيئة، ولا أزعم اجتيازها.
- **P12A-02 غير منفذ كسيناريو كامل:** لا خدمة جلسات دعم منصة ولا مصادقة ثانية خاصة بالدعم ولا مخزن موافقات (مدير/مفوض + مسؤول تشغيل ثانٍ) في الكود الحالي. المنفذ هو معادل الرفض على السطح القائم فقط، ووثّقته كفجوة في القالب مع نمط المراقبة TOTP بوصفه سابقة لا هوية دعم.
- **P12A-03 غير منفذ:** لا مسار تعديل أثناء الدعم بموافقة منفصلة ونقطة رجوع. المثبت هو رفض كتابة دور الدعم على مستوى القاعدة (P12A-01) فقط.
- **P12A-05 غير منفذ كتمرين طاولة:** لم أجرِ تمرين اختلاط مزعوماً موثقاً (حجب بنطاق، صيانة أدلة، شروط إعادة فتح). مسابير الاختلاط القائمة (T03/T24/T25) لم تُعد بوصفها تمرين حادث.
- **P12A-06 ورقي فقط:** حقول سجل القرار جاهزة في القالب فارغة؛ تعبئتها وتقييم الإبلاغ يبقيان لقائد الحادث ومسؤول حماية المعطيات وقت التمرين الفعلي (D07 غير محسوم).
- **التحقق المستقل وتوقيع النسخة المرشحة (12أ كاملة) لم ينفذا،** وقرارا فتح المؤسستين في الدفعة 13 لم يُمسَّا، ولا أمنح أي اعتماد D01–D08. إضافة أسماء الاختبارات الجديدة إلى قائمة الاختبارات الإلزامية في CI قرار منسق/إصدار خارج ملفاتي.
- **تنبيه تسمية للمنسق:** `SupportSession` القائم في `Pencil2.Domain.Teachers` يخص حصص دعم الأساتذة؛ يجب تسمية أي خدمة دعم منصة لاحقة باسم مختلف صراحة حتى لا تختلط في البحث والمراجعة.

## التعارض مع ADR

- **لا تعارض مع [ADR-0003](../../../docs/adr/0003-postgresql-and-central-server.md):** الاختبارات الحية اصطناعية على loopback عبر التجهيزة القائمة، والوحدوية لا تصل قاعدة أصلاً؛ لم يُمس مسار إنتاجي ولا إعداد اتصال. عدم الحكم على عتبة الخمس ثوانٍ يطابق كون أهداف D03 مفتوحة في قرار الموجة الأولى.
- **لا تعارض مع [ADR-0004](../../../docs/adr/0004-four-school-roles.md):** لم أضف دوراً مدرسياً خامساً؛ جلسة البوابة الاصطناعية تستعمل دور `directeur` القائم نمطاً، ودور دعم السجل هو دور قاعدة بيانات تشغيلي قائم أصلاً منفصل عن الأدوار المدرسية الأربعة. أي خدمة دعم منصة لاحقة يجب أن تبقى هوية منصة مستقلة لا دوراً مدرسياً، وإلا لتعارضت مع مصفوفة ADR-0004 الثابتة الأدوار.
- **يتسق مع قرار الموجة الأولى (الدفعة 03/D03):** فصل دور القراءة عن الإلحاق والإدارة وفصل التوجيه الحي عن أي سماح سابق هو السلوك المثبت حرفياً في الاختبارات الجديدة، دون توسيع أي منح.
- لم أعدّل أي كود إنتاج، فلا حاجة في هذه الجلسة إلى إعادة بناء أو إعادة نشر `Pencil2.Server` على `https://nibras.flashhub.net/` من أجل ملفاتي؛ تبقى إعادة البناء والاختبار الكامل والتشغيل الحي من مهام المنسق.
