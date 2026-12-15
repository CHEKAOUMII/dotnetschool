# نتائج المسار 3 — إدارة التلاميذ على الخادم (الدين التقني)

## الخلاصة

اكتمل تقسيم `StudentManagementEndpoints.cs` (نحو 950 سطرًا حُذفت من ملف التسجيل) إلى معالجات منفصلة لكل صفحة، مع الحفاظ على سلوك المسارات الـ17 وأسماء عمليات منع التكرار والصلاحيات والتصحيح المؤكد والمعاملة وسياق السنة والسلك. أُكمل التحقق الكامل مقابل الأصل في `HEAD` وأُضيف تحقق بنيوي/حماية جديد يمنع فقدان حماية أي مسار بعد النقل.

ملاحظة عن حالة الوصول: عند بدء هذا التنفيذ وُجدت ملفات المعالجات المستخرجة و`StudentManagementEndpointSupport.cs` موجودة فعلًا ومترجمة بنجاح (أنشأها الوكيل السابق قبل توقفه عند مرحلة الاختبارات). العمل هنا كان إثبات اكتمالها مقابل الأصل، وتشغيل اختبارات السلوك والبنية والانحدار دون تخفيف، وإضافة تحقق الحماية وسجل النتائج هذا.

## الملفات

| الملف | الدور |
|---|---|
| `dotnet/src/Pencil2.Server/Endpoints/StudentManagementEndpoints.cs` | التسجيل فقط: ثوابت الصفحات الأربع (`students-register`/`students-movement`/`students-status`/`students-files`)، المسارات الـ17، بيانات منع التكرار الثمانية، وخدمات DI وحلّ الخدمات (`ResolveQueryService`/`ResolveCommandService`/`ResolveMovementCorrectionService`) |
| `dotnet/src/Pencil2.Server/Endpoints/StudentRegisterEndpoints.cs` | معالجات صفحة التسجيل (تفصيل، فهرس الرموز، بحث السلك، حفظ، حذف) |
| `dotnet/src/Pencil2.Server/Endpoints/StudentMovementEndpoints.cs` | معالجات الحركات (قائمة، أقسام، تسجيل، لقطة تصحيح، تصحيح) |
| `dotnet/src/Pencil2.Server/Endpoints/StudentStatusEndpoints.cs` | معالجات الوضعية (استعلام، تحديث جماعي) |
| `dotnet/src/Pencil2.Server/Endpoints/StudentFileEndpoints.cs` | معالجات ملفات التلاميذ (قائمة، تبديل، حفظ جماعي، لقطة تصحيح، تصحيح) |
| `dotnet/src/Pencil2.Server/Endpoints/StudentManagementEndpointSupport.cs` | المنطق المشترك ذو المعنى: استرجاع إصدار الإعداد، مطالبة منع التكرار، رسائل الأخطاء الموحدة، فحص السلك، فحص سنة الجلسة، منع التخزين المؤقت للقطة التصحيح، ومعاملة التصحيح المؤكد مع استعادة الرمز عند التراجع |
| `dotnet/tests/Pencil2.Server.Tests/StudentManagementEndpointProtectionTests.cs` | تحقق بنيوي/حماية جديد (7 اختبارات) يقرأ ملفات المصدر، أضيف في هذا المسار |

لم يُلمس `Program.cs` في هذا المسار، ولا أي ملف لوكلاء المسارات الأخرى. لم يُستخدم `git reset`/`commit`/`stash`، ولم يحدث أي نشر.

## حدود المسؤوليات الواضحة

- **تسجيل المسارات** بقي في `StudentManagementEndpoints.cs` وحده، بما فيه `IdempotencyMetadata` لكل كتابة. لا توجد تسجيلات مسارات داخل ملفات المعالجات.
- **الصلاحيات** بقيت عند كل معالج كتابي بـ`AccessPolicy.Require(actorProvider.Current, Capability.…)` تسبق حارس الصفحة `RequireAcademicPageAsync`. لم تُنقل أي قدرة إلى الدعم المشترك؛ بل إن اختبار الحماية الجديد يمنع نقلها هناك.
- **التصحيح المؤكد والمعاملة**: المعالجات الثلاثة المصحِّحة (حفظ التلميذ التاريخي، تصحيح الحركة، تصحيح الملف) ما زالت تستدعي `ExecuteWithConfirmedCorrectionAsync`، وتجري الكتابة داخل `StudentManagementEndpointSupport.InCorrectionTransactionAsync` الذي يحتفظ بمنطق التراجع نفسه: عند فشل المعاملة مع `LastDataTransactionRolledBack` يُستعاد رمز التصحيح أحادي الاستخدام، ثم يُصفَّر المُستعِد في `finally` كما في الأصل.
- **منع التكرار**: أسماء العمليات الثمانية ووضعها `Handler` وقدراتها ومرشح `IdempotencyEndpointFilter` ثابتة في التسجيل (`students.register.save/.delete`، `students.movements.record/.correct`، `students.status.bulk-update` بقدرة `StudentsWrite`؛ و`students.files.toggle/.bulk/.correct` بقدرة `StudentFilesWrite`). وداخل المعالجات تُسترجع مطالبة الكتابة عبر `RequireIdempotencyClaim` بالرسائل نفسها الأصلية حرفيًا.
- **سياق السنة والسلك**: فحص اختلاف السلك عن السلك النشط (`RequireRequestedCycle` للتصحيحات، و`RejectDifferentCycleWhenSpecified` لاستعلام الوضعية)، وفحص أن السجل ضمن سنة الجلسة (`RequireRecordInSessionYear` مع رمز `SESSION_SCHOOL_YEAR_MISMATCH` والرسائل العربية نفسها) في الحذف والتحديث وحفظ الملفات الجماعي، ومنع تخزين لقطات التصحيح (`no-store`) — كلها بنفس النصوص والرموز والترتيب الأصلي.

