# مراجعة معمّقة — الدفعة ٠: «السنة الدراسية هي المحور»

**التاريخ:** 2026-11-07
**النطاق:** `dotnet/Pencil2.sln` — Domain / Infrastructure / Application / App / UI
**الموضوع:** data modeling + single source of truth لسنة الدراسية، و idempotency الاستيراد
**المنهجية:** 3 وكلاء مراجعة متوازيون (نمذجة البيانات / مسارات الاستيراد / انتشار السنة والدوران السنوي)، قراءة فقط، بدون build. عيّنة من ادعاءات P1 تم التحقق منها يدويًا (`EfStudentRepository.cs:245-294`, `AcademicWriteGuard.cs:495-519`, `SchoolYearStateEvaluator.cs:72-79`).
**المفردات:** حسب `GLOSSARY.md` — سنة الجلسة (Session school year)، السنة الدراسية الحالية (Current school year، محسوبة من التاريخ 1 غشت–31 يوليوز)، سنة البيانات (Data school year)، سنة الوثيقة (Document school year).

---

## الحكم العام

**مقدمة الدفعة ٠ منجَزة فعليًا بنسبة ~85%، لكن بثلاث فجوات بنيوية تمنع إعلانها مكتملة.**

الأطروحة "كل كيان يحمل SchoolYearId" صحيحة *وجوديًا* لكنها خاطئة *نوعيًا*: لا يوجد `SchoolYearId` في الكود إطلاقًا — المحور قائم على عمود نصي `school_year` على 31 كيانًا (منذ migration 0001)، مع دالة واحدة لحساب السنة من التاريخ (`SchoolYearCalendar.FromDate`)، وجدول سجل حياة `school_years`. ما ينقص:

1. **الهوية غير مربوطة**: العمود النصي حر؛ لا يوجد FK يربطه بجدول `school_years` (تأجيل مقصود لم يُراجع بعد بناء الجدول في 0013).
2. **هوية الأستاذ تشقّ المحور**: Teacher مُقسّم سنة-بسنة بلا FK مركّب — تعيين أو نقطة لسنة 2026/2027 يمكن أن تشير لصف أستاذ من 2025/2026 دون أن ينتبه أي قيد.
3. **الخطر الكلاسيكي الذي تصفه الأطروحة موجود فعلًا** — لكن في ثلاث نسخ مخزّنة مهملة (settings + هوية المؤسسة + workspace الجدول)، لا في الاستيراد أو التقارير.

---

## ١. قياس النجاح: استيراد نفس ملف مسار مرتين

**الجواب المباشر: لا يُنتج تلميذين. النتيجة (b) — تحديث في المكان.** لكن هذا صحيح اليوم بفضل التنفيذ، وليس مثبتًا باختبار. التفصيل:

| الطبقة | الآلية | الدليل |
|---|---|---|
| الكاتب | قاموس مسبق التحميل بالمفتاح `(code, school_year)`: موجود؟ تحديث. غير موجود؟ إضافة | `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:256-294` |
| قاعدة البيانات | فهرس فريد جزئي `(code, school_year) WHERE deleted_at IS NULL` — حتى لو سبق القاموس، الفاشل يتراجع كاملًا | `dotnet/src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs:37` |
| المعاملة | سياق واحد + معاملة SQLite واحدة لكل commit؛ اختبارات إنهاء عملية حقيقية تثبت صفر صفوف جزئية | `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs:40-57`; `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchCrashTests.cs:43-67` |
| ADR | ADR-0002 صرّح صراحة أن تكرار الهاش ليس دليل عدم الحاجة للتغيير — الحماية من نموذج الكتابة (upsert)، وليس من دفتر المحاولات | `docs/adr/0002-import-attempt-lifecycle-and-raw-row-provenance.md:20` |

**لكن ثلاث ملاحظات على المقياس نفسه:**

