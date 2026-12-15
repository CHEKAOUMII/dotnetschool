# مراجعة مستقلة لتنفيذ تعدد المؤسسات

**القرار في 15 دجنبر 2026** أبقوا تشغيل المؤسسة الحالية كما هو. لا تفتحوا المؤسسة الثانية على هذه النسخة. بعض سيناريوهات عزل مدرستين نجحت على PostgreSQL 19، لكن مسار الإقلاع القابل للنشر غير مكتمل. اختبارات العميل كشفت أيضاً عيبين يمكن إعادة إنتاجهما حتى مع نجاح اختبارات الخادم.

قارنت [المواصفة 1.1](../../.scratch/multi-school/spec.md) بتنفيذ الموجات 1–11 على الفرع `feature/multi-school-waves-1-11` باستخدام `git diff 91a57dec...7d5e4293`. راجعت المسارات المرتبطة بالقبول داخل فرق يشمل 806 ملفات، وقارنت النتائج مع [المراجعة السابقة](multi-school-implementation-review-2026-12-14.ar.md) والرأي المرفق في المحادثة. المساران المذكوران للمراجعة السابقة يحيلان إلى الملف نفسه. لا تشمل المراجعة فحص الخادم المنشور أو إعداداته الفعلية.

## التحقق المنفذ

- نجح بناء الحل كاملاً في وضع Debug بلا أخطاء أو تحذيرات.
- شغّلت كامل اختبارات سطح المكتب. نجح **2436 من 2438** وفشل اختباران معماريان، دون أي تجاوز. استغرق التشغيل 10 دقائق و5 ثوانٍ. الفشلان موضحان في قسم المعايير.
- نجحت **165 من 165** في ثلاث مجموعات مختارة دون تجاوزات، على مختبر محلي مؤقت لـ PostgreSQL 19.0 ببيانات اصطناعية. نجحت [5 حالات لمدرستين](../../.scratch/multi-school/wave-11/coordinator-runs/independent-5b5736-e2e.trx)، و[17 حالة للمشغّل والترحيل والدعوات](../../.scratch/multi-school/wave-11/coordinator-runs/independent-5b5736-migrator-live.trx)، و[143 حالة للسجل والتوجيه والاشتراكات](../../.scratch/multi-school/wave-11/coordinator-runs/independent-5b5736-g2.trx). تشمل الخمس رفض جلسة المدرسة الأخرى، وتكرار معرف العملية، واختلاف المخطط، وبقاء البيانات بعد إعادة التشغيل. تقارير TRX محلية. أمر الإعادة هو تشغيل [سكربت الموجة 11](../../.scratch/multi-school/wave-11/coordinator/run-final-checks.ps1) بالمعاملات `-Groups e2e,migrator-live,g2` وبادئة مستقلة.
- شغّلت تجربتين منفصلتين على مكتبات العميل المبنية بمعالج HTTP محلي وهمي وملفات مولّدة في الذاكرة. تفاصيلهما في البندين 3 و4. لم أشغّل كامل مجموعات الخادم والبنية التحتية والحمل والتعافي، ولم أفحص حماية الفرع على المنصة المستضيفة.

## Spec — مطابقة المواصفة

