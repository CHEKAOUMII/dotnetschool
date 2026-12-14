# وكيل 1 — استكمال بروفة 12: أمر `school adopt` (تبنّي قاعدة مدرسية قائمة)

**الحالة: تنفيذ كود واختبارات مكتوبان ومبنيان بنجاح؛ التحقق الفعلي على قاعدة البيانات لم يحدث في بيئة هذا الوكيل لغياب إعدادات PostgreSQL الاختبارية. لا اعتماد D03 ولا قرارات D01–D08 ولا توقيع مراجعة مستقلة. بيانات اصطناعية فقط. لا أسرار في هذا التقرير (أسماء متغيرات بيئة فقط، دون قيم).**

## ما نُفّذ فعلاً بالملفات (المملوكة حصراً)

| الملف | ما تغيّر |
|---|---|
| `dotnet/src/Pencil2.Migrator/Schools/Adoption/SchoolAdoptionService.cs` (جديد) | خدمة التبنّي `SchoolAdoptionService` مع `SchoolAdoptionRequest` و`SchoolAdoptionPlanResult` و`SchoolAdoptionResult` و`SchoolAdoptionException` وتصنيف مخطط نقي `ClassifySchema` (AtHead/OlderPrefix/EmptyHistory/UnknownHistory/DivergedHistory) ومساعدَي `TotalUsers`/`CountsPreserved`. |
| `dotnet/src/Pencil2.Migrator/Schools/SchoolCommand.cs` (تعديل ربط فقط) | قبول فعل `adopt`، وصيغة `school adopt --manifest <path> --plan` للمعاينة القرائية، وبناء طلب التبنّي من البيان القائم (نفس اشتقاق اسم القاعدة/المالك/مرجع الاعتماد)، وخريطة رمز خطأ التبنّي في مخرج الخطأ. لم تتغيّر صيغة الأفعال الأخرى. |
| `dotnet/src/Pencil2.Migrator/Program.cs` (سطر استعمال واحد) | إضافة سطر `school adopt [--plan]` إلى نص الاستعمال فقط. |
| `dotnet/tests/Pencil2.Migrator.Tests/SchoolAdoptionCommandRehearsalTests.cs` (جديد) | 10 حالات: 4 نقية بلا قاعدة و6 على PostgreSQL الاختباري بنمط `MigratorPostgresDatabase` المحلي. |
| هذا التقرير | `.scratch/multi-school/wave-6/agent-reports/agent-1-adopt.md` |

لم يُعدَّل أي ملف آخر. لم يُبدَّل فرع ولم يُعمل `checkout`/`stash`/`commit`/`push`/`deploy`، ولم يُمسّ `appsettings.json`، ولم يُربط أي مسار HTTP/واجهة.

### سلوك الخدمة المنفّذ