- **[P1] مقياس النجاح غير مختبر.** لا يوجد أي test يعيد استيراد نفس ملف مسار عبر preview → commit → preview → commit على قاعدة حقيقية ويؤكد صفًا واحدًا لكل كود. أقرب تغطية: إعادة تشغيل مستورد Electron القديم (`ElectronImportEndToEndTests.cs:154`، assert عدد=3)، وإعادة استخدام نفس *token* (`ImportStageTokenTests.cs:172` — مستوى محاولة، لا مستوى ملف). أي refactor مستقبلي لـ `UpsertBulkAsync` قد يعيد التكرار بصمت.
- **[P2] الإشارة للمستخدم مضللة إيجابًا:** الاستيراد الثاني يحسب التحديثات `applied++` ويرجع `FullySaved` بـ "N rows saved" — المستخدم يرى نفس الرسالة مرتين بلا إشارة no-op. النقاط قد نمذجت هذا (`IsNoOp`، `GradesCommitter.cs:138-151`)؛ الطلبة لم يفعلوا.
- **نفس الملف في سنة جلسة مختلفة** → صفوف تسجيل جديدة لكل سنة (correct per نموذج الدفعة ٠: الشخص = الكود عبر السنوات، التسجيل لكل سنة). الحارسان يمنعان الخطأ العرضي: preflight يرفض عدم تطابق سنة الملف (`ImportPreflight.cs:81-86`) و write guard يرفض السنوات المغلقة/غير الحالية (`ImportPipeline.cs:386-395`).

بقية أنواع الاستيراد — كلها تحمل السنة في مفتاحها ولا تكرر من إعادة الملف:

| النوع | المفتاح | إعادة نفس الملف |
|---|---|---|
| النقاط | `(year, student_code, subject_code, assessment, semester)` | لا تكتب شيئًا — تنتهي `NoOp` (مختبَر: `ImportPipelineBatchIntegrationTests.cs:772`) |
| الغياب الشهري | `(student_code, month, school_year, absence_type)` | تحديث في المكان |
| PPR الأساتذة | `(ppr, school_year)` | تحديث/تخطي بالتساوي مع snapshot |
| جدول FET | مستند JSON واحد لكل `(school_year, cycle_code)` | يرفض ثم يستبدل بعد تأكيد (`FetTimetableCommitterTests.cs:301` مختبَر) |

---

## ٢. جرد الكيانات — من يحمل السنة؟

**31 كيانًا محفوظًا يحمل `school_year`؛ كيانان يحملان اثنتين** (سنة الوثيقة + سنة البيانات في `calculation_issuances` — أفضل تطبيق للمفردات في الكود، `CalculationIssuanceRecord.cs:24-25`). الاستثناءات صحيحة أو شفافة:

- بلا سنة لكن مقيّدة ضمنيًا: صفوف القواعد `CoefficientRule`/`ExamCountRule`/`SubjectWeightRule` عبر `RuleSetId`، `grade_import_changes` عبر الدفعة.
- بلا سنة عمدًا (مرجعية): `Cycle`, `EducationLevel`, `SubjectAlias`, `SectionAlias`, حسابات المستخدمين، audit log.
- **ملاحظة توثيقية:** `SchoolEvent` يحمل السنة لكنه غير محفوظ إطلاقًا (لا DbSet) — كود ميت.

**فجوات إلزامية السنة (nullable داخل مفاتيح فريدة — [P2]):** `students`, `absences`, `correspondence`, `student_files`, `student_movements` أعمدتها قابلة لـ NULL وشاركة في فهارس فريدة. في SQLite الـ NULLs تُعدّ مميزة — صف بلا سنة يهرب من التأطير بالسنة كليًا ويكسر وعد `(code, school_year)` في `Student.cs:66-69`. الجداول الأحدث (0014+) صحيحة بـ `IsRequired()`؛ القديمة لا.

