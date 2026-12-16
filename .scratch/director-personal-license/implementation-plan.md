# دليل تنفيذ حساب المدير والترخيص الشخصي في نِبراس

[قرارات المنتج](spec.md) · [عقود التخزين والمصادقة والطلبات](contracts.md) · [التحقق والرجوع](verification.md)

## ابدأ من هنا

اقرأ [تقرير التحقق المحلي](local-review.md) وسجل الإنجاز أسفل الصفحة قبل استئناف التنفيذ. توجد تغييرات برمجية في الوحدات العشرين، وبعض مسارات القبول ما زالت مفتوحة. لا يحتاج الوكيل إلى سجل المحادثة. افتح المستودع من جذره واتبع تعليمات AGENTS.md، ثم [دليل المجال](../../docs/agents/domain.md) و[المصطلحات](../../GLOSSARY.md) و[القرارات المعمارية](../../docs/adr/). راجع [نظام التتبع](../../docs/agents/issue-tracker.md) قبل أي تغيير على المواصفات.

**نص جاهز لإسناد التنفيذ لوكيل**

> اقرأ الملفات الأربعة في `.scratch/director-personal-license/` بدءاً من implementation-plan.md. نفّذ أول مرحلة غير مكتملة استوفت تبعياتها، بدءاً بالمرحلة 01 إن لم يوجد دليل إنجاز. اختبرها وسجّل أدلتها ثم تابع المراحل المتاحة ضمن نطاق التكليف. استخدم PostgreSQL 19 محلياً ببيانات اصطناعية. لا تغيّر إعدادات الإنتاج أو تُفعّل الحذف الحقيقي. لا تُجرِ أي عملية تجارية حقيقية. لا تعتبر اختباراً متخطى نجاحاً. حافظ على تغييرات الآخرين. قدّم أرقام المراحل المنجزة والاختبارات والقرارات المتبقية وخطوة الاستئناف.

## قواعد العمل والتسليم

1. تحقّق من الإصدار عبر `git log -1 --oneline` ومن الملفات المعدلة عبر `git status --short --branch`. خط الأساس وقت الكتابة `551c34ae`. أعد مطابقة المسارات إذا تحرّك الفرع. تغييرات المراقبة الحالية خارج نطاق هذا العمل. لا تستعمل الواجهة التقنية للمراقبة كجلسة مالك.
2. اقرأ القسم المعني من المواصفة وعقد البيانات وحالات V المرتبطة قبل التعديل. ابدأ بحالة اختبار تصف النتيجة المتوقعة. نفّذ تغييرات متوافقة مع النسخة الحالية وأضف اختباراً سلبياً لكل إذن جديد. تُضاف واجهات مطلوبة حين لا توجد، والملفات المرتبطة أدناه مداخل للقراءة ولا يلزم تعديلها كلها.
3. البدء بالتجارب لا يتوقف على قرارات الإطلاق المفتوحة. في الاختبارات فقط افترض مؤسسة واحدة نشطة وجهازين و30 يوماً للتجربة و12 شهراً للاشتراك المدفوع. استخدم تحققاً وتاريخاً ومزوّد دفع اصطناعياً. نفّذ هذه القيم كسياسة قابلة للضبط. لا تفترض مدة نسخ احتياطية معتمدة ولا تفعّل جمع بصمات العتاد.
4. **قرارات ثابتة** المالك نفسه يؤكد قرار الاشتراك بعامل إضافي. لا يحتاج مشغّلاً ثانياً. لا تنتقل البيانات مع المدير. تتوقف حسابات المكاتب عند انتهاء تكليفه. مدة الأرشفة 90 يوماً. لا تتيح التجربة فتح الأرشيف. فصل هوية المؤسسة عن ترخيص الشخص إلزامي.
5. عند تجهيز التطبيق الجديد اقترح مفاتيح مستقلة للحساب الشخصي وصفحة المالك والتنفيذ الفعلي للحذف، تكون مغلقة افتراضياً. لا تستبدل مفاتيح المضيف الحالية. سجّل توافقها مع MultiSchool:Enabled وTenancy:PlatformPanelEnabled وTenancy:SubscriptionEnforcementEnabled ودعوات التفعيل وربط المكاتب. رفض الإعداد المتناقض أفضل من فتح مدرسة افتراضية.
6. بعد كل مرحلة شغّل الفحص المحدد في [دليل التحقق](verification.md). عند تعديل Pencil2.App أو Pencil2.UI أعد بناء المشروع المعتمد. عند تغيير خادم أو مشروع مشترك أبلغ المستخدم بضرورة إعادة بناء ونشر Pencil2.Server على https://nibras.flashhub.net/ قبل سريان التغييرات. لا تنشر ضمن تكليف التخطيط أو التنفيذ المحلي.
7. حدّث سجل الإنجاز في نهاية هذا الملف عند التنفيذ. لا تضع علامة اكتمال لمجرد وجود ملف أو اختبار اسمي. إذا تعذر فحص لازم سجل المانع وتابع العمل المستقل. لا تستورد ملفات المستخدم الشخصية ضمن الاختبارات أو تسجّل مساراتها ومحتوياتها.

## ترتيب المراحل

احتفظنا بمعرّفات المراحل الأصلية لتظل المراجعات قابلة للتتبع. أصبح لدينا 20 وحدة عمل من 18 مرحلة بعد فصل 17A للمحاكاة عن 17B للتحويل، و12A لمساحة التجربة عن 12B لنقل عملها. اتبع ترتيب الجدول من أعلى إلى أسفل، ولا ترتّب المعرّفات عددياً. يمكن بدء 05 بمجرد اكتمال 01. يمكن تنفيذ 12A و14 باستقلال بعد 11. لا يشترط استخدام وكلاء متعددين.

حالات القبول المشتركة تمتد أحياناً على أكثر من مرحلة. اختبر في كل مرحلة الجزء الذي يملكه المكوّن الحالي باستخدام بدائل اختبار للتبعيات اللاحقة، وسجّل ما تبقى باسمه والمرحلة المسؤولة عنه. على سبيل المثال، تختبر 04 إثبات المالك دون احتساب رصيد، وتختبر 09 القيد الفعلي، وتختبر 10 القرار من المتصفح، وتختبر 13 وصول الحالة إلى المدير. لا تعتبر الحالة الشاملة ناجحة قبل التحقق من الرحلة المتكاملة في 18.

### رحلة الاشتراك من تقديم الطلب إلى وصول القرار