- **(أ) معاينة `PlanAsync` بلا كتابة:** تلتقط بصمة `SchoolBaseline` القرائية (§4.1)، وتفحص `current_database()` والمالك (`datdba`) والمستخدم الحالي والجلسة ومعرّفات الهوية الداخلية وعدد المديرين الفعّالين، وتصنّف المخطط مقابل ترحيلات هذه النسخة، وتستعلم تعارضات السجل قرائياً (`CheckConflictsAsync`) وحالة التجهيز القائمة. الحواجز المسماة: `adopt-database-mismatch` (اسم قاعدة لا يطابق الوجهة المقصودة) و`adopt-owner-mismatch` (عند تقديم مالك متوقع) و`adopt-identity-conflict` (هوية داخلية مختلفة أو متعددة) وحواجز المخطط الثلاثة و`adopt-directeur-missing` و`adopt-registry-conflict` و`adopt-not-provisioning` و`adopt-operation-payload-conflict` و`adopt-already-registered-other-operation`. تعارضات السجل التي تخص المؤسسة نفسها بحقول مطابقة تُعامل بوصفها تسجيلاً قائماً (مسار إعادة/استئناف)، لا مانعاً. المعاينة لا تنشئ مجلدات ولا ترحيلات ولا صفوف سجل.
- **(ب) الختم والتسجيل مرة واحدة:** عند مخطط أقدم-بادئة فقط يُشغَّل `SchoolSetupService.ApplySchemaStepAsync` القائم (بوابة dry-run تاريخ/انحراف ثم تطبيق) قبل أي ختم؛ عند انحراف/جهل/تاريخ فارغ يُرفض قبل أي كتابة. ثم يُختم الهوية عبر `SchoolTenantIdentity.EnsureAsync` القائم (إدراج مرة واحدة، `AlreadyPresent` عند الاستئناف، رفض هوية أجنبية دون كتابة فوقها)، ثم يُسجَّل الوجهة عبر `SchoolRegistry.ReserveAsync` القائم بحالة `Provisioning` وحزمة بيان (manifest digest) مشتقة من الطلب. الإعادة بنفس `OperationId` والحمولة تعيد التشغيل (`IsReplay`) بلا أثر ثانٍ؛ معرف عملية مختلف ضد مؤسسة مسجلة أصلاً يُرفض في طبقة الخدمة قبل الكتابات (انظر التعارض الموثّق أدناه مع دلالة replay الخاصة بالسجل). التحقق الختامي يعيد قراءة السجل والهوية ويقارن عدادات الأساس قبل/بعد.
- **(ج) الاستئناف بعد انقطاع محقون:** خطاف checkpoint اختياري (`AfterSchemaUpgrade`/`AfterIdentityStamp`/`AfterRegistryReserve`) يحاكي الانقطاع؛ الاستثناء المحقون ينتشر دون تغليف. `AdoptAsync` و`ResumeAsync` هما المسار نفسه القابل للاستئناف: إعادة قراءة حية، ختم `AlreadyPresent`، تسجيل واحد، ولا أي مساس بالمستخدمين أو كلمات المرور (الخدمة لا تكتب في جدول المستخدمين إطلاقاً) فلا مدير مكرر ولا تغيير اعتماد سُلّم أصلاً.
- **(د) مخطط سابق:** التصنيف النقي يفرّق البادئة الصحيحة عن الفارغ والمجهول والمنحرف. مسار الترقية المستعمل هو بوابة المخطط القائمة الموثّقة باختبارات `PostgresSchemaUpgradeTests` (`PopulatedBaselineUpgradesWithoutChangingGradeUndoLinks` و`FourRolesUpgradeFrom0006MapsEveryLegacyRoleAndInvalidatesSessions`). قرّرت صراحة **عدم** استعمال `SchoolFleetMigrationRunner` (مسار أسطول يتطلب مُتحقق نقطة استعادة ومسبار قراءة/كتابة يكتب صفوفاً) لتبنّي قاعدة واحدة؛ أي تاريخ غير بادئة صحيحة يُرفض بأمان بلا ختم ولا تسجيل. بوابة المدير الفعّال عند المخطط الأقدم تُرحَّل إلى ما بعد الترقية (الأدوار القديمة لا تحمل اسم `directeur` بعد)، وقبل الختم/التسجيل.
- **(هـ) رفض قاعدة مؤسسة أخرى:** هوية داخلية مختلفة، أو وجهة سجل يملكها مستأجر آخر، أو رمز/وجهة/رمز رسمي مسجل لغيرها ترفض في المعاينة قبل أي تغيير.

إعادة الاستعمال دون تكرار: `SchoolBaseline.CaptureAsync/Matches`، `SchoolRegistry.CheckConflictsAsync/ReserveAsync/GetProvisioningStateAsync`، `SchoolTenantIdentity.EnsureAsync/ReadIdentityIdsAsync`، `SchoolOwnershipRules.Decide`، `SchoolSetupService.ApplySchemaStepAsync`، `SchoolReadinessVerifier.CompiledMigrationIds`، `SchoolRegistryValidation`، `SchoolConnections`. لم يُستعمل `SeedReferencesStep` (يرفض قاعدة فيها بيانات مدرسة أصلاً) ولا إنشاء المدير (القاعدة المتبناة تملك مديرها القائم) ولا إنشاء جذور ملفات.

## ما جُرّب وأمر التشغيل ونتيجته بالأرقام