**الفهارس الفريدة المُؤطرة بالسنة — شبه مكتملة (إنجاز حقيقي):** التسجيل `(code, school_year)`، النقاط بمفتاحين، الغياب الشهري واليومي `(student_code, date, year)`، حالة الحصة، التعويض، التعيين والانتماء، الأستاذ `(ppr, year)`، القسم، قواعد المرحلة، ملفات الطلبة، العطل. الفجوة الوحيدة المادية: `staff_attendance` بلا مفتاح فريد إطلاقًا (فحص تكرار على مستوى التطبيق فقط)، وتفرّد **slot** الحصة داخل JSON الجدول وليس في DB (مستند واحد لكل سنة+cycle).

---

## ٣. تدقيق مصدر الحقيقة الوحيد

### ما هووحيد فعلًا ✅

- **حساب السنة من التاريخ موجود مرة واحدة**: `dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs:101-105` (`month >= 8 ? year : year - 1`). كل ~25 موقعًا "للسنة الحالية" يفوّض إليه — **صفر إعادة تنفيذ للرياضيات، صفر literals للسنة في كود الإنتاج** (حرف واحد `"2025/2026"` في `Pencil2.UI/Gallery/GalleryWindow.xaml:455` خارج المسار النشط).
- **سنة الجلسة مخزّنة مرة واحدة**: `AppSession._activeSchoolYear` (`dotnet/src/Pencil2.App/Services/Session.cs:43`) — DI singleton، ~49 موقع استهلاك كلها عبر الواجهتين (`SessionContracts.cs:25-31` و `StaffPorts.cs:223` مع adapter)، صفر مستهلك يحسب سنة بنفسه. غير مخزّنة في الإعدادات — تُشتق من التاريخ عند كل login (`Session.cs:100-104`).
- **سنة الوثيقة منضبطة في كل مسارات الطباعة**: نمط `_loadedSchoolYear ?? SchoolYear` في كل قوائم الطباعة، سنة الـ DTO تسافر مع بياناته في التقرير اليومي، سنة workspace في مخرجات الجدول، وأنبوب issuance يجمد ويعيد التحقق من السنوات الثلاث (`StudentProfilePrintCoordinator.cs:22-40,245-267`). **لا مسار طباعة يختم "سنة اليوم" مستقلًا عن بياناته.**

### ما هو منقوصًا ❌ — النسخ المخزّنة للسنة (فشل الدفعة ٠ الكلاسيكي، بحجم صغير)

1. **`settings["currentSchoolYear"]`** — `SettingsMinStores.cs:81-89`: API كتابة (`SetSchoolYearAsync`) **بلا قارئ إنتاجي واحد**. نسخة ميتة يمكن أن تتناقض مع الواقع بصمت؛ المفردات تمنع صراحة "saved default year".
2. **`school_identity["school_year"]`** — `SchoolIdentity.cs:19,33` موصوفة بـ"مصدر الحقيقة لترويسة التقارير" لكن Reports لا تقرأها (تختم بسنة الجلسة، `ReportsViewModel.cs:43,96`)؛ تُعرض ولا تُحفظ (`SchoolIdentityViewModel.cs:179-185`).
3. **`TimetableWorkspaceSession.CurrentSchoolYear`** — نسخة in-memory لكنها متس reconciled عند الاستعمال (`TimetableWorkspaceSession.cs:76-85`) — الأقل خطرًا.

### آليات سنة ميتة (ثلاث + واحدة)

- `SchoolYearStateEvaluator.ResolveDefaultYear` (D-SA1: قاعدة رول أوغست لسنة preparing) — موثقة ومختبرة و**بلا مستدعٍ إنتاجي**؛ login يستعمل الدالة الخام (`Session.cs:100`). التوثيق نفسه يعترف: "Session initialization uses the date-derived current school year independently" (`ISchoolYearCalendarSnapshot.cs:8`).
- `App/Dashboard/SchoolYearService.cs:1-64` — آلية سنة مخزّنة كاملة، غير مسجلة في DI، غير مستهلكة.
- `currentSchoolYear` settings API (فوق).
- حقن `ISchoolYearProvider` غير مستعمل في `SchoolIdentityViewModel.cs:21,35`.