## المقارنة مع الأصل (`git show HEAD:…/StudentManagementEndpoints.cs`)

قورنت المعالجات السبعة عشر معالجًا معالجًا (قوائم تسلسل القدرات والنصوص الحرفية وأعداد أجزاء الحماية):

- المسارات الـ17 والطرق والمعالجات: مطابقة.
- عمليات منع التكرار الثمانية وقدراتها ووضعها `Handler`: مطابقة.
- `RequireAcademicPageAsync`: ‏17 في الأصل و17 بعد التقسيم.
- `AccessPolicy.Require`: ‏15 في الأصل و15 بعد التقسيم، وبتسلسل القدرات نفسه لكل معالج.
- `ExecuteWithConfirmedCorrectionAsync`: ‏3 و3.
- الفروق النصية الوحيدة هي النقل المقصود إلى الدعم المشترك: رموز `CORRECTION_CONFIRMATION_REQUIRED` و`CORRECTION_REASON_REQUIRED` ونوع الخطأ `Validation` ورسالة اختلاف السلك ورمز `SESSION_SCHOOL_YEAR_MISMATCH` و`no-store` أصبحت معرفة مرة واحدة في `StudentManagementEndpointSupport.cs` وتُستدعى من مواضعها الأصلية نفسها (مثلًا `RequireIdempotencyClaim` تُستدعى في المواضع الثمانية نفسها، و`CurrentConfigVersion` في المواضع السبعة نفسها).
- `unitOfWork.ExecuteAsync`: ‏9 في الأصل مقابل 7 بعد التقسيم تفسيره أن مسارات التصحيح الثلاثة تمر الآن عبر استدعاء الدعم المشترك الواحد بدل ثلاث نسخ.

## نتائج الاختبارات

شُغّلت الاختبارات بأمر `dotnet test` المعتاد ومخرجات معزولة تحت مجلد مؤقت خارج الشجرة، دون أي سكربتات التفاف.

### خط الأساس (قبل التقسيم، من ملفات الوكيل السابق)

- `students-baseline/student-management-before.trx`: ‏7/7 ناجحة (`StudentManagementEndpointsTests`).
- `students-baseline/authorization-architecture-before.trx`: ‏11/12 ناجحة؛ الإخفاق السابق الوحيد `EveryApplicationWriteMethodCallsAuthorizationGuardOrIsJustified` بسبب `SchoolCalendarService.WithDeferredRefresh` — مسجل هنا منفصلًا كما هو، وهو خارج نطاق هذا المسار ولم يُخفَّف ولم يُمس.

### بعد التقسيم

| التشغيل | النتيجة |
|---|---|
| بناء `Pencil2.Server` | ناجح، ‏0 تحذيرات و0 أخطاء |
| اختبارات سلوك التلاميذ `StudentManagementEndpointsTests` (7) | ‏7/7 ناجحة (تسجيل وحذف وتصحيح تاريخي ومنع تكرار وعزل سلك وحركات ووضعية وملفات وأدوار) |
| اختبارات الحماية الجديدة `StudentManagementEndpointProtectionTests` (7) | ‏7/7 ناجحة |
| التشغيل المشترك النهائي للفئتين | ‏14/14 ناجحة |
| `ApplicationAuthorizationArchitectureTests` | ‏11/12 ناجحة — الإخفاق الوحيد نفسه السابق (`SchoolCalendarService.WithDeferredRefresh`)، لا إخفاقات جديدة |
| `OperationInventoryPostgreSqlTests` | **متخطّى (Skipped)** لعدم توفر بيئة PostgreSQL في هذه الآلة؛ انظر «ما لم يتحقق» |

### حساسية تحقق الحماية الجديد (فحص تشويه)

غُيّر اسم العملية `students.files.toggle` مؤقتًا إلى `students.files.toggle-mutated` فأخفق اختبار `RegistrationKeepsEveryIdempotencyOperationCapabilityFilterAndMode` كما هو متوقع (فشل واحد مقصود)، ثم أُعيد الاسم الصحيح فورًا وأكد التشغيل النهائي المشترك ‏14/14. لم يبقَ أي أثر للتشويه في الملفات.