تحدد [حدود الإصدار الأول](../../.scratch/multi-school/spec.md#L39) المرحلة 4 نهايةً له. البنود 1–7 تخص هذا الإصدار. البندان 8 و9 يخصان مرحلتين لاحقتين.

### 1. مانع إطلاق — الخادم والعميل وأداة المشغّل لا يوفّرون مساراً إنتاجياً مشتركاً

يمرر [مدخل الخادم](../../dotnet/src/Pencil2.Server/Program.cs#L47) محلّل اعتماد فارغاً، ويرفض [فحص التركيبة](../../dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs#L161) غيابه وأي بيئة خارج Testing. [العميل](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs#L109) يعطّل توجيه المؤسسات افتراضياً. [أداة التشغيل](../../dotnet/src/Pencil2.Migrator/Schools/SchoolCommand.cs#L294) تحصر الاتصال في مختبر محلي، وتسليم الاعتماد [اصطناعي](../../dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs#L21).

حتى مع تهيئة المضيف التجريبي، تغيب وظائف من [الخادم المعتاد](../../dotnet/src/Pencil2.Server/Program.cs#L212) عن [المضيف](../../dotnet/src/Pencil2.Server/Tenancy/SyntheticSchoolHost.cs#L95) و[المسارات الأكاديمية](../../dotnet/src/Pencil2.Server/Tenancy/TenantAcademics.cs#L35)، ومنها الأساتذة والغياب الأسبوعي والملفات المدرسية والمراسلات. [منظّف الملفات المؤقتة](../../dotnet/src/Pencil2.Server/Tenancy/TenantResourceServiceCollectionExtensions.cs#L70) مسجل بلا جدولة دورية في هذا المضيف.

**القبول المطلوب** تشغيل مدرستين من نقطة الدخول المخصصة للنشر على بيانات اصطناعية، والتحقق من دورة المدير والموظف والوثائق وتنظيف الملفات. الإبقاء على حواجز المختبر وإنشاء تركيبة إنتاجية بمحلّل اعتماد وقناة تسليم حقيقيين. تغيير الأعلام وحده سيوقف الإقلاع.

### 2. مرتفع — الرمز الرسمي قابل للانفصال عن السجل ويؤثر في قرار الاستيراد

تطلب [المواصفة](../../.scratch/multi-school/spec.md#L157) مراجعة تغيير الرمز الرسمي. [شاشة الهوية](../../dotnet/src/Pencil2.App/Settings/Views/SchoolIdentityView.xaml#L114) تسمح للمخول بتعديله. يتحقق [الخادم](../../dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs#L407) من مراجعة البيانات ثم [يحفظ الرمز المدرسي](../../dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityService.cs#L100) دون مطابقته مع الرمز الموثق في [السجل](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs#L227). يعتمد [فحص وجهة الاستيراد](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantImportDestinationGuard.cs#L55) على هذه القيمة القابلة للتغيير. إذا مُسحت يتحول اختلاف رمز ملف صريح إلى طلب تأكيد عند غياب تعارض مستقل في الاسم. [قرار الاعتماد](../../dotnet/src/Pencil2.Server/Imports/ServerImportCenterService.cs#L474) يقبل التأكيد في تلك الحالة.

هذه نتيجة تتبع للشيفرة. لم أغيّر رمز مؤسسة فعلية. الخطر يتعلق بصحة الوثائق والملفات المقبولة، ولا يدل على تغيير قاعدة توجيه الجلسة. ينبغي منع تغيير الرمز الموثّق من الحفظ العام وربط التصحيح بمراجعة السجل. أضيفوا إلى T26 حالة حذف الرمز من الهوية ثم تقديم ملف ذي رمز أ في ب مع تأكيد التغييرات، وتحققوا من رفضه وبقاء الصفوف كما هي.

### 3. مرتفع ومثبت بالتجربة — رد قديم يغيّر إصدار إعدادات المدرسة الجديدة

يُعيد [مدير الجلسة](../../dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs#L725) استخدام عميل العنوان المركزي. ينشر [عميل HTTP](../../dotnet/src/Pencil2.Contracts/Client/Pencil2HttpPilotClient.cs#L842) رقم الإعدادات قبل [فحص صلاحية الطلب](../../dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs#L523). يقبل [عداد الجلسة](../../dotnet/src/Pencil2.App/Services/Pilot/PilotSessionState.cs#L764) الزيادات فقط.

**إعادة الإنتاج** علّقت طلب بيانات الحساب للمدرسة أ، ثم أنشأت جلسة ب بالإصدار 3، وأكملت رد أ بالإصدار 100. رفض التطبيق جسم الرد باستثناء `BusinessRuleException` لكنه أطلق إشعار 100. بعد رد صحيح من ب بالإصدار 4 بقي العداد 100. بذلك قد تتوقف [إشعارات تحديث الإعدادات](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L1272) في ب. لم تُعرض بيانات تلميذ من أ في هذه التجربة.

اربطوا إشعار الإصدار بسياق الطلب الأصلي وافحصوا جيل الجلسة قبل أي تغيير. كرروا الاختبار للعملاء المتخصصين. معيار [T15 وT16](../../.scratch/multi-school/spec.md#L255) أن يبقى العداد 3 بعد رد أ ثم يتقدم إلى 4.

### 4. مرتفع ومثبت بالتجربة — مخرجات التدريب تفقد العلامة

تحدد [هوية العميل](../../dotnet/src/Pencil2.App/Services/Pilot/PilotAccessAndIdentityAdapters.cs#L102) علامة التدريب. يسقطها [مسار تصدير رموز ولوج التلاميذ](../../dotnet/src/Pencil2.App/Students/Documents/StudentAccessOutput.cs#L232). ولّدت تقريراً فارغاً بمدرسة اصطناعية وعلامة «تدريب» عبر `BuildExport` وفحصت النص ومحتوى XML داخل Word وExcel. ظهر اسم المدرسة في الصيغ الثلاث وغابت العلامة عنها جميعاً. يقتصر الاستنتاج على هذه المخرجات.

أضيفوا العلامة إلى السياق المشترك وافحصوا الملفات الناتجة فعلياً. [اختبار اللقطات](../../dotnet/tests/Pencil2.App.Tests/Common/Documents/TenantDocumentIsolationTests.cs#L83) وحده لا يكشف هذا العيب. راجعوا [T28](../../.scratch/multi-school/spec.md#L268).

### 5. مرتفع — الحد الأدنى للإصدار لا يتبع إعداد المشغّل

تنسخ [التركيبة](../../dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs#L313) الحد المطلوب إلى الإعداد، ثم يضبط [التسجيل](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs#L78) و[الفحص](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs#L279) الحد على `0.3.0`. ويرسل [العميل](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs#L241) الإصدار الاصطناعي عند تفعيل التوجيه رغم أن [إصدار البناء](../../dotnet/Directory.Build.props#L13) هو `0.2.0`. كما يتجاوز [مسار الدعوات](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs#L251) هذا الفحص، بما فيه [حفظ تقدم الإعداد](../../dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressEndpoints.cs#L138).

اعتمدوا مصدراً واحداً للحد الفعلي، واختبروا رفعه إلى إصدار أعلى من الثابت. يجب أن يعيد الدخول والطلبات المدرسية المحمية [426](../../.scratch/multi-school/spec.md#L179) للإصدار القديم أو المفقود قبل فتح قاعدة المدرسة.

### 6. مرتفع — يمكن إكمال تجهيز مؤسسة دون التحقق من النسخ

يستدعي [مسار التفعيل](../../dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs#L140) فحص الدور و[تقرير الجاهزية](../../dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs#L189). تنتهي [قائمة الفحوص](../../dotnet/src/Pencil2.Migrator/Schools/Setup/SchoolReadinessVerifier.cs#L332) بوجود مجلدات المؤسسة. لا يفحص التقرير إدراج المؤسسة في النسخ أو نجاح نسخة تجريبية كما تقتضي [الخطوة 7](../../.scratch/multi-school/spec.md#L317). وتغطية السجل في [سكربت النسخ](../../deploy/postgresql/scripts/backup.sh#L382) تعتمد على تهيئة متغيره.

أضيفوا نتيجة مستقلة للنسخ مرتبطة بمعرف المؤسسة والوجهة. اختبروا أن غيابها يمنع الانتقال إلى الحالة النشطة وأن استئناف التجهيز بعد إصلاحها لا يكرر إنشاء المدير.

### 7. مانع اعتماد — التعافي غير ملزم في سير الدمج، وأدلة التشغيل غير مكتملة

يستبعد [سير العمل](../../.github/workflows/dotnet.yml#L69) بالاسم حالات فشل النسخ والاستعادة الفيزيائية التي تحتاج أدوات مختبر إضافية. تعتمد [بوابة القبول](../../.github/workflows/dotnet.yml#L102) على وظيفتين ولا تطلب تقرير المختبر المطابق للالتزام. تتطلب [المواصفة](../../.scratch/multi-school/spec.md#L283) نجاح سيناريوهات التعافي المتأثرة قبل دمج التغييرات التشغيلية. يكفي هنا تشغيل الحالات المتأثرة أو جعل تقريرها شرطاً، مع إبقاء قياسات الحمل المنفردة في بيئتها.

**تصحيح للمراجعات السابقة** يوجد [تمرين WAL فيزيائي وقياسات](../../.scratch/multi-school/wave-11/final-review-2026-12-14.ar.md#L60) في الأدلة السابقة. وصف جميع تجارب التعافي بأنها محاكاة صفوف يغفل هذا العمل. بقي القبول التشغيلي معطلاً، ولم تُحسم [تقلبات O06 وT02 والقرارات D01–D08](../../.scratch/multi-school/wave-11/final-review-2026-12-14.ar.md#L81). يلزم قبل الفتح إثبات استعادة المدرسة والسجل كل على حدة ضمن أهداف D03، والتحقق من الملفات والجلسات والإنذار O10، وتوثيق تمرين O11 والمراجعة المستقلة وقراري فتح أ وب.

### 8. المرحلة 5 — الدعوة والإعداد الأول جزئيان

[مسار التجهيز الحالي](../../dotnet/src/Pencil2.Migrator/Schools/SchoolOperator.Workflow.cs#L112) ينتهي بتسليم يدوي وتفعيل. هذا يوافق حدود الإصدار الأول. يلزم لمسار [الدعوة](../../.scratch/multi-school/spec.md#L453) إرجاء إنشاء المدير وإبقاء المؤسسة في انتظار التفعيل. يسجل [المعالج](../../dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs#L925) الأعضاء، ولا ينشئ حساباتهم. [زر تسجيل الاستيراد المعتمد](../../dotnet/src/Pencil2.App/Startup/FirstSetupWizardWindow.xaml#L158) معطل. اختبروا الاستئناف من الإعدادات ووجود الحسابات ونتيجة الاستيراد الحقيقية دون تكرار.

### 9. المرحلة 6 — القراءة فقط قد تكتب في التقويم

الملاحظة السابقة صحيحة مع تصحيح مسار التنفيذ. [تسجيل الخدمات](../../dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs#L207) يختار تقويم المؤسسة. تُعامل [سياسة الاشتراك](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs#L309) طلب GET كقراءة، ثم يستدعي [الوسيط](../../dotnet/src/Pencil2.Server/Tenancy/TenantAcademics.cs#L30) [تقويم المؤسسة](../../dotnet/src/Pencil2.Infrastructure/Data/TenantSchoolCalendar.cs#L26) الذي قد [يحفظ إغلاق سنة](../../dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs#L207). افصلوا حساب حالة السنة عن حفظ التسوية. اختبروا انتهاء إعادة فتح سنة في مدرسة للقراءة فقط ثم طلب قائمة تلاميذ والتحقق من ثبات الصفوف وفق [الشرط](../../.scratch/multi-school/spec.md#L515).

## Standards — المعايير والاختبارات المعمارية

1. **فشلان معماريان قابلان للتكرار.** يرصد [اختبار الانتظار](../../dotnet/tests/Pencil2.App.Tests/Architecture/TaskDelayAllowlistTests.cs#L26) سبعة استدعاءات ثابتة في اختبارات O06 وO07 وWAL. استبدلوها بانتظار حالة محددة بمهلة حيثما أمكن. يرصد [اختبار MVVM](../../dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs#L147) سبعة معالجات في [نافذة المعالج](../../dotnet/src/Pencil2.App/Startup/FirstSetupWizardWindow.xaml.cs#L80). انقلوا العمل غير المتزامن إلى دوال قابلة للاختبار وراجعوا استثناءات أحداث WPF المحددة دون تعطيل الفحص.
2. **خصوصية تدقيق الدعم.** يضم [سجل الدعم](../../dotnet/src/Pencil2.Server/Tenancy/Support/DurableSupportAccessAuditSink.cs#L285) وصف المشكلة في عمود السبب، و[تنقيحه](../../dotnet/src/Pencil2.Server/Tenancy/Support/DurableSupportAccessAuditSink.cs#L369) يقتصر على الطول والمحارف. يمكن أن يبقى معرّف شخص أو سر أدخله المستخدم. كما يكتب [هوية الموافق](../../dotnet/src/Pencil2.Server/Tenancy/Support/DurableSupportAccessAuditSink.cs#L347) صراحة. راجعوا [قاعدة الحجب](../audits/pencil2-database-standards.md#L13) وافصلوا مرجع الفاعل المقيّد عن الوصف الحر واستعملوا رمز سبب ومرجع طلب. هذا خطر عند توصيل المسار. [تسجيل الخدمة مشروط](../../dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs#L72) ولم أجد دليلاً على تسريب فعلي.
3. **موثوقية سجل إنهاء الدعم.** يغيّر [مسار الإلغاء](../../dotnet/src/Pencil2.Server/Tenancy/Support/SupportAccessService.cs#L590) الحالة قبل إلحاق حدث انتهاء الصلاحية أو الإلغاء. إذا فشلت كتابة الحدث، تمنع الحالة النهائية إعادة تسجيله من المسار نفسه. أبقوا قطع الوصول فورياً ووفّروا استعادة دائمة للحدث. اختبروا فشل الإلحاق ثم استئنافه مرة واحدة وفق [شرط التدقيق](../../.scratch/multi-school/spec.md#L398).

**ما يحتاج قراراً معمارياً** يخص [ADR-0003](../adr/0003-postgresql-and-central-server.md#L28) طوابع خط الأساس المدرسي. يستخدم [السجل المركزي](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs#L194) طوابع أصلية و[ترحيلاً مستقلاً](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs#L31). وثّقوا حدود هذا الاختيار، وترتيب الترقيات والرجوع، وهوية كاتب السجل ومعاملته. لا تكفي هذه الفروق لإثبات فساد بيانات، ولا يستلزم فصل مشغّل المنصة عن [أدوار المدرسة](../adr/0004-four-school-roles.md#L7) توحيد النموذجين. تكرار فحوص الهوية يستحق مراجعة صيانة مستقلة.

**الخلاصة** تسع ملاحظات على المواصفة، أشدها غياب مسار إنتاجي متكامل. وثلاث ملاحظات على المعايير، أهمها محتوى تدقيق الدعم عند تفعيله. ابدؤوا بإصلاح اختبارات الدمج وإضافة اختبارات الانحدار للرمز الرسمي والرد المتأخر والتصدير، ثم تحققوا من نسخة قابلة للنشر قبل بروفة الانتقال.