**الحكم: MIXED.** المصدر الرياضي وحيد ومتصل به كل شيء؛ لكن *قيمة* السنة الحالية يُعاد حسابها في كل موقع لحظة الاستعمال (workflow عابر لـ 31 يوليوز→1 غشت قد يمزج سنتين داخل خطواته نفسها)، وأربع آليات سنة نائمة هي انفجارات مؤجلة إن سلكها أحد.

---

## ٤. المخالفات المرتّبة

### P1 — بنيوية

**P1-1 · هوية الأستاذ مُقسّمة سنة-بسنة وكل FK نحوها أعمى للسنة.**
`Teacher.cs:12` + UNIQUE `(ppr, school_year)` (`TeacherEntityConfiguration.cs:55-57`): نفس الإنسان = صف جديد بمعرّف جديد كل سنة. التعيين/الانتماء/الأسماء البديلة FK على `teacher_id` وحده (`LookupChildEntityConfigurations.cs:211-214,267-270,287-290`)، و`GradeRecord.TeacherId` مجرد index (`GradeTeacherIdentityConfiguration.cs:23`). تعيين 2026/2027 قد يشير لصف أستاذ 2025/2026 بلا أي قيد ينتبه. **هذا الموضع الوحيد الذي تنكسر فيه الأطروحة بنيويًا.** الاتجاه: جدول person بلا سنة + affiliation مؤطرة بالسنة (الجدول موجود ومفاتيحه صحيحة)، أو FK مركّب `(teacher_id, school_year)`.

**P1-2 · جدول `school_years` جزيرة؛ هوية السنة نص حر.**
لا جدول يُشير إلى `school_years` (`Pencil2DbContextModelSnapshot.cs:326-393`). التأجيل كان مقصودًا ومعلّلًا — لكن تعليله ("the school_years master stays unbuilt", `LookupChildEntityConfigurations.cs:12-14`) **قديم**: الجدول بُني في 0013 ولم يُراجع القرار. سنة بخطأ إملائي صالح التنسيق تهبط كبيانات يتيمة لا تحكمها آلة الحالة (يخففها فحص التنسيق والإغلاق عند الكتابة `ClosedYearBackstop.cs:281-320`، ويحيد عنه مستورد ADO المباشر `:44-45`). FK الوحيد الشامل للسنة في القاعدة كلها: `fet_section_mappings → sections (section_code, cycle_code, school_year)` — الدليل أن النمط ممكن.

**P1-3 · كتابة التواريخ العادية بلا فحص انتماء تاريخ→سنة (خطر عتبة 1 غشت).**
الغياب التصحيحي يفحص `FromDate(date) != year → رفض` (`AbsenceCorrection.cs:97` — النمط الصحيح). أما الكتابات العادية فتختم بسنة الجلسة بلا فحص: حضور الأطر `StaffAttendanceService.cs:79-158`، بذر التعويض `CompensationService.cs:132-145`، الغياب اليومي `AbsenceService.cs:262-293` (يفحص المستقبل/العطلة/الأحد فقط)، والغياب الشهري يفحص تنسيق الشهر لا تطابقه مع السنة. **بأول غشت مع جلسة على السنة الجديدة، سجل مؤرَّخ 28 يوليوز يهبط في bucket السنة الجديدة** — و `(student_code, absence_date, school_year)` فريد، فيمكن أن يحمل نفس اليوم الصحيح صفين في سنتين. خطأ إسناد لا خطأ مزج استعلام (القوائم تُصفّى بمساواة السنة) — لكنه عكس قاعدة سنة البيانات في المفردات حرفيًا.