بيئة هذا الوكيل: متغيرات `PENCIL2_TEST_POSTGRES_CS` و`PENCIL2_TEST_POSTGRES19_CS` و`PENCIL2_REQUIRE_POSTGRES_TESTS` و`PENCIL2_SCHOOL_*` و`PENCIL2_TEST_PG_BIN` **غائبة كلها** (أُثبت الغياب دون طباعة قيم)، ولا `pg_ctl` ولا خدمة PostgreSQL ولا Docker على الجهاز. لذلك لم تُشغَّل أي حالة قاعدة بيانات فعلياً هنا، ولم أستعمل `Assert.Skip`: حالات DB تتبع النمط المحلي (`TryCreateAsync` يعيد null فيرجع الاختبار دون تأكيد، ويصرخ صراحة مع `PENCIL2_REQUIRE_POSTGRES_TESTS=1` وغياب الاتصال). عُدّتها أدناه بوصفها **غير مُثبتة**، لا نجاحات.

| # | أمر التشغيل | النتيجة بالأرقام |
|---|---|---|
| 1 | `dotnet build dotnet/tests/Pencil2.Migrator.Tests/Pencil2.Migrator.Tests.csproj --nologo -v q` | نجاح: 0 تحذير، 0 خطأ، في 4.41 ثانية (بناء مستهدف لمشروع الاختبارات؛ لم يُبنَ الحل كاملاً). |
| 2 | `dotnet test … --no-build --filter "FullyQualifiedName~SchoolAdoptionCommandRehearsalTests"` | `Passed 10/10` شكلياً في 97 مللي ثانية؛ **التأكيدات الحقيقية المنفذة فعلياً 4 فقط** (تصنيف المخطط ×2، رفض طلب غير صالح قبل أي اتصال، رفض وسائط أمر مشوّهة دون تردد القيمة). الحالات الست لقاعدة البيانات رجعت فراغياً لغياب البيئة ولم تثبت شيئاً. |
| 3 | `dotnet test … --no-build --filter "FullyQualifiedName~SchoolCommandTests\|FullyQualifiedName~SchoolBaselineTests"` (فحص انحدار للأسطح المجاورة) | `Passed 9/9` في 112 مللي ثانية؛ حالات الأساس المعتمدة على قاعدة البيانات منها فراغية للسبب نفسه، والحالات النقية (مطابقة اللقطات، رفض اللقطات الفارغة، `plan` دون اتصالات) منفذة فعلياً. |

### ما تغطيه الحالات الست غير المنفذة هنا (جاهزة للتشغيل عند المنسّق)

1. `PlanWritesNothingThenAdoptRegistersOnceAndRejectsDifferentOperation`: معاينة بلا كتابة في القاعدتين، ختم + تسجيل `Provisioning` مرة واحدة، مطابقة بصمة §4.1 عدا الهوية المخدومة، بقاء بصمة المدير حرفياً، إعادة بنفس العملية، ورفض معرف مختلف.
2. `ResumeAfterInterruptionBetweenStampAndRegistrationPreservesDirecteurCredential`: حقن انقطاع عند `AfterIdentityStamp` (هوية موجودة وسجل فارغ)، ثم استئناف دون تكرار مدير/صفوف أو تغيير اعتماد.
3. `WrongDatabaseNameIsRefusedBeforeAnyWrite`: اسم وجهة خاطئ يُرفض قبل أي كتابة مع بقاء البصمة مطابقة.
4. `ForeignIdentityInDatabaseIsRefusedBeforeAnyWrite`: هوية أجنبية مختومة تُرفض ولا تُكتب فوقها ولا يُسجَّل شيء.
5. `RegistryDestinationOwnedByAnotherTenantIsRefusedBeforeStamp`: وجهة يملكها سجل آخر تُرفض قبل الختم.
6. `OlderSchemaFrom0006IsUpgradedThroughGatedStepWithoutLosingUsers`: ترقية 0006 عبر بوابة المخطط القائمة، بقاء 13 مستخدماً أرشيفياً وبصمة كلمة مورّدة بعينها، وانتقال الإدارة (`admin` ← `directeur`) بفعل ترحيل الأدوار الأربعة وحده.

## ما بقي صراحة (فجوات للمنسّق)