### ما يثبّته تحقق الحماية الجديد

1. المسارات الـ17 بطرقها ومساراتها ومعالجاتها المؤهلة في ملف التسجيل، وعدم وجود أي تسجيل مسار داخل ملفات المعالجات.
2. عمليات منع التكرار الثمانية بأسمائها وقدراتها ووضع `Handler` ومرشح `IdempotencyEndpointFilter` مرة واحدة لكل منها.
3. ثوابت الصفحات الأربع التي تعتمد عليها ملفات أخرى (مثل `CalendarAndSettingsEndpoints.cs`).
4. كل معالج يحتفظ بحارس صفحته الصريح، وكل معالج كتابي/تصحيحي بقدراته المسماة صراحة قبل حارس الصفحة، وبأجزاء الحماية الخاصة به (مطالبة منع التكرار، فحص السنة/السلك، `ExecuteWithConfirmedCorrectionAsync` و`InCorrectionTransactionAsync` للتصحيحات، منع التخزين للقطات).
5. كل معالج معرّف مرة واحدة فقط في ملف تقسيمه المتوقع، ولا تعريفات معالجات في ملفي التسجيل أو الدعم.
6. الدعم المشترك يحتفظ بمنطق استعادة رمز التصحيح عند التراجع وفحص اختلاف السلك ورموز أخطاء التصحيح و`no-store`، ولا يمتص أي فحص قدرة من المعالجات.

## ما لم يتحقق في الجولة الأولى

- **جرد العمليات على PostgreSQL**: `OperationInventoryPostgreSqlTests.RegisteredMutationsHaveASingleCanonicalOperationOrAnExplicitException` تخطّى هنا لغياب بيئة PostgreSQL، لذا لم يُتحقق في هذه الجولة من العدّ الكلي العالمي (92 عملية) على قاعدة حقيقية. يغطي تحقق المصدر الجديد عمليات هذا المسار الثماني والمسارات السبع عشرة كاملة، لكن يبقى تشغيل اختبار الجرد في بيئة PostgreSQL مطلوبًا لإغلاق هذه النقطة — وهو ضمن مراجعة التكامل للمنسق.
- **إخفاق البنية السابق** `SchoolCalendarService.WithDeferredRefresh`: بقي كما هو في خط الأساس (11/12)، خارج نطاق المسار 3، ولم يُخفَّف أي تحقق معماري لتمريره.
- أثناء العمل كسر ملف اختبار لوكيل متوازٍ (`StagedUploadPurgeTests.cs`) تجميع مشروع الاختبارات لحظيًا ثم أصلحه صاحبه؛ لا علاقة له بهذا المسار وأعيدت بعده كل التشغيلات النهائية بنجاح.

## مراجعة التكامل اللاحقة في 13 دجنبر 2026

- قارنت المراجعة المعالجات السبعة عشر بالأصل وتتبّعت انتقال فحوص السلك والسنة والتصحيح إلى المكوّن المشترك. أصبحت اختبارات الحماية تقرأ وصف كل واحد من مسارات الكتابة الثمانية من الخادم الفعلي داخل مضيف الاختبار وتطابق العملية والصلاحية ونمط المعاملة مع عنوانه. بذلك يُكشف تبادل عمليتين حتى لو بقي العدد الإجمالي ثابتًا.
- نجحت 21 حالة شملت إدارة التلاميذ والحماية والتصحيح. نجح كذلك اختبار جرد العمليات على PostgreSQL 19 المعزول، واختبار إعادة طلب الحركة مع بقاء صف واحد بعد الدخول من جديد. يمكن إعادة التحقق باستخدام [المشغّل المحلي](../../dotnet/tools/Invoke-LocalOfficeConcurrency.ps1) مع `-Suite Inventory` و`-PostgresNativeDirectory` لمجلد الحزمة المحلية.
- صُنّف إنشاء نسخة الخدمة بواسطة `SchoolCalendarService.WithDeferredRefresh` كعملية بلا كتابة بعد التحقق من جسمها. يثبت اختبار جديد منع إعادة فتح السنة دون صلاحية واستقلال تحديث النسخة الأصلية. نجحت اختبارات التقويم وبنية التفويض الستة والعشرون دون تغيير قواعد الفحص.

## تنبيه التفعيل

وفق `AGENTS.md`: عُدّل مشروع خادم (`Pencil2.Server`) في هذا المسار (تقسيم داخلي دون تغيير سلوك)، لذا يجب إعادة بناء `Pencil2.Server` وإعادة نشره على `https://nibras.flashhub.net/` حتى يسري الكود الجديد في الإنتاج. لم يتم أي نشر في هذا المسار التزامًا بنطاق المهمة؛ الخطوة التالية المطلوبة هي مراجعة التكامل ثم النشر من المنسق.