**P1-4 · تناقض Preparing: المجال يسمح والحارس يرفض.**
`SchoolYearStateEvaluator.cs:72-76`: "Writes to Preparing, Active, and Reopened years are allowed". الواجهة تدعو لذلك: القائمة تعرض السنة القادمة (`Session.cs:217`) ومركز الاستيراد يبدّل الوجهة إليها. لكن الحارسان يرفضان أي سنة ≠ المشتقة من التاريخ، حتى المستقبلية (`AcademicWriteGuard.cs:505-515` "لا يسمح بتعديل سنة غير السنة الدراسية الحالية"، `ClosedYearBackstop.cs:294-313`). في يوليوز، استيراد لائحة 2026/2027 يفشل عند الحفظ. إما السماح للـ Preparing في الحارسين أو إيقاف عرض الوجهة المستقبلية قبل 1 غشت — الطبقتان اليوم تتتناقضان، والتوثيق يكذب.

**P1-5 · مقياس النجاح بلا اختبار** (مفصّل في §1): لا replay-idempotency test لمسار طلبة مسار.

### P2 — مخاطر صامتة

- **P2-1 · الجلستون العالقون بعد 1 غشت:** لا شيء يكتشف "سنة الجلسة ≠ السنة المشتقة" وينبّه؛ كل حفظ سيفشل `NON_CURRENT_SCHOOL_YEAR` حتى يبدّل المستخدم يدويًا (`ShellViewModel.cs` بلا فحص كهذا).
- **P2-2 · النسخ المخزّنة الثلاث + آليات السنة الميتة الأربع** (§3): احذفها أو وصّلها قبل أن يوصّلها خطأً أحد.
- **P2-3 · `STALE_FILE` وصوله مستحيل:** الفحص يتطلب `LastImportUtc` لكن الإنتاج لا يملؤه أبدًا (`ImportPreflight.cs:604-621`, `ImportCenterViewModel.cs:793-798`) — حماية معلنة غير موجودة.
- **P2-4 · nullable school_year داخل مفاتيح فريدة** (§2): خمس جداول قديمة.
- **P2-5 · لا runbook دوران:** 1 غشت يبدأ بقواعد مرحلة مُزوَّدة فقط؛ الأقسام/الأساتذة/الجداول/الأسماء البديلة تُعاد جلبها يدويًا. مقبول كنموذج بيانات، لكن القرار (ترقية vs استيراد فقط) غير مقرَّر ولا معلَن في الواجهة.
- **P2-6 · التعويض:** `CompensatedDate` بلا حاملة سنة؛ `SetDoneAsync` يختم "اليوم" بلا فحص تاريخ↔سنة (`CompensationService.cs:168-173`)، واستعلامات التعويض المنجز تربط تاريخ التنفيذ بنافذة 60 يومًا من *السنة القديمة* (`EfCompensationRepository.cs:151-160`) — تعويض أغسطس لسنة معاد فتحها يُعرض تحت صفحات السنة القديمة.

### P3 — ديون

- سباق upsert خاسر يظهر كـ `DbUpdateException` خام بلا كود ودّي (النقاط حلّت المثيل بـ retry على انتهاك الفهرس، `EfGradeStore.cs:685-722` — انسخوا النمط).
- مفتاح الغياب الشهري بلا `cycle_code` في الفهرس (العزل في الكود فقط، `EfAbsenceRepository.cs:503-517`).
- هوية PPR بلا مفتاح ثانٍ (PPR مُعاد إصداره = أستاذان لنفس الإنسان) — حد نمذجة معروف من المصدر، لكن موثَّق فقط.
- ~20 موقع ختم سنة في view models (`AbsencesViewModel.cs:99`, `StaffAttendanceViewModel.cs:753`, ...) — محمية بالحارسين، لكن الدفعة ٠ تريد سياق كتابة واحد صريح.
- `ClosedYearBackstopTests.cs:17` يثبّت `ActiveYear = "2026/2027"` مع ساعة النظام الحقيقية (بلا حقن clock) — سينكسر بعد دورّتين.
- تسمية لوحة القيادة "المسجلون في الموسم الحالي" عن بيانات سنة الجلسة (`DashboardViewModel.cs:44`) — تأهّلها.