1. **إعادة التشغيل الحقيقية مطلوبة:** شغّل بمرشّح `SchoolAdoptionCommandRehearsalTests` على PostgreSQL 19 معزول بحلقة محلية مع `PENCIL2_TEST_POSTGRES_CS` و`PENCIL2_REQUIRE_POSTGRES_TESTS=1` و`xUnit.MaxParallelThreads=1`، ثم البناء والاختبار الكاملان كالمعتاد. لم أتحقق هنا من: عمل بوابة الأساس على مخطط 0006 (أعمدة/جداول تلك النسخة)، ولا أي سلوك قاعدة فعلي.
2. **أمر CLI عبر المنفّذ غير مجرّب:** `school adopt [--plan]` يتطلب `SchoolEnvironment` الاصطناعي الكامل وقاعدة بالاسم المشتق `p2_school_<tenant>` ودور مالك `p2_owner_<tenant>` موجودين مسبقاً (نفس قيد بقية أوامر `school`). بروفة الأسماء القديمة (`pencil2_schema_*`) تعمل على واجهة الخدمة فقط، كما في بروفة الموجة 06 القائمة. إن أراد المنسّق تبنّي CLI لأسماء قديمة فذلك تغيير في `SchoolManifest`/بيئة التشغيل خارج ملكيتي — يُوثّق كفجوة ولا يُعدَّل هنا.
3. **تزامن معرفَي عمليتين مختلفتين آنياً:** الرفض الصارم للمعرف المختلف مفروض بقراءة حالة قبل الكتابات (ضمان تسلسلي). سباق متزامن حقيقي بمعرفين مختلفين قد ينهار إلى دلالة replay الخاصة بالسجل لأن قفل `Reserve` بالرمز هو الحَكَم؛ يحتاج اختبار تزامن منفصلاً إن اعتُبر ذلك مانع قبول.
4. **الرجوع بعد فشل التحقق الختامي:** إن فشل التحقق بعد اكتمال الختم والتسجيل، ترفع الخدمة `adopt-verify-failed` وتترك الوجهة مختومة ومسجلة للحجر والمراجعة اليدوية؛ لا يوجد تراجع آلي (الهوية الثابتة لا تُمحى قصداً). يتطلب مسار حجر/فك حجر موثقاً من المنسّق.
5. **حدود التبنّي المقصودة خارج النطاق:** لا بذر مراجع ولا جذور ملفات ولا تحقق جاهزية خطوة 7 الكامل ولا تفعيل إلى `Active`؛ التبنّي ينتهي عند `Provisioning` كما في مهمتي. فتح الكتابة والتفعيل خطوة لاحقة ببواباتها (D05…) ولا يمنحها هذا العمل.
6. **في حال رفض المنسّق تفسير (د):** إن لم يُقبل مسار `SchoolSchemaStep` بوصفه «مسار Expand الآمن الموثق» لقاعدة واحدة، فالبديل المعتمد في الخدمة سهل القلب: رفض `OlderPrefix` قبل الكتابة واعتباره فجوة صريحة. لم أختر ذلك ابتداءً لأن المسار مثبت باختبارات ترقية قائمة، لكن القرار للمنسّق.

## التعارض مع ADR والقرارات

- **ADR-0003:** لا تعارض. العمل داخل PostgreSQL فقط، بيانات اصطناعية بعنقود اختباري معزول، ولا يمسّ إعداد الإنتاج اليومي ولا وضع SQLite الاختباري. ملاحظة موثقة: ADR-0003 بصيغته الحالية يفترض قاعدة مدرسية مشتركة، واتجاه «قاعدة لكل مؤسسة» هو مقترح تعديل wave-1 غير المعتمد بعد؛ عملي يسير في اتجاهه دون أن يدّعي اعتماده ولا يفتح أي مؤسسة.
- **ADR-0004:** لا تعارض. الخدمة لا تنشئ حسابات ولا تمسّ الأدوار الأربعة؛ تبنّي قاعدة فيها مدير قائم يحفظ حسابه كما هو، وترقية مخطط أقدم تمر عبر ترحيل الأدوار الأربعة القائم وحده.
- **قرار D01–D08:** لا يُمنح أي اعتماد هنا؛ الأهداف التشغيلية D03 ما زالت مفتوحة، وتوقيتات/أدلة هذه البروفّة قياسات اصطناعية لا بديل عنها.
- **اختلاف مقصود موثّق عن دلالة `SchoolRegistry.ReserveAsync`:** السجل وحده يعامل معرف عملية جديداً بحمولة مطابقة بوصفه replay؛ طبقة التبنّي أضيق قصداً (نفس العملية والرسالة البيانية للاستئناف، على نمط `school resume` القائم المقيّد بالرسالة الأصلية). إن رفض المنسّق هذا التشديد، يكفي إسقاط حاجب `adopt-already-registered-other-operation` مع بقية السلوك دون تغيير.