1. افتح حساب مدير اصطناعي في التطبيق. من «حسابي ← الاشتراك والترخيص» أرسل طلباً واحداً. احتفظ برقم الطلب وتأكد من عدم تغيير الرصيد.
2. افتح بحساب المالك «إدارة نِبراس ← طلبات الاشتراك» في المتصفح. ابحث برقم الطلب واطلب استكمال معلومة. تحقق من وصول النص المعلن فقط إلى المدير.
3. أعد الإرسال من التطبيق وافتح الإصدار الجديد للطلب عند المالك. راجع التسوية والمدة والتواريخ، واختر «قبول وتفعيل» وأتم التحقق الإضافي بنفسك. لا يظهر وضع «بانتظار موافقة ثانية».
4. حدّث شاشة المدير. قارن تاريخي السريان برصيد السجل ومرجع العملية. إذا لم يُعتمد التكليف بعد، يجب أن يظهر الاشتراك سارياً ويظل فتح المؤسسة ممنوعاً.
5. في طلب مستقل اختر «رفض» واكتب السبب وأتم التحقق. تحقق من ظهور السبب للمدير وعدم تغيير أي رصيد سابق. أعد إرسال القرار نفسه لاختبار منع التكرار.

### رحلة أ من طلب مؤسسة جديدة إلى أول تجربة

أنشئ طلباً بمدير بلا مدرسة. اعتمد التكليف بتحقق المالك، واقطع التجهيز بعد إنشاء القاعدة. استأنف بنفس المرجع واستهلك الدعوة بالحساب المتوقع مرة واحدة. تحقق من بقاء رصيد التجربة غير مستهلك حتى نجاح طلب التهيئة. في 07 اختبر التسليم إلى واجهة فتح بديلة واحتمال فشلها. في 11 و12A استبدل البديل بمضيف الاختبار الفعلي وكرر الفتح المتزامن. لا انتظار لواجهة Windows لإثبات عقد الخادم. تختتم 13 الرحلة من واجهة المدير.

### رحلة ب من مغادرة المدير إلى الاستلام أو الحذف

في 14 يثبت المالك موعد قطع محدداً ويُجرّب انقطاع عامل الجدولة. بعد الموعد لا يعمل حساب السلف أو أي مكتب سابق. في 15 اختبر مسارين ببيانات منفصلة. في الأول يتحقق التكليف والاشتراك قبل المهلة ويستلم الخلف الأرشيف ويعيد اعتماد مكتب واحد. في الثاني لا تتحقق الشروط ويستحق الحذف دون المساس بعمل التجربة. حاكِ غياب العامل وتعطيل الحذف واستعادة نسخة أقدم. أتم نقل عمل التجربة في 12B بعد التحقق من الوجهة.

### جدول التنفيذ