---

## ٥. ما هو منجز صحيحًا (يُنسب للدفعة ٠)

1. دالة رياضيات واحدة، صفر literals في الإنتاج، صفر إعادة تنفيذ.
2. مفاتيح فريدة مؤطرة بالسنة على كل مفتاح طبيعي تقريبًا — بما فيها مفتاحا النقاط (مصلّحا في 0017).
3. **دفاع عميق عند الكتابة**: write guard + SaveChanges backstop يفشلان مغلوقَين، مع allowlist موثق واختبار اكتمال (`ClosedYearBackstopTests.cs:252` `EveryYearScopedEntityIsCoveredOrAllowlisted`).
4. سنة الوثيقة منضبطة في كل مسارات الطباعة/التصدير — vocabulary المفردات منفذة كأنواع (`DocumentSchoolYear`/`DataSchoolYear`) لا كتعليقات.
5. ترتيب تبديل السنة صحيح: dirty guard → تفعيل hooks (تزويد القواعد) بانتظار → إذن حدث التبديل (`Session.cs:163-201`).
6. تاريخ البيانات القديمة يبقى بسنته — لا ترقية هدّامة؛ `DeleteBehavior.Restrict` عام جاهز لأي FK مستقبلي.
7. معاملة واحدة لكل commit مع اختبارات إنهاء عملية حقيقية — لا صفوف جزئية تحت أي انهيار.

---

## ٦. خطة الدفعة ٠ المقترحة (مرتّبة)

1. **اختبار replay-idempotency** لمسار طلبة مسار (مقياس النجاح): قاعدة حقيقية، preview→commit ×2 لنفس الملف، assert: عدد الطلبة ثابت، صف واحد حي لكل كود، دفعة ثالثة `Succeeded`. + mutant test: لو تحوّل الكاتب إلى INSERT دائم، الفهرس الفريد يجب أن يفشل الـ commit الثاني (يثبت أن الحاجز في schema المنزَّل فعلاً).
2. **قرار سنة الأستاذ** (P1-1): person بلا سنة + affiliation مؤطرة، أو FK مركّب `(teacher_id, school_year)`. هذا أكبر بند تصميمي متبقٍ.
3. **حسم تناقض Preparing** (P1-4): إما `Preparing` مسموح في الحارسين أو إخفاء الوجهات المستقبلية قبل 1 غشت، ومزامنة توثيق `SchoolYearStateEvaluator`.
4. **فحص تاريخ↔سنة على الكتابات العادية** (P1-3): نسخ سطر `AbsenceCorrection.cs:97` إلى StaffAttendanceService/CompensationService/AbsenceService اليومي والشهري.
5. **حذف/توصيل الآليات النائمة** (P2-2): `currentSchoolYear` settings، `SchoolYearService.cs`، حقن `SchoolIdentityViewModel`، وقرار مصير D-SA1.
6. **`IsRequired()` لخمس جداول قديمة** + backfill أو حذف صفوف NULL (P2-4).
7. **FK إلى `school_years`**: مراجعة تعليق التأجيل القديم؛ البدء بجدول واحد (students؟) كمبدأ، ثم التعميم.
8. **إشارة no-op للاستيراد المكرر** + إحياء أو حذف `STALE_FILE`/`LastImportUtc`.
9. **سياق كتابة واحد** `(year, cycle)` يُحلّ مرة لكل عملية بدل ~20 موقع ختم.

البنود 1، 3، 4، 5، 6 قصيرة وعالية العائد؛ 2 و7 قرارات معمارية تستحق ADR.