| المرحلة | الناتج | تعتمد على | التحقق |
|---|---|---|---|
| [01](#p01) | تثبيت خط البداية وحماية السلوك الحالي | — | V01 V24 |
| [02](#p02) | تأسيس سجل الهوية والطلبات | 01 | V01 V02 V25 |
| [17A](#p17A) | اكتشاف البيانات السابقة ومحاكاة المطابقة للقراءة فقط | 02 | V02 V21 V24 |
| [03](#p03) | هوية المدير الشخصية والاسترجاع والأجهزة | 17A | V03 V04 V26 |
| [04](#p04) | حساب مالك المنصة والتحقق الإضافي | 17A | V05 V06 V26 V27 |
| [05](#p05) | اقتراح هوية المؤسسة من الملفات | 01 | V07 V08 |
| [06](#p06) | طلب إنشاء المؤسسة أو الالتحاق والتحقق | 03 04 | V08 V09 V26 V27 |
| [07](#p07) | تجهيز المؤسسة ودعوة أول مدير | 06 | V09 V10 V28 |
| [08](#p08) | محرك الترخيص الشخصي والتجربة | 17A 03 | V11 V12 V25 V29 |
| [09](#p09) | خدمة طلبات الاشتراك وقرار المالك | 04 06 08 | V05 V06 V12 V13 V23 V26 V27 |
| [10](#p10) | واجهة مالك المنصة على الويب | 06 09 | V05 V13 V14 V27 |
| [11](#p11) | جلسة المدرسة وإغلاق الدخول القديم | 07 08 | V03 V10 V15 V25 V28 V30 |
| [12A](#p12A) | تخصيص مساحة تجربة معزولة | 08 11 | V04 V11 V16 V28 |
| [14](#p14) | مغادرة المدير وتعليق المكاتب | 11 | V15 V17 V27 V30 |
| [15](#p15) | الأرشفة والاستلام والحذف | 09 12A 14 | V16 V17 V18 V19 V23 V27 V31 |
| [12B](#p12B) | معاينة نقل عمل التجربة وإتمامه | 09 12A 15 | V16 V18 V25 V31 |
| [13](#p13) | رحلة المدير والمكاتب في تطبيق Windows | 05 06 07 09 11 12A 14 15 12B | V04 V07 V13 V14 V15 V16 V17 V26 V28 |
| [16](#p16) | صفحة المؤسسات المستفيدة | 10 12A 15 | V14 V20 |
| [17B](#p17B) | تطبيق المطابقة وتحويل مصدر الرصيد | 17A 08 09 11 15 | V02 V15 V21 V22 V24 V25 |
| [18](#p18) | قبول التجربة المحدودة والرجوع | 13 16 17B | V01–V31 |

<a id="p01"></a>

## 01. تثبيت خط البداية وحماية السلوك الحالي

**التبعيات** — · **حالات القبول** V01 V24

[Program.cs](../../dotnet/src/Pencil2.Server/Program.cs) · [TenantSchoolHost.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantSchoolHost.cs) · [ProductionMultiSchoolComposition.cs](../../dotnet/src/Pencil2.Server/Tenancy/ProductionMultiSchoolComposition.cs) · [ServerPilotOptions.cs](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs) · [RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs) · [TenantHosting.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs)

سجّل الفرع والإصدار والملفات المعدلة دون تغييرها. احصر مساري التشغيل والمخطط المطبق في قاعدة اختبار فارغة ومخطط سابق اصطناعي. ثبّت باختبارات أن تعطيل الميزات يبقي مسارات اليوم كما هي وأن تفعيلها بلا مصادقة مالك أو سجل صالح يفشل بأمان. اكتب قراراً مكملاً لـ ADR 0004 يحصر شغور آخر مدير بإجراء المنصة ويشرح اختلافه عن إدارة المستخدمين، وسجّل فصل قرار المالك عن مسار المشغّلين.

قبل وضع القيود اقرأ النسخ الفعلية للمخططين وحالات الرصيد والعضوية من مخططات المستودع ونماذج اختبار سابقة. أنشئ عينة تغطي كل حالة في ملحق 11. جرّب استعادة نسخة اصطناعية مع التحقق من عدد المدارس والأرصدة والملفات. قارن PostgreSQL 19 والإضافات والترحيلات والترميز وإصدار العميل مع تقرير تشغيل موثّق يورده المسؤول. إذا غاب التقرير سجّل الإنتاج «غير متحقق» دون الاتصال به.

**دليل الإنجاز** مصفوفة إعدادات محلية وتجربة رجوع موثقة. يظل غياب أي إعداد جديد متوافقاً مع السلوك السابق. لا تغيّر appsettings اليومي. يلزم تقرير استعادة ومصفوفة تكافؤ ومخطط اتصال للأدوار في العقود. غياب دليل الإنتاج يمنع التحويل الفعلي فقط.

<a id="p02"></a>

## 02. تأسيس سجل الهوية والطلبات

**التبعيات** 01 · **حالات القبول** V01 V02 V25

[RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs) · [SchoolRegistrySchema.cs](../../dotnet/src/Pencil2.Migrator/Schools/Registry/SchoolRegistrySchema.cs) · [RegistrySubscriptionStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/RegistrySubscriptionStore.cs) · [SubscriptionLedger.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedger.cs) · [Migrations](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations) · [TenantHosting.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs)

قارن المخطط الفعلي بجدول العقود. أضف ترحيلاً توسعياً للسجل يشمل الهوية والطلبات والتكليفات والاستحقاقات وسجل العمليات. ابدأ باختبار قيود التفرد المقترحة والصلاحيات واختبار الترحيل قبل ربط واجهات الكتابة. افصل مخطط المنصة عن ترحيلات قواعد المدارس ودوّن مالك كل جدول. لا تعدّل السجل القديم أو تنقل أرصدة فعلية.

الناتج هنا مخطط مرشح قابل للتعديل. افصل أدوار السجل واتصالاته وفق القسم 2. أضف ترحيل قاعدة المدرسة لإصدار التكليف وتعليق المكتب والجلسات. حدّث قيود الحالات وزيادة access_generation واختبرها. حضّر جداول التحديات والتجهيز ومؤشر التحويل وجدولة الأحداث. لا تثبت قيداً على بيانات قديمة أو تفترض إصدار الترحيل التالي قبل فحص 17A.

**دليل الإنجاز** يمكن تشغيل الترحيل مرتين على سجل فارغ وآخر سابق دون مضاعفة صفوف أو توسيع صلاحيات قارئ التوجيه. اجعل قيد التفرد يحسم محاولتين متزامنتين. أثبت الكتابة الذرية للتدقيق دون توسيع دور التوجيه، وعدم عودة صلاحية جلسة عند إعادة الفتح.

<a id="p17A"></a>

## 17A. اكتشاف البيانات السابقة ومحاكاة المطابقة للقراءة فقط

**التبعيات** 02 · **حالات القبول** V02 V21 V24

[RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs) · [RegistrySubscriptionStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/RegistrySubscriptionStore.cs) · [SubscriptionLedger.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedger.cs) · [SchoolProductionProvisionService.cs](../../dotnet/src/Pencil2.Migrator/Schools/SchoolProductionProvisionService.cs) · [SchoolDirectorProvisioner.cs](../../dotnet/src/Pencil2.Migrator/Schools/Director/SchoolDirectorProvisioner.cs)

ابنِ أمراً مستقلاً يقرأ المخطط السابق بأقل صلاحيات داخل معاملة للقراءة فقط، من دون اشتراط تطبيق ترحيل 02 أو كتابة حالة تتبع. شغّله على عينات 01 مقابل التصميم المرشح. لكل مؤسسة أخرج معرّفاً داخلياً وحالة المطابقة وعدد المديرين ومصدر الرصيد وفترته والتعارض ووجهة المعالجة. اختبر مديراً في مؤسستين ومؤسسة بلا مدير ورصيداً مؤسسياً وتواريخ متضاربة. راجع القيود والحالات في 02 وأعد المحاكاة قبل التثبيت. احفظ الحالات غير المحسومة منفصلة بلا تخمين.

**بوابة يدوية** يشغّل مسؤول مخوّل الأمر على نسخة إنتاج معزولة ومصرح بها، ويختبر الاستعادة ويحتفظ بالمطابقة التفصيلية في البيئة المعتمدة. يسلم ملخصاً منقحاً وتاريخ اللقطة وإصداراتها ونتيجة الحصر. لا يطلب الوكيل بيانات أشخاص. أي اختلاف مؤثر يعيد فتح 02 قبل تثبيت المخطط المستهدف.

**دليل الإنجاز** تطابق عدد الصفوف المصنفة مع كامل العينة بلا تغيير البيانات. يكفي تقرير العينة لاستكمال التطوير المحلي. لا تجميد لمخطط الإنتاج أو قيوده ولا تحويل حقيقي دون البوابة اليدوية.

<a id="p03"></a>

## 03. هوية المدير الشخصية والاسترجاع والأجهزة

**التبعيات** 17A · **حالات القبول** V03 V04 V26

[TenantAuthentication.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs) · [AuthEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs) · [DbOpaqueSessionStore.cs](../../dotnet/src/Pencil2.Server/Persistence/DbOpaqueSessionStore.cs) · [OfficeDeviceBinding.cs](../../dotnet/src/Pencil2.App/Startup/OfficeDeviceBinding.cs)

ضع عقود التسجيل والتحقق والاسترجاع والأجهزة في Contracts. افصل المصادقة الشخصية عن مسارات المدرسة المُلزمة برمز الدخول. لا تزِد استثناءً عاماً من التحقق. أضف جلسة شخصية قابلة للإلغاء ووسيلة استرجاع واختبارات مزوّد اصطناعي. خزّن مفتاح الجهاز محمياً واعرض اسمه للتعرف عليه فقط. امنع الالتباس بين حساب الموظف والحساب الشخصي.

نفّذ حصص التسجيل والرسائل والتحقق والاسترجاع، وطلبات الاسترجاع اليدوي وإغلاق الحساب بانتظار تسوية التكليف. افصل واجهة مزوّد الاتصال عن المحاكي. جهّز موصلاً للمزوّد المعتمد عند اختياره، وتحقق من إخطار القناة السابقة وإلغاء التحديات. لا تحفظ دليل هوية أو استفادة إلى أجل غير محدد.

**دليل الإنجاز** حساب بلا مدرسة يستطيع الدخول والاسترجاع دون لمس قاعدة مدرسية. تتوقف الجلسات القديمة بعد تغيير بيانات الدخول. إلغاء جهاز لا يمحو حساب الشخص أو استحقاقه. لا تحذف سجلاً مدرسياً من طلب إغلاق فردي. بيئة الإنتاج ترفض المحاكي.

<a id="p04"></a>

## 04. حساب مالك المنصة والتحقق الإضافي

**التبعيات** 17A · **حالات القبول** V05 V06 V26 V27

[TenantSchoolHost.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantSchoolHost.cs) · [PlatformOperatorAuthEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorAuthEndpoints.cs) · [PlatformOperatorMfaProvider.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfaProvider.cs) · [PlatformPanelEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelEndpoints.cs) · [PlatformDualControlService.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformDualControlService.cs) · [PlatformOperatorMfa.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfa.cs)

اربط هوية المالك الموثوقة وخدمة العامل الإضافي فعلياً في المضيف المتعدد. اعزل جلسة المنصة عن جلسة المراقبة والمدرسة. أضف إثبات قرار قصير العمر لمرة واحدة وفق العقود. اختبر تبديل إصدار الطلب وتغيير قرار القبول إلى رفض بعد التحقق. طبّق حماية طلبات الويب بحسب نوع الجلسة. لا تسجل بيانات العامل.

وحّد تحديات المؤسسة والاشتراك والنقل والاسترجاع والمنح وتعليق الحذف. اربطها بالإصدار والقرار وخزّن الاستهلاك وإبطال العامل بصورة دائمة. نفذ استرداد المالك بعامل احتياطي، واحمِ جلسة واجهة الويب من الطلبات المزورة. تحقق من أن المضيف يحقن مزوّد التحقق والساعة وخدمة الحالة التشغيلية ولا يستعمل قيمة افتراضية مجهولة.

**دليل الإنجاز** تنجح مصادقة المالك في مضيف اختبار كامل، ويفشل الاعتماد عند غياب المزوّد أو انتهاء التحقق أو محاولة حساب آخر. ما زالت العمليات القديمة تتطلب مشغّلين مختلفين. افشل إعادة استعمال إثبات حتى بعد إعادة التشغيل. لا يتاح استرداد المالك لهوية الدعم.

<a id="p05"></a>

## 05. اقتراح هوية المؤسسة من الملفات

**التبعيات** 01 · **حالات القبول** V07 V08

[PprXmlReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/PprXmlReader.cs) · [PprCycleMap.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprCycleMap.cs) · [MassarTemplateMatcher.cs](../../dotnet/src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs) · [XlsxReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsxReader.cs) · [ImportPreflight.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs) · [SchoolIdentity.cs](../../dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentity.cs)

استخرج قارئ ترويسات خفيفاً قابلاً للاستدعاء من العميل دون فتح قاعدة مدرسية أو إرسال الملف. أعد استعمال التطبيع وخرائط الأسلاك دون إدخال اعتماد عكسي بين المشاريع. أعد قيمة كل حقل ومصدره وحالته وتعارضاته. اقرأ أنشطة XML وترويسات الأوراق فقط بحدود حجم ووقت وإلغاء. وفر الإدخال اليدوي للحقول الناقصة. لا تغيّر قواعد الاستيراد الفعلي.

**دليل الإنجاز** نماذج اصطناعية تغطي سلكين وأوراقاً مدمجة وتعارض رمزين. لا يختار القارئ رمز آخر مؤسسة للموظف، ولا يدّعي أن ملفين يخصان المؤسسة نفسها دون دليل.

<a id="p06"></a>

## 06. طلب إنشاء المؤسسة أو الالتحاق والتحقق

**التبعيات** 03 04 · **حالات القبول** V08 V09 V26 V27

[TenantRegisteredSchoolCodeProvider.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantRegisteredSchoolCodeProvider.cs) · [TenantImportDestinationGuard.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantImportDestinationGuard.cs) · [InvitationEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEndpoints.cs) · [PlatformPanelEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelEndpoints.cs)

أنشئ عقد طلب المؤسسة وخدمة المراجعة ومسارات HTTP فقط. واجهة المراجعة في 10. احفظ حقول الهوية المراجعة دون ملفات، وميّز إنشاء مؤسسة عن الالتحاق بها وانتقال المدير. وفّر استكمالاً ورفضاً مسبباً واعتماداً موثقاً. أعد فحص الرمز المطبّع في الخادم عند القبول ووجّه التطابق إلى طلب استلام، عالج الطلبات المتنافسة من دون كشف هوية السلف.

طبّق تحولات طلب المؤسسة في القسم 7. لا تشترط قارئ ملفات على الخادم لأن نموذج الطلب يقبل الإدخال اليدوي. قيّد عدد الطلبات المفتوحة ومعدّلها.

**دليل الإنجاز** تكرار الرمز لا ينشئ قاعدة ثانية. لا يفتح اعتماد الهوية أي بيانات ولا يخلق رصيداً. يخضع طلب مؤسسة موجودة للتحقق ولو امتلك المدير الدعوة. اختبر تأكيد المالك مع إثبات يخص طلباً أو إصداراً مختلفاً.

<a id="p07"></a>

## 07. تجهيز المؤسسة ودعوة أول مدير

**التبعيات** 06 · **حالات القبول** V09 V10 V28

[SchoolProductionProvisionService.cs](../../dotnet/src/Pencil2.Migrator/Schools/SchoolProductionProvisionService.cs) · [SchoolDatabaseProvisioner.cs](../../dotnet/src/Pencil2.Migrator/Schools/Database/SchoolDatabaseProvisioner.cs) · [EnvironmentTenantCredentialResolver.cs](../../dotnet/src/Pencil2.Server/Tenancy/EnvironmentTenantCredentialResolver.cs) · [ITenantCredentialResolver.cs](../../dotnet/src/Pencil2.Server/Tenancy/Routing/ITenantCredentialResolver.cs) · [FirstDirectorActivationService.cs](../../dotnet/src/Pencil2.Migrator/Schools/Invitations/FirstDirectorActivationService.cs) · [ProductionMultiSchoolComposition.cs](../../dotnet/src/Pencil2.Server/Tenancy/ProductionMultiSchoolComposition.cs) · [RegistryInvitationStore.cs](../../dotnet/src/Pencil2.Migrator/Schools/Invitations/RegistryInvitationStore.cs)

صل الطلب المقبول بعملية تجهيز لها مرجع دائم ونقاط استئناف. لا تمنح خادم الويب صلاحيات إدارة قواعد عامة. في الإصدار الأول اسمح لمشغّل التجهيز بتوفير مرجع الاعتماد خارج الطلب والتحقق من تحميله، أو صِل مزوّداً معتمداً. عند غياب المرجع أبق الطلب بانتظار التجهيز. تحقق من هوية الوجهة قبل إصدار دعوة مرتبطة بالمدير. لا تنفذ تجهيز أول مدير في أرشيف موجود.

اربط الدعوة بهوية المدير المتوقعة وطلبه. لا تنشئ كلمة مرور محلية تسمح له بالدخول خارج التكليف. وفّر مسار الاستهلاك بالجلسة الشخصية وتحقق من تقدّم الإعداد الأول. طبّق رحلة أ أدناه حتى استحقاق أول فتح بعقد اختبار محدود، وأعدها فعلياً في 11 و12A.

**دليل الإنجاز** انقطاع التجهيز بعد إنشاء القاعدة ثم إعادة المحاولة ينتجان مؤسسة واحدة ودعوة قابلة للاستهلاك مرة واحدة. لا تربط قاعدة افتراضية عند غياب الاعتماد. دعوة خاطئة الهوية لا تُستهلك، ولا يبدأ التوقيت عند استهلاك الدعوة.

<a id="p08"></a>

## 08. محرك الترخيص الشخصي والتجربة

**التبعيات** 17A 03 · **حالات القبول** V11 V12 V25 V29

[RegistrySubscriptionStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/RegistrySubscriptionStore.cs) · [SubscriptionEnforcement.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionEnforcement.cs) · [SubscriptionWriteGate.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs) · [SubscriptionWritePolicy.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs) · [SubscriptionLedger.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedger.cs) · [Batch15SubscriptionWriteCoverageTests.cs](../../dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch15SubscriptionWriteCoverageTests.cs)

نفّذ قرار الاستحقاق بساعة قابلة للتحكم. افصل المنحة والتجربة والاشتراك المدفوع. ابدأ حق التجربة مرة واحدة عند أول فتح ناجح، وحدد قرار الكتابة والقراءة عند الانتهاء. وفّر عملية إنشاء أو تجديد داخل معاملة يملكها معالج قرار المالك. اقرأ القرارين القديم والجديد للمقارنة قبل التبديل. غطِّ كل التعديلات الضمنية في القراءة والمهام.

وحّد قرار الرصيد لكل مؤسسة في Legacy وShadow وPersonal وFrozen. أصلح تصنيف إنشاء روابط المكاتب وإلغائها في قائمة مسارات الكتابة وفي السياسة الفعلية. افحص مسارات Tenancy مع Endpoints، وأعد الاختبار كلما أضفت اعتماد مكتب أو دمجاً. طبّق حساب الأشهر في Africa/Casablanca وحدود الفترات في القسم 6. اختبر محرك الترخيص مع تحولات منح التجربة المعلّقة.

**دليل الإنجاز** الطلبات المتزامنة لا تضاعف التجربة أو الرصيد. التجديد المبكر يحفظ الباقي والتأخر لا يهدر يوماً مدفوعاً. لا يزيل التجديد إيقاف المؤسسة ولا يعيد جلسة ملغاة. أثبت النجاح مع اشتراك صالح والمنع في القراءة فقط. اختبر فرق التوقيت ونهاية الشهر.

<a id="p09"></a>

## 09. خدمة طلبات الاشتراك وقرار المالك

**التبعيات** 04 06 08 · **حالات القبول** V05 V06 V12 V13 V23 V26 V27

[PlatformPanelService.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelService.cs) · [PlatformPanelEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelEndpoints.cs) · [PlatformAdminAudit.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformAdminAudit.cs) · [PlatformDualControlService.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformDualControlService.cs) · [RegistrySubscriptionStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/RegistrySubscriptionStore.cs) · [SubscriptionSchedulingExtensions.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionSchedulingExtensions.cs)

طبّق جدول التحولات في العقود مع تخزين دائم. يرسل المدير، ويطلب المالك استكمالاً أو يؤكد قبولاً أو رفضاً. افحص إثبات القرار ثم أعد فحص الملكية والإصدار والرصيد داخل المعاملة. اربط الأثر التجاري والتدقيق والإشعار مرة واحدة. اعزل الرسالة المعلنة عن الملاحظة الخاصة. لا تربط القرار بمخزن الطلبات المؤقت في الذاكرة.

أضف قائمة إرسال دائمة وعاملاً مجدولاً بحجز محدد المدة يلتقط المتأخر دون إعادة أثر مالي. اربط الإشعارات بالتجديد والانتهاء. جهّز واجهة لمواعيد الأرشفة تفعلها 15، وأظهر التاريخ فقط عند وجود أرشيف. أضف عقود قرار المالك للاسترجاع اليدوي ومراجعة التجربة والمنحة.

**دليل الإنجاز** يعمل قبول المالك وحده دون حساب ثانٍ. بعد إعادة تشغيل الخادم تبقى الطلبات وحالاتها. رفض التجديد لا يلغي فترة قائمة. طلبان متضاربان ينتجان قراراً واحداً. لا يسقط القرار عند تعطل المزوّد أو إعادة التشغيل ولا يتكرر إشعار مؤكد.

<a id="p10"></a>

## 10. واجهة مالك المنصة على الويب

**التبعيات** 06 09 · **حالات القبول** V05 V13 V14 V27

[TenantSchoolHost.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantSchoolHost.cs) · [PlatformOperatorAuthEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorAuthEndpoints.cs) · [PlatformPanelEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelEndpoints.cs) · [PlatformPanelService.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelService.cs)

أنشئ واجهة عربية من اليمين إلى اليسار داخل مساحة مستقلة للمنصة، لا داخل واجهة المراقبة. نفّذ قائمتين منفصلتين لطلبات المؤسسات والاشتراكات، والبحث والتصفية والتفاصيل والانتقال بين الطلبين. أظهر أثر القبول المتوقع قبل التأكيد، وسبب الرفض أو النقص. عطّل التكرار أثناء التنفيذ، واعرض الحالة من الخادم بعد انقطاع أو تعارض. عند انتهاء الجلسة أزل التفاصيل.

اجعل إدارة المالك على /platform منفصلة عن صفحات المراقبة. أضف طابوراً للطلبات اليدوية والتنبيهات. اعرض حقول الأرشيف والنقل عند جاهزية 14 و15 فقط. لا تبنِ واجهة ثانية في 06.

**دليل الإنجاز** تحقق من التحميل والفراغ والفشل والرفض والاستكمال والقرار المكرر بلوحة المفاتيح وعلى شاشة صغيرة. لا تسمح الواجهة أو الربط المباشر بقرار من غير المالك. اختبر مسار الويب الجديد من المضيف الفعلي في بيئة اختبار. اختبر الحماية المباشرة للجلسة، وإخفاء صلاحيات القرار من المستخدم المفوّض بالقراءة.

<a id="p11"></a>

## 11. جلسة المدرسة وإغلاق الدخول القديم

**التبعيات** 07 08 · **حالات القبول** V03 V10 V15 V25 V28 V30

[TenantAuthentication.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs) · [AuthEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs) · [OfficeBindingEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/OfficeBindingEndpoints.cs) · [OfficeBindingStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/OfficeBindingStore.cs) · [OfficeBindingSessionPinning.cs](../../dotnet/src/Pencil2.Server/Tenancy/OfficeBindingSessionPinning.cs) · [TenantOfficeWatchGate.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantOfficeWatchGate.cs) · [DocumentTenantGuard.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentTenantGuard.cs) · [ServerContextMiddleware.cs](../../dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs) · [FirstSetupProgressEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressEndpoints.cs) · [TenantBackgroundJobRunner.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantBackgroundJobRunner.cs)

أصدر جلسة مقيدة بمعرف المدرسة والمستخدم وإصدار التكليف من طلب فتح معتمد. افحص صلاحية التكليف والاستحقاق على الخادم للطلبات والبث والمهام. بعد ترحيل المدير امنع استعمال كلمة مروره المحلية في الدخول وربط الجهاز وإعادة التعيين للتحايل على التكليف. لا تمنح مديراً محلياً إضافياً طريقاً لتجاوز الترخيص عبر إنشاء مستخدم أو تغيير دور. حافظ على المكاتب المصرح بها.

نفّذ عزل المؤقتات وتحققاً متصلاً قبل تسليم المستند للعرض أو الطباعة أو التصدير، مع منع الإعادة عند انقطاع السجل. أعد التحقق عند تثبيت الكتابة الخلفية. اشترط ربط جلسة الإعداد الأول وأغلقه عند اكتماله. نفذ منع إنشاء أو ترقية مدير محلي أو إعادة تعيين كلمة مروره للتحايل على الربط في الوضع الشخصي فقط. اختبر رحلة أ على المدرسة الجديدة.

**دليل الإنجاز** اختبار مستخدمين بالاسم نفسه في مؤسستين. يفشل تبديل المدرسة وتعود نتيجة منع عند إلغاء التكليف، ويُغلق البث ويتعذر تسليم مستند قديم. لا تتغير صلاحيات أدوار ADR 0004. يتوقف الإذن عند الموعد نفسه وتغلق الاتصالات القديمة ضمن زمن الاختبار. تظل فحوص المدير الأخير في الإدارة العادية.

<a id="p12A"></a>

## 12A. تخصيص مساحة تجربة معزولة

**التبعيات** 08 11 · **حالات القبول** V04 V11 V16 V28

[TenantRouter.cs](../../dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs) · [TenantImportDestinationGuard.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantImportDestinationGuard.cs) · [TenantRegisteredSchoolCodeProvider.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantRegisteredSchoolCodeProvider.cs) · [DocumentTenantGuard.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentTenantGuard.cs) · [EnvironmentTenantCredentialResolver.cs](../../dotnet/src/Pencil2.Server/Tenancy/EnvironmentTenantCredentialResolver.cs)

احجز من مجموعة قواعد جاهزة مساحة واحدة للمدير بمعرّف واعتماد وجيل مستقل. لا تنسخ الأرشيف ولا تعِد تسجيل المؤسسة. اجعل النفاد قابلاً لإعادة المحاولة دون بدء المدة. نفّذ الطلب التمهيدي وأول فتح وفق القسم 7، ومعالجة الشك في الاستفادة السابقة. لا تعِد استخدام مساحة قبل إثبات تنظيفها وتغيير اعتمادها والتحقق من الهوية. اختتم رحلة أ. لا تنقل عمل التجربة في هذه الخطوة.

**دليل الإنجاز** تجربة على جهاز السلف تعمل للمؤهل دون ظهور صف أو بحث أو تصدير من المدرسة المؤرشفة. إعادة التثبيت لا تمنح تجربة ثانية. انتهاء التجربة لا يمدد مهلة الأرشيف.

<a id="p14"></a>

## 14. مغادرة المدير وتعليق المكاتب

**التبعيات** 11 · **حالات القبول** V15 V17 V27 V30

[EfUserAdminStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfUserAdminStore.cs) · [IsolatedDirectorHandoverAndRecovery.cs](../../dotnet/src/Pencil2.Migrator/Schools/Invitations/IsolatedDirectorHandoverAndRecovery.cs) · [TenantOfficeWatchGate.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantOfficeWatchGate.cs) · [OfficeBindingStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/OfficeBindingStore.cs) · [DbOpaqueSessionStore.cs](../../dotnet/src/Pencil2.Server/Persistence/DbOpaqueSessionStore.cs) · [TenantAuthentication.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantAuthentication.cs) · [TenantBackgroundJobRunner.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantBackgroundJobRunner.cs)

طبّق عملية نقل دائمة بخطوات قابلة للاستئناف وفق العقود. افصل طلب النقل عن قطع الصلاحية في الموعد المؤكد. امنع كل وصول للمصدر وارفع إصدار الوصول قبل السماح بالوجهة. علّق جميع مكاتب التكليف وألغِ جلساتهم والدعوات والربط. نفذ الاستثناء الضيق لحماية آخر مدير في إجراء المنصة فقط. راجع العمليات الجارية قبل تثبيت القطع.

عند القطع ألغِ تسجيلات office_binding.device وenrollment وpin غير المستهلكة والصادرة سابقاً، وأوقف مهام الاستيراد وحجوزاتها. افصل سبب تعليق المكتب عن تعطيله الأصلي. اختبر حاجز الكتابة ومعاينة مفتوحة وبثاً دون أحداث، ومسح المؤقتات عند الإبطال. أكمل خدمة قرار الانتقال وشاشة تأكيد الموعد للمالك، واختبر رحلة ب حتى القطع.

**دليل الإنجاز** مغادرة دون خلف أو مع وجهة فاشلة لا تبقي وصولاً قديماً. انتقالان متزامنان لا يفتحان مدرستين. يبقى تاريخ انتهاء الاشتراك بلا تغيير. لا تعود المكاتب تلقائياً. لا يستطيع جهاز سابق استرداد رمز معلّق بعد الاستلام. لا تُحيِ حساباً معطلاً من قبل.

<a id="p15"></a>

## 15. الأرشفة والاستلام والحذف

**التبعيات** 09 12A 14 · **حالات القبول** V16 V17 V18 V19 V23 V27 V31

[RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs) · [SchoolRegistrySchema.cs](../../dotnet/src/Pencil2.Migrator/Schools/Registry/SchoolRegistrySchema.cs) · [TenantRouter.cs](../../dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs) · [DocumentTenantGuard.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentTenantGuard.cs) · [backup.sh](../../deploy/postgresql/scripts/backup.sh)

اعزل قاعدة البيانات والوثائق والملفات المؤقتة ضمن قائمة محتويات لكل جيل أرشيف. تحقق من سلامة النسخة واستعادتها على بيانات مصطنعة. نفّذ آلة الحالات والحد الزمني في العقود. اسمح بجدولة إشعارات ومراجعة حالات التعليق. نفّذ التخطيط للحذف دون تنفيذه افتراضياً. لا تخلط حذف أرشيف قديم بحذف المؤسسة أو إتلاف استحقاق أو بيانات التجربة. أعد اعتماد كل مكتب على حدة بعد استلام مشروع.

نفذ حالات الأرشفة والمراجعة والمهلة والنسخ في الأقسام 7–9 من العقود. اربط عامل التشغيل بمنفذ خارج HTTP وسجل مستقل للإلغاءات والحذف. عدّل اكتشاف أهداف النسخ. أضف حالات التأخر والمراجعة للمالك، وتنبيهات 30 و7 واليوم الأخير. أتمّ رحلة ب على فرعي الاستلام والحذف في نطاق اختبار معزول. تحقق من عدم المساس ببيانات 12A.

**دليل الإنجاز** إثبات الاستلام عند استيفاء الشرطين قبل الحد ومنع الحذف أثناءه. مهمة متكررة وقديمة لا تزيل عملاً جديداً. يظل التنفيذ الفعلي للحذف معطلاً حتى اعتماد السياسة واختبار الاستعادة. استعادة لقطة قديمة دون أحدث دليل مستقل تمنع فتح النظام. ينجح النسخ الليلي بعد حذف جيل، ويفشل عند فقد هدف حي.

<a id="p12B"></a>

## 12B. معاينة نقل عمل التجربة وإتمامه

**التبعيات** 09 12A 15 · **حالات القبول** V16 V18 V25 V31

[TenantRouter.cs](../../dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs) · [TenantImportDestinationGuard.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantImportDestinationGuard.cs) · [TenantRegisteredSchoolCodeProvider.cs](../../dotnet/src/Pencil2.Server/Tenancy/Resources/TenantRegisteredSchoolCodeProvider.cs) · [DocumentTenantGuard.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentTenantGuard.cs)

افتح معاينة مقيدة بهوية المدير وبنسختي مساحة التجربة والوجهة. تحقق من الاشتراك والتكليف والاستلام أو تجهيز الجيل الجديد. قدم قائمة تعارضات وخيارات مراجعتها قبل اعتماد أي كتابة. أبطل المعاينة عند تغير أي إصدار. ثبّت النقل بمرجع فريد، وتحقق من العدّ والملفات قبل إغلاق مساحة التجربة. لا تستبدل بيانات مستعادة تلقائياً.

**دليل الإنجاز** إعادة التنفيذ لا تضاعف السجلات. يحتفظ الفشل بالعمل الجديد والوجهة السابقة دون كشف متبادل. لا نقل إلى أرشيف مغلق.

<a id="p13"></a>

## 13. رحلة المدير والمكاتب في تطبيق Windows

**التبعيات** 05 06 07 09 11 12A 14 15 12B · **حالات القبول** V04 V07 V13 V14 V15 V16 V17 V26 V28

[LoginWindow.xaml](../../dotnet/src/Pencil2.App/Startup/LoginWindow.xaml) · [LoginViewModel.cs](../../dotnet/src/Pencil2.App/Startup/LoginViewModel.cs) · [FirstSetupWizardViewModel.cs](../../dotnet/src/Pencil2.App/Startup/FirstSetupWizardViewModel.cs) · [OfficeDeviceBinding.cs](../../dotnet/src/Pencil2.App/Startup/OfficeDeviceBinding.cs) · [OfficeDeviceBindingClient.cs](../../dotnet/src/Pencil2.App/Services/Pilot/OfficeDeviceBindingClient.cs) · [ServerPilotOptions.cs](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs) · [DocumentTenantGuard.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentTenantGuard.cs)

افصل في البداية حساب المدير، ربط مكتب، دخول موظف، ودعوة. أعِد استخدام معالج الإعداد عند انطباقه. أضف مراجعة هوية المؤسسة واستكمال الطلب، وصفحة حسابي للاشتراك والأجهزة والانتقال ومتابعة الحالات. أضف رسائل عربية وفرنسية وفق موارد المشروع. استهلك حواجز الطباعة والمؤقتات المنفذة في 11 و14. اربط استرداد المدير وإغلاق حسابه وتقديم اعتراض، وإعادة اعتماد مكتب، ومعاينة نقل التجربة، واكتشاف قدرات الخادم. لا تعرض زر ميزة لا يدعمها الخادم.

**دليل الإنجاز** اختبر حاسوباً جديداً ومربوطاً وسابق الربط. يستطيع المدير متابعة طلبه حتى لو كان الاشتراك منتهياً. لا تظهر هوية المدرسة القديمة عند تبديل الحساب. أعد بناء مشروع App في المسار المعتاد.

<a id="p16"></a>

## 16. صفحة المؤسسات المستفيدة

**التبعيات** 10 12A 15 · **حالات القبول** V14 V20

[TenantSchoolHost.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantSchoolHost.cs) · [PlatformPanelEndpoints.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformPanelEndpoints.cs) · [RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs)

ابنِ استعلامات قراءة من سجل المنصة وواجهة مستقلة تحت لوحة المالك. استخدم المرشحات نفسها للعدادات والتوزيع والجدول بترتيب وترقيم مستقرين. أظهر اسم المؤسسة والرمز والأسلاك والحالة التجارية والأرشفة في حقول مستقلة. اربط الطلبات بالبطاقة دون كشف المحتوى المدرسي. أضف حالات الفراغ والخطأ ونقص المعلومات. لا تعرض للمفوّض بالقراءة إلا المجاميع. اعرض للمالك وحده بيانات الطلبات الفردية والإنذارات ومدة التأخير.

**دليل الإنجاز** تطابق اختبارات العد في دليل التحقق، ولا تُفتح قاعدة مدرسة لتوليد الإحصائيات. تبقى بطاقة المؤسسة المختصرة بعد حذف الأرشيف.

<a id="p17B"></a>

## 17B. تطبيق المطابقة وتحويل مصدر الرصيد

**التبعيات** 17A 08 09 11 15 · **حالات القبول** V02 V15 V21 V22 V24 V25

[RegistrySchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry/RegistrySchema.cs) · [RegistrySubscriptionStore.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/RegistrySubscriptionStore.cs) · [SubscriptionLedger.cs](../../dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedger.cs) · [SchoolProductionProvisionService.cs](../../dotnet/src/Pencil2.Migrator/Schools/SchoolProductionProvisionService.cs) · [SchoolDirectorProvisioner.cs](../../dotnet/src/Pencil2.Migrator/Schools/Director/SchoolDirectorProvisioner.cs)

استهلك تقرير 17A المرتبط ببصمة اللقطة ونسخة المخطط. ارفض التقرير القديم. نفّذ تحويلاً تدريجياً لكل مؤسسة عبر Legacy ثم Shadow ثم Personal وفق العقود. أبق الحالات الملتبسة خارج التحويل. احفظ المدة والتعطيل والتسويات وإثبات الملكية. أغلق الكتابة القديمة من الخدمة وقاعدة البيانات في المعاملة نفسها. اختبر على بيانات اصطناعية فقط. يشترط لأي تطبيق مستقبلي على بيانات حقيقية تفويض مستقل ونتيجة البوابة اليدوية في 17A.

**دليل الإنجاز** لا تضاعف التشغيلات الأرصدة ولا تغير التواريخ أو تنشط حساباً موقوفاً. كل حالة مبهمة لها سبب ومآل. نفّذ V22 لمؤسسة محوّلة وأخرى لم تتحول، وتحقق من أن تجميد الأولى لا يوقف الثانية ولا يعيد جلسة قديمة. أعِد اختبار الرجوع المتكامل في 18. لا يُحوّل الإنتاج تلقائياً.

<a id="p18"></a>

## 18. قبول التجربة المحدودة والرجوع

**التبعيات** 13 16 17B · **حالات القبول** V01–V31

[ProductionMultiSchoolComposition.cs](../../dotnet/src/Pencil2.Server/Tenancy/ProductionMultiSchoolComposition.cs) · [TenantSchoolHost.cs](../../dotnet/src/Pencil2.Server/Tenancy/TenantSchoolHost.cs) · [ServerPilotOptions.cs](../../dotnet/src/Pencil2.App/Services/ServerPilotOptions.cs)

نفّذ مصفوفة التحقق كاملة على مضيف متعدد فعلي ببيانات اصطناعية. جرّب واجهة المالك وعميلَي Windows ومكتبين وعميل إصدار قديم. اختبر فقد الاتصال والسجل والتخزين والعامل الإضافي، واستعادة نسخة أقدم مع سجل القطع الأحدث. أعد تقرير جاهزية يحدد التغييرات المتوافقة وخطة نشر الخادم والعميل والرجوع ومنع إعادة فتح الأرشيف. اختبر بوابة مزوّد التحقق المعتمد في بيئة المزوّد التجريبية، وسجّل أي تبعية غائبة كمانع إطلاق. أعد الرحلات الثلاث بمكوّنات متكاملة وراجع تكافؤ إصدار الإنتاج من التقرير الموثق.

**دليل الإنجاز** لا اختبارات مطلوبة متخطاة أو فروق أرصدة غير مفسرة أو وصول قديم. تقرير التجربة منفصل عن قرار النشر. يبقى التسويق والأداء الفعلي خارج هذه الخطة.

## سجل الإنجاز والاستئناف

عند إنهاء مرحلة أو اكتشاف مانع أضف صفاً بتاريخ التنفيذ. ضع مرجعاً إلى الاختبارات والمخرجات غير الحساسة. مرجع التغيير يكون بصمة الالتزام إن وُجدت أو أسماء الملفات إن لم تُحفظ التغييرات في التزام. لا تغيّر الحالة الابتدائية دون نتيجة يمكن مراجعتها.

| التاريخ | المرحلة | ما نُفّذ ومرجع التغيير | نتائج التحقق والاختبارات المتخطاة | الخطوة التالية أو المانع |
|---|---|---|---|---|
| 2026-12-15 | تخطيط | توثيق السلوك والعقود والتبعيات | لم تبدأ اختبارات التنفيذ | 01 |
| 2026-12-15 | 01، 02 | ADR 0005 وDirectorLicenseRegistrySchema وDirectorFeatureGrantMatrix وترحيل المدرسة 0011 | اختبارات خط البداية والترقية، إعادة تطبيق المخطط والصلاحيات لأربعة أدوار | فحص تكافؤ الإنتاج واستعادة معزولة |
| 2026-12-15 | 17A، 17B | Discovery وCutover في Migrator | محاكاة وتصنيف وتجميد وحفظ الرصيد ومنع تكرار التحويل على PostgreSQL | لا تحويل حقيقي. يلزم إثبات المالك وربط الحساب المحلي لكل مؤسسة |
| 2026-12-15 | 03، 04 | Identity وOwnerAuth وDelivery | تحقق وتجديد العامل وإبطال الجلسات واسترداد وقيود المحاولات ببيانات اصطناعية | استكمال معالجة الاسترجاع اليدوي والإغلاق وتجربة المزوّد |
| 2026-12-15 | 05، 06، 07 | SchoolIdentityFileInspector وSchoolRequests وProvisioning وDirectorFirstActivation | قراءة RH وListEleve، تنافس الطلبات، تكليف التحاق دون فتح، استئناف الدعوة والتفعيل الأول | تجهيز الوجهات واعتماداتها خارج الويب، استكمال تسليم المؤسسة القائمة |
| 2026-12-15 | 08، 09، 10 | Entitlements وSubscriptionRequests وNotifications وWeb | اختبارات التقويم والرصيد وتفرّد القرار واختبارات Node للوحة المالك | اختبار واجهة حية مع المزوّد والتنبيهات |
| 2026-12-15 | 11، 12A، 13 | SchoolSessions وDirectorTrialSessions وLoginWindow وDirectorLicenseDocumentGate | مضيف متكامل وقاعدتان وجلسة تجربة منفصلة وفحص القطع، اختبارات Windows | تجربة عميلين وبث وطابعة في بيئة تشغيل معزولة |
| 2026-12-15 | 14، 15 | Transfers وLifecycleWorker وArchives وRecovery وbackup.sh | توقيت القطع وتعليق المكاتب، حالات الحجز والمحاكاة والتحقق من الدليل | استكمال الختم المادي والدليل المستقل والتسليم الآمن وإعادة اعتماد مكتب. الحذف الحقيقي معطّل |
| 2026-12-15 | 12B، 16 | TrialMerge وBeneficiaries | معاينة ونقل سجلات اصطناعية معتمدة مرة واحدة، إحصاء المؤسسات من السجل | ربط جداول العمل الفعلية ومراجعة التعارضات بالواجهة |
| 2026-12-15 | 18 | HostTests.DirectorLicensing.cs وTest-DirectorLicensing.ps1 | [النتائج حسب المجموعة](local-results.json) و[حدود الاختبارات](local-review.md) | مرحلة القبول الشامل مفتوحة، لا نشر |
| 2026-12-15 | 03، 09، 10، 12B، 13، 18 | [نقل جداول المدرسة واعتماد المالك ومعاينة المدير واستئناف النقل والبريد](flow-review.md) | [371 اختباراً محدداً](flow-results.json) بلا فشل أو تخطٍّ، تشمل القطع والبث الحي واستعادة نسخة أقدم | التحقق من مزوّد خارجي وعميلين فعليين وربط إجراء الاستعادة بالتشغيل، لا نشر |

لا يدخل في نطاق هذه المراحل التسويق أو الربط ببوابة دفع أو النشر المباشر أو ترحيل بيانات حقيقية أو حذفها. تُعالج تلك الأعمال بتكليف مستقل.
